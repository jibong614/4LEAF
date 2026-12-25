namespace FourLeafServer;

/// <summary>
/// 보상 이벤트. 정한 기간에만 경험치, 접속 시간 GP, 출석 FP 를 몇 배로 준다. 설정에 적은 양은 바꾸지 않으므로 끝나면 저절로 돌아온다.
/// 기간은 서로 겹치지 않는다. 접속 시간 GP 는 나갈 때 한꺼번에 주므로 이벤트와 겹친 시간만 늘려 준다. 그래서 끝난 이벤트도 목록에 남겨 둔다.
/// </summary>
public static partial class Program
{
    internal static AdminRewardEvent? ActiveEvent(WorldState world, DateTimeOffset now)
        => world.Events.FirstOrDefault(e => e.State(now) == RewardEventState.Running);

    /// <summary>이벤트 중이면 배로 늘린 경험치.</summary>
    internal static int EventExp(WorldState world, long exp, DateTimeOffset now)
        => (int)Math.Min(int.MaxValue / 2, exp * (ActiveEvent(world, now)?.ExpTimes ?? 1));

    /// <summary>접속 시간 GP. from 부터 to 까지 접속한 가운데 이벤트와 겹친 시간만큼 더 준다.</summary>
    internal static uint SessionTimeGp(DateTimeOffset from, DateTimeOffset to, WorldState world)
    {
        var tuning = world.Tuning;
        long gp = SessionTimeGp((uint)Math.Clamp((long)(to - from).TotalSeconds, 1, uint.MaxValue), tuning);
        foreach (var e in world.Events)
        {
            double seconds = ((e.EndAt < to ? e.EndAt : to) - (e.StartAt > from ? e.StartAt : from)).TotalSeconds;
            if (seconds > 0) gp += (long)seconds / tuning.SessionGpIntervalSeconds * tuning.SessionGpPerInterval * (e.GpTimes - 1);
        }
        return (uint)Math.Min(2_000_000_000L, gp);
    }

    /// <summary>이용자에게 보여 줄 안내. 시각은 한국 시간이다.</summary>
    internal static string EventText(AdminRewardEvent e)
        => $"[{e.Name}] {AdminRewardEvent.EndLabel(e.EndAt.ToOffset(TimeSpan.FromHours(9)), "M월 d일")}까지 {e.TimesText}입니다.";

    /// <summary>이 접속에 아직 알리지 않은 이벤트면 안내를 돌려주고 알린 것으로 적는다.</summary>
    private static string? UntoldEvent(ClientSession session, WorldState world, DateTimeOffset now)
        => ActiveEvent(world, now) is { } e && Interlocked.Exchange(ref session.ToldEvent, e.Id) != e.Id ? EventText(e) : null;

    /// <summary>시작한 이벤트와 끝난 이벤트를 접속자에게 알린다. 1초마다 부른다. 늦게 들어온 사람에게는 ShowRewardsAsync 가 알린다.</summary>
    internal static void TickRewardEvents(WorldState world, DateTimeOffset now)
    {
        var active = ActiveEvent(world, now);
        if (world.EventNow?.Id != active?.Id)
            Console.WriteLine(active is null ? $"[이벤트] '{world.EventNow!.Name}' 끝" : $"[이벤트] '{active.Name}' 시작: {active.TimesText}");
        world.EventNow = active;
        foreach (var s in world.Sessions.Values)
        {
            if (s.IsBot || !s.MemosDelivered) continue; // 월드맵을 열기 전에는 클라가 안내 창을 띄우지 못한다
            if (active is not null) { if (UntoldEvent(s, world, now) is { } text) _ = SafeNoticeAsync(s, "이벤트", text); }
            else if (Interlocked.Exchange(ref s.ToldEvent, 0) is > 0 and var id)
                _ = SafeNoticeAsync(s, "이벤트", world.Events.FirstOrDefault(e => e.Id == id) is { } ended ? $"[{ended.Name}] 이벤트가 끝났습니다." : "보상 이벤트가 끝났습니다.");
        }
    }

