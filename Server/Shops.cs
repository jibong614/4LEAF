using System.Buffers.Binary;

namespace FourLeafServer;

/// <summary>
/// 상점 5종 (Ch10, [u32 op][data]). 상점마다 op 번호가 다르다 (4Leaf.dll 분석).
///   Dress/Dress2  C→S: 0 채팅, 1 목록[series][type], 2 가격, 3 중고가, 4 구매[key], 5 판매[slot], 9/10 대화중지·허용, 11 채널
///                 S→C: 0 오류코드, 5 채팅, 6 목록[key..], 7 가격[key][price][qty][soldOut], 8 중고가, 9 구매결과[key][price][gp][slot], 10 판매결과
///   Acc/Hair/Card C→S: 0 채팅, 1 목록[code], 2 가격, 3 구매[key], 4 판매[slot], 5 중고가, 6/7 대화중지·허용, 8 채널
///                 S→C: 0 오류코드, 6 채팅, 7 목록[n][key..], 8 가격[key][price][qty], 9 판매결과[gp][key][price][slot], 10 구매결과[gp][key][price][slot], 11 중고가
///   공통 사용자 목록: op3 [flag][42B..], op1 입장 42B, op2 퇴장 [id]
/// </summary>
public enum ShopKind { None, Dress, Dress2, Accessory, Hair, Card }

public static partial class Program
{
    internal static ShopKind GetShopKind(string agent) => agent.ToLowerInvariant() switch
    {
        "dressshop" => ShopKind.Dress,
        "dressshop2" => ShopKind.Dress2,
        "accessoryshop" => ShopKind.Accessory,
        "hairshop" => ShopKind.Hair,
        "cardshop" => ShopKind.Card,
        _ => ShopKind.None,
    };

    private enum ShopErr { NotExist, NotHandled, NoGp, BagFull, TooMany, NotOwned, Equipped, CannotSell, BadCategory }

    private static uint ShopErrCode(ShopKind k, ShopErr e) => (k, e) switch
    {
        (ShopKind.Dress or ShopKind.Dress2, ShopErr.NotExist) => 0,
        (ShopKind.Dress or ShopKind.Dress2, ShopErr.NotHandled) => 4,
        (ShopKind.Dress or ShopKind.Dress2, ShopErr.BagFull or ShopErr.TooMany) => 11,
        (ShopKind.Dress or ShopKind.Dress2, ShopErr.NotOwned) => 6,
        (ShopKind.Dress or ShopKind.Dress2, ShopErr.Equipped) => 5,
        (ShopKind.Dress or ShopKind.Dress2, ShopErr.CannotSell) => 8,
        (ShopKind.Dress or ShopKind.Dress2, ShopErr.BadCategory) => 1,
        (ShopKind.Accessory, ShopErr.NotExist) => 0,
        (ShopKind.Accessory, ShopErr.NotHandled) => 5,
        (ShopKind.Accessory, ShopErr.CannotSell or ShopErr.Equipped) => 7,
        (ShopKind.Accessory, _) when e != ShopErr.NoGp => 1,
        (ShopKind.Hair, ShopErr.NotExist or ShopErr.NotHandled) => 1,
        (ShopKind.Hair, ShopErr.TooMany) => 4,
        (ShopKind.Hair, ShopErr.BagFull) => 5,
        (ShopKind.Hair, ShopErr.CannotSell) => 7,
        (ShopKind.Hair, ShopErr.NotOwned) => 8,
        (ShopKind.Hair, ShopErr.Equipped) => 10,
        (ShopKind.Hair, ShopErr.BadCategory) => 0,
        (ShopKind.Card, ShopErr.BadCategory) => 0,
        (ShopKind.Card, ShopErr.NotHandled) => 1,
        (ShopKind.Card, ShopErr.BagFull or ShopErr.TooMany) => 5,
        (ShopKind.Card, ShopErr.NotExist) => 6,
        (ShopKind.Card, ShopErr.NotOwned) => 7,
        (ShopKind.Card, ShopErr.CannotSell or ShopErr.Equipped) => 8,
        (_, ShopErr.NoGp) => 2,
        _ => 1,
    };

    private static bool IsDressLayout(ShopKind k) => k is ShopKind.Dress or ShopKind.Dress2;

    /// <summary>상점이 그 아이템을 취급하는가.</summary>
    private static bool ShopSells(ShopKind k, ItemCatalog catalog, CatalogItem? item, CatalogCard? card)
    {
        if (k == ShopKind.Card) return card is not null;
        if (item is null) return false;
        var sd = ShopDataOf(catalog);
        if (!sd.IndexInType.TryGetValue(item.ItemId, out int idx)) return false;
        int series = ShopSeries(item, idx);
        return k switch
        {
            ShopKind.Dress => item.SubType is >= 4 and <= 9 && DressClassicSeries.Contains(series),
            ShopKind.Dress2 => item.SubType is >= 4 and <= 9 && DressModernSeries.Contains(series),
            ShopKind.Accessory => item.SubType is 8 or 9,
            ShopKind.Hair => item.SubType == 3,
            _ => false,
        };
    }

