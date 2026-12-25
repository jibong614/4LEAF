namespace FourLeafServer;

/// <summary>예고한 서버 중지. Restart 는 끈 뒤 관리 프로그램이 다시 켠다는 뜻이고, 안내 문구만 달라진다.</summary>
internal sealed record StopPlan(DateTimeOffset At, bool Restart, string Reason)
{
    public const int MaxMinutes = 1440, MaxReason = 80;

    /// <summary>안내 단계. 단계가 바뀔 때마다 한 번씩 알린다: 예고한 때, 10분, 5분, 1분 전.</summary>
    public int Stage(DateTimeOffset now) => (At - now).TotalMinutes switch { <= 1 => 1, <= 5 => 5, <= 10 => 10, _ => int.MaxValue };

    public string Text(DateTimeOffset now)
    {
        int minutes = Math.Max(1, (int)Math.Ceiling((At - now).TotalMinutes - 0.05)); // 막 예고한 5분이 4분 59초라서 줄지 않게
        string left = minutes < 60 ? $"{minutes}분" : minutes % 60 == 0 ? $"{minutes / 60}시간" : $"{minutes / 60}시간 {minutes % 60}분";
        return $"약 {left} 뒤({At.ToOffset(TimeSpan.FromHours(9)):HH:mm})에 서버를 {(Restart ? "다시 시작합니다" : "닫습니다")}. 그때 접속이 끊깁니다."
            + (Reason.Length > 0 ? "\n" + Reason : "");
    }
}

public static partial class Program
{
    /// <summary>예고한 중지를 접속자에게 단계마다 알리고, 시각이 되면 서버를 끈다. 1초마다 부른다.</summary>
    internal static void TickStopPlan(WorldState world, DateTimeOffset now)
    {
        if (world.StopPlan is not { } plan) return;
        if (now >= plan.At)
        {
            if (world.RequestStop is not { } stop) return;
            world.RequestStop = null;
            Console.WriteLine($"[점검] 예고한 시각이 되어 서버를 {(plan.Restart ? "다시 시작하려고 " : "")}끕니다.");
            stop();
            return;
        }
        int stage = plan.Stage(now);
        string text = plan.Text(now);
        // 월드맵을 한 번 연 사람에게만 보낸다. 그 전에는 클라가 안내 창을 띄우지 못한다. 나중에 들어온 사람도 여기서 듣는다
        foreach (var s in world.Sessions.Values)
        {
            lock (s)
            {
                if (s.IsBot || !s.MemosDelivered || ReferenceEquals(s.ToldStop, plan) && s.ToldStopStage == stage) continue;
                (s.ToldStop, s.ToldStopStage) = (plan, stage);
            }
            _ = SafeNoticeAsync(s, "서버 점검", text); // 느린 접속자를 기다리지 않는다
        }
    }

    private static async Task SafeNoticeAsync(ClientSession s, string title, string text)
    {
        try { await PushNoticeAsync(s, title, text); } catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    private static AdminResponse HandleStopPlan(AdminRequest req, WorldState world)
    {
        static AdminResponse Fail(string m) => new(false) { Message = m };
        var now = DateTimeOffset.UtcNow;
        if (req.Cmd == "cancelStop")
        {
            if (world.StopPlan is not { } old || now >= old.At) return Fail("취소할 점검 예고가 없습니다.");
            world.StopPlan = null;
            foreach (var s in world.Sessions.Values)
                if (ReferenceEquals(s.ToldStop, old))
                {
                    s.ToldStop = null;
                    _ = SafeNoticeAsync(s, "서버 점검", "서버 점검이 취소되었습니다. 계속 이용하세요.");
                }
            Console.WriteLine("[Admin] 점검 예고 취소");
            return new(true) { Message = "점검 예고를 취소했습니다." };
        }
        int minutes = req.Minutes ?? 0;
        if (minutes is < 1 or > StopPlan.MaxMinutes) return Fail($"1분 ~ {StopPlan.MaxMinutes / 60}시간 뒤로 정하세요.");
        string reason = (req.Text ?? "").ReplaceLineEndings(" ").Trim();
        if (reason.Length > StopPlan.MaxReason) return Fail($"안내 글은 {StopPlan.MaxReason}자까지 적을 수 있습니다.");
        var plan = new StopPlan(now.AddMinutes(minutes), req.Restart, reason);
        world.StopPlan = plan;
        TickStopPlan(world, now);
        string at = $"{plan.At.ToOffset(TimeSpan.FromHours(9)):HH:mm}";
        Console.WriteLine($"[Admin] 점검 예고: {at} 에 {(plan.Restart ? "다시 시작" : "중지")}");
        return new(true) { Message = $"{at}에 서버를 {(plan.Restart ? "다시 시작한다고" : "끈다고")} 접속자에게 알렸습니다." };
    }
}
