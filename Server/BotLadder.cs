namespace FourLeafServer;

/// <summary>
/// 컴퓨터 단계별 도전. 주사위 방에 혼자 있을 때 "/단계 도전"을 입력하면 다음 단계의 컴퓨터가 들어온다. 이기면 상대가 더 강한 덱으로 바뀐다.
/// 단계는 상대 덱의 소환 수치로만 정한다(ServerTuning 의 LadderFirstCost, LadderStepCost). 보상은 계정마다 단계에서 처음 이겼을 때 한 번만 준다.
/// 전적에 넣는 판만 세므로 너무 짧은 판이나 도중에 나간 판은 이긴 것이 되지 않는다.
/// </summary>
public static partial class Program
{
    private const string LadderHelp = "/단계 를 입력하면 점점 강해지는 컴퓨터에 도전합니다.";
    private const string LadderBotName = "단계컴퓨터";

    internal static int LadderCost(int stage, ServerTuning tuning) => tuning.LadderFirstCost + (stage - 1) * tuning.LadderStepCost;
    private static long LadderPrize(int stage, ServerTuning tuning) => Math.Min(MaxGiftGp, (long)stage * tuning.LadderGp);
    private static bool LadderFits(int stage, byte limit, ServerTuning tuning) => limit >= 9 || limit * 50 >= LadderCost(stage, tuning);

    private static bool LadderJoin(string text) => text.Replace(" ", "").Trim() is "/단계도전" or "/단계시작";

    private static bool LadderCommandHandled(ClientSession session, string text, WorldState world)
    {
        if (!LadderJoin(text) && text.Trim() != "/단계") return false;
        if (session.AccountId is { } account && world.Repo is { } repo && session.Avatar is not null)
            _ = SafeNoticeAsync(session, "단계 도전", LadderText(repo.BotStage(account), world.Tuning));
        return true;
    }

    internal static string LadderText(int cleared, ServerTuning tuning)
    {
        int stages = tuning.LadderStages;
        if (stages <= 0) return "지금은 단계 도전을 쓰지 않습니다.";
        var lines = new List<string> { cleared == 0 ? $"컴퓨터 상대가 모두 {stages}단계 있습니다." : $"{Math.Min(cleared, stages)}단계까지 이겼습니다. 모두 {stages}단계입니다." };
        if (cleared >= stages) lines.Add("모든 단계를 이겼습니다. 마지막 단계는 언제든 다시 할 수 있습니다.");
        else lines.Add($"다음 {cleared + 1}단계 : 상대 소환 수치 {LadderCost(cleared + 1, tuning):N0}" + (LadderPrize(cleared + 1, tuning) is > 0 and var gp ? $", 처음 이기면 {gp:N0} GP" : ""));
        lines.Add("주사위 방을 만들고 혼자 있을 때 채팅 칸에\n/단계 도전 을 입력하면 상대가 들어옵니다.");
        return string.Join('\n', lines);
    }

    private static async Task LadderJoinAsync(ClientSession session, D1Room r, bool isHost, WorldState world)
    {
        var tuning = world.Tuning;
        if (tuning.LadderStages <= 0) { await D1NoticeAsync(session, "지금은 단계 도전을 쓰지 않습니다."); return; }
        if (!isHost) { await SendPacketAsync(session, 10, Pw(307).U32(8).ToArray()); return; }
        if (r.Playing) { await D1NoticeAsync(session, "게임 중에는 할 수 없습니다."); return; }
        if (r.Slots.Any(x => x is { Stage: > 0 })) { await D1NoticeAsync(session, "단계 상대가 이미 들어와 있습니다."); return; }
        if (r.Cur > 1) { await D1NoticeAsync(session, "혼자 있는 방에서 할 수 있습니다. 컴퓨터는 /봇 빼기로 내보내세요."); return; }
        if (r.TeamMode != 0) { await D1NoticeAsync(session, "팀전이 아닌 방에서 할 수 있습니다."); return; }
        if (world.Repo is not { } repo || session.AccountId is not { } account) return;
        int stage = Math.Min(repo.BotStage(account) + 1, tuning.LadderStages), cost = LadderCost(stage, tuning);
        if (!LadderFits(stage, r.Limit, tuning)) { await D1NoticeAsync(session, $"{stage}단계는 소환 한도를 {cost} 이상으로 바꿔야 합니다."); return; }
        if (D1PickBotDeck(world, r.Limit, cost, full: true) is not { } deck) { await D1NoticeAsync(session, NoBotDeck); return; }
        await D1AddBotAsync(r, Array.FindIndex(r.Slots, x => x is null), LadderBotName, deck, 0, stage, world);
        await D1NoticeAsync(session, $"[단계] {stage}단계 상대입니다. 소환 수치 {deck.Cost}.");
    }

