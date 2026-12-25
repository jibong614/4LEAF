namespace FourLeafServer;

/// <summary>친구 명령의 결과. Answer 는 명령한 사람의 안내 창, Line 은 Tell 아바타의 채팅 칸에 띄울 한 줄이다.</summary>
internal sealed record FriendReply(string Answer, long Tell = 0, string Line = "");

/// <summary>
/// 친구 목록과 수신거부. 둘 다 계정에 저장해 어느 아바타로 접속해도 같다.
/// 친구는 상대의 승낙 없이 넣는다(위치는 원래 툴바의 친구 찾기로 누구나 볼 수 있다). 대신 상대가 수신거부하면 접속과 위치를 볼 수 없다.
/// 수신거부는 상대의 계정에 걸어 아바타를 바꿔도 통하지 않게 하고, 목록에는 거부할 때 적은 아바타 이름만 보여 같은 계정의 다른 아바타를 알려 주지 않는다.
/// </summary>
public static partial class Program
{
    private const string FriendHelp = "/친구 를 입력하면 친구 목록과 명령을 봅니다.";
    internal const string FriendUsage = "/친구추가 이름 , /친구삭제 이름\n/수신거부 이름 , /수신거부해제 이름\n/수신거부 : 거부한 사람 보기";
    private const string FriendHead = "[친구] ";
    private const int FriendLines = 12; // 접속 중인 친구를 한 줄씩 보일 수. 창이 화면보다 길어지지 않게 한다
    internal static readonly TimeSpan FriendNewsGap = TimeSpan.FromMinutes(5); // 접속이 자꾸 끊기는 사람을 계속 알리지 않는다

    /// <summary>친구·수신거부 명령이면 처리하고 true. PersonalCommandAsync 가 부른다.</summary>
    private static async Task<bool> FriendCommandAsync(ClientSession session, string text, WorldState world)
    {
        text = text.Trim();
        bool refuse = text.StartsWith("/수신거부", StringComparison.Ordinal);
        if (!refuse && !text.StartsWith("/친구", StringComparison.Ordinal)) return false;
        if (session.Avatar is not { } av || session.AccountId is not { } account || world.Repo is not { } repo) return true;
        string rest = text[(refuse ? "/수신거부" : "/친구").Length..], arg = rest.Trim();
        FriendReply reply;
        if (refuse)
        {
            if (rest.StartsWith("해제", StringComparison.Ordinal)) reply = new(repo.StopRefusing(account, rest["해제".Length..].Trim()));
            else if (rest.Length > 0 && rest[0] != ' ') return false; // "/수신거부하지마" 같은 보통 글
            else reply = new(arg.Length == 0 ? RefusalText(repo.Refusals(account)) : repo.Refuse(account, arg, DateTimeOffset.UtcNow));
        }
        else if (arg.StartsWith("추가", StringComparison.Ordinal)) reply = repo.AddFriend(account, av.Name, arg["추가".Length..].Trim(), DateTimeOffset.UtcNow);
        else if (arg.StartsWith("삭제", StringComparison.Ordinal)) reply = new(repo.RemoveFriend(account, arg["삭제".Length..].Trim()));
        else if (rest.Length > 0 && rest[0] != ' ' && arg != "도움말") return false; // "/친구야 안녕" 같은 보통 글
        else reply = new(arg.Length == 0 ? FriendText(account, repo, world) : FriendUsage);
        _ = Task.Run(async () => // 주사위 방의 잠금을 쥔 채로 다른 접속자에게 보내지 않는다
        {
            await SafeNoticeAsync(session, refuse ? "수신거부" : "친구", reply.Answer);
            if (reply.Tell != 0 && OnlineAvatars(world).TryGetValue(reply.Tell, out var t)) await SafeOwnLineAsync(t, FriendHead + reply.Line, world);
        });
        return true;
    }

    private static string FriendText(string account, GameRepository repo, WorldState world)
    {
        var friends = repo.Friends(account);
        if (friends.Count == 0) return "친구 목록이 비어 있습니다.\n" + FriendUsage;
        var here = OnlineAvatars(world);
        var on = friends.Where(f => !f.Hidden && here.ContainsKey(f.AvatarId)).ToList();
        var off = friends.Except(on).Select(f => f.Name).ToList();
        var lines = new List<string> { $"친구 {friends.Count}명, 접속 중 {on.Count}명" };
        lines.AddRange(on.Take(FriendLines).Select(f => $"{f.Name} : {PlaceOf(here[f.AvatarId])}"));
        if (on.Count > FriendLines) lines.Add($"그 밖에 {on.Count - FriendLines}명");
        if (off.Count > 0) lines.Add($"접속 안 함: {NameLines(off)}");
        return string.Join('\n', lines.Append("명령은 /친구도움말"));
    }

