namespace FourLeafServer;

/// <summary>
/// 예약·반복 공지. 정한 시각에 접속자에게 안내 창을 띄운다. 반복은 "다음 시각 + 간격(분)" 하나로 나타낸다(매일 = 1440분, 매주 = 10080분).
/// 서버가 꺼져 있어 늦은 공지는 보내지 않는다. 뒤늦게 "잠시 뒤 시작합니다"가 뜨면 안 되기 때문이다.
/// </summary>
public static partial class Program
{
    /// <summary>시각이 된 공지를 보낸다. 1초마다 부른다.</summary>
    internal static void TickPlannedNotices(WorldState world, DateTimeOffset now)
    {
        if (world.Repo is not { } repo) return;
        foreach (var notice in repo.DueNotices(now))
        {
            bool late = now - notice.At > AdminPlannedNotice.Grace;
            // 월드맵을 한 번 연 사람에게만 보낸다. 그 전에는 클라가 안내 창을 띄우지 못한다.
            // 반복 공지는 지난번 뒤로 아무것도 하지 않은 사람에게 또 보내지 않는다. 자리를 비운 화면에 창이 쌓이지 않게 한다
            var targets = late ? [] : world.Sessions.Values.Where(s => !s.IsBot && s.MemosDelivered
                && !(notice.EveryMinutes > 0 && s.LastActiveAt <= notice.LastAt)).ToList();
            // 보내다 실패해도 1초마다 되풀이하지 않게 먼저 적는다
            repo.MarkNotice(notice.Id, notice.NextAfter(now), late ? null : now, targets.Count);
            foreach (var s in targets) _ = SafeNoticeAsync(s, "공지", notice.Text); // 느린 접속자를 기다리지 않는다
            Console.WriteLine(late ? $"[공지] 예약 #{notice.Id}: 서버가 꺼져 있던 사이의 공지는 건너뜁니다." : $"[공지] 예약 #{notice.Id} → {targets.Count}명");
        }
    }

    private static AdminResponse HandlePlannedNoticeAdmin(AdminRequest req, GameRepository repo)
    {
        var now = DateTimeOffset.UtcNow;
        if (req.Cmd == "plannedNotices") return new(true) { PlannedNotices = repo.ListNotices() };
        if (req.Cmd == "deleteNotice")
        {
            if (req.NoticeId is not { } id || !repo.DeleteNotice(id)) return Fail("이미 지워진 공지입니다.");
            Console.WriteLine($"[Admin] 공지 예약 #{id} 삭제");
            return Done("공지 예약을 지웠습니다.");
        }
        string text = (req.Text ?? "").Trim().Replace("\r\n", "\n");
        if (text.Length == 0) return Fail("공지 내용을 입력하세요.");
        if (text.Length > AdminPlannedNotice.MaxText) return Fail($"공지 내용은 {AdminPlannedNotice.MaxText:N0}자까지 적을 수 있습니다.");
        int every = req.Minutes ?? 0;
        if (every != 0 && every is < AdminPlannedNotice.MinEvery or > AdminPlannedNotice.Weekly)
            return Fail($"반복 간격은 {AdminPlannedNotice.MinEvery}분 ~ 7일이어야 합니다.");
        if (req.At is not { } at || at <= now) return Fail("이미 지난 시각입니다. 앞으로 올 시각을 고르세요.");
        if (at > now.AddDays(AdminPlannedNotice.MaxDaysAhead)) return Fail($"{AdminPlannedNotice.MaxDaysAhead}일 안의 시각으로 정하세요.");
        if (!repo.AddNotice(at, every, text)) return Fail($"공지 예약은 {AdminPlannedNotice.MaxCount}개까지 둘 수 있습니다. 쓰지 않는 예약을 지우세요.");
        string when = $"{at.ToOffset(TimeSpan.FromHours(9)):MM-dd HH:mm}";
        Console.WriteLine($"[Admin] 공지 예약: {when}, {(every == 0 ? "한 번" : $"{every}분마다")}");
        return Done(every == 0 ? $"{when}에 공지를 보냅니다." : $"{when}부터 되풀이해서 공지를 보냅니다.");
    }
}

public sealed partial class GameRepository
{
    private static AdminPlannedNotice ToNotice(Dictionary<string, object?> r)
        => new(Convert.ToInt64(r["id"]), DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(r["at"])), Convert.ToInt32(r["every"]), (string)(r["text"] ?? ""))
        {
            LastAt = r["last_at"] is { } last ? DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(last)) : null,
            LastCount = Convert.ToInt32(r["last_count"]),
        };

    /// <summary>보낼 때가 된 공지. 한 번짜리는 이미 보냈거나 너무 늦었으면 나오지 않는다.</summary>
    internal List<AdminPlannedNotice> DueNotices(DateTimeOffset now)
        => _db.Query("SELECT * FROM planned_notices WHERE at <= ? AND (every > 0 OR last_at IS NULL AND at >= ?) ORDER BY at, id;",
            now.ToUnixTimeSeconds(), (now - AdminPlannedNotice.Grace).ToUnixTimeSeconds()).ConvertAll(ToNotice);

    /// <summary>다음에 보낼 시각을 적는다. sent 가 null 이면 보내지 않고 건너뛴 것이라 지난번 기록은 그대로 둔다.</summary>
    internal void MarkNotice(long id, DateTimeOffset next, DateTimeOffset? sent, int count) => _db.Transaction(() =>
    {
        _db.Execute("UPDATE planned_notices SET at = ? WHERE id = ?;", next.ToUnixTimeSeconds(), id);
        if (sent is { } at) _db.Execute("UPDATE planned_notices SET last_at = ?, last_count = ? WHERE id = ?;", at.ToUnixTimeSeconds(), count, id);
        return true;
    });

    /// <summary>모든 예약. 다음에 보낼 것부터이고, 끝난 것은 뒤에 온다.</summary>
    internal List<AdminPlannedNotice> ListNotices()
    {
        var now = DateTimeOffset.UtcNow;
        return _db.Query("SELECT * FROM planned_notices ORDER BY at, id;").ConvertAll(ToNotice).OrderBy(n => n.State(now) != PlannedNoticeState.Waiting).ToList();
    }

    /// <summary>예약을 더한다. 자리가 없으면 끝난 예약부터 지우고, 그래도 없으면 false.</summary>
    internal bool AddNotice(DateTimeOffset at, int every, string text) => _db.Transaction(() =>
    {
        var all = ListNotices();
        var now = DateTimeOffset.UtcNow;
        if (all.Count >= AdminPlannedNotice.MaxCount)
        {
            if (all.Find(n => n.State(now) != PlannedNoticeState.Waiting) is not { } old) return false;
            _db.Execute("DELETE FROM planned_notices WHERE id = ?;", old.Id);
        }
        _db.Execute("INSERT INTO planned_notices (at, every, text) VALUES (?, ?, ?);", at.ToUnixTimeSeconds(), every, text);
        return true;
    });

    internal bool DeleteNotice(long id) => _db.Transaction(() =>
    {
        if (_db.Query("SELECT id FROM planned_notices WHERE id = ?;", id).Count == 0) return false;
        _db.Execute("DELETE FROM planned_notices WHERE id = ?;", id);
        return true;
    });
}
