using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 53. 오늘의 임무: 날마다 뽑기, 진행과 보상, 모두 마친 보너스, 계정당 한 번, GP 상한, 날짜 바뀜, 접속 시간·주사위·상점·여러 곳, 안내 창과 /임무
    private static async Task RunMissionTestAsync(Encoding cp949, ItemCatalog catalog)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_mission_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        TcpClient? client = null;
        try
        {
            // 안내 창: 셋째 줄부터의 긴 줄에 맞춰 첫 줄을 채운다
            Assert(Program.WidenNotice("가\n나\n가나다라") == "가" + new string(' ', 11) + "\n나\n가나다라" && Program.WidenNotice("가\n가나다라") == "가\n가나다라" && Program.WidenNotice("가나다라\n나\n다") == "가나다라\n나\n다", "notice: wide enough for later lines");

            // 뽑기: 같은 날은 같고, 고루 나오며, 0 으로 둔 임무는 나오지 않는다
            var tuning = ServerTuning.Defaults with { StreakGp = 0, StreakFp = 0 };
            var first = new DateTimeOffset(2026, 12, 25, 3, 0, 0, TimeSpan.Zero);
            var days = Enumerable.Range(0, 400).Select(i => Program.MissionsOf(Program.KstDay(first.AddDays(i)), tuning)).ToList();
            Assert(days.All(d => d.Count == 3 && d.Select(m => m.Kind).Distinct().Count() == 3) && days[0].SequenceEqual(Program.MissionsOf("2026-12-25", tuning)), "missions: three a day, always the same");
            var often = days.SelectMany(d => d).GroupBy(m => m.Kind).ToDictionary(g => g.Key, g => g.Count());
            Assert(often.Count == 5 && !often.ContainsKey(MissionKind.DicePeople) && often.Values.All(n => n is > 190 and < 290), $"missions: evenly drawn ({string.Join(",", often)})");
            Assert(Enumerable.Range(1, 399).Count(i => days[i].SequenceEqual(days[i - 1])) < 80, "missions: change from day to day");
            Assert(Program.MissionsOf("2026-12-25", tuning with { MissionCount = 0 }).Count == 0 && Program.MissionsOf("2026-12-25", tuning with { MissionCount = 6 }).Count == 5, "missions: none, all");

            var repo = new GameRepository(db, path + ".key");
            repo.CreateAccount("bori", "pw", "", Gender.Male, "", "");
            repo.CreateAvatar("bori", 1, "보리"); repo.CreateAvatar("bori", 2, "둘째");
            AvatarRecord Av(int i = 0) => repo.GetAvatars("bori")[i];
            var today = new List<Mission> { new(MissionKind.Play, 30), new(MissionKind.Visit, 2) };
            const string Day = "2026-12-25", Next = "2026-12-26";
            uint gp = Av().Gp;

            // 진행, 완료, 보너스
            Assert(repo.StepMission(Av(), Day, today[0], today, 29, null, tuning) is null && repo.MissionProgress("BORI", Day)[MissionKind.Play] == (29, false) && Av().Gp == gp, "missions: under way");
            Assert(repo.StepMission(Av(), Day, today[0], today, 5, null, tuning) is { Gp: 200, AllDone: false, BonusGp: 0 } one && one.TotalGp == gp + 200 && Av().Gp == gp + 200, "missions: done, paid");
            Assert(repo.StepMission(Av(1), Day, today[0], today, 30, null, tuning) is null, "missions: once per account");
            Assert(repo.StepMission(Av(1), Day, today[1], today, 1, "Office", tuning) is null && repo.StepMission(Av(1), Day, today[1], today, 1, "office", tuning) is null && repo.MissionProgress("bori", Day)[MissionKind.Visit].Amount == 1, "missions: the same place counts once");
            uint second = Av(1).Gp;
            Assert(repo.StepMission(Av(1), Day, today[1], today, 1, "CardShop", tuning) is { Gp: 200, AllDone: true, BonusGp: 300 } && Av(1).Gp == second + 500 && Av().Gp == gp + 200, "missions: all done, the bonus goes to the avatar that finished");
            Assert(string.Join('|', repo.GetPointLog(Av(1).Id, null, null, 10, r => Program.PointReasonText(r, catalog))!.Entries.Take(2)) is var log && log.Contains("오늘의 임무: 모두 마침") && log.Contains("오늘의 임무: 서로 다른 곳 2곳 가기"), $"missions: GP log ({log})");
            // 이미 모두 마친 뒤 설정이 바뀌어 임무가 늘어도 보너스는 하루 한 번
            var more = new List<Mission>(today) { new(MissionKind.Buy, 1) };
            Assert(repo.StepMission(Av(), Day, more[2], more, 1, null, tuning) is { AllDone: false, BonusGp: 0 }, "missions: one bonus a day");
            Assert(repo.StepMission(Av(), Next, today[0], today, 30, null, tuning) is { Gp: 200 } && repo.MissionProgress("bori", Day).Count == 0, "missions: a new day starts over");
            repo.AwardPoints(Av(), (int)(2_000_000_000 - Av().Gp - 50), 0, "Test");
            Assert(repo.StepMission(Av(), Next, today[1], today, 2, null, tuning) is { Gp: 50, BonusGp: 0, AllDone: true }, "missions: GP limit");

            // ── 접속해서 ── 여섯 가지를 모두 켠다
            repo.CreateAccount("sol", "pw", "", Gender.Male, "", "");
            repo.CreateAvatar("sol", 1, "솔");
            tuning = tuning with { MissionCount = 6, MissionDicePeople = 1, MissionDiceGames = 2, MissionVisits = 3, ExpPerMinute = 0, ExpPerLevel = 100_000 };
            var world = new WorldState { Repo = repo, Catalog = catalog, AttendanceFp = 10, Tuning = tuning };
            client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            var accepted = await listener.AcceptTcpClientAsync();
            _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
            var s = client.GetStream();
            await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, 3, .. cp949.GetBytes("sol"), .. Pass16(cp949, "pw")]);
            Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, "missions: login");
            await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
            Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, "missions: avatar");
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
            async Task<string> Ask()
            {
                await SendFrameAsync(s, 10, [.. Req(0), .. cp949.GetBytes("/임무\0")]);
                return (await Notice()).Body;
            }
            var me = world.Sessions.Values.Single(x => x.AccountId == "sol");
            await Go("/WorldMap");
            Assert(await Notice() is ("출석 보상", var hello) && hello.EndsWith("/임무 나 /도움말 을 입력해 보세요."), "missions: mentioned with the attendance notice");
            await Go("/WorldMap/MainStreet");
            Assert(await Ask() is var text && text.Contains("\n30분 접속하기 : 0/30\n주사위의 잔영 2판 하기 : 0/2\n주사위의 잔영 1번 이기기 : 0/1\n사람과 주사위 1판 하기 : 0/1\n상점에서 1개 사기 : 0/1\n서로 다른 곳 3곳 가기 : 1/3\n하나 마칠 때마다 200 GP, 경험치 50\n모두 마치면 300 GP를"), $"missions: /임무 ({text})");

            // 상점에서 산다. 받은 GP 가 상점 화면에도 보이고 바로 알린다
            await Go("/WorldMap/MainStreet/CardShop");
            uint had = me.Avatar!.Gp;
            uint card = catalog.AllCards.First(c => ShopRules.ShopSells(ShopKind.Card, catalog, null, c)).Key;
            await SendFrameAsync(s, 10, [.. Req(3), .. BitConverter.GetBytes(card)]);
            uint shown = 0;
            while (await RecvFrameAsync(s) is var (ch, d)) if (ch == 10 && U32At(d, 0) == 10) { shown = U32At(d, 4); had -= U32At(d, 12); break; }
            Assert(shown == had + 200 && me.Avatar.Gp == shown && await Notice() is ("오늘의 임무", "임무 완료: 상점에서 1개 사기 (200 GP, 경험치 50)"), $"missions: a purchase ({shown}, {had})");

            // 세 번째로 간 곳과 접속 시간은 다음 지역 화면에서 알린다
            await Go("/WorldMap/MainStreet/DressShop");
            Program.TickPlayExp(world, me.ConnectedAt.AddMinutes(12)); Program.TickPlayExp(world, me.ConnectedAt.AddMinutes(12)); // 같은 분은 두 번 세지 않는다
            Assert(repo.MissionProgress("sol", Program.KstDay(me.ConnectedAt.AddMinutes(12))).GetValueOrDefault(MissionKind.Play).Amount == 12, "missions: minutes");
            await Go("/WorldMap/MainStreet");
            Assert(await Notice() is ("오늘의 임무", "임무 완료: 서로 다른 곳 3곳 가기 (200 GP, 경험치 50)"), "missions: places");

            // 주사위: 도중에 나간 판은 세지 않는다
            var step = typeof(Program).GetMethod("StepDiceMissions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            void Played(DiceOutcome outcome, bool people) => step.Invoke(null, [me, new DiceResult(me, outcome, people), world]);
            Played(DiceOutcome.Leave, true);
            Assert(!repo.MissionProgress("sol", Program.KstDay(DateTimeOffset.UtcNow)).ContainsKey(MissionKind.Dice), "missions: a game left early does not count");
            Played(DiceOutcome.Loss, false); Played(DiceOutcome.Win, true);
            Assert(me.UnseenMissions.Count == 3 && me.UnseenMissions.First().Contains("2판 하기"), "missions: dice");
            uint beforeLast = me.Avatar.Gp;
            Assert(Program.StepMission(me, world, MissionKind.Play, DateTimeOffset.UtcNow, 30) && me.UnseenMissions.Count == 5 && me.UnseenMissions.Last() == "오늘의 임무를 모두 마쳤습니다. 300 GP를 더 받았습니다." && me.Avatar.Gp >= beforeLast + 500, "missions: all six");
            Assert((await Ask()).Split("[완료]").Length == 7, "missions: all shown as done");
            repo.DeleteAccount("sol");
            Assert(db.Query("SELECT 1 AS x FROM mission_progress WHERE account_id = 'sol';").Count == 0, "missions: go with the account");
        }
        finally
        {
            client?.Dispose();
            listener.Stop();
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 53. Missions: daily draw, progress and rewards once per account, bonus, GP limit, purchases, places, minutes, dice, /임무");
    }
}
