namespace FourLeafServer;

/// <summary>FP 교환의 결과. Traded 가 false 면 확인을 묻거나 거절한 것이다.</summary>
internal sealed record ExchangeReply(string Answer, bool Ready = false, bool Traded = false, uint Gp = 0, ushort Fp = 0);

/// <summary>
/// FP 교환소. "/교환"으로 목록을 보고 "/교환 2"를 두 번 입력하면 FP 를 GP 나 옷·카드로 바꾼다. 원래 상점 창은 GP 값만 다루므로 채팅 명령으로 한다.
/// 클라는 가방을 아바타를 고를 때 한 번만 받으므로 아이템은 선물처럼 item_gifts 에 두었다가 다음에 접속할 때 가방에 넣는다(보낸 이름이 빈 글).
/// </summary>
public static partial class Program
{
    private const string ExchangeCommand = "/교환";

    private static bool ExchangeCommandHandled(ClientSession session, string text, WorldState world)
    {
        text = text.Trim();
        if (text is "/교환소" or "/FP교환" or "/fp교환") text = ExchangeCommand;
        if (!text.StartsWith(ExchangeCommand, StringComparison.Ordinal)) return false;
        string rest = text[ExchangeCommand.Length..];
        if (rest.Length > 0 && !char.IsWhiteSpace(rest[0]) && !char.IsAsciiDigit(rest[0])) return false; // "/교환하실 분" 같은 보통 글
        if (session.Avatar is not { } av || world.Repo is not { } repo) return true;
        _ = SafeNoticeAsync(session, "FP 교환소", Exchange(session, av, rest.Trim().TrimEnd('번').Trim(), repo, world, DateTimeOffset.UtcNow));
        return true;
    }

    internal static string Exchange(ClientSession session, AvatarRecord av, string typed, GameRepository repo, WorldState world, DateTimeOffset now)
    {
        var asked = session.ExchangeAsk;
        session.ExchangeAsk = null;
        var goods = repo.ListFpGoods().FindAll(g => g.On && (g.ItemKey == 0 || world.Catalog.TryGetByKey(g.ItemKey, out _, out _)));
        if (goods.Count == 0) return "지금은 바꿀 수 있는 상품이 없습니다.";
        if (typed.Length == 0)
        {
            var lines = new List<string> { $"내 FP : {av.Fp:N0}" };
            lines.AddRange(goods.Select((g, i) => $"{i + 1}. {FpGoodsName(g, world.Catalog)} : {g.PriceText}"));
            lines.Add("/교환 번호 로 바꿉니다. 예: /교환 1");
            return string.Join('\n', lines);
        }
        if (!int.TryParse(typed, out int no) || no < 1 || no > goods.Count) return $"번호를 1 ~ {goods.Count} 가운데 고르세요. 목록은 /교환 을 입력하면 봅니다.";
        var pick = goods[no - 1];
        // 그 사이 운영자가 목록이나 값을 바꿨으면 다시 묻는다
        bool again = asked is { } a && a.Goods == pick with { Traded = 0 } && a.Until > now;
        var reply = repo.ExchangeFp(av, pick, world.Catalog, now, trade: again);
        if (reply.Ready) session.ExchangeAsk = (pick with { Traded = 0 }, now.AddMinutes(1));
        if (reply.Traded)
        {
            if (session.Avatar is { } current) session.Avatar = current with { Gp = reply.Gp, Fp = reply.Fp }; // 그 사이 장착 등이 바뀌었을 수 있으므로 포인트만 옮긴다
            Console.WriteLine($"[FP 교환] '{session.AccountId}' {av.Name}: {FpGoodsName(pick, world.Catalog)} -{pick.Fp} FP");
        }
        return reply.Answer;
    }

    private static string FpGoodsName(AdminFpGoods g, ItemCatalog catalog) => g.ItemKey == 0 ? $"{g.Gp:N0} GP" : GoodsName(g.ItemKey, catalog);

