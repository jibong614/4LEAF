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

        /// <summary>
        /// 주사위 게임 화면 보정: 공개 DirectDraw 대체 프로그램 cnc-ddraw(MIT, https://github.com/FunkyFr3sh/cnc-ddraw) 공식 배포본.
        /// Dice.dll 은 800x600 16비트 전체 화면을 요구해 요즘 Windows 에서는 오류 창과 함께 색이 깨진다. 이 판으로 실클라를 확인했다.
        /// </summary>
        public const string CncDdrawVersion = "v7.1.0.0";
        public const string CncDdrawZipUrl = "https://github.com/FunkyFr3sh/cnc-ddraw/releases/download/v7.1.0.0/cnc-ddraw.zip";
        public const long CncDdrawZipSize = 2688079;
        public const string CncDdrawZipSha256 = "0B13AB89A64C9918189B1DADD449EF6ED3CB3B7B19CABD96D8ADBD95505BB908";
        public const string CncDdrawDllSha256 = "85E0F7D530DFDA134793A57CB3E76B0287DCC96892EE57162DD68F47283B03A9";

        /// <summary>
        /// ddraw.ini [ddraw] 에 넣는 값. hook=2(Detours)가 꼭 필요하다: Dice.dll 은 UPX 압축이라 기본값(hook=4, 가져오기 표 후킹)으로는
        /// GetClientRect/ClientToScreen 을 잡지 못해 그림이 창 시작 위치만큼 밀려 그려진다.
        /// </summary>
        public static readonly (string Key, string Value)[] CncDdrawSettings =
        {
            ("windowed", "true"),
            ("maintas", "true"),
            ("hook", "2"),
        };
    }

    /// <summary>
    /// 원본 WinCore.dll(2003-01-21 판, 73,778 바이트)에 로컬 접속용 수정을 적용한다.
    /// Server/tools/client-patch/Patch-WinCore.ps1 과 같은 표이며, 수정본 파일은 배포하지 않는다.
    /// </summary>
    internal static class WinCorePatch
    {
        public const string OriginalSha256 = "3A1EF6C02FA961DFF3E14AFB061989CFAEE6DF5BAA16934D93E22A2FE9664FBC";
        public static readonly string[] PrevPatchedSha256s =
        {
            "C92217A62564BEB3C2A0A9AA308802F9A3B304313343101AF1B681A6ACB326C8",
            "79FD3F0185092EE4C3EFDBF641FAA54EFF0795B726C8CF512BAF6C7FA7C3BE93",
        };
        public const string PatchedSha256 = "77057A83B6BA4F1D2F839A9FB502ED2568358151240870B1571E5D6D239B4B7A";

        // (파일 오프셋, 원래 바이트, 바꿀 바이트)
        private static readonly (int Offset, string Old, string New)[] Table =
        {
            // 섹션 헤더: .text 가상 크기 0x7232 → 0x7400, .data 가상 크기 0x1544 → 0x2000
            (0x1E8, "3272", "0074"),
            (0x238, "4415", "0020"),
            // 0x2488 DWindow::DefWindowProc 에서 WM_IME_STARTCOMPOSITION~WM_IME_COMPOSITION(0x10D~0x10F) 차단 + 0x281 기본 조합창 비트 제거
            (0x2488, "8B46088B4E048B16", "E9735E0000909090"),
            // 0x24C0, 0x2530 함수를 .text 끝 빈 공간의 코드로 돌린다
            (0x24C0, "81ECF8030000", "E97B5D000090"),
            (0x2530, "8B4424046AEB50FF1554920021C3", "E98B5D0000909090909090909090"),
            (0x8240, new string('0', 106 * 2),
                "565753E8000000005B81C3B89300008D93000A00008B4C241085C9743F8BF333FF8B063BC1742485C0750685FF75028BFE83C6083BF272E98B44241485C0741C85FF7418890F894704EB118B44241485C07506C706000000008946045B5F5E81ECF8030000E91CA2FFFF"),
            (0x82C0, new string('0', 45 * 2),
                "8B4C240485C9741EE8000000005A81C2339300008D82000A0000390A740B83C2083BD072F59033C0C38B4204C3"),
            (0x8300, new string('0', 49 * 2),
                "8B46088B4E048B1681FA0D010000720881FA0F010000761281FA81020000750525FFFFFF7FE966A1FFFF31C05F5EC20400"),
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

    /// <summary>
    /// 원본 4Leaf.dll 에 캐릭터 닉네임 표시 패치 및 메인 메시지 루프 입력 지연(Windows 10/11 IME) 보정을 적용한다.
    /// Server/tools/client-patch/Patch-4Leaf.ps1 과 같은 표이며, 수정본 파일은 배포하지 않는다.
    /// </summary>
    internal static class FourLeafDllPatch
    {
        public const string OriginalSha256 = "A784158C04E5BF1EFCAAF67A2889F62D966CCC123A1FE2903961E9EDAB6E6234";
        public static readonly string[] PrevPatchedSha256s =
        {
            "7260541BB5A30AC8D2C7995A05F880985AD854AC0C0754C9DB86762D57A17454",
        };
        public const string PatchedSha256 = "8AD242A2C6EF5225FF17591D884551D7BA7BC8CAB56D2F3367A3AE9DD313F48F";

        private static readonly (int Offset, string Old, string New)[] Table =
        {
            (0x200, "3AE4", "00E5"),
            (0x12AE, "6A016A006A00", "E9EDE10A0090"),
            (0x27C8A, "E88113FEFF", "E8B1770800"),
            (0xAF440, new string('0', 91 * 2),
                "FF742408FF742408E8C39BF5FF56578DB5D1FEFFFF8DBD94FEFFFF31C98A040E84C074283C81721983F90D771F8A540E0184D2741788040F88540F0183C102EBDC83F90F730688040F41EBD1C6040F004183F91072F65F5EC20800"),
            (0xAF4A0, new string('0', 89 * 2),
                "C745D4400000006A016A006A008D4DB46A0051FFD685C07436837DB81274358B55B452FFD783C40485C0740F8B108D4DB45189C1FF520884C0750F8D55B452FFD38D45B450E8EAA3FFFFFF4DD475B8E9FE1DF5FFE9441EF5FF"),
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

    /// <summary>원본 Lime.dll 에 한글 IME 조합 종료 시 잘못된 버퍼를 읽는 문제의 보정 패치를 적용한다.</summary>
    internal static class LimeDllPatch
    {
        public const string OriginalSha256 = "871B212EB7F6EDBD0CC60D4A7E8D86B38BADB036F5022CCEDE4DD09B9BA36A02";
        public const string PatchedSha256 = "DF2F1DAA08E0EAC26BCB28D8C1A7156A951424119F67F4260FCD9BD4CC31921C";
        private static readonly byte[] Guard =
        {
            0x39,0xAE,0x58,1,0,0, 0x0F,0x87,0x73,2,0xFE,0xFF,
            0x83,0xBE,0x58,1,0,0,2, 0x73,6, 0xC7,0,0,0,0,0,
            0x8B,0, 0x81,0x7C,0x24,0x30,0,8,0,0, 0x0F,0x85,0x6A,2,0xFE,0xFF,
            0xE9,0x49,1,0xFE,0xFF
        };

        public static byte[] Apply(byte[] original)
        {
            if (original.Length < 0x34340 + Guard.Length) throw new InvalidDataException("Lime.dll 크기가 예상보다 작습니다.");
            var bytes = (byte[])original.Clone();
            bytes[0x144A4] = 0xB8;
            new byte[] { 0xE9,0x88,0xFE,0x01,0,0x90 }.CopyTo(bytes, 0x144B3);
            Guard.CopyTo(bytes, 0x34340);
            BitConverter.GetBytes(0x34340 + Guard.Length - 0x1000).CopyTo(bytes, 0x208);
            return bytes;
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
        public const string FourLeafDll = "4Leaf.dll";
        public const string FourLeafDllOld = "4Leaf_old.dll";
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

        /// <summary>접속 설정과 WinCore, 4Leaf, Lime 호환성 패치를 적용한다.</summary>
        public static void Patch(string gameDir, string host, Action<string> log)
        {
            if (!IsGameDir(gameDir)) throw new DirectoryNotFoundException($"4LEAF 설치 폴더가 아닙니다(4Leaf.exe, WinCore.dll 필요): {gameDir}");
            if (!IsValidHost(host)) throw new ArgumentException($"접속 서버 주소가 올바르지 않습니다(IPv4 예: 127.0.0.1): {host}");
            if (IsGameRunning(gameDir)) throw new InvalidOperationException("4LEAF 가 실행 중입니다. 게임을 끈 뒤 다시 패치하세요.");

            // WinCore.dll 판부터 확인한다(모르는 판이면 아무 파일도 건드리지 않는다)
            var dll = Path.Combine(gameDir, WinCore);
            var dllOld = Path.Combine(gameDir, WinCoreOld);
            var sha = Sha256(dll);
            bool upgradeFromPrev = WinCorePatch.PrevPatchedSha256s.Contains(sha) && File.Exists(dllOld) && Sha256(dllOld) == WinCorePatch.OriginalSha256;
            if (sha != WinCorePatch.PatchedSha256 && sha != WinCorePatch.OriginalSha256 && !upgradeFromPrev)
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
            }
            else
            {
                var patched = WinCorePatch.Apply(File.ReadAllBytes(upgradeFromPrev ? dllOld : dll));
                var tmp = dll + ".tmp";
                File.WriteAllBytes(tmp, patched);
                if (Sha256(tmp) != WinCorePatch.PatchedSha256)
                {
                    File.Delete(tmp);
                    throw new InvalidDataException("패치 결과가 예상과 다릅니다. 원본은 그대로 두었습니다.");
                }
                if (upgradeFromPrev)
                {
                    File.Delete(dll);
                    File.Move(tmp, dll);
                    log("WinCore.dll 을 최신 패치(IME 조합창 보정 포함)로 업데이트했습니다.");
                }
                else
                {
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
            }

            // 4Leaf.dll (캐릭터 닉네임 표시 + 입력 지연 보정 패치)
            var flDll = Path.Combine(gameDir, FourLeafDll);
            var flOld = Path.Combine(gameDir, FourLeafDllOld);
            if (File.Exists(flDll))
            {
                var flSha = Sha256(flDll);
                bool flUpgrade = FourLeafDllPatch.PrevPatchedSha256s.Contains(flSha) && File.Exists(flOld) && Sha256(flOld) == FourLeafDllPatch.OriginalSha256;
                if (flSha == FourLeafDllPatch.PatchedSha256)
                {
                    log("4Leaf.dll 은 이미 패치되어 있습니다.");
                }
                else if (flSha == FourLeafDllPatch.OriginalSha256 || flUpgrade)
                {
                    var flPatched = FourLeafDllPatch.Apply(File.ReadAllBytes(flUpgrade ? flOld : flDll));
                    var flTmp = flDll + ".tmp";
                    File.WriteAllBytes(flTmp, flPatched);
                    if (Sha256(flTmp) != FourLeafDllPatch.PatchedSha256)
                    {
                        File.Delete(flTmp);
                        throw new InvalidDataException("4Leaf.dll 패치 결과가 예상과 다릅니다. 원본은 그대로 두었습니다.");
                    }
                    if (flUpgrade)
                    {
                        File.Delete(flDll);
                        File.Move(flTmp, flDll);
                        log("4Leaf.dll 을 최신 패치(닉네임 표시 + 한글 입력 속도 보정)로 업데이트했습니다.");
                    }
                    else
                    {
                        if (File.Exists(flOld))
                        {
                            if (Sha256(flOld) != FourLeafDllPatch.OriginalSha256)
                            {
                                var aside = Path.Combine(gameDir, $"4Leaf_old.{DateTime.Now:yyyyMMddHHmmss}.dll");
                                File.Move(flOld, aside);
                                log($"기존 4Leaf_old.dll 을 {Path.GetFileName(aside)} 로 옮겼습니다.");
                            }
                            else File.Delete(flOld);
                        }
                        File.Move(flDll, flOld);
                        File.Move(flTmp, flDll);
                        log("원래 4Leaf.dll 을 4Leaf_old.dll 로 바꾸고 패치한 4Leaf.dll 을 넣었습니다.");
                    }
                }
                else
                {
                    log($"4Leaf.dll 이 알려진 원본과 달라 패치를 건너뛰었습니다 (SHA256 {flSha}).");
                }
            }

            // Lime.dll 한글 IME 조합 처리 보정
            var limeDll = Path.Combine(gameDir, "Lime.dll");
            var limeOld = limeDll + ".orig";
            if (File.Exists(limeDll))
            {
                var limeSha = Sha256(limeDll);
                if (limeSha == LimeDllPatch.PatchedSha256)
                    log("Lime.dll 한글 입력 패치가 이미 적용되어 있습니다.");
                else if (limeSha == LimeDllPatch.OriginalSha256)
                {
                    if (File.Exists(limeOld) && Sha256(limeOld) != LimeDllPatch.OriginalSha256)
                    {
                        var aside = Path.Combine(gameDir, $"Lime_old.{DateTime.Now:yyyyMMddHHmmss}.dll");
                        File.Move(limeOld, aside);
                        log($"기존 Lime.dll.orig 를 {Path.GetFileName(aside)} 로 옮겼습니다.");
                    }
                    if (!File.Exists(limeOld)) File.Copy(limeDll, limeOld);
                    var limeTmp = limeDll + ".tmp";
                    File.WriteAllBytes(limeTmp, LimeDllPatch.Apply(File.ReadAllBytes(limeOld)));
                    if (Sha256(limeTmp) != LimeDllPatch.PatchedSha256)
                    {
                        File.Delete(limeTmp);
                        throw new InvalidDataException("Lime.dll 패치 결과가 예상과 다릅니다. 원본은 그대로 두었습니다.");
                    }
                    File.Replace(limeTmp, limeDll, null);
                    log("Lime.dll 한글 입력 패치를 적용했습니다. (원본 백업: Lime.dll.orig)");
                }
                else log($"Lime.dll 이 알려진 원본과 달라 패치를 건너뛰었습니다 (SHA256 {limeSha}).");
            }
        }

        // ───────────── 2단계(선택): 주사위 게임 화면 보정 cnc-ddraw ─────────────

        public const string DdrawDll = "ddraw.dll";
        public const string DdrawIni = "ddraw.ini";
        public const string DdrawDllOld = "ddraw_old.dll";
        public const string DdrawIniOld = "ddraw_old.ini";

        /// <summary>cnc-ddraw 공식 배포 zip 을 받는다. 이미 받은 파일이 SHA256 까지 맞으면 다시 받지 않는다.</summary>
        public static async Task<string> DownloadCncDdrawAsync(Action<string> log, CancellationToken ct)
        {
            Directory.CreateDirectory(InstallerConfig.WorkDir);
            var zip = Path.Combine(InstallerConfig.WorkDir, "cnc-ddraw-" + InstallerConfig.CncDdrawVersion + ".zip");
            if (File.Exists(zip) && Sha256(zip) == InstallerConfig.CncDdrawZipSha256)
            {
                log("이미 받은 cnc-ddraw 를 그대로 씁니다.");
                return zip;
            }

            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            log("내려받는 중: " + InstallerConfig.CncDdrawZipUrl);
            var part = zip + ".part";
            using (var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromMinutes(5) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("4LEAF-Installer/1.0");
                using (var resp = await http.GetAsync(InstallerConfig.CncDdrawZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    using (var src = await resp.Content.ReadAsStreamAsync())
                    using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                        await src.CopyToAsync(dst, 1 << 16, ct);
                }
            }
            var sha = Sha256(part);
            if (sha != InstallerConfig.CncDdrawZipSha256)
            {
                File.Delete(part);
                throw new InvalidDataException($"받은 cnc-ddraw 가 확인한 배포본({InstallerConfig.CncDdrawVersion})과 다릅니다(SHA256 {sha}). 다시 시도해 주세요.");
            }
            if (File.Exists(zip)) File.Delete(zip);
            File.Move(part, zip);
            log($"cnc-ddraw {InstallerConfig.CncDdrawVersion} 내려받기 완료 (SHA256 일치)");
            return zip;
        }

        /// <summary>
        /// 게임 폴더에 ddraw.dll 과 ddraw.ini 를 넣는다. 다른 ddraw.dll 이 있으면 ddraw_old.dll 로 비켜 둔다.
        /// ddraw.ini 에 이미 필요한 값이 들어 있으면(창 크기 등 cnc-ddraw 가 저장한 값 포함) 그대로 둔다.
        /// </summary>
        public static void InstallCncDdraw(string gameDir, string zipPath, Action<string> log)
        {
            if (!IsGameDir(gameDir)) throw new DirectoryNotFoundException($"4LEAF 설치 폴더가 아닙니다: {gameDir}");
            if (IsGameRunning(gameDir)) throw new InvalidOperationException("4LEAF 가 실행 중입니다. 게임을 끈 뒤 다시 패치하세요.");

            byte[] dllBytes;
            string iniText;
            using (var z = ZipFile.OpenRead(zipPath))
            {
                var dllEntry = z.Entries.FirstOrDefault(e => e.FullName.Equals(DdrawDll, StringComparison.OrdinalIgnoreCase))
                    ?? throw new FileNotFoundException("cnc-ddraw 압축 안에 ddraw.dll 이 없습니다.");
                var iniEntry = z.Entries.FirstOrDefault(e => e.FullName.Equals(DdrawIni, StringComparison.OrdinalIgnoreCase))
                    ?? throw new FileNotFoundException("cnc-ddraw 압축 안에 ddraw.ini 가 없습니다.");
                using (var s = dllEntry.Open()) using (var m = new MemoryStream()) { s.CopyTo(m); dllBytes = m.ToArray(); }
                using (var s = iniEntry.Open()) using (var r = new StreamReader(s, Encoding.UTF8)) iniText = r.ReadToEnd();
            }
            using (var h = SHA256.Create())
                if (ToHex(h.ComputeHash(dllBytes)) != InstallerConfig.CncDdrawDllSha256)
                    throw new InvalidDataException("cnc-ddraw 의 ddraw.dll 이 확인한 판과 다릅니다. 아무 파일도 바꾸지 않았습니다.");

            // ddraw.dll
            var dll = Path.Combine(gameDir, DdrawDll);
            if (File.Exists(dll) && Sha256(dll) == InstallerConfig.CncDdrawDllSha256)
                log("ddraw.dll(cnc-ddraw)은 이미 들어 있습니다.");
            else
            {
                if (File.Exists(dll))
                {
                    var aside = Path.Combine(gameDir, File.Exists(Path.Combine(gameDir, DdrawDllOld)) ? $"ddraw_old.{DateTime.Now:yyyyMMddHHmmss}.dll" : DdrawDllOld);
                    File.Move(dll, aside);
                    log($"기존 ddraw.dll 을 {Path.GetFileName(aside)} 로 옮겼습니다.");
                }
                var tmp = dll + ".tmp";
                File.WriteAllBytes(tmp, dllBytes);
                File.Move(tmp, dll);
                log($"ddraw.dll(cnc-ddraw {InstallerConfig.CncDdrawVersion})을 넣었습니다.");
            }

            // ddraw.ini
            var ini = Path.Combine(gameDir, DdrawIni);
            if (File.Exists(ini) && CncDdrawIniOk(File.ReadAllText(ini, Encoding.UTF8)))
            {
                log("ddraw.ini 는 이미 창 모드 설정입니다.");
                return;
            }
            if (File.Exists(ini))
            {
                var iniOld = Path.Combine(gameDir, DdrawIniOld);
                if (!File.Exists(iniOld)) { File.Copy(ini, iniOld); log("기존 ddraw.ini 를 ddraw_old.ini 로 보관했습니다."); }
            }
            File.WriteAllText(ini, ConfigureCncDdrawIni(iniText), new UTF8Encoding(false));
            log("ddraw.ini 를 넣었습니다 (" + string.Join(", ", InstallerConfig.CncDdrawSettings.Select(s => s.Key + "=" + s.Value)) + ").");
        }

        /// <summary>[ddraw] 부분(첫 구역)에서 키 값을 바꾼다. 없는 키는 구역 머리 바로 아래에 넣는다.</summary>
        public static string ConfigureCncDdrawIni(string text)
        {
            var nl = text.Contains("\r\n") ? "\r\n" : "\n";
            var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
            int head = lines.FindIndex(l => l.Trim().Equals("[ddraw]", StringComparison.OrdinalIgnoreCase));
            if (head < 0) { lines.Insert(0, "[ddraw]"); head = 0; }
            int end = lines.FindIndex(head + 1, l => l.TrimStart().StartsWith("["));
            if (end < 0) end = lines.Count;
            foreach (var (key, value) in InstallerConfig.CncDdrawSettings)
            {
                int at = -1;
                for (int i = head + 1; i < end; i++)
                    if (lines[i].TrimStart().StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)) { at = i; break; }
                if (at >= 0) lines[at] = key + "=" + value;
                else { lines.Insert(head + 1, key + "=" + value); end++; }
            }
            return string.Join(nl, lines);
        }

        /// <summary>[ddraw] 부분에 필요한 값이 모두 들어 있는가.</summary>
        public static bool CncDdrawIniOk(string text)
        {
            string section = null;
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                var l = raw.Trim();
                if (l.StartsWith("[")) { section = l; continue; }
                if (!string.Equals(section, "[ddraw]", StringComparison.OrdinalIgnoreCase) || l.StartsWith(";")) continue;
                int eq = l.IndexOf('=');
                if (eq > 0 && !found.ContainsKey(l.Substring(0, eq).Trim())) found[l.Substring(0, eq).Trim()] = l.Substring(eq + 1).Trim();
            }
            return InstallerConfig.CncDdrawSettings.All(s => found.TryGetValue(s.Key, out var v) && v.Equals(s.Value, StringComparison.OrdinalIgnoreCase));
        }

        // ───────────── 3단계: 확인 ─────────────

        public static List<CheckItem> Verify(string gameDir, string host, bool fixShortcut, Action<string> log, bool graphicsFix = false)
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

            var flDll = Path.Combine(gameDir, FourLeafDll);
            bool flOk = File.Exists(flDll) && Sha256(flDll) == FourLeafDllPatch.PatchedSha256;
            items.Add(new CheckItem(flOk, "4Leaf.dll 닉네임 패치 적용 (SHA256 일치)"));

            var limeDll = Path.Combine(gameDir, "Lime.dll");
            items.Add(new CheckItem(File.Exists(limeDll) && Sha256(limeDll) == LimeDllPatch.PatchedSha256,
                "Lime.dll 한글 입력 패치 적용 (SHA256 일치)"));
            var limeOld = limeDll + ".orig";
            items.Add(new CheckItem(File.Exists(limeOld) && Sha256(limeOld) == LimeDllPatch.OriginalSha256,
                "Lime.dll 원본 백업 (SHA256 일치)"));

            if (graphicsFix)
            {
                var ddll = Path.Combine(gameDir, DdrawDll);
                items.Add(new CheckItem(File.Exists(ddll) && Sha256(ddll) == InstallerConfig.CncDdrawDllSha256,
                    $"주사위 게임 화면 보정 ddraw.dll (cnc-ddraw {InstallerConfig.CncDdrawVersion}, SHA256 일치)"));
                var dini = Path.Combine(gameDir, DdrawIni);
                items.Add(new CheckItem(File.Exists(dini) && CncDdrawIniOk(File.ReadAllText(dini, Encoding.UTF8)),
                    "ddraw.ini 창 모드 설정 (windowed, maintas, hook=2)"));
            }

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