    private static List<uint> ShopListKeys(ShopKind k, ItemCatalog catalog, byte a, byte b)
    {
        var sd = ShopDataOf(catalog);
        switch (k)
        {
            case ShopKind.Dress:
            case ShopKind.Dress2:
            {
                // [series][type 4..9]
                var series = k == ShopKind.Dress ? DressClassicSeries : DressModernSeries;
                if (!series.Contains(a) || b is < 4 or > 9) return [];
                return sd.Type(b).Where((item, i) => ShopSeries(item, i) == a).Select(i => i.Key).ToList();
            }
            case ShopKind.Hair:
            {
                if (!HairSeries.Contains(a)) return [];
                return sd.Type(3).Where((item, i) => ShopSeries(item, i) == a).Select(i => i.Key).ToList();
            }
            case ShopKind.Accessory:
            {
                return sd.Type(a == 17 ? (byte)8 : (byte)9).Where(item => AccessoryTab(item) == a).Select(i => i.Key).ToList();
            }
            case ShopKind.Card:
                return catalog.AllCards.Where(c => c.SubType == a).Select(c => c.Key).ToList();
        }
        return [];
    }

    private static uint ShopPrice(WorldState world, ServerTuning tuning, uint key, CatalogItem? item, CatalogCard? card)
        => world.ShopPrices.TryGetValue(key, out var price) ? price :
            item is not null ? PriceOf(item, tuning) : card is not null ? PriceOf(card, tuning) : 0;

    /// <summary>Ch10 OpenAck 후: 사용자 목록, 입장 알림, 채널 정보.</summary>
    internal static async Task ShopOnCh10OpenAsync(ClientSession session, WorldState world)
    {
        var k = GetShopKind(session.CurrentAgent);
        session.ChannelReady = true;
        var members = ChannelMembers(world, session);
        var list = Pw(3).U8(1);
        foreach (var m in members) User42(list, m);
        await SendPacketAsync(session, 10, list.ToArray());
        await SendAllAsync(members, 10, User42(Pw(1), session).ToArray(), session.SessionId);
        bool dress = IsDressLayout(k);
        await SendPacketAsync(session, 10, Pw(dress ? 13u : 12u).U8(session.LocalChannel).ToArray());
        await SendPacketAsync(session, 10, ChannelCounts(world, session.CurrentAgent));
        await UpdateCountsAsync(world, session.CurrentAgent, session.SessionId);
    }

