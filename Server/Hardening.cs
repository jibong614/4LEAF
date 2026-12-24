using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;

namespace FourLeafServer;

/// <summary>
/// 비밀번호 추측 막기. 같은 주소에서 같은 계정을 여러 번 틀리면 잠시 확인하지 않는다.
/// 주소와 계정을 함께 보므로, 남이 일부러 틀려도 원래 주인의 접속은 막히지 않는다.
/// </summary>
internal sealed class LoginGuard
{
    internal const int MaxFailures = 5;
    internal static readonly TimeSpan Block = TimeSpan.FromMinutes(1);
    private const int MaxEntries = 10_000;

    private readonly Dictionary<(string Ip, string Account), (int Count, DateTimeOffset Until)> _failures = [];
    private readonly Dictionary<string, (int Count, DateTimeOffset Until)> _registrations = [];
    private readonly SemaphoreSlim _hashing = new(Math.Max(1, Environment.ProcessorCount / 2)); // 해시 계산이 CPU 를 다 쓰지 않게

    /// <summary>비밀번호가 맞으면 true. 막혀 있으면 맞는 비밀번호여도 확인하지 않고 blocked = true.</summary>
    public async Task<(bool Ok, bool Blocked)> CheckAsync(GameRepository repo, string ip, string account, string password, DateTimeOffset now)
    {
        var key = (ip, account.ToLowerInvariant());
        lock (_failures)
        {
            // 확인하기 전에 미리 센다. 여러 연결로 한꺼번에 시도해도 횟수를 넘지 못한다
            var entry = _failures.TryGetValue(key, out var f) && f.Until > now ? f : (0, now);
            if (entry.Item1 >= MaxFailures) return (false, true);
            if (_failures.Count >= MaxEntries) Prune(_failures, now);
            _failures[key] = (entry.Item1 + 1, now + Block);
        }
        await _hashing.WaitAsync();
        bool ok;
        try { ok = await Task.Run(() => repo.VerifyPassword(account, password)); }
        finally { _hashing.Release(); }
        if (ok) lock (_failures) _failures.Remove(key);
        return (ok, false);
    }

    /// <summary>한 주소에서 10분 동안 만들 수 있는 계정 수를 넘지 않았는지(넘지 않았으면 센다).</summary>
    public bool AllowRegistration(string ip, DateTimeOffset now, int limit = 10)
    {
        lock (_registrations)
        {
            var entry = _registrations.TryGetValue(ip, out var r) && r.Until > now ? r : (0, now + TimeSpan.FromMinutes(10));
            if (entry.Item1 >= limit) return false;
            if (_registrations.Count >= MaxEntries) Prune(_registrations, now);
            _registrations[ip] = (entry.Item1 + 1, entry.Item2);
            return true;
        }
    }

    private static void Prune<TKey>(Dictionary<TKey, (int Count, DateTimeOffset Until)> map, DateTimeOffset now) where TKey : notnull
    {
        foreach (var key in map.Where(x => x.Value.Until <= now).Select(x => x.Key).ToList()) map.Remove(key);
        if (map.Count >= MaxEntries) map.Clear();
    }
}

