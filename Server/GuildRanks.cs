namespace FourLeafServer;

/// <summary>
/// 기사단 순위. 주사위의 잔영에서 단원이 다른 기사단(또는 기사단이 없는) 사람과 한 판을 그때 든 기사단의 전적으로 센다.
/// 단원의 개인 전적을 더하지 않는다. 그러면 많이 이긴 사람이 옮겨 다니는 것만으로 순위가 바뀐다. 나간 단원이 올린 전적은 기사단에 남는다.
/// 단원끼리만 한 판은 서로 이겨 주며 승수를 올릴 수 있으므로 세지 않는다.
/// </summary>
public static partial class Program
{
    private const int GuildRankLines = 10;

    /// <summary>"/기사단순위 [이번달|지난달|전체]" 의 답.</summary>
    internal static string GuildRankText(string arg, long myGuild, GameRepository repo, DateTimeOffset now)
    {
        string month = MonthOf(now), title;
        List<GuildScore> ranks;
        switch (arg.Replace(" ", ""))
        {
            case "" or "이번달" or "월간": (title, ranks) = ("이번 달 기사단 순위", repo.GuildRanks(month)); break;
            case "지난달": (title, ranks) = ("지난달 기사단 순위", repo.GuildRanks(AddMonths(month, -1))); break;
            case "전체": (title, ranks) = ("전체 기사단 순위", repo.GuildRanks(null)); break;
            default: return "/기사단순위 , /기사단순위 지난달 , /기사단순위 전체\n가운데 하나로 입력하세요.";
        }
        const string rule = "단원이 다른 기사단 사람과 한\n주사위 게임의 승수로 정합니다.";
        if (ranks.Count == 0) return $"{title}\n아직 전적이 없습니다.\n{rule}";
        var lines = ranks.Take(GuildRankLines).Select(x => $"{x.Rank}위 {x.Name} {Score(x.Wins, x.Losses)}").Prepend(title).ToList();
        if (ranks.FindIndex(x => x.GuildId == myGuild) is >= GuildRankLines and var at) lines.Add($"우리: {ranks[at].Rank}위 {Score(ranks[at].Wins, ranks[at].Losses)}");
        lines.Add(rule);
        return string.Join('\n', lines);
    }
}

public sealed partial class GameRepository
{
    /// <summary>끝난 판을 지금 든 기사단의 그 달 전적에 더한다. AddDiceResults 의 트랜잭션 안에서 부른다.</summary>
    private void AddGuildResultCore(long avatarId, bool win, string month)
    {
        if (FindGuildOf(avatarId) is not { } seat) return;
        _db.Execute("INSERT OR IGNORE INTO guild_dice (guild_id, month) VALUES (?, ?);", seat.Guild, month);
        _db.Execute($"UPDATE guild_dice SET {(win ? "wins = wins" : "losses = losses")} + 1 WHERE guild_id = ? AND month = ?;", seat.Guild, month);
    }

    /// <summary>전적이 있는 기사단. month 가 null 이면 전체 기간. 많이 이긴 순, 같으면 적게 진 순이고 승패가 같으면 같은 순위다.</summary>
    internal List<GuildScore> GuildRanks(string? month)
    {
        var rows = _db.Query("""
            SELECT g.id, g.name, SUM(d.wins) AS wins, SUM(d.losses) AS losses
            FROM guild_dice d JOIN guilds g ON g.id = d.guild_id WHERE ? IS NULL OR d.month = ? GROUP BY g.id;
            """, month, month)
            .ConvertAll(r => new GuildScore(Convert.ToInt64(r["id"]), (string)r["name"]!, 0, Convert.ToInt32(r["wins"]), Convert.ToInt32(r["losses"])))
            .OrderByDescending(x => x.Wins).ThenBy(x => x.Losses).ThenBy(x => x.Name, StringComparer.Ordinal).ToList();
        for (int i = 0; i < rows.Count; i++)
            rows[i] = rows[i] with { Rank = i > 0 && (rows[i - 1].Wins, rows[i - 1].Losses) == (rows[i].Wins, rows[i].Losses) ? rows[i - 1].Rank : i + 1 };
        return rows;
    }
}
