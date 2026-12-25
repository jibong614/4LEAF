using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using FourLeafServer;

namespace FourLeafManager;

internal enum CrashStep { Waiting, Recovered, GaveUp, Off }

/// <summary>갑자기 꺼진 서버에 한 일. Waiting 은 곧 다시 켠다는 뜻이다.</summary>
internal sealed record CrashNotice(CrashStep Step, DateTime At, string Cause);

/// <summary>
/// 갑자기 꺼진 서버를 다시 켠다. 서버의 종료 코드로 구분한다: 중지 명령이나 점검 예고로 꺼지면 0 이다.
/// 켜자마자 또 꺼지는 서버를 끝없이 켜지 않도록 시도 횟수를 제한한다.
/// </summary>
internal sealed partial class ServerController
{
    private static readonly int[] RecoverySeconds = [3, 10, 20]; // 첫째, 둘째, 셋째 시도까지 기다리는 시간
    private static readonly TimeSpan RecoveryWindow = TimeSpan.FromMinutes(10);
    private const uint CloseConsole = 0xC000013A, SessionEnd = 0x40010004; // 콘솔 창을 닫음, Windows 종료

    private Process? _watched;   // 지금 보고 있는 서버. 핸들을 열어 두어야 꺼진 뒤에 종료 코드를 읽을 수 있다
    private string _watchedDb = "";
    private readonly List<long> _attempts = [];
    private long? _recoverAt;
    private CrashNotice? _crash;

    /// <summary>갑자기 꺼지면 다시 켤지(매니저 설정).</summary>
    public bool RecoverCrashes { get; set; } = true;
    /// <summary>갑자기 꺼져 다시 켜기를 기다리는 중.</summary>
    public bool RecoveryPending => _recoverAt is not null;
    public event Action<CrashNotice>? Crashed;

    private void Watch(AdminSnapshot server)
    {
        _watchedDb = server.DbPath;
        if (_watched?.Id == server.Pid) return;
        Unwatch();
        Process? found = null;
        try
        {
            found = Process.GetProcessById(server.Pid);
            // Visual Studio 에서 디버깅하는 서버처럼 다른 곳의 실행 파일은 되살리지 않는다
            if (found.ProcessName != ExeName || !string.Equals(found.MainModule?.FileName, Path.GetFullPath(ServerExe), StringComparison.OrdinalIgnoreCase)) return;
            _ = found.SafeHandle;
            (_watched, found) = (found, null);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { } // 막 끝났거나 볼 권한이 없다
        finally { found?.Dispose(); }
    }

    private void Unwatch()
    {
        _watched?.Dispose();
        _watched = null;
    }

    /// <summary>다시 켜기를 그만둔다. 사용자가 직접 켜거나 껐을 때 부른다.</summary>
    private void ForgetCrash()
    {
        _recoverAt = null;
        _attempts.Clear();
    }

    /// <summary>서버가 꺼져 있는 것을 볼 때마다 부른다.</summary>
    private void CheckCrash()
    {
        if (_watched is { HasExited: true } server)
        {
            uint code = unchecked((uint)server.ExitCode);
            var at = server.ExitTime;
            Unwatch();
            // 다른 서버가 포트를 쓰는 동안 잊고 있던 옛 종료는 넘긴다
            if (code is not (0 or CloseConsole or SessionEnd) && DateTime.Now - at < TimeSpan.FromMinutes(1))
            {
                _crash = new(CrashStep.Waiting, at, CauseOf(code));
                Note($"서버가 갑자기 꺼졌습니다({at:HH:mm:ss}). {_crash.Cause}");
                if (RecoverCrashes) PlanRecovery();
                else Crashed?.Invoke(_crash with { Step = CrashStep.Off });
            }
        }
        if (_recoverAt is { } due && Environment.TickCount64 >= due) _ = RecoverAsync();
    }

    private void PlanRecovery()
    {
        long now = Environment.TickCount64;
        _attempts.RemoveAll(t => now - t > RecoveryWindow.TotalMilliseconds);
        if (_attempts.Count >= RecoverySeconds.Length)
        {
            ForgetCrash();
            Note("자동으로 다시 시작하기를 멈췄습니다.");
            Crashed?.Invoke(_crash! with { Step = CrashStep.GaveUp });
        }
        else
        {
            int wait = RecoverySeconds[_attempts.Count];
            _attempts.Add(now);
            _recoverAt = now + wait * 1000;
            Note($"{wait}초 뒤 서버를 다시 시작합니다({_attempts.Count}/{RecoverySeconds.Length}).");
            Crashed?.Invoke(_crash!);
        }
        Changed?.Invoke();
    }

    private async Task RecoverAsync()
    {
        _recoverAt = null;
        try
        {
            await StartCoreAsync(build: false); // 꺼진 그 서버를 켠다. 고치던 소스를 빌드하다 실패하지 않게 한다
            Crashed?.Invoke(_crash! with { Step = CrashStep.Recovered });
        }
        catch (Exception ex)
        {
            _crash = _crash! with { Cause = "다시 시작하지 못했습니다. " + ex.Message };
            PlanRecovery();
        }
    }

    private string CauseOf(uint code)
    {
        try
        {
            // 서버가 죽으면서 남긴 줄. 이번에 켜진 뒤의 것만 본다
            const string mark = "[오류] 서버가 예기치 않게 종료됩니다: ";
            if (LogFiles.List(_watchedDb).OrderByDescending(f => f.Day).FirstOrDefault().Path is { } path)
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                file.Seek(-Math.Min(file.Length, 256 * 1024), SeekOrigin.End);
                string tail = new StreamReader(file).ReadToEnd();
                int at = tail.LastIndexOf(mark, StringComparison.Ordinal);
                if (at >= 0 && at > tail.LastIndexOf("] Listening on ", StringComparison.Ordinal))
                {
                    string why = tail[(at + mark.Length)..].Split('\n')[0].Trim();
                    return "원인: " + (why.Length > 160 ? why[..160] + "…" : why);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return code is 1 or uint.MaxValue ? "작업 관리자나 다른 프로그램이 강제로 끝낸 것으로 보입니다." : $"종료 코드 0x{code:X8}";
    }
}
