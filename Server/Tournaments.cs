namespace FourLeafServer;

/// <summary>
/// 주사위 대회. 운영자가 만들면 "/대회 참가"로 신청을 받고, 시작 시각에 대진을 무작위로 짠다. 짝이 없는 사람은 한 회전을 그냥 올라간다.
/// 상대와 둘이서 주사위의 잔영을 한 판 하면 전적과 같은 기준(D1Outcomes)으로 승자가 저절로 정해진다. 어느 방에서 해도 된다.
/// 회전의 시간이 다 되면 접속해 있는 사람이 올라가고, 둘 다 있거나 없으면 추첨한다. 운영자가 승자를 정할 수도 있다.
/// 진행은 모두 DB 에 있어 서버를 다시 켜도 이어진다. WorldState.Tournament 는 그 사본이고 TournamentGate 를 쥐고 바꾼다.
/// </summary>
public static partial class Program
{
    private const string TournamentCommand = "/대회";
    private const int TournamentLines = 8; // 한 창에 보여 줄 대진 수
    private static readonly TimeSpan TournamentLateStart = TimeSpan.FromMinutes(10);

    private static string Kst(DateTimeOffset t, string format) => t.ToOffset(TimeSpan.FromHours(9)).ToString(format);

    /// <summary>서버를 켤 때 부른다. 꺼져 있던 동안 지난 시각은 미뤄 아무도 억울하게 지지 않게 한다.</summary>
    internal static void ResumeTournament(WorldState world, DateTimeOffset now)
    {
        if (world.Repo is not { } repo) return;
        lock (world.TournamentGate)
        {
            if (repo.ActiveTournament() is { } t)
            {
                if (t.State == TournamentState.Open && t.StartAt < now) repo.MoveTournament(t.Id, now + TournamentLateStart, null);
                if (t.State == TournamentState.Running && t.RoundEndsAt < now.AddMinutes(t.RoundMinutes)) repo.MoveTournament(t.Id, t.StartAt, now.AddMinutes(t.RoundMinutes));
            }
            world.Tournament = repo.ActiveTournament();
        }
    }

    /// <summary>시작할 때가 된 대회의 대진을 짜고, 시간이 다 된 회전을 끝낸다. 1초마다 부른다.</summary>
    internal static void TickTournament(WorldState world, DateTimeOffset now)
    {
        if (world.Tournament is not { } seen || world.Repo is not { } repo) return;
        if (seen.State == TournamentState.Open ? seen.StartAt > now : !(seen.RoundEndsAt <= now)) return;
        lock (world.TournamentGate)
        {
            if (world.Tournament is not { } t) return;
            if (t.State == TournamentState.Open)
            {
                if (t.StartAt > now) return;
                bool begun = repo.StartTournament(t.Id, now);
                world.Tournament = repo.ActiveTournament();
                Console.WriteLine(begun ? $"[대회] '{t.Name}' 시작: {t.Players.Count}명" : $"[대회] '{t.Name}' 취소: 참가자가 모자랍니다.");
                if (begun) TellMatches(world);
                else TellPlayers(world, t, $"[대회] 참가자가 모자라 '{t.Name}' 대회를 취소했습니다.");
                return;
            }
            if (!(t.RoundEndsAt <= now)) return;
            var online = OnlineAvatars(world);
            bool Here(long player) => t.Players.Find(p => p.Id == player)?.AvatarId is { } id && online.ContainsKey(id);
            foreach (var m in t.Matches.Where(m => m.Round == t.Round && m.Winner is null))
            {
                long b = m.B!.Value, winner = Here(m.A) != Here(b) ? Here(m.A) ? m.A : b : Random.Shared.Next(2) == 0 ? m.A : b;
                if (Settle(world, repo, m.Id, winner, "시간이 다 돼", now)) return; // 다음 회전으로 넘어갔다
            }
        }
    }