/// <summary>변조된 클라이언트가 서버를 거쳐 다른 사람의 옛 클라이언트를 망가뜨리지 못하게 하는 검사 모음.</summary>
public static partial class Program
{
    internal const int MaxConnections = 1000, MaxConnectionsPerIp = 100;
    private const int MaxPacketsPerSecond = 200, MaxKiBPerSecond = 512; // 10초 평균
    private const int MaxLoginAttemptsPerConnection = 10;
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);

    /// <summary>클라 입력 칸의 바이트 한도(LEdit::SetTextLimit). 받는 쪽 클라는 이보다 조금 큰 스택 버퍼에 길이 검사 없이 복사한다.</summary>
    internal const int ChatBytes = 60, MemoBytes = 79, TownTitleBytes = 38, DiceTitleBytes = 31, SeminarTitleBytes = 59;
    /// <summary>게임 창 채팅. 받는 버퍼 255B 에서 앞에 붙는 이름을 뺀 값이고, 긴 줄은 클라가 나눠 그린다.</summary>
    internal const int DiceGameChatBytes = 200;
    /// <summary>게임 창은 공지를 256B 버퍼에 "Notice : " 와 함께 넣는다(4Leaf.dll 400A20C0).</summary>
    internal const int DiceGameNoticeBytes = 240;

    /// <summary>다른 사람에게 전달할 글. offset 부터 끝까지 읽고 클라 입력 한도로 자른다.</summary>
    private static string ReadText(byte[] p, int offset, int maxBytes = ChatBytes) => TruncateCp949(ReadCString(p, offset, p.Length - offset), maxBytes);

    /// <summary>제어 문자를 뺀다. 줄바꿈으로 로그 줄을 꾸며 내거나 화면을 흐트러뜨리는 것을 막는다.</summary>
    internal static string LogText(string text) => text.Any(char.IsControl) ? string.Concat(text.Where(c => !char.IsControl(c))) : text;

    /// <summary>새 계정 ID: 영문·숫자·_·- 1~15자. 클라가 이름을 서식 문자열로 쓰는 곳이 있어 % 같은 기호는 받지 않는다.</summary>
    internal static bool IsValidNewId(string id)
        => id.Length is >= 1 and <= 15 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    /// <summary>새 아바타 이름. 주사위 대기실 목록이 이름을 서식 문자열로 쓴다(4Leaf.dll 400A2E75) → % 금지.</summary>
    internal static bool IsValidNewAvatarName(string name) => !string.IsNullOrWhiteSpace(name) && !name.Contains('%');

    /// <summary>클라에 그림이 있는 몸: 남 0~6, 여 0x80~0x86.</summary>
    internal static bool IsValidCharId(byte id) => (id & 0x7F) <= 6;

    internal static string RemoteIp(string remote) => IPEndPoint.TryParse(remote, out var end) ? end.Address.ToString() : remote;
    private static bool IsLoopback(string remote) => IPEndPoint.TryParse(remote, out var end) && IPAddress.IsLoopback(end.Address);

    /// <summary>접속 수 제한. 거절하면 이유, 받아도 되면 null.</summary>
    internal static string? ConnectionRefusal(IEnumerable<ClientSession> sessions, string remote)
    {
        string ip = RemoteIp(remote);
        int total = 0, same = 0;
        foreach (var s in sessions)
        {
            if (s.IsBot) continue;
            total++;
            if (RemoteIp(s.Remote) == ip) same++;
        }
        return total >= MaxConnections ? "전체 접속 한도" : same >= MaxConnectionsPerIp ? "같은 주소의 접속 한도" : null;
    }

    /// <summary>
    /// 게임 중계 명령의 길이와 값 검사. 받는 클라는 값을 배열 번호로 그대로 쓰므로(4011/0x138E 는 임의 주소 쓰기가 된다)
    /// 원래 클라가 보내는 형식과 범위만 통과시킨다. 문제가 있으면 이유, 괜찮으면 null.
    /// </summary>
    internal static string? D1RelayProblem(uint op, byte[] p, int me, int players, int itemCards)
    {
        int expected = op switch { 2000 => 4, 2007 or 4004 or 4008 => 8, 4006 or 4010 => 12, 4011 => 16, _ => -1 };
        if (p.Length != expected) return "요청 형식 불일치";
        uint U(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(offset));
        bool ItemUse(int offset) => U(offset) == (uint)me && U(offset + 4) < 5;
        bool ok = op switch
        {
            2000 => true,
            2007 => U(4) < 256,                      // 갈림길 방향
            4004 => U(4) < 4,                        // 자기 말 번호
            4006 => ItemUse(4),                      // [참가자][손패 칸]
            4008 => p.AsSpan(4, 4).IndexOfAnyExceptInRange((byte)0, (byte)0x7F) < 0, // 지도 좌표 4개(부호 있는 바이트)
            4010 => U(4) switch
            {
                0x7D1 => U(8) is >= 1 and <= 36,     // 굴림 값(주사위 6개까지)
                0x7D3 or 0xFA2 => U(8) < 4,          // 자기 말 번호
                0x7D4 or 0x7D5 => true,              // 받는 쪽이 값을 쓰지 않는다
                _ => false,
            },
            4011 => U(4) switch
            {
                0x7D2 => U(8) == (uint)me && U(12) < (itemCards > 0 ? (uint)itemCards : 64), // [참가자][뽑은 카드]
                0xBC3 => U(8) < (uint)players && U(12) <= 1,
                0xFA6 => ItemUse(8),
                0x138E => U(8) < 33 && U(12) == (uint)me, // [표정][참가자]
                _ => false,
            },
            _ => false,
        };
        return ok ? null : "참가자 또는 값의 범위 검사 실패";
    }
}
