namespace FourLeafServer;

internal enum DiceOutcome { Win, Loss, Leave }

/// <summary>한 판에서 한 사람의 전적. VsPeople 이 false 면 상대가 모두 컴퓨터였다. VsOutside 는 상대에 같은 기사단이 아닌 사람이 있었는지다.</summary>
internal readonly record struct DiceResult(ClientSession Player, DiceOutcome Outcome, bool VsPeople, bool VsOutside = false);

/// <summary>
/// 주사위의 잔영 전적과 순위. 승리 FP 와 같은 기준으로 센다: 최소 시간을 넘긴 판에서 골인하면(팀전은 팀이 골인하면) 승리.
/// 컴퓨터만 이겨서 순위를 올릴 수 없게 사람과 한 판과 컴퓨터만 상대한 판을 따로 센다. 순위는 사람과 한 판만 본다.
/// </summary>
public static partial class Program
{
    private const int RankLines = 5; // /순위 가 보여 주는 사람 수
    private static readonly string[] RecordHelp = ["/전적 또는 /전적 이름 으로 전적을 봅니다.", "/순위 , /순위 이번달 , /순위 지난달 로 순위를 봅니다."]; // 한 줄이 길면 대기실에서 잘린다

    /// <summary>끝난 판의 전적. 셀 수 없는 판(너무 짧음, 결과가 서로 다름)이면 비어 있다. r.Lock 안에서 부른다.</summary>
    internal static List<DiceResult> D1Outcomes(D1Room r)
    {
        int n = r.Players.Count;
        if (r.ElapsedAtEnd < D1MinSeconds(n) || r.Results is not { } results || results.Length != n * 5) return [];
        bool team = r.TeamMode != 0;
        bool Goal(int i) => results[i * 5 + (team ? 2 : 1)] == 100;
        bool decided = Enumerable.Range(0, n).Any(Goal);
        var list = new List<DiceResult>();
        for (int i = 0; i < n; i++)
        {
            var me = r.Players[i];
            if (me.IsBot || me.Avatar is null) continue;
            var rivals = Enumerable.Range(0, n).Where(k => k != i && !r.Players[k].IsBot && (!team || r.TeamAtStart[k] != r.TeamAtStart[i])).ToList();
            bool people = rivals.Count > 0, outside = rivals.Any(k => me.Avatar.GuildName.Length == 0 || r.Players[k].Avatar?.GuildName != me.Avatar.GuildName);
            // 도중에 나가면 진다. 아무도 골인하지 못하고 끝났으면(모두 나가 혼자 남은 경우 등) 남은 사람은 이기지도 지지도 않는다
            if (!r.Active.Contains(me.SessionId)) list.Add(new(me, DiceOutcome.Leave, people, outside));
            else if (decided) list.Add(new(me, Goal(i) ? DiceOutcome.Win : DiceOutcome.Loss, people, outside));
        }
        return list;
    }

    private static void RecordDiceGame(D1Room r, WorldState world)
    {
        if (world.Repo is not { } repo) return;
        var results = D1Outcomes(r);
        foreach (var result in results)
        {
            r.ExpAwards[result.Player.SessionId] = EventExp(world, DiceExp(result, world.Tuning), DateTimeOffset.UtcNow);
            r.MissionGames[result.Player.SessionId] = result;
        }
        SettleTournamentGame(r, results, world);
        try { repo.AddDiceResults(results, DateTimeOffset.UtcNow); }
        catch (Exception ex) { Console.WriteLine($"[전적] 남기지 못했습니다: {ex.Message}"); } // 전적 때문에 게임이 끊기지 않게
    }

    /// <summary>"/전적", "/전적 이름", "/순위", "/순위 이번달", "/순위 지난달" 의 답. 이 명령이 아니면 null.</summary>
    internal static List<string>? DiceRecordLines(string text, AvatarRecord me, GameRepository repo, DateTimeOffset now, ServerTuning? tuning = null)
    {
        var words = text.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0 || words[0] is not ("/전적" or "/순위")) return null;
        string arg = words.Length > 1 ? words[1] : "";
        string month = KstDay(now)[..7];

        if (words[0] == "/순위")
        {
            bool thisMonth = arg.Replace(" ", "") is "이번달" or "월간";
            bool lastMonth = arg.Replace(" ", "") is "지난달";
            if (arg.Length > 0 && !thisMonth && !lastMonth) return ["[순위] /순위 이번달 이나 /순위 지난달 로 입력하세요."];
            var ranks = (lastMonth ? repo.DiceRanksWithPrizes(AddMonths(month, -1)) : repo.DiceRanks(thisMonth ? month : null)).Where(x => x.Rank is not null).ToList();
            string name = lastMonth ? "[지난달 순위]" : thisMonth ? "[이번 달 순위]" : "[순위]";
            var prizes = thisMonth && tuning is not null ? PrizeRuleLines(tuning) : [];
            if (ranks.Count == 0) return [lastMonth ? $"{name} 사람과 끝까지 한 판이 없었습니다." : $"{name} 아직 사람과 끝까지 한 판이 없습니다.", .. prizes];
            List<string> lines = [$"{name} 사람과 한 판의 승수로 정합니다."];
            lines.AddRange(ranks.Take(RankLines).Select(x => $"{x.Rank}위 {x.Avatar} {Score(x.Wins, x.Losses)}" + (x.PrizeGp > 0 ? $" (+{x.PrizeGp:N0} GP)" : "")));
            if (ranks.FindIndex(x => x.AvatarId == me.Id) is >= RankLines and var at) lines.Add($"나: {ranks[at].Rank}위 {Score(ranks[at].Wins, ranks[at].Losses)}");
            lines.AddRange(prizes);
            return lines;
        }

