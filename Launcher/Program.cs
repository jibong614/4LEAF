using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("4LEAF 런처")]
[assembly: AssemblyProduct("4LEAF 런처")]
[assembly: AssemblyVersion(FourLeafLauncher.Program.Version)]
[assembly: AssemblyFileVersion(FourLeafLauncher.Program.Version)]

namespace FourLeafLauncher
{
    /// <summary>업데이트 목록과 접속 서버. GitHub 에서 받고, 받지 못하면 런처에 넣어 둔 것을 쓴다.</summary>
    internal sealed class Source
    {
        public UpdateList List;
        public LauncherEntry Launcher;
        public string Servers, BuiltInServers;
        public bool Online;

        public static Source Load(bool online, bool allowLauncherUpdate, Action<string> log)
        {
            var s = new Source { List = UpdateList.Parse(Resource("updates.json")), BuiltInServers = Patcher.ParseServers(Resource("servers.ini")) };
            if (!online) return s;

            string listText = null, serversText = null;
            var jobs = new[]
            {
                Task.Factory.StartNew(() => listText = Net.GetText("Launcher/updates.json", 4 * 1024 * 1024)),
                Task.Factory.StartNew(() => serversText = Net.GetText("servers.ini", 4096)),
            };
            try { if (!Task.WaitAll(jobs, 8000)) log("GitHub 응답이 늦어 기다리지 않는다"); }
            catch (AggregateException ex) { foreach (var e in ex.Flatten().InnerExceptions) log("내려받지 못함: " + e.Message); }

            if (jobs[0].Status == TaskStatus.RanToCompletion)
                try
                {
                    var remote = UpdateList.Parse(listText);
                    s.Online = true;
                    if (remote.Format <= UpdateList.SupportedFormat && remote.Revision >= s.List.Revision) s.List = remote;
                    if (allowLauncherUpdate && remote.Launcher != null && new Version(remote.Launcher.Version) > new Version(Program.Version)
                        && remote.Launcher.Sha256 != Hashes.OfFile(Application.ExecutablePath)) s.Launcher = remote.Launcher;
                }
                catch (InvalidDataException ex) { log(ex.Message); } // 잘못 올린 목록 때문에 게임을 못 켜면 안 된다
            if (jobs[1].Status == TaskStatus.RanToCompletion)
            {
                s.Servers = Patcher.ParseServers(serversText);
                if (s.Servers == null) log("받은 servers.ini 의 형식이 올바르지 않아 쓰지 않는다");
                else s.Online = true;
            }
            log("업데이트 목록 " + s.List.Revision + (s.Online ? "" : " (오프라인)"));
            return s;
        }