    private static AdminResponse HandleRewardEventAdmin(AdminRequest req, GameRepository repo, WorldState world)
    {
        var now = DateTimeOffset.UtcNow;
        if (req.Cmd == "rewardEvents") return new(true) { RewardEvents = repo.ListRewardEvents() };
        if (req.Cmd == "deleteRewardEvent")
        {
            var state = req.EventId is { } id ? repo.EndOrDeleteRewardEvent(id, now) : null;
            world.Events = repo.ListRewardEvents();
            if (state is null) return Fail("이미 지워진 이벤트입니다.");
            Console.WriteLine($"[Admin] 보상 이벤트 #{req.EventId} {(state == RewardEventState.Running ? "끝냄" : "삭제")}");
            return Done(state == RewardEventState.Running ? "이벤트를 끝냈습니다. 보상이 원래대로 돌아갑니다." : "이벤트를 지웠습니다.");
        }
        string name = (req.Text ?? "").ReplaceLineEndings(" ").Trim();
        if (name.Length is 0 or > AdminRewardEvent.MaxName) return Fail($"이벤트 이름은 1~{AdminRewardEvent.MaxName}자로 정하세요.");
        int exp = req.ExpTimes ?? 1, gp = req.GpTimes ?? 1, fp = req.FpTimes ?? 1;
        if (new[] { exp, gp, fp }.Any(n => n is < 1 or > AdminRewardEvent.MaxTimes)) return Fail($"보상은 {AdminRewardEvent.MaxTimes}배까지 늘릴 수 있습니다.");
        if (exp == 1 && gp == 1 && fp == 1) return Fail("늘릴 보상을 하나 이상 고르세요.");
        // 저장은 초 단위다. 시작 시각이 없으면 지금부터
        static DateTimeOffset Second(DateTimeOffset at) => DateTimeOffset.FromUnixTimeSeconds(at.ToUnixTimeSeconds());
        var start = Second(req.At ?? now);
        if (req.At is not null && start <= now) return Fail("시작 시각이 이미 지났습니다. 바로 시작하려면 '지금부터'를 고르세요.");
        if (req.EndAt is not { } until || Second(until) is var end && (end <= start || end <= now)) return Fail("끝나는 시각은 시작 시각보다 뒤여야 합니다.");
        end = Second(until);
        if (end > now.AddDays(AdminRewardEvent.MaxDaysAhead + 1)) return Fail($"{AdminRewardEvent.MaxDaysAhead}일 안에 끝나게 정하세요.");
        if (repo.AddRewardEvent(new(0, name, start, end, exp, gp, fp), now) is { } problem) return Fail(problem);
        world.Events = repo.ListRewardEvents();
        Console.WriteLine($"[Admin] 보상 이벤트 '{name}': {start.ToOffset(TimeSpan.FromHours(9)):MM-dd HH:mm} ~ {end.ToOffset(TimeSpan.FromHours(9)):MM-dd HH:mm}");
        return Done(req.At is null ? "이벤트를 시작했습니다. 접속자에게 안내 창으로 알립니다." : "이벤트를 예약했습니다. 시작할 때 접속자에게 안내 창으로 알립니다.");
    }
}

public sealed partial class GameRepository
{
    /// <summary>모든 이벤트. 진행 중이거나 앞으로 할 것부터 시작 순서대로이고, 끝난 것은 뒤에 최근 것부터 온다.</summary>
    internal List<AdminRewardEvent> ListRewardEvents()
    {
        var now = DateTimeOffset.UtcNow;
        static DateTimeOffset T(object? v) => DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(v));
        static int N(object? v) => Convert.ToInt32(v);
        var all = _db.Query("SELECT * FROM reward_events ORDER BY start_at, id;").ConvertAll(r =>
            new AdminRewardEvent(Convert.ToInt64(r["id"]), (string)r["name"]!, T(r["start_at"]), T(r["end_at"]), N(r["exp_times"]), N(r["gp_times"]), N(r["fp_times"])));
        var ended = all.Where(e => e.State(now) == RewardEventState.Ended).Reverse().ToList();
        return [.. all.Except(ended), .. ended];
    }

    /// <summary>이벤트를 더한다. 할 수 없으면 이유를 돌려준다. 자리가 차면 가장 오래전에 끝난 것을 지운다.</summary>
    internal string? AddRewardEvent(AdminRewardEvent e, DateTimeOffset now) => _db.Transaction(() =>
    {
        var all = ListRewardEvents();
        if (all.Find(x => x.State(now) != RewardEventState.Ended && x.StartAt < e.EndAt && x.EndAt > e.StartAt) is { } other)
            return $"'{other.Name}' 이벤트와 기간이 겹칩니다. 기간을 바꾸거나 그 이벤트를 먼저 지우세요.";
        if (all.Count >= AdminRewardEvent.MaxCount)
        {
            if (all[^1].State(now) != RewardEventState.Ended) return $"이벤트는 {AdminRewardEvent.MaxCount}개까지 둘 수 있습니다. 쓰지 않는 이벤트를 지우세요.";
            _db.Execute("DELETE FROM reward_events WHERE id = ?;", all[^1].Id);
        }
        _db.Execute("INSERT INTO reward_events (name, start_at, end_at, exp_times, gp_times, fp_times) VALUES (?, ?, ?, ?, ?, ?);",
            e.Name, e.StartAt.ToUnixTimeSeconds(), e.EndAt.ToUnixTimeSeconds(), e.ExpTimes, e.GpTimes, e.FpTimes);
        return null;
    });

    /// <summary>진행 중이면 지금 끝내고, 아니면 지운다. 끝내거나 지우기 전의 상태를 돌려준다.</summary>
    internal RewardEventState? EndOrDeleteRewardEvent(long id, DateTimeOffset now) => _db.Transaction<RewardEventState?>(() =>
    {
        if (ListRewardEvents().Find(e => e.Id == id) is not { } found) return null;
        var state = found.State(now);
        if (state == RewardEventState.Running) _db.Execute("UPDATE reward_events SET end_at = ? WHERE id = ?;", now.ToUnixTimeSeconds(), id);
        else _db.Execute("DELETE FROM reward_events WHERE id = ?;", id);
        return state;
    });
}
