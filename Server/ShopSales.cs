namespace FourLeafServer;

/// <summary>
/// 상점 할인. 정한 기간이나 요일에 상점의 사는 값을 내린다. 겹치면 가장 많이 내리는 것 하나만 쓴다.
/// 파는 값은 그대로 두고 할인한 값이 파는 값보다 싸지지 않게 하므로, 싸게 사서 비싸게 되팔 수 없다(할인이 끝난 뒤에 팔아도 같다).
/// </summary>
public static partial class Program
{
    internal static int SalePercent(WorldState world, ShopKind shop, DateTimeOffset now)
        => world.Sales.Where(s => (s.Shop.Length == 0 || s.Shop == shop.ToString()) && s.Applies(now)).Select(s => s.Percent).DefaultIfEmpty(0).Max();

    internal static uint SalePrice(uint price, int percent, ServerTuning tuning)
        => percent <= 0 ? price : Math.Max(ShopRules.UsedPrice(price, tuning), (uint)((price * (100L - percent) + 99) / 100));

    /// <summary>상점에 들어온 사람에게 채팅 한 줄로 알린다.</summary>
    private static void TellSale(ClientSession session, ShopKind shop, WorldState world)
    {
        if (SalePercent(world, shop, DateTimeOffset.UtcNow) is > 0 and var percent) TellLines(session, world, $"[할인] {ShopRules.NameOf(shop)} {percent}% 할인 중입니다.");
    }

    /// <summary>오늘의 할인. 다른 소식으로 안내 창이 뜰 때 한 줄로 붙이고, 이것만으로 창을 띄우지는 않는다.</summary>
    private static string? UntoldSale(ClientSession session, WorldState world, DateTimeOffset now)
    {
        var sales = world.Sales.Where(s => s.Applies(now)).ToList();
        string day = KstDay(now);
        if (sales.Count == 0 || session.SaleDay == day) return null;
        session.SaleDay = day;
        var best = sales.GroupBy(s => s.Shop).Select(g => (Shop: g.Key, Percent: g.Max(s => s.Percent))).ToList();
        if (best.Find(b => b.Shop.Length == 0) is { Percent: > 0 } all) best = [all, .. best.Where(b => b.Shop.Length > 0 && b.Percent > all.Percent)];
        return "상점 할인: " + string.Join(", ", best.Select(b => $"{SaleShopName(b.Shop)} {b.Percent}%"));
    }

    private static string SaleShopName(string shop) => shop.Length == 0 ? "모든 상점" : Enum.TryParse<ShopKind>(shop, out var kind) ? ShopRules.NameOf(kind) : shop;

    private static AdminResponse HandleSaleAdmin(AdminRequest req, GameRepository repo, WorldState world)
    {
        var now = DateTimeOffset.UtcNow;
        if (req.Cmd == "sales") return new(true) { Sales = repo.ListSales() };
        if (req.Sale is not { } sale) return Fail("할인을 고르세요.");
        if (req.Cmd == "deleteSale")
        {
            var old = repo.ListSales().Find(s => s.Id == sale.Id);
            if (old is null || !repo.DeleteSale(sale.Id)) return Fail("이미 지워진 할인입니다.");
            world.Sales = repo.ListSales();
            Console.WriteLine($"[Admin] 할인 삭제: {SaleShopName(old.Shop)} {old.Percent}%");
            return Done($"할인을 지웠습니다: {SaleShopName(old.Shop)} {old.Percent}%, {old.WhenText}");
        }
        static DateTimeOffset? Second(DateTimeOffset? at) => at is { } t ? DateTimeOffset.FromUnixTimeSeconds(t.ToUnixTimeSeconds()) : null;
        sale = sale with { Id = 0, Shop = sale.Shop ?? "", StartAt = Second(sale.StartAt), EndAt = Second(sale.EndAt) };
        if (sale.Shop.Length > 0 && (!Enum.TryParse<ShopKind>(sale.Shop, out var shop) || ShopRules.NameOf(shop).Length == 0 || shop.ToString() != sale.Shop)) return Fail("상점을 고르세요.");
        if (sale.Percent is < AdminShopSale.MinPercent or > AdminShopSale.MaxPercent) return Fail($"할인율은 {AdminShopSale.MinPercent} ~ {AdminShopSale.MaxPercent}% 이어야 합니다.");
        if (sale.Days is < 0 or > AdminShopSale.AllDays) return Fail("요일을 고르세요.");
        if (sale.Days == 0 && sale.EndAt is null) return Fail("요일을 고르거나 끝나는 시각을 정하세요.");
        if (sale.EndAt <= now || sale.EndAt <= sale.StartAt) return Fail("끝나는 시각은 시작 시각과 지금보다 뒤여야 합니다.");
        if (repo.AddSale(sale, now) is { } problem) return Fail(problem);
        world.Sales = repo.ListSales();
        string text = $"{SaleShopName(sale.Shop)} {sale.Percent}%, {sale.WhenText}";
        Console.WriteLine($"[Admin] 할인: {text}");
        int most = 100 - world.Tuning.ShopBuybackPercent;
        return Done($"할인을 정했습니다: {text}" + (sale.Percent > most ? $"\n중고 매입 비율이 {world.Tuning.ShopBuybackPercent}%라서 실제로는 {most}%까지만 내려갑니다." : ""));
    }
}

public sealed partial class GameRepository
{
    internal List<AdminShopSale> ListSales()
    {
        static DateTimeOffset? T(object? v) => v is null or DBNull ? null : DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(v));
        return _db.Query("SELECT * FROM shop_sales ORDER BY id;").ConvertAll(r =>
            new AdminShopSale(Convert.ToInt64(r["id"]), (string)r["shop"]!, Convert.ToInt32(r["percent"]), Convert.ToInt32(r["days"]), T(r["start_at"]), T(r["end_at"])));
    }

    /// <summary>할인을 더한다. 끝난 할인은 이때 지운다.</summary>
    internal string? AddSale(AdminShopSale s, DateTimeOffset now) => _db.Transaction(() =>
    {
        _db.Execute("DELETE FROM shop_sales WHERE end_at <= ?;", now.ToUnixTimeSeconds());
        if (_db.Query("SELECT id FROM shop_sales;").Count >= AdminShopSale.MaxCount) return $"할인은 {AdminShopSale.MaxCount}개까지 둘 수 있습니다. 쓰지 않는 할인을 지우세요.";
        _db.Execute("INSERT INTO shop_sales (shop, percent, days, start_at, end_at) VALUES (?, ?, ?, ?, ?);", s.Shop, s.Percent, s.Days, s.StartAt?.ToUnixTimeSeconds(), s.EndAt?.ToUnixTimeSeconds());
        return null;
    });

    internal bool DeleteSale(long id) => _db.Transaction(() =>
    {
        if (_db.Query("SELECT id FROM shop_sales WHERE id = ?;", id).Count == 0) return false;
        _db.Execute("DELETE FROM shop_sales WHERE id = ?;", id);
        return true;
    });
}
