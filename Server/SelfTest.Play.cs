using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 65. 컴퓨터 단계별 도전: 단계의 세기, 방 조건, 이기고 다음 단계, 보상 한 번, 진 판과 짧은 판
    private static async Task RunLadderTestAsync(Encoding cp949, ItemCatalog catalog)
    {
        using var rig = new Rig(cp949, catalog);
        var (repo, world) = (rig.Repo, rig.World);
        world.Tuning = world.Tuning with { LadderStages = 3, LadderFirstCost = 150, LadderStepCost = 60, LadderGp = 300, ExpPerLevel = 100_000 };
        world.D1WinFp = 0;
        rig.Make("bori", "보리"); rig.Make("bori", "둘째"); rig.Make("narae", "나래");
        Assert(Program.LadderCost(1, world.Tuning) == 150 && Program.LadderCost(3, world.Tuning) == 270, "ladder: costs");
        Assert(Program.LadderText(0, world.Tuning).StartsWith("컴퓨터 상대가 모두 3단계 있습니다.\n다음 1단계 : 상대 소환 수치 150, 처음 이기면 300 GP") && Program.LadderText(2, world.Tuning).Contains("다음 3단계 : 상대 소환 수치 270, 처음 이기면 900 GP")
            && Program.LadderText(3, world.Tuning).Contains("모든 단계를 이겼습니다") && Program.LadderText(0, world.Tuning with { LadderStages = 0 }).StartsWith("지금은 단계"), "ladder: text");

        var guest = await rig.Enter("bori");
        await guest.Go("/WorldMap/D1Region/D1_Ispin_1");
        Assert((await guest.Ask("/단계")).Title == "단계 도전", "ladder: /단계 in the lobby");
        await SendFrameAsync(guest.S, 10, D1Create(cp949, "단계", 4, 0, 2, null)); // 소환 한도 100
        await guest.Until(10, 303);
        var room = guest.Me.D1Room!;
        await guest.Say("/단계 도전");
        Assert((await guest.Line("1단계는")).Contains("150 이상으로"), "ladder: the summon limit is too low");
        room.Limit = 9; room.TeamMode = 1;
        await guest.Say("/단계 도전");
        Assert((await guest.Line("팀전이")).Length > 0, "ladder: not in a team game");
        room.TeamMode = 0;
        await guest.Say("/봇 추가");
        await guest.Until(10, 301);
        await guest.Say("/단계 도전");
        Assert((await guest.Line("혼자 있는")).Length > 0, "ladder: not next to another bot");
        await guest.Say("/봇 빼기");
        await guest.Until(10, 302);
        await guest.Say(" /단계  도전 ");
        Assert(ReadCString(await guest.Until(10, 301), 8, 16, cp949) == "단계컴퓨터" && (await guest.Line("[단계]")).StartsWith("[단계] 1단계 상대입니다. 소환 수치 1"), "ladder: the first opponent joins");
        var bot = room.Slots[1]!;
        Assert(bot is { Stage: 1, Cost: > 120 and <= 150 } && bot.Cards.Any(c => c != 0), $"ladder: stage 1 deck ({bot.Cost})");
        room.Slots[0]!.Cost = 400;
        await Program.D1MatchBotsAsync(room, world);
        Assert(bot.Cost <= 150, "ladder: the deck does not follow the human");
        await guest.Say("/단계 도전");
        Assert((await guest.Line("단계 상대")).Length > 0, "ladder: only one");

        // 한 판을 하고 대기실로 돌아온다. mine/theirs 는 진행률
        async Task Play(byte mine, byte theirs, int seconds = 181)
        {
            await SendFrameAsync(guest.S, 10, Req(308));
            await guest.Until(10, 312);
            await SendFrameAsync(guest.S, 10, Req(3004, 12, 8));
            await guest.Until(10, 3003);
            room.StartedAt = DateTimeOffset.UtcNow.AddSeconds(-seconds);
            await SendFrameAsync(guest.S, 10, [.. Req(3009), (byte)'A', mine, 1, 3, 2, (byte)'B', theirs, 1, 3, 1]);
            await guest.Until(10, 3013);
            await SendFrameAsync(guest.S, 10, Req(3012));
            await guest.Until(10, 314);
        }
        uint Gp() => rig.Av("bori").Gp;
        await Play(40, 100);
        Assert(repo.BotStage("bori") == 0 && bot.Stage == 1, "ladder: a loss clears nothing");
        await Play(100, 40, 5);
        Assert(repo.BotStage("bori") == 0, "ladder: a game that is too short does not count");
        await Play(100, 40);
        Assert(await guest.Line("[단계]") == "[단계] 1단계를 이겼습니다. 300 GP를 받았습니다." && (await guest.Line("[단계]")).StartsWith("[단계] 다음은 2단계입니다. 상대 소환 수치 "), "ladder: told");
        Assert(repo.BotStage("bori") == 1 && bot is { Stage: 2, Cost: > 170 and <= 210 } && rig.Log("bori", 5).Contains("컴퓨터 1단계 첫 승리:300/0") && guest.Me.Avatar!.Gp == Gp(), $"ladder: paid and stronger ({bot.Cost}, {rig.Log("bori", 5)})");
        await Play(100, 40);
        await guest.Line("[단계] 2단계를 이겼습니다. 600 GP"); await guest.Line("[단계] 다음은 3단계");
        await Play(100, 40);
        await guest.Line("[단계] 3단계를 이겼습니다. 900 GP");
        Assert(await guest.Line("[단계]") == "[단계] 모든 단계를 이겼습니다!" && repo.BotStage("bori") == 3 && bot.Stage == 3, "ladder: the last stage");
        uint before = Gp();
        await Play(100, 40);
        Assert(await guest.Line("[단계]") == "[단계] 3단계를 이겼습니다." && Gp() - before < 300, "ladder: the first win only");

        // 팀전으로 바꾸고 시작한 판은 세지 않는다. 계정의 다른 아바타로도 보상은 한 번뿐이다
        repo.CreateAvatar("bori", 1, "셋째");
        Assert(repo.ClearBotStage(rig.Av("bori", 1), 3, 900) is null && repo.ClearBotStage(rig.Av("narae"), 2, 600) is null && repo.ClearBotStage(rig.Av("narae"), 1, 300) is { Gp: 300 }, "ladder: once per account, in order");
        rig.Db.Execute("UPDATE avatars SET gp = 1999999900 WHERE account_id = 'narae';");
        Assert(repo.ClearBotStage(rig.Av("narae"), 2, 600) is { Gp: 100, TotalGp: 2_000_000_000 } && repo.BotStage("narae") == 2, "ladder: clipped at the GP limit");
        await guest.Say("/봇 빼기");
        await guest.Until(10, 302);
        Assert(room.Slots[1] is null, "ladder: the opponent leaves with /봇 빼기");
        Console.WriteLine("[PASS] 65. Bot ladder: costs, room conditions, stronger opponent after a win, first reward only, short and lost games");
    }

    // 66. 채팅방 놀이: 주사위, 가위바위보의 승부와 숨기기, 음소거
    private static async Task RunRoomGameTestAsync(Encoding cp949)
    {
        Assert(Program.RpsWinner(0, 0) == 0 && Program.RpsWinner(1, 0) == 1 && Program.RpsWinner(2, 1) == 1 && Program.RpsWinner(0, 2) == 1 && Program.RpsWinner(0, 1) == 2 && Program.RpsWinner(1, 2) == 2 && Program.RpsWinner(2, 0) == 2, "room games: who wins");
        using var rig = new Rig(cp949);
        rig.Make("bori", "보리"); rig.Make("narae", "나래");
        var a = await rig.Enter("bori"); var b = await rig.Enter("narae");
        foreach (var g in new[] { a, b }) { await g.Go("/WorldMap/ChatRegion2/CT_Sea01"); await SendFrameAsync(g.S, 0, [0x01, 0x00, 0x0B, 0x00]); await g.Until(11, 9); }
        byte[] title = cp949.GetBytes("놀이방\0");
        await SendFrameAsync(a.S, 11, [1, 0, 0, 0, 0x20, 0]); // 빈 터 예약
        await a.Until(11, 4);
        await SendFrameAsync(a.S, 11, [3, 0, 0, 0, 4, 5, 0x04, (byte)title.Length, .. title, .. new byte[16]]);
        await a.Until(10, 4);
        await SendFrameAsync(a.S, 0, [0x01, 0x00, 0x0B, 0x00]);
        await a.Until(11, 3);
        await SendFrameAsync(b.S, 11, [0, 0, 0, 0, 0x20, 0]);
        await b.Until(10, 4);
        await SendFrameAsync(b.S, 0, [0x01, 0x00, 0x0B, 0x00]);
        await b.Until(11, 3);

        for (int i = 0; i < 20; i++)
        {
            await a.SayInRoom("/굴림");
            string line = await a.Line("[주사위]");
            Assert(line == await b.Line("[주사위]") && System.Text.RegularExpressions.Regex.Match(line, @"^\[주사위\] 보리 님 : (\d+) \(1~100\)$") is { Success: true } m && int.Parse(m.Groups[1].Value) is >= 1 and <= 100, $"room games: dice ({line})");
        }
        await a.SayInRoom("/대결 바위");
        Assert((await a.Line("[가위바위보] 바위")).Contains("냈습니다") && await b.Line("[가위바위보]") == "[가위바위보] 보리 님이 상대를 기다립니다.", "room games: the hand is not shown");
        await a.SayInRoom("/대결 가위"); // 다시 내면 바꾼 것이 된다
        await b.Line("[가위바위보]");
        await b.SayInRoom("/대결 보");
        Assert(await a.Line("[가위바위보] 보리 가위") == "[가위바위보] 보리 가위 : 보 나래" && await a.Line("[가위바위보]") == "[가위바위보] 보리 님이 이겼습니다!", "room games: result");
        await b.Line("[가위바위보] 보리 님이 이겼습니다!");
        await b.SayInRoom("/대결 주먹");
        await b.Line("[가위바위보] 예: /대결 바위"); await b.Line("[가위바위보] 두 사람이");
        // 말머리를 흉내 내지 못한다
        await b.SayInRoom("[주사위] 나래 님 : 100 (1~100)");
        Assert((await b.Notice()).Body.StartsWith("안내에 쓰는 말머리"), "room games: a result cannot be faked");
        // 상대가 나가면 기다리던 것은 없어진다
        await a.SayInRoom("/대결 바위");
        await b.Line("[가위바위보] 보리 님이 상대를");
        await a.Leave();
        await b.SayInRoom("/대결 보");
        await b.Line("[가위바위보] 보를 냈습니다."); Assert(await b.Line("[가위바위보]") == "[가위바위보] 나래 님이 상대를 기다립니다.", "room games: a hand of someone who left does not play");
        Console.WriteLine("[PASS] 66. Room games: dice, rock paper scissors with hidden hands, tags cannot be faked, leaving");
    }

    // 67. 퀴즈: 낼 시각, 고르는 순서, 먼저 맞힌 사람, 하루 횟수, 시간 초과, 채팅 칸, 관리와 거절
    private static async Task RunQuizTestAsync(Encoding cp949)
    {
        using var rig = new Rig(cp949);
        var (repo, world) = (rig.Repo, rig.World);
        rig.Make("bori", "보리"); rig.Make("narae", "나래");
        var tuning = world.Tuning = world.Tuning with { QuizEveryMinutes = 30, QuizFromHour = 19, QuizToHour = 23, QuizSeconds = 120, QuizGp = 500, QuizDailyWins = 2 };
        var day = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.FromHours(9));
        int Slots(ServerTuning t) => Enumerable.Range(0, 1440).Count(m => Program.QuizSlot(day.AddMinutes(m), t) is not null);
        Assert(Slots(tuning) == 8 && Program.QuizSlot(day.AddHours(19).AddSeconds(59), tuning) == "2026-12-28 19:00" && Program.QuizSlot(day.AddHours(23), tuning) is null && Program.QuizSlot(day.AddHours(19).AddMinutes(1), tuning) is null, "quiz: every 30 minutes from 19 to 23");
        Assert(Slots(tuning with { QuizFromHour = 22, QuizToHour = 2 }) == 8 && Program.QuizSlot(day.AddHours(1), tuning with { QuizFromHour = 22, QuizToHour = 2 }) is not null && Slots(tuning with { QuizFromHour = 0, QuizToHour = 0 }) == 48 && Slots(tuning with { QuizEveryMinutes = 0 }) == 0, "quiz: past midnight, all day, off");

        Task<AdminResponse> Save(string question, string answers, bool on = true, long id = 0) => rig.Do(new("saveQuiz") { Quiz = new(id, question, answers, on, null) });
        Assert((await Save(" 대한민국의\n수도는? ", "서울, 서울시,서울, ")).Ok, "quiz: saved");
        var first = repo.ListQuizzes().Single();
        Assert(first is { Question: "대한민국의 수도는?", Answers: "서울, 서울시" }, $"quiz: tidied ({first})");
        Assert((await rig.Do(new("askQuiz"))) is { Ok: false, Message: "문제를 볼 접속자가 없습니다." }, "quiz: nobody to ask");
        foreach (var bad in new[] { await Save("", "가"), await Save("문제", " , "), await Save(new string('가', AdminQuiz.MaxQuestion + 1), "가"), await Save("문제", new string('가', AdminQuiz.MaxAnswers + 1)), await Save("문제 😀", "가"), await Save("대한민국의 수도는?", "부산"), await Save("문제", "가", id: 99), await rig.Do(new("saveQuiz")), await rig.Do(new("deleteQuiz") { Quiz = new(99, "", "", true, null) }) })
            Assert(!bad.Ok, "quiz: refused");

        var a = await rig.Enter("bori"); var b = await rig.Enter("narae");
        await a.Go("/WorldMap/MainStreet"); await b.Go("/WorldMap/MainStreet");
        var at = day.AddHours(19);
        Program.TickQuiz(world, at.AddMinutes(-1));
        Assert(world.Quiz is null, "quiz: not yet");
        Program.TickQuiz(world, at); Program.TickQuiz(world, at.AddSeconds(1));
        Assert(await a.Line("[퀴즈]") == "[퀴즈] 대한민국의 수도는?" && await b.Line("[퀴즈] 120초") == "[퀴즈] 120초 안에 /정답 답 으로 맞혀 보세요." && world.Quiz is { } round && round.EndsAt == at.AddSeconds(120), "quiz: asked in the chat");
        Assert(!(await rig.Do(new("askQuiz") { Quiz = first })).Ok, "quiz: one at a time");
        uint gp = a.Me.Avatar!.Gp;
        string Answer(Guest who, string text, int seconds = 5) => Program.AnswerQuiz(who.Me, text, repo, world, at.AddSeconds(seconds));
        Assert(Answer(a, "부산") == "[퀴즈] 정답이 아닙니다." && Answer(a, "") == "[퀴즈] 대한민국의 수도는?" && Answer(a, "서울", 120).EndsWith("문제가 없습니다."), "quiz: wrong, empty and late");
        Assert(Answer(a, " 서 울 시 ") == "[퀴즈] 정답입니다! 500 GP를 받았습니다." && a.Me.Avatar.Gp == gp + 500 && rig.Av("bori").Gp == gp + 500 && rig.Log("bori").EndsWith(":500/0") && rig.Log("bori").StartsWith("퀴즈"), $"quiz: right ({rig.Log("bori")})");
        Assert(await b.Line("[퀴즈] 보리") == "[퀴즈] 보리 님이 맞혔습니다. 정답은 서울입니다." && Answer(b, "서울").EndsWith("문제가 없습니다."), "quiz: the first one only");
        Program.TickQuiz(world, at.AddSeconds(30));
        Assert(world.Quiz is null, "quiz: once per slot");
        // 낸 문제는 7일 쉰다. 아직 내지 않은 것부터
        Program.TickQuiz(world, at.AddMinutes(30));
        Assert(world.Quiz is null && (await Save("물의 끓는점은?", "100, 100도")).Ok && (await Save("쉬는 문제", "가", on: false)).Ok && repo.NextQuiz(at)!.Question == "물의 끓는점은?" && repo.NextQuiz(at.AddDays(8))!.Question == "물의 끓는점은?", "quiz: unasked ones first, not the resting one");
        at = day.AddHours(20);
        Program.TickQuiz(world, at);
        Program.TickQuiz(world, at.AddSeconds(120));
        Assert(await a.Line("[퀴즈] 시간") == "[퀴즈] 시간이 다 됐습니다. 정답은 100입니다." && world.Quiz is null, "quiz: time over");
        // 하루 횟수를 채우면 문제를 닫지 못한다
        for (int i = 0; i < 2; i++)
        {
            world.Quiz = new(1, "시험", ["가"], at.AddMinutes(9));
            string said = Answer(a, "가");
            Assert(i == 0 ? said.StartsWith("[퀴즈] 정답") : said == "[퀴즈] 맞았지만 하루에 2번까지만 받습니다." && world.Quiz is not null, $"quiz: daily limit ({said})");
        }
        // 채팅 칸으로 맞힌다
        world.Quiz = new(1, "시험", ["가나"], DateTimeOffset.UtcNow.AddMinutes(1));
        await b.Say("/정답은 뭘까");
        Assert(await b.Line("/정답은") == "/정답은 뭘까", "quiz: other words are chat");
        await b.Say("/정답 가 나");
        // 앞에서 보낸 "보리 님이 맞혔습니다"가 늦게 올 수 있어 머리말만으로 기다리지 않는다
        Assert(await b.Line("[퀴즈] 정답") == "[퀴즈] 정답입니다! 500 GP를 받았습니다." && world.Quiz is null, "quiz: /정답");
        Assert((await rig.Do(new("askQuiz") { Quiz = first })) is { Ok: true, Message: "2명에게 문제를 냈습니다: 대한민국의 수도는?" } && world.Quiz!.Id == first.Id, "quiz: the operator asks now");
        Assert((await rig.Do(new("deleteQuiz") { Quiz = first })).Ok && (await rig.Do(new("quizzes"))).Quizzes!.Count == 2 && Answer(b, "부산", 0) == "[퀴즈] 정답이 아닙니다.", "quiz: deleting does not stop a running one");
        Console.WriteLine("[PASS] 67. Quiz: schedule, order, first answer wins, daily limit, time over, chat command, admin");
    }

    // 68. 주사위 대회: 신청, 대진과 부전승, 경기 결과, 회전, 상금, 시간 초과, 다시 켜기, 취소, 관리와 거절
    private static async Task RunTournamentTestAsync(Encoding cp949)
    {
        using var rig = new Rig(cp949);
        var (repo, world) = (rig.Repo, rig.World);
        string[] ids = ["bori", "narae", "daon", "sol", "haneul"], names = ["보리", "나래", "다온", "솔", "하늘"];
        for (int i = 0; i < 5; i++) rig.Make(ids[i], names[i]);
        rig.Make("bori", "둘째");
        var now = DateTimeOffset.UtcNow;
        string Ask(string id, string what = "", DateTimeOffset? at = null, int slot = 0) => Program.TournamentAnswer(what, rig.Av(id, slot), repo, world, at ?? now);
        Task<AdminResponse> Add(string name, DateTimeOffset start, int minutes = 30, int max = 5, long gp1 = 1000, long gp2 = 500) => rig.Do(new("addTournament") { Tournament = new(0, name, start, minutes, max, gp1, gp2) });

        Assert(Ask("bori") == "지금은 열린 대회가 없습니다." && Ask("bori", "참가") == "지금은 열린 대회가 없습니다." && Ask("bori", "취소") == "신청한 대회가 없습니다.", "tournament: none");
        foreach (var bad in new[] { await Add("", now.AddHours(1)), await Add(new string('가', 21), now.AddHours(1)), await Add("대회 😀", now.AddHours(1)), await Add("대회", now.AddMinutes(-1)), await Add("대회", now.AddDays(61)), await Add("대회", now.AddHours(1), 9), await Add("대회", now.AddHours(1), 1441),
            await Add("대회", now.AddHours(1), 30, 1), await Add("대회", now.AddHours(1), 30, 33), await Add("대회", now.AddHours(1), gp1: -1), await Add("대회", now.AddHours(1), gp2: 10_000_001), await rig.Do(new("addTournament")), await rig.Do(new("setMatchWinner")) }) Assert(!bad.Ok, "tournament: refused");
        var start = now.AddHours(1);
        Assert((await Add("겨울 대회", start)).Ok && (await Add("또 대회", start)) is { Ok: false, Message: { } busy } && busy.Contains("한 번에 하나만"), "tournament: one at a time");
        Assert(Ask("bori").Contains("상금 : 우승 1,000 GP, 준우승 500 GP\n참가 0/5명\n참가하려면 /대회 참가"), $"tournament: open ({Ask("bori")})");
        foreach (string id in ids) Assert(Ask(id, "참가").StartsWith("'겨울 대회' 대회에 신청했습니다."), $"tournament: {id} joins");
        Assert(Ask("bori", "참가") == "이미 신청했습니다." && Ask("bori", "참가", slot: 1).Contains("보리 아바타로 이미") && Ask("haneul", "취소").Contains("취소했습니다") && Ask("haneul", "참가").Contains("신청했습니다") && Ask("bori").Contains("참가 5/5명 : 보리, 나래, 다온, 솔, 하늘\n신청했습니다."), "tournament: once per account, cancel");

        // 시작: 다섯 명이면 두 경기와 부전승 하나
        Program.TickTournament(world, start.AddSeconds(-1));
        Assert(world.Tournament!.State == TournamentState.Open, "tournament: not yet");
        Program.TickTournament(world, start);
        var t = world.Tournament!;
        Assert(t is { State: TournamentState.Running, Round: 1 } && t.Matches.Count == 3 && t.Matches[^1] is { B: null, Winner: not null } && t.Matches.SelectMany(m => new[] { m.A, m.B ?? 0 }).Where(x => x != 0).Distinct().Count() == 5, "tournament: drawn");
        Assert(Ask("haneul", "참가").StartsWith("이미 시작한") && Ask("bori", "취소").StartsWith("이미 시작한"), "tournament: closed");
        string Id(long player) => t.Players.Find(p => p.Id == player)!.Account;
        ClientSession Who(string id) => world.Sessions.Values.FirstOrDefault(s => s.AccountId == id) ?? rig.Sit(id);
        // 방 하나에서 한 판. 앞사람의 진행률, 뒷사람의 진행률
        void Game(string a, string b, byte pa, byte pb, string? gone = null, bool withBot = false, uint seconds = 9999)
        {
            List<ClientSession> players = [Who(a), Who(b)];
            var goals = new List<byte> { pa, pb };
            if (withBot) { players.Add(new() { SessionId = 9000, Stream = Stream.Null, IsBot = true, Avatar = rig.Av(a) }); goals.Add(0); }
            var r = new D1Room { No = 0, Town = "D1_Ispin_1", TeamAtStart = new byte[players.Count], ElapsedAtEnd = seconds };
            r.Players.AddRange(players);
            foreach (var p in players) if (!p.IsBot && p.AccountId != gone) r.Active.Add(p.SessionId);
            r.Results = goals.SelectMany(g => new byte[] { (byte)'A', g, 1, 0, 0 }).ToArray();
            Program.SettleTournamentGame(r, Program.D1Outcomes(r), world);
        }
        var (m1, m2) = (t.Matches[0], t.Matches[1]);
        Game(Id(m1.A), Id(m2.A), 100, 40);
        Game(Id(m1.A), Id(m1.B!.Value), 100, 40, withBot: true);
        Game(Id(m1.A), Id(m1.B!.Value), 100, 40, seconds: 10);
        Assert(world.Tournament!.Matches.Count(m => m.Winner is null) == 2, "tournament: other games do not count");
        Game(Id(m1.B!.Value), Id(m1.A), 100, 40);
        Assert(world.Tournament!.Matches[0].Winner == m1.B && Ask(Id(m1.B!.Value)).Contains("이겼습니다. 다음 회전") && Ask(Id(m1.A)).Contains("졌습니다."), "tournament: a win decides the match");
        Game(Id(m1.A), Id(m1.B!.Value), 100, 40);
        Assert(world.Tournament!.Matches[0].Winner == m1.B, "tournament: decided once");
        Game(Id(m2.A), Id(m2.B!.Value), 10, 40, gone: Id(m2.A));
        t = world.Tournament!;
        var semi = t.Matches.First(m => m.Round == 2);
        Assert(t is { Round: 2 } && t.Matches.Count(m => m.Round == 2) == 2 && semi.B is not null && t.Matches[^1].B is null && Id(semi.A) == Id(t.Matches[2].A), "tournament: leaving loses, the one with the bye plays next");
        // 시간 초과: 접속한 사람이 올라간다
        world.Sessions.Clear();
        Who(Id(semi.B!.Value));
        Program.TickTournament(world, t.RoundEndsAt!.Value.AddSeconds(-1));
        Assert(world.Tournament!.Round == 2, "tournament: still time");
        Program.TickTournament(world, t.RoundEndsAt!.Value);
        t = world.Tournament!;
        Assert(t.Round == 3 && t.Matches.Find(m => m.Id == semi.Id)!.Winner == semi.B, "tournament: the one who is online goes on");

        // 결승을 앞두고 서버를 다시 켠다. 지난 시각은 미룬다
        rig.Db.Execute("UPDATE tournaments SET round_ends = 100;");
        world.Tournament = null; world.Sessions.Clear();
        Program.ResumeTournament(world, now);
        Assert(world.Tournament is { Round: 3 } && world.Tournament.RoundEndsAt >= now.AddMinutes(29), "tournament: resumed with time to play");
        var last = t.Matches[^1];
        string champion = Id(last.A), second = Id(last.B!.Value);
        // 접속한 우승자는 바로, 접속하지 않은 준우승자는 다음에 접속할 때 알린다
        var guest = await rig.Enter(champion);
        await guest.Go("/WorldMap");
        var (title, body) = await guest.Notice();
        Assert(title == "주사위 대회" && body.StartsWith("[겨울 대회] 결승 상대는 ") && body.Contains("까지 주사위 방에서"), $"tournament: told at login ({title}|{body})");
        await guest.Go("/WorldMap/MainStreet");
        uint gpA = rig.Av(champion).Gp, gpB = rig.Av(second).Gp;
        Assert(!(await rig.Do(new("setMatchWinner") { MatchId = m1.Id, PlayerId = m1.A })).Ok && !(await rig.Do(new("setMatchWinner") { MatchId = last.Id, PlayerId = 9999 })).Ok, "tournament: only an open match and its players");
        Assert((await rig.Do(new("setMatchWinner") { MatchId = last.Id, PlayerId = last.A })).Ok && world.Tournament is null, "tournament: the operator decides");
        Assert(await guest.Line("[대회] '겨울 대회' 우승으로") == "[대회] '겨울 대회' 우승으로 1,000 GP를 받았습니다." && rig.Av(champion).Gp == gpA + 1000 && guest.Me.Avatar!.Gp == gpA + 1000 && rig.Av(second).Gp == gpB + 500, "tournament: prizes");
        Assert(rig.Log(champion).EndsWith(":1000/0") && rig.Log(champion).Contains("겨울 대회") && Ask("bori").EndsWith($"지난 대회 '겨울 대회' 우승 : {rig.Av(champion).Name}"), $"tournament: records ({rig.Log(champion)})");
        await Task.Delay(100);
        Assert(repo.TakeUntoldTournamentPrizes(rig.Av(champion).Id).Count == 0, "tournament: told once");
        var other = await rig.Enter(second);
        await other.Go("/WorldMap");
        Assert((await other.Notice()).Body.Contains("'겨울 대회' 준우승으로 500 GP를 받았습니다."), "tournament: the runner-up hears at the next login");
        await other.Go("/WorldMap/MainStreet");

        // 신청이 모자라면 취소. 진행 중에 지운 아바타와 계정도 문제없다
        Assert((await Add("작은 대회", now.AddMinutes(5))).Ok && Ask("sol", "참가").Contains("신청") && (await rig.Do(new("tournaments"))).Tournaments![0].Players.Count == 1, "tournament: another one");
        Program.TickTournament(world, now.AddMinutes(5));
        Assert(world.Tournament is null && repo.ListTournaments()[0].State == TournamentState.Cancelled, "tournament: too few players");
        Assert((await Add("셋째 대회", now.AddMinutes(5), gp1: 0, gp2: 0)).Ok, "tournament: third");
        foreach (string id in new[] { "daon", "sol", "haneul" }) Ask(id, "참가");
        await guest.Leave(); await other.Leave(); world.Sessions.Clear();
        repo.DeleteAccount("haneul");
        Program.TickTournament(world, now.AddMinutes(5));
        Assert(world.Tournament is { Round: 1 } two && two.Matches.Count == 1, "tournament: a deleted player is not drawn");
        repo.DeleteAccount("daon");
        Who("sol");
        Program.TickTournament(world, world.Tournament!.RoundEndsAt!.Value);
        Assert(world.Tournament is null && repo.ListTournaments()[0] is { State: TournamentState.Done } done && done.Players.Single(p => p.Place == 1).Name == "솔" && done.Players.Single(p => p.Place == 2).Name == "다온", "tournament: a deleted opponent loses");
        // 운영자가 취소하고 기록을 지운다
        await Add("넷째 대회", now.AddMinutes(5));
        var fourth = world.Tournament!;
        Assert((await rig.Do(new("deleteTournament") { Tournament = fourth })).Message!.StartsWith("대회를 취소") && world.Tournament is null && (await rig.Do(new("deleteTournament") { Tournament = fourth })).Message!.StartsWith("대회 기록을") && !(await rig.Do(new("deleteTournament") { Tournament = fourth })).Ok, "tournament: cancel, then delete");
        Assert(rig.Db.Query("SELECT 1 AS x FROM tournament_players WHERE tournament_id = ?;", fourth.Id).Count == 0, "tournament: players go with it");
        Console.WriteLine("[PASS] 68. Tournament: sign-up, draw with a bye, games decide, rounds, prizes, time over, restart, cancel, admin");
    }
}