    private static async Task HandleShopPacketAsync(ClientSession session, byte[] p, GameRepository repo, WorldState world)
    {
        var k = GetShopKind(session.CurrentAgent);
        if (k == ShopKind.None || session.Avatar is null || p.Length < 4) return;
        uint op = BinaryPrimitives.ReadUInt32LittleEndian(p);
        bool dress = IsDressLayout(k);
        Console.WriteLine($"    -> {k}Shop Ch10 op={op} len={p.Length}");

        // C→S op 번호를 의미로 바꾼다
        string action = (dress, op) switch
        {
            (_, 0) => "chat",
            (_, 1) => "list",
            (_, 2) => "price",
            (true, 3) or (false, 5) => "used",
            (true, 4) or (false, 3) => "buy",
            (true, 5) or (false, 4) => "sell",
            (true, 9) or (false, 6) => "mute",
            (true, 10) or (false, 7) => "unmute",
            (true, 11) or (false, 8) => "channel",
            _ => "?",
        };

        Task Err(ShopErr e) => SendPacketAsync(session, 10, Pw(0).U32(ShopErrCode(k, e)).ToArray());
        uint Key() => p.Length >= 8 ? BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4)) : 0;

        switch (action)
        {
            case "chat" when p.Length > 4:
            {
                string text = ReadCString(p, 4, p.Length - 4);
                if (text.Length == 0) break;
                world.Monitoring.PublicChat(session, text);
                await SendAllAsync(ChannelMembers(world, session), 10, Pw(dress ? 5u : 6u).U32(session.SessionId).CStr(text).ToArray());
                break;
            }
            case "list" when p.Length >= 5:
            {
                byte a = p[4], b = p.Length >= 6 ? p[5] : (byte)0;
                var keys = ShopListKeys(k, world.Catalog, a, b);
                if (dress)
                {
                    var w = Pw(6);
                    foreach (var key in keys) w.U32(key);
                    await SendPacketAsync(session, 10, w.ToArray());
                }
                else
                {
                    var w = Pw(7).U8(Math.Min(keys.Count, 255));
                    foreach (var key in keys.Take(255)) w.U32(key);
                    await SendPacketAsync(session, 10, w.ToArray());
                }
                break;
            }
            case "price" when p.Length >= 8:
            {
                uint key = Key();
                if (!world.Catalog.TryGetByKey(key, out var item, out var card)) { await Err(ShopErr.NotExist); break; }
                if (!ShopSells(k, world.Catalog, item, card)) { await Err(ShopErr.NotHandled); break; }
                uint price = ShopPrice(world, world.Tuning, key, item, card);
                var w = Pw(dress ? 7u : 8u).U32(key).U32(price).U32(ShopStock);
                if (dress) w.U8(0); // soldOut
                await SendPacketAsync(session, 10, w.ToArray());
                break;
            }
            case "used" when p.Length >= 8:
            {
                uint key = Key();
                if (!world.Catalog.TryGetByKey(key, out var item, out var card)) { await Err(ShopErr.NotExist); break; }
                var rules = world.Tuning;
                uint price = ShopPrice(world, rules, key, item, card);
                await SendPacketAsync(session, 10, Pw(dress ? 8u : 11u).U32(key).U32(UsedPrice(price, rules)).ToArray());
                break;
            }
            case "buy" when p.Length >= 8:
                await ShopBuyAsync(session, k, Key(), repo, world, Err);
                break;
            case "sell" when p.Length >= 5:
                await ShopSellAsync(session, k, p[4], repo, world, Err);
                break;
            case "mute" or "unmute":
                if (IsOperator(session))
                {
                    uint o = action == "mute" ? (dress ? 11u : 4u) : (dress ? 12u : 5u);
                    await SendAllAsync(ChannelMembers(world, session), 10, Op(o));
                }
                break;
            case "channel" when p.Length >= 5:
            {
                await ChangeChannelAsync(session, world, p[4]);
                break;
            }
            default:
                Console.WriteLine($"    [Unhandled Shop op] {k} op={op} len={p.Length}");
                break;
        }
    }

    private static async Task ShopBuyAsync(ClientSession session, ShopKind k, uint key, GameRepository repo, WorldState world, Func<ShopErr, Task> err)
    {
        var av = session.Avatar!;
        if (!world.Catalog.TryGetByKey(key, out var item, out var card)) { await err(ShopErr.NotExist); return; }
        if (!ShopSells(k, world.Catalog, item, card)) { await err(ShopErr.NotHandled); return; }

        var bag = LoadBag(av.Id, repo);
        int slot = (key >> 16) is 3 or 4
            ? Array.FindLastIndex(bag, b => b is null)
            : Array.FindIndex(bag, b => b is null);
        if (slot < 0) { await err(ShopErr.BagFull); return; }
        var rules = world.Tuning;
        if (card is not null && bag.Count(b => b?.ItemId == key) >= rules.ShopSameCardLimit) { await err(ShopErr.TooMany); return; }

        uint price = ShopPrice(world, rules, key, item, card);
        string name = item?.Name ?? card!.Name;
        var (ok, newGp, newFp) = repo.AdjustPoints(av.Id, -(int)price, 0, $"Buy {name} ({k})");
        if (!ok) { await err(ShopErr.NoGp); return; }

        repo.AddAvatarItem(av.Id, key, pos: slot, subType: (int)(key >> 16), isEquipped: false);
        session.Avatar = SyncBagAndEquipBlobs(av with { Gp = newGp, Fp = newFp }, repo);
        Console.WriteLine($"    -> {k} Buy OK: key=0x{key:X} '{name}' {price}GP slot={slot} newGP={newGp}");

        byte[] pkt = IsDressLayout(k)
            ? Pw(9).U32(key).U32(price).U32(newGp).U8(slot).ToArray()
            : Pw(10).U32(newGp).U32(key).U32(price).U8(slot).ToArray();
        await SendPacketAsync(session, 10, pkt);
    }

    private static async Task ShopSellAsync(ClientSession session, ShopKind k, byte slot, GameRepository repo, WorldState world, Func<ShopErr, Task> err)
    {
        var av = session.Avatar!;
        var bag = LoadBag(av.Id, repo);
        if (slot >= BagSlots || bag[slot] is not { } row) { await err(ShopErr.NotOwned); return; }
        if (row.IsEquipped) { await err(ShopErr.Equipped); return; }

        uint key = row.ItemId;
        world.Catalog.TryGetByKey(key, out var item, out var card);
        bool sellable = k switch
        {
            ShopKind.Card => key >> 16 is 3 or 4,
            ShopKind.Hair => item?.SubType == 3,
            _ => key >> 16 == 1 && item is not null && item.SubType != 3,
        };
        if (!sellable) { await err(ShopErr.CannotSell); return; }

        var rules = world.Tuning;
        uint price = ShopPrice(world, rules, key, item, card);
        uint used = UsedPrice(price, rules);
        repo.RemoveAvatarItemById(row.Id);
        var (ok, newGp, newFp) = repo.AdjustPoints(av.Id, (int)used, 0, $"Sell 0x{key:X} ({k})");
        session.Avatar = SyncBagAndEquipBlobs(av with { Gp = ok ? newGp : av.Gp, Fp = ok ? newFp : av.Fp }, repo);
        Console.WriteLine($"    -> {k} Sell OK: key=0x{key:X} slot={slot} +{used}GP newGP={session.Avatar.Gp}");

        byte[] pkt = IsDressLayout(k)
            ? Pw(10).U32(key).U32(used).U32(session.Avatar.Gp).U8(slot).ToArray()
            : Pw(9).U32(session.Avatar.Gp).U32(key).U32(used).U8(slot).ToArray();
        await SendPacketAsync(session, 10, pkt);
    }
}
