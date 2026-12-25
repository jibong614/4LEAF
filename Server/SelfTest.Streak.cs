using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 46. 연속 출석: 날수, 7일마다 보너스, 끊김, 상한, 끄기, 옛 계정, 여러 아바타, 안내 글, 운영 화면
    private static async Task RunStreakTestAsync(Encoding cp949)
    {
        var tuning = ServerTuning.Defaults with { MissionCount = 0 };
        Assert(Program.StreakText(3, 0, 0, tuning) == "연속 출석 3일째입니다. 4일 더 출석하면 500 GP와 20 FP를 드립니다."
            && Program.StreakText(8, 0, 0, tuning with { StreakGp = 0 }) == "연속 출석 8일째입니다. 6일 더 출석하면 20 FP를 드립니다."
            && Program.StreakText(7, 500, 20, tuning) == "연속 출석 7일째입니다. 보너스로 500 GP와 20 FP를 더 받았습니다.", "streak: texts");

        string path = Path.Combine(Path.GetTempPath(), $"4leaf_streak_{Guid.NewGuid():N}.db");
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string id in new[] { "ann", "old" }) { repo.CreateAccount(id, "pw", "", Gender.Male, "", ""); repo.CreateAvatar(id, 1, id + "Av"); }
            repo.CreateAvatar("ann", 2, "annTwo");
            AvatarRecord Ann(int slot = 0) => repo.GetAvatars("ann")[slot];
            var first = new DateTimeOffset(2026, 12, 26, 3, 0, 0, TimeSpan.Zero); // 해를 넘겨 이어지는지도 본다
            string Day(int n) => Program.KstDay(first.AddDays(n - 1));
            AttendancePay Come(int day, ServerTuning? t = null, int slot = 0, int fp = 10) => repo.AwardAttendance(Ann(slot), fp, Day(day), t ?? tuning);

            var (gp, fp) = (Ann().Gp, (int)Ann().Fp);
            for (int d = 1; d <= 6; d++)
                Assert(Come(d) is { Fp: 10, BonusGp: 0, BonusFp: 0 } pay && pay.Streak == d, $"streak: day {d}");
            Assert(Come(6, slot: 1) is { Streak: 0, Fp: 0 }, "streak: the other avatar on the same day");
            Assert(Come(7) is { Streak: 7, Fp: 10, BonusGp: 500, BonusFp: 20 } week && week.Avatar.Gp == gp + 500 && Ann().Gp == gp + 500 && Ann().Fp == fp + 70 + 20 && week.Avatar.Fp == Ann().Fp, "streak: bonus on day 7");
            Assert(Come(7) is { Streak: 0, BonusGp: 0 } && Come(3).Streak == 0 && Ann().Gp == gp + 500, "streak: once a day, and an earlier day changes nothing");
            var log = repo.GetPointLog(Ann().Id, null, "reward", 2, r => Program.PointReasonText(r, new WorldState().Catalog))!;
            Assert(log.Entries[0] is { Text: "연속 출석 7일 보너스", Gp: 500, Fp: 20 } && log.Entries[1].Text == $"출석 ({Day(7)})", "streak: point log");

            // 다른 아바타로 와도 계정의 날수가 이어진다. 하루 빠지면 다시 1일
            Assert(Come(8, slot: 1).Streak == 8 && Come(10).Streak == 1 && Come(11).Streak == 2, "streak: per account, starts over after a missed day");

            // 상한이면 받을 수 있는 만큼만
            db.Execute("UPDATE accounts SET attendance_streak = 13 WHERE id = 'ann';");
            db.Execute("UPDATE avatars SET gp = 1999999900, fp = 65520;");
            Assert(Come(12) is { Streak: 14, Fp: 10, BonusGp: 100, BonusFp: 5 } && Ann() is { Gp: 2_000_000_000, Fp: ushort.MaxValue }, "streak: limits");
            db.Execute("UPDATE avatars SET gp = 0, fp = 0;");

            // 간격을 바꾸면 그 간격으로, 보너스를 끄면 날수만 센다
            Assert(Come(13, tuning with { StreakDays = 5 }) is { Streak: 15, BonusGp: 500 } && Come(14, tuning with { StreakDays = 2, StreakGp = 0, StreakFp = 0 }) is { Streak: 16, BonusGp: 0, BonusFp: 0 }, "streak: other interval and turned off");
            Assert(Come(15, fp: 0) is { Streak: 17, Fp: 0 } && Come(16, tuning with { StreakDays = 9, StreakFp = 0 }, fp: 0) is { Streak: 18, Fp: 0, BonusGp: 500, BonusFp: 0 } && Ann() is { Gp: 1000, Fp: 40 }, "streak: without attendance FP");

            // 이 기능이 없던 때 어제 출석한 계정은 오늘이 2일째다
            db.Execute("UPDATE accounts SET last_attendance_kst = ? WHERE id = 'old';", Day(1));
            Assert(repo.AwardAttendance(repo.GetAvatars("old")[0], 10, Day(2), tuning).Streak == 2, "streak: account from before");

            // 운영 화면: 오늘이나 어제까지 이어진 것만 보여 준다
            var config = new ServerConfig(System.Net.IPAddress.Loopback, 33000, path, ".");
            var world = new WorldState { Repo = repo, AttendanceFp = 0, Tuning = tuning with { ExpPerAttendance = 0 } };
            async Task<int> Shown(int daysAgo)
            {
                db.Execute("UPDATE accounts SET last_attendance_kst = ?, attendance_streak = 5 WHERE id = 'ann';", Program.KstDay(DateTimeOffset.UtcNow.AddDays(-daysAgo)));
                return (await Program.HandleAdminAsync(new("accounts"), config, repo, world)).Accounts!.Single(a => a.Id == "ann").AttendanceStreak;
            }
            Assert(await Shown(0) == 5 && await Shown(1) == 5 && await Shown(2) == 0, "streak: operator list");

            // 출석 FP 와 경험치를 꺼도 보너스가 켜져 있으면 센다. 모두 끄면 적지 않는다
            await Shown(1);
            var session = new ClientSession { SessionId = 1, Stream = Stream.Null, AccountId = "ann", Avatar = Ann() };
            world.Sessions[1] = session;
            Program.TickAttendance(world, DateTimeOffset.UtcNow);
            Assert(session.UnseenStreak == 6 && session.UnseenAttendanceFp == 0, "streak: counted with attendance FP turned off");
            Program.TickAttendance(world, DateTimeOffset.UtcNow.AddDays(1));
            Assert(session is { UnseenStreak: 7, UnseenBonusGp: 500, UnseenBonusFp: 20 } && session.Avatar!.Gp == Ann().Gp && session.Avatar.Fp == Ann().Fp, "streak: bonus at midnight reaches the session");
            world.Tuning = world.Tuning with { StreakGp = 0, StreakFp = 0 };
            Program.TickAttendance(world, DateTimeOffset.UtcNow.AddDays(2));
            Assert(session.UnseenStreak == 7 && (string?)db.Query("SELECT last_attendance_kst FROM accounts WHERE id = 'ann';")[0]["last_attendance_kst"] == Program.KstDay(DateTimeOffset.UtcNow.AddDays(1)), "streak: everything turned off");
        }
        finally
        {
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 46. Attendance streak: days, bonus every 7 days, missed day, limits, turned off, older accounts, operator list");
    }
}
