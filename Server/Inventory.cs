using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace FourLeafServer;

/// <summary>
/// 가방(마법가방) 35칸과 장착 목록.
/// 클라 구조(4Leaf.dll 분석):
///   가방 160B = [u32 0][35 x u32 아이템 키][16B]. 키 = (class &lt;&lt; 16) | id, class 1 = 의상(DSItemInfo), 3/4 = 카드(CSItemInfo).
///   아바타 +0x1C = u16 x 16 장착 의상 id 목록(앞에서부터, 위치 의미 없음).
///   장착 마스크 = 35비트(5B), bit i = 가방 슬롯 i 장착. Ch1 op7(상점) / Ch3 op7(마법가방 적용)으로 온다.
/// DB: avatar_items.item_id = 키, pos = 슬롯(0..34, 고정), sub_type = class.
/// </summary>
public static partial class Program
{
    internal const int BagSlots = 35;
    internal const int MaxEquipped = 16;

    /// <summary>가방을 슬롯 배열로 읽고, 구버전 행(class 없는 id, 중복 pos)을 정규화해 저장한다.</summary>
    internal static AvatarItemRecord?[] LoadBag(long avatarId, GameRepository repo)
    {
        var bag = new AvatarItemRecord?[BagSlots];
        var unplaced = new List<AvatarItemRecord>();
        foreach (var it in repo.GetAvatarItems(avatarId))
        {
            uint key = it.ItemId < 0x10000 ? 0x10000u | it.ItemId : it.ItemId;
            var norm = it with { ItemId = key, SubType = (int)(key >> 16) };
            if (it.Pos >= 0 && it.Pos < BagSlots && bag[it.Pos] is null)
            {
                bag[it.Pos] = norm;
                if (norm.ItemId != it.ItemId || norm.SubType != it.SubType)
                    repo.UpdateItemSlot(it.Id, norm.ItemId, it.Pos, norm.SubType);
            }
            else unplaced.Add(norm);
        }
        foreach (var it in unplaced)
        {
            int slot = Array.FindIndex(bag, b => b is null);
            if (slot < 0) break; // 35칸 초과분은 보이지 않는다
            bag[slot] = it with { Pos = slot };
            repo.UpdateItemSlot(it.Id, it.ItemId, slot, it.SubType);
        }
        return bag;
    }

    /// <summary>
    /// 구버전 avatar_cards 행을 가방으로 옮긴다(카드도 가방 35칸에 키 0x30000|id 로 들어가야 주사위 대기실에서 고를 수 있다).
    /// 카탈로그에 없는 카드와 가방에 자리가 없는 분량은 그대로 둔다.
    /// </summary>
    internal static void MigrateLegacyCards(long avatarId, GameRepository repo, ItemCatalog catalog)
    {
        var cards = repo.GetAvatarCards(avatarId);
        if (cards.Count == 0) return;
        var bag = LoadBag(avatarId, repo);
        foreach (var c in cards)
        {
            if (!catalog.TryGetCard(c.CardId, out var info)) continue;
            int left = c.Quantity;
            while (left > 0)
            {
                int slot = Array.FindIndex(bag, b => b is null);
                if (slot < 0) break;
                long rowId = repo.AddAvatarItem(avatarId, info.Key, slot, (int)(info.Key >> 16));
                bag[slot] = new AvatarItemRecord(rowId, avatarId, info.Key, slot, (int)(info.Key >> 16), false);
                left--;
            }
            if (left != c.Quantity)
            {
                repo.SetAvatarCardQuantity(c.Id, left);
                Console.WriteLine($"    -> Legacy card {c.CardId} x{c.Quantity - left} moved to bag (avatar={avatarId})");
            }
        }
    }

