using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 58. 도전 과제: 처음 목록과 예전 기록, 쌓은 양, 계정당 한 번, 한도, 고치기·쉬기·지우기와 거절, 안내 창, /도전, 상점, 계정 삭제
    private static async Task RunAchievementTestAsync(Encoding cp949, ItemCatalog catalog)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_achievement_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var db = new SqliteDb(path);
        TcpClient? client = null;
        try
        {
            var repo = new GameRepository(db, path + ".key");
            var first = repo.ListAchievements();
            Assert(first.Count == GameRepository.FirstAchievements.Length && first.All(a => a.On && a.Done == 0) && first.Select(a => (a.Kind, a.Target)).Distinct().Count() == first.Count
                && first.All(a => a.Name.Length <= AdminAchievement.MaxName && a.Target <= a.MaxTarget), "achievements: the first list");
            Assert(Enum.GetValues<AchievementKind>().All(k => AdminAchievement.Kinds.Count(x => x.Kind == k) == 1 && first.Exists(a => a.Kind == k)), "achievements: every kind has a name");

            // 이 기능이 없던 DB: 출석과 구매를 포인트 기록에서 옮긴다. 두 아바타가 같은 날 받은 것은 하루다. 지운 목록은 되살아나지 않는다
            foreach (string id in new[] { "ann", "sol" }) { repo.CreateAccount(id, "pw", "", Gender.Male, "", ""); repo.CreateAvatar(id, 1, id + "Av"); }
            repo.CreateAvatar("ann", 2, "annTwo");
            AvatarRecord Ann(int i = 0) => repo.GetAvatars("ann")[i];
            foreach (string day in new[] { "2026-12-01", "2026-12-02", "2026-12-05" }) repo.AwardPoints(Ann(), 0, 1, "Attendance " + day);
            repo.AwardPoints(Ann(1), 0, 1, "Attendance 2026-12-05");
            repo.AwardPoints(Ann(1), -10, 0, "Buy 모자 (Dress)");
            db.Exec("DELETE FROM meta WHERE name = 'achievements'; DELETE FROM achievements;");
            db.Dispose(); db = new SqliteDb(path); repo = new GameRepository(db, path + ".key");
            long Has(string account, AchievementKind kind, long seconds = 0) => repo.AchievementProgress(account, seconds).First(p => p.Goal.Kind == kind).Amount;
            Assert(repo.ListAchievements().Count == first.Count && Has("ann", AchievementKind.Attend) == 3 && Has("ann", AchievementKind.Buy) == 1 && Has("sol", AchievementKind.Attend) == 0, "achievements: old records are counted");
            db.Exec("DELETE FROM achievements;");
            db.Dispose(); db = new SqliteDb(path); repo = new GameRepository(db, path + ".key");
            Assert(repo.ListAchievements().Count == 0 && Has2Days(), "achievements: a deleted list stays deleted");
            bool Has2Days() => Convert.ToInt32(db.Query("SELECT attendance_days AS n FROM accounts WHERE id = 'ann';")[0]["n"]) == 3;

            // 쌓은 양: 계정의 모든 아바타를 더한다. 도중에 나간 판은 판수에 넣지 않는다. 레벨은 가장 높은 아바타
            var world = new WorldState { Repo = repo, Catalog = catalog, AchievementsOn = true };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            Task<AdminResponse> Do(string cmd, AdminAchievement? a = null) => Program.HandleAdminAsync(new(cmd) { Achievement = a }, config, repo, world);
            Task<AdminResponse> Add(AchievementKind kind, int target, string name, long gp = 100, int fp = 0) => Do("saveAchievement", new(0, kind, target, name, gp, fp));
            AdminAchievement Find(string name) => repo.ListAchievements().Single(a => a.Name == name);
            foreach (var (kind, _, _) in AdminAchievement.Kinds) Assert((await Add(kind, 200, kind.ToString())).Ok, "achievements: added");
            var now = DateTimeOffset.UtcNow;
            var ann = new ClientSession { SessionId = 98, Stream = Stream.Null, AccountId = "ann", Avatar = Ann(), ConnectedAt = now };
            var two = new ClientSession { SessionId = 99, Stream = Stream.Null, AccountId = "ann", Avatar = Ann(1) };
            repo.AddDiceResults([new(ann, DiceOutcome.Win, true), new(two, DiceOutcome.Win, false), new(two, DiceOutcome.Loss, false), new(ann, DiceOutcome.Leave, true)], now);
            repo.AddDiceResults([new(ann, DiceOutcome.Win, false)], now.AddDays(-40));
            db.Execute("UPDATE avatars SET level = 7 WHERE name = 'annTwo';");
            db.Execute("UPDATE accounts SET total_seconds = 7000 WHERE id = 'ann';");
            repo.AwardAttendance(Ann(), 0, "2026-12-06", ServerTuning.Defaults); repo.AwardAttendance(Ann(), 0, "2026-12-06", ServerTuning.Defaults);
            Assert(Has("ANN", AchievementKind.DiceWin) == 3 && Has("ann", AchievementKind.DicePeopleWin) == 1 && Has("ann", AchievementKind.DiceGame) == 4 && Has("ann", AchievementKind.Attend) == 4
                && Has("ann", AchievementKind.Level) == 7 && Has("ann", AchievementKind.PlayHours) == 1 && Has("ann", AchievementKind.PlayHours, 200) == 2, "achievements: amounts");

            // 이루면 지금 아바타가 한 번 받는다
            Assert(!Program.CheckAchievements(ann, world, now), "achievements: nothing reached yet");
            Assert((await Add(AchievementKind.DiceWin, 3, "세 번 이기기", 700, 5)).Ok && (await Add(AchievementKind.DiceWin, 10, "주사위 10승")).Ok, "achievements: added while running");
            var (gp, fp) = (Ann().Gp, Ann().Fp);
            Assert(Program.CheckAchievements(ann, world, now) && ann.Avatar!.Gp == gp + 700 && Ann().Gp == gp + 700 && Ann().Fp == fp + 5, "achievements: paid");
            Assert(string.Join('|', ann.UnseenAchievements) == "도전 과제 달성: 세 번 이기기 (700 GP와 5 FP)|다음: 주사위 10승 (주사위 이기기 3/10번). /도전 을 입력하면 모두 봅니다.", $"achievements: told ({string.Join('|', ann.UnseenAchievements)})");
            Assert(!Program.CheckAchievements(ann, world, now) && !Program.CheckAchievements(two, world, now) && Find("세 번 이기기").Done == 1, "achievements: once per account");
            Assert(repo.GetPointLog(Ann().Id, null, "reward", 1, r => Program.PointReasonText(r, catalog))!.Entries[0] is { Text: "도전 과제: 세 번 이기기", Gp: 700, Fp: 5 }, "achievements: point log");

            // 고쳐도 받은 사람은 다시 받지 않는다. 쉬면 보이지도 주지도 않는다
            Assert((await Do("saveAchievement", Find("세 번 이기기") with { Target = 2, Gp = 900, Name = " 두 번 이기기 " })).Ok && !Program.CheckAchievements(ann, world, now) && Find("두 번 이기기") is { Gp: 900, Done: 1 }, "achievements: edited");
            Assert((await Do("saveAchievement", Find("Level") with { Target = 7, On = false })).Ok && !Program.CheckAchievements(ann, world, now) && repo.AchievementProgress("ann", 0).All(p => p.Goal.Kind != AchievementKind.Level), "achievements: resting");
            Assert((await Do("saveAchievement", Find("Level") with { On = true })).Ok && Program.CheckAchievements(ann, world, now) && ann.UnseenAchievements.Last() == "/도전 을 입력하면 모두 봅니다.", "achievements: back on, none after it");

            // 한꺼번에 많이 이루면 한 줄로 묶고, 한도를 넘는 만큼은 주지 않는다
            ann.UnseenAchievements.Clear();
            db.Execute("UPDATE avatars SET gp = 1999999850 WHERE name = 'annAv';");
            foreach (var kind in new[] { AchievementKind.DiceGame, AchievementKind.Attend, AchievementKind.Buy }) Assert((await Add(kind, 1, "", 100)).Ok, "achievements: no name");
            Assert(Find("상점에서 사기 1개").Target == 1 && Program.CheckAchievements(ann, world, now) && string.Join('|', ann.UnseenAchievements) == "그동안의 기록으로 도전 과제 3개를 이뤘습니다. 모두 150 GP를 받았습니다.|/도전 을 입력하면 모두 봅니다."
                && Ann().Gp == 2_000_000_000, $"achievements: many at once ({string.Join('|', ann.UnseenAchievements)})");

            // 거절
            int count = repo.ListAchievements().Count;
            foreach (var bad in new[] { await Do("saveAchievement"), await Add((AchievementKind)99, 1, "가"), await Add(AchievementKind.Buy, 0, "가"), await Add(AchievementKind.Buy, 100_001, "가"), await Add(AchievementKind.Level, 256, "가"),
                await Add(AchievementKind.Buy, 2, new string('가', 21)), await Add(AchievementKind.Buy, 2, "가\n나"), await Add(AchievementKind.Buy, 2, "\u4E02"), await Add(AchievementKind.Buy, 2, "가", -1), await Add(AchievementKind.Buy, 2, "가", 10_000_001),
                await Add(AchievementKind.Buy, 2, "가", 0, 65536), await Add(AchievementKind.Buy, 1, "가"), await Do("saveAchievement", Find("Buy") with { Kind = AchievementKind.Attend, Target = 77 }), await Do("saveAchievement", Find("Buy") with { Id = 9999, Target = 77 }) })
                Assert(!bad.Ok && bad.Message!.Length > 0, "achievements: refused");
            Assert(repo.ListAchievements().Count == count, "achievements: refusals add nothing");

            // /도전: 종류마다 다음 것 하나. 이룬 것은 따로 본다
            string All(string text = "/도전") => Program.AchievementText(text, ann, world, now)!;
            Assert(All() is var list && list.StartsWith("도전 과제 12개 가운데 5개를 이뤘습니다.\n주사위 10승 (주사위 이기기 3/10번) : 100 GP\n") && list.Split('\n').Length == 1 + 6 + 1 && list.EndsWith("/도전 완료 를 입력하면 이룬 것을 봅니다."), $"achievements: /도전 ({All()})");
            Assert(All("/도전 완료") == "이룬 도전 과제 5개\n두 번 이기기, 주사위 하기 1판, 출석 1일\nLevel, 상점에서 사기 1개" && Program.AchievementText("/도전장", ann, world, now) is null && All(" /도전과제 ") == All(), $"achievements: done ones ({All("/도전 완료")})");
            Assert(Program.NearestAchievement(repo.AchievementProgress("ann", 0)) == "주사위 10승 (주사위 이기기 3/10번)", "achievements: the nearest");

            // ── 접속해서 ── 출석 안내에 다음 도전 과제 한 줄, 상점에서 사면 바로 안내, 받은 GP 가 상점 화면에도 보인다
            world.AttendanceFp = 10;
            client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            var accepted = await listener.AcceptTcpClientAsync();
            _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
            var s = client.GetStream();
            await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, 3, .. cp949.GetBytes("sol"), .. Pass16(cp949, "pw")]);
            Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, "achievements: login");
            await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
            Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, "achievements: avatar");
            async Task<(string Title, string Body)> Notice()
            {
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 1 && U32At(d, 4) == 3) return (ReadCString(d, 9, d[8], cp949), NoticeBody(d, cp949));
                }
            }
            async Task Go(string where)
            {
                await SendFrameAsync(s, 2, [0, 0, 0, 0, 0, 0, 0, 0, .. cp949.GetBytes(where + "\0")]);
                while (await RecvFrameAsync(s) is var (ch, _) && ch != 2) { }
                await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]);
            }
            Assert((await Do("deleteAchievement", Find("출석 1일"))).Ok && !(await Do("deleteAchievement", new(9999, default, 1, "", 0, 0))).Ok, "achievements: deleted");
            await Go("/WorldMap");
            Assert(await Notice() is ("출석 보상", var hello) && hello.EndsWith("\n다음 도전 과제: Level (레벨 1/7). /도전 을 입력하면 모두 봅니다."), "achievements: mentioned with the attendance notice");
            await Go("/WorldMap/MainStreet/CardShop");
            var me = world.Sessions.Values.Single(x => x.AccountId == "sol");
            uint had = me.Avatar!.Gp, shown = 0;
            uint card = catalog.AllCards.First(c => ShopRules.ShopSells(ShopKind.Card, catalog, null, c)).Key;
            await SendFrameAsync(s, 10, [.. Req(3), .. BitConverter.GetBytes(card)]);
            while (await RecvFrameAsync(s) is var (ch, d)) if (ch == 10 && U32At(d, 0) == 10) { shown = U32At(d, 4); had -= U32At(d, 12); break; }
            Assert(shown == had + 100 && await Notice() is ("도전 과제", var told) && told.StartsWith("도전 과제 달성: 상점에서 사기 1개 (100 GP)\n다음: Buy (상점에서 사기 1/200개)."), $"achievements: a purchase ({shown}, {had})");
            await Go("/WorldMap/MainStreet");
            await SendFrameAsync(s, 10, [.. Req(0), .. cp949.GetBytes("/도전\0")]);
            Assert(await Notice() is ("도전 과제", var answer) && answer.StartsWith("도전 과제 11개 가운데 1개를"), "achievements: the chat command");

            await SendFrameAsync(s, 10, [.. Req(0), .. cp949.GetBytes("/임무\0")]);
            Assert(await Notice() is ("오늘의 임무", var missions) && missions.EndsWith("\n/도전 을 입력하면 도전 과제를 봅니다."), "achievements: mentioned by /임무");

            repo.DeleteAccount("ann");
            Assert(Find("두 번 이기기").Done == 0, "achievements: go with the account");
            world.AchievementsOn = false;
            Assert(!Program.CheckAchievements(me, world, now) && Program.AchievementText("/도전", me, world, now) == "지금은 도전 과제가 없습니다.", "achievements: off");
        }
        finally
        {
            client?.Dispose();
            listener.Stop();
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 58. Achievements: first list, old records, amounts, once per account, limits, edit, rest, delete, notices, /도전, purchases");
    }
}