        private static string Resource(string name)
        {
            using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name), Encoding.UTF8)) return r.ReadToEnd();
        }
    }

    /// <summary>
    /// 4Leaf.exe 대신 실행하는 런처. 아직 하지 않은 업데이트가 있으면 적용하고, 없으면 바로 게임을 켠다.
    /// 인자: 없음 = 게임 실행, --install = 설치 프로그램이 부름, --check, --restore, --no-update = 내려받지 않음.
    /// </summary>
    internal static class Program
    {
        public const string Version = "1.0.0.0";
        private const int Done = 0, Failed = 1, DoNotStart = 3, Restart = 10;

        private static readonly string GameDir = Path.GetDirectoryName(Application.ExecutablePath);
        private static string[] _args;
        private static string _logPath;

        private static bool Has(string name) { return _args.Contains(name, StringComparer.OrdinalIgnoreCase); }
        private static string Value(string name)
        {
            int i = Array.FindIndex(_args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < _args.Length ? _args[i + 1] : null;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            _args = args;
#if DEBUG
            Net.TestSource = Value("--source");
            Shortcuts.TestDesktop = Value("--desktop");
#endif
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            OpenLog();
            if (Has("--install") || Has("--check") || Has("--restore")) return RunConsole();

            if (!Patcher.IsGameDir(GameDir))
            {
                ProgressForm.Report("게임을 찾지 못했습니다", "런처를 4Leaf.exe 가 있는 게임 폴더에 넣고 실행하세요.\n\n지금 폴더: " + GameDir, new string[0], true);
                return Failed;
            }
            if (Has("--apply")) return ProgressForm.Run(ApplyElevated); // 관리자 권한으로 다시 부른 자신

            bool first;
            using (new Mutex(true, @"Local\4Leaf.Launcher", out first))
                return first ? ProgressForm.Run(Launch) : Done; // 두 번 눌러도 한 번만 켠다
        }

        // ───────────── 게임 실행 ─────────────

        private static int Launch(ProgressForm ui)
        {
            DeleteOldLauncher();
            if (Patcher.FindGame(GameDir) == null)
            {
                ui.Status("업데이트를 확인하는 중...", 0);
                var state = new State(GameDir);
                var source = Source.Load(!Has("--no-update"), !Has("--updated"), Log);
                var plan = Patcher.MakePlan(GameDir, source, state);
                int result = Done;
                if (plan.Any) result = Patcher.CanWrite(GameDir) ? Apply(ui, plan, source, state) : RunElevated(ui);
                else if (plan.Problem != null) result = AskProblem(ui, plan.Problem);
                if (result == Restart)
                {
                    Process.Start(new ProcessStartInfo(Application.ExecutablePath, Arguments("--updated")) { WorkingDirectory = GameDir, UseShellExecute = false }).Dispose();
                    return Done;
                }
                if (result != Done) return result;
            }

            ui.Status("게임을 켜는 중...", 2);
            Process.Start(new ProcessStartInfo(Path.Combine(GameDir, Patcher.GameExe)) { WorkingDirectory = GameDir, UseShellExecute = true });
            ui.HideWindow();
            FixSound();
            return Done;
        }

        /// <summary>로그인 창이 뜨기 전에 소리 결함을 고친다. 하지 못해도 게임은 그대로 쓸 수 있다.</summary>
        private static void FixSound()
        {
            string result = null;
            int unknown = 0;
            for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < 20; Thread.Sleep(20))
            {
                try
                {
                    using (var game = Patcher.FindGame(GameDir))
                    {
                        result = game == null ? null : SoundFix.Apply(game);
                        // 막 올라온 DLL 은 주소를 고쳐 쓰는 중일 수 있어 잠시 더 본다
                        if (result != null && (result != SoundFix.Unknown || ++unknown > 50)) break;
                    }
                }
                catch (Win32Exception) { }          // 막 켜지는 중이라 아직 읽을 수 없다
                catch (InvalidOperationException) { } // 그사이 끝났다
            }
            Log("소리 수정: " + (result ?? "Rare.dll 을 찾지 못했다"));
        }

        private static int Apply(ProgressForm ui, Plan plan, Source source, State state)
        {
            Action<string> log = m => { Log(m); ui.Status(m, 1); };
            try
            {
                if (plan.Launcher != null && ReplaceLauncher(plan.Launcher, log)) return Restart;
                foreach (var f in Patcher.Apply(GameDir, plan, source, state, log)) Log("다음에 다시 시도: " + f);
            }
            catch (Exception ex)
            {
                Log("실패: " + ex);
                return AskProblem(ui, ex.Message);
            }
            return plan.Problem != null ? AskProblem(ui, plan.Problem) : Done;
        }

        private static int AskProblem(ProgressForm ui, string problem)
        {
            Log(problem);
            return ui.Ask("업데이트를 적용하지 못했습니다", problem + "\n\n이대로 게임을 켤까요?", "그대로 켜기", "닫기") ? Done : DoNotStart;
        }

        /// <summary>자신을 다시 부를 때 받은 인자에 하나를 더한다.</summary>
        private static string Arguments(string extra)
        {
            return string.Join(" ", _args.Concat(new[] { extra }).Select(a => "\"" + a.Replace("\"", "") + "\""));
        }

        // ───────────── 관리자 권한 ─────────────

        private static int RunElevated(ProgressForm ui)
        {
            ui.Status("업데이트하려면 관리자 권한이 필요합니다.", 1);
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(Application.ExecutablePath, Arguments("--apply")) { WorkingDirectory = GameDir, UseShellExecute = true, Verb = "runas" }))
                {
                    ui.HideWindow(); // 진행 상황은 관리자 권한 쪽 창에 나온다
                    p.WaitForExit();
                    return p.ExitCode;
                }
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode != 1223) throw; // 1223 = 사용자가 권한 요청을 거절했다
                return AskProblem(ui, "관리자 권한을 허용하지 않았습니다.");
            }
        }

        /// <summary>할 일은 일반 권한 쪽에서 넘겨받지 않고 다시 구한다.</summary>
        private static int ApplyElevated(ProgressForm ui)
        {
            ui.Status("업데이트를 확인하는 중...", 0);
            var state = new State(GameDir);
            var source = Source.Load(!Has("--no-update"), !Has("--updated"), Log);
            return Apply(ui, Patcher.MakePlan(GameDir, source, state), source, state);
        }

        // ───────────── 런처 자신 ─────────────

        private static bool ReplaceLauncher(LauncherEntry entry, Action<string> log)
        {
            var self = Application.ExecutablePath;
            byte[] bytes;
            try
            {
                log("새 런처 " + entry.Version + " 내려받는 중...");
                bytes = Net.GetFile(entry.Url, 16 * 1024 * 1024, entry.Sha256);
            }
            catch (Exception ex)
            {
                if (!(ex is System.Net.WebException || ex is IOException || ex is InvalidDataException)) throw;
                Log("런처를 바꾸지 못함: " + ex.Message); // 지금 런처로 계속한다
                return false;
            }
            File.WriteAllBytes(self + ".new", bytes);
            if (File.Exists(self + ".old")) File.Delete(self + ".old");
            Patcher.Retry(() => File.Move(self, self + ".old")); // 실행 중인 파일은 지울 수 없지만 이름은 바꿀 수 있다
            try { Patcher.Retry(() => File.Move(self + ".new", self)); }
            catch { File.Move(self + ".old", self); throw; }
            log("런처를 " + entry.Version + " 로 바꿨습니다.");
            return true;
        }

        private static void DeleteOldLauncher()
        {
            try { File.Delete(Application.ExecutablePath + ".old"); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { } // 다음 관리자 권한 작업 때 덮어쓴다
        }

        // ───────────── 설치 프로그램용 ─────────────

        /// <summary>창 없이 일하고 결과를 표준 출력에 한 줄씩 쓴다. 받는 쪽이 없으면(사용자가 직접 실행) 끝날 때 창으로 보여 준다.</summary>
        private static int RunConsole()
        {
            var stream = Console.OpenStandardOutput();
            var shown = stream == Stream.Null ? new StringWriter() : null;
            int code;
            using (var output = shown ?? (TextWriter)new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true }) code = RunConsole(output);
            if (shown != null)
            {
                var lines = shown.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                bool restore = Has("--restore");
                ProgressForm.Report(code != Done ? "확인이 필요합니다" : restore ? "원래대로 되돌렸습니다" : "모두 정상입니다", "", lines, code != Done);
            }
            return code;
        }

        private static int RunConsole(TextWriter output)
        {
            Action<string> say = m => { Log(m); output.WriteLine(m); };
            try
            {
                if (!Patcher.IsGameDir(GameDir)) throw new DirectoryNotFoundException("4LEAF 설치 폴더가 아닙니다(4Leaf.exe, WinCore.dll 필요): " + GameDir);
                var state = new State(GameDir);
                var source = Source.Load(!Has("--no-update"), false, Log);
                if (Has("--restore"))
                {
                    Patcher.Restore(GameDir, source.List, say);
                    Shortcuts.Point(GameDir, false, say);
                    return Done;
                }
                if (Has("--install"))
                {
                    foreach (var option in source.List.Downloads.Where(d => d.Option != null))
                        if (Value("--" + option.Option) != null)
                        {
                            bool on = Value("--" + option.Option) != "0";
                            state[option.Option] = on ? "1" : "0";
                        }
                    var plan = Patcher.MakePlan(GameDir, source, state);
                    if (plan.Problem != null) throw new InvalidDataException(plan.Problem);
                    foreach (var f in Patcher.Apply(GameDir, plan, source, state, say)) say("넣지 못했습니다. " + f);
                    if (!Has("--no-shortcut")) Shortcuts.Point(GameDir, true, say);
                }
                var items = Patcher.Check(GameDir, source, state);
                if (!Has("--no-shortcut")) items.Add((Shortcuts.IsPointed(GameDir) ? "[확인] " : "[문제] ") + "바탕화면 바로가기 → " + Path.GetFileName(Application.ExecutablePath));
                foreach (var i in items) say(i);
                return items.All(i => i.StartsWith("[확인]", StringComparison.Ordinal)) ? Done : Failed;
            }
            catch (Exception ex)
            {
                Log("실패: " + ex);
                output.WriteLine("[오류] " + ex.Message);
                return Failed;
            }
        }

        // ───────────── 기록 ─────────────

        private static void OpenLog()
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "4LEAF-Launcher");
                Directory.CreateDirectory(dir);
                _logPath = Path.Combine(dir, "launcher.log");
                if (File.Exists(_logPath) && new FileInfo(_logPath).Length > 256 * 1024) File.Delete(_logPath);
                Log("── 런처 " + Version + " " + string.Join(" ", _args));
            }
            catch (IOException) { _logPath = null; }
            catch (UnauthorizedAccessException) { _logPath = null; }
        }

        internal static void Log(string message)
        {
            if (_logPath == null) return;
            try { File.AppendAllText(_logPath, DateTime.Now.ToString("MM-dd HH:mm:ss.fff ") + message + Environment.NewLine, Encoding.UTF8); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
