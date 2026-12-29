using System.Globalization;

namespace FourLeafServer;

/// <summary>출석으로 준 것. Streak 는 오늘까지 이어서 출석한 날수이고, 오늘 이미 출석했으면 0 이다.</summary>
public readonly record struct AttendancePay(AvatarRecord Avatar, int Fp = 0, int Streak = 0, long BonusGp = 0, int BonusFp = 0);

/// <summary>
/// 출석 FP 와 경험치: 한국 날짜마다 계정당 한 번. 아바타를 고를 때, 그리고 접속한 채 자정을 넘기면 그때 준다.
/// 연속 출석 보너스: 하루도 빠지지 않고 정한 날수를 채울 때마다 준다(7일이면 7, 14, 21일째). 연속 날수도 계정마다 센다.
/// 안내 창은 게임이나 채팅을 가리지 않게 다음에 지역 화면(월드맵, 거리 등)을 열 때 띄운다.
/// </summary>
public static partial class Program
{
    internal static string KstDay(DateTimeOffset now)
        => now.ToOffset(TimeSpan.FromHours(9)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>출석, 출석 경험치, 연속 출석 보너스를 모두 껐다. 이때는 출석을 적지 않는다.</summary>
    private static bool AttendanceOff(WorldState world)
        => world.AttendanceFp <= 0 && world.Tuning.ExpPerAttendance <= 0 && !world.Tuning.HasStreakBonus;

    private static AvatarRecord GiveAttendance(ClientSession session, AvatarRecord av, GameRepository repo, WorldState world, DateTimeOffset now)
    {
        var tuning = world.Tuning;
        string day = KstDay(now);
        if (AttendanceOff(world)) return av;
        session.AttendanceDay = day; // 실패해도 1초마다 다시 시도하지 않는다. 다음 접속 때 받는다
        var pay = repo.AwardAttendance(av, world.AttendanceFp * (ActiveEvent(world, now)?.FpTimes ?? 1), day, tuning);
        if (pay.Streak == 0) return pay.Avatar;
        Interlocked.Add(ref session.UnseenAttendanceFp, pay.Fp);
        Interlocked.Add(ref session.UnseenBonusGp, pay.BonusGp);
        Interlocked.Add(ref session.UnseenBonusFp, pay.BonusFp);
        if (tuning.HasStreakBonus) session.UnseenStreak = pay.Streak;
        Console.WriteLine($"    -> Attendance {day}: +{pay.Fp} FP, streak {pay.Streak}, bonus {pay.BonusGp} GP {pay.BonusFp} FP (avatar={av.Name})");
        return GiveExp(session, pay.Avatar, repo, EventExp(world, tuning.ExpPerAttendance, now), tuning);
    }

    /// <summary>접속한 채 날짜가 바뀐 사람에게 새 날의 출석 FP 를 준다. 1초마다 부른다.</summary>
    internal static void TickAttendance(WorldState world, DateTimeOffset now)
    {
        if (world.Repo is not { } repo || AttendanceOff(world)) return;
        string day = KstDay(now);
        foreach (var s in world.Sessions.Values)
        {
            if (s.Avatar is not { } av || s.AttendanceDay == day) continue;
            try
            {
                var paid = GiveAttendance(s, av, repo, world, now);
                // 그 사이 장착 등이 바뀌었을 수 있으므로 포인트와 레벨만 옮긴다
                if (s.Avatar is { } current) s.Avatar = current with { Gp = paid.Gp, Fp = paid.Fp, Level = paid.Level };
            }
            catch (Exception ex) { Console.WriteLine($"[Attendance] #{s.SessionId} 지급 실패: {ex.Message}"); }
        }
    }

    /// <summary>연속 출석 안내. 보너스를 받았으면 그 양을, 아니면 며칠 더 출석하면 되는지 알린다.</summary>
    internal static string StreakText(int streak, long bonusGp, int bonusFp, ServerTuning tuning)
        => $"연속 출석 {streak}일째입니다. " + (bonusGp > 0 || bonusFp > 0 ? $"보너스로 {GiftText(bonusGp, bonusFp)}를 더 받았습니다."
            : $"{tuning.StreakDays - streak % tuning.StreakDays}일 더 출석하면 {GiftText(tuning.StreakGp, tuning.StreakFp)}를 드립니다.");
}

public sealed partial class GameRepository
{
    private static string DayBefore(string day)
        => DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>한국 날짜 day 의 출석을 적고 FP 와 연속 출석 보너스를 준다. 계정당 하루 한 번이며, 이미 출석한 날이면 Streak 가 0 이다.</summary>
    public AttendancePay AwardAttendance(AvatarRecord av, int fp, string day, ServerTuning tuning) => _db.Transaction(() =>
    {
        if (_db.Query("SELECT last_attendance_kst, attendance_streak FROM accounts WHERE id = ?;", av.AccountId).SingleOrDefault() is not { } account) return new(av);
        string? last = account["last_attendance_kst"] as string;
        var (now, _) = AwardPointsCore(av, 0, 0, ""); // 지금 잔액
        if (string.CompareOrdinal(last, day) >= 0) return new AttendancePay(now);
        // 이 기능이 없을 때 어제 출석한 계정은 0 으로 남아 있으므로 어제를 1일로 본다
        int streak = last == DayBefore(day) ? Math.Max(1, Convert.ToInt32(account["attendance_streak"])) + 1 : 1;
        // FP 를 주지 않거나 상한이라 못 주는 날도 출석으로 적는다(출석 경험치를 두 번 주지 않게)
        _db.Execute("UPDATE accounts SET last_attendance_kst = ?, attendance_streak = ?, attendance_days = attendance_days + 1 WHERE id = ?;", day, streak, av.AccountId);
        (now, int paid) = AwardPointsCore(now, 0, fp, $"Attendance {day}");
        if (!tuning.HasStreakBonus || streak % tuning.StreakDays != 0) return new(now, paid, streak);
        uint before = now.Gp;
        (now, int bonusFp) = AwardPointsCore(now, (int)Math.Clamp(MaxGp - now.Gp, 0, tuning.StreakGp), tuning.StreakFp, $"Streak {streak}");
        return new(now, paid, streak, now.Gp - before, bonusFp);
    });

    /// <summary>지금 이어지고 있는 연속 출석 날수. 어제 출석하지 않았으면 0.</summary>
    private static int CurrentStreak(object? last, object? streak, DateTimeOffset now)
        => last is string day && string.CompareOrdinal(day, DayBefore(Program.KstDay(now))) >= 0 ? Math.Max(1, Convert.ToInt32(streak)) : 0;
}
