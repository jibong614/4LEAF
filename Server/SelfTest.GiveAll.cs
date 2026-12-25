using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 38. 전체 지급: 대상, 한도, 기록, 접속자 알림, 거절하면 그대로, 게임에서 번 포인트와 섞여도 잃지 않음
    private static async Task RunGiveAllTestAsync(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_gift_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string id in new[] { "on", "off", "full" }) repo.CreateAccount(id, "pw", "", Gender.Male, "", "");
            var a = repo.CreateAvatar("on", 1, "OnAv", gp: 1000, fp: 10);
            var second = repo.CreateAvatar("on", 1, "OnTwo", gp: 50, fp: 5);
            var off = repo.CreateAvatar("off", 1, "OffAv", gp: 200, fp: 65530);
            var full = repo.CreateAvatar("full", 1, "FullAv", gp: 2_000_000_000, fp: 65535);
            var world = new WorldState { Repo = repo };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            Task<AdminResponse> Give(string? kind, long? gp = null, int? fp = null, string? text = null, bool preview = false)
                => Program.HandleAdminAsync(new("giveAll") { Kind = kind, Gp = gp, Fp = fp, Text = text, Preview = preview }, config, repo, world);
            async Task<AdminPointLog> Log(long id) => (await Program.HandleAdminAsync(new("pointLog") { AvatarId = id }, config, repo, world)).PointLog!;
            async Task<string> Points()
            {
                var all = new List<string>();
                foreach (long id in new[] { a.Id, second.Id, off.Id, full.Id }) { var l = await Log(id); all.Add($"{l.Gp}/{l.Fp}"); }
                return string.Join(" ", all);
            }

            async Task<(TcpClient, NetworkStream)> Login(string id)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"give all: login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"give all: avatar {id}");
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

            const string Before = "1000/10 50/5 200/65530 2000000000/65535";
            Assert(!(await Give("online", 100)).Ok && (await Give("online", preview: true)).Count == 0, "give all: nobody online");
            var (c1, s1) = await Login("on");
            using var _1 = c1;
            await EnterAgentAsync(s1, cp949, "/WorldMap", "WorldMap");
            await Got(s1);
            foreach (var (kind, gp, fp) in new (string?, long?, int?)[] { (null, 1, 1), ("some", 1, 1), ("all", null, null), ("all", 0, 0), ("all", -1, 5), ("all", 5, -1), ("all", 10_000_001, 0), ("all", 0, 65536) })
                Assert(!(await Give(kind, gp, fp)).Ok, $"give all: {kind} {gp} {fp} refused");
            Assert(!(await Give("all", 1, 1, new string('가', 81))).Ok, "give all: long text refused");
            Assert((await Give("all", 100, 10, preview: true)).Count == 4 && (await Give("online", preview: true)).Count == 1 && await Points() == Before, "give all: refusals and previews change nothing");

            // 접속 중인 아바타만. 같은 계정의 다른 아바타는 받지 않는다
            var res = await Give("online", 500, 20, " 즐거운\r\n하루 ");
            Assert(res is { Ok: true, Count: 1 } && await Points() == "1500/30 50/5 200/65530 2000000000/65535", "give all: only avatars in use");
            var got = await Got(s1);
            Assert(got is ["운영자가 500 GP와 20 FP를 보냈습니다.\n즐거운 하루"], "give all: told: " + string.Join(" / ", got));
            var session = world.Sessions.Values.Single(s => s.Avatar?.Id == a.Id);
            Assert(session.Avatar is { Gp: 1500, Fp: 30 }, "give all: the session has the new points");

            // 모두에게. 한도를 넘는 만큼은 빼고 실제로 준 값을 기록한다
            res = await Give("all", 0, 10);
            Assert(res is { Ok: true, Count: 3 } && res.Message!.Contains("1개는 한도까지만") && await Points() == "1500/40 50/15 200/65535 2000000000/65535", "give all: up to the limit: " + res.Message);
            var log = await Log(off.Id);
            Assert(log.Entries[0] is { Text: "운영자의 전체 지급", Gp: 0, Fp: 5, GpAfter: 200, FpAfter: 65535 } && (await Log(full.Id)).Entries.Count == 1, "give all: logs what was paid");
            got = await Got(s1);
            Assert(got is ["운영자가 10 FP를 보냈습니다."], "give all: FP only");

            // 게임에서 버는 것과 동시에 해도 잃거나 두 번 주지 않는다
            await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(async () =>
            {
                if (i % 2 == 0) Assert((await Give("all", 3)).Ok, "give all: concurrent");
                else repo.AdjustPoints(second.Id, 7, 0, "SessionTime (60s)");
            })));
            Assert(await Points() == "1560/40 250/15 260/65535 2000000000/65535", "give all: nothing lost: " + await Points());
            var today = repo.TodayGpIncreases(DateTimeOffset.UtcNow.AddHours(-1), 1, true);
            Assert(today is [{ Account: "on" }], "give all: gifts are not suspicious activity");
        }
        finally
        {
            listener.Stop();
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 38. Give all: targets, limits, log, notices, refusals, concurrency");
    }
}
