using System.Net;

namespace FourLeafServer;

/// <summary>
/// 접속 주소 차단. 이용 정지는 계정에만 걸리므로, 새 계정을 만들어 다시 들어오는 사람을 막을 때 쓴다.
/// 막힌 주소의 연결은 아무것도 주고받지 않고 닫는다.
/// </summary>
public static partial class Program
{
    /// <summary>차단과 접속이 겹쳐도 남지 않도록, 접속은 목록에 오른 뒤에 확인하고 차단은 저장한 뒤에 목록을 훑는다.</summary>
    private static bool RefuseBlocked(string remote, GameRepository repo, WorldState world, DateTimeOffset now)
    {
        string address = BlockKey(remote);
        try { if (repo.BlockedUntil(address, now) is null) return false; }
        catch (InvalidOperationException ex)
        {
            Console.WriteLine($"[Block] {ex.Message}");
            return false;
        }
        var tries = world.BlockedTries.GetOrAdd(address, _ => new());
        lock (tries)
        {
            tries.Count++;
            tries.Last = now;
            if (now - tries.Logged < TimeSpan.FromMinutes(1)) return true; // 계속 다시 접속해도 로그를 채우지 못하게
            tries.Logged = now;
            Console.WriteLine($"[Refused] {address}: 차단한 주소 (지금까지 {tries.Count}회)");
        }
        return true;
    }

    /// <summary>접속 주소에서 포트를 뺀 값. IPv6 소켓으로 받은 IPv4 주소는 IPv4 로 적는다.</summary>
    internal static string BlockKey(string remote)
        => !IPEndPoint.TryParse(remote, out var end) ? remote : (end.Address.IsIPv4MappedToIPv6 ? end.Address.MapToIPv4() : end.Address).ToString();

    /// <summary>운영자가 적은 주소. 차단할 수 없는 주소면 이유를 함께 돌려준다.</summary>
    internal static (string Address, string? Problem) ParseBlockAddress(string? text)
    {
        text = (text ?? "").Trim();
        string key = BlockKey(text);
        // IPAddress 는 "1" 이나 "010.0.0.1" 도 다른 주소로 읽어 준다. IPv4 는 적은 그대로일 때만 받는다
        if (!IPAddress.TryParse(key, out var ip) || !text.Contains(':') && key != text || key.Contains('.') && !text.Contains(key))
            return ("", "주소는 203.0.113.5 처럼 적으세요.");
        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return ("", "차단할 수 없는 주소입니다.");
        return IPAddress.IsLoopback(ip) ? ("", "서버 PC 자신의 주소는 차단할 수 없습니다.") : (key, null);
    }

    private static async Task<AdminResponse> HandleBlockAdminAsync(AdminRequest req, GameRepository repo, WorldState world)
    {
        if (req.Cmd == "blocks")
            return new(true)
            {
                Blocks = repo.ListBlocks(DateTimeOffset.UtcNow).ConvertAll(b =>
                {
                    if (!world.BlockedTries.TryGetValue(b.Address, out var tries)) return b;
                    lock (tries) return b with { Tries = tries.Count, LastTry = tries.Last };
                }),
            };
        if (req.Cmd == "unblockAddress")
        {
            string old = req.Address ?? "";
            if (!repo.UnblockAddress(old)) return Fail("이미 풀린 주소입니다.");
            world.BlockedTries.TryRemove(old, out _);
            Console.WriteLine($"[Admin] 주소 {old} 차단 해제");
            return Done($"{old} 의 차단을 풀었습니다.");
        }
        var (address, problem) = ParseBlockAddress(req.Address);
        if (problem is not null) return Fail(problem);
        if (req.Days is < 1 or > AdminAccount.MaxSuspendDays) return Fail($"차단 기간은 1 ~ {AdminAccount.MaxSuspendDays:N0}일이어야 합니다.");
        string note = (req.Text ?? "").ReplaceLineEndings(" ").Trim();
        if (note.Length > AdminAccount.MaxSuspendReason) return Fail($"메모는 {AdminAccount.MaxSuspendReason}자까지 적을 수 있습니다.");
        List<ClientSession> Online() => world.Sessions.Values.Where(s => !s.IsBot && BlockKey(s.Remote) == address).ToList();
        if (req.Preview)
        {
            var now = Online();
            return new(true) { Count = now.Count, Message = string.Join(", ", now.Select(s => s.AccountId ?? "(로그인 전)")) };
        }
        var until = req.Days is { } days ? DateTimeOffset.UtcNow.AddDays(days) : AdminAccount.Forever;
        repo.BlockAddress(address, until, note, DateTimeOffset.UtcNow);
        var online = Online();
        await Task.WhenAll(online.Select(s => KickAsync(s, world, reason: 1)));
        Console.WriteLine($"[Admin] 주소 {address} 차단: {SuspensionText(until)}");
        return Done($"{address} 의 접속을 차단했습니다({SuspensionText(until)})." + (online.Count > 0 ? $" {online.Count}명의 접속을 끊었습니다." : ""));
    }
}

/// <summary>막은 주소에서 다시 접속하려 한 횟수. 서버를 켠 뒤부터 세고 저장하지 않는다.</summary>
internal sealed class BlockedTry
{
    internal int Count;
    internal DateTimeOffset Last, Logged;
}

public sealed partial class GameRepository
{
    private static string BlockContext(string address) => $"blocked_addresses.note|{address}";

    /// <summary>이 주소를 차단한다. 이미 차단했으면 기간과 메모를 새로 정한다.</summary>
    internal void BlockAddress(string address, DateTimeOffset until, string note, DateTimeOffset now)
        => _db.Execute("INSERT OR REPLACE INTO blocked_addresses (address, until, note, created_at) VALUES (?, ?, ?, ?);", address, until.ToUnixTimeSeconds(), note.Length == 0 ? null : SealText(note, BlockContext(address)), now.ToUnixTimeSeconds());

    internal bool UnblockAddress(string address) => _db.Transaction(() =>
    {
        if (_db.Query("SELECT 1 AS x FROM blocked_addresses WHERE address = ?;", address).Count == 0) return false;
        _db.Execute("DELETE FROM blocked_addresses WHERE address = ?;", address);
        return true;
    });

    /// <summary>차단이 끝나는 시각. 차단하지 않았거나 이미 끝났으면 null.</summary>
    internal DateTimeOffset? BlockedUntil(string address, DateTimeOffset now)
        => ActiveSuspension(_db.Query("SELECT until FROM blocked_addresses WHERE address = ?;", address).FirstOrDefault()?["until"], now);

    /// <summary>지금 차단 중인 주소. 최근에 차단한 것부터. 기간이 끝난 줄은 지운다.</summary>
    internal List<AdminBlock> ListBlocks(DateTimeOffset now)
    {
        _db.Execute("DELETE FROM blocked_addresses WHERE until <= ?;", now.ToUnixTimeSeconds());
        return _db.Query("SELECT address, until, note, created_at FROM blocked_addresses ORDER BY created_at DESC, address;").ConvertAll(r =>
        {
            string address = (string)r["address"]!;
            return new AdminBlock(address, DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(r["until"])),
                OpenText(r["note"], BlockContext(address)), DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(r["created_at"])));
        });
    }
}
