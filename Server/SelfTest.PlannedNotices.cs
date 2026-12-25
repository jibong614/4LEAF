using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 45. 예약·반복 공지: 거절, 한 번, 되풀이, 자리 비운 사람, 월드맵 전, 서버가 꺼져 있던 사이, 개수, 삭제
    private static async Task RunPlannedNoticeTestAsync(Encoding cp949)
    {
        var start = new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.Zero);
        var daily = new AdminPlannedNotice(1, start, AdminPlannedNotice.Daily, "");
        Assert(daily.NextAfter(start) == start.AddDays(1) && daily.NextAfter(start.AddSeconds(3)) == start.AddDays(1) && daily.NextAfter(start.AddDays(3).AddHours(1)) == start.AddDays(4), "notices: next daily time keeps the clock time");
        Assert((daily with { EveryMinutes = 30 }).NextAfter(start.AddMinutes(95)) == start.AddMinutes(120) && (daily with { EveryMinutes = 0 }).NextAfter(start.AddDays(1)) == start && daily.NextAfter(start.AddSeconds(-1)) == start, "notices: next time");

        string path = Path.Combine(Path.GetTempPath(), $"4leaf_notices_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string id in new[] { "early", "late" }) { repo.CreateAccount(id, "pw", "", Gender.Male, "", ""); repo.CreateAvatar(id, 1, id + "Av"); }
            var world = new WorldState { Repo = repo };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            Task<AdminResponse> Do(AdminRequest req) => Program.HandleAdminAsync(req, config, repo, world);
            Task<AdminResponse> Plan(DateTimeOffset? at, int? every, string? text) => Do(new("planNotice") { At = at, Minutes = every, Text = text });
            async Task<List<AdminPlannedNotice>> List() => (await Do(new("plannedNotices"))).PlannedNotices!;

            async Task<(TcpClient, NetworkStream)> Login(string id)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"notices: login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"notices: avatar {id}");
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

            var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            foreach (var bad in new[] { await Plan(null, null, "글"), await Plan(now.AddSeconds(-1), null, "글"), await Plan(now.AddDays(61), null, "글"), await Plan(now.AddHours(1), null, " \r\n "),
                await Plan(now.AddHours(1), 9, "글"), await Plan(now.AddHours(1), -1, "글"), await Plan(now.AddHours(1), 10081, "글"), await Plan(now.AddHours(1), 0, new string('가', 1001)) })
                Assert(!bad.Ok && bad.Message!.Length > 0, "notices: refused");
            Assert((await List()).Count == 0, "notices: refusals add nothing");

            var (c1, early) = await Login("early");
            using var _1 = c1;
            var (c2, late) = await Login("late");
            using var _2 = c2;
            await EnterAgentAsync(early, cp949, "/WorldMap", "WorldMap");
            await Got(early);

            // 한 번: 그 시각에 한 번만, 월드맵을 아직 열지 않은 사람에게는 보내지 않는다
            var at = now.AddHours(1);
            Assert((await Plan(at, null, "8시에\r\n모입니다")).Ok && (await List()) is [{ EveryMinutes: 0, LastAt: null }], "notices: planned once");
            Program.TickPlannedNotices(world, at.AddSeconds(-1));
            Assert((await Got(early)).Count == 0, "notices: not early");
            Program.TickPlannedNotices(world, at);
            Program.TickPlannedNotices(world, at.AddSeconds(1));
            Assert((await Got(early)) is ["8시에\n모입니다"] && (await Got(late)).Count == 0, "notices: told once, not before the map");
            var once = (await List()).Single();
            Assert(once.LastCount == 1 && once.LastAt == at && once.State(at) == PlannedNoticeState.Sent, "notices: marked as sent");
            Assert((await Do(new("deleteNotice") { NoticeId = once.Id })).Ok && !(await Do(new("deleteNotice") { NoticeId = once.Id })).Ok && (await List()).Count == 0, "notices: deleted");

            // 되풀이: 움직인 사람만 다시 받는다
            foreach (var s in world.Sessions.Values) s.LastActiveAt = at;
            at = now.AddHours(2);
            Assert((await Plan(at, 30, "반복")).Ok, "notices: planned every 30 minutes");
            var session = world.Sessions.Values.Single(s => s.AccountId == "early");
            Program.TickPlannedNotices(world, at.AddSeconds(2));
            Assert((await List()) is [{ LastCount: 1 } first] && first.At == at.AddMinutes(30), "notices: next time after sending");
            session.LastActiveAt = at; // 창을 받은 뒤 아무것도 하지 않음
            Program.TickPlannedNotices(world, at.AddMinutes(30));
            Assert((await List()) is [{ LastCount: 0 } idle] && idle.At == at.AddMinutes(60), "notices: not piled up on an idle screen");
            session.LastActiveAt = at.AddMinutes(45);
            Program.TickPlannedNotices(world, at.AddMinutes(60));
            Assert((await Got(early)).SequenceEqual(["반복", "반복"]), "notices: told again after coming back");

            // 서버가 꺼져 있던 사이의 것은 보내지 않고 다음 차례로 넘긴다
            Assert((await Plan(now.AddHours(3), 0, "지난 공지")).Ok, "notices: planned once more");
            Program.TickPlannedNotices(world, at.AddDays(1).AddMinutes(10));
            var after = await List();
            var (single, repeat) = (after.Single(n => n.EveryMinutes == 0), after.Single(n => n.EveryMinutes > 0));
            Assert((await Got(early)).Count == 0 && repeat.At == at.AddDays(1).AddMinutes(30) && repeat.LastAt == at.AddMinutes(60), "notices: missed ones are skipped");
            Assert(single.LastAt is null && single.State(at.AddDays(1)) == PlannedNoticeState.Missed, "notices: a missed single notice is shown as missed");

            // 시작이 몇 초 늦는 정도는 보낸다. 지운 공지는 보내지 않는다
            session.LastActiveAt = repeat.At;
            Program.TickPlannedNotices(world, repeat.At.AddMinutes(4));
            Assert((await Got(early)) is ["반복"], "notices: a few minutes late is still sent");
            Assert((await Do(new("deleteNotice") { NoticeId = repeat.Id })).Ok, "notices: repeating one deleted");
            Program.TickPlannedNotices(world, repeat.At.AddDays(2));
            Assert((await Got(early)).Count == 0, "notices: nothing after deleting");

            // 자리가 차면 끝난 것부터 비우고, 모두 기다리는 중이면 거절한다
            db.Execute("UPDATE planned_notices SET last_at = 1;");
            for (int i = 0; i < AdminPlannedNotice.MaxCount; i++) Assert((await Plan(now.AddDays(1).AddMinutes(i), null, $"글 {i}")).Ok, "notices: fill");
            Assert(!(await Plan(now.AddDays(1), null, "넘침")).Ok && (await List()) is { Count: AdminPlannedNotice.MaxCount } full && full.All(n => n.Text.StartsWith("글 ")), "notices: at most 30");
        }
        finally
        {
            listener.Stop();
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 45. Planned notices: once, repeating, idle players, missed ones, limits, delete");
    }
}