        long id = me.Id;
        string who = me.Name;
        if (arg.Length > 0)
        {
            if (repo.FindDiceAvatar(arg) is not { } found) return ["[전적] 그런 이름의 아바타가 없습니다."];
            (id, who) = found;
        }
        if (repo.DiceRanks(null).Find(x => x.AvatarId == id) is not { } all) return [$"[전적] {who} 님은 아직 전적이 없습니다."];
        List<string> answer = [$"[전적] {who}: {Score(all.Wins, all.Losses)}" + (all.Rank is { } rank ? $" (승률 {all.RateText}), {rank}위" : "")];
        if (repo.DiceRanks(month).Find(x => x.AvatarId == id) is { Rank: { } monthRank } recent) answer.Add($"이번 달 {Score(recent.Wins, recent.Losses)}, {monthRank}위");
        if (all.BotWins + all.BotLosses > 0) answer.Add($"컴퓨터 상대 {Score(all.BotWins, all.BotLosses)} (순위에 넣지 않음)");
        if (all.Leaves > 0) answer.Add($"도중에 나간 판 {all.Leaves}번 (패배로 셈)");
        return answer;
    }

    private static string Score(int wins, int losses) => $"{wins}승 {losses}패";
}

public sealed partial class GameRepository
{
    /// <summary>전적은 아바타와 한국 달마다 한 줄이다. 그 사이 지워진 아바타는 건너뛴다.</summary>
    internal void AddDiceResults(IReadOnlyCollection<DiceResult> results, DateTimeOffset now)
    {
        if (results.Count == 0) return;
        string month = Program.KstDay(now)[..7];
        _db.Transaction(() =>
        {
            foreach (var (player, outcome, people, outside) in results)
            {
                long id = player.Avatar!.Id;
                _db.Execute("INSERT OR IGNORE INTO dice_records (avatar_id, month) SELECT id, ? FROM avatars WHERE id = ?;", month, id);
                string column = (people ? "" : "bot_") + (outcome == DiceOutcome.Win ? "wins" : "losses");
                _db.Execute($"UPDATE dice_records SET {column} = {column} + 1, leaves = leaves + ?, last_at = ? WHERE avatar_id = ? AND month = ?;",
                    outcome == DiceOutcome.Leave ? 1 : 0, now.ToUnixTimeSeconds(), id, month);
                if (outside) AddGuildResultCore(id, outcome == DiceOutcome.Win, month);
            }
            return true;
        });
    }

    /// <summary>
    /// 전적이 있는 아바타 모두. month("2026-12")가 null 이면 전체 기간. 많이 이긴 순, 같으면 적게 진 순이고 승패가 같으면 같은 순위다.
    /// 컴퓨터만 상대한 아바타는 순위 없이 맨 뒤에 온다.
    /// </summary>
    internal List<AdminDiceRank> DiceRanks(string? month)
    {
        static int I(object? v) => Convert.ToInt32(v ?? 0);
        var rows = _db.Query("""
            SELECT v.id, v.name, v.account_id, SUM(r.wins) AS wins, SUM(r.losses) AS losses, SUM(r.leaves) AS leaves,
                SUM(r.bot_wins) AS bot_wins, SUM(r.bot_losses) AS bot_losses, MAX(r.last_at) AS last_at
            FROM dice_records r JOIN avatars v ON v.id = r.avatar_id WHERE ? IS NULL OR r.month = ? GROUP BY v.id;
            """, month, month)
            .ConvertAll(r => new AdminDiceRank(Convert.ToInt64(r["id"]), (string)r["name"]!, (string)r["account_id"]!, I(r["wins"]), I(r["losses"]))
            {
                Leaves = I(r["leaves"]), BotWins = I(r["bot_wins"]), BotLosses = I(r["bot_losses"]),
                LastAt = DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(r["last_at"])),
            })
            .OrderByDescending(x => x.Wins + x.Losses > 0).ThenByDescending(x => x.Wins).ThenBy(x => x.Losses)
            .ThenByDescending(x => x.BotWins).ThenBy(x => x.Avatar, StringComparer.Ordinal).ToList();
        for (int i = 0; i < rows.Count && rows[i].Wins + rows[i].Losses > 0; i++)
            rows[i] = rows[i] with { Rank = i > 0 && (rows[i - 1].Wins, rows[i - 1].Losses) == (rows[i].Wins, rows[i].Losses) ? rows[i - 1].Rank : i + 1 };
        return rows;
    }

    /// <summary>아바타 이름이나 게임에 보이는 앞 15바이트로 찾는다.</summary>
    internal (long Id, string Name)? FindDiceAvatar(string name)
    {
        var rows = _db.Query("SELECT id, name FROM avatars WHERE substr(name, 1, length(?)) = ? COLLATE NOCASE;", name, name).ConvertAll(r => (Id: Convert.ToInt64(r["id"]), Name: (string)r["name"]!));
        int at = rows.FindIndex(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        if (at < 0) at = rows.FindIndex(r => string.Equals(Program.TruncateCp949(r.Name, 15), name, StringComparison.OrdinalIgnoreCase));
        return at < 0 ? null : rows[at];
    }
}
