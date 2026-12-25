using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 39. 이용 통계: 방문은 하루 한 번, 접속 횟수, 자정 넘김, 최대 동시 접속, 다시 켠 서버, GP 흐름, 옛 DB
    private static async Task RunDailyStatsTestAsync(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_day_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string id in new[] { "a", "b" }) repo.CreateAccount(id, "pw", "", Gender.Male, "", "");
            var av = repo.CreateAvatar("a", 1, "AAv", gp: 1000);
            var world = new WorldState { Repo = repo };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            var now = DateTimeOffset.UtcNow;
            string today = Program.KstDay(now), tomorrow = Program.KstDay(now.AddDays(1));
            AdminDay? Day(string day, DateTimeOffset? at = null) => repo.DailyStats(at ?? now).SingleOrDefault(d => d.Day == day);

            async Task<TcpClient> Login(string id)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"daily: login {id}");
                return c;
            }
            async Task Leave(TcpClient c)
            {
                int left = world.Sessions.Count - 1;
                c.Dispose();
                for (int i = 0; i < 100 && world.Sessions.Count > left; i++) await Task.Delay(20);
                Assert(world.Sessions.Count == left, "daily: left");
            }

            Assert(Day(today) is { Visitors: null, Peak: null, NewAccounts: 2 }, "daily: days before counting have no visitors");
            Program.TickDailyStats(world, now);
            Assert(Day(today) is { Visitors: 0, Logins: 0, Peak: 0, PeakAt: null }, "daily: an empty day is zero, not missing");

            var a1 = await Login("a");
            Program.TickDailyStats(world, now);
            await Leave(a1);
            var a2 = await Login("a");
            var b1 = await Login("b");
            Program.TickDailyStats(world, now);
            Program.TickDailyStats(world, now.AddSeconds(1));
            Assert(Day(today) is { Visitors: 2, Logins: 3, Peak: 2 } d && d.PeakAt!.Value.ToUnixTimeSeconds() == now.ToUnixTimeSeconds(), "daily: one visit per account, every login, first time of the peak");

            // 서버를 다시 켜면 접속자가 줄어도 오늘의 최대값은 남는다
            await Leave(b1);
            Program.TickDailyStats(new WorldState { Repo = repo }, now);
            Assert(Day(today)!.Peak == 2, "daily: the peak survives a restart");

            // 접속한 채 자정을 넘기면 새 날의 방문. 접속 횟수는 그대로. 시계가 되돌아가도 다시 세지 않는다
            Program.TickDailyStats(world, now.AddDays(1));
            Assert(Day(tomorrow, now.AddDays(1)) is { Visitors: 1, Logins: 0, Peak: 1 } && Day(today)!.Visitors == 2, "daily: past midnight");
            Program.TickDailyStats(world, now);
            Assert(Day(today) is { Visitors: 2, Peak: 2 }, "daily: a clock set back does not count twice");
            await Leave(a2);

            // 가입하고 바로 노는 사람은 로그인을 거치지 않으므로 1초마다 도는 쪽이 센다. 봇은 세지 않는다
            repo.CreateAccount("new", "pw", "", Gender.Male, "", "");
            var signup = new WorldState { Repo = repo };
            signup.Sessions[1] = new ClientSession { SessionId = 1, Stream = Stream.Null, AccountId = "new" };
            signup.Sessions[2] = new ClientSession { SessionId = 2, Stream = Stream.Null };
            Program.TickDailyStats(signup, now);
            Assert(Day(today) is { Visitors: 3, Logins: 3, NewAccounts: 3, Peak: 2 }, "daily: sign-ups count, connections before login do not");

            repo.AdjustPoints(av.Id, 30, 0, "SessionTime (60s)");
            repo.AdjustPoints(av.Id, 70, 5, "D1 game room #2 (45s, 3p)");
            repo.AdjustPoints(av.Id, -500, 0, "Buy x (Card)");
            repo.AdjustPoints(av.Id, 100, 0, "Sell 0x1 (Card)");
            Assert((await Program.HandleAdminAsync(new("giveAll") { Kind = "all", Gp = 9 }, config, repo, world)).Ok, "daily: gift");
            var monitor = (await Program.HandleAdminAsync(new("monitor") { MinimumGpIncrease = 1 }, config, repo, world)).Monitoring!;
            Assert(monitor.Days!.Single(x => x.Day == today) is { EarnedGp: 100, ShopGp: 400 }, "daily: earned and spent GP without gifts, first points and sales");
            Assert((await Program.HandleAdminAsync(new("monitor"), config, repo, world)).Monitoring!.Days is null, "daily: only when asked");

            // 한국 날짜로 나누고(UTC 15시가 자정), 90일보다 오래된 것은 뺀다. 최근 날짜부터
            var kst = now.ToOffset(TimeSpan.FromHours(9));
            var midnight = new DateTimeOffset(kst.Date, kst.Offset);
            void At(DateTimeOffset time, int gp) => db.Execute("INSERT INTO point_logs (avatar_id, delta_gp, delta_fp, reason, created_at) VALUES (?, ?, 0, 'SessionTime (60s)', ?);", av.Id, gp, time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss"));
            At(midnight.AddDays(-3), 11);
            At(midnight.AddDays(-3).AddSeconds(-1), 12);
            At(midnight.AddDays(-89), 13);
            At(midnight.AddDays(-89).AddSeconds(-1), 14);
            var all = repo.DailyStats(now);
            Assert(all.Where(x => string.CompareOrdinal(x.Day, today) < 0 && x.EarnedGp > 0).Select(x => (x.Day, x.EarnedGp)).SequenceEqual(
                [(Program.KstDay(midnight.AddDays(-3)), 11L), (Program.KstDay(midnight.AddDays(-4)), 12L), (Program.KstDay(midnight.AddDays(-89)), 13L)]), "daily: Korean days, 90 of them");

            // 계정을 지워도 그날의 방문 수는 그대로
            repo.DeleteAccount("b");
            Assert(Day(today)!.Visitors == 3, "daily: deleting an account keeps the count");
        }
        finally
        {
            listener.Stop();
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 39. Daily stats: visits, logins, midnight, peak, restart, GP, range");
    }
}
