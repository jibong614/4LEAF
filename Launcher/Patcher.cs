using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace FourLeafLauncher
{
    internal static class Hashes
    {
        public static string Of(byte[] b)
        {
            using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(b)).Replace("-", "");
        }

        public static string OfFile(string path) { return Of(File.ReadAllBytes(path)); }
    }

    /// <summary>게임 폴더의 4Leaf.Launcher.ini. 파일만 보고는 알 수 없는 것만 적는다.</summary>
    internal sealed class State
    {
        private readonly string _path;
        private readonly SortedDictionary<string, string> _values = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public State(string gameDir)
        {
            _path = Path.Combine(gameDir, "4Leaf.Launcher.ini");
            if (!File.Exists(_path)) return;
            foreach (var line in File.ReadAllLines(_path, Encoding.UTF8))
            {
                int eq = line.IndexOf('=');
                if (eq > 0) _values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
        }

        public string this[string key]
        {
            get { string v; return _values.TryGetValue(key, out v) ? v : null; }
            set
            {
                if (this[key] == value) return;
                _values[key] = value;
                File.WriteAllLines(_path, _values.Select(p => p.Key + "=" + p.Value).ToArray(), new UTF8Encoding(false));
            }
        }

        public bool IsDone(string id) { return (this["done"] ?? "").Split(',').Contains(id); }
        public void MarkDone(string id) { if (!IsDone(id)) this["done"] = string.IsNullOrEmpty(this["done"]) ? id : this["done"] + "," + id; }
        /// <summary>끌 수 있는 항목. 적혀 있지 않으면 켜진 것으로 본다.</summary>
        public bool IsOn(string option) { return option == null || this[option] != "0"; }
    }

    /// <summary>이 폴더에서 아직 하지 않은 일.</summary>
    internal sealed class Plan
    {
        internal sealed class FileChange
        {
            public string Path, Before;
            /// <summary>시작한 원본. 백업이 없으면 이것을 백업으로 남긴다.</summary>
            public byte[] Original;
            public byte[] After;
            public string[] Titles;
        }

        public readonly List<FileChange> Files = new List<FileChange>();
        public readonly List<DownloadEntry> Downloads = new List<DownloadEntry>();
        /// <summary>새로 쓸 servers.ini 내용. 바꿀 것이 없으면 null.</summary>
        public string Servers;
        public LauncherEntry Launcher;
        /// <summary>DLL 을 고칠 수 없는 이유. 이때는 DLL 을 하나도 바꾸지 않는다.</summary>
        public string Problem;

        public bool Any { get { return Files.Count > 0 || Downloads.Count > 0 || Servers != null || Launcher != null; } }
    }

    internal static class Patcher
    {
        public const string GameExe = "4Leaf.exe";
        public const string ServersIni = "servers.ini";

        public static bool IsGameDir(string dir) { return File.Exists(Path.Combine(dir, GameExe)) && File.Exists(Path.Combine(dir, "WinCore.dll")); }

        public static Process FindGame(string gameDir)
        {
            var exe = Path.Combine(gameDir, GameExe);
            foreach (var p in Process.GetProcessesByName("4Leaf"))
            {
                try { if (string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase)) return p; }
                catch (System.ComponentModel.Win32Exception) { return p; } // 경로를 못 읽으면 안전하게 실행 중으로 본다
                catch (InvalidOperationException) { }
                p.Dispose();
            }
            return null;
        }

        public static bool CanWrite(string dir)
        {
            var probe = Path.Combine(dir, Path.GetRandomFileName());
            try { File.WriteAllText(probe, ""); File.Delete(probe); return true; }
            catch (UnauthorizedAccessException) { return false; }
            catch (IOException) { return false; }
        }

        // ───────────── 할 일 찾기 ─────────────

        public static Plan MakePlan(string gameDir, Source source, State state)
        {
            var plan = new Plan { Launcher = source.Launcher };
            // 이미 적용한 것보다 오래된 목록(오프라인일 때의 내장 목록, 아직 갱신되지 않은 GitHub 응답)으로는 DLL 을 판단하지 않는다
            int applied;
            bool stale = int.TryParse(state["revision"], out applied) && source.List.Revision < applied;
            foreach (var f in stale ? new List<FileEntry>() : source.List.Files)
            {
                string problem = PlanFile(gameDir, f, plan);
                if (problem == null) continue;
                plan.Problem = problem;
                plan.Files.Clear(); // 서로 맞물린 DLL 이므로 모두 바꾸거나 하나도 바꾸지 않는다
                break;
            }
            if (source.Online) // 내려받을 수 없을 때는 다음 실행으로 미룬다
                plan.Downloads.AddRange(source.List.Downloads.Where(d => state.IsOn(d.Option) && !state.IsDone(d.Id)));

            var ini = Path.Combine(gameDir, ServersIni);
            string servers = source.Servers ?? (state["servers"] == null ? source.BuiltInServers : null);
            if (servers != null && !(File.Exists(ini) && File.ReadAllText(ini, Encoding.ASCII) == servers)) plan.Servers = servers;
            return plan;
        }

        private static string PlanFile(string gameDir, FileEntry f, Plan plan)
        {
            var path = Path.Combine(gameDir, f.Name);
            if (!File.Exists(path)) return f.Name + " 이 없습니다.";
            var bytes = File.ReadAllBytes(path);
            var before = Hashes.Of(bytes);
            if (before == f.Final) return null;

            byte[] original = null;
            int start = 0;
            if (before == f.Original) original = bytes;
            else
            {
                start = f.Patches.FindIndex(p => p.Result == before) + 1; // 이미 한 단계 다음부터
                if (start == 0)
                {
                    if (!f.Superseded.Contains(before)) return f.Name + " 이 알려진 판이 아니어서 고치지 않았습니다. (SHA256 " + before.Substring(0, 12) + "…)";
                    var backup = FindOriginal(gameDir, f);
                    if (backup == null) return f.Name + " 의 원본 백업이 없어 새 수정을 적용하지 못했습니다. 원본 DLL 을 되돌린 뒤 다시 실행하세요.";
                    bytes = File.ReadAllBytes(backup);
                }
            }
            var todo = f.Patches.Skip(start).ToList();
            try { foreach (var p in todo) bytes = p.Apply(bytes); }
            catch (InvalidDataException ex) { return ex.Message; } // 목록을 잘못 올렸어도 게임은 켤 수 있어야 한다
            plan.Files.Add(new Plan.FileChange { Path = path, Before = before, Original = original, After = bytes, Titles = todo.Select(p => p.Title).ToArray() });
            return null;
        }

        /// <summary>예전 도구들이 남긴 백업(WinCore_old.dll, WinCore.dll.orig, WinCore.dll.bak ...)에서 원본을 찾는다.</summary>
        private static string FindOriginal(string gameDir, FileEntry f)
        {
            return Directory.GetFiles(gameDir, f.Name + ".*")
                .Concat(Directory.GetFiles(gameDir, Path.GetFileNameWithoutExtension(f.Name) + "_old*"))
                .Where(p => !p.EndsWith("\\" + f.Name, StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault(p => Hashes.OfFile(p) == f.Original);
        }

        // ───────────── 적용 ─────────────

        /// <summary>런처를 뺀 할 일을 한다. 돌려주는 값은 하지 못했지만 게임 실행에는 지장이 없는 일의 설명이다.</summary>
        public static List<string> Apply(string gameDir, Plan plan, Source source, State state, Action<string> log)
        {
            if (FindGame(gameDir) != null) throw new InvalidOperationException("4LEAF 가 실행 중입니다. 게임을 끈 뒤 다시 실행하세요.");
            if (plan.Files.Count > 0)
            {
                ApplyFiles(gameDir, plan.Files, log);
                state["revision"] = source.List.Revision.ToString();
            }

            if (plan.Servers != null)
            {
                var ini = Path.Combine(gameDir, ServersIni);
                if (File.Exists(ini) && !File.Exists(ini + ".orig") && !File.Exists(Path.Combine(gameDir, "servers_old.ini")))
                {
                    File.Copy(ini, ini + ".orig");
                    log("원래 servers.ini 를 servers.ini.orig 로 보관했습니다.");
                }
                ReplaceFile(ini, Encoding.ASCII.GetBytes(plan.Servers));
                log("접속 서버: " + string.Join(", ", plan.Servers.Split('\n').Skip(1).Select(s => s.Trim())));
            }
            if (state["servers"] == null) state["servers"] = "1";

            var failed = new List<string>();
            foreach (var d in plan.Downloads)
            {
                try
                {
                    log(d.Title + " 내려받는 중...");
                    ApplyDownload(gameDir, d, log);
                    state.MarkDone(d.Id);
                }
                catch (Exception ex)
                {
                    if (!(ex is System.Net.WebException || ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)) throw;
                    failed.Add(d.Title + ": " + ex.Message);
                }
            }
            return failed;
        }

        private static void ApplyFiles(string gameDir, List<Plan.FileChange> files, Action<string> log)
        {
            var done = new List<KeyValuePair<string, byte[]>>();
            try
            {
                foreach (var f in files)
                {
                    var before = File.ReadAllBytes(f.Path);
                    if (Hashes.Of(before) != f.Before) throw new IOException("패치 중 파일이 바뀌었습니다: " + f.Path);
                    if (f.Original != null) KeepOriginal(f.Path, f.Original, log);
                    done.Add(new KeyValuePair<string, byte[]>(f.Path, before));
                    ReplaceFile(f.Path, f.After);
                    foreach (var t in f.Titles) log(Path.GetFileName(f.Path) + ": " + t);
                }
            }
            catch
            {
                foreach (var f in done)
                    try { if (!File.ReadAllBytes(f.Key).SequenceEqual(f.Value)) ReplaceFile(f.Key, f.Value); }
                    catch (Exception ex) { log(Path.GetFileName(f.Key) + " 을 되돌리지 못했습니다. .orig 파일을 이 이름으로 복사하세요. " + ex.Message); }
                throw;
            }
        }

        private static void KeepOriginal(string path, byte[] original, Action<string> log)
        {
            var hash = Hashes.Of(original);
            for (int i = 0; ; i++)
            {
                var backup = path + ".orig" + (i == 0 ? "" : i.ToString());
                if (File.Exists(backup))
                {
                    if (Hashes.OfFile(backup) == hash) return;
                    continue; // 내용이 다른 파일은 덮어쓰지 않는다
                }
                File.WriteAllBytes(backup, original);
                log("원본을 " + Path.GetFileName(backup) + " 로 보관했습니다.");
                return;
            }
        }

        /// <summary>백신이 방금 읽거나 쓴 파일을 잠깐 잡고 있을 수 있어 2초쯤 다시 해 본다.</summary>
        internal static void Retry(Action action)
        {
            for (int i = 0; ; i++)
                try { action(); return; }
                catch (IOException) { if (i >= 10) throw; Thread.Sleep(200); }
        }

        /// <summary>새 파일을 다 쓴 뒤에 바꿔 넣어, 중간에 꺼져도 반쯤 쓴 파일이 남지 않게 한다.</summary>
        internal static void ReplaceFile(string path, byte[] bytes)
        {
            var tmp = path + ".tmp";
            try
            {
                File.WriteAllBytes(tmp, bytes);
                if (Hashes.OfFile(tmp) != Hashes.Of(bytes)) throw new IOException("파일을 제대로 쓰지 못했습니다: " + path);
                Retry(() => { if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path); });
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        private static void ApplyDownload(string gameDir, DownloadEntry d, Action<string> log)
        {
            // 이미 같은 파일이 있고 ini 값도 맞으면 내려받지 않는다
            if (d.Extract.All(e => IsInPlace(gameDir, e))) { log(d.Title + ": 이미 들어 있습니다."); return; }

            var contents = new List<byte[]>();
            using (var zip = new ZipArchive(new MemoryStream(Net.GetFile(d.Url, d.Size, d.Sha256))))
                foreach (var e in d.Extract)
                {
                    var entry = zip.Entries.FirstOrDefault(z => z.FullName.Equals(e.Name, StringComparison.OrdinalIgnoreCase));
                    if (entry == null) throw new InvalidDataException("압축 안에 " + e.Name + " 이 없습니다.");
                    using (var s = entry.Open())
                    using (var m = new MemoryStream())
                    {
                        s.CopyTo(m);
                        contents.Add(m.ToArray());
                    }
                    if (e.Section == null && Hashes.Of(contents.Last()) != e.Sha256) throw new InvalidDataException(e.Name + " 이 목록의 SHA256 과 다릅니다.");
                }

            for (int i = 0; i < d.Extract.Count; i++)
            {
                var e = d.Extract[i];
                if (IsInPlace(gameDir, e)) continue;
                var path = Path.Combine(gameDir, e.Name);
                var bytes = contents[i];
                if (File.Exists(path))
                {
                    var aside = Path.Combine(gameDir, Path.GetFileNameWithoutExtension(e.Name) + "_old" + Path.GetExtension(e.Name));
                    if (File.Exists(aside)) aside = Path.Combine(gameDir, Path.GetFileNameWithoutExtension(e.Name) + "_old." + DateTime.Now.ToString("yyyyMMddHHmmss") + Path.GetExtension(e.Name));
                    File.Copy(path, aside);
                    log("기존 " + e.Name + " 를 " + Path.GetFileName(aside) + " 로 보관했습니다.");
                    if (e.Section != null) bytes = File.ReadAllBytes(path); // 사용자가 정한 다른 값은 남긴다
                }
                if (e.Section != null) bytes = new UTF8Encoding(false).GetBytes(SetIni(Encoding.UTF8.GetString(bytes), e));
                ReplaceFile(path, bytes);
                log(e.Name + " 를 넣었습니다.");
            }
        }

        private static bool IsInPlace(string gameDir, ExtractEntry e)
        {
            var path = Path.Combine(gameDir, e.Name);
            if (!File.Exists(path)) return false;
            if (e.Section == null) return Hashes.OfFile(path) == e.Sha256;
            var text = File.ReadAllText(path, Encoding.UTF8);
            return SetIni(text, e) == text;
        }

        /// <summary>구역 안의 값을 맞춘다. 없는 키는 구역 머리 바로 아래에 넣는다. 이미 맞으면 글자 하나 바꾸지 않는다.</summary>
        internal static string SetIni(string text, ExtractEntry e)
        {
            var nl = text.Contains("\r\n") ? "\r\n" : "\n";
            var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
            int head = lines.FindIndex(l => l.Trim().TrimStart('\uFEFF').Equals("[" + e.Section + "]", StringComparison.OrdinalIgnoreCase));
            if (head < 0) { lines.Insert(0, "[" + e.Section + "]"); head = 0; }
            int end = lines.FindIndex(head + 1, l => l.TrimStart().StartsWith("[", StringComparison.Ordinal));
            if (end < 0) end = lines.Count;
            bool changed = false;
            foreach (var pair in e.Values)
            {
                var pattern = new Regex("^\\s*" + Regex.Escape(pair[0]) + "\\s*=\\s*(.*?)\\s*$", RegexOptions.IgnoreCase);
                int at = lines.FindIndex(head + 1, end - head - 1, l => pattern.IsMatch(l));
                if (at >= 0 && pattern.Match(lines[at]).Groups[1].Value.Equals(pair[1], StringComparison.OrdinalIgnoreCase)) continue;
                changed = true;
                if (at >= 0) lines[at] = pair[0] + "=" + pair[1];
                else { lines.Insert(head + 1, pair[0] + "=" + pair[1]); end++; }
            }
            return changed ? string.Join(nl, lines) : text;
        }

        // ───────────── 확인·되돌리기 ─────────────

        /// <summary>한 줄에 하나씩, 맞으면 "[확인] ", 아니면 "[문제] " 로 시작하는 결과.</summary>
        public static List<string> Check(string gameDir, Source source, State state)
        {
            var items = new List<string>();
            Action<bool, string> add = (ok, text) => items.Add((ok ? "[확인] " : "[문제] ") + text);
            add(File.Exists(Path.Combine(gameDir, GameExe)), "게임 실행 파일 " + GameExe);

            var ini = Path.Combine(gameDir, ServersIni);
            var servers = File.Exists(ini) ? File.ReadAllText(ini, Encoding.ASCII) : "";
            add(ParseServers(servers) != null && (source.Servers == null || servers == source.Servers),
                "servers.ini → 접속 서버 " + string.Join(", ", servers.Split('\n').Skip(1).Select(s => s.Trim())));

            foreach (var f in source.List.Files)
            {
                var path = Path.Combine(gameDir, f.Name);
                add(File.Exists(path) && Hashes.OfFile(path) == f.Final, f.Name + " 패치 (SHA256)");
                add(FindOriginal(gameDir, f) != null, f.Name + " 원본 백업 (SHA256)");
            }
            foreach (var d in source.List.Downloads.Where(d => state.IsOn(d.Option)))
                add(d.Extract.All(e => IsInPlace(gameDir, e)), d.Title);
            return items;
        }

        public static void Restore(string gameDir, UpdateList list, Action<string> log)
        {
            if (FindGame(gameDir) != null) throw new InvalidOperationException("4LEAF 가 실행 중입니다. 게임을 끈 뒤 다시 실행하세요.");
            foreach (var f in list.Files)
            {
                var path = Path.Combine(gameDir, f.Name);
                if (File.Exists(path) && Hashes.OfFile(path) == f.Original) { log(f.Name + " 은 이미 원본입니다."); continue; }
                var backup = FindOriginal(gameDir, f);
                if (backup == null) { log(f.Name + " 의 원본 백업을 찾지 못해 그대로 두었습니다."); continue; }
                if (File.Exists(path))
                {
                    var now = Hashes.OfFile(path);
                    if (!f.Superseded.Contains(now) && !f.Patches.Any(p => p.Result == now)) // 모르는 판은 버리지 않고 남긴다
                    {
                        File.Copy(path, path + ".unknown", true);
                        log("지금 있던 " + f.Name + " 은 알려진 판이 아니어서 " + f.Name + ".unknown 으로 보관했습니다.");
                    }
                }
                ReplaceFile(path, File.ReadAllBytes(backup));
                log(f.Name + " 을 원본으로 되돌렸습니다.");
            }
            var saved = new[] { ServersIni + ".orig", "servers_old.ini" }.Select(n => Path.Combine(gameDir, n)).FirstOrDefault(File.Exists);
            if (saved != null) { ReplaceFile(Path.Combine(gameDir, ServersIni), File.ReadAllBytes(saved)); log("servers.ini 를 되돌렸습니다."); }
        }

        /// <summary>servers.ini 형식(개수, 그만큼의 주소)인지 보고 클라이언트가 읽는 모양으로 맞춘다. 아니면 null.</summary>
        public static string ParseServers(string text)
        {
            var lines = (text ?? "").Split('\n').Select(l => l.Trim()).ToList();
            while (lines.Count > 0 && lines.Last().Length == 0) lines.RemoveAt(lines.Count - 1);
            int count;
            if (lines.Count < 2 || !int.TryParse(lines[0], out count) || count != lines.Count - 1 || count > 16) return null;
            if (!lines.Skip(1).All(l => Regex.IsMatch(l, @"^[A-Za-z0-9][A-Za-z0-9.\-]{0,62}$"))) return null;
            return string.Join("\r\n", lines);
        }
    }
}
