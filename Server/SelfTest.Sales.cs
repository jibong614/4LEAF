using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 63. 상점 할인: 요일과 기간, 겹친 할인, 중고 값보다 싸지지 않음, 상점에서 사고팔기, 안내, 관리와 거절
    private static async Task RunSaleTestAsync(Encoding cp949, ItemCatalog catalog)
    {
        using var rig = new Rig(cp949, catalog);
        var (repo, world) = (rig.Repo, rig.World);
        rig.Make("bori", "보리");
        var now = DateTimeOffset.UtcNow;
        Task<AdminResponse> Add(string shop, int percent, int days = 0, DateTimeOffset? from = null, DateTimeOffset? to = null) => rig.Do(new("addSale") { Sale = new(0, shop, percent, days, from, to) });

        // 요일은 한국 날짜로 본다. 2026-12-28 은 월요일
        var monday = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.FromHours(9));
        var weekly = new AdminShopSale(1, "Card", 20, 1 << 1 | 1 << 5, null, null); // 월, 금
        Assert(weekly.Applies(monday) && weekly.Applies(monday.AddDays(1).AddSeconds(-1)) && !weekly.Applies(monday.AddSeconds(-1)) && !weekly.Applies(monday.AddDays(1)) && weekly.Applies(monday.AddDays(4)) && weekly.WhenText == "매주 월·금요일", $"sales: weekdays ({weekly.WhenText})");
        var span = new AdminShopSale(1, "", 20, 0, monday.AddHours(10), monday.AddDays(2));
        Assert(!span.Applies(monday) && span.Applies(monday.AddHours(10)) && !span.Applies(monday.AddDays(2)) && span.Ended(monday.AddDays(2)) && span.WhenText == "12-28 10:00 ~ 12-29 24:00", $"sales: a period ({span.WhenText})");
        Assert((weekly with { EndAt = monday.AddDays(2) }).WhenText == "월·금요일, ~ 12-29 24:00", "sales: weekdays until a date");

        // 값: 올림하고, 파는 값(50%)보다 싸지지 않는다
        var tuning = world.Tuning;
        Assert(Program.SalePrice(1001, 10, tuning) == 901 && Program.SalePrice(1000, 0, tuning) == 1000 && Program.SalePrice(0, 50, tuning) == 0, "sales: price");
        for (uint price = 1; price < 3000; price += 7) for (int percent = 5; percent <= 90; percent += 5)
            Assert(Program.SalePrice(price, percent, tuning) >= ShopRules.UsedPrice(price, tuning) && Program.SalePrice(price, percent, tuning) <= price, "sales: never below the used price");
        Assert(Program.SalePrice(1000, 90, tuning with { ShopBuybackPercent = 100 }) == 1000 && Program.SalePrice(1000, 90, tuning with { ShopBuybackPercent = 0 }) == 100, "sales: follows the used rate");

        // 겹치면 많이 내리는 쪽 하나
        Assert(Program.SalePercent(world, ShopKind.Card, now) == 0 && (await Add("", 10, 127)).Ok && (await Add("Card", 30, 0, null, now.AddHours(1))).Ok && (await Add("Hair", 40, 0, now.AddHours(1), now.AddHours(2))).Ok, "sales: added");
        Assert(Program.SalePercent(world, ShopKind.Card, now) == 30 && Program.SalePercent(world, ShopKind.Hair, now) == 10 && Program.SalePercent(world, ShopKind.Hair, now.AddMinutes(90)) == 40 && Program.SalePercent(world, ShopKind.Card, now.AddHours(1)) == 10, "sales: the largest one");
        Assert((await Add("Card", 80, 127)) is { Ok: true, Message: { } message } && message.Contains("실제로는 50%까지만"), "sales: warns about the used rate");
        Assert((await rig.Do(new("deleteSale") { Sale = repo.ListSales()[^1] })).Ok && Program.SalePercent(world, ShopKind.Card, now) == 30, "sales: deleted");

        // 상점: 들어가면 한 줄로 알리고, 할인한 값으로 산다. 바로 팔면 손해다
        var guest = await rig.Enter("bori");
        await guest.Go("/WorldMap/MainStreet/CardShop");
        Assert(await guest.Line("[할인]") == "[할인] 카드샵 30% 할인 중입니다.", "sales: told in the shop");
        var card = catalog.AllCards.First(c => ShopRules.ShopSells(ShopKind.Card, catalog, null, c));
        uint full = ShopRules.PriceOf(card, tuning), sale = Program.SalePrice(full, 30, tuning), gp = rig.Av("bori").Gp;
        await SendFrameAsync(guest.S, 10, [.. Req(2), .. BitConverter.GetBytes(card.Key)]);
        Assert(U32At(await guest.Until(10, 8), 8) == sale && sale < full, "sales: price tag");
        await SendFrameAsync(guest.S, 10, [.. Req(3), .. BitConverter.GetBytes(card.Key)]);
        var bought = await guest.Until(10, 10);
        Assert(U32At(bought, 12) == sale && U32At(bought, 4) == gp - sale && rig.Av("bori").Gp == gp - sale, "sales: bought at the sale price");
        await SendFrameAsync(guest.S, 10, [.. Req(5), .. BitConverter.GetBytes(card.Key)]);
        Assert(U32At(await guest.Until(10, 11), 8) == ShopRules.UsedPrice(full, tuning), "sales: the used price stays");
        await SendFrameAsync(guest.S, 10, [.. Req(4), bought[16]]);
        await guest.Until(10, 9);
        Assert(rig.Av("bori").Gp == gp - sale + ShopRules.UsedPrice(full, tuning) && rig.Av("bori").Gp < gp, "sales: no profit from buying and selling");
        await guest.Leave();

        // 안내 창: 다른 소식이 있을 때만 한 줄 붙는다
        guest = await rig.Enter("bori");
        await guest.Go("/WorldMap");
        await guest.Go("/WorldMap/MainStreet");
        Assert((await guest.Ask("/레벨")).Title == "레벨", "sales: no window for a sale alone");
        guest.Me.UnseenAchievements.Enqueue("시험");
        await guest.Go("/WorldMap");
        Assert((await guest.Notice()).Body == "시험\n상점 할인: 모든 상점 10%, 카드샵 30%", "sales: one line with other news");
        guest.Me.UnseenAchievements.Enqueue("시험");
        await guest.Go("/WorldMap/MainStreet");
        Assert((await guest.Notice()).Body == "시험", "sales: once a day");

        foreach (var bad in new[] { await Add("Card", 4, 127), await Add("Card", 91, 127), await Add("None", 10, 127), await Add("Nope", 10, 127), await Add("5", 10, 127), await Add("Card", 10), await Add("Card", 10, 128), await Add("Card", 10, -1),
            await Add("Card", 10, 0, null, now.AddHours(-1)), await Add("Card", 10, 0, now.AddHours(2), now.AddHours(1)), await rig.Do(new("addSale")), await rig.Do(new("deleteSale") { Sale = new(999, "", 10, 0, null, null) }) }) Assert(!bad.Ok, "sales: refused");
        Assert(repo.ListSales().Count == 3, "sales: refusals add nothing");
        rig.Db.Execute("UPDATE shop_sales SET end_at = 5 WHERE shop = 'Hair';");
        Assert((await Add("Dress", 10, 127)).Ok && repo.ListSales() is { Count: 3 } left && left.All(s => s.Shop != "Hair"), "sales: ended ones are cleaned up");
        Console.WriteLine("[PASS] 63. Shop sales: weekdays, periods, largest wins, never below the used price, buying and selling, notices, admin");
    }

    // 64. 이번 주 임무: 월요일마다, 오늘의 임무와 따로, 모두 마친 날 세기, 보상 한 번, 안내
    private static async Task RunWeeklyMissionTestAsync(Encoding cp949)
    {
        using var rig = new Rig(cp949);
        var (repo, world) = (rig.Repo, rig.World);
        rig.Make("bori", "보리"); rig.Make("bori", "둘째");
        var monday = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.FromHours(9));
        Assert(Program.WeekOf(monday) == "2026-12-28" && Program.WeekOf(monday.AddSeconds(-1)) == "2026-12-21" && Program.WeekOf(monday.AddDays(7).AddSeconds(-1)) == "2026-12-28" && Program.WeekOf(monday.AddDays(5)) == "2026-12-28", "weekly: from Monday");
        var all = Enumerable.Range(0, 200).Select(i => Program.WeeklyMissionsOf(Program.WeekOf(monday.AddDays(7 * i)), ServerTuning.Defaults)).ToList();
        Assert(all.All(w => w.Count == 2) && all.SelectMany(w => w).GroupBy(m => m.Kind).ToDictionary(g => g.Key, g => g.Count()) is { Count: 5 } often && often.Values.All(n => n is > 45 and < 115) && !often.ContainsKey(MissionKind.DicePeople), "weekly: evenly drawn");
        Assert(Program.WeeklyMissionsOf("2026-12-28", ServerTuning.Defaults with { WeeklyCount = 6, MissionCount = 0 }).All(m => m.Kind != MissionKind.Days), "weekly: no day count without daily missions");

        // 하루 임무 하나(접속 10분)만 두고 이번 주 임무는 접속 30분과 '모두 마친 날 2일'
        world.Tuning = ServerTuning.Defaults with { StreakGp = 0, StreakFp = 0, ExpPerLevel = 100_000, MissionCount = 1, MissionPlayMinutes = 10, MissionDiceGames = 0, MissionDiceWins = 0, MissionPurchases = 0, MissionVisits = 0,
            WeeklyCount = 6, WeeklyPlayMinutes = 30, WeeklyDiceGames = 0, WeeklyDiceWins = 0, WeeklyPurchases = 0, WeeklyDays = 2 };
        var me = rig.Sit("bori");
        uint gp = me.Avatar!.Gp;
        Assert(Program.StepMission(me, world, MissionKind.Play, monday, 10) && string.Join('|', me.UnseenMissions) == "임무 완료: 10분 접속하기 (200 GP, 경험치 50)|오늘의 임무를 모두 마쳤습니다. 300 GP를 더 받았습니다." && me.Avatar.Gp == gp + 500, $"weekly: the daily one ({string.Join('|', me.UnseenMissions)})");
        string text = Program.MissionText("bori", repo, world.Tuning, monday);
        Assert(text.EndsWith("\n이번 주 임무 (월요일에 바뀝니다)\n30분 접속하기 : 10/30\n오늘의 임무를 2일 모두 마치기 : 1/2\n하나 마칠 때마다 1,500 GP, 경험치 300"), $"weekly: /임무 ({text})");
        me.UnseenMissions.Clear();
        Assert(!Program.StepMission(me, world, MissionKind.Play, monday.AddHours(1), 5) && repo.MissionProgress("bori", "2026-12-28", weekly: true)[MissionKind.Play] == (15, false), "weekly: counts on after the daily one is done");
        Assert(Program.StepMission(me, world, MissionKind.Play, monday.AddDays(2), 15) && string.Join('|', me.UnseenMissions) ==
            "임무 완료: 10분 접속하기 (200 GP, 경험치 50)|오늘의 임무를 모두 마쳤습니다. 300 GP를 더 받았습니다.|이번 주 임무 완료: 오늘의 임무를 2일 모두 마치기 (1,500 GP, 경험치 300)|이번 주 임무 완료: 30분 접속하기 (1,500 GP, 경험치 300)|이번 주 임무를 모두 마쳤습니다.", $"weekly: done ({string.Join('|', me.UnseenMissions)})");
        Assert(rig.Av("bori").Gp == gp + 500 + 500 + 3000 && me.Avatar.Gp == rig.Av("bori").Gp && rig.Log("bori", 9).Contains("이번 주 임무: 30분 접속하기:1500/0"), "weekly: paid");
        me.Avatar = rig.Av("bori", 1);
        Assert(!Program.StepMission(me, world, MissionKind.Play, monday.AddDays(2), 99) && Program.MissionText("bori", repo, world.Tuning, monday.AddDays(2)).Split("[완료]").Length == 4, "weekly: once per account");
        Assert(!Program.StepMission(me, world, MissionKind.Play, monday.AddDays(7), 9) && repo.MissionProgress("bori", "2027-01-04", weekly: true)[MissionKind.Play] == (9, false) && repo.MissionProgress("bori", "2026-12-28", weekly: true).Count == 0, "weekly: a new week starts over");
        rig.World.Sessions.Clear();

        var guest = await rig.Enter("bori");
        guest.Me.UnseenMissions.Enqueue("이번 주 임무 완료: 시험");
        await guest.Go("/WorldMap");
        Assert(await guest.Notice() is ("이번 주 임무", "이번 주 임무 완료: 시험"), "weekly: notice title");
        await guest.Leave();
        repo.DeleteAccount("bori");
        Assert(rig.Db.Query("SELECT 1 AS x FROM weekly_progress;").Count == 0, "weekly: go with the account");
        Console.WriteLine("[PASS] 64. Weekly missions: Monday to Sunday, apart from daily ones, days finished, paid once per account, /임무");
    }
}
