using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FourLeafServer;

namespace FourLeafManager;

internal enum ServerState { Stopped, Building, Starting, Running, Stopping, Restoring, External }

/// <summary>
/// 서버 프로세스(FourLeafServer.exe)를 켜고 끄고 상태를 읽는다. 서버는 별도 프로세스라서 관리 프로그램을 다시 켜도
/// 관리 파이프로 다시 이어진다(배치 파일로 켠 서버도 같은 방식으로 잡힌다). 모든 멤버는 UI 스레드에서 부른다.
/// </summary>
internal sealed partial class ServerController
{
    private const string ExeName = "FourLeafServer";
    private long _logSeq;
    private int _logPid;
    private int? _activePort;
    private Task? _poll;
    private int? _restartPid; // 예고대로 꺼진 서버. 완전히 끝나면 다시 켠다

    public ServerController()
    {
        RootDir = FindRoot();
        Settings = LoadSettings();
    }

    /// <summary>4Leaf.exe 와 Server 폴더가 있는 곳.</summary>
    public string RootDir { get; }
    public string ServerDir => Path.Combine(RootDir, "Server");
    public string SettingsPath => Path.Combine(ServerDir, ServerSettings.FileName);
    /// <summary>게임을 켤 때 실행할 파일. 업데이트와 소리 수정을 맡는 런처가 있으면 런처다.</summary>
    public string GameExe
    {
        get
        {
            string dir = File.Exists(Path.Combine(RootDir, "4Leaf.exe")) ? RootDir : ClientDir; // 완성본은 게임과 다른 폴더에 있을 수 있다
            return Path.Combine(dir, "4Leaf.Launcher.exe") is var launcher && File.Exists(launcher) ? launcher : Path.Combine(dir, "4Leaf.exe");
        }
    }
    private string Project => Path.Combine(ServerDir, "FourLeafServer.csproj");
    /// <summary>소스 없이 받은 완성본(Server\package.ps1)인지. 빌드할 것이 없고 서버 실행 파일은 Server 폴더에 바로 있다.</summary>
    public bool Packaged => !File.Exists(Project) && File.Exists(PackagedExe);
    private string PackagedExe => Path.Combine(ServerDir, ExeName + ".exe");
    private string ServerExe => Packaged ? PackagedExe : Path.Combine(ServerDir, "bin", "Release", "net10.0", ExeName + ".exe");
    /// <summary>게임 폴더(DBInfo.pak 이 있는 곳). 설정하지 않았으면 이 폴더다.</summary>
    public string ClientDir => Settings.ClientDir ?? RootDir;

    public ServerSettings Settings { get; private set; }
    public int ConfiguredPort => Settings.Port ?? ServerSettings.DefaultPort;
    public ServerState State { get; private set; } = ServerState.Stopped;
    public AdminSnapshot? Snapshot { get; private set; }
    public bool Busy => State is ServerState.Building or ServerState.Starting or ServerState.Stopping or ServerState.Restoring;

    public event Action? Changed;
    public event Action<IReadOnlyList<AdminLogLine>>? LogReceived;
    /// <summary>예고한 점검으로 꺼진 서버를 다시 켰다. 켜지 못했으면 이유가 온다.</summary>
    public event Action<string?>? PlannedRestart;

