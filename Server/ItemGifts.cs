using System.Text.RegularExpressions;

namespace FourLeafServer;

/// <summary>아이템 선물의 결과. Sent 가 false 면 확인을 묻거나 거절한 것이다.</summary>
internal sealed record ItemGiftReply(string Answer, bool Ready = false, bool Sent = false, long ToAvatar = 0);

/// <summary>
/// 아이템 선물. "/아이템선물"로 가방의 번호를 보고 "/아이템선물 이름 3"을 두 번 입력하면 보낸다. 번호는 가방 칸 번호이고 접속해 있는 동안 바뀌지 않는다.
/// 클라는 가방을 아바타를 고를 때 한 번만 받고 접속 중에 바꿔 줄 신호가 없다. 그래서 보내는 사람의 가방에서는 바로 빼지만
/// 받는 사람의 가방에는 다음에 아바타를 고를 때 넣는다(PlaceItemGifts). 그때까지는 item_gifts 에 둔다.
/// </summary>
public static partial class Program
{
    private const string ItemGiftCommand = "/아이템선물";
    private const int ItemGiftPage = 24;
    internal const int MaxWaitingItems = 20; // 한 아바타에 쌓아 둘 수 있는 선물

    [GeneratedRegex(@"^(?<name>.+?)\s+(?<no>[0-9]{1,2})\s*번?$")]
    private static partial Regex ItemGiftPattern();

