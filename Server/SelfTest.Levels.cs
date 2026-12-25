using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

/// <summary>44. 경험치와 레벨업: 한 판의 양, 여러 레벨과 보상, 상한, 접속 시간, 출석, 안내 창, /레벨, 운영 화면.</summary>
public static partial class SelfTest
{
    private static async Task RunLevelTestAsync(Encoding cp949)
    {
        var tuning = ServerTuning.Defaults with { StreakGp = 0, StreakFp = 0, MissionCount = 0 };
        var who = new ClientSession { SessionId = 1, Stream = Stream.Null };
        int Exp(DiceOutcome outcome, bool people) => Program.DiceExp(new(who, outcome, people), tuning);
        Assert(Exp(DiceOutcome.Win, true) == 40 && Exp(DiceOutcome.Loss, true) == 20 && Exp(DiceOutcome.Leave, true) == 0, "exp: win, loss, leaving");
        Assert(Exp(DiceOutcome.Win, false) == 20 && Exp(DiceOutcome.Loss, false) == 10, "exp: half against computers");

        string path = Path.Combine(Path.GetTempPath(), $"4leaf_levels_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            repo.CreateAccount("lee", "pw", "", Gender.Male, "", "");
            long id = repo.CreateAvatar("lee", 1, "이레").Id;
            var world = new WorldState { Repo = repo, AttendanceFp = 0, Tuning = tuning };
            AvatarRecord Now() => repo.GetAvatars("lee")[0];
            void Set(int level, long exp, long gp) => db.Execute("UPDATE avatars SET level = ?, exp = ?, gp = ? WHERE id = ?;", level, exp, gp, id);
            string Reason() => (string)db.Query("SELECT reason FROM point_logs ORDER BY id DESC LIMIT 1;")[0]["reason"]!;

            Set(1, 0, 1000);
            Assert(repo.AddExp(id, 99, tuning) is null && Now() is { Level: 1, Exp: 99, Gp: 1000 }, "exp below the need");
            Assert(repo.AddExp(id, 1, tuning) == new LevelUp(1, 2, 200, 1200) && Now() is { Level: 2, Exp: 0, Gp: 1200 }, "level 2 pays 200 GP");
            Assert(Program.PointReasonText(Reason(), world.Catalog) == "레벨업: 1 → 2", "point log text");
            Assert(repo.AddExp(id, 200 + 300 + 5, tuning) == new LevelUp(2, 4, 700, 1900) && Now() is { Level: 4, Exp: 5 }, "two levels at once");
            Set(254, 0, 1_999_999_990);
            Assert(repo.AddExp(id, 25_400 + 7, tuning) == new LevelUp(254, 255, 10, 2_000_000_000) && Now().Exp == 0, "highest level and GP limit");
            Assert(repo.AddExp(id, 1_000_000_000, tuning) is null && Now() is { Level: 255, Exp: 0 }, "no exp above the highest level");
            Assert(repo.AddExp(-1, 5, tuning) is null, "deleted avatar");
            Set(3, 50, 0);
            repo.AdminUpdateAvatar(id, 10, null, null);
            Assert(Now() is { Level: 3, Exp: 50 }, "operator changes GP only");
            repo.AdminUpdateAvatar(id, null, null, 7);
            Assert(Now() is { Level: 7, Exp: 0 }, "operator's level starts at 0 exp");
            Assert(Program.LevelText(3, 1234, tuning with { ExpPerLevel = 1000 }) == "레벨 3, 경험치 1,234 / 3,000. 다음 레벨까지 1,766 남았습니다."
                && Program.LevelText(255, 0, tuning) == "레벨 255, 가장 높은 레벨입니다.", "/레벨 text");

            // 접속: 출석 FP 를 꺼도 출석 경험치는 하루 한 번 받는다
            Set(1, 60, 0);
            async Task<(TcpClient, NetworkStream)> Login()
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, 3, .. cp949.GetBytes("lee"), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, "login");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                var p = (await RecvFrameAsync(s)).payload;
                Assert(U32At(p, 4) == 0 && p[8 + 0x15] == Now().Level - 1 && U32At(p, 8 + 0x6C) == Now().Gp, "avatar answer carries level and GP");
                return (c, s);
            }
            async Task<List<string>> Notices(NetworkStream s, bool openMap)
            {
                if (openMap)
                {
                    await SendFrameAsync(s, 2, [.. new byte[8], .. cp949.GetBytes("/WorldMap\0")]);
                    await SendFrameAsync(s, 0, [1, 0, 10, 0]);
                }
                await SendFrameAsync(s, 3, [77, 0, 0, 0, 5, 0, 0, 0, .. cp949.GetBytes("nobody")]);
                var got = new List<string>();
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 3 && U32At(d, 0) == 77) return got;
                    if (ch == 1 && U32At(d, 0) == 0 && U32At(d, 4) == 3) got.Add(ReadCString(d, 10 + d[8], d.Length - 10 - d[8], cp949));
                }
            }
            async Task Gone()
            {
                for (int i = 0; i < 100 && !world.Sessions.IsEmpty; i++) await Task.Delay(20);
                Assert(world.Sessions.IsEmpty, "left");
            }

            var (c1, lee) = await Login();
            Assert(Now() is { Level: 1, Exp: 90 }, "attendance exp without attendance FP");
            Assert((await Notices(lee, true)).Count == 0, "nothing to tell");
            var session = world.Sessions.Values.Single();
            var start = session.ConnectedAt;
            Program.TickPlayExp(world, start.AddSeconds(59));
            Assert(Now().Exp == 90, "less than a minute");
            for (int s = 60; s < 120; s += 20) Program.TickPlayExp(world, start.AddSeconds(s));
            Assert(Now().Exp == 91, "one minute once");
            Program.TickPlayExp(world, start.AddMinutes(12));
            Assert(Now() is { Level: 2, Exp: 2, Gp: 200 } && session.Avatar is { Level: 2, Gp: 200 }, "skipped minutes are paid, session follows");
            Assert((await Notices(lee, false)).Count == 0, "no box in the middle of chat");
            Assert(await Notices(lee, true) is ["2레벨이 되었습니다. 보상으로 200 GP를 받았습니다."], "told on the next map");
            Assert((await Notices(lee, true)).Count == 0, "told once");

            // 끄면 오르지 않고, 다시 켜도 꺼져 있던 시간을 몰아 주지 않는다
            world.Tuning = tuning with { ExpPerMinute = 0 };
            Program.TickPlayExp(world, start.AddMinutes(100));
            world.Tuning = tuning;
            Program.TickPlayExp(world, start.AddMinutes(101));
            Assert(Now().Exp == 3, "time while turned off is not paid later");

            // 자정 출석과 레벨업을 한 창에 알린다
            world.AttendanceFp = 10;
            Set(2, 175, 0);
            Program.TickAttendance(world, DateTimeOffset.UtcNow.AddDays(1));
            var told = await Notices(lee, true);
            Assert(Now() is { Level: 3, Exp: 5, Gp: 300 } && told.Count == 1 && told[0].StartsWith("출석 보상으로 10 FP를 받았습니다.\n3레벨이") && told[0].EndsWith("300 GP를 받았습니다."), "attendance and level in one box");
            Program.TickAttendance(world, DateTimeOffset.UtcNow.AddDays(1));
            Assert(Now().Exp == 5, "attendance once a day");
            c1.Dispose();
            await Gone();

            var (c2, again) = await Login();
            Assert(Now() is { Level: 3, Exp: 5 }, "logging in again on the same day");
            c2.Dispose();
            await Gone();
        }
        finally
        {
            listener.Stop();
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 44. Levels: dice exp, several levels, rewards, limits, play time, attendance, notices, operator changes");
    }
}
