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

        /// <summary>서버 설치 방법이 있는 소개 페이지.</summary>
        public const string ServerGuideUrl = "https://jibong614.github.io/4LEAF/#install";

        public static string DefaultGameDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "4LEAF");

        public static string WorkDir => Path.Combine(Path.GetTempPath(), "4LEAF-Installer");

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
        public const string GameExe = "4Leaf.exe";

        // ───────────── 공통 ─────────────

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
            if (setup == null) throw new FileNotFoundException("압축 안에 Setup.exe가 없습니다.");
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

        // ───────────── 2·3단계: 런처에 맡긴다 ─────────────

        public const string LauncherExe = "4Leaf.Launcher.exe";

        /// <summary>게임 폴더에 런처를 넣고 패치, 접속 서버, 바탕화면 바로가기를 맡긴다. 이미 있는 런처가 더 새 판이면 그대로 쓴다.</summary>
        public static List<CheckItem> Install(string gameDir, bool graphicsFix, bool shortcut, Action<string> log)
        {
            if (!IsGameDir(gameDir)) throw new DirectoryNotFoundException($"4LEAF 설치 폴더가 아닙니다(4Leaf.exe, WinCore.dll 필요): {gameDir}");
            if (IsGameRunning(gameDir)) throw new InvalidOperationException("4LEAF가 실행 중입니다. 게임을 끈 뒤 [런처 넣기]를 다시 누르세요.");
            PutLauncher(gameDir, log);
            return RunLauncher(gameDir, "--install --graphics " + (graphicsFix ? "1" : "0") + (shortcut ? "" : " --no-shortcut"), log);
        }

        public static List<CheckItem> Verify(string gameDir, bool shortcut, Action<string> log) =>
            RunLauncher(gameDir, "--check" + (shortcut ? "" : " --no-shortcut"), log);

        private static void PutLauncher(string gameDir, Action<string> log)
        {
            var path = Path.Combine(gameDir, LauncherExe);
            var tmp = path + ".tmp";
            using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream(LauncherExe))
            using (var f = File.Create(tmp)) s.CopyTo(f);
            try
            {
                var mine = new Version(FileVersionInfo.GetVersionInfo(tmp).FileVersion);
                if (File.Exists(path) && Version.TryParse(FileVersionInfo.GetVersionInfo(path).FileVersion, out var there) && there > mine)
                {
                    log($"더 새 런처({there})가 있어 그대로 씁니다.");
                    return;
                }
                File.Copy(tmp, path, true);
                log($"런처를 넣었습니다: {LauncherExe} {mine}");
            }
            finally { File.Delete(tmp); }
        }

        private static List<CheckItem> RunLauncher(string gameDir, string arguments, Action<string> log)
        {
            var items = new List<CheckItem>();
            string error = null;
            using (var p = new Process())
            {
                p.StartInfo = new ProcessStartInfo(Path.Combine(gameDir, LauncherExe), arguments)
                {
                    WorkingDirectory = gameDir,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = Encoding.UTF8,
                };
                p.Start();
                string line;
                while ((line = p.StandardOutput.ReadLine()) != null)
                {
                    log(line);
                    if (line.StartsWith("[확인] ")) items.Add(new CheckItem(true, line.Substring(5)));
                    else if (line.StartsWith("[문제] ")) items.Add(new CheckItem(false, line.Substring(5)));
                    else if (line.StartsWith("[오류] ")) error = line.Substring(5);
                }
                p.WaitForExit();
                if (error != null) throw new InvalidOperationException(error);
                if (items.Count == 0) throw new InvalidOperationException($"런처가 결과를 돌려주지 않았습니다(종료 코드 {p.ExitCode}).");
            }
            return items;
        }
    }
}
