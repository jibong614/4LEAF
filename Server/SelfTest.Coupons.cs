using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 47. 쿠폰: 만들기와 거절, 받기, 한 계정 한 번, 인원, 기한, 한도, 번호 맞히기 막기, 채팅에 새지 않음, 삭제
    private static async Task RunCouponTestAsync(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_coupon_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string id in new[] { "ann", "bob", "cho" }) { repo.CreateAccount(id, "pw", "", Gender.Male, "", ""); repo.CreateAvatar(id, 1, id + "Av"); }
            repo.CreateAvatar("ann", 2, "annTwo");
            var world = new WorldState { Repo = repo };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            Task<AdminResponse> Do(AdminRequest req) => Program.HandleAdminAsync(req, config, repo, world);
            Task<AdminResponse> Make(string code, long? gp = 500, int? fp = null, int? people = null, int? days = null)
                => Do(new("addCoupon") { Text = code, Gp = gp, Fp = fp, MaxUses = people, Days = days });
            async Task<AdminCoupon> Find(string code) => (await Do(new("coupons"))).Coupons!.Single(c => c.Code == code);
            ClientSession Who(string id, int slot = 0) => new() { SessionId = 99, Stream = Stream.Null, AccountId = id, Avatar = repo.GetAvatars(id)[slot] };
            var now = DateTimeOffset.UtcNow;
            string Use(string typed, ClientSession who, DateTimeOffset? at = null) => Program.UseCoupon(who, typed, repo, world, at ?? now);

            foreach (var bad in new[] { await Make("abc"), await Make(new string('A', 21)), await Make("AB CD!"), await Make("쀍쀍쀍\u4E02"), await Make("GOOD", 0, 0), await Make("GOOD", -1), await Make("GOOD", 10_000_001),
                await Make("GOOD", 1, 65536), await Make("GOOD", people: -1), await Make("GOOD", people: 1_000_001), await Make("GOOD", days: 0), await Make("GOOD", days: 366) })
                Assert(!bad.Ok && bad.Message!.Length > 0, "coupon: refused");
            Assert((await Do(new("coupons"))).Coupons is { Count: 0 }, "coupon: refusals add nothing");

            // 만들기: 번호를 고르게 다듬고, 기한은 한국 날짜의 끝까지다
            Assert((await Make(" xmas-2026 ", 500, 20, 2, 7)).Ok && !(await Make("XMAS2026")).Ok, "coupon: created once");
            var xmas = await Find("XMAS2026");
            var last = xmas.ExpiresAt!.Value.ToOffset(TimeSpan.FromHours(9)).AddSeconds(-1);
            Assert(xmas is { Gp: 500, Fp: 20, MaxUses: 2, Used: 0 } && Program.KstDay(last) == Program.KstDay(now.AddDays(7)) && last.Hour == 23, "coupon: open to the end of the last day");

            // 받기: 대소문자와 빈칸을 가리지 않는다. 다른 아바타로도 한 계정은 한 번이다
            var ann = Who("ann");
            var (gp, fp) = (ann.Avatar!.Gp, ann.Avatar.Fp);
            Assert(Use(" Xmas 2026", ann) == "쿠폰 선물로 500 GP와 20 FP를 받았습니다." && ann.Avatar.Gp == gp + 500 && ann.Avatar.Fp == fp + 20 && repo.GetAvatars("ann")[0].Gp == gp + 500, "coupon: paid");
            Assert(Use("xmas2026", ann).StartsWith("이미 받은") && Use("xmas2026", Who("ann", 1)).StartsWith("이미 받은") && (await Find("XMAS2026")).Used == 1, "coupon: once per account");
            Assert(repo.GetPointLog(ann.Avatar.Id, null, "reward", 1, r => Program.PointReasonText(r, world.Catalog))!.Entries[0] is { Text: "쿠폰 XMAS2026", Gp: 500, Fp: 20 }, "coupon: point log");
            Assert(repo.TodayGpIncreases(now.AddHours(-1), 1, activityOnly: true).All(x => x.Account != "ann"), "coupon: not counted as play income");

            // 인원: 계정을 지워도 자리가 다시 나지 않는다
            Assert(Use("xmas2026", Who("bob")).StartsWith("쿠폰 선물로") && Use("xmas2026", Who("cho")).StartsWith("준비한 수량"), "coupon: number of people");
            db.Execute("DELETE FROM accounts WHERE id = 'bob';");
            Assert((await Find("XMAS2026")) is { Used: 2 } full && full.State(now) == CouponState.UsedUp && Use("xmas2026", Who("cho")).StartsWith("준비한 수량"), "coupon: deleting an account frees nothing");

            // 기한과 한도
            Assert((await Make("하루쿠폰", 0, 5, null, 1)).Ok, "coupon: Korean code, FP only");
            var end = (await Find("하루쿠폰")).ExpiresAt!.Value;
            Assert(Use("하루쿠폰", Who("cho"), end).StartsWith("기한이 지난") && Use("하루쿠폰", Who("cho"), end.AddSeconds(-1)) == "쿠폰 선물로 5 FP를 받았습니다.", "coupon: last second");
            Assert((await Make("BIGGIFT", 1000, 10)).Ok, "coupon: no limits");
            db.Execute("UPDATE avatars SET gp = 2000000000, fp = 65535 WHERE account_id = 'cho';");
            Assert(Use("biggift", Who("cho")).StartsWith("GP와 FP가 한도") && (await Find("BIGGIFT")).Used == 0, "coupon: a full avatar does not use it up");
            db.Execute("UPDATE avatars SET gp = 1999999900 WHERE account_id = 'cho';");
            Assert(Use("biggift", Who("cho")) == "쿠폰 선물로 100 GP를 받았습니다." && (await Find("BIGGIFT")).Used == 1, "coupon: pays up to the limit");

            // 없는 번호를 다섯 번 넣으면 맞는 번호도 잠시 받지 않는다. 다른 계정은 그대로다
            Assert(Use(" - ", ann).StartsWith("쿠폰 번호를 함께"), "coupon: no code");
            for (int i = 0; i < Program.MaxWrongCoupons; i++) Assert(Use($"WRONG{i}", ann).StartsWith("없는 쿠폰"), "coupon: wrong code");
            Assert(Use("biggift", ann).Contains("10분 뒤") && Use("nothing", Who("cho")).StartsWith("없는 쿠폰"), "coupon: guessing is stopped per account");
            Assert(Use("biggift", ann, now.AddMinutes(11)).StartsWith("쿠폰 선물로"), "coupon: open again after ten minutes");

            // 게임: 채팅 칸에 쳐도 다른 사람에게 가지 않는다. 띄어쓰지 않아도 명령이다
            async Task<(TcpClient, NetworkStream)> Login(string id)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"coupon: login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"coupon: avatar {id}");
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

            db.Execute("DELETE FROM coupon_uses;");
            var (c1, a) = await Login("ann");
            using var _1 = c1;
            await EnterAgentAsync(a, cp949, "/WorldMap/MainStreet", "MainStreet");
            await Got(a);
            foreach (var (typed, answer) in new[] { ("/쿠폰 biggift", "쿠폰 선물로 1,000 GP와 10 FP를 받았습니다."), ("/쿠폰BIGGIFT", "이미 받은 쿠폰입니다. 한 계정에 한 번만 받을 수 있습니다."), ("/쿠폰", "쿠폰 번호를 함께 입력해 주세요. 예: /쿠폰 ABCD1234") })
            {
                await SendFrameAsync(a, 10, [0, 0, 0, 0, .. cp949.GetBytes(typed + "\0")]);
                var (ch, d) = await RecvFrameAsync(a);
                Assert(ch == 1 && U32At(d, 4) == 3 && NoticeBody(d, cp949) == answer, $"coupon: {typed} in the chat box");
            }

            // 지우면 같은 번호를 새로 만들 수 있다
            Assert((await Do(new("deleteCoupon") { Text = "biggift" })).Ok && !(await Do(new("deleteCoupon") { Text = "biggift" })).Ok && Use("biggift", Who("cho")).StartsWith("없는 쿠폰") && (await Make("BIGGIFT")).Ok, "coupon: deleted");
        }
        finally
        {
            listener.Stop();
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 47. Coupons: create, use, once per account, people, last day, limits, guessing, chat, delete");
    }
}
