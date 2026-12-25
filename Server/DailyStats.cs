using System.Globalization;

namespace FourLeafServer;

/// <summary>
/// 이용 통계: 한국 날짜마다 방문 계정 수, 접속 횟수, 최대 동시 접속을 센다.
/// 누가 왔는지는 날짜별로 남기지 않는다. 같은 날 두 번 세지 않으려고 계정의 마지막 방문 날짜만 둔다.
/// </summary>
public static partial class Program
{
    /// <summary>접속자를 세어 오늘의 기록을 고친다. 1초마다 부르며, 바뀐 것이 있을 때만 저장한다.</summary>
    internal static void TickDailyStats(WorldState world, DateTimeOffset now)
    {
        if (world.Repo is not { } repo) return;
        string day = KstDay(now);
        int online = 0;
        foreach (var s in world.Sessions.Values)
        {
            if (s.IsBot || s.AccountId is not { } account) continue;
            online++;
            if (s.VisitDay == day) continue;
            // 갓 가입했거나 접속한 채 자정을 넘긴 사람. 로그인은 TouchLogin 이 바로 센다
            s.VisitDay = day; // 실패해도 1초마다 다시 시도하지 않는다
            repo.RecordVisit(account, day);
        }
        if (world.PeakDay != day)
        {
            world.Peak = repo.StartStatsDay(day); // 서버를 다시 켰으면 오늘 앞서 센 값에서 잇는다
            world.PeakDay = day;
        }
        if (online <= world.Peak) return;
        repo.RecordPeak(day, online, now);
        world.Peak = online;
    }
}

public sealed partial class GameRepository
{
    internal const int StatsDays = 90;

    internal void RecordVisit(string account, string day) => _db.Transaction(() =>
    {
        StartStatsDay(day);
        // 시계가 뒤로 가도 같은 날을 다시 세지 않는다
        if (_db.Query("SELECT 1 AS x FROM accounts WHERE id = ? AND (last_visit_kst IS NULL OR last_visit_kst < ?);", account, day).Count == 0) return 0;
        _db.Execute("UPDATE accounts SET last_visit_kst = ? WHERE id = ?;", day, account);
        _db.Execute("UPDATE daily_stats SET visitors = visitors + 1 WHERE day = ?;", day);
        return 1;
    });

    /// <summary>그날의 줄을 만들고 지금까지의 최대 동시 접속을 돌려준다.</summary>
    internal int StartStatsDay(string day)
    {
        _db.Execute("INSERT OR IGNORE INTO daily_stats (day) VALUES (?);", day);
        return Convert.ToInt32(_db.Query("SELECT peak FROM daily_stats WHERE day = ?;", day)[0]["peak"]);
    }

    internal void RecordPeak(string day, int online, DateTimeOffset now)
        => _db.Execute("UPDATE daily_stats SET peak = ?, peak_at = ? WHERE day = ? AND peak < ?;", online, now.ToUnixTimeSeconds(), day, online);

    /// <summary>오늘까지 최근 90일. 서버를 켜지 않아 아무 기록이 없는 날은 빠진다. 최근 날짜부터.</summary>
    internal List<AdminDay> DailyStats(DateTimeOffset now)
    {
        var kst = now.ToOffset(TimeSpan.FromHours(9));
        var start = new DateTimeOffset(kst.Date.AddDays(1 - StatsDays), TimeSpan.FromHours(9));
        string startDay = Program.KstDay(start);
        string startUtc = start.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        static long L(object? v) => Convert.ToInt64(v ?? 0L);

        var days = new SortedDictionary<string, AdminDay>(StringComparer.Ordinal);
        AdminDay Of(object? day) => days.TryGetValue((string)day!, out var d) ? d : new AdminDay((string)day!);
        foreach (var r in _db.Query("SELECT day, visitors, logins, peak, peak_at FROM daily_stats WHERE day >= ?;", startDay))
            days[(string)r["day"]!] = Of(r["day"]) with
            {
                Visitors = (int)L(r["visitors"]), Logins = (int)L(r["logins"]), Peak = (int)L(r["peak"]),
                PeakAt = r["peak_at"] is null ? null : DateTimeOffset.FromUnixTimeSeconds(L(r["peak_at"])),
            };
        foreach (var r in _db.Query("SELECT date(created_at, '+9 hours') AS day, COUNT(*) AS n FROM accounts WHERE created_at >= ? GROUP BY day;", startUtc))
            days[(string)r["day"]!] = Of(r["day"]) with { NewAccounts = (int)L(r["n"]) };
        foreach (var r in _db.Query("""
            SELECT date(created_at, '+9 hours') AS day,
                SUM(CASE WHEN reason LIKE 'Buy %' OR reason LIKE 'Sell %' THEN -delta_gp ELSE 0 END) AS shop,
                SUM(CASE WHEN delta_gp <= 0 OR reason LIKE 'Buy %' OR reason LIKE 'Sell %' OR reason = 'Admin' OR reason LIKE 'Admin %' OR reason LIKE 'Gift %'
                    OR reason = 'Initial Avatar Creation' THEN 0 ELSE delta_gp END) AS earned
            FROM point_logs WHERE created_at >= ? AND delta_gp <> 0 GROUP BY day;
            """, startUtc))
            days[(string)r["day"]!] = Of(r["day"]) with { EarnedGp = L(r["earned"]), ShopGp = L(r["shop"]) };
        return days.Values.Reverse().ToList();
    }
}
