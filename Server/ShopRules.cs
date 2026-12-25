using System.Runtime.CompilerServices;

namespace FourLeafServer;

public enum ShopKind { None, Dress, Dress2, Accessory, Hair, Card }

/// <summary>상점 진열과 기본 가격 규칙. 관리 프로그램의 상품 가격표도 이 규칙으로 기본 GP 를 보여 준다.</summary>
public static class ShopRules
{
    // DSItemInfo/CSItemInfo 에는 가격·재고·시리즈 필드가 없다 → 서버 규칙으로 정한다.

    private static readonly uint[] TypeBasePrice = [0, 2000, 500, 700, 800, 1200, 1000, 600, 1500, 500];

    public static uint PriceOf(CatalogItem i, ServerTuning tuning)
    {
        uint basePrice = i.SubType < TypeBasePrice.Length ? TypeBasePrice[i.SubType] : 800;
        return (uint)(basePrice * (long)tuning.ShopClothingBasePercent / 100
            + (i.ItemId % 5) * (long)tuning.ShopClothingVariantGp);
    }

    public static uint PriceOf(CatalogCard c, ServerTuning tuning)
    {
        int basePrice = c.SubType == 0 ? tuning.ShopBasicCardGp : tuning.ShopOtherCardGp;
        return (uint)Math.Min(2_000_000_000L, basePrice + Math.Max(0, (int)c.Summon) * (long)tuning.ShopCardSummonGp
            + (c.CardId % 5) * (long)tuning.ShopCardVariantGp);
    }

    public static uint UsedPrice(uint price, ServerTuning tuning)
        => (uint)(price * (long)tuning.ShopBuybackPercent / 100);

    public const uint ShopStock = 99;

    // DSItemInfo 의 부위 번호
    private static readonly string[] Parts = ["", "몸", "표정", "머리", "모자", "상의", "하의", "신발", "무기", "장식"];

    /// <summary>관리 화면에 보이는 품목 종류. 품목표에 없으면 "—".</summary>
    public static string KindOf(CatalogItem? item, CatalogCard? card)
        => card is not null ? (card.SubType == 0 ? "일반 카드" : "고급 카드")
            : item is null ? "—" : item.SubType < Parts.Length ? Parts[item.SubType] : $"부위 {item.SubType}";

    public static string NameOf(ShopKind kind) => kind switch
    {
        ShopKind.Dress => "드레스샵 클래식",
        ShopKind.Dress2 => "드레스샵 모던",
        ShopKind.Accessory => "액세서리샵",
        ShopKind.Hair => "헤어샵",
        ShopKind.Card => "카드샵",
        _ => "",
    };

    public static string GenderOf(CatalogItem? item) => item?.Gender switch { 1 => "남", 2 => "여", _ => "" };

    /// <summary>시리즈 코드 진열 순서 (클라 버튼 순). 의상은 클래식 8 + 모던 4 시리즈에 같은 부위 아이템을 돌려 나눈다.</summary>
    public static readonly int[] DressClassicSeries = [1, 2, 3, 4, 5, 6, 10, 12];
    public static readonly int[] DressModernSeries = [7, 8, 9, 11];
    public static readonly int[] AllDressSeries = [.. DressClassicSeries, .. DressModernSeries];
    public static readonly int[] HairSeries = [1, 7, 8, 9, 12, 11];
    // 원본 진열표가 없는 항목은 기존 순서를 유지하고, 이름으로 구분할 수 있는 묶음은 같은 탭에 둔다.
    public static int ShopSeries(CatalogItem item, int index)
    {
        string name = item.Name;
        if (name.StartsWith("교복")) return 8;
        if (name.StartsWith("산타") || name.StartsWith("루돌프") || name.Contains("성탄") || name.StartsWith("축구유니폼")) return 11;
        string prefix = name.Split(' ', 2)[0];
        if (prefix is "칼린츠" or "페르난" or "로프마" or "아도라" or "쥬클레시아" or "첼시" or "카를로스" or "리엔") return 12;
        if (item.SubType == 3) return HairSeries[index % HairSeries.Length];
        if (prefix is "드라우프닐" or "카자" or "로빈" or "기쉬네" or "흑태자") return 1;
        if (prefix is "경찰" or "의사" or "간호사" or "요리사" or "군인") return 9;
        return AllDressSeries[index % AllDressSeries.Length];
    }

    public static int AccessoryTab(CatalogItem item)
    {
        if (item.SubType == 8) return 17;
        string name = item.Name;
        if (name.Contains("축구") || name.Contains("야구") || name.Contains("테니스") || name.Contains("농구")) return 15;
        if (name.Contains("산타") || name.Contains("루돌프") || name.Contains("성탄") || name.Contains("연등") ||
            name.Contains("성년축하") || name.Contains("태극기") || name.Contains("윷가락") || name.StartsWith("제기")) return 11;
        if (name.Contains("학생") || name.Contains("가방") || name.Contains("교복") || name.Contains("책") || name.Contains("연필")) return 14;
        if (name.Contains("인형") || name.Contains("우산") || name.Contains("마스크") || name.Contains("담뱃대")) return 13;
        return 16;
    }

    public sealed class ShopData
    {
        public readonly Dictionary<uint, int> IndexInType = new();
        public readonly Dictionary<byte, List<CatalogItem>> ByType = new();

        public ShopData(ItemCatalog catalog)
        {
            foreach (var g in catalog.AllItems.Where(i => i.ItemId != 0 && i.Name != "무효 아이템").GroupBy(i => i.SubType))
            {
                var list = g.OrderBy(i => i.ItemId).ToList();
                ByType[g.Key] = list;
                for (int k = 0; k < list.Count; k++) IndexInType[list[k].ItemId] = k;
            }
        }

        public List<CatalogItem> Type(byte t) => ByType.TryGetValue(t, out var l) ? l : [];
    }

    private static readonly ConditionalWeakTable<ItemCatalog, ShopData> ShopDataCache = new();
    public static ShopData ShopDataOf(ItemCatalog c) => ShopDataCache.GetValue(c, cat => new ShopData(cat));

    /// <summary>상점이 그 아이템을 취급하는가.</summary>
    public static bool ShopSells(ShopKind k, ItemCatalog catalog, CatalogItem? item, CatalogCard? card)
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
}