    /// <summary>전적에 넣은 한 판이 대회의 경기였으면 승자를 정한다. r.Lock 안에서 부르므로 방으로 보내는 일은 따로 한다.</summary>
    internal static void SettleTournamentGame(D1Room r, List<DiceResult> results, WorldState world)
    {
        if (world.Tournament is not { State: TournamentState.Running } || world.Repo is not { } repo || r.Players.Count != 2 || r.Players.Any(p => p.IsBot || p.Avatar is null)) return;
        try
        {
            lock (world.TournamentGate)
            {
                if (world.Tournament is not { State: TournamentState.Running } t) return;
                long? Of(int i) => t.Players.Find(p => p.AvatarId == r.Players[i].Avatar!.Id)?.Id;
                if (Of(0) is not { } a || Of(1) is not { } b) return;
                if (t.Matches.Find(m => m.Round == t.Round && m.Winner is null && (m.A == a && m.B == b || m.A == b && m.B == a)) is not { } match) return;
                bool Is(int i, DiceOutcome outcome) => results.Exists(x => x.Player == r.Players[i] && x.Outcome == outcome);
                // 이긴 사람. 한 사람만 도중에 나갔으면 남은 사람이 이긴다. 셀 수 없는 판이면 다시 한다
                long? winner = Is(0, DiceOutcome.Win) || Is(1, DiceOutcome.Leave) && !Is(0, DiceOutcome.Leave) ? a : Is(1, DiceOutcome.Win) || Is(0, DiceOutcome.Leave) && !Is(1, DiceOutcome.Leave) ? b : null;
                if (winner is { } won) Settle(world, repo, match.Id, won, "", DateTimeOffset.UtcNow);
                else TellPlayers(world, t, "[대회] 승부가 나지 않은 판입니다. 다시 해 주세요.", a, b);
            }
        }
        catch (Exception ex) { Console.WriteLine($"[대회] 결과를 남기지 못했습니다: {ex.Message}"); } // 대회 때문에 게임이 끊기지 않게
    }

    /// <summary>경기의 승자를 적고 알린다. 회전이 끝나 다음으로 넘어갔거나 대회가 끝났으면 true. TournamentGate 안에서 부른다.</summary>
    private static bool Settle(WorldState world, GameRepository repo, long match, long winner, string why, DateTimeOffset now)
    {
        if (world.Tournament is not { } t || t.Matches.Find(m => m.Id == match) is not { } m) return false;
        if (!repo.SetMatchWinner(t.Id, match, winner, now)) return false;
        string name = t.NameOf(winner);
        Console.WriteLine($"[대회] {t.RoundName(m.Round)} {t.NameOf(m.A)} : {t.NameOf(m.B)} → {name}");
        TellPlayers(world, t, $"[대회] {(why.Length > 0 ? why + " " : "")}{name} 님이 {t.RoundName(m.Round)}에서 이겼습니다.", m.A, m.B ?? 0);
        world.Tournament = repo.ActiveTournament();
        if (world.Tournament is { } next)
        {
            if (next.Round == t.Round) return false;
            TellMatches(world);
            return true;
        }
        var done = repo.ListTournaments().Find(x => x.Id == t.Id);
        if (done is not { State: TournamentState.Done }) return true;
        TellAll(world, $"[대회] '{done.Name}' 우승 : {name} 님! 축하합니다.");
        var online = OnlineAvatars(world);
        foreach (var p in done.Players.Where(p => p is { Place: > 0, PrizeGp: > 0, AvatarId: not null }))
        {
            if (!online.TryGetValue(p.AvatarId!.Value, out var s)) continue; // 다음에 접속하면 알린다
            if (s.Avatar is { } av && repo.FindAvatar(av.Id) is { } saved) s.Avatar = av with { Gp = (uint)saved.Gp };
            _ = Task.Run(async () =>
            {
                try
                {
                    if (await SafeOwnLineAsync(s, "[대회] " + TournamentPrizeText(done.Name, p.Place, p.PrizeGp), world)) repo.TakeUntoldTournamentPrizes(p.AvatarId!.Value);
                    else s.PrizesWaiting = true;
                }
                catch (Exception ex) { Console.WriteLine($"[대회] 알림을 남기지 못했습니다: {ex.Message}"); }
            });
        }
        return true;
    }

    private static string TournamentPrizeText(string name, int place, long gp) => $"'{name}' {(place == 1 ? "우승" : "준우승")}으로 {gp:N0} GP를 받았습니다.";

