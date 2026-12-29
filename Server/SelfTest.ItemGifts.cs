using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 57. 아이템 선물: 거절하는 경우, 하루 한도, 두 번 입력, 비운 칸을 다시 쓰지 않음, 다음 접속에 가방으로, 꽉 찬 가방, 계정 삭제
    private static async Task RunItemGiftTestAsync(Encoding cp949, ItemCatalog catalog)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_giftitem_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        var clients = new List<TcpClient>();
        try
        {
            var tuning = ServerTuning.Defaults with { StreakGp = 0, StreakFp = 0, MissionCount = 0, ExpPerMinute = 0 };
            var now = DateTimeOffset.UtcNow;
            var repo = new GameRepository(db, path + ".key");
            foreach (var (id, name, g) in new[] { ("bori", "보리", Gender.Male), ("narae", "나래 별", Gender.Male), ("sol", "솔", Gender.Female) })
            {
                repo.CreateAccount(id, "pw", "", g, "", "");
                repo.CreateAvatar(id, 1, name);
            }
            repo.CreateAvatar("bori", 2, "둘째");
            db.Execute("UPDATE avatars SET level = 3, uniform_granted = 1, gp = 90000;");
            db.Execute("UPDATE avatars SET char_id = 128 WHERE name = '솔';");
            db.Execute("UPDATE avatars SET char_id = 0 WHERE name <> '솔';");
            AvatarRecord Av(string id, int i = 0) => repo.GetAvatars(id)[i];
            uint shared = catalog.AllItems.First(i => i.Gender == 0).Key, male = catalog.AllItems.First(i => i.Gender == 1).Key;
            var cardInfo = catalog.AllCards.First(c => Enum.GetValues<ShopKind>().Any(k => k != ShopKind.None && ShopRules.ShopSells(k, catalog, null, c)));
            uint card = cardInfo.Key;
            Assert(Program.Particle("모자") + Program.Particle("노포크") + Program.Particle("신발") + Program.Particle("A") == "를를을을(를)", "item gifts: particle");
            string Goods(uint key) => Program.GoodsName(key, catalog);
            void Give(string id, uint key, int slot, bool on = false) => repo.AddAvatarItem(Av(id).Id, key, slot, (int)(key >> 16), on);
            AvatarItemRecord Row(int slot) => Program.LoadBag(Av("bori").Id, repo)[slot]!;
            string Bag(string id) => string.Join(' ', Program.LoadBag(Av(id).Id, repo).OfType<AvatarItemRecord>().Select(b => $"{b.Pos}:{b.ItemId:X}"));
            ItemGiftReply Gift(string to, int slot, bool send = true, ServerTuning? t = null, DateTimeOffset? at = null, bool op = false) => repo.GiftItem(Av("bori"), to, Row(slot), catalog, at ?? now, t ?? tuning, op, send);
            Give("bori", shared, 0, on: true); Give("bori", shared, 1); Give("bori", male, 2); Give("bori", card, 3); Give("bori", card, 4); Give("bori", 0x1FFFF, 5);
            string before = Bag("bori");

            // 보내지 못하는 경우에는 아무것도 바뀌지 않는다
            Assert(Gift("나래 별", 0).Answer.Contains("벗은 뒤") && Gift("나래 별", 5).Answer.StartsWith("보낼 수 없는") && Gift("없음", 1).Answer.Contains("찾지 못했") && Gift("둘째", 1).Answer.StartsWith("내 아바타")
                && Gift("솔", 2).Answer == "솔 님은 입을 수 없는 남자 옷입니다.", "item gifts: refused");
            Assert(Gift("나래 별", 1, t: tuning with { GiftDailyItems = 0 }).Answer.StartsWith("지금은") && Gift("나래 별", 1, t: tuning with { GiftLevel = 4 }).Answer.Contains("레벨 4부터"), "item gifts: switched off, level");
            repo.Refuse("narae", "보리", now);
            Assert(Gift("나래 별", 1).Answer == "상대가 선물을 받지 않습니다." && Gift("나래 별", 1, send: false, op: true).Ready, "item gifts: refusal");
            repo.StopRefusing("narae", "보리");
            Assert(Gift("나래 별", 1, send: false) is { Ready: true, Sent: false } ask && ask.Answer.Contains(Goods(shared)) && Bag("bori") == before && db.Query("SELECT 1 AS x FROM item_gifts;").Count == 0, "item gifts: asks first, nothing moved");

            // 하루 한도는 계정마다. 같은 물건을 두 번 보낼 수 없다
            var row = Row(1);
            Assert(Gift("나래 별", 1).Sent && !repo.GiftItem(Av("bori"), "나래 별", row, catalog, now, tuning, false, true).Sent, "item gifts: sent once");
            Assert(Gift("나래 별", 2, t: tuning with { GiftDailyItems = 1 }).Answer.Contains("하루에 1개까지") && Gift("나래 별", 2, send: false, t: tuning with { GiftDailyItems = 1 }, at: now.AddDays(1)).Ready, "item gifts: daily limit");
            Assert(Bag("narae") == "" && Bag("bori") == $"0:{shared:X} 2:{male:X} 3:{card:X} 4:{card:X} 5:1FFFF", "item gifts: waiting until the next login");
            string Log(string id) => string.Join('|', repo.GetPointLog(Av(id).Id, null, null, 10, r => Program.PointReasonText(r, catalog))!.Entries);
            Assert(Log("bori").Contains($"나래 별 님에게 아이템 선물: {Goods(shared)}"), "item gifts: the sender's log");

            // ── 접속해서 ──
            var world = new WorldState { Repo = repo, Catalog = catalog, Tuning = tuning };
            async Task<(NetworkStream S, byte[] Bag)> Enter(string id)
            {
                var c = new TcpClient();
                clients.Add(c);
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"item gifts: login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                var chosen = (await RecvFrameAsync(s)).payload;
                Assert(U32At(chosen, 4) == 0, $"item gifts: avatar {id}");
                return (s, chosen[(8 + 128)..]);
            }
            async Task Leave(string id, NetworkStream s)
            {
                s.Dispose();
                for (int i = 0; i < 100 && world.Sessions.Values.Any(x => x.AccountId == id); i++) await Task.Delay(20);
            }
            async Task Go(NetworkStream s, string where)
            {
                await SendFrameAsync(s, 2, [0, 0, 0, 0, 0, 0, 0, 0, .. cp949.GetBytes(where + "\0")]);
                while (await RecvFrameAsync(s) is var (ch, _) && ch != 2) { }
                await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]);
            }
            async Task<string> Notice(NetworkStream s)
            {
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 1 && U32At(d, 4) == 3) return ReadCString(d, 9, d[8], cp949) + "|" + NoticeBody(d, cp949);
                }
            }
            async Task Line(NetworkStream s, string text)
            {
                byte[] words = [.. cp949.GetBytes(text), 0];
                while (!(await RecvFrameAsync(s) is var (ch, d) && ch >= 10 && d.AsSpan().EndsWith(words))) { }
            }
            Task Street(NetworkStream s, string text) => SendFrameAsync(s, 10, [.. Req(0), .. cp949.GetBytes(text + "\0")]);

            var (narae, got) = await Enter("narae");
            Assert(U32At(got, 4) == shared && Bag("narae") == $"0:{shared:X}", "item gifts: in the bag the client gets");
            await Go(narae, "/WorldMap/MainStreet");
            Assert(await Notice(narae) == $"아이템 선물|보리 님이 선물한 {Goods(shared)}{Program.Particle(Goods(shared))} 가방에 넣었습니다." && Log("narae").Contains("보리 님의 아이템 선물"), "item gifts: told at the first screen");

            var (bori, mine) = await Enter("bori"); // 아바타를 고를 때 카드는 가방 뒤로 옮겨진다: 0 공용, 1 남자 옷, 2 모르는 것, 33·34 카드
            Assert(U32At(mine, 4 + 34 * 4) == card, "item gifts: sorted bag");
            await Go(bori, "/WorldMap/MainStreet");
            async Task<string> Ask(string text) { await Street(bori, text); return (await Notice(bori)).Split('|', 2)[1]; }
            Assert(await Ask("/아이템선물") == $"보낼 수 있는 아이템\n2. {Goods(male)} , 34. {Goods(card)}\n35. {Goods(card)}\n/아이템선물 이름 번호 로 보냅니다.", "item gifts: list");
            Assert((await Ask("/아이템선물 나래 별")).StartsWith("/아이템선물 이름 번호") && await Ask("/아이템선물 나래 별 9") == "그 번호의 아이템이 없습니다." && await Ask("/아이템선물 나래 별 0") == "그 번호의 아이템이 없습니다.", "item gifts: typed wrong");
            await Street(bori, "/아이템선물해줘");
            await Line(bori, "/아이템선물해줘");
            Assert((await Ask("/아이템선물 나래 별 35")).Contains("한 번 더") && (await Ask("/아이템선물 나래 별 34")).Contains("한 번 더") && (await Ask("/아이템선물 솔 34")).Contains("한 번 더"), "item gifts: a different one asks again");
            Assert((await Ask("/아이템선물 나래 별 35번")).Contains("한 번 더") && (await Ask("/아이템선물 나래 별 35")).StartsWith($"나래 별 님에게 {Goods(card)}{Program.Particle(Goods(card))} 보냈습니다."), "item gifts: sent on the second time");
            await Line(narae, "[선물] 다음에 접속하면 가방에 들어옵니다.");
            Assert(Bag("narae") == $"0:{shared:X}" && Bag("bori").EndsWith($"33:{card:X}") && await Ask("/아이템선물 나래 별 35") == "그 번호의 아이템이 없습니다.", "item gifts: the bag of someone online is left alone");

            // 비운 칸은 이번 접속에서 다시 쓰지 않는다. 산 카드는 그 앞 칸에 들어간다
            await Go(bori, "/WorldMap/MainStreet/CardShop");
            await SendFrameAsync(bori, 10, [.. Req(3), .. BitConverter.GetBytes(card)]);
            while (await RecvFrameAsync(bori) is var (ch, d) && !(ch == 10 && U32At(d, 0) == 10 && d.Length == 17)) { }
            Assert(Bag("bori").EndsWith($"32:{card:X} 33:{card:X}"), $"item gifts: the emptied slot is not used again ({Bag("bori")})");

            // 가득 찬 가방: 남겨 두었다가 자리가 나면 넣는다
            await Leave("narae", narae);
            for (int i = 1; i < Program.BagSlots; i++) Give("narae", shared, i);
            (narae, _) = await Enter("narae");
            await Go(narae, "/WorldMap");
            Assert((await Notice(narae)).StartsWith("아이템 선물|가방에 자리가 없어 받을 아이템 1개를"), "item gifts: no room");
            await Leave("narae", narae);
            repo.RemoveAvatarItemById(Program.LoadBag(Av("narae").Id, repo)[7]!.Id);
            repo.DeleteAccount("sol");
            await Leave("bori", bori);
            repo.DeleteAccount("bori"); // 보낸 사람이 없어져도 받을 선물은 남는다
            (narae, got) = await Enter("narae");
            Assert(U32At(got, 4 + 34 * 4) == card && db.Query("SELECT 1 AS x FROM item_gifts WHERE placed = 0;").Count == 0, "item gifts: placed once there is room");

            // 같은 카드 한도와 받는 사람 삭제
            db.Execute("DELETE FROM avatar_items;");
            for (int i = 0; i < 3; i++) Give("narae", card, i);
            db.Execute("INSERT INTO item_gifts (day, from_name, to_avatar, item_key) VALUES ('2026-01-01', '보리', ?, ?);", Av("narae").Id, (long)card);
            Assert(repo.PlaceItemGifts(Av("narae").Id, Program.LoadBag(Av("narae").Id, repo), 3) is { Placed.Count: 0, Left: 1 } && repo.PlaceItemGifts(Av("narae").Id, Program.LoadBag(Av("narae").Id, repo), 4) is { Placed.Count: 1, Left: 0 }, "item gifts: same card limit");
            await Leave("narae", narae);
            repo.DeleteAccount("narae");
            Assert(db.Query("SELECT 1 AS x FROM item_gifts;").Count == 0, "item gifts: go with the receiver");
        }
        finally
        {
            foreach (var c in clients) c.Dispose();
            listener.Stop();
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 57. Item gifts: refusals, daily limit, asks first, placed at the next login, emptied slots, full bag, same card limit");
    }
}