    private static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Server", "FourLeafServer.csproj")) || File.Exists(Path.Combine(d.FullName, "Server", ExeName + ".exe"))) return d.FullName;
        return AppContext.BaseDirectory;
    }

    private ServerSettings LoadSettings()
    {
        try { return ServerSettings.Load(SettingsPath); }
        catch (Exception ex) { SettingsError = $"설정 파일을 읽지 못해 기본값을 씁니다: {ex.Message}"; return new(); }
    }

    public string? SettingsError { get; private set; }

    public void SaveSettings(ServerSettings settings)
    {
        settings.Save(SettingsPath);
        Settings = settings;
    }

    private void Set(ServerState state)
    {
        State = state;
        if (state != ServerState.Running) Snapshot = null;
        if (state is ServerState.Stopped or ServerState.External) _activePort = null;
        Changed?.Invoke();
    }

    /// <summary>관리자 메시지를 로그 화면에 남긴다.</summary>
    public void Note(string text) => LogReceived?.Invoke(
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => new AdminLogLine(0, DateTimeOffset.Now, "[관리] " + l.TrimEnd())).ToList());

    /// <summary>실행 중인 서버에 관리 명령을 보낸다.</summary>
    public Task<AdminResponse> SendAsync(AdminRequest request) => AdminClient.SendAsync(_activePort ?? ConfiguredPort, request);

    /// <summary>상태를 한 번 읽는다(주기 호출). 이미 읽는 중이면 그것을 기다린다.</summary>
    public Task PollAsync() => _poll is { IsCompleted: false } ? _poll : _poll = PollOnceAsync();

    private async Task PollOnceAsync()
    {
        if (Busy) return;
        AdminResponse res;
        try
        {
            res = await SendAsync(new("snapshot") { LogSince = _logSeq });
        }
        catch (Exception)
        {
            if (Busy) return; // 기다리는 사이 시작·중지를 눌렀다
            // 예고한 시각이 되어 꺼졌으면 다시 켠다. 포트가 아직 닫히지 않았을 수 있으므로 기억해 두고 꺼진 것을 본 뒤에 켠다
            if (State == ServerState.Running && Snapshot is { StopRestarts: true, StopAt: { } at } plan && at <= DateTimeOffset.Now.AddSeconds(3)) _restartPid = plan.Pid;
            var now = IsPortBusy() ? ServerState.External : ServerState.Stopped;
            if (State == ServerState.Running && now == ServerState.Stopped) Note("서버가 꺼졌습니다.");
            if (State != now) Set(now);
            if (now == ServerState.Stopped && _restartPid is { } pid)
            {
                _restartPid = null;
                Unwatch();
                _ = RestartPlannedAsync(pid);
            }
            else if (now == ServerState.Stopped) CheckCrash();
            return;
        }
        if (Busy || res.Snapshot is null) return;
        _restartPid = null;
        _recoverAt = null; // 다른 곳에서 켰다
        Accept(res);
        Set(ServerState.Running);
    }

    private async Task RestartPlannedAsync(int pid)
    {
        try
        {
            // 접속자를 내보내고 DB 를 닫을 때까지 몇 초 걸린다. 두 서버가 같은 DB 를 쓰지 않게 끝나기를 기다린다
            try
            {
                using var old = Process.GetProcessById(pid);
                if (old.ProcessName == ExeName) await old.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { } // 이미 끝났다
            await StartAsync();
            PlannedRestart?.Invoke(null);
        }
        catch (Exception ex) { PlannedRestart?.Invoke(ex.Message); }
    }

    private void Accept(AdminResponse res)
    {
        Snapshot = res.Snapshot!;
        _activePort = Snapshot.Port;
        Watch(Snapshot);
        if (Snapshot.Pid != _logPid)
        {
            // 새로 켜진 서버: 로그 번호가 1부터 다시 시작하므로 다음 번에 처음부터 받는다
            bool first = _logSeq == 0;
            _logPid = Snapshot.Pid;
            _logSeq = 0;
            if (!first) return;
        }
        if (res.Log is { Count: > 0 } log)
        {
            _logSeq = log[^1].Seq;
            LogReceived?.Invoke(log);
        }
    }

    /// <summary>
    /// 서버가 쓸 주소·포트를 이미 누가 쓰고 있는가. WSL 안의 Docker 가 잡은 포트는 Windows 의 수신 목록에 나오지 않으므로
    /// 직접 열어 본다(실제로 Docker 서버가 떠 있는데 목록에는 없었다).
    /// </summary>
    private bool IsPortBusy()
    {
        if (!IPAddress.TryParse(Settings.Bind, out var address)) address = IPAddress.Loopback;
        try
        {
            using var probe = new TcpListener(address, ConfiguredPort) { ExclusiveAddressUse = true };
            probe.Start();
            return false;
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied) { return true; }
        catch (SocketException) { return false; } // 이 PC 에 없는 주소 등: 서버가 시작할 때 이유를 알려 준다
    }

    /// <summary>서버를 켠다. 실행 파일이 없거나 소스가 더 새로우면 먼저 빌드한다. 실패하면 이유를 담아 예외를 던진다.</summary>
    public Task StartAsync()
    {
        ForgetCrash();
        return StartCoreAsync(build: true);
    }

    private async Task StartCoreAsync(bool build)
    {
        if (Busy || State == ServerState.Running) return;
        int port = ConfiguredPort;
        if (IsPortBusy())
        {
            await PollAsync();
            if (State == ServerState.Running) return; // 이미 켜진 우리 서버
            throw new InvalidOperationException(ExternalMessage(port));
        }
        try
        {
            if ((build || !File.Exists(ServerExe)) && NeedsBuild()) await BuildCoreAsync();

            Set(ServerState.Starting);
            Note("서버를 시작합니다: " + ServerExe);
            var psi = ServerProcess();
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("서버 프로세스를 만들지 못했습니다.");
            var errors = new StringBuilder();
            proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (errors) errors.AppendLine(e.Data); };
            proc.BeginErrorReadLine();

            var until = DateTime.UtcNow.AddSeconds(60); // 예전 DB 를 처음 열 때는 비밀번호 해시 변환에 시간이 걸린다
            while (true)
            {
                if (proc.HasExited)
                {
                    await Task.Delay(200);
                    string why; lock (errors) why = errors.ToString().Trim();
                    throw new InvalidOperationException($"서버가 바로 종료되었습니다(코드 {proc.ExitCode}).\n{why}".TrimEnd());
                }
                try
                {
                    var res = await AdminClient.SendAsync(port, new("snapshot") { LogSince = 0 }, connectMs: 300);
                    _logSeq = 0;
                    Accept(res);
                    Set(ServerState.Running);
                    return;
                }
                catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException) { }
                if (DateTime.UtcNow > until)
                {
                    proc.Kill();
                    throw new TimeoutException("서버가 60초 안에 응답하지 않아 시작을 취소했습니다.");
                }
                await Task.Delay(150);
            }
        }
        catch (Exception ex)
        {
            Note("시작 실패: " + ex.Message);
            Set(ServerState.Stopped);
            throw;
        }
    }

    private ProcessStartInfo ServerProcess(params string[] args)
    {
        var psi = new ProcessStartInfo(ServerExe, args)
        {
            WorkingDirectory = Path.GetDirectoryName(ServerExe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // 화면에 보이는 설정대로 켜지도록, 물려받은 FOURLEAF_* 환경 변수(설정 파일보다 먼저 적용됨)는 뺀다
        // (DB 암호화 키 위치는 설정 화면에 없으므로 그대로 넘긴다)
        foreach (string key in psi.Environment.Keys.Where(k => k.StartsWith("FOURLEAF_", StringComparison.OrdinalIgnoreCase)
                     && !k.Equals("FOURLEAF_KEY_FILE", StringComparison.OrdinalIgnoreCase)).ToList())
            psi.Environment.Remove(key);
        psi.Environment["FOURLEAF_SETTINGS"] = SettingsPath;
        return psi;
    }

    /// <summary>꺼져 있는 서버의 DB 를 백업하거나(backup 이 null) 백업으로 되돌린다. 실패하면 이유를 담아 예외를 던진다.</summary>
    public async Task RunBackupAsync(string? backup)
    {
        if (State != ServerState.Stopped) throw new InvalidOperationException("서버를 끈 뒤에 할 수 있습니다.");
        try
        {
            if (NeedsBuild()) await BuildCoreAsync();
            // 백업 기능이 없는 예전 서버는 이 명령을 모르고 그냥 켜져 버린다
            if (NeedsBuild()) throw new InvalidOperationException("서버를 새로 빌드해야 합니다. .NET 10 SDK 를 설치한 뒤 다시 하세요.");
            Set(ServerState.Restoring);
            var psi = backup is null ? ServerProcess("--backup") : ServerProcess("--restore", backup);
            psi.RedirectStandardOutput = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("서버 프로세스를 만들지 못했습니다.");
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            Note(await stdout);
            string error = (await stderr).Trim();
            if (proc.ExitCode != 0) throw new InvalidOperationException(error.Replace("[오류] ", ""));
        }
        catch (Exception ex) { Note("실패: " + ex.Message); throw; }
        finally { Set(ServerState.Stopped); }
    }

    public static string ExternalMessage(int port)
        => $"다른 서버나 프로그램이 이미 {port} 포트를 쓰고 있어 여기서 관리할 수 없습니다.\n"
         + "Docker 로 켠 서버라면 Server 폴더에서 'docker compose stop server' 로 끈 뒤 다시 시작하세요.";

    /// <summary>갑자기 꺼진 서버를 다시 켜지 않고 그대로 둔다.</summary>
    public void CancelRecovery()
    {
        ForgetCrash();
        Note("자동으로 다시 시작하기를 취소했습니다.");
        Changed?.Invoke();
    }

    /// <summary>접속자에게 종료를 알리고 서버를 끈다. 10초 안에 안 꺼지면 강제로 끝낸다.</summary>
    public async Task StopAsync()
    {
        if (State != ServerState.Running || Snapshot is not { } snap) return;
        Unwatch(); // 일부러 끄는 것이다
        ForgetCrash();
        Set(ServerState.Stopping);
        try
        {
            Process? proc = null;
            bool ours = false;
            // 이름은 중지를 요청하기 전에 본다: 금방 꺼지면 끝난 프로세스의 이름을 물어 예외가 난다
            try { proc = Process.GetProcessById(snap.Pid); ours = proc.ProcessName == ExeName; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
            using (proc)
            {
                try { await AdminClient.SendAsync(snap.Port, new("stop")); }
                catch (Exception ex) { Note("중지 요청 실패: " + ex.Message); }
                if (proc is not null && ours)
                {
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    try { await proc.WaitForExitAsync(limit.Token); }
                    catch (OperationCanceledException)
                    {
                        Note("서버가 응답하지 않아 강제로 끝냅니다.");
                        proc.Kill();
                        await proc.WaitForExitAsync();
                    }
                }
            }
            Note("서버를 중지했습니다.");
        }
        finally { Set(ServerState.Stopped); }
    }

    private bool NeedsBuild()
    {
        if (!File.Exists(Project))
            return File.Exists(ServerExe) ? false : throw new FileNotFoundException($"서버를 찾지 못했습니다: {ServerDir}\n관리 프로그램은 4LEAF 폴더 안(Manager 폴더)에 있어야 합니다.");
        string dll = Path.ChangeExtension(ServerExe, ".dll");
        if (!File.Exists(ServerExe) || !File.Exists(dll)) return true;
        var built = File.GetLastWriteTimeUtc(dll);
        return Directory.EnumerateFiles(ServerDir, "*.cs").Append(Project).Any(f => File.GetLastWriteTimeUtc(f) > built);
    }

    public async Task BuildAsync()
    {
        if (State is not ServerState.Stopped and not ServerState.External) throw new InvalidOperationException("서버를 중지한 뒤 빌드하세요.");
        try { await BuildCoreAsync(); }
        finally { Set(ServerState.Stopped); }
    }

    private async Task BuildCoreAsync()
    {
        Set(ServerState.Building);
        Note("서버를 빌드합니다(dotnet build -c Release)...");
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = ServerDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "build", Project, "-c", "Release", "--nologo", "-v", "quiet", "-nodeReuse:false" }) psi.ArgumentList.Add(a);
        psi.Environment["DOTNET_CLI_FORCE_UTF8_ENCODING"] = "1";
        Process proc;
        try { proc = Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception)
        {
            if (File.Exists(ServerExe)) { Note(".NET SDK 가 없어 예전에 빌드한 서버를 그대로 씁니다."); return; }
            throw new InvalidOperationException(".NET 10 SDK 가 필요합니다. https://dotnet.microsoft.com/download 에서 설치해 주세요.");
        }
        using (proc)
        {
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            string output = (await stdout + await stderr).Trim();
            if (proc.ExitCode != 0)
            {
                Note(output);
                throw new InvalidOperationException("서버 빌드에 실패했습니다. 로그 화면을 확인해 주세요.");
            }
        }
        // 소스만 저장 시각이 바뀌고 내용이 같으면 dll 이 그대로일 수 있다. 다음 시작 때 또 빌드하지 않게 시각을 맞춘다
        File.SetLastWriteTimeUtc(Path.ChangeExtension(ServerExe, ".dll"), DateTime.UtcNow);
        Note("빌드를 마쳤습니다.");
    }
}
