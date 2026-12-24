using System.Globalization;

namespace FourLeafServer;

/// <summary>
/// 출석 FP: 한국 날짜마다 계정당 한 번. 아바타를 고를 때, 그리고 접속한 채 자정을 넘기면 그때 준다.
/// 안내 창은 게임이나 채팅을 가리지 않게 다음에 지역 화면(월드맵, 거리 등)을 열 때 띄운다.
/// </summary>
public static partial class Program
{
    internal static string KstDay(DateTimeOffset now)
        => now.ToOffset(TimeSpan.FromHours(9)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static AvatarRecord GiveAttendance(ClientSession session, AvatarRecord av, GameRepository repo, int fp, string day)
    {
        if (fp <= 0) return av;
        session.AttendanceDay = day; // 실패해도 1초마다 다시 시도하지 않는다. 다음 접속 때 받는다
        var (now, paid) = repo.AwardAttendance(av, fp, day);
        if (paid > 0)
        {
            Interlocked.Add(ref session.UnseenAttendanceFp, paid);
            Console.WriteLine($"    -> Attendance {day}: +{paid} FP (avatar={av.Name})");
        }
        return now;
    }

    /// <summary>접속한 채 날짜가 바뀐 사람에게 새 날의 출석 FP 를 준다. 1초마다 부른다.</summary>
    internal static void TickAttendance(WorldState world, DateTimeOffset now)
    {
        if (world.AttendanceFp <= 0 || world.Repo is not { } repo) return;
        string day = KstDay(now);
        foreach (var s in world.Sessions.Values)
        {
            if (s.Avatar is not { } av || s.AttendanceDay == day) continue;
            try
            {
                var paid = GiveAttendance(s, av, repo, world.AttendanceFp, day);
                // 그 사이 장착 등이 바뀌었을 수 있으므로 포인트만 옮긴다
                if (s.Avatar is { } current) s.Avatar = current with { Gp = paid.Gp, Fp = paid.Fp };
            }
            catch (Exception ex) { Console.WriteLine($"[Attendance] #{s.SessionId} 지급 실패: {ex.Message}"); }
        }
    }

    private static async Task ShowAttendanceAsync(ClientSession session)
    {
        int fp = Interlocked.Exchange(ref session.UnseenAttendanceFp, 0);
        if (fp > 0) await PushNoticeAsync(session, "출석 보상", $"출석 보상으로 {fp} FP를 받았습니다.");
    }
}
