using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

/// <summary>상점(op 표·아이템 키·가방 35칸)과 마법가방/친구찾기 시험.</summary>
public static partial class SelfTest
{
    private static byte[] Req(uint op, params uint[] dwords)
    {
        var b = new byte[4 + dwords.Length * 4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, op);
        for (int i = 0; i < dwords.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4 + i * 4), dwords[i]);
        return b;
    }

    private static uint U32At(byte[] p, int off) => BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(off));

    private static async Task EnterAgentAsync(NetworkStream s, Encoding cp949, string path, string agent)
    {
        var req = cp949.GetBytes(path + "\0");
        var frame = new byte[8 + req.Length];
        req.CopyTo(frame, 8);
        await SendFrameAsync(s, 2, frame);
        var (ch, p) = await RecvFrameAsync(s);
        Assert(ch == 2 && ReadCString(p, 8, 32, cp949) == agent, $"Ch2 {agent}");
        await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]);
        await ExpectCh0Async(s, 2, 10, $"OpenAck(10) {agent}");
    }

    private static int SlotOf(GameRepository repo, long avatarId, uint key)
        => repo.GetAvatarItems(avatarId).FirstOrDefault(i => i.ItemId == key)?.Pos ?? -1;

    private static async Task RunShopTestsAsync(NetworkStream s, Encoding cp949, GameRepository repo, AvatarRecord av, WorldState world)
    {
        // ── DressShop (Dress 계열 op 표) ──
        await EnterAgentAsync(s, cp949, "/WorldMap/MainStreet/DressShop", "DressShop");
        var p = await ExpectAsync(s, 10, 3, "DressShop op3 UserList");
        Assert(p[4] == 1 && p.Length == 5 + 42, "DressShop op3 flag=1, 1 user");
        p = await ExpectAsync(s, 10, 13, "DressShop op13 current channel");
        p = await ExpectAsync(s, 10, 14, "DressShop op14 channel counts");
        await SendFrameAsync(s, 10, [.. Req(11), 2]);
        Assert(U16At(await ExpectAsync(s, 10, 14, "dress counts"), 9) == 1, "dress channel 2 has one user");
        Assert((await ExpectAsync(s, 10, 13, "dress selection"))[4] == 2, "dress moved");
        await ExpectAsync(s, 10, 3, "dress member refresh");
        await SendFrameAsync(s, 10, [.. Req(11), 20]);
        Assert(U32At(await ExpectAsync(s, 10, 0, "dress invalid channel"), 4) == 13, "bad dress channel");
        await ExpectMutedAsync(s, world, "newuser", 10, [.. Req(0), .. cp949.GetBytes("금지\0")]);
        await SendFrameAsync(s, 10, [.. Req(1), 8, 5]);
        Assert((await ExpectAsync(s, 10, 6, "modern series in classic store")).Length == 4, "classic excludes modern series");

        await SendFrameAsync(s, 10, [1, 0, 0, 0, 1, 5]); // 목록 [series 1][type 5 상의]
        p = await ExpectAsync(s, 10, 6, "DressShop op1 -> op6 list");
        Assert(p.Length >= 8 && (p.Length - 4) % 4 == 0, "op6 = u32 keys, no count field");
        uint key = Enumerable.Range(0, (p.Length - 4) / 4).Select(i => U32At(p, 4 + i * 4)).First(k => SlotOf(repo, av.Id, k) < 0);
        Assert(key >> 16 == 1, $"item key carries class 1 (0x{key:X})");
        world.ShopPrices[key] = 1234;

        await SendFrameAsync(s, 10, Req(2, key));
        p = await ExpectAsync(s, 10, 7, "DressShop price op2 -> op7");
        Assert(p.Length == 4 + 13 && U32At(p, 4) == key && U32At(p, 12) > 0 && p[16] == 0, "op7 [key][price][qty][soldOut]");
        uint price = U32At(p, 8);
        Assert(price == 1234, "configured shop price");

        await SendFrameAsync(s, 10, Req(3, key)); // Dress op3 = 중고가 문의 (판매 아님)
        p = await ExpectAsync(s, 10, 8, "DressShop used-price op3 -> op8");
        Assert(U32At(p, 4) == key && U32At(p, 8) == price / 2, "used price = 50%");
        Assert(SlotOf(repo, av.Id, key) < 0, "used-price inquiry does not sell anything");
        var originalRules = world.Tuning;
        world.Tuning = originalRules with { ShopBuybackPercent = 25 };
        uint usedPrice = price / 4;
        await SendFrameAsync(s, 10, Req(3, key));
        Assert(U32At(await ExpectAsync(s, 10, 8, "configured used price"), 8) == usedPrice, "used price follows live rate");

        uint gp0 = repo.GetAvatars("newuser")[0].Gp;
        await SendFrameAsync(s, 10, Req(4, key));
        p = await ExpectAsync(s, 10, 9, "DressShop buy op4 -> op9");
        int slot = p[16];
        Assert(U32At(p, 4) == key && U32At(p, 8) == price && U32At(p, 12) == gp0 - price, "op9 [key][price][newGP][slot]");
        var row = repo.GetAvatarItems(av.Id).Single(i => i.ItemId == key);
        Assert(row.Pos == slot && !row.IsEquipped && row.SubType == 1, "bought item stored at slot, not equipped");
        var bagBlob = repo.GetAvatars("newuser")[0].ExtraBlob;
        Assert(U32At(bagBlob, 4 + slot * 4) == key, "bag blob slot holds class key");

        // 상점 가방에서 장착 (Ch1 op7, 5B 마스크)
        var mask = new byte[13];
        BinaryPrimitives.WriteUInt32LittleEndian(mask.AsSpan(0), 0x1234);
        BinaryPrimitives.WriteUInt32LittleEndian(mask.AsSpan(4), 7);
        mask[8 + (slot >> 3)] = (byte)(1 << (slot & 7));
        await SendFrameAsync(s, 1, mask);
        var (ch, a) = await RecvFrameAsync(s);
        Assert(ch == 1 && a.Length == 8 && U32At(a, 0) == 0x1234 && U32At(a, 4) == 0, "Ch1 op7 equip ack");
        var equip = repo.GetAvatars("newuser")[0].EquipBlob;
        Assert(equip.Length == 32 && BinaryPrimitives.ReadUInt16LittleEndian(equip) == (ushort)(key & 0xFFFF), "EquipBlob u16[16] lists equipped id");

        await SendFrameAsync(s, 10, [5, 0, 0, 0, (byte)slot]); // 장착 중 판매
        p = await ExpectAsync(s, 10, 0, "sell equipped -> op0");
        Assert(U32At(p, 4) == 5, "Dress code 5 = equipped item cannot be sold");

        Array.Clear(mask, 8, 5);
        await SendFrameAsync(s, 1, mask);
        (ch, a) = await RecvFrameAsync(s);
        Assert(ch == 1 && U32At(a, 4) == 0, "Ch1 op7 unequip ack");

        uint gp1 = repo.GetAvatars("newuser")[0].Gp;
        await SendFrameAsync(s, 10, [5, 0, 0, 0, (byte)slot]); // Dress op5 = 판매 [slot]
        p = await ExpectAsync(s, 10, 10, "DressShop sell op5 -> op10");
        Assert(U32At(p, 4) == key && U32At(p, 8) == usedPrice && U32At(p, 12) == gp1 + usedPrice && p[16] == slot, "sale uses the configured used price");
        Assert(SlotOf(repo, av.Id, key) < 0, "sold item removed from SQLite");
        world.Tuning = originalRules;
        world.ShopPrices.Remove(key);

        await SendFrameAsync(s, 10, [0, 0, 0, 0, .. cp949.GetBytes("옷 구경중\0")]);
        p = await ExpectAsync(s, 10, 5, "DressShop chat op0 -> op5");
        Assert(ReadCString(p, 8, 64, cp949) == "옷 구경중", "DressShop chat text");
        Console.WriteLine("[PASS] 13. DressShop list/price/used/buy/equip/sell/chat (class keys, 35-slot bag)");

        // ── CardShop (Acc/Hair/Card 계열 op 표) ──
        await EnterAgentAsync(s, cp949, "/WorldMap/MainStreet/CardShop", "CardShop");
        await ExpectAsync(s, 10, 3, "CardShop op3 UserList");
        await ExpectAsync(s, 10, 12, "CardShop op12 current channel");
        await ExpectAsync(s, 10, 13, "CardShop op13 channel counts");

        await SendFrameAsync(s, 10, [1, 0, 0, 0, 0]); // 탭 0 normal (5바이트 요청)
        p = await ExpectAsync(s, 10, 7, "CardShop list op1 -> op7");
        Assert(p[4] > 0 && p.Length == 5 + p[4] * 4, "op7 [u8 n][keys]");
        uint card = U32At(p, 5);
        Assert(card >> 16 == 3, $"card key carries class 3 (0x{card:X})");

        await SendFrameAsync(s, 10, Req(2, card));
        p = await ExpectAsync(s, 10, 8, "CardShop price op2 -> op8");
        Assert(p.Length == 16 && U32At(p, 4) == card, "op8 [key][price][qty]");
        uint cprice = U32At(p, 8);

        uint gp2 = repo.GetAvatars("newuser")[0].Gp;
        await SendFrameAsync(s, 10, Req(3, card)); // op3 = 구매
        p = await ExpectAsync(s, 10, 10, "CardShop buy op3 -> op10");
        int cslot = p[16];
        Assert(U32At(p, 4) == gp2 - cprice && U32At(p, 8) == card && U32At(p, 12) == cprice, "op10 [newGP][key][price][slot]");
        Assert(SlotOf(repo, av.Id, card) == cslot, "card stored in the same 35-slot bag");

        await SendFrameAsync(s, 10, Req(5, card)); // op5 = 중고가
        p = await ExpectAsync(s, 10, 11, "CardShop used op5 -> op11");
        Assert(U32At(p, 8) == cprice / 2, "card used price");

        await SendFrameAsync(s, 10, [4, 0, 0, 0, (byte)cslot]); // op4 = 판매 [slot]
        p = await ExpectAsync(s, 10, 9, "CardShop sell op4 -> op9");
        Assert(U32At(p, 8) == card && U32At(p, 12) == cprice / 2 && p[16] == cslot, "op9 [newGP][key][price][slot]");
        Assert(SlotOf(repo, av.Id, card) < 0, "card sold");

        await SendFrameAsync(s, 10, [4, 0, 0, 0, 34]); // 빈 칸 판매
        p = await ExpectAsync(s, 10, 0, "sell empty slot -> op0");
        Assert(U32At(p, 4) == 7, "Card code 7 = wrong item");
        Console.WriteLine("[PASS] 14. CardShop list/price/buy/used/sell (op table differs from DressShop)");

        // ── HairShop 목록 (5바이트 요청이 무시되던 문제) ──
        await EnterAgentAsync(s, cp949, "/WorldMap/MainStreet/HairShop", "HairShop");
        await ExpectAsync(s, 10, 3, "HairShop op3 UserList");
        await ExpectAsync(s, 10, 12, "HairShop op12");
        await ExpectAsync(s, 10, 13, "HairShop op13");
        await SendFrameAsync(s, 10, [.. Req(8), 1]);
        await ExpectAsync(s, 10, 13, "hair channel counts");
        Assert((await ExpectAsync(s, 10, 12, "hair selection"))[4] == 1, "hair moved");
        await ExpectAsync(s, 10, 3, "hair member refresh");
        Assert(ShopRules.AccessoryTab(new CatalogItem(1, 1, 9, "축구공")) == 15 &&
            ShopRules.AccessoryTab(new CatalogItem(2, 1, 9, "귀걸이")) == 16, "accessory categories");
        await SendFrameAsync(s, 10, [1, 0, 0, 0, 1]);
        p = await ExpectAsync(s, 10, 7, "HairShop list op1 [series] -> op7");
        Assert(p[4] > 0 && U32At(p, 5) >> 16 == 1, "hair list has class-1 keys");
        Console.WriteLine("[PASS] 14a. HairShop list (5-byte request)");
    }

    private static async Task RunBagAndFriendTestsAsync(NetworkStream s, Encoding cp949, GameRepository repo, AvatarRecord av)
    {
        // 구버전 행(class 없는 id, pos 중복)도 정규화되어 보여야 한다
        repo.AddAvatarItem(av.Id, 498, pos: 1, subType: 5, isEquipped: false);
        byte[] Ch3(uint op, byte[] body) { var b = new byte[8 + body.Length]; BinaryPrimitives.WriteUInt32LittleEndian(b, 0xABCD); BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), op); body.CopyTo(b, 8); return b; }

        await SendFrameAsync(s, 3, Ch3(7, new byte[5])); // 전부 해제 → 정규화 유발
        var (ch, p) = await RecvFrameAsync(s);
        Assert(ch == 3 && U32At(p, 0) == 0xABCD && U32At(p, 4) == 0, "Ch3 op7 (satchel apply) ack");
        int slot498 = SlotOf(repo, av.Id, 0x10000u | 498);
        Assert(slot498 >= 0 && repo.GetAvatarItems(av.Id).Select(i => i.Pos).Distinct().Count() == repo.GetAvatarItems(av.Id).Count, "legacy rows normalized: class key + unique slots");

        var m = new byte[5];
        m[slot498 >> 3] = (byte)(1 << (slot498 & 7));
        await SendFrameAsync(s, 3, Ch3(7, m));
        (ch, p) = await RecvFrameAsync(s);
        Assert(U32At(p, 4) == 0, "Ch3 op7 equip ok");
        var avNow = repo.GetAvatars("newuser")[0];
        Assert(BinaryPrimitives.ReadUInt16LittleEndian(avNow.EquipBlob) == 498 && U32At(avNow.ExtraBlob, 4 + slot498 * 4) == (0x10000u | 498), "EquipBlob/bag persisted");

        var bad = new byte[5]; bad[4] = 0x04; // 슬롯 34 (빈 칸)
        await SendFrameAsync(s, 3, Ch3(7, bad));
        (ch, p) = await RecvFrameAsync(s);
        Assert(U32At(p, 4) == 6, "equip empty slot -> code 6");

        // 친구찾기 op5
        await SendFrameAsync(s, 3, Ch3(5, cp949.GetBytes("nobody")));
        (ch, p) = await RecvFrameAsync(s);
        Assert(ch == 3 && U32At(p, 4) == 0x15, "Find friend offline -> 0x15");
        await SendFrameAsync(s, 3, Ch3(5, cp949.GetBytes("보리스")));
        (ch, p) = await RecvFrameAsync(s);
        Assert(U32At(p, 4) == 0 && ReadCString(p, 8, 16, cp949) == "보리스" && ReadCString(p, 36, 200, cp949).Contains("보리스"), "Find friend online -> [ID16][name12][where]");
        Assert(ReadCString(p, 24, 12, cp949) == Program.HiddenRealName, "find friend by avatar name hides the real name");

        await SendFrameAsync(s, 3, Ch3(0x0A, cp949.GetBytes("CT_Plain01")));
        (ch, p) = await RecvFrameAsync(s);
        Assert(U32At(p, 4) == 0x1E, "Weather query (operator only) -> 0x1E");
        Assert(Program.SeasonalUniformIds(0x02, 12).SequenceEqual(Program.MaleWinterUniform)
            && Program.SeasonalUniformIds(0x81, 12).SequenceEqual(Program.FemaleWinterUniform)
            && Program.SeasonalUniformIds(0x02, 7).SequenceEqual(Program.MaleSummerUniform)
            && Program.SeasonalUniformIds(0x81, 7).SequenceEqual(Program.FemaleSummerUniform), "SeasonalUniformIds gender+season");

        // 교복은 아바타당 한 번만: 다 팔고 다시 골라도 새로 받지 않는다
        repo.CreateAccount("uniform", "pw", "교복시험", Gender.Unknown, "", "");
        var pupil = Program.EnsureSeasonalUniform(repo.CreateAvatar("uniform", 0x02, "교복시험"), repo, 12);
        Assert(repo.GetAvatarItems(pupil.Id).Count(i => i.IsEquipped) == Program.MaleWinterUniform.Length, "starter uniform granted and worn");
        foreach (var item in repo.GetAvatarItems(pupil.Id)) repo.RemoveAvatarItemById(item.Id);
        Program.EnsureSeasonalUniform(pupil, repo, 7);
        Assert(repo.GetAvatarItems(pupil.Id).Count == 0, "sold uniform is not granted again");
        // 이 기록이 생기기 전부터 교복을 가진 아바타도 다시 받지 못한다
        var owner = repo.CreateAvatar("uniform", 0x02, "교복시험2");
        repo.AddAvatarItem(owner.Id, 0x10000u | 498, 0, 1);
        Program.EnsureSeasonalUniform(owner, repo, 12);
        foreach (var item in repo.GetAvatarItems(owner.Id)) repo.RemoveAvatarItemById(item.Id);
        Program.EnsureSeasonalUniform(owner, repo, 12);
        Assert(repo.GetAvatarItems(owner.Id).Count == 0, "existing owner is marked as granted");
        repo.CreateAvatar("uniform", 0x02, "가나다라마바사아");
        Assert(repo.AvatarIdTaken("가나다라마바사자") && !repo.AvatarNameExists("가나다라마바사자") && repo.AvatarIdTaken("가나다라마바사")
            && !repo.AvatarIdTaken("가나다라마바"), "names sharing the first 15 bytes are refused");
        repo.DeleteAccount("uniform");
        Console.WriteLine("[PASS] 21. Satchel apply (Ch3 op7), legacy bag normalize, find friend (Ch3 op5), weather denied");
    }
}
