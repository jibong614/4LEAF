using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 37. 점검 예고: 단계별 안내, 월드맵 전에는 보내지 않음, 나중에 들어온 사람, 취소, 바꾸기, 시각이 되면 끄기
    private static async Task RunStopPlanTestAsync(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_stop_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string id in new[] { "early", "late" }) { repo.CreateAccount(id, "pw", "", Gender.Male, "", ""); repo.CreateAvatar(id, 1, id + "Av"); }
            int stops = 0;
            var world = new WorldState { Repo = repo, RequestStop = () => stops++ };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            Task<AdminResponse> Do(string cmd, int? minutes = null, bool restart = false, string? text = null)
                => Program.HandleAdminAsync(new(cmd) { Minutes = minutes, Restart = restart, Text = text }, config, repo, world);

            async Task<(TcpClient, NetworkStream)> Login(string id)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"stop plan: login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"stop plan: avatar {id}");
                return (c, s);
            }
            // 친구 찾기 응답이 올 때까지 받은 안내를 모은다
            async Task<List<string>> Got(NetworkStream s)
            {
                await SendFrameAsync(s, 3, [77, 0, 0, 0, 5, 0, 0, 0, .. cp949.GetBytes("nobody")]);
                var got = new List<string>();
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 3 && U32At(d, 0) == 77) return got;
                    if (ch == 1 && U32At(d, 4) == 3) got.Add(NoticeBody(d, cp949));
                }
            }

            var (c1, early) = await Login("early");
            using var _1 = c1;
            await EnterAgentAsync(early, cp949, "/WorldMap", "WorldMap");
            Assert((await Got(early)).Count == 0, "stop plan: nothing before");
            foreach (int? bad in new int?[] { null, 0, -5, 1441 }) Assert(!(await Do("planStop", bad)).Ok, $"stop plan: {bad} minutes refused");
            Assert(!(await Do("planStop", 5, text: new string('가', 81))).Ok && !(await Do("cancelStop")).Ok && world.StopPlan is null, "stop plan: refusals change nothing");

            var done = await Do("planStop", 30, restart: true, text: " 새 기능을\r\n넣습니다 ");
            var plan = world.StopPlan!;
            var snap = (await Do("snapshot")).Snapshot!;
            Assert(done.Ok && snap.StopRestarts && snap.StopAt == plan.At && Math.Abs((plan.At - DateTimeOffset.UtcNow).TotalMinutes - 30) < 0.1, "stop plan: shown in the snapshot");
            var told = await Got(early);
            Assert(told is [var first] && first.StartsWith("약 30분 뒤(") && first.Contains("다시 시작합니다") && first.EndsWith("\n새 기능을 넣습니다"), "stop plan: told at once: " + string.Join(" / ", told));

            // 단계가 바뀔 때만 다시 알린다
            foreach (var (left, expected) in new[] { (29.0, ""), (10.5, ""), (9.99, "약 10분 뒤("), (6, ""), (5, "약 5분 뒤("), (2, ""), (1, "약 1분 뒤("), (0.2, "") })
            {
                Program.TickStopPlan(world, plan.At.AddMinutes(-left));
                told = await Got(early);
                Assert(expected.Length == 0 ? told.Count == 0 : told.Count == 1 && told[0].StartsWith(expected), $"stop plan: {left} minutes before: {string.Join(" / ", told)}");
            }

            // 아바타만 고른 사람에게는 보내지 않고, 월드맵에 들어온 뒤 알린다
            var (c2, late) = await Login("late");
            using var _2 = c2;
            Program.TickStopPlan(world, plan.At.AddMinutes(-3));
            Assert((await Got(late)).Count == 0, "stop plan: not before the map");
            await EnterAgentAsync(late, cp949, "/WorldMap", "WorldMap");
            await Got(late);
            Program.TickStopPlan(world, plan.At.AddMinutes(-3));
            Assert((await Got(late)) is [var joined] && joined.StartsWith("약 3분 뒤("), "stop plan: newcomers are told");
            await Got(early);

            Assert((await Do("cancelStop")).Ok && world.StopPlan is null && (await Got(early)).SequenceEqual(["서버 점검이 취소되었습니다. 계속 이용하세요."]) && (await Got(late)).Count == 1, "stop plan: cancelled");
            Program.TickStopPlan(world, plan.At.AddMinutes(1));
            Assert(stops == 0, "stop plan: a cancelled plan does not stop the server");

            // 새로 예고하면 앞의 것을 바꾼다
            Assert((await Do("planStop", 60)).Ok && (await Do("planStop", 2)).Ok, "stop plan: replaced");
            told = await Got(early);
            Assert(told.Count == 2 && told[0].StartsWith("약 1시간 뒤(") && told[1].StartsWith("약 2분 뒤(") && told[1].EndsWith("닫습니다. 그때 접속이 끊깁니다."), "stop plan: the new time is told: " + string.Join(" / ", told));
            Program.TickStopPlan(world, world.StopPlan!.At.AddSeconds(-1));
            Assert(stops == 0, "stop plan: not early");
            Program.TickStopPlan(world, world.StopPlan!.At);
            Program.TickStopPlan(world, world.StopPlan!.At.AddSeconds(1));
            Assert(stops == 1, "stop plan: stops once at the time");
        }
        finally
        {
            listener.Stop();
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 37. Stop plan: staged notices, newcomers, cancel, replace, stop at the time");
    }
}
