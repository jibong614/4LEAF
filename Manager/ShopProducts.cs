using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using FourLeafServer;

namespace FourLeafManager;

/// <summary>상품 가격표의 한 줄. PriceText 가 비어 있으면 기본 GP(계산 규칙)로 판다.</summary>
internal sealed class ShopProduct
{
    public required uint Key { get; init; }
    public required string Name { get; init; }
    public required string Kind { get; init; }
    public required string Shop { get; init; }
    public uint? DefaultGp { get; init; }
    public string PriceText { get; set; } = "";
    public string KeyText => $"0x{Key:X}";
    public bool IsCustom => PriceText.Trim().Length > 0;

    /// <summary>적용 GP 칸을 읽는다. 빈칸이면 gp 는 null.</summary>
    public bool TryPrice(out int? gp)
    {
        gp = null;
        if (!IsCustom) return true;
        if (!int.TryParse(PriceText, NumberStyles.AllowThousands | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
                CultureInfo.InvariantCulture, out int value) || value is < 1 or > ShopProducts.MaxPrice) return false;
        gp = value;
        return true;
    }

    public bool Matches(string text) => Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
        Kind.Contains(text, StringComparison.CurrentCultureIgnoreCase) || Shop.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
        KeyText.Equals(text, StringComparison.OrdinalIgnoreCase) || Key.ToString(CultureInfo.InvariantCulture) == text;
}

internal static class ShopProducts
{
    public const int MaxPrice = 2_000_000_000;

    private static readonly (ShopKind Kind, string Name)[] Shops =
    [
        (ShopKind.Dress, "드레스샵 클래식"), (ShopKind.Dress2, "드레스샵 모던"), (ShopKind.Accessory, "액세서리샵"),
        (ShopKind.Hair, "헤어샵"), (ShopKind.Card, "카드샵"),
    ];

    // DSItemInfo 의 부위 번호
    private static readonly string[] Parts = ["", "몸", "표정", "머리", "모자", "상의", "하의", "신발", "무기", "장식"];

    /// <summary>
    /// 상점에서 파는 모든 상품과 저장된 가격. 게임 폴더를 읽지 못하거나 품목표에 없는 상품이어도 저장된 가격은 줄로 남긴다.
    /// </summary>
    public static List<ShopProduct> Load(string clientDirectory, IReadOnlyDictionary<uint, int>? saved, ServerTuning tuning)
    {
        var catalog = ReadCatalog(Path.Combine(clientDirectory, "DBInfo.pak"));
        var keys = catalog.AllItems.Select(i => i.Key).Concat(catalog.AllCards.Select(c => c.Key)).ToHashSet();
        var rows = new List<ShopProduct>();
        foreach (uint key in keys.Union(saved?.Keys ?? []).OrderBy(k => k))
        {
            catalog.TryGetByKey(key, out var item, out var card);
            string shops = string.Join(", ", Shops.Where(s => ShopRules.ShopSells(s.Kind, catalog, item, card)).Select(s => s.Name));
            int price = 0;
            bool custom = saved is not null && saved.TryGetValue(key, out price);
            if (shops.Length == 0 && !custom) continue; // 몸·표정처럼 팔지 않는 품목
            rows.Add(new ShopProduct
            {
                Key = key,
                Name = item?.Name ?? card?.Name ?? "알 수 없는 상품",
                Kind = card is not null ? (card.SubType == 0 ? "일반 카드" : "고급 카드")
                    : item is null ? "—" : item.SubType < Parts.Length ? Parts[item.SubType] : $"부위 {item.SubType}",
                Shop = shops.Length > 0 ? shops : "—",
                DefaultGp = item is not null ? ShopRules.PriceOf(item, tuning) : card is not null ? ShopRules.PriceOf(card, tuning) : null,
                PriceText = custom ? price.ToString(CultureInfo.InvariantCulture) : "",
            });
        }
        return rows;
    }

    private static ItemCatalog ReadCatalog(string path)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { return ItemCatalog.LoadFromPak(path, Encoding.GetEncoding(949)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return new(); }
    }
}
