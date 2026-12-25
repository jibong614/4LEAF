using System.Text;

namespace FourLeafServer;

/// <summary>기사단 명령의 결과. Answer 는 명령한 사람, Tell 은 따로 알릴 아바타와 글, Say 는 Guild 의 단원 채팅 칸에 띄울 글이다.</summary>
internal sealed record GuildReply(string Answer, long Guild = 0, string? Say = null)
{
    public List<(long AvatarId, string Text)> Tell { get; init; } = [];
}

/// <summary>
/// 기사단. 채팅 칸의 /기사단… 명령으로 만들고 초대·신청으로 들어가며, "/단 글"은 어디에 있든 접속한 단원의 채팅 칸에 보인다.
/// 아바타마다 한 기사단에만 든다. 이름은 클라가 아바타 선택과 회원 검색에서 보여 주는 avatars.guild_name 에도 적어 둔다.
/// </summary>
public static partial class Program
{
    private const string GuildHelp = "/기사단 을 입력하면 기사단과 명령을 봅니다.";
    internal const string GuildUsage = "/기사단목록 , /기사단순위\n/기사단신청 기사단 , /기사단만들기 이름\n/기사단초대 이름 , /기사단추방 이름\n/기사단수락 이름 , /기사단거절 이름\n/기사단위임 이름 , /기사단탈퇴\n/기사단해산 기사단\n/단 글 : 단원끼리 대화";
    internal const int MaxGuildNameBytes = 20;

    /// <summary>기사단 명령이면 처리하고 true. PersonalCommandAsync 가 부른다.</summary>
    private static async Task<bool> GuildCommandAsync(ClientSession session, string text, WorldState world)
    {
        text = text.Trim();
        bool talk = text == "/단" || text.StartsWith("/단 ", StringComparison.Ordinal);
        if (!talk && !text.StartsWith("/기사단", StringComparison.Ordinal)) return false;
        if (session.Avatar is not { } av || world.Repo is not { } repo) return true;
        if (talk)
        {
            await GuildTalkAsync(session, text[2..].Trim(), av, repo, world);
            return true;
        }
        string rest = text["/기사단".Length..];
        if (RunGuildCommand(av, rest.Trim(), repo, world, DateTimeOffset.UtcNow) is not { } reply)
        {
            if (rest.Length > 0 && rest[0] != ' ') return false; // "/기사단원 모집" 같은 보통 글
            reply = new(GuildUsage);
        }
        SyncGuilds(world, repo, payer: av.Id);
        _ = Task.Run(async () => // 주사위 방의 잠금을 쥔 채로 다른 접속자에게 보내지 않는다
        {
            await SafeNoticeAsync(session, "기사단", reply.Answer);
            await TellGuildAsync(reply, repo, world);
        });
        return true;
    }

    /// <summary>명령을 한다. 모르는 명령이면 null.</summary>
    private static GuildReply? RunGuildCommand(AvatarRecord av, string text, GameRepository repo, WorldState world, DateTimeOffset now)
    {
        int max = world.Tuning.GuildMembers;
        bool Is(string name, out string arg)
        {
            arg = text.StartsWith(name, StringComparison.Ordinal) ? text[name.Length..].Trim() : "";
            return text.StartsWith(name, StringComparison.Ordinal);
        }
        if (text.Length == 0) return new(GuildText(av, repo, world, now));
        if (text == "도움말") return new(GuildUsage);
        if (text == "목록") return new(GuildListText(repo));
        if (Is("순위", out string rank)) return new(GuildRankText(rank, repo.FindGuildOf(av.Id)?.Guild ?? 0, repo, now));
        if (text == "탈퇴") return repo.LeaveGuild(av.Id);
        if (Is("만들기", out string arg))
        {
            if (GuildNameProblem(arg) is { } problem) return new(problem);
            return world.Words.Find(arg) is not null ? new("이름에 쓸 수 없는 말이 들어 있습니다.") : repo.CreateGuild(av.Id, arg, world.Tuning.GuildCost, now);
        }
        if (Is("초대", out arg)) return repo.InviteToGuild(av.Id, arg, max, now);
        if (Is("신청", out arg)) return repo.ApplyToGuild(av.Id, arg, max, now);
        if (Is("수락", out arg)) return repo.AnswerGuild(av.Id, arg, accept: true, max, now);
        if (Is("거절", out arg)) return repo.AnswerGuild(av.Id, arg, accept: false, max, now);
        if (Is("추방", out arg)) return repo.ExpelFromGuild(av.Id, arg);
        if (Is("위임", out arg)) return repo.HandOverGuild(av.Id, arg);
        if (Is("해산", out arg)) return repo.DisbandGuild(av.Id, arg);
        return null;
    }