    /// <summary>참가자들의 채팅 칸에 알린다. only 를 주면 그 참가자에게만.</summary>
    private static void TellPlayers(WorldState world, AdminTournament t, string line, params long[] only)
    {
        var online = OnlineAvatars(world);
        foreach (var p in t.Players)
            if ((only.Length == 0 || only.Contains(p.Id)) && p.AvatarId is { } id && online.TryGetValue(id, out var s)) TellLines(s, world, line);
    }

    /// <summary>새 회전의 상대를 창으로 알린다. 접속하지 않은 사람에게는 다음에 접속할 때 ShowRewardsAsync 가 알린다.</summary>
    private static void TellMatches(WorldState world)
    {
        foreach (var s in OnlineAvatars(world).Values)
            if (s.MemosDelivered && UntoldMatch(s, world) is { } text) _ = SafeNoticeAsync(s, "주사위 대회", text);
    }

    private static AdminTournamentMatch? MatchOf(AdminTournament t, long avatarId)
        => t.Players.Find(p => p.AvatarId == avatarId) is { } me ? t.Matches.Find(m => m.Round == t.Round && (m.A == me.Id || m.B == me.Id)) : null;

    private static string MatchText(AdminTournament t, AdminTournamentMatch m, long avatarId)
    {
        long me = t.Players.Find(p => p.AvatarId == avatarId)!.Id;
        if (m.B is not { } b) return $"{t.RoundName(m.Round)}은 상대 없이 올라갑니다. 다음 회전을 기다려 주세요.";
        return $"{t.RoundName(m.Round)} 상대는 {t.NameOf(m.A == me ? b : m.A)} 님입니다.\n{Kst(t.RoundEndsAt!.Value, "M월 d일 HH:mm")}까지 주사위 방에서 둘이 한 판 하면 됩니다.";
    }

    /// <summary>이 접속에 아직 알리지 않은 대회 경기.</summary>
    private static string? UntoldMatch(ClientSession session, WorldState world)
        => world.Tournament is { State: TournamentState.Running } t && session.Avatar is { } av && MatchOf(t, av.Id) is { } m && (m.Winner is null || m.B is null)
            && Interlocked.Exchange(ref session.ToldMatch, m.Id) != m.Id ? $"[{t.Name}] " + MatchText(t, m, av.Id) : null;

    /// <summary>신청을 받는 대회. 다른 소식으로 안내 창이 뜰 때 한 줄로 붙인다.</summary>
    private static string? UntoldTournament(ClientSession session, WorldState world)
        => world.Tournament is { State: TournamentState.Open } t && Interlocked.Exchange(ref session.ToldTournament, t.Id) != t.Id && t.Players.All(p => p.AvatarId != session.Avatar?.Id)
            ? $"주사위 대회 '{t.Name}' 참가 신청 : /대회" : null;

    private static bool TournamentCommandHandled(ClientSession session, string text, WorldState world)
    {
        text = text.Trim();
        if (!text.StartsWith(TournamentCommand, StringComparison.Ordinal)) return false;
        string rest = text[TournamentCommand.Length..].Trim();
        if (rest is not ("" or "참가" or "신청" or "취소")) return false; // "/대회언제해" 같은 보통 글
        if (session.Avatar is { } av && world.Repo is { } repo) _ = SafeNoticeAsync(session, "주사위 대회", TournamentAnswer(rest, av, repo, world, DateTimeOffset.UtcNow));
        return true;
    }