    private static AdminResponse HandleFpGoodsAdmin(AdminRequest req, GameRepository repo, WorldState world)
    {
        if (req.Cmd == "fpGoods") return new(true) { FpGoods = repo.ListFpGoods().ConvertAll(g => g with { Name = FpGoodsName(g, world.Catalog) }) };
        if (req.FpGoods is not { } g) return Fail("상품을 고르세요.");
        if (req.Cmd == "deleteFpGoods")
        {
            if (repo.ListFpGoods().Find(x => x.Id == g.Id) is not { } old || !repo.DeleteFpGoods(g.Id)) return Fail("이미 지워진 상품입니다.");
            Console.WriteLine($"[Admin] FP 상품 삭제: {FpGoodsName(old, world.Catalog)}");
            return Done($"FP 상품을 지웠습니다: {FpGoodsName(old, world.Catalog)}, {old.PriceText}");
        }
        if (g.Gp > 0 == g.ItemKey > 0) return Fail("GP나 아이템 가운데 하나를 정하세요.");
        if (g.Gp is < 0 or > MaxGiftGp) return Fail($"GP 는 1 ~ {MaxGiftGp:N0} 이어야 합니다.");
        if (g.ItemKey != 0 && !world.Catalog.TryGetByKey(g.ItemKey, out _, out _)) return Fail("없는 상품입니다.");
        if (g.Fp is < 1 or > ushort.MaxValue) return Fail("FP 는 1 ~ 65,535 이어야 합니다.");
        if (g.Daily is < 0 or > AdminFpGoods.MaxDaily) return Fail($"하루에 바꿀 수 있는 횟수는 0 ~ {AdminFpGoods.MaxDaily} 이어야 합니다.");
        if (repo.SaveFpGoods(g) is { } problem) return Fail(problem);
        string what = $"{FpGoodsName(g, world.Catalog)}, {g.PriceText}{(g.On ? "" : ", 쉬는 중")}";
        Console.WriteLine($"[Admin] FP 상품 {(g.Id == 0 ? "추가" : "수정")}: {what}");
        return Done((g.Id == 0 ? "FP 상품을 추가했습니다: " : "FP 상품을 고쳤습니다: ") + what);
    }
}

public sealed partial class GameRepository
{
    /// <summary>처음 상품. DB 에 처음 한 번만 넣으므로 운영자가 지운 것이 되살아나지 않는다.</summary>
    internal static readonly AdminFpGoods[] FirstFpGoods = [new(0, 1000, 0, 100, 1), new(0, 5000, 0, 400, 1), new(0, 0, 0x30087, 600, 1)]; // 마지막은 흑태자 카드

    private void SeedFpGoods() => _db.Transaction(() =>
    {
        if (_db.Query("SELECT name FROM meta WHERE name = 'fp_goods';").Count > 0) return false;
        foreach (var g in FirstFpGoods) InsertFpGoods(g);
        _db.Execute("INSERT INTO meta (name, value) VALUES ('fp_goods', '1');");
        return true;
    });

    private void InsertFpGoods(AdminFpGoods g)
        => _db.Execute("INSERT INTO fp_goods (gp, item_key, fp, daily, is_on) VALUES (?, ?, ?, ?, ?);", g.Gp, (long)g.ItemKey, g.Fp, g.Daily, g.On);

    internal List<AdminFpGoods> ListFpGoods()
        => _db.Query("SELECT * FROM fp_goods ORDER BY id;").ConvertAll(r => new AdminFpGoods(Convert.ToInt64(r["id"]), Convert.ToInt64(r["gp"]), (uint)Convert.ToInt64(r["item_key"]),
            Convert.ToInt32(r["fp"]), Convert.ToInt32(r["daily"]), Convert.ToInt32(r["is_on"]) != 0) { Traded = Convert.ToInt32(r["traded"]) });

    /// <summary>Id 가 0 이면 더하고 아니면 고친다. 할 수 없으면 이유를 돌려준다.</summary>
    internal string? SaveFpGoods(AdminFpGoods g) => _db.Transaction(() =>
    {
        var all = ListFpGoods();
        if (all.Exists(x => x.Id != g.Id && x.Gp == g.Gp && x.ItemKey == g.ItemKey)) return "같은 상품이 이미 있습니다. 목록에서 골라 고치세요.";
        if (g.Id == 0)
        {
            if (all.Count >= AdminFpGoods.MaxCount) return $"FP 상품은 {AdminFpGoods.MaxCount}개까지 둘 수 있습니다.";
            InsertFpGoods(g);
            return null;
        }
        if (!all.Exists(x => x.Id == g.Id)) return "이미 지워진 상품입니다.";
        _db.Execute("UPDATE fp_goods SET gp = ?, item_key = ?, fp = ?, daily = ?, is_on = ? WHERE id = ?;", g.Gp, (long)g.ItemKey, g.Fp, g.Daily, g.On, g.Id);
        return null;
    });