    /// <summary>클라의 가장 좁은 칸(NUL 을 뺀 23바이트)과 채팅 한 줄에 들어가는 길이로 정한다. 명령에 적기 쉽게 빈칸은 받지 않는다.</summary>
    internal static string? GuildNameProblem(string name)
        => name.Length < 2 || Cp949.GetByteCount(name) > MaxGuildNameBytes || !name.All(char.IsLetterOrDigit) || Cp949.GetString(Cp949.GetBytes(name)) != name
            ? "기사단 이름은 빈칸 없이 한글 2~10자(영문·숫자는 20자)로 정하세요." : null;

    private static string GuildText(AvatarRecord av, GameRepository repo, WorldState world, DateTimeOffset now)
    {
        var (invites, applied) = repo.GuildsWaiting(av.Id, now);
        if (repo.FindGuildOf(av.Id) is not { } mine)
        {
            var lines = new List<string> { "기사단에 들어 있지 않습니다." };
            if (invites.Count > 0) lines.Add($"초대받음: {NameLines(invites)}\n/기사단수락 이름 으로 들어갑니다.");
            if (applied.Count > 0) lines.Add($"신청함: {NameLines(applied)}");
            lines.Add(world.Tuning.GuildCost > 0 ? $"만드는 데 {world.Tuning.GuildCost:N0} GP가 듭니다." : "무료로 만들 수 있습니다.");
            return string.Join('\n', lines.Append(GuildUsage));
        }
        var members = repo.GuildMembers(mine.Guild);
        var here = OnlineAvatars(world);
        var on = members.Where(m => here.ContainsKey(m.AvatarId)).Select(m => m.Name).ToList();
        var off = members.Where(m => !here.ContainsKey(m.AvatarId)).Select(m => m.Name).ToList();
        string text = $"{mine.GuildName} 기사단\n단장 {members.Find(m => m.Leader)?.Name}, 단원 {members.Count}/{world.Tuning.GuildMembers}명\n접속 중: {NameLines(on)}";
        if (off.Count > 0) text += $"\n접속 안 함: {NameLines(off)}";
        if (mine.Leader && repo.GuildApplicants(mine.Guild, now) is { Count: > 0 } wait) text += $"\n신청: {NameLines(wait.ConvertAll(w => w.Name))}\n/기사단수락 이름 으로 받습니다.";
        if (repo.GuildRanks(MonthOf(now)).Find(x => x.GuildId == mine.Guild) is { } score) text += $"\n이번 달 주사위 {score.Rank}위 ({Score(score.Wins, score.Losses)})";
        return text + "\n명령은 /기사단도움말";
    }

    private static string GuildListText(GameRepository repo)
    {
        var all = repo.ListGuilds();
        return all.Count == 0 ? "아직 기사단이 없습니다. /기사단만들기 이름 으로 만드세요."
            : $"기사단 {all.Count}개\n" + string.Join('\n', all.Take(12).Select(g => $"{g.Name} (단장 {g.Members.Find(m => m.Leader)?.Name}, {g.Members.Count}명)"))
                + (all.Count > 12 ? "\n…" : "") + "\n/기사단신청 기사단 으로 신청합니다.";
    }

    /// <summary>안내 창이 옆으로 길어지지 않게 네 이름마다 줄을 바꾼다.</summary>
    private static string NameLines(List<string> names) => string.Join(",\n  ", names.Chunk(4).Select(four => string.Join(", ", four)));

    private static Dictionary<long, ClientSession> OnlineAvatars(WorldState world)
    {
        var found = new Dictionary<long, ClientSession>();
        foreach (var s in world.Sessions.Values) if (!s.IsBot && s.Avatar is { } av) found[av.Id] = s;
        return found;
    }

    /// <summary>DB 의 기사단 이름을 접속 중인 아바타에 옮긴다. 기사단이 바뀔 때마다 부른다. 만드는 비용을 낸 payer 는 GP 도 옮긴다.</summary>
    private static void SyncGuilds(WorldState world, GameRepository repo, long payer = 0)
    {
        foreach (var (id, s) in OnlineAvatars(world))
        {
            if (repo.GuildColumns(id) is not { } now || s.Avatar is not { } av || av.Id != id) continue;
            uint gp = id == payer ? now.Gp : av.Gp;
            if (av.GuildName != now.Name || av.Gp != gp) s.Avatar = av with { GuildName = now.Name, Gp = gp };
        }
    }

    private static async Task TellGuildAsync(GuildReply reply, GameRepository repo, WorldState world)
    {
        var here = OnlineAvatars(world);
        await Task.WhenAll(reply.Tell.Where(t => here.ContainsKey(t.AvatarId)).Select(t => SafeNoticeAsync(here[t.AvatarId], "기사단", t.Text)));
        if (reply.Say is { } say) await GuildSayAsync(reply.Guild, "[기사단] ", say, repo, world);
    }