    /// <summary>지금 시작하는 판이 단계별 도전이면 그 단계, 아니면 0. 상대가 들어온 뒤에 방을 바꿨을 수 있어 시작할 때 다시 본다.</summary>
    private static int LadderStageOf(D1Room r, WorldState world)
    {
        if (r.Slots.FirstOrDefault(x => x is { Stage: > 0 }) is not { } bot) return 0;
        if (r.Cur == 2 && r.HasHuman && r.TeamMode == 0 && bot.Stage <= world.Tuning.LadderStages && LadderFits(bot.Stage, r.Limit, world.Tuning)) return bot.Stage;
        foreach (var s in r.Members.Where(s => !s.IsBot)) TellLines(s, world, "[단계] 둘이서 하는 개인전이 아니거나 소환 한도가 낮아", "[단계] 이번 판은 단계로 세지 않습니다.");
        return 0;
    }

    /// <summary>단계의 상대를 이겼으면 보상을 주고 알릴 말을 돌려준다. 대기실로 돌아올 때 r.Lock 안에서 부른다.</summary>
    private static string? LadderWon(ClientSession session, D1Room r, DiceResult played, WorldState world)
    {
        if (r.LadderStage <= 0 || played.Outcome != DiceOutcome.Win || session.Avatar is not { } av || world.Repo is not { } repo) return null;
        try
        {
            int stage = r.LadderStage;
            var paid = repo.ClearBotStage(av, stage, LadderPrize(stage, world.Tuning));
            if (paid is { } p)
            {
                if (session.Avatar is { } current) session.Avatar = current with { Gp = p.TotalGp };
                Console.WriteLine($"    -> Bot stage {stage} cleared: +{p.Gp} GP (avatar={av.Name})");
            }
            return $"[단계] {stage}단계를 이겼습니다." + (paid is { Gp: > 0 and var gp } ? $" {gp:N0} GP를 받았습니다." : "");
        }
        catch (Exception ex) { Console.WriteLine($"[단계] 남기지 못했습니다: {ex.Message}"); return null; }
    }

    /// <summary>이겼다고 알리고(won), 방에 남은 상대를 다음 단계의 덱으로 바꾼다. r.Lock 안에서 부른다.</summary>
    private static async Task LadderNextAsync(ClientSession session, D1Room r, string won, WorldState world)
    {
        void Tell(string next) => TellLines(session, world, won, next); // 차례대로 나오게 한 번에 보낸다
        var tuning = world.Tuning;
        int at = Array.FindIndex(r.Slots, x => x is { Stage: > 0 });
        if (at < 0 || r.Slots[at] is not { } bot || world.Repo is not { } repo || session.AccountId is not { } account) { TellLines(session, world, won); return; }
        int next = Math.Min(repo.BotStage(account) + 1, tuning.LadderStages), cost = LadderCost(next, tuning);
        if (next == bot.Stage || next < 1) { Tell("[단계] 모든 단계를 이겼습니다!"); return; }
        if (!LadderFits(next, r.Limit, tuning)) { Tell($"[단계] 다음 {next}단계는 소환 한도를 {cost} 이상으로 바꿔야 합니다."); return; }
        if (D1PickBotDeck(world, r.Limit, cost, full: true) is not { } deck) { TellLines(session, world, won); return; }
        Array.Clear(bot.Cards);
        deck.Cards.CopyTo(bot.Cards, 0);
        bot.Cost = deck.Cost;
        bot.Stage = next;
        await D1ToRoomAsync(r, Pw(306).U8(at).U32(2).U16(bot.Cost).ToArray());
        Tell($"[단계] 다음은 {next}단계입니다. 상대 소환 수치 {bot.Cost}.");
    }
}

public sealed partial class GameRepository
{
    internal int BotStage(string account) => _db.Query("SELECT bot_stage FROM accounts WHERE id = ?;", account).SingleOrDefault() is { } row ? Convert.ToInt32(row["bot_stage"]) : 0;

    /// <summary>처음 이긴 단계면 적고 준 GP 를 돌려준다. 이미 이긴 단계면 null.</summary>
    internal (long Gp, uint TotalGp)? ClearBotStage(AvatarRecord av, int stage, long gp) => _db.Transaction<(long, uint)?>(() =>
    {
        if (BotStage(av.AccountId) != stage - 1) return null;
        _db.Execute("UPDATE accounts SET bot_stage = ? WHERE id = ?;", stage, av.AccountId);
        uint before = AwardPointsCore(av, 0, 0, "").Avatar.Gp; // 지금 잔액
        uint after = AwardPointsCore(av, (int)Math.Clamp(MaxGp - before, 0, gp), 0, $"Ladder {stage}").Avatar.Gp;
        return (after - before, after);
    });
}
