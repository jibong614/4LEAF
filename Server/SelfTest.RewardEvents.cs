using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 48. 보상 이벤트: 만들기와 거절, 겹침, 경험치·접속 GP·출석 FP 배수, 시작과 끝 안내, 끝내기와 삭제, 자리
    private static async Task RunRewardEventTestAsync(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_event_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string who in new[] { "ann", "bob" }) { repo.CreateAccount(who, "pw", "", Gender.Male, "", ""); repo.CreateAvatar(who, 1, who + "Av"); }
            var world = new WorldState { Repo = repo, AttendanceFp = 10, Tuning = ServerTuning.Defaults with { StreakGp = 0, StreakFp = 0, MissionCount = 0 } };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            Task<AdminResponse> Do(AdminRequest req) => Program.HandleAdminAsync(req, config, repo, world);
            var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Task<AdminResponse> Make(string name, DateTimeOffset? at, DateTimeOffset? end, int? exp = 2, int? gp = null, int? fp = null)
                => Do(new("addRewardEvent") { Text = name, At = at, EndAt = end, ExpTimes = exp, GpTimes = gp, FpTimes = fp });

            foreach (var bad in new[] { await Make(" ", null, now.AddHours(1)), await Make(new string('가', 21), null, now.AddHours(1)), await Make("a", null, null), await Make("a", null, now.AddHours(-1)),
                await Make("a", now.AddHours(-1), now.AddHours(1)), await Make("a", now.AddHours(2), now.AddHours(2)), await Make("a", null, now.AddDays(62)),
                await Make("a", null, now.AddHours(1), 1, 1, 1), await Make("a", null, now.AddHours(1), 6), await Make("a", null, now.AddHours(1), 0) })
                Assert(!bad.Ok && bad.Message!.Length > 0, "events: refused");
            Assert((await Do(new("rewardEvents"))).RewardEvents is { Count: 0 } && world.Events.Count == 0, "events: refusals add nothing");

            // 안내 글: 자정에 끝나면 앞날의 24:00
            var kst = TimeSpan.FromHours(9);
            var sample = new AdminRewardEvent(1, "성탄 이벤트", now, new(2026, 12, 28, 0, 0, 0, kst), 2, 3, 1);
            Assert(Program.EventText(sample) == "[성탄 이벤트] 12월 27일 24:00까지 경험치 2배, 접속 GP 3배입니다."
                && Program.EventText(sample with { EndAt = new(2026, 12, 28, 21, 30, 0, kst), ExpTimes = 1, GpTimes = 1, FpTimes = 5 }) == "[성탄 이벤트] 12월 28일 21:30까지 출석 FP 5배입니다.", "events: text");

            // 접속 시간 GP: 겹친 시간만 늘어난다. 끝난 뒤에 나가도 받고, 최소 지급 GP 는 늘리지 않는다
            var t = now.AddDays(-1);
            uint Gp(double from, double to) => Program.SessionTimeGp(t.AddMinutes(from), t.AddMinutes(to), world);
            world.Events = [sample with { StartAt = t, EndAt = t.AddMinutes(60) }, sample with { Id = 2, StartAt = t.AddMinutes(60), EndAt = t.AddMinutes(90), GpTimes = 2 }];
            Assert(Gp(0, 30) == 90 && Gp(-30, 30) == 120 && Gp(30, 120) == 90 + 60 + 30 && Gp(90, 100) == 10 && Gp(-10, 0) == 10 && Gp(0, 0.5) == 1, "events: play time GP only for the time inside the event");
            world.Events = [sample with { StartAt = t, EndAt = t.AddDays(1), GpTimes = 5 }];
            world.Tuning = world.Tuning with { SessionGpPerInterval = 1_000_000, SessionGpIntervalSeconds = 1 };
            Assert(Program.SessionTimeGp(t.AddYears(-50), t.AddDays(1), world) == 2_000_000_000, "events: play time GP limit");
            world.Tuning = world.Tuning with { SessionGpPerInterval = 1, SessionGpIntervalSeconds = 60 };
            world.Events = [];

            // 게임: 이벤트가 없을 때 들어온 사람은 시작할 때, 이벤트 중에 들어온 사람은 첫 지역 화면에서 안내를 받는다
            async Task<(TcpClient, NetworkStream)> Login(string id)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"events: login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"events: avatar {id}");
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

            repo.AwardAttendance(repo.GetAvatars("ann")[0], 0, Program.KstDay(now), world.Tuning); // 출석 안내가 섞이지 않게
            var (c1, a) = await Login("ann");
            using var _1 = c1;
            await EnterAgentAsync(a, cp949, "/WorldMap/MainStreet", "MainStreet");
            Assert(await Got(a) is null or [], "events: nothing to tell without an event");
            Program.TickRewardEvents(world, now);

            Assert((await Make("성탄 이벤트", null, now.AddHours(3), 3, null, 2)).Ok && world.Events is [{ Name: "성탄 이벤트", ExpTimes: 3, GpTimes: 1, FpTimes: 2 }], "events: started now");
            Assert(!(await Make("겹침", now.AddHours(2), now.AddHours(5))).Ok && (await Make("다음", now.AddHours(3), now.AddHours(5))).Ok, "events: may touch but not overlap");
            string text = Program.EventText(world.Events[0]);
            Program.TickRewardEvents(world, DateTimeOffset.UtcNow);
            Program.TickRewardEvents(world, DateTimeOffset.UtcNow);
            Assert(await Got(a) is [var started] && started == text, "events: told once when it starts");

            // 출석 FP 와 경험치
            var before = repo.GetAvatars("bob")[0];
            var (c2, b) = await Login("bob");
            using var _2 = c2;
            var after = repo.GetAvatars("bob")[0];
            Assert(after.Fp == before.Fp + 20 && repo.GetLevel(after.Id) is { Exp: 90 }, "events: attendance FP and exp");
            await EnterAgentAsync(b, cp949, "/WorldMap/MainStreet", "MainStreet");
            Assert(await Got(b) is [var both] && both == "출석 보상으로 20 FP를 받았습니다.\n" + text, "events: told on the first map with the attendance reward");
            var bob = world.Sessions.Values.Single(s => s.AccountId == "bob");
            Program.TickPlayExp(world, bob.ConnectedAt.AddMinutes(1).AddSeconds(1));
            Assert(repo.GetLevel(after.Id) is { Exp: 93 }, "events: play exp");
            Assert(Program.EventExp(world, 40, now.AddHours(2)) == 120 && Program.EventExp(world, 40, now.AddHours(4)) == 80 && Program.EventExp(world, 40, now.AddHours(6)) == 40 && Program.EventExp(world, 2_000_000_000, now.AddHours(2)) == int.MaxValue / 2, "events: exp by time");

            // 끝내기: 진행 중인 것은 지우지 않고 지금 끝낸다. 접속자에게 한 번 알린다
            long first = world.Events[0].Id, next = world.Events[1].Id;
            await Task.Delay(1100); // 저장은 초 단위라 시작한 초가 지나야 한다
            Assert((await Do(new("deleteRewardEvent") { EventId = first })).Message!.Contains("끝냈습니다") && Program.ActiveEvent(world, DateTimeOffset.UtcNow) is null
                && world.Events is [{ Name: "다음" }, { Name: "성탄 이벤트" }] && Program.EventExp(world, 40, DateTimeOffset.UtcNow) == 40, "events: ended early");
            Program.TickRewardEvents(world, DateTimeOffset.UtcNow);
            Program.TickRewardEvents(world, DateTimeOffset.UtcNow);
            Assert(await Got(a) is ["[성탄 이벤트] 이벤트가 끝났습니다."] && await Got(b) is ["[성탄 이벤트] 이벤트가 끝났습니다."], "events: told once when it ends");
            Program.TickRewardEvents(world, now.AddHours(4)); // ToldEvent 는 이벤트마다 따로다
            Assert(world.EventNow?.Id == next, "events: the next one starts by itself");
            Assert((await Do(new("deleteRewardEvent") { EventId = next })).Message!.Contains("지웠습니다") && (await Do(new("deleteRewardEvent") { EventId = first })).Ok && !(await Do(new("deleteRewardEvent") { EventId = first })).Ok && world.Events.Count == 0, "events: deleted");

            // 자리가 차면 끝난 것부터 비운다
            for (int i = 0; i < AdminRewardEvent.MaxCount; i++) Assert(repo.AddRewardEvent(sample with { Name = $"e{i}", StartAt = now.AddDays(i - 1), EndAt = now.AddDays(i - 1).AddHours(1) }, now) is null, "events: fill");
            Assert(repo.AddRewardEvent(sample with { Name = "new", StartAt = now.AddDays(40), EndAt = now.AddDays(41) }, now) is null && repo.ListRewardEvents() is { Count: AdminRewardEvent.MaxCount } full && full.All(e => e.Name != "e0")
                && repo.AddRewardEvent(sample with { StartAt = now.AddDays(50), EndAt = now.AddDays(51) }, now)!.Contains("30개"), "events: room");
        }
        finally
        {
            listener.Stop();
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 48. Reward events: create, overlap, exp, play time GP, attendance FP, start and end notices, end early, delete");
    }
}