    internal static string TournamentAnswer(string what, AvatarRecord av, GameRepository repo, WorldState world, DateTimeOffset now)
    {
        if (what.Length > 0)
            lock (world.TournamentGate)
            {
                string answer = what == "취소" ? repo.LeaveTournament(av, now) : repo.JoinTournament(av, now);
                world.Tournament = repo.ActiveTournament();
                return answer;
            }
        if (world.Tournament is not { } t)
            return "지금은 열린 대회가 없습니다." + (repo.ListTournaments().Find(x => x.State == TournamentState.Done) is { } last && last.Players.Find(p => p.Place == 1) is { } first ? $"\n지난 대회 '{last.Name}' 우승 : {first.Name}" : "");
        var lines = new List<string> { $"[{t.Name}]" };
        string prize = string.Join(", ", new[] { t.Gp1 > 0 ? $"우승 {t.Gp1:N0} GP" : "", t.Gp2 > 0 ? $"준우승 {t.Gp2:N0} GP" : "" }.Where(x => x.Length > 0));
        if (t.State == TournamentState.Open)
        {
            lines.Add($"시작 : {Kst(t.StartAt, "M월 d일 HH:mm")}");
            if (prize.Length > 0) lines.Add("상금 : " + prize);
            lines.Add($"참가 {t.Players.Count}/{t.MaxPlayers}명" + (t.Players.Count > 0 ? " : " + string.Join(", ", t.Players.Take(TournamentLines).Select(p => p.Name)) + (t.Players.Count > TournamentLines ? " …" : "") : ""));
            lines.Add(t.Players.Exists(p => p.AvatarId == av.Id) ? "신청했습니다. 빠지려면 /대회 취소" : "참가하려면 /대회 참가 를 입력하세요.");
            return string.Join('\n', lines);
        }
        if (MatchOf(t, av.Id) is { } mine) lines.Add(mine.Winner is null || mine.B is null ? MatchText(t, mine, av.Id) : mine.Winner == t.Players.Find(p => p.AvatarId == av.Id)!.Id ? "이겼습니다. 다음 회전을 기다려 주세요." : "졌습니다. 다음 대회에서 만나요.");
        lines.Add($"{t.RoundName(t.Round)} ({Kst(t.RoundEndsAt!.Value, "M월 d일 HH:mm")}까지)");
        var round = t.Matches.FindAll(m => m.Round == t.Round);
        lines.AddRange(round.Take(TournamentLines).Select(m => m.B is null ? $"{t.NameOf(m.A)} (올라감)" : $"{t.NameOf(m.A)} : {t.NameOf(m.B)}" + (m.Winner is { } w ? $" → {t.NameOf(w)}" : "")));
        if (round.Count > TournamentLines) lines.Add($"외 {round.Count - TournamentLines}경기");
        return string.Join('\n', lines);
    }

    private static AdminResponse HandleTournamentAdmin(AdminRequest req, GameRepository repo, WorldState world)
    {
        var now = DateTimeOffset.UtcNow;
        if (req.Cmd == "tournaments") return new(true) { Tournaments = repo.ListTournaments() };
        lock (world.TournamentGate)
        {
            if (req.Cmd == "setMatchWinner")
            {
                if (world.Tournament is not { State: TournamentState.Running } t || t.Matches.Find(m => m.Id == req.MatchId) is not { } m || m.Round != t.Round || m.Winner is not null || m.B is null) return Fail("승자를 정할 수 있는 경기가 아닙니다. 목록을 새로 고치세요.");
                if (req.PlayerId is not { } winner || winner != m.A && winner != m.B) return Fail("이긴 사람을 고르세요.");
                Settle(world, repo, m.Id, winner, "운영자가 정해", now);
                return Done($"'{t.Name}' {t.RoundName(m.Round)} 승자를 정했습니다: {t.NameOf(winner)}");
            }
            if (req.Tournament is not { } asked) return Fail("대회를 고르세요.");
            if (req.Cmd == "deleteTournament")
            {
                if (repo.ListTournaments().Find(x => x.Id == asked.Id) is not { } old) return Fail("이미 지워진 대회입니다.");
                repo.CancelOrDeleteTournament(old.Id);
                world.Tournament = repo.ActiveTournament();
                Console.WriteLine($"[Admin] 대회 '{old.Name}' {(old.Active ? "취소" : "삭제")}");
                if (old.Active) TellPlayers(world, old, $"[대회] '{old.Name}' 대회가 취소됐습니다.");
                return Done(old.Active ? $"대회를 취소했습니다: {old.Name}" : $"대회 기록을 지웠습니다: {old.Name}");
            }
            string name = (asked.Name ?? "").ReplaceLineEndings(" ").Trim();
            if (name.Length is 0 or > AdminTournament.MaxName || Cp949.GetString(Cp949.GetBytes(name)) != name) return Fail($"대회 이름은 1~{AdminTournament.MaxName}자로 정하세요.");
            var start = DateTimeOffset.FromUnixTimeSeconds(asked.StartAt.ToUnixTimeSeconds());
            if (start <= now) return Fail("시작 시각이 이미 지났습니다.");
            if (start > now.AddDays(AdminTournament.MaxDaysAhead)) return Fail($"{AdminTournament.MaxDaysAhead}일 안에 시작하게 정하세요.");
            if (asked.RoundMinutes is < AdminTournament.MinRound or > AdminTournament.MaxRound) return Fail($"한 회전은 {AdminTournament.MinRound} ~ {AdminTournament.MaxRound:N0}분이어야 합니다.");
            if (asked.MaxPlayers is < AdminTournament.MinPlayers or > AdminTournament.MostPlayers) return Fail($"정원은 {AdminTournament.MinPlayers} ~ {AdminTournament.MostPlayers}명이어야 합니다.");
            if (asked.Gp1 is < 0 or > MaxGiftGp || asked.Gp2 is < 0 or > MaxGiftGp) return Fail($"상금은 0 ~ {MaxGiftGp:N0} GP 이어야 합니다.");
            if (repo.AddTournament(asked with { Name = name, StartAt = start }) is { } problem) return Fail(problem);
            world.Tournament = repo.ActiveTournament();
            Console.WriteLine($"[Admin] 대회 '{name}' 시작 {Kst(start, "MM-dd HH:mm")}");
            TellAll(world, $"[대회] '{name}' 참가 신청을 받습니다.", "[대회] /대회 를 입력하면 자세히 봅니다.");
            return Done($"대회를 만들었습니다: {name}, {Kst(start, "MM-dd HH:mm")} 시작, 정원 {asked.MaxPlayers}명");
        }
    }
}

