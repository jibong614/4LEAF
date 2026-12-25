using System.Net;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 32. 가방 관리: 보기, 넣기, 빼기, 접속 중 거절, 칸·카드 한도, 다른 아바타의 물건
    private static async Task RunBagAdminTestAsync(Encoding cp949, ItemCatalog catalog)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_bag_{Guid.NewGuid():N}.db");
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string id in new[] { "own", "other" }) { repo.CreateAccount(id, "pw", "", Gender.Male, "", ""); repo.CreateAvatar(id, 1, id + "Av"); }
            var world = new WorldState { Repo = repo, Catalog = catalog };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            AvatarRecord mine = repo.GetAvatars("own")[0], theirs = repo.GetAvatars("other")[0];
            Task<AdminResponse> Bag(string cmd, uint? key = null, long? item = null, long? avatar = null)
                => Program.HandleAdminAsync(new(cmd) { Account = "own", AvatarId = avatar ?? mine.Id, ItemKey = key, ItemId = item }, config, repo, world);

            uint top = catalog.AllItems.First(i => i.SubType == 5 && i.Gender != 2).Key, body = catalog.AllItems.First(i => i.SubType == 1).Key;
            uint cardKey = catalog.AllCards.First(c => ShopRules.ShopSells(ShopKind.Card, catalog, null, c)).Key;
            Assert((await Bag("bag")).Bag is { Online: false, Slots: 35, Items.Count: 0 }, "bag: empty");
            var got = (await Bag("giveItem", top)).Bag!;
            var first = got.Items.Single();
            Assert(first is { Slot: 1, Kind: "상의", Equipped: false } && first.Key == top && first.Name.Length > 0, "bag: clothes go to the first slot");
            Assert((await Bag("giveItem", cardKey)).Bag!.Items is [_, { Slot: 35, Kind: "일반 카드" or "고급 카드" }], "bag: cards go to the last slot");
            for (int i = 1; i < world.Tuning.ShopSameCardLimit; i++) Assert((await Bag("giveItem", cardKey)).Ok, "bag: same card up to the limit");
            Assert(!(await Bag("giveItem", cardKey)).Ok, "bag: same card limit");
            Assert(!(await Bag("giveItem", body)).Ok && !(await Bag("giveItem", 0x1FFFF)).Ok && !(await Bag("giveItem")).Ok, "bag: goods that no shop sells are refused");

            // 장착 중인 물건을 빼면 저장된 겉모습에서도 빠진다
            repo.SetItemEquippedById(first.Id, true);
            var online = new ClientSession { SessionId = 1, Stream = Stream.Null, AccountId = "OWN" };
            world.Sessions[1] = online;
            Assert((await Bag("bag")).Bag is { Online: true, Items.Count: > 1 } && !(await Bag("giveItem", top)).Ok && !(await Bag("takeItem", item: first.Id)).Ok, "bag: read only while online");
            world.Sessions.TryRemove(1, out _);
            Assert((await Bag("giveItem", top)).Ok && repo.GetAvatars("own")[0].EquipBlob[0] != 0, "bag: worn item is stored in the look");
            Assert((await Bag("takeItem", item: first.Id)).Ok && repo.GetAvatars("own")[0].EquipBlob.All(b => b == 0), "bag: taking a worn item also takes it off");
            Assert(!(await Bag("takeItem", item: first.Id)).Ok, "bag: cannot take twice");

            long foreign = repo.AddAvatarItem(theirs.Id, top, 0, 1);
            Assert(!(await Bag("takeItem", item: foreign)).Ok && !(await Bag("bag", avatar: theirs.Id)).Ok && repo.GetAvatarItems(theirs.Id).Count == 1, "bag: another account's avatar is out of reach");

            int free = 35 - (await Bag("bag")).Bag!.Items.Count;
            for (int i = 0; i < free; i++) Assert((await Bag("giveItem", top)).Ok, "bag: fill");
            Assert(!(await Bag("giveItem", top)).Ok && Program.LoadBag(mine.Id, repo).All(b => b is not null), "bag: full");
        }
        finally
        {
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 32. Bag admin: view, give, take, limits, refused while online");
    }
}