    internal bool DeleteFpGoods(long id) => _db.Transaction(() =>
    {
        if (_db.Query("SELECT id FROM fp_goods WHERE id = ?;", id).Count == 0) return false;
        _db.Execute("DELETE FROM fp_goods WHERE id = ?;", id);
        return true;
    });

    /// <summary>바꿀 수 있는지 보고, trade 면 바꾼다. 아니면 확인을 묻는다.</summary>
    internal ExchangeReply ExchangeFp(AvatarRecord av, AdminFpGoods g, ItemCatalog catalog, DateTimeOffset now, bool trade) => _db.Transaction(() =>
    {
        string day = Program.KstDay(now), goods = g.ItemKey == 0 ? $"{g.Gp:N0} GP" : Program.GoodsName(g.ItemKey, catalog);
        if (_db.Query("SELECT gp, fp, char_id FROM avatars WHERE id = ? AND account_id = ?;", av.Id, av.AccountId).SingleOrDefault() is not { } me) return new ExchangeReply("아바타를 찾지 못했습니다.");
        if (_db.Query("SELECT id FROM fp_goods WHERE id = ? AND gp = ? AND item_key = ? AND fp = ? AND is_on = 1;", g.Id, g.Gp, (long)g.ItemKey, g.Fp).Count == 0)
            return new("상품이 바뀌었습니다. /교환 을 입력해 다시 보세요.");
        int fp = Convert.ToInt32(me["fp"]);
        if (fp < g.Fp) return new($"FP가 모자랍니다. {g.Fp:N0} FP가 필요하고 지금은 {fp:N0} FP입니다.");
        if (Convert.ToInt64(me["gp"]) + g.Gp > MaxGp) return new("GP가 한도에 닿아 더 받을 수 없습니다.");
        var used = _db.Query("SELECT day, times FROM fp_trades WHERE goods_id = ? AND account_id = ?;", g.Id, av.AccountId).SingleOrDefault();
        int times = used is not null && (string)used["day"]! == day ? Convert.ToInt32(used["times"]) : 0;
        if (g.Daily > 0 && times >= g.Daily) return new($"이 상품은 하루에 {g.Daily}번만 바꿀 수 있습니다. 내일 다시 해 주세요.");
        if (g.ItemKey != 0)
        {
            bool female = (Convert.ToInt32(me["char_id"]) & 0x80) != 0;
            catalog.TryGetByKey(g.ItemKey, out var item, out _);
            if (item is { Gender: 1 or 2 } && item.Gender == 2 != female) return new($"내 아바타는 입을 수 없는 {(female ? "남자" : "여자")} 옷입니다.");
            if (_db.Query("SELECT id FROM item_gifts WHERE to_avatar = ? AND placed = 0;", av.Id).Count >= Program.MaxWaitingItems)
                return new("받을 아이템이 많이 쌓여 있습니다. 가방을 비우고 다시 접속한 뒤에 해 주세요.");
        }
        if (!trade) return new($"{goods}{(g.ItemKey == 0 ? "를" : Program.Particle(goods))} {g.Fp:N0} FP로 바꿉니다.\n바꾼 뒤에는 되돌릴 수 없습니다.\n바꾸려면 같은 명령을 한 번 더 입력하세요.", Ready: true);

        var (ok, newGp, newFp) = AdjustPointsCore(av.Id, (int)g.Gp, -g.Fp, g.ItemKey == 0 ? "Exchange GP" : $"Exchange 0x{g.ItemKey:X}");
        if (!ok) return new("바꾸지 못했습니다. 잠시 뒤에 다시 해 주세요.");
        _db.Execute("INSERT OR REPLACE INTO fp_trades (goods_id, account_id, day, times) VALUES (?, ?, ?, ?);", g.Id, av.AccountId, day, times + 1);
        _db.Execute("UPDATE fp_goods SET traded = traded + 1 WHERE id = ?;", g.Id);
        if (g.ItemKey != 0) _db.Execute("INSERT INTO item_gifts (day, from_account, from_name, to_avatar, item_key) VALUES (?, NULL, '', ?, ?);", day, av.Id, (long)g.ItemKey);
        return new(g.ItemKey == 0 ? $"{g.Fp:N0} FP를 {goods}로 바꿨습니다.\n남은 FP는 {newFp:N0}입니다."
            : $"{g.Fp:N0} FP로 {goods}{Program.Particle(goods)} 받았습니다.\n다음에 접속하면 가방에 들어갑니다.\n남은 FP는 {newFp:N0}입니다.", Traded: true, Gp: newGp, Fp: newFp);
    });
}