    // ───────────────────────── 단원끼리 대화 ─────────────────────────

    /// <summary>귓속말처럼 대화 금지와 금칙어만 보고, 내용은 운영 화면과 로그에 남기지 않는다.</summary>
    private static async Task GuildTalkAsync(ClientSession session, string text, AvatarRecord av, GameRepository repo, WorldState world)
    {
        if (repo.FindGuildOf(av.Id) is not { } mine) { await PushNoticeAsync(session, "기사단", "기사단에 들어 있지 않습니다."); return; }
        if (text.Length == 0) { await PushNoticeAsync(session, "기사단", "/단 글 처럼 적으면 접속한 단원에게 보입니다."); return; }
        if (await MutedAsync(session)) return;
        if (world.Words.Find(text) is not null) { await WordNoticeAsync(session, "쓸 수 없는 말이 들어 있어 보내지 않았습니다."); return; }
        _ = Task.Run(() => GuildSayAsync(mine.Guild, "[기사단] ", $"{av.Name}: {text}", repo, world));
    }

    private static async Task GuildSayAsync(long guild, string head, string text, GameRepository repo, WorldState world)
    {
        var here = OnlineAvatars(world);
        var lines = SplitCp949(text, ChatBytes - Cp949.GetByteCount(head)).ConvertAll(line => head + line);
        await Task.WhenAll(repo.GuildMembers(guild).Where(m => here.ContainsKey(m.AvatarId)).Select(async m =>
        {
            try { foreach (string line in lines) await SendOwnLineAsync(here[m.AvatarId], line, world); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
        }));
    }

    /// <summary>두 바이트 글자를 자르지 않고 나눈다.</summary>
    internal static List<string> SplitCp949(string text, int maxBytes)
    {
        var lines = new List<string>();
        var line = new StringBuilder();
        int used = 0;
        foreach (char c in text)
        {
            int size = Cp949.GetByteCount([c]);
            if (used + size > maxBytes) { lines.Add(line.ToString()); line.Clear(); used = 0; }
            line.Append(c);
            used += size;
        }
        if (line.Length > 0) lines.Add(line.ToString());
        return lines;
    }

    /// <summary>
    /// 지금 있는 곳의 채팅 칸에 한 줄을 띄운다. 클라는 채팅의 화자를 같은 곳에 있는 사람 중에서 찾으므로 /날씨 의 답처럼 본인이 한 말로 보낸다.
    /// 월드맵처럼 채팅 칸이 없거나 화면을 여는 중이면 보내지 않는다. 방의 잠금을 쥐고 부르지 않는다. 보냈으면 true.
    /// </summary>
    internal static async Task<bool> SendOwnLineAsync(ClientSession s, string line, WorldState world)
    {
        string agent = s.CurrentAgent;
        uint me = (uint)s.SessionId;
        async Task<bool> Send(byte ch, byte[] packet) { await SendPacketAsync(s, ch, packet); return true; }
        if (s.D1Room is { } room)
        {
            bool playing;
            await room.Lock.WaitAsync();
            try { playing = room.Playing && room.Active.Contains(s.SessionId); }
            finally { room.Lock.Release(); }
            return await Send(10, (playing ? Pw(5003).U32(me).U8(1) : Pw(308).U32(me)).CStr(line).ToArray());
        }
        else if (IsDiceTownAgent(agent)) return await Send(10, Pw(209).U32(me).CStr(line).ToArray());
        else if (IsChatTownAgent(agent))
        {
            if (s.InChatRoom) { if (s.ChatRoomReady) return await Send(11, Pw(6).U32(me).U8(1).CStr(line).ToArray()); }
            else if (s.ShownWeather >= 0) return await Send(11, Pw(8).U32(me).CStr(line).ToArray());
        }
        else if (GetHallKind(agent) is var hall && hall != HallKind.None)
            return await Send(11, (s.InChatRoom ? Pw(4).U32(me).U8(1) : Pw(hall == HallKind.Speech ? 5u : 6u).U32(me)).CStr(line).ToArray());
        else if (IsShopAgent(agent)) return await Send(10, Pw(IsDressLayout(GetShopKind(agent)) ? 5u : 6u).U32(me).CStr(line).ToArray());
        else if (OpsOf(GetRegionKind(agent)) is { } ops && (!HasChannels(agent) || s.ChannelReady)) return await Send(10, Pw((uint)ops.Chat).U32(me).CStr(line).ToArray());
        return false;
    }

    /// <summary>접속하지 않은 동안 온 초대와 신청. 접속마다 한 번, 처음 여는 지역 화면에서 알린다. 알릴 것이 없으면 null.</summary>
    private static string? UntoldGuild(ClientSession session, WorldState world, DateTimeOffset now)
    {
        if (session.GuildTold || session.Avatar is not { } av || world.Repo is not { } repo) return null;
        session.GuildTold = true;
        if (repo.FindGuildOf(av.Id) is { } mine)
            return mine.Leader && repo.GuildApplicants(mine.Guild, now).Count is > 0 and var n ? $"기사단에 들어오려는 신청이 {n}건 있습니다. 채팅 칸에 /기사단 을 입력하세요." : null;
        var invites = repo.GuildsWaiting(av.Id, now).Invites;
        return invites.Count > 0 ? $"{NameLines(invites)} 기사단에서 초대했습니다. 채팅 칸에 /기사단 을 입력하세요." : null;
    }

    // ───────────────────────── 관리 프로그램 ─────────────────────────

    private static AdminResponse HandleGuildAdmin(AdminRequest req, GameRepository repo, WorldState world)
    {
        List<AdminGuild> All()
        {
            var here = OnlineAvatars(world);
            string month = MonthOf(DateTimeOffset.UtcNow);
            var now = repo.GuildRanks(month).ToDictionary(x => x.GuildId);
            var last = repo.GuildRanks(AddMonths(month, -1)).ToDictionary(x => x.GuildId);
            return repo.ListGuilds().ConvertAll(g => g with
            {
                Members = g.Members.ConvertAll(m => m with { Online = here.ContainsKey(m.AvatarId) }),
                ThisMonth = now.GetValueOrDefault(g.Id), LastMonth = last.GetValueOrDefault(g.Id),
            });
        }
        if (req.Cmd == "guilds") return new(true) { Guilds = All() };
        if (repo.ListGuilds().Find(g => g.Id == req.GuildId) is not { } guild) return Fail("이미 없어진 기사단입니다.");
        GuildReply reply;
        if (req.Cmd == "renameGuild")
        {
            string name = (req.Text ?? "").Trim();
            if (GuildNameProblem(name) is { } problem) return Fail(problem);
            if (!repo.RenameGuild(guild.Id, name)) return Fail("이미 있는 기사단 이름입니다.");
            reply = new($"기사단 이름을 '{guild.Name}'에서 '{name}'(으)로 바꿨습니다.", guild.Id, $"운영자가 기사단 이름을 {name}(으)로 바꿨습니다.");
        }
        else if (req.Cmd == "deleteGuild")
        {
            repo.DeleteGuild(guild.Id);
            reply = new($"'{guild.Name}' 기사단을 해산했습니다.") { Tell = guild.Members.ConvertAll(m => (m.AvatarId, $"운영자가 {guild.Name} 기사단을 해산했습니다.")) };
        }
        else
        {
            if (guild.Members.Find(m => m.AvatarId == req.AvatarId) is not { } who) return Fail("이미 기사단에서 나간 아바타입니다.");
            if (req.Cmd == "setGuildLeader")
            {
                if (who.Leader) return Fail("이미 단장입니다.");
                repo.SetGuildLeader(guild.Id, who.AvatarId);
                reply = new($"'{guild.Name}' 기사단의 단장을 '{who.Name}'(으)로 바꿨습니다.", guild.Id, $"운영자가 {who.Name} 님을 단장으로 정했습니다.");
            }
            else
            {
                repo.RemoveGuildMember(who.AvatarId);
                bool gone = guild.Members.Count == 1;
                reply = new($"'{who.Name}'을(를) '{guild.Name}' 기사단에서 내보냈습니다." + (gone ? " 남은 단원이 없어 기사단도 없어졌습니다." : ""), guild.Id, gone ? null : $"{who.Name} 님이 기사단에서 나갔습니다.")
                    { Tell = [(who.AvatarId, $"운영자가 {guild.Name} 기사단에서 내보냈습니다.")] };
            }
        }
        SyncGuilds(world, repo);
        _ = Task.Run(() => TellGuildAsync(reply, repo, world)); // 느린 접속자를 기다리지 않는다
        Console.WriteLine($"[Admin] {reply.Answer}");
        return Done(reply.Answer);
    }
}

/// <summary>아바타 한 명의 기사단.</summary>
internal readonly record struct GuildSeat(long Guild, string GuildName, bool Leader);

public sealed partial class GameRepository
{
    private const int MaxGuildInvites = 20, MaxGuildApplicants = 30, MaxGuildApplies = 3; // 기사단의 초대, 기사단이 받은 신청, 한 아바타의 신청
    internal static readonly TimeSpan KeepGuildRequests = TimeSpan.FromDays(7);
    private const string LeaderOnly = "단장만 할 수 있습니다.", NoGuild = "기사단에 들어 있지 않습니다.", NoPerson = "그런 이름의 아바타를 찾지 못했습니다.";

