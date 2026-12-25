using System.Net;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 49. 조치 기록: 명령마다 남는 글, 실패와 조회는 남기지 않음, 설정의 달라진 값, 비밀번호·신고 내용 제외, 분류, 암호화, 1년 뒤 삭제
    private static async Task RunActionLogTestAsync(ItemCatalog catalog)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_action_{Guid.NewGuid():N}.db");
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string id in new[] { "ann", "bob" }) { repo.CreateAccount(id, "pw", "", Gender.Male, "", ""); repo.CreateAvatar(id, 1, id + "Av"); }
            var world = new WorldState { Repo = repo, Catalog = catalog };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            Task<AdminResponse> Do(AdminRequest req) => Program.HandleAdminAsync(req, config, repo, world);
            async Task<List<AdminAction>> Log(string? group = null) => (await Do(new("actions") { Kind = group })).Actions!;
            async Task<string> Text(AdminRequest req)
            {
                int before = (await Log()).Count;
                var res = await Do(req);
                Assert(res.Ok, $"actions: {req.Cmd}: {res.Message}");
                var log = await Log();
                Assert(log.Count == before + 1 && log[0].Cmd == req.Cmd && Math.Abs((DateTimeOffset.UtcNow - log[0].Time).TotalMinutes) < 1, $"actions: {req.Cmd} is kept");
                return $"{log[0].Label}|{log[0].Account}|{log[0].Text}";
            }
            var av = repo.GetAvatars("ann")[0];

            // 조회, 미리보기, 실패, 바뀐 것이 없는 저장은 남기지 않는다
            foreach (var req in new AdminRequest[] { new("ping"), new("accounts"), new("coupons"), new("monitor"), new("giveAll") { Kind = "all", Preview = true }, new("suspend") { Account = "nobody" },
                new("setAvatar") { AvatarId = av.Id, Gp = av.Gp, Fp = av.Fp, Level = av.Level }, new("applySettings") { Settings = new() } })
                await Do(req);
            var settled = await Log();
            Assert(settled.Count <= 1 && settled.All(a => a.Cmd == "applySettings"), "actions: nothing kept for looking, refusals and saving the same values"); // 첫 적용은 기본값과 다를 수 있다
            await Do(new("applySettings") { Settings = new() });
            Assert((await Log()).Count == settled.Count, "actions: same settings");

            Assert(await Text(new("setAvatar") { AvatarId = av.Id, Gp = av.Gp + 1500, Fp = av.Fp, Level = 3 }) == $"아바타 수정|ann|annAv: 레벨 {av.Level} → 3, GP {av.Gp:N0} → {av.Gp + 1500:N0}", "actions: avatar values");
            Assert((await Text(new("setPassword") { Account = "ann", Password = "s3cretWord" })) is var pw && pw.StartsWith("비밀번호 변경|ann|") && !pw.Contains("s3cret"), "actions: no password");
            Assert((await Text(new("suspend") { Account = "bob", Days = 3, Text = "광고\r\n도배" })) is var sus && sus.StartsWith("이용 정지|bob|") && sus.Contains("까지") && sus.Contains("사유: 광고"), "actions: suspension with the reason");
            Assert((await Text(new("unsuspend") { Account = "bob" })).StartsWith("정지 해제|bob|") && (await Text(new("mute") { Account = "bob", Minutes = 60 })).StartsWith("대화 금지|bob|") && (await Text(new("unmute") { Account = "bob" })).StartsWith("금지 해제|bob|"), "actions: mute");
            Assert(await Text(new("addCoupon") { Text = "xmas-2026", Gp = 500, Fp = 20, MaxUses = 10, Days = 7 }) == "쿠폰 만들기||쿠폰 XMAS2026: 500 GP와 20 FP, 10명까지, 7일 뒤까지"
                && (await Text(new("deleteCoupon") { Text = "XMAS2026" })).Contains("XMAS2026"), "actions: coupon");
            Assert((await Text(new("giveAll") { Kind = "all", Gp = 100, Fp = 0, Text = "점검 보상" })).EndsWith("100 GP를 지급했습니다. 안내 글: 점검 보상"), "actions: gift");
            Assert((await Text(new("addRewardEvent") { Text = "새해", EndAt = DateTimeOffset.UtcNow.AddDays(2), ExpTimes = 2 })) is var ev && ev.StartsWith("이벤트 정하기||새해: ") && ev.EndsWith("경험치 2배")
                && (await Text(new("deleteRewardEvent") { EventId = world.Events[0].Id })).EndsWith("이름: 새해"), "actions: event");
            Assert((await Text(new("planNotice") { At = DateTimeOffset.UtcNow.AddHours(1), Text = "곧\n시작" })).EndsWith("내용: 곧\n시작")
                && (await Text(new("deleteNotice") { NoticeId = repo.ListNotices()[0].Id })).EndsWith("내용: 곧\n시작") && (await Log())[0].Line.EndsWith("곧 시작"), "actions: planned notice");
            Assert(repo.AddReport("ann", "annAv", "bob", "bobAv", "MainStreet", "비밀 이야기", DateTimeOffset.UtcNow)
                && (await Text(new("closeReport") { ReportId = repo.ListReports()[0].Id })) is var rep && rep.StartsWith("신고 처리|bob|") && rep.EndsWith("대상: bobAv") && !rep.Contains("비밀"), "actions: report without its text");

            // 설정은 달라진 것만. 긴 글은 이름만
            Assert(await Text(new("applySettings") { Settings = new() { AttendanceFp = 30, News = "새 소식\r\n본문", BlockedWords = ["나쁜말"] } }) is var set && set.StartsWith("설정 변경||바꾼 설정: ")
                && set.Contains("일일 출석 FP 10 → 30") && set.Contains("금칙어 수 0 → 1") && set.Contains("금칙어 목록") && set.Contains("로그인 창 News") && !set.Contains("새 소식") && !set.Contains("나쁜말") && !set.Contains("시작 GP"), "actions: changed settings");
            Assert(await Text(new("applySettings") { Settings = new() { AttendanceFp = 30, News = "새 소식\r\n본문", BlockedWords = ["나쁜말"], Tuning = ServerTuning.Defaults with { ExpPerMinute = 2, SessionGpPerInterval = 5 } } })
                == "설정 변경||바꾼 설정: 접속 시간 GP 간격당 GP 1 → 5, 접속 1분당 경험치 1 → 2", "actions: changed numbers");

            Assert((await Text(new("deleteAccount") { Account = "bob" })).StartsWith("계정 삭제|bob|") && (await Log()).Count(a => a.Account == "bob") == 6, "actions: kept after the account is gone");
            Assert(await Text(new("stop")) == "서버 중지||서버를 중지했습니다.", "actions: stop");

            // 분류와 이름
            var all = await Log();
            var groups = new List<AdminAction>();
            foreach (var (group, _) in AdminAction.Groups) { var some = await Log(group); Assert(some.Count > 0 && some.All(a => AdminAction.Kinds.Single(k => k.Cmd == a.Cmd).Group == group), $"actions: group {group}"); groups.AddRange(some); }
            Assert(groups.Count == all.Count && all.Zip(all.Skip(1)).All(p => p.First.Id > p.Second.Id) && AdminAction.Kinds.All(k => AdminAction.Groups.Any(g => g.Group == k.Group)), "actions: every action has a group, newest first");
            Assert(db.Query("SELECT body FROM operator_actions;").All(r => r["body"] is byte[] raw && raw.AsSpan().IndexOf(Encoding.UTF8.GetBytes("광고")) < 0), "actions: text is encrypted");

            // 1년이 지난 기록은 다음 조치 때 없어진다
            db.Execute("UPDATE operator_actions SET created_at = ? WHERE id = ?;", DateTimeOffset.UtcNow.AddDays(-366).ToUnixTimeSeconds(), all[^1].Id);
            repo.AddAction(DateTimeOffset.UtcNow, "backup", "", "시험");
            Assert((await Log()) is var kept && kept.Count == all.Count && kept.All(a => a.Id != all[^1].Id), "actions: removed after a year");
        }
        finally
        {
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 49. Operator actions: kept per command, refusals and views left out, changed settings, no passwords or report text, groups, encrypted, one year");
    }
}
