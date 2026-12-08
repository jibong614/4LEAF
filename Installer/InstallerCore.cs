using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FourLeafInstaller
{
    /// <summary>설치 프로그램 설정값.</summary>
    internal static class InstallerConfig
    {
        /// <summary>archive.org 에 보존된 4LEAF 공식 설치본(v0.96d).</summary>
        public const string ClientZipUrl = "https://archive.org/download/4leaf/4leaf.zip";
        public const long ClientZipSize = 64537476;
        /// <summary>archive.org 메타데이터(https://archive.org/metadata/4leaf/files)의 SHA1.</summary>
        public const string ClientZipSha1 = "86526D89679AE39B85FE9808DA97AD871B7888D9";

        /// <summary>servers.ini 에 넣을 접속 서버 주소(IPv4). 화면에서 바꿀 수 있다.</summary>
        public const string DefaultServerHost = "127.0.0.1";

        /// <summary>원본 설치 프로그램이 바탕화면에 만드는 바로가기 이름.</summary>
        public const string ShortcutName = "4Leaf Browser 시작";

        public static string DefaultGameDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "4LEAF");

        public static string WorkDir => Path.Combine(Path.GetTempPath(), "4LEAF-Installer");
    }

    /// <summary>
    /// 원본 WinCore.dll(2003-01-21 판, 73,778 바이트)에 로컬 접속용 수정을 적용한다.
    /// Server/tools/client-patch/Patch-WinCore.ps1 과 같은 표이며, 수정본 파일은 배포하지 않는다.
    /// </summary>
    internal static class WinCorePatch
    {
        public const string OriginalSha256 = "3A1EF6C02FA961DFF3E14AFB061989CFAEE6DF5BAA16934D93E22A2FE9664FBC";
        public const string PatchedSha256 = "C92217A62564BEB3C2A0A9AA308802F9A3B304313343101AF1B681A6ACB326C8";

        // (파일 오프셋, 원래 바이트, 바꿀 바이트)
        private static readonly (int Offset, string Old, string New)[] Table =
        {
            // 섹션 헤더: .text 가상 크기 0x7232 → 0x7300, .data 가상 크기 0x1544 → 0x2000
            (0x1E8, "3272", "0073"),
            (0x238, "4415", "0020"),
            // 0x24C0, 0x2530 함수를 .text 끝 빈 공간의 코드로 돌린다
            (0x24C0, "81ECF8030000", "E97B5D000090"),
            (0x2530, "8B4424046AEB50FF1554920021C3", "E98B5D0000909090909090909090"),
            (0x8240, new string('0', 106 * 2),
                "565753E8000000005B81C3B89300008D93000A00008B4C241085C9743F8BF333FF8B063BC1742485C0750685FF75028BFE83C6083BF272E98B44241485C0741C85FF7418890F894704EB118B44241485C07506C706000000008946045B5F5E81ECF8030000E91CA2FFFF"),
            (0x82C0, new string('0', 45 * 2),
                "8B4C240485C9741EE8000000005A81C2339300008D82000A0000390A740B83C2083BD072F59033C0C38B4204C3"),
        };

        public static byte[] Apply(byte[] original)
        {
            var bytes = (byte[])original.Clone();
            foreach (var (offset, oldHex, newHex) in Table)
            {
                var oldBytes = Hex(oldHex);
                var newBytes = Hex(newHex);
                if (oldBytes.Length != newBytes.Length) throw new InvalidOperationException($"패치 표 오류 0x{offset:X}");
                for (int i = 0; i < oldBytes.Length; i++)
                {
                    if (bytes[offset + i] != oldBytes[i]) throw new InvalidDataException($"원본 바이트가 다릅니다 (0x{offset + i:X})");
                    bytes[offset + i] = newBytes[i];
                }
            }
            return bytes;
        }

        private static byte[] Hex(string h)
        {
            var b = new byte[h.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(h.Substring(i * 2, 2), 16);
            return b;
        }
    }

    internal sealed class CheckItem
    {
        public CheckItem(bool ok, string text) { Ok = ok; Text = text; }
        public bool Ok { get; }
        public string Text { get; }
        public string Mark => Ok ? "✓" : "✗";
    }

    internal static class InstallerCore
    {
        public const string WinCore = "WinCore.dll";
        public const string WinCoreOld = "WinCore_old.dll";
        public const string ServersIni = "servers.ini";
        public const string ServersIniOld = "servers_old.ini";
        public const string GameExe = "4Leaf.exe";

        // ───────────── 공통 ─────────────

        public static string Sha256(string path)
        {
            using (var s = File.OpenRead(path))
            using (var h = SHA256.Create()) return ToHex(h.ComputeHash(s));
        }

        public static string Sha1(string path)
        {
            using (var s = File.OpenRead(path))
            using (var h = SHA1.Create()) return ToHex(h.ComputeHash(s));
        }

        private static string ToHex(byte[] b) => BitConverter.ToString(b).Replace("-", "");

        public static bool IsGameDir(string dir) =>
            !string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, GameExe)) && File.Exists(Path.Combine(dir, WinCore));

        public static bool IsGameRunning(string gameDir)
        {
            var exe = Path.GetFullPath(Path.Combine(gameDir, GameExe));
            foreach (var p in Process.GetProcessesByName("4Leaf"))
            {
                try { if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) return true; }
                catch { return true; } // 경로를 못 읽으면 안전하게 실행 중으로 본다
                finally { p.Dispose(); }
            }
            return false;
        }

        public static bool IsValidHost(string host) =>
            IPAddress.TryParse(host?.Trim() ?? "", out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            && host.Trim().Split('.').Length == 4;

        public static string ServersIniText(string host) => "1\r\n" + host.Trim();

        // ───────────── 1단계: 내려받기·압축 풀기·Setup.exe ─────────────

        /// <summary>설치본 zip 을 받는다. 이미 받은 파일이 SHA1 까지 맞으면 다시 받지 않는다.</summary>
        public static async Task<string> DownloadClientAsync(IProgress<(long Done, long Total)> progress, Action<string> log, CancellationToken ct)
        {
            Directory.CreateDirectory(InstallerConfig.WorkDir);
            var zip = Path.Combine(InstallerConfig.WorkDir, "4leaf.zip");
            if (File.Exists(zip) && new FileInfo(zip).Length == InstallerConfig.ClientZipSize)
            {
                log("이미 받은 설치본을 확인합니다...");
                if (await Task.Run(() => Sha1(zip), ct) == InstallerConfig.ClientZipSha1)
                {
                    progress.Report((InstallerConfig.ClientZipSize, InstallerConfig.ClientZipSize));
                    log("이미 받은 설치본을 그대로 씁니다.");
                    return zip;
                }
                File.Delete(zip);
            }

            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            log("내려받는 중: " + InstallerConfig.ClientZipUrl);
            var part = zip + ".part";
            using (var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = Timeout.InfiniteTimeSpan })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("4LEAF-Installer/1.0");
                using (var resp = await http.GetAsync(InstallerConfig.ClientZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? InstallerConfig.ClientZipSize;
                    using (var src = await resp.Content.ReadAsStreamAsync())
                    using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                    {
                        var buf = new byte[1 << 16];
                        long done = 0, lastReport = 0;
                        int n;
                        while ((n = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                        {
                            await dst.WriteAsync(buf, 0, n, ct);
                            done += n;
                            if (done - lastReport > 256 * 1024 || done == total) { progress.Report((done, total)); lastReport = done; }
                        }
                        progress.Report((done, total));
                    }
                }
            }

            log("받은 파일을 확인합니다(SHA1)...");
            var sha1 = await Task.Run(() => Sha1(part), ct);
            if (sha1 != InstallerConfig.ClientZipSha1)
            {
                File.Delete(part);
                throw new InvalidDataException($"받은 파일이 archive.org 원본과 다릅니다(SHA1 {sha1}). 다시 시도해 주세요.");
            }
            File.Move(part, zip);
            log("내려받기 완료 (" + (InstallerConfig.ClientZipSize / 1024 / 1024) + "MB, SHA1 일치)");
            return zip;
        }

        /// <summary>zip 을 풀고 Setup.exe 경로를 돌려준다.</summary>
        public static async Task<string> ExtractClientAsync(string zip, Action<string> log)
        {
            var dir = Path.Combine(InstallerConfig.WorkDir, "setup");
            log("압축을 푸는 중: " + dir);
            await Task.Run(() =>
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                ZipFile.ExtractToDirectory(zip, dir);
            });
            var setup = Directory.GetFiles(dir, "setup.exe", SearchOption.AllDirectories)
                .OrderBy(p => p.Length).FirstOrDefault();
            if (setup == null) throw new FileNotFoundException("압축 안에 Setup.exe 가 없습니다.");
            log("압축 풀기 완료");
            return setup;
        }

        public static void RunSetup(string setupExe, Action<string> log)
        {
            log("원본 설치 프로그램을 실행합니다: " + setupExe);
            Process.Start(new ProcessStartInfo(setupExe)
            {
                WorkingDirectory = Path.GetDirectoryName(setupExe),
                UseShellExecute = true,
            })?.Dispose();
        }

        // ───────────── 2단계: 패치 ─────────────

        /// <summary>servers.ini 를 넣고 WinCore.dll 을 패치한다(원본은 WinCore_old.dll 로 이름을 바꿔 보관).</summary>
        public static void Patch(string gameDir, string host, Action<string> log)
        {
            if (!IsGameDir(gameDir)) throw new DirectoryNotFoundException($"4LEAF 설치 폴더가 아닙니다(4Leaf.exe, WinCore.dll 필요): {gameDir}");
            if (!IsValidHost(host)) throw new ArgumentException($"접속 서버 주소가 올바르지 않습니다(IPv4 예: 127.0.0.1): {host}");
            if (IsGameRunning(gameDir)) throw new InvalidOperationException("4LEAF 가 실행 중입니다. 게임을 끈 뒤 다시 패치하세요.");

            // WinCore.dll 판부터 확인한다(모르는 판이면 아무 파일도 건드리지 않는다)
            var dll = Path.Combine(gameDir, WinCore);
            var dllOld = Path.Combine(gameDir, WinCoreOld);
            var sha = Sha256(dll);
            if (sha != WinCorePatch.PatchedSha256 && sha != WinCorePatch.OriginalSha256)
                throw new InvalidDataException(
                    "이 WinCore.dll 은 패치할 수 있는 판(2003-01-21, 73,778 바이트)이 아닙니다.\n" +
                    $"SHA256 {sha}, 크기 {new FileInfo(dll).Length:N0} 바이트.\n" +
                    "설치가 아직 끝나지 않았거나, 설치본의 판이 다를 수 있습니다. 아무 파일도 바꾸지 않았습니다.");

            // servers.ini
            var ini = Path.Combine(gameDir, ServersIni);
            var iniOld = Path.Combine(gameDir, ServersIniOld);
            var iniText = ServersIniText(host);
            if (File.Exists(ini) && !File.Exists(iniOld) && File.ReadAllText(ini, Encoding.ASCII) != iniText)
            {
                File.Copy(ini, iniOld);
                log("기존 servers.ini 를 servers_old.ini 로 보관했습니다.");
            }
            File.WriteAllText(ini, iniText, Encoding.ASCII);
            log($"servers.ini 를 넣었습니다 (접속 서버 {host.Trim()}).");

            // WinCore.dll
            if (sha == WinCorePatch.PatchedSha256)
            {
                log("WinCore.dll 은 이미 패치되어 있습니다.");
                return;
            }

            var patched = WinCorePatch.Apply(File.ReadAllBytes(dll));
            var tmp = dll + ".tmp";
            File.WriteAllBytes(tmp, patched);
            if (Sha256(tmp) != WinCorePatch.PatchedSha256)
            {
                File.Delete(tmp);
                throw new InvalidDataException("패치 결과가 예상과 다릅니다. 원본은 그대로 두었습니다.");
            }
            if (File.Exists(dllOld))
            {
                // 예전 백업이 원본이 아니면 덮어쓰지 않고 다른 이름으로 비켜 둔다
                if (Sha256(dllOld) != WinCorePatch.OriginalSha256)
                {
                    var aside = Path.Combine(gameDir, $"WinCore_old.{DateTime.Now:yyyyMMddHHmmss}.dll");
                    File.Move(dllOld, aside);
                    log($"기존 WinCore_old.dll 을 {Path.GetFileName(aside)} 로 옮겼습니다.");
                }
                else File.Delete(dllOld);
            }
            File.Move(dll, dllOld);
            File.Move(tmp, dll);
            log("원래 WinCore.dll 을 WinCore_old.dll 로 바꾸고 패치한 WinCore.dll 을 넣었습니다.");
        }

        // ───────────── 3단계: 확인 ─────────────

        public static List<CheckItem> Verify(string gameDir, string host, bool fixShortcut, Action<string> log)
        {
            var items = new List<CheckItem>();
            items.Add(new CheckItem(File.Exists(Path.Combine(gameDir, GameExe)), $"게임 실행 파일 {GameExe}"));

            var ini = Path.Combine(gameDir, ServersIni);
            bool iniOk = File.Exists(ini) && File.ReadAllText(ini, Encoding.ASCII) == ServersIniText(host);
            items.Add(new CheckItem(iniOk, $"servers.ini → 접속 서버 {host.Trim()}"));

            var dll = Path.Combine(gameDir, WinCore);
            bool dllOk = File.Exists(dll) && Sha256(dll) == WinCorePatch.PatchedSha256;
            items.Add(new CheckItem(dllOk, "WinCore.dll 패치 적용 (SHA256 일치)"));

            var dllOld = Path.Combine(gameDir, WinCoreOld);
            bool oldOk = File.Exists(dllOld) && Sha256(dllOld) == WinCorePatch.OriginalSha256;
            items.Add(new CheckItem(oldOk, "원본을 WinCore_old.dll 로 보관"));

            var lnk = FindShortcut();
            if (lnk == null && fixShortcut)
            {
                try { lnk = CreateShortcut(gameDir); log("바탕화면 바로가기가 없어 새로 만들었습니다: " + lnk); }
                catch (Exception e) { log("바로가기를 만들지 못했습니다: " + e.Message); }
            }
            items.Add(new CheckItem(lnk != null, $"바탕화면 바로가기 '{InstallerConfig.ShortcutName}'"));
            return items;
        }

        private static IEnumerable<string> DesktopDirs() => new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        }.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d));

        public static string FindShortcut()
        {
            foreach (var d in DesktopDirs())
            {
                var exact = Path.Combine(d, InstallerConfig.ShortcutName + ".lnk");
                if (File.Exists(exact)) return exact;
                var any = Directory.GetFiles(d, "*.lnk").FirstOrDefault(f =>
                    Path.GetFileNameWithoutExtension(f).IndexOf("4Leaf Browser", StringComparison.OrdinalIgnoreCase) >= 0);
                if (any != null) return any;
            }
            return null;
        }

        public static string CreateShortcut(string gameDir)
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var path = Path.Combine(desktop, InstallerConfig.ShortcutName + ".lnk");
            var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell 을 쓸 수 없습니다.");
            dynamic shell = Activator.CreateInstance(shellType);
            try
            {
                dynamic s = shell.CreateShortcut(path);
                s.TargetPath = Path.Combine(gameDir, GameExe);
                s.WorkingDirectory = gameDir;
                s.IconLocation = Path.Combine(gameDir, GameExe) + ",0";
                s.Save();
            }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
            return path;
        }
    }
}