public sealed partial class GameRepository
{
    /// <summary>대회와 참가자, 경기. 최근 것부터.</summary>
    internal List<AdminTournament> ListTournaments() => _db.Query("SELECT * FROM tournaments ORDER BY id DESC;").ConvertAll(ReadTournament);

    internal AdminTournament? ActiveTournament() => _db.Query("SELECT * FROM tournaments WHERE state <= 1 ORDER BY id DESC LIMIT 1;").ConvertAll(ReadTournament).FirstOrDefault();

    private AdminTournament ReadTournament(Dictionary<string, object?> r)
    {
        long id = Convert.ToInt64(r["id"]);
        static long? N(object? v) => v is null ? null : Convert.ToInt64(v);
        return new(id, (string)r["name"]!, DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(r["start_at"])), Convert.ToInt32(r["round_minutes"]), Convert.ToInt32(r["max_players"]), Convert.ToInt64(r["gp1"]), Convert.ToInt64(r["gp2"]))
        {
            State = (TournamentState)Convert.ToInt32(r["state"]), Round = Convert.ToInt32(r["round"]),
            RoundEndsAt = N(r["round_ends"]) is { } ends ? DateTimeOffset.FromUnixTimeSeconds(ends) : null,
            Players = _db.Query("SELECT p.*, COALESCE(a.name, p.name) AS now_name FROM tournament_players p LEFT JOIN avatars a ON a.id = p.avatar_id WHERE p.tournament_id = ? ORDER BY p.id;", id)
                .ConvertAll(p => new AdminTournamentPlayer(Convert.ToInt64(p["id"]), N(p["avatar_id"]), (string)p["now_name"]!, p["account_id"] as string ?? "", Convert.ToInt32(p["place"]), Convert.ToInt64(p["gp"]))),
            Matches = _db.Query("SELECT * FROM tournament_matches WHERE tournament_id = ? ORDER BY round, no;", id)
                .ConvertAll(m => new AdminTournamentMatch(Convert.ToInt64(m["id"]), Convert.ToInt32(m["round"]), Convert.ToInt32(m["no"]), Convert.ToInt64(m["a"]), N(m["b"]), N(m["winner"]))),
        };
    }

    /// <summary>대회를 더한다. 한 번에 하나만 열고, 자리가 차면 가장 오래된 기록을 지운다.</summary>
    internal string? AddTournament(AdminTournament t) => _db.Transaction(() =>
    {
        var all = ListTournaments();
        if (all.Find(x => x.Active) is { } other) return $"'{other.Name}' 대회가 아직 끝나지 않았습니다. 대회는 한 번에 하나만 엽니다.";
        if (all.Count >= AdminTournament.MaxCount) _db.Execute("DELETE FROM tournaments WHERE id = ?;", all[^1].Id);
        _db.Execute("INSERT INTO tournaments (name, start_at, round_minutes, max_players, gp1, gp2) VALUES (?, ?, ?, ?, ?, ?);", t.Name, t.StartAt.ToUnixTimeSeconds(), t.RoundMinutes, t.MaxPlayers, t.Gp1, t.Gp2);
        return null;
    });

    internal void MoveTournament(long id, DateTimeOffset start, DateTimeOffset? roundEnds)
        => _db.Execute("UPDATE tournaments SET start_at = ?, round_ends = ? WHERE id = ?;", start.ToUnixTimeSeconds(), roundEnds?.ToUnixTimeSeconds(), id);

    /// <summary>신청을 받거나 진행 중이면 취소하고, 끝난 대회면 기록을 지운다.</summary>
    internal void CancelOrDeleteTournament(long id) => _db.Transaction(() =>
    {
        if (ActiveTournament()?.Id == id) _db.Execute("UPDATE tournaments SET state = ? WHERE id = ?;", (int)TournamentState.Cancelled, id);
        else _db.Execute("DELETE FROM tournaments WHERE id = ?;", id);
        return true;
    });

    internal string JoinTournament(AvatarRecord av, DateTimeOffset now) => _db.Transaction(() =>
    {
        if (ActiveTournament() is not { } t) return "지금은 열린 대회가 없습니다.";
        if (t.State != TournamentState.Open || t.StartAt <= now) return "이미 시작한 대회입니다. 다음 대회를 기다려 주세요.";
        if (t.Players.Find(p => string.Equals(p.Account, av.AccountId, StringComparison.OrdinalIgnoreCase)) is { } mine)
            return mine.AvatarId == av.Id ? "이미 신청했습니다." : $"이 계정은 {mine.Name} 아바타로 이미 신청했습니다.";
        if (t.Players.Count >= t.MaxPlayers) return "정원이 찼습니다.";
        _db.Execute("INSERT INTO tournament_players (tournament_id, avatar_id, account_id, name) VALUES (?, ?, ?, ?);", t.Id, av.Id, av.AccountId, av.Name);
        return $"'{t.Name}' 대회에 신청했습니다.\n{t.StartAt.ToOffset(TimeSpan.FromHours(9)):M월 d일 HH:mm}에 대진을 짜고 상대를 알려 드립니다.\n그때 접속해 있어 주세요.";
    });

    internal string LeaveTournament(AvatarRecord av, DateTimeOffset now) => _db.Transaction(() =>
    {
        if (ActiveTournament() is not { } t || t.Players.Find(p => string.Equals(p.Account, av.AccountId, StringComparison.OrdinalIgnoreCase)) is not { } mine) return "신청한 대회가 없습니다.";
        if (t.State != TournamentState.Open || t.StartAt <= now) return "이미 시작한 대회는 취소할 수 없습니다.";
        _db.Execute("DELETE FROM tournament_players WHERE id = ?;", mine.Id);
        return $"'{t.Name}' 대회 신청을 취소했습니다.";
    });

    /// <summary>대진을 짜고 시작한다. 두 명이 안 되면 취소하고 false.</summary>
    internal bool StartTournament(long id, DateTimeOffset now) => _db.Transaction(() =>
    {
        // 신청한 뒤에 지운 아바타는 뺀다
        var players = _db.Query("SELECT id FROM tournament_players WHERE tournament_id = ? AND avatar_id IS NOT NULL;", id).Select(r => Convert.ToInt64(r["id"])).ToArray();
        if (players.Length < AdminTournament.MinPlayers)
        {
            _db.Execute("UPDATE tournaments SET state = ? WHERE id = ?;", (int)TournamentState.Cancelled, id);
            return false;
        }
        Random.Shared.Shuffle(players);
        AddRound(id, 1, players, now);
        return true;
    });

    private void AddRound(long id, int round, long[] players, DateTimeOffset now)
    {
        for (int i = 0; i < players.Length; i += 2)
        {
            long? b = i + 1 < players.Length ? players[i + 1] : null;
            _db.Execute("INSERT INTO tournament_matches (tournament_id, round, no, a, b, winner) VALUES (?, ?, ?, ?, ?, ?);", id, round, i / 2 + 1, players[i], b, b is null ? players[i] : null);
        }
        int minutes = Convert.ToInt32(_db.Query("SELECT round_minutes FROM tournaments WHERE id = ?;", id).Single()["round_minutes"]);
        _db.Execute("UPDATE tournaments SET state = ?, round = ?, round_ends = ? WHERE id = ?;", (int)TournamentState.Running, round, now.AddMinutes(minutes).ToUnixTimeSeconds(), id);
    }

    /// <summary>승자를 적는다. 회전이 끝났으면 다음 대진을 짜고, 마지막이면 상금을 주고 끝낸다. 이미 정해진 경기면 false.</summary>
    internal bool SetMatchWinner(long id, long match, long winner, DateTimeOffset now) => _db.Transaction(() =>
    {
        var t = ListTournaments().Find(x => x.Id == id);
        if (t is not { State: TournamentState.Running } || t.Matches.Find(m => m.Id == match) is not { Winner: null } m || m.Round != t.Round || winner != m.A && winner != m.B) return false;
        _db.Execute("UPDATE tournament_matches SET winner = ? WHERE id = ?;", winner, match);
        var round = t.Matches.Where(x => x.Round == t.Round).Select(x => x.Id == match ? x with { Winner = winner } : x).ToList();
        if (round.Exists(x => x.Winner is null)) return true;
        if (round.Count > 1)
        {
            // 이번에 상대가 없던 사람을 앞에 두어 두 번 이어서 그냥 올라가지 않게 한다
            AddRound(id, t.Round + 1, [.. round.OrderBy(x => x.B is null ? 0 : 1).ThenBy(x => x.No).Select(x => x.Winner!.Value)], now);
            return true;
        }
        _db.Execute("UPDATE tournaments SET state = ?, round_ends = NULL WHERE id = ?;", (int)TournamentState.Done, id);
        foreach (var (player, place, prize) in new[] { (winner, 1, t.Gp1), (winner == m.A ? m.B!.Value : m.A, 2, t.Gp2) })
        {
            long paid = 0;
            if (t.Players.Find(p => p.Id == player)?.AvatarId is { } avatar)
            {
                paid = Math.Clamp(MaxGp - Convert.ToInt64(_db.Query("SELECT gp FROM avatars WHERE id = ?;", avatar).Single()["gp"]), 0, prize);
                if (paid > 0 && !AdjustPointsCore(avatar, (int)paid, 0, $"Tournament {place} {t.Name}").Ok) throw new InvalidOperationException("상금을 저장하지 못했습니다.");
            }
            _db.Execute("UPDATE tournament_players SET place = ?, gp = ?, told = ? WHERE id = ?;", place, paid, paid > 0 ? 0 : 1, player);
        }
        return true;
    });

    /// <summary>받고 아직 알리지 않은 상금을 돌려주고 알린 것으로 적는다.</summary>
    internal List<(string Name, int Place, long Gp)> TakeUntoldTournamentPrizes(long avatarId) => _db.Transaction(() =>
    {
        var prizes = _db.Query("SELECT t.name AS name, p.place AS place, p.gp AS gp FROM tournament_players p JOIN tournaments t ON t.id = p.tournament_id WHERE p.avatar_id = ? AND p.told = 0 ORDER BY t.id;", avatarId)
            .ConvertAll(r => ((string)r["name"]!, Convert.ToInt32(r["place"]), Convert.ToInt64(r["gp"])));
        if (prizes.Count > 0) _db.Execute("UPDATE tournament_players SET told = 1 WHERE avatar_id = ? AND told = 0;", avatarId);
        return prizes;
    });
}