    private static bool ItemGiftCommandHandled(ClientSession session, string text, WorldState world)
    {
        text = text.Trim();
        if (!text.StartsWith(ItemGiftCommand, StringComparison.Ordinal)) return false;
        string rest = text[ItemGiftCommand.Length..];
        if (rest.Length > 0 && rest[0] != ' ') return false; // "/아이템선물해줘" 같은 보통 글
        if (session.Avatar is not { } av || world.Repo is not { } repo) return true;
        rest = rest.Trim();
        var asked = session.ItemGiftAsk;
        session.ItemGiftAsk = null;
        ItemGiftReply reply;
        if (rest.Length == 0 || int.TryParse(rest, out _)) reply = new(ItemGiftList(av, rest.Length == 0 ? 1 : int.Parse(rest), repo, world));
        else if (ItemGiftPattern().Match(rest) is not { Success: true } typed) reply = new("/아이템선물 이름 번호 로 입력하세요.\n번호는 /아이템선물 을 입력하면 봅니다.");
        else if (session.D1Room is not null) reply = new("주사위 방에서는 아이템을 보낼 수 없습니다."); // 고른 카드 덱에 든 카드가 빠지지 않게
        else
        {
            int slot = int.Parse(typed.Groups["no"].Value) - 1;
            var bag = LoadBag(av.Id, repo);
            var now = DateTimeOffset.UtcNow;
            if (slot < 0 || slot >= BagSlots || bag[slot] is not { } row) reply = new("그 번호의 아이템이 없습니다.");
            else
            {
                string name = typed.Groups["name"].Value.Trim();
                bool again = asked is { } a && a.Item == row.Id && a.Until > now && string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase);
                reply = repo.GiftItem(av, name, row, world.Catalog, now, world.Tuning, session.IsOperator, send: again);
                if (reply.Ready) session.ItemGiftAsk = (name, row.Id, now.AddMinutes(1));
                if (reply.Sent)
                {
                    session.EmptiedSlots.Add(slot); // 클라의 화면에는 아직 남아 있으므로 이번 접속에서는 다른 물건을 넣지 않는다
                    if (session.Avatar is { } current) session.Avatar = SyncBagAndEquipBlobs(current, repo);
                    Console.WriteLine($"[아이템 선물] '{session.AccountId}' {av.Name} -> 아바타 {reply.ToAvatar}: 0x{row.ItemId:X}");
                }
            }
        }
        _ = Task.Run(async () => // 주사위 방의 잠금을 쥔 채로 다른 접속자에게 보내지 않는다
        {
            await SafeNoticeAsync(session, "아이템 선물", reply.Answer);
            if (reply.Sent && OnlineAvatars(world).TryGetValue(reply.ToAvatar, out var to)
                && await SafeOwnLineAsync(to, $"[선물] {av.Name} 님이 아이템을 보냈습니다.", world))
                await SafeOwnLineAsync(to, "[선물] 다음에 접속하면 가방에 들어옵니다.", world);
        });
        return true;
    }

    internal static string GoodsName(uint key, ItemCatalog catalog)
        => catalog.TryGetByKey(key, out var item, out var card) ? item?.Name ?? card!.Name : "알 수 없는 상품";

    /// <summary>한글로 끝나면 받침에 맞는 "을" 또는 "를", 아니면 "을(를)".</summary>
    internal static string Particle(string word) => word.Length > 0 && word[^1] is >= '가' and <= '힣' and var c ? (c - '가') % 28 == 0 ? "를" : "을" : "을(를)";

    private static string ItemGiftList(AvatarRecord av, int page, GameRepository repo, WorldState world)
    {
        if (world.Tuning.GiftDailyItems <= 0) return "지금은 아이템을 선물할 수 없습니다.";
        var goods = LoadBag(av.Id, repo).OfType<AvatarItemRecord>().Where(b => !b.IsEquipped && world.Catalog.TryGetByKey(b.ItemId, out _, out _)).ToList();
        if (goods.Count == 0) return "보낼 수 있는 아이템이 없습니다.\n입고 있는 옷은 벗으면 보낼 수 있습니다.";
        int pages = (goods.Count + ItemGiftPage - 1) / ItemGiftPage;
        page = Math.Clamp(page, 1, pages);
        var lines = goods.Skip((page - 1) * ItemGiftPage).Take(ItemGiftPage).Select(b => $"{b.Pos + 1}. {GoodsName(b.ItemId, world.Catalog)}").Chunk(2).Select(two => string.Join(" , ", two));
        return string.Join('\n', lines.Prepend("보낼 수 있는 아이템" + (pages > 1 ? $" ({page}/{pages})" : "")))
            + "\n/아이템선물 이름 번호 로 보냅니다." + (page < pages ? $"\n다음 목록은 /아이템선물 {page + 1}" : "");
    }

    /// <summary>받아 둔 선물을 가방에 넣는다. 클라에 가방을 보내기 직전에만 부른다. 알릴 글은 session 에 두고 ShowRewardsAsync 가 다른 소식과 한 창에 띄운다.</summary>
    private static void PlaceItemGifts(ClientSession session, AvatarRecord av, GameRepository repo, WorldState world)
    {
        try
        {
            var (placed, left) = repo.PlaceItemGifts(av.Id, LoadBag(av.Id, repo), world.Tuning.ShopSameCardLimit);
            var lines = new List<string>();
            if (placed.Where(p => p.From.Length == 0).Select(p => GoodsName(p.Key, world.Catalog)).ToList() is { Count: > 0 } mine) // FP 교환소에서 바꾼 것
                lines.Add($"FP로 바꾼 {mine[0]}" + (mine.Count > 1 ? $" 외 {mine.Count - 1}개를" : Particle(mine[0])) + " 가방에 넣었습니다.");
            placed.RemoveAll(p => p.From.Length == 0);
            if (placed.Count > 0)
            {
                var (from, key) = placed[0];
                lines.Add($"{from} 님이 선물한 {GoodsName(key, world.Catalog)}" + (placed.Count > 1 ? $" 외 {placed.Count - 1}개를" : Particle(GoodsName(key, world.Catalog))) + " 가방에 넣었습니다.");
            }
            if (left > 0) lines.Add($"가방에 자리가 없어 받을 아이템 {left}개를 넣지 못했습니다.\n자리를 비우고 다시 접속하면 받습니다.");
            session.UnseenItems = lines.Count > 0 ? string.Join('\n', lines) : null;
        }
        catch (Exception ex) { Console.WriteLine($"[아이템 선물] 가방에 넣지 못했습니다: {ex.Message}"); } // 선물 때문에 접속하지 못하는 일이 없게
    }
}

