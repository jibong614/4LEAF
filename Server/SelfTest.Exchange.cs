using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 61. FP 교환소: 처음 목록, 확인, GP 와 아이템, 하루 횟수, 모자람·한도·성별, 바뀐 상품, 가방에 넣기, 관리와 거절
    private static async Task RunExchangeTestAsync(Encoding cp949, ItemCatalog catalog)
    {
        using var rig = new Rig(cp949, catalog);
        var (repo, world, db) = (rig.Repo, rig.World, rig.Db);
        rig.Make("bori", "보리"); rig.Make("bori", "둘째"); rig.Make("narae", "나래", female: true);
        var now = DateTimeOffset.UtcNow;
        ClientSession Who(string id, int slot = 0) => new() { SessionId = 90, Stream = Stream.Null, AccountId = id, Avatar = rig.Av(id, slot) };
        string Use(ClientSession s, string typed, DateTimeOffset? at = null) => Program.Exchange(s, s.Avatar!, typed, repo, world, at ?? now);
        void Fp(string id, int fp) => db.Execute("UPDATE avatars SET fp = ? WHERE account_id = ?;", fp, id);
        Task<AdminResponse> Save(AdminFpGoods g) => rig.Do(new("saveFpGoods") { FpGoods = g });
        async Task<AdminFpGoods> Find(string name) => (await rig.Do(new("fpGoods"))).FpGoods!.Single(g => g.Name == name);

        // 처음 목록과 두 번 확인
        Fp("bori", 1000);
        var bori = Who("bori");
        Assert(Use(bori, "") == "내 FP : 1,000\n1. 1,000 GP : 100 FP (하루 1번)\n2. 5,000 GP : 400 FP (하루 1번)\n3. 흑태자 : 600 FP (하루 1번)\n/교환 번호 로 바꿉니다. 예: /교환 1", $"exchange: list ({Use(bori, "")})");
        uint gp = bori.Avatar!.Gp;
        Assert(Use(bori, "1").Contains("한 번 더") && rig.Av("bori").Fp == 1000 && Use(bori, "2").StartsWith("5,000 GP를 400 FP로"), "exchange: asks first");
        Assert(Use(bori, "1").Contains("한 번 더") && Use(bori, "1", now.AddMinutes(2)).Contains("한 번 더"), "exchange: another number or a late answer asks again");
        Assert(Use(bori, "1", now.AddMinutes(2)) == "100 FP를 1,000 GP로 바꿨습니다.\n남은 FP는 900입니다." && bori.Avatar.Gp == gp + 1000 && rig.Av("bori") is { Fp: 900 } av && av.Gp == gp + 1000 && rig.Log("bori") == "FP 교환소: GP:1000/-100", $"exchange: GP ({rig.Log("bori")})");

        // 하루 횟수는 계정마다. 다음 날에는 다시 된다
        Assert(Use(bori, "1").StartsWith("이 상품은 하루에 1번만") && Use(Who("bori", 1), "1").StartsWith("이 상품은 하루에") && Use(bori, "1", now.AddDays(1)).Contains("한 번 더"), "exchange: once a day per account");
        foreach (string bad in new[] { "0", "4", "가", "-1", "99999999999" }) Assert(Use(bori, bad).StartsWith("번호를 1 ~ 3"), "exchange: no such number");
        Fp("bori", 399);
        Assert(Use(Who("bori"), "2") == "FP가 모자랍니다. 400 FP가 필요하고 지금은 399 FP입니다.", "exchange: not enough FP");
        db.Execute("UPDATE avatars SET gp = 1999999999, fp = 60000 WHERE account_id = 'narae';");
        Assert(Use(Who("narae"), "1").StartsWith("GP가 한도") && rig.Av("narae").Fp == 60000, "exchange: GP limit");

        // 물어본 뒤에 값이 바뀌면 바꾸지 않고 다시 묻는다
        Fp("bori", 5000); bori = Who("bori");
        Assert(Use(bori, "2").Contains("400 FP로") && (await Save((await Find("5,000 GP")) with { Fp = 450, Daily = 0 })).Ok && Use(bori, "2").Contains("450 FP로") && rig.Av("bori").Fp == 5000, "exchange: a changed price asks again");
        Assert(Use(bori, "2").StartsWith("450 FP를") && Use(bori, "2").Contains("한 번 더") && Use(bori, "2").StartsWith("450 FP를") && (await Find("5,000 GP")).Traded == 2, "exchange: no daily limit");

        // 옷은 성별이 맞아야 한다. 받은 것은 다음에 접속할 때 가방에 들어간다
        var dress = catalog.AllItems.First(i => i.Gender == 2 && i.SubType == 4);
        Assert((await Save(new(0, 0, dress.Key, 50, 2))).Ok && Use(bori, "4").StartsWith("내 아바타는 입을 수 없는 여자 옷"), "exchange: gender");
        Assert(Use(bori, "3").Contains("한 번 더") && Use(bori, "3").Contains("다음에 접속하면 가방에") && rig.Log("bori") == "FP 교환소: 흑태자:0/-600", $"exchange: an item ({rig.Log("bori")})");
        Assert(Program.LoadBag(rig.Av("bori").Id, repo).All(b => b?.ItemId != 0x30087), "exchange: not in the bag yet");
        var guest = await rig.Enter("bori");
        await guest.Go("/WorldMap");
        Assert(await guest.Notice() is ("아이템 선물", "FP로 바꾼 흑태자를 가방에 넣었습니다.") && Program.LoadBag(rig.Av("bori").Id, repo).Count(b => b?.ItemId == 0x30087) == 1, "exchange: placed at the next login");

        // 채팅 칸
        await guest.Go("/WorldMap/MainStreet");
        Assert(await guest.Ask("/교환") is ("FP 교환소", var list) && list.Contains($"\n4. {dress.Name} : 50 FP (하루 2번)\n"), "exchange: the chat command");
        Assert((await guest.Ask("/교환 2번")).Body.Contains("한 번 더") && (await guest.Ask("/교환2")).Body.StartsWith("450 FP를"), "exchange: typed twice");
        await guest.Say("/교환하실 분");
        Assert(await guest.Line("/교환하실") == "/교환하실 분", "exchange: other words are chat");
        await guest.Leave();

        // 관리: 거절, 쉬기, 지우기. 지운 목록은 되살아나지 않는다
        foreach (var bad in new[] { new AdminFpGoods(0, 0, 0, 10, 0), new(0, 100, dress.Key, 10, 0), new(0, -1, 0, 10, 0), new(0, 10_000_001, 0, 10, 0), new(0, 0, 0x1FFFF, 10, 0), new(0, 100, 0, 0, 0), new(0, 100, 0, 65536, 0), new(0, 100, 0, 10, -1), new(0, 100, 0, 10, 101), new(0, 1000, 0, 10, 0), new(999, 77, 0, 10, 0) })
            Assert(!(await Save(bad)).Ok, "exchange: refused");
        Assert(!(await rig.Do(new("saveFpGoods"))).Ok && (await rig.Do(new("fpGoods"))).FpGoods!.Count == 4, "exchange: refusals add nothing");
        Assert((await Save((await Find("1,000 GP")) with { On = false })).Ok && Use(Who("bori"), "").StartsWith("내 FP : ") && !Use(Who("bori"), "").Contains("1,000 GP"), "exchange: resting goods are hidden");
        foreach (var g in (await rig.Do(new("fpGoods"))).FpGoods!) Assert((await rig.Do(new("deleteFpGoods") { FpGoods = g })).Ok && !(await rig.Do(new("deleteFpGoods") { FpGoods = g })).Ok, "exchange: deleted");
        Assert(Use(Who("bori"), "") == "지금은 바꿀 수 있는 상품이 없습니다." && new GameRepository(db, rig.KeyFile).ListFpGoods().Count == 0, "exchange: a deleted list stays deleted");
        Console.WriteLine("[PASS] 61. FP exchange: first goods, asks twice, GP and items, daily limit, gender, changed price, bag at next login, chat, admin");
    }

    // 62. 통합 도움말: 거리에서 모든 명령, 줄 길이, 안내 말머리 흉내 막기
    private static async Task RunHelpTestAsync(Encoding cp949)
    {
        using var rig = new Rig(cp949);
        rig.Make("bori", "보리");
        Assert(Program.AllCommands.Split('\n') is { Length: <= 14 } lines && lines.All(l => cp949.GetByteCount(l) <= 60), "help: fits the window");
        var guest = await rig.Enter("bori");
        await guest.Go("/WorldMap/MainStreet");
        Assert(await guest.Ask("/도움말") is ("도움말", Program.AllCommands) && await guest.Ask(" /명령어 ") is ("도움말", _), "help: on the street");
        // 적어 둔 명령은 모두 실제로 있어야 한다. 있으면 채팅으로 나가지 않고 창으로 답한다
        foreach (string command in new[] { "/임무", "/도전", "/레벨", "/교환", "/쿠폰", "/송금", "/아이템선물", "/친구", "/친구도움말", "/기사단", "/기사단도움말", "/대회", "/단계", "/신고" })
        {
            Assert(Program.AllCommands.Contains(command), $"help: {command} is listed");
            Assert((await guest.Ask(command)).Body.Length > 0, $"help: {command} answers");
        }
        await guest.Say("/정답 무엇");
        Assert(await guest.Line("[퀴즈]") == "[퀴즈] 지금은 낸 문제가 없습니다.", "help: /정답 answers");
        foreach (string fake in new[] { "[주사위] 보리 님 : 100 (1~100)", " [ 대회 ] 우승", "[퀴즈]정답입니다!" })
        {
            guest.Me.WordNoticeAt = 0;
            Assert((await guest.Ask(fake)).Body.StartsWith("안내에 쓰는 말머리"), "help: tags cannot be faked");
        }
        await guest.Say("오늘 [대회] 있어요?");
        Assert(await guest.Line("오늘") == "오늘 [대회] 있어요?", "help: a tag later in the text is chat");
        Console.WriteLine("[PASS] 62. Help: every command in one window, each one answers, notice tags cannot be faked");
    }
}