    private static string PlaceOf(ClientSession s) => s.D1Room switch
    {
        { Playing: true } => "주사위 게임 중",
        not null => "주사위 대기실",
        _ => AgentDisplayName(s.CurrentAgent)
    };

    private static string RefusalText(List<string> names)
        => names.Count == 0 ? "수신거부한 사람이 없습니다.\n/수신거부 이름 으로 쪽지, 귓속말, 선물, 기사단 초대를 받지 않습니다."
            : $"수신거부한 사람 {names.Count}명\n{NameLines(names)}\n/수신거부해제 이름 으로 풉니다.";

    /// <summary>처음 월드맵에 들어온 사람을 친구로 둔 접속자에게 채팅 줄로 알린다. 채팅 칸이 없는 화면에 있으면 보이지 않는다.</summary>
    private static void TellFriendsOnline(ClientSession session, WorldState world)
    {
        if (session.Avatar is not { } av || session.AccountId is not { } account || world.Repo is not { } repo) return;
        long now = Environment.TickCount64;
        if (world.FriendNewsAt.TryGetValue(av.Id, out long last) && now - last < (long)FriendNewsGap.TotalMilliseconds) return;
        world.FriendNewsAt[av.Id] = now;
        _ = Task.Run(async () => // 느린 접속자 때문에 이 사람의 화면이 늦어지지 않게
        {
            try
            {
                var owners = repo.FriendOwners(av.Id, account).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (owners.Count == 0) return;
                await Task.WhenAll(world.Sessions.Values.Where(s => !s.IsBot && s.Avatar is not null && s.AccountId is { } a && owners.Contains(a))
                    .Select(s => SafeOwnLineAsync(s, $"{FriendHead}{av.Name} 님이 접속했습니다.", world)));
            }
            catch (Exception ex) { Console.WriteLine($"[Friends] 접속 알림 실패: {ex.Message}"); }
        });
    }

    /// <summary>채팅 줄을 띄웠으면 true.</summary>
    private static async Task<bool> SafeOwnLineAsync(ClientSession s, string line, WorldState world)
    {
        try { return await SendOwnLineAsync(s, line, world); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { return false; }
    }

    /// <summary>받는 계정이 보내는 사람을 수신거부했는지. 운영자의 연락은 막지 않는다.</summary>
    private static bool Refuses(string? receiver, ClientSession sender, WorldState world)
        => !sender.IsOperator && receiver is not null && sender.AccountId is { } from && world.Repo?.IsRefused(receiver, from) == true;

    /// <summary>귓속말을 받을 사람이 수신거부했으면 보낸 사람에게 알리고 true. RefuseTextAsync 다음에 부른다.</summary>
    private static async Task<bool> WhisperRefusedAsync(ClientSession session, ClientSession target, WorldState world)
    {
        if (!Refuses(target.AccountId, session, world)) return false;
        await WordNoticeAsync(session, "상대가 귓속말을 받지 않습니다.", "귓속말");
        return true;
    }
}

public sealed partial class GameRepository
{
    internal const int MaxFriends = 50, MaxRefusals = 50; // 한 계정이 둘 수 있는 수
    private const string NoSuchPerson = "그런 이름의 아바타를 찾지 못했습니다.";

    private string AccountOf(long avatarId) => (string)_db.Query("SELECT account_id FROM avatars WHERE id = ?;", avatarId).Single()["account_id"]!;

    /// <summary>넣은 순서대로. Hidden: 상대가 이 계정을 수신거부해 접속과 위치를 보여 주지 않는다.</summary>
    internal List<(long AvatarId, string Name, bool Hidden)> Friends(string account)
        => _db.Query("SELECT a.id AS id, a.name AS name, a.account_id AS account_id FROM friends f JOIN avatars a ON a.id = f.avatar_id WHERE f.account_id = ? ORDER BY f.created_at, a.id;", account)
            .ConvertAll(r => (Convert.ToInt64(r["id"]), (string)r["name"]!, IsRefused((string)r["account_id"]!, account)));

    /// <summary>이 아바타를 친구로 둔 계정. 아바타의 계정이 수신거부한 사람은 뺀다.</summary>
    internal List<string> FriendOwners(long avatarId, string account)
        => _db.Query("SELECT account_id FROM friends WHERE avatar_id = ?;", avatarId).ConvertAll(r => (string)r["account_id"]!).FindAll(owner => !IsRefused(account, owner));

