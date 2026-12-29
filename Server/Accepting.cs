using System.Net;
using System.Net.Sockets;

namespace FourLeafServer;

/// <summary>한 주소가 접속을 끊었다 잇기를 되풀이하지 못하게 하고, 거절 기록이 로그를 채우지 않게 한다. 접속을 받는 고리에서만 쓴다.</summary>
internal sealed class ConnectionGate
{
    internal const int MaxNewPerMinute = 120; // 게임 하나는 켤 때 한 번만 접속한다
    private const int MaxEntries = 10_000;
    private readonly Dictionary<string, (int Count, DateTimeOffset Until)> _new = [], _told = [];

    /// <summary>1분에 받을 수 있는 접속 수를 넘지 않았으면 true. 서버 PC 자신은 세지 않는다.</summary>
    public bool Allow(string ip, DateTimeOffset now)
    {
        if (IPAddress.TryParse(ip, out var address) && IPAddress.IsLoopback(address)) return true;
        return Count(_new, ip, now) <= MaxNewPerMinute;
    }

    /// <summary>이 주소의 거절을 로그에 적을지. 1분에 한 번만 적는다.</summary>
    public bool ShouldLog(string ip, DateTimeOffset now) => Count(_told, ip, now) == 1;

    private static int Count(Dictionary<string, (int Count, DateTimeOffset Until)> map, string ip, DateTimeOffset now)
    {
        var entry = map.TryGetValue(ip, out var found) && found.Until > now ? found : (Count: 0, Until: now.AddMinutes(1));
        if (map.Count >= MaxEntries && !map.ContainsKey(ip))
        {
            foreach (string old in map.Where(x => x.Value.Until <= now).Select(x => x.Key).ToList()) map.Remove(old);
            if (map.Count >= MaxEntries) map.Clear();
        }
        map[ip] = (entry.Count + 1, entry.Until);
        return entry.Count + 1;
    }
}

public static partial class Program
{
    /// <summary>로그인하지 않은 채 이만큼 지난 접속은 전체 자리가 찼을 때 새 접속에 자리를 내준다.</summary>
    internal static readonly TimeSpan IdleBeforeLogin = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 접속을 받는다. 멈추라고 할 때까지 끝나지 않는다: 상대가 접속하자마자 끊으면 AcceptTcpClientAsync 가 예외를 던지는데,
    /// 이것을 놓치면 로그인하지 않은 사람도 서버를 끌 수 있다.
    /// </summary>
    internal static async Task AcceptClientsAsync(TcpListener listener, GameRepository repo, WorldState world, CancellationToken stop, int maxConnections = MaxConnections)
    {
        var gate = new ConnectionGate();
        while (!stop.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await listener.AcceptTcpClientAsync(stop);
                string from = client.Client.RemoteEndPoint?.ToString() ?? "unknown", ip = RemoteIp(from);
                var now = DateTimeOffset.UtcNow;
                string? refusal = !gate.Allow(ip, now) ? "접속을 너무 자주 시도함" : ConnectionRefusal(world.Sessions.Values, from, maxConnections);
                if (refusal == FullRefusal && MakeRoom(world, now)) refusal = null;
                if (refusal is not null)
                {
                    if (gate.ShouldLog(ip, now)) Console.WriteLine($"[Refused] {from}: {refusal} (같은 주소는 1분에 한 번만 적습니다)");
                    client.Dispose();
                    continue;
                }
                KeepAlive(client.Client);
                // 접속 목록에 오른 뒤에 돌아온다. 몰려오는 접속도 바로 세어져 한도를 넘지 못한다
                _ = HandleClientAsync(client, repo, world);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
            {
                client?.Dispose();
                if (stop.IsCancellationRequested) break;
                if (ex is SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted }) continue; // 받기 전에 끊은 상대
                if (gate.ShouldLog("", DateTimeOffset.UtcNow)) Console.WriteLine($"[접속] 접속을 받지 못했습니다(계속 다시 시도합니다): {ex.Message}");
                try { await Task.Delay(200, stop); } catch (OperationCanceledException) { break; } // 소켓이 모자랄 때 쉬지 않고 돌지 않게
            }
        }
    }

    /// <summary>자리가 다 찼을 때 로그인하지 않고 가장 오래 있던 접속을 끊는다. 끊을 접속이 없으면 false.</summary>
    private static bool MakeRoom(WorldState world, DateTimeOffset now)
    {
        var idle = world.Sessions.Values.Where(s => !s.IsBot && s.AccountId is null && now - s.OpenedAt >= IdleBeforeLogin).MinBy(s => s.OpenedAt);
        if (idle is null || !world.Sessions.TryRemove(idle.SessionId, out _)) return false;
        idle.CloseRequested = true;
        try { idle.Stream.Close(); } catch (IOException) { }
        return true;
    }

    /// <summary>전원이나 인터넷이 끊겨 사라진 상대를 몇 분 안에 알아채고 자리를 비운다.</summary>
    private static void KeepAlive(Socket socket)
    {
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 120);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 10);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 6);
    }
}
