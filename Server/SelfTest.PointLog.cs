using System.Net;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 33. GP·FP 기록: 이유 문장, 잔액, 종류별 보기, 이어 보기, 운영자의 레벨·가방 변경
    private static async Task RunPointLogTestAsync(ItemCatalog catalog)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_plog_{Guid.NewGuid():N}.db");
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            repo.CreateAccount("log", "pw", "", Gender.Male, "", "");
            var av = repo.CreateAvatar("log", 1, "기록", gp: 1000, fp: 10);
            long other = repo.CreateAvatar("log", 1, "다른", gp: 777, fp: 7).Id;
            var world = new WorldState { Repo = repo, Catalog = catalog };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            async Task<AdminPointLog> Log(string? kind = null, long? before = null, long? id = null)
                => (await Program.HandleAdminAsync(new("pointLog") { AvatarId = id ?? av.Id, Kind = kind, BeforeId = before }, config, repo, world)).PointLog!;
            Task<AdminResponse> Do(AdminRequest r) => Program.HandleAdminAsync(r with { Account = "log", AvatarId = av.Id }, config, repo, world);

            var top = catalog.AllItems.First(i => i.SubType == 5 && i.Gender != 2);
            repo.AdjustPoints(av.Id, -300, 0, $"Buy {top.Name} (Dress)");
            repo.AdjustPoints(av.Id, 150, 0, $"Sell 0x{top.Key:X} (Dress2)");
            repo.AdjustPoints(av.Id, 5, 0, "SessionTime (330s)");
            repo.AdjustPoints(av.Id, 0, 10, "Attendance 2026-12-25");
            repo.AdjustPoints(av.Id, 170, 0, "Speech #3 score 27");
            repo.AdjustPoints(av.Id, 100, 0, "Seminar event bonus");
            repo.AdjustPoints(av.Id, 40, 5, "D1 game room #2 (45s, 3p)");
            Assert((await Do(new("setAvatar") { Gp = 2000, Fp = 20, Level = 9 })).Ok && (await Do(new("giveItem") { ItemKey = top.Key })).Ok, "point log: admin changes");
            var row = Program.LoadBag(av.Id, repo).First(b => b is not null)!;
            Assert((await Do(new("takeItem") { ItemId = row.Id })).Ok && !(await Do(new("takeItem") { ItemId = row.Id })).Ok, "point log: take once");
            Assert(!repo.AdjustPoints(av.Id, -5000, 0, "Buy x (Card)").Ok, "point log: refused purchase");

            var all = await Log();
            string[] want =
            [
                $"운영자가 가방에서 뺌: {top.Name}", $"운영자가 가방에 넣음: {top.Name}", "운영자가 레벨을 바꿈: 1 → 9", "운영자가 바꿈", "주사위의 잔영 (45초 경기)",
                "세미나 종료 보너스", "강연 합격 (점수 27)", "출석 (2026-12-25)", "접속 시간 보상 (5분)", $"판매: {top.Name} (드레스샵 모던)", $"구매: {top.Name} (드레스샵 클래식)", "아바타 생성 지급",
            ];
            Assert(all.Entries.Select(e => e.Text).SequenceEqual(want) && all is { Avatar: "기록", Gp: 2000, Fp: 20, More: false }, "point log: every reason in Korean, newest first: " + string.Join(" / ", all.Entries.Select(e => e.Text)));
            Assert(all.Entries.Select(e => e.GpAfter).SequenceEqual(new long[] { 2000, 2000, 2000, 2000, 1165, 1125, 1025, 855, 855, 850, 700, 1000 })
                   && all.Entries.Select(e => e.FpAfter).SequenceEqual([20, 20, 20, 20, 25, 20, 20, 20, 10, 10, 10, 10]), "point log: balance after each change");
            Assert(all.Entries.All(e => Math.Abs((DateTimeOffset.UtcNow - e.Time).TotalMinutes) < 1), "point log: time");
            Assert((await Log("shop")).Entries is [{ GpAfter: 850 }, { GpAfter: 700 }] && (await Log("admin")).Entries.Count == 4 && (await Log("reward")).Entries.Count == 6, "point log: by kind, balances unchanged");
            Assert((await Log(id: other)).Entries is [{ GpAfter: 777 }] && !(await Program.HandleAdminAsync(new("pointLog") { AvatarId = 999999 }, config, repo, world)).Ok, "point log: per avatar");
            Assert(Program.PointReasonText("새 이유 (1)", catalog) == "새 이유 (1)", "point log: unknown reason is shown as it is");

            for (int i = 0; i < 250; i++) repo.AdjustPoints(av.Id, 1, 0, "SessionTime (60s)");
            var first = await Log();
            var rest = await Log(before: first.Entries[^1].Id);
            Assert(first is { More: true, Entries.Count: 200 } && rest is { More: false, Entries.Count: 62 } && rest.Entries[0].Id < first.Entries[^1].Id
                   && rest.Entries[0].GpAfter == first.Entries[^1].GpAfter - 1 && rest.Entries[^1].GpAfter == 1000, "point log: next page continues the balance");
        }
        finally
        {
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 33. Point log: reasons, balances, kinds, paging, admin level and bag changes");
    }
}