    internal GuildSeat? FindGuildOf(long avatarId)
        => _db.Query("SELECT m.guild_id AS guild_id, m.leader AS leader, g.name AS name FROM guild_members m JOIN guilds g ON g.id = m.guild_id WHERE m.avatar_id = ?;", avatarId).SingleOrDefault() is { } r
            ? new(Convert.ToInt64(r["guild_id"]), (string)r["name"]!, Convert.ToInt32(r["leader"]) != 0) : null;

    /// <summary>단장, 들어온 순서대로.</summary>
    internal List<AdminGuildMember> GuildMembers(long guild)
        => _db.Query("SELECT a.id AS id, a.name AS name, a.account_id AS account_id, m.leader AS leader, m.joined_at AS joined_at FROM guild_members m JOIN avatars a ON a.id = m.avatar_id WHERE m.guild_id = ? ORDER BY m.leader DESC, m.joined_at, a.id;", guild)
            .ConvertAll(r => new AdminGuildMember(Convert.ToInt64(r["id"]), (string)r["name"]!, (string)r["account_id"]!, Convert.ToInt32(r["leader"]) != 0, DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(r["joined_at"]))));

    /// <summary>단원이 많은 기사단부터.</summary>
    internal List<AdminGuild> ListGuilds()
        => _db.Query("SELECT id, name, created_at FROM guilds;").ConvertAll(r => new AdminGuild(Convert.ToInt64(r["id"]), (string)r["name"]!, DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(r["created_at"])), GuildMembers(Convert.ToInt64(r["id"]))))
            .OrderByDescending(g => g.Members.Count).ThenBy(g => g.Id).ToList();

    internal (string Name, uint Gp)? GuildColumns(long avatarId)
        => _db.Query("SELECT guild_name, gp FROM avatars WHERE id = ?;", avatarId).SingleOrDefault() is { } r ? ((string)(r["guild_name"] ?? ""), Convert.ToUInt32(r["gp"])) : null;

    private static long Cutoff(DateTimeOffset now) => (now - KeepGuildRequests).ToUnixTimeSeconds();

    /// <summary>이 아바타를 초대한 기사단과 이 아바타가 신청한 기사단.</summary>
    internal (List<string> Invites, List<string> Applied) GuildsWaiting(long avatarId, DateTimeOffset now)
    {
        List<string> Names(int invited) => _db.Query("SELECT g.name AS name FROM guild_requests q JOIN guilds g ON g.id = q.guild_id WHERE q.avatar_id = ? AND q.invited = ? AND q.created_at > ? ORDER BY q.created_at;",
            avatarId, invited, Cutoff(now)).ConvertAll(r => (string)r["name"]!);
        return (Names(1), Names(0));
    }

    internal List<(long Id, string Name)> GuildApplicants(long guild, DateTimeOffset now)
        => _db.Query("SELECT a.id AS id, a.name AS name FROM guild_requests q JOIN avatars a ON a.id = q.avatar_id WHERE q.guild_id = ? AND q.invited = 0 AND q.created_at > ? ORDER BY q.created_at;", guild, Cutoff(now))
            .ConvertAll(r => (Convert.ToInt64(r["id"]), (string)r["name"]!));

    /// <summary>아바타 이름이나 게임에 보이는 앞 15바이트로 찾는다.</summary>
    private (long Id, string Name)? FindPerson(string name)
    {
        if (name.Length == 0) return null;
        var all = _db.Query("SELECT id, name FROM avatars WHERE name = ? OR substr(name, 1, length(?)) = ? COLLATE NOCASE;", name, name, name).ConvertAll(r => (Id: Convert.ToInt64(r["id"]), Name: (string)r["name"]!));
        foreach (var a in all) if (string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) return a;
        foreach (var a in all) if (string.Equals(Program.TruncateCp949(a.Name, 15), name, StringComparison.OrdinalIgnoreCase)) return a;
        return null;
    }

    private (long Id, string Name)? FindGuild(string name)
        => _db.Query("SELECT id, name FROM guilds WHERE name = ?;", name).SingleOrDefault() is { } r ? (Convert.ToInt64(r["id"]), (string)r["name"]!) : null;

    private string NameOfAvatar(long id) => _db.Query("SELECT name FROM avatars WHERE id = ?;", id).SingleOrDefault()?["name"] as string ?? "";
    private int CountGuild(long guild) => _db.Query("SELECT avatar_id FROM guild_members WHERE guild_id = ?;", guild).Count;
    private long LeaderOf(long guild) => Convert.ToInt64(_db.Query("SELECT avatar_id FROM guild_members WHERE guild_id = ? AND leader = 1;", guild).Single()["avatar_id"]);
    private int CountRequests(string column, long id, int invited, DateTimeOffset now)
        => _db.Query($"SELECT avatar_id FROM guild_requests WHERE {column} = ? AND invited = ? AND created_at > ?;", id, invited, Cutoff(now)).Count;
    private bool HasRequest(long guild, long avatar, int invited, DateTimeOffset now)
        => _db.Query("SELECT avatar_id FROM guild_requests WHERE guild_id = ? AND avatar_id = ? AND invited = ? AND created_at > ?;", guild, avatar, invited, Cutoff(now)).Count > 0;
    private void AddRequest(long guild, long avatar, int invited, DateTimeOffset now)
    {
        _db.Execute("DELETE FROM guild_requests WHERE created_at <= ?;", Cutoff(now));
        _db.Execute("INSERT INTO guild_requests (guild_id, avatar_id, invited, created_at) VALUES (?, ?, ?, ?);", guild, avatar, invited, now.ToUnixTimeSeconds());
    }

    private void JoinCore(long guild, string guildName, long avatar, bool leader, DateTimeOffset now)
    {
        _db.Execute("INSERT INTO guild_members (avatar_id, guild_id, leader, joined_at) VALUES (?, ?, ?, ?);", avatar, guild, leader ? 1 : 0, now.ToUnixTimeSeconds());
        _db.Execute("UPDATE avatars SET guild_name = ? WHERE id = ?;", guildName, avatar);
        _db.Execute("DELETE FROM guild_requests WHERE avatar_id = ?;", avatar);
    }

    private void RemoveCore(long avatar)
    {
        _db.Execute("DELETE FROM guild_members WHERE avatar_id = ?;", avatar);
        _db.Execute("UPDATE avatars SET guild_name = '' WHERE id = ?;", avatar);
        FixGuilds();
    }

    private void DeleteCore(long guild)
    {
        _db.Execute("UPDATE avatars SET guild_name = '' WHERE id IN (SELECT avatar_id FROM guild_members WHERE guild_id = ?);", guild);
        _db.Execute("DELETE FROM guilds WHERE id = ?;", guild);
    }

    private void SetLeaderCore(long guild, long avatar)
        => _db.Execute("UPDATE guild_members SET leader = CASE WHEN avatar_id = ? THEN 1 ELSE 0 END WHERE guild_id = ?;", avatar, guild);

    /// <summary>단장이 없어진 기사단은 가장 먼저 들어온 단원이 맡고, 아무도 없으면 지운다. 아바타나 계정을 지운 뒤에도 부른다.</summary>
    private void FixGuilds()
    {
        foreach (var r in _db.Query("SELECT id FROM guilds WHERE id NOT IN (SELECT guild_id FROM guild_members WHERE leader = 1);"))
        {
            long guild = Convert.ToInt64(r["id"]);
            if (_db.Query("SELECT avatar_id FROM guild_members WHERE guild_id = ? ORDER BY joined_at, avatar_id LIMIT 1;", guild).SingleOrDefault() is { } next) SetLeaderCore(guild, Convert.ToInt64(next["avatar_id"]));
            else _db.Execute("DELETE FROM guilds WHERE id = ?;", guild);
        }
    }

    internal GuildReply CreateGuild(long me, string name, int cost, DateTimeOffset now) => _db.Transaction(() =>
    {
        if (FindGuildOf(me) is not null) return new GuildReply("이미 기사단에 들어 있습니다.");
        if (FindGuild(name) is not null) return new("이미 있는 기사단 이름입니다.");
        if (cost > 0 && !AdjustPointsCore(me, -cost, 0, $"Guild {name}").Ok) return new($"기사단을 만들려면 {cost:N0} GP가 필요합니다.");
        _db.Execute("INSERT INTO guilds (name, created_at) VALUES (?, ?);", name, now.ToUnixTimeSeconds());
        JoinCore(FindGuild(name)!.Value.Id, name, me, leader: true, now);
        return new($"{name} 기사단을 만들었습니다." + (cost > 0 ? $" {cost:N0} GP를 썼습니다." : "") + "\n/기사단초대 이름 으로 단원을 모으세요.");
    });

    internal GuildReply InviteToGuild(long me, string name, int max, DateTimeOffset now) => _db.Transaction(() =>
    {
        if (FindGuildOf(me) is not { } mine) return new GuildReply(NoGuild);
        if (!mine.Leader) return new(LeaderOnly);
        if (FindPerson(name) is not { } who) return new(NoPerson);
        if (FindGuildOf(who.Id) is { } other) return new(other.Guild == mine.Guild ? "이미 우리 단원입니다." : $"{who.Name} 님은 다른 기사단에 들어 있습니다.");
        if (CountGuild(mine.Guild) >= max) return new($"단원은 {max}명까지 둘 수 있습니다.");
        if (HasRequest(mine.Guild, who.Id, 0, now)) return JoinReply(mine, who, now, "이미 신청한 사람이라 바로 들어왔습니다.");
        if (IsRefused(AccountOf(who.Id), AccountOf(me))) return new("상대가 초대를 받지 않습니다.");
        if (HasRequest(mine.Guild, who.Id, 1, now)) return new("이미 초대했습니다. 답을 기다리는 중입니다.");
        if (CountRequests("guild_id", mine.Guild, 1, now) >= MaxGuildInvites) return new($"답을 기다리는 초대는 {MaxGuildInvites}건까지 둘 수 있습니다.");
        AddRequest(mine.Guild, who.Id, 1, now);
        return new($"{who.Name} 님을 초대했습니다. 7일 안에 답하면 됩니다.") { Tell = [(who.Id, $"{NameOfAvatar(me)} 님이 {mine.GuildName} 기사단에 초대했습니다.\n/기사단수락 {mine.GuildName}\n/기사단거절 {mine.GuildName}")] };
    });

    internal GuildReply ApplyToGuild(long me, string name, int max, DateTimeOffset now) => _db.Transaction(() =>
    {
        if (FindGuildOf(me) is not null) return new GuildReply("이미 기사단에 들어 있습니다.");
        if (FindGuild(name) is not { } guild) return new("그런 기사단을 찾지 못했습니다. /기사단목록 으로 확인하세요.");
        if (CountGuild(guild.Id) >= max) return new("단원이 가득 찬 기사단입니다.");
        if (HasRequest(guild.Id, me, 1, now)) return JoinReply(new(guild.Id, guild.Name, false), (me, NameOfAvatar(me)), now, $"초대받은 기사단이라 바로 들어갔습니다.\n{TalkHint}");
        if (HasRequest(guild.Id, me, 0, now)) return new("이미 신청했습니다. 단장의 답을 기다리는 중입니다.");
        if (CountRequests("avatar_id", me, 0, now) >= MaxGuildApplies) return new($"신청은 한 번에 기사단 {MaxGuildApplies}곳까지 할 수 있습니다.");
        if (CountRequests("guild_id", guild.Id, 0, now) >= MaxGuildApplicants) return new("신청이 많이 밀린 기사단입니다. 나중에 다시 해 주세요.");
        AddRequest(guild.Id, me, 0, now);
        string mine = NameOfAvatar(me);
        return new($"{guild.Name} 기사단에 신청했습니다. 단장이 받아 주면 들어갑니다.") { Tell = [(LeaderOf(guild.Id), $"{mine} 님이 기사단에 들어오려고 합니다.\n/기사단수락 {mine}\n/기사단거절 {mine}")] };
    });

    private const string TalkHint = "/단 글 로 단원과 대화합니다.";

    private GuildReply JoinReply(GuildSeat guild, (long Id, string Name) who, DateTimeOffset now, string answer)
    {
        JoinCore(guild.Guild, guild.GuildName, who.Id, leader: false, now);
        return new(answer, guild.Guild, $"{who.Name} 님이 들어왔습니다.");
    }

    /// <summary>단장이면 받은 신청에, 기사단이 없으면 받은 초대에 답한다. 하나뿐이면 이름을 적지 않아도 된다.</summary>
    internal GuildReply AnswerGuild(long me, string name, bool accept, int max, DateTimeOffset now) => _db.Transaction(() =>
    {
        if (FindGuildOf(me) is { } mine)
        {
            if (!mine.Leader) return new GuildReply(LeaderOnly);
            var wait = GuildApplicants(mine.Guild, now);
            if (wait.Count == 0) return new("받은 신청이 없습니다.");
            if (name.Length == 0 && wait.Count > 1) return new("신청한 사람의 이름을 적어 주세요. /기사단 으로 볼 수 있습니다.");
            long id = name.Length == 0 ? wait[0].Id : FindPerson(name)?.Id ?? 0;
            int at = wait.FindIndex(w => w.Id == id);
            if (at < 0) return new("그 이름으로 온 신청이 없습니다.");
            if (!accept)
            {
                _db.Execute("DELETE FROM guild_requests WHERE guild_id = ? AND avatar_id = ?;", mine.Guild, id);
                return new($"{wait[at].Name} 님의 신청을 거절했습니다.") { Tell = [(id, $"{mine.GuildName} 기사단에서 신청을 받지 않았습니다.")] };
            }
            if (CountGuild(mine.Guild) >= max) return new($"단원은 {max}명까지 둘 수 있습니다.");
            return JoinReply(mine, wait[at], now, $"{wait[at].Name} 님을 단원으로 받았습니다.") with { Tell = [(id, $"{mine.GuildName} 기사단에 들어갔습니다.\n{TalkHint}")] };
        }
        var invites = GuildsWaiting(me, now).Invites;
        if (invites.Count == 0) return new("받은 초대가 없습니다.");
        if (name.Length == 0 && invites.Count > 1) return new("기사단 이름을 적어 주세요. /기사단 으로 볼 수 있습니다.");
        string pick = name.Length == 0 ? invites[0] : name;
        if (!invites.Contains(pick, StringComparer.OrdinalIgnoreCase) || FindGuild(pick) is not { } guild) return new("그 기사단에서 온 초대가 없습니다.");
        var who = (me, NameOfAvatar(me));
        if (!accept)
        {
            _db.Execute("DELETE FROM guild_requests WHERE guild_id = ? AND avatar_id = ?;", guild.Id, me);
            return new($"{guild.Name} 기사단의 초대를 거절했습니다.") { Tell = [(LeaderOf(guild.Id), $"{who.Item2} 님이 초대를 거절했습니다.")] };
        }
        if (CountGuild(guild.Id) >= max) return new("단원이 가득 찬 기사단입니다.");
        return JoinReply(new(guild.Id, guild.Name, false), who, now, $"{guild.Name} 기사단에 들어갔습니다.\n{TalkHint}");
    });

    internal GuildReply LeaveGuild(long me) => _db.Transaction(() =>
    {
        if (FindGuildOf(me) is not { } mine) return new GuildReply(NoGuild);
        if (mine.Leader) return new(CountGuild(mine.Guild) == 1 ? $"단장은 /기사단해산 {mine.GuildName} 으로 기사단을 없앱니다." : "단장은 바로 나갈 수 없습니다. /기사단위임 이름 으로 단장을 넘긴 뒤에 나가세요.");
        RemoveCore(me);
        return new($"{mine.GuildName} 기사단에서 나왔습니다.", mine.Guild, $"{NameOfAvatar(me)} 님이 나갔습니다.");
    });

    /// <summary>단장이 자기 단원에게 하는 일. 할 수 없으면 이유를 돌려준다.</summary>
    private GuildReply OnMember(long me, string name, string self, Func<GuildSeat, (long Id, string Name), GuildReply> act) => _db.Transaction(() =>
    {
        if (FindGuildOf(me) is not { } mine) return new GuildReply(NoGuild);
        if (!mine.Leader) return new(LeaderOnly);
        if (FindPerson(name) is not { } who || FindGuildOf(who.Id)?.Guild != mine.Guild) return new("그런 이름의 단원이 없습니다.");
        return who.Id == me ? new(self) : act(mine, who);
    });

    internal GuildReply ExpelFromGuild(long me, string name) => OnMember(me, name, "자신은 내보낼 수 없습니다.", (mine, who) =>
    {
        RemoveCore(who.Id);
        return new($"{who.Name} 님을 내보냈습니다.", mine.Guild, $"{who.Name} 님이 나갔습니다.") { Tell = [(who.Id, $"{mine.GuildName} 기사단에서 나오게 되었습니다.")] };
    });

    internal GuildReply HandOverGuild(long me, string name) => OnMember(me, name, "이미 단장입니다.", (mine, who) =>
    {
        SetLeaderCore(mine.Guild, who.Id);
        return new($"{who.Name} 님에게 단장을 넘겼습니다.", mine.Guild, $"{who.Name} 님이 단장이 되었습니다.") { Tell = [(who.Id, $"{mine.GuildName} 기사단의 단장이 되었습니다.")] };
    });

    /// <summary>되돌릴 수 없으므로 기사단 이름을 적어야 한다.</summary>
    internal GuildReply DisbandGuild(long me, string name) => _db.Transaction(() =>
    {
        if (FindGuildOf(me) is not { } mine) return new GuildReply(NoGuild);
        if (!mine.Leader) return new(LeaderOnly);
        if (!string.Equals(name, mine.GuildName, StringComparison.OrdinalIgnoreCase)) return new($"해산하면 되돌릴 수 없습니다. 정말 해산하려면\n/기사단해산 {mine.GuildName}\n을 입력하세요.");
        var others = GuildMembers(mine.Guild).Where(m => m.AvatarId != me).Select(m => (m.AvatarId, $"{mine.GuildName} 기사단이 해산했습니다.")).ToList();
        DeleteCore(mine.Guild);
        return new($"{mine.GuildName} 기사단을 해산했습니다.") { Tell = others };
    });

    internal bool RenameGuild(long guild, string name) => _db.Transaction(() =>
    {
        if (FindGuild(name) is { } same && same.Id != guild) return false;
        _db.Execute("UPDATE guilds SET name = ? WHERE id = ?;", name, guild);
        _db.Execute("UPDATE avatars SET guild_name = ? WHERE id IN (SELECT avatar_id FROM guild_members WHERE guild_id = ?);", name, guild);
        return true;
    });

    internal void DeleteGuild(long guild) => _db.Transaction(() => { DeleteCore(guild); return true; });
    internal void SetGuildLeader(long guild, long avatar) => _db.Transaction(() => { SetLeaderCore(guild, avatar); return true; });
    internal void RemoveGuildMember(long avatar) => _db.Transaction(() => { RemoveCore(avatar); return true; });
}