    internal FriendReply AddFriend(string account, string myName, string name, DateTimeOffset now) => _db.Transaction(() =>
    {
        if (name.Length == 0) return new FriendReply("/친구추가 이름 처럼 적으세요.");
        if (FindPerson(name) is not { } who) return new(NoSuchPerson);
        string theirs = AccountOf(who.Id);
        if (string.Equals(theirs, account, StringComparison.OrdinalIgnoreCase)) return new("내 아바타는 친구로 추가할 수 없습니다.");
        if (Refusals(account).Contains(who.Name, StringComparer.OrdinalIgnoreCase)) return new($"수신거부한 사람입니다. 먼저\n/수신거부해제 {who.Name}\n을 입력하세요.");
        var mine = Friends(account);
        if (mine.Exists(f => f.AvatarId == who.Id)) return new($"{who.Name} 님은 이미 친구입니다.");
        if (mine.Count >= MaxFriends) return new($"친구는 {MaxFriends}명까지 추가할 수 있습니다.");
        _db.Execute("INSERT INTO friends (account_id, avatar_id, created_at) VALUES (?, ?, ?);", account, who.Id, now.ToUnixTimeSeconds());
        string answer = $"{who.Name} 님을 친구로 추가했습니다.\n접속하면 채팅 칸에 알려 줍니다.";
        return IsRefused(theirs, account) ? new(answer) : new(answer, who.Id, $"{myName} 님이 친구로 추가했습니다.");
    });

    internal string RemoveFriend(string account, string name) => _db.Transaction(() =>
    {
        if (name.Length == 0) return "/친구삭제 이름 처럼 적으세요.";
        if (FindPerson(name) is not { } who || !Friends(account).Exists(f => f.AvatarId == who.Id)) return "친구 목록에 없는 이름입니다.";
        _db.Execute("DELETE FROM friends WHERE account_id = ? AND avatar_id = ?;", account, who.Id);
        return $"{who.Name} 님을 친구 목록에서 뺐습니다.";
    });

    internal bool IsRefused(string receiver, string sender)
        => _db.Query("SELECT name FROM refusals WHERE account_id = ? AND refused = ? LIMIT 1;", receiver, sender).Count > 0;

    internal List<string> Refusals(string account)
        => _db.Query("SELECT name FROM refusals WHERE account_id = ? ORDER BY created_at, name;", account).ConvertAll(r => (string)r["name"]!);

    internal string Refuse(string account, string name, DateTimeOffset now) => _db.Transaction(() =>
    {
        if (FindPerson(name) is not { } who) return NoSuchPerson;
        string theirs = AccountOf(who.Id);
        if (string.Equals(theirs, account, StringComparison.OrdinalIgnoreCase)) return "내 아바타는 수신거부할 수 없습니다.";
        var mine = Refusals(account);
        if (mine.Contains(who.Name, StringComparer.OrdinalIgnoreCase)) return $"{who.Name} 님은 이미 수신거부했습니다.";
        if (mine.Count >= MaxRefusals) return $"수신거부는 {MaxRefusals}명까지 할 수 있습니다.";
        _db.Execute("INSERT INTO refusals (account_id, refused, name, created_at) VALUES (?, ?, ?, ?);", account, theirs, who.Name, now.ToUnixTimeSeconds());
        bool friend = Friends(account).Exists(f => f.AvatarId == who.Id);
        if (friend) _db.Execute("DELETE FROM friends WHERE account_id = ? AND avatar_id = ?;", account, who.Id);
        return $"{who.Name} 님의 쪽지, 귓속말, 선물, 기사단 초대를 받지 않습니다." + (friend ? "\n친구 목록에서도 뺐습니다." : "") + $"\n풀려면 /수신거부해제 {who.Name}";
    });

    /// <summary>거부할 때의 이름으로 푼다. 상대가 그 아바타를 지웠어도 풀 수 있다.</summary>
    internal string StopRefusing(string account, string name) => _db.Transaction(() =>
    {
        if (name.Length == 0) return "/수신거부해제 이름 처럼 적으세요.";
        if (Refusals(account).Find(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase) || string.Equals(Program.TruncateCp949(n, 15), name, StringComparison.OrdinalIgnoreCase)) is not { } found)
            return "수신거부한 사람 중에 없는 이름입니다.";
        _db.Execute("DELETE FROM refusals WHERE account_id = ? AND name = ?;", account, found);
        return $"{found} 님의 수신거부를 풀었습니다.";
    });
}