public sealed partial class GameRepository
{
    /// <summary>보낼 수 있는지 보고, send 면 보낸다. 아니면 확인을 묻는다.</summary>
    internal ItemGiftReply GiftItem(AvatarRecord av, string name, AvatarItemRecord row, ItemCatalog catalog, DateTimeOffset now, ServerTuning tuning, bool isOperator, bool send) => _db.Transaction(() =>
    {
        if (tuning.GiftDailyItems <= 0) return new ItemGiftReply("지금은 아이템을 선물할 수 없습니다.");
        if (!catalog.TryGetByKey(row.ItemId, out var item, out var card)) return new("보낼 수 없는 아이템입니다.");
        if (row.IsEquipped) return new("입고 있는 옷은 벗은 뒤에 보낼 수 있습니다.");
        if (FindPerson(name) is not { } who) return new(NoSuchPerson);
        string theirs = AccountOf(who.Id), day = Program.KstDay(now), goods = item?.Name ?? card!.Name;
        if (string.Equals(theirs, av.AccountId, StringComparison.OrdinalIgnoreCase)) return new("내 아바타에게는 보낼 수 없습니다.");
        if (GetLevel(av.Id) is not { } me) return new(NoSuchPerson);
        if (me.Level < tuning.GiftLevel) return new($"레벨 {tuning.GiftLevel}부터 보낼 수 있습니다. 지금은 레벨 {me.Level}입니다.");
        if (!isOperator && IsRefused(theirs, av.AccountId)) return new("상대가 선물을 받지 않습니다.");
        bool female = (Convert.ToInt32(_db.Query("SELECT char_id FROM avatars WHERE id = ?;", who.Id).Single()["char_id"]) & 0x80) != 0;
        if (item is { Gender: 1 or 2 } && item.Gender == 2 != female) return new($"{who.Name} 님은 입을 수 없는 {(female ? "남자" : "여자")} 옷입니다.");
        if (_db.Query("SELECT id FROM item_gifts WHERE from_account = ? AND day = ?;", av.AccountId, day).Count >= tuning.GiftDailyItems)
            return new($"아이템은 하루에 {tuning.GiftDailyItems}개까지 보낼 수 있습니다.");
        if (_db.Query("SELECT id FROM item_gifts WHERE to_avatar = ? AND placed = 0;", who.Id).Count >= Program.MaxWaitingItems) return new($"{who.Name} 님은 지금 더 받을 수 없습니다.");
        if (!send) return new($"{who.Name} 님에게 보낼 아이템 : {goods}\n보낸 아이템은 되돌릴 수 없습니다.\n보내려면 같은 명령을 한 번 더 입력하세요.", Ready: true);

        if (_db.Query("SELECT id FROM avatar_items WHERE id = ? AND avatar_id = ? AND is_equipped = 0;", row.Id, av.Id).Count == 0) return new("그 번호의 아이템이 없습니다.");
        _db.Execute("DELETE FROM avatar_items WHERE id = ?;", row.Id);
        _db.Execute("DELETE FROM item_gifts WHERE placed = 1 AND day < ?;", day);
        _db.Execute("INSERT INTO item_gifts (day, from_account, from_name, to_avatar, item_key) VALUES (?, ?, ?, ?, ?);", day, av.AccountId, av.Name, who.Id, (long)row.ItemId);
        LogPoints(av.Id, 0, 0, $"Item to {who.Name} 0x{row.ItemId:X}");
        return new($"{who.Name} 님에게 {goods}{Program.Particle(goods)} 보냈습니다.\n받는 사람이 다음에 접속하면 가방에 들어갑니다.\n내 가방 화면에서는 다시 접속하면 사라집니다.", Sent: true, ToAvatar: who.Id);
    });

    /// <summary>기다리는 선물을 온 순서대로 빈칸에 넣는다. 자리가 없거나 같은 카드가 한도만큼 있으면 남겨 둔다.</summary>
    internal (List<(string From, uint Key)> Placed, int Left) PlaceItemGifts(long avatarId, AvatarItemRecord?[] bag, int sameCards) => _db.Transaction(() =>
    {
        var placed = new List<(string, uint)>();
        int left = 0;
        foreach (var r in _db.Query("SELECT id, from_name, item_key FROM item_gifts WHERE to_avatar = ? AND placed = 0 ORDER BY id;", avatarId))
        {
            uint key = (uint)Convert.ToInt64(r["item_key"]);
            string from = (string)r["from_name"]!;
            int slot = Array.FindIndex(bag, b => b is null);
            if (slot < 0 || key >> 16 is 3 or 4 && bag.Count(b => b?.ItemId == key) >= sameCards) { left++; continue; }
            long row = AddAvatarItem(avatarId, key, slot, (int)(key >> 16));
            bag[slot] = new(row, avatarId, key, slot, (int)(key >> 16), false);
            _db.Execute("UPDATE item_gifts SET placed = 1 WHERE id = ?;", r["id"]);
            if (from.Length > 0) LogPoints(avatarId, 0, 0, $"Item from {from} 0x{key:X}");
            placed.Add((from, key));
        }
        return (placed, left);
    });
}