    internal static byte[] BuildBagBlob(AvatarItemRecord?[] bag)
    {
        var extra = new byte[160];
        for (int i = 0; i < BagSlots; i++)
            if (bag[i] is { } it) BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(4 + i * 4, 4), it.ItemId);
        return extra;
    }

    internal static byte[] BuildEquipBlob(AvatarItemRecord?[] bag)
    {
        var equip = new byte[MaxEquipped * 2];
        int n = 0;
        foreach (var it in bag)
        {
            if (it is null || !it.IsEquipped || it.ItemId >> 16 != 1 || n >= MaxEquipped) continue;
            BinaryPrimitives.WriteUInt16LittleEndian(equip.AsSpan(n++ * 2, 2), (ushort)(it.ItemId & 0xFFFF));
        }
        return equip;
    }

    internal static byte[] BuildEquipMask(AvatarItemRecord?[] bag)
    {
        var mask = new byte[5];
        for (int i = 0; i < BagSlots; i++)
            if (bag[i] is { IsEquipped: true }) mask[i >> 3] |= (byte)(1 << (i & 7));
        return mask;
    }

    private static AvatarRecord SyncBagAndEquipBlobs(AvatarRecord av, GameRepository repo, bool sort = false)
    {
        var bag = LoadBag(av.Id, repo);
        // 전체 가방을 보내는 캐릭터 선택 시점에만 이동한다. 세션 중 기존 슬롯은 고정한다.
        if (sort)
        {
            var sorted = new AvatarItemRecord?[BagSlots];
            int front = 0;
            int back = BagSlots - bag.Count(it => it?.SubType is 3 or 4);
            foreach (var item in bag.OfType<AvatarItemRecord>())
            {
                int pos = item.SubType is 3 or 4 ? back++ : front++;
                sorted[pos] = item with { Pos = pos };
            }
            repo.MoveBagItems(sorted.OfType<AvatarItemRecord>().Where(it => bag[it.Pos]?.Id != it.Id).ToArray());
            bag = sorted;
        }
        var extra = BuildBagBlob(bag);
        var equip = BuildEquipBlob(bag);
        repo.UpdateAvatarEquipBlob(av.Id, equip);
        repo.UpdateAvatarExtraBlob(av.Id, extra);
        return av with { EquipBlob = equip, ExtraBlob = extra };
    }

    internal static readonly uint[] MaleWinterUniform = [498, 499, 500, 501, 502];   // 와이셔츠, 바지, 조끼, 구두, 재킷
    internal static readonly uint[] FemaleWinterUniform = [503, 504, 505, 506, 507, 508]; // 블라우스, 치마, 재킷, 양말, 구두, 조끼
    internal static readonly uint[] MaleSummerUniform = [1004, 1005, 1006];          // 와이셔츠, 반바지, 신발
    internal static readonly uint[] FemaleSummerUniform = [1007, 1008, 1009];        // 블라우스, 치마, 신발

    /// <summary>성별(charId bit7)과 계절(5~9월 하복, 그 외 동복)에 맞는 기본 교복 ID 목록.</summary>
    internal static uint[] SeasonalUniformIds(byte charId, int? month = null)
    {
        bool female = (charId & 0x80) != 0;
        bool summer = (month ?? DateTime.Now.Month) is >= 5 and <= 9;
        return (female, summer) switch
        {
            (false, false) => MaleWinterUniform,
            (true, false) => FemaleWinterUniform,
            (false, true) => MaleSummerUniform,
            (true, true) => FemaleSummerUniform,
        };
    }

    /// <summary>
    /// 가방에 기본 교복이 전혀 없는 아바타(신규 생성 또는 기존 빈 가방)에게 성별·계절에 맞는 교복을 지급·장착한다.
    /// </summary>
    internal static AvatarRecord EnsureSeasonalUniform(AvatarRecord av, GameRepository repo, int? month = null)
    {
        var uniform = SeasonalUniformIds(av.CharId, month);
        var bag = LoadBag(av.Id, repo);
        // 이미 계절 교복 중 하나라도 보유 중이면(유저가 일부만 샀거나 해제/판매한 경우 포함) 건드리지 않는다
        var allUniformKeys = MaleWinterUniform.Concat(FemaleWinterUniform)
            .Concat(MaleSummerUniform).Concat(FemaleSummerUniform)
            .Select(id => 0x10000u | id).ToHashSet();
        if (bag.Any(b => b is not null && allUniformKeys.Contains(b.ItemId)))
            return av;

        bool equip = !bag.Any(b => b is { IsEquipped: true } && b.ItemId >> 16 == 1);
        foreach (uint itemId in uniform)
        {
            int slot = Array.FindIndex(bag, b => b is null);
            if (slot < 0) break;
            uint key = 0x10000u | itemId;
            long rowId = repo.AddAvatarItem(av.Id, key, slot, 1, equip);
            bag[slot] = new AvatarItemRecord(rowId, av.Id, key, slot, 1, equip);
        }
        return SyncBagAndEquipBlobs(av, repo);
    }

    /// <summary>장착 마스크 적용. 반환: 0 성공, 그 외 클라 오류 코드(0x12C 더 이상 장착 불가, 6 거부).</summary>
    internal static uint ApplyEquipMask(ClientSession session, ReadOnlySpan<byte> maskSpan, GameRepository repo)
    {
        byte[] mask = maskSpan.ToArray();
        if (session.Avatar is null) return 0x0A;
        var bag = LoadBag(session.Avatar.Id, repo);
        bool Bit(int i) => (i >> 3) < mask.Length && (mask[i >> 3] & (1 << (i & 7))) != 0;

        int count = 0;
        for (int i = 0; i < BagSlots; i++)
        {
            if (!Bit(i)) continue;
            if (bag[i] is null || bag[i]!.ItemId >> 16 != 1) return 6; // 빈 칸·카드는 장착 불가
            count++;
        }
        if (count > MaxEquipped) return 0x12C;

        for (int i = 0; i < BagSlots; i++)
            if (bag[i] is { } it && it.IsEquipped != Bit(i)) repo.SetItemEquippedById(it.Id, Bit(i));
        session.Avatar = SyncBagAndEquipBlobs(session.Avatar, repo);
        return 0;
    }

    // ───────────────────────── 가격 / 상점 진열 ─────────────────────────
    // DSItemInfo/CSItemInfo 에는 가격·재고·시리즈 필드가 없다 → 서버 규칙으로 정한다.

    private static readonly uint[] TypeBasePrice = [0, 2000, 500, 700, 800, 1200, 1000, 600, 1500, 500];

    internal static uint PriceOf(CatalogItem i, ServerTuning tuning)
    {
        uint basePrice = i.SubType < TypeBasePrice.Length ? TypeBasePrice[i.SubType] : 800;
        return (uint)(basePrice * (long)tuning.ShopClothingBasePercent / 100
            + (i.ItemId % 5) * (long)tuning.ShopClothingVariantGp);
    }

    internal static uint PriceOf(CatalogCard c, ServerTuning tuning)
    {
        int basePrice = c.SubType == 0 ? tuning.ShopBasicCardGp : tuning.ShopOtherCardGp;
        return (uint)Math.Min(2_000_000_000L, basePrice + Math.Max(0, (int)c.Summon) * (long)tuning.ShopCardSummonGp
            + (c.CardId % 5) * (long)tuning.ShopCardVariantGp);
    }

    internal static uint UsedPrice(uint price, ServerTuning tuning)
        => (uint)(price * (long)tuning.ShopBuybackPercent / 100);

    internal const uint ShopStock = 99;

    /// <summary>시리즈 코드 진열 순서 (클라 버튼 순). 의상은 클래식 8 + 모던 4 시리즈에 같은 부위 아이템을 돌려 나눈다.</summary>
    internal static readonly int[] DressClassicSeries = [1, 2, 3, 4, 5, 6, 10, 12];
    internal static readonly int[] DressModernSeries = [7, 8, 9, 11];
    internal static readonly int[] AllDressSeries = [.. DressClassicSeries, .. DressModernSeries];
    internal static readonly int[] HairSeries = [1, 7, 8, 9, 12, 11];
    // 원본 진열표가 없는 항목은 기존 순서를 유지하고, 이름으로 구분할 수 있는 묶음은 같은 탭에 둔다.
    internal static int ShopSeries(CatalogItem item, int index)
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

    internal static int AccessoryTab(CatalogItem item)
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

    internal sealed class ShopData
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
    internal static ShopData ShopDataOf(ItemCatalog c) => ShopDataCache.GetValue(c, cat => new ShopData(cat));
}
