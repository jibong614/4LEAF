using System.Globalization;

namespace FourLeafServer;

/// <summary>한 달 순위로 준 보상. NewGp 는 받은 뒤의 잔액이다.</summary>
internal sealed record DicePrize(string Month, long AvatarId, string Name, int Rank, long Gp, uint NewGp);

/// <summary>
/// 주사위의 잔영 월간 순위 보상. 한국 시각으로 달이 바뀌면 지난달 순위(DiceRanks)의 1~3위 아바타에게 GP 를 준다.
/// 그때 서버가 꺼져 있었으면 다음에 켤 때 준다. 정산한 달은 dice_month_ends 에 적어 두 번 주지 않고, 이 기능을 넣기 전 달은 주지 않는다.
/// 보상을 꺼 둔 채 지난 달도 정산한 것으로 적는다. 나중에 켰을 때 지난 달을 몰아 주지 않기 위해서다.
/// </summary>
public static partial class Program
{
    internal static string MonthOf(DateTimeOffset now) => KstDay(now)[..7];
    internal static string AddMonths(string month, int n)
        => DateTime.ParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture).AddMonths(n).ToString("yyyy-MM", CultureInfo.InvariantCulture);
    private static string MonthName(string month) => $"{int.Parse(month.AsSpan(5), CultureInfo.InvariantCulture)}월";

    /// <summary>1초마다 부른다. 달이 바뀐 것을 처음 본 때에만 DB 를 읽는다.</summary>
    internal static void TickDicePrizes(WorldState world, DateTimeOffset now)
    {
        string month = MonthOf(now.AddMinutes(-1)); // 자정 직전에 끝난 판이 저장된 뒤에 정산한다
        if (world.Repo is not { } repo || world.DicePrizeMonth == month || now < world.DicePrizeRetry) return;
        world.DicePrizeRetry = now.AddMinutes(1); // 실패하면 1분 뒤에 다시 한다
        var prizes = repo.PayDiceMonths(month, world.Tuning);
        world.DicePrizeMonth = month;
        world.DicePrizeRetry = default;
        if (prizes.Count == 0) return;
        var online = OnlineAvatars(world);
        foreach (var p in prizes)
        {
            Console.WriteLine($"[순위 보상] {p.Month} {p.Rank}위 {p.Name}: {p.Gp} GP");
            if (!online.TryGetValue(p.AvatarId, out var s)) continue;
            if (s.Avatar is { } av && av.Id == p.AvatarId) s.Avatar = av with { Gp = p.NewGp }; // 그 사이 장착 등이 바뀌었을 수 있으므로 GP 만 옮긴다
            _ = Task.Run(async () =>
            {
                try
                {
                    if (await SafeOwnLineAsync(s, "[순위 보상] " + PrizeText(p.Month, p.Rank, p.Gp), world)) repo.DicePrizeTold(p.Month, p.AvatarId);
                    else s.PrizesWaiting = true; // 채팅 칸이 없는 화면이면 다음 지역 화면의 안내 창에서 알린다
                }
                catch (Exception ex) { Console.WriteLine($"[순위 보상] 알림을 남기지 못했습니다: {ex.Message}"); }
            });
        }
    }

    private static string PrizeText(string month, int rank, long gp) => $"{MonthName(month)} 주사위 순위 {rank}위로 {gp:N0} GP를 받았습니다.";

    /// <summary>아직 알리지 않은 순위 보상. ShowRewardsAsync 가 다른 소식과 한 창에 띄운다.</summary>
    private static List<string> UntoldPrizes(ClientSession session, WorldState world)
    {
        if (!session.PrizesWaiting || session.Avatar is not { } av || world.Repo is not { } repo) return [];
        session.PrizesWaiting = false;
        return [.. repo.TakeUntoldDicePrizes(av.Id).Select(p => PrizeText(p.Month, p.Rank, p.Gp)), .. repo.TakeUntoldTournamentPrizes(av.Id).Select(p => TournamentPrizeText(p.Name, p.Place, p.Gp))];
    }

    /// <summary>"/순위 이번달" 아래에 붙이는 보상 안내. 보상을 쓰지 않으면 비어 있다.</summary>
    private static List<string> PrizeRuleLines(ServerTuning tuning)
        => !tuning.HasDicePrize ? [] :
            [$"[보상] 1위 {tuning.DicePrize1:N0}, 2위 {tuning.DicePrize2:N0}, 3위 {tuning.DicePrize3:N0} GP", $"사람과 {tuning.DicePrizeGames}판 이상 하면 다음 달 1일에 받습니다."];
}

public sealed partial class GameRepository
{
    /// <summary>아직 정산하지 않은 지난 달들의 순위 보상을 준다. current 는 지금 달("2026-12")이다.</summary>
    internal List<DicePrize> PayDiceMonths(string current, ServerTuning tuning) => _db.Transaction(() =>
    {
        void End(string month) => _db.Execute("INSERT INTO dice_month_ends (month) VALUES (?);", month);
        var paid = new List<DicePrize>();
        if (_db.Query("SELECT MAX(month) AS month FROM dice_month_ends;").Single()["month"] is not string last)
        {
            End(Program.AddMonths(current, -1)); // 처음 켰다. 이번 달부터 준다
            return paid;
        }
        for (string month = Program.AddMonths(last, 1); string.CompareOrdinal(month, current) < 0; month = Program.AddMonths(month, 1))
        {
            End(month);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in DiceRanks(month).TakeWhile(r => r.Rank is <= 3))
            {
                // 여러 아바타로 순위에 들어도 한 계정은 가장 높은 순위 하나만 받는다
                if (r.Wins == 0 || r.Wins + r.Losses < tuning.DicePrizeGames || !seen.Add(r.Account)) continue;
                long gp = Convert.ToInt64(_db.Query("SELECT gp FROM avatars WHERE id = ?;", r.AvatarId).Single()["gp"]);
                int prize = (int)Math.Clamp(MaxGp - gp, 0, r.Rank switch { 1 => tuning.DicePrize1, 2 => tuning.DicePrize2, _ => tuning.DicePrize3 });
                if (prize == 0) continue;
                var (ok, newGp, _) = AdjustPointsCore(r.AvatarId, prize, 0, $"Dice rank {month} {r.Rank}");
                if (!ok) throw new InvalidOperationException("순위 보상을 저장하지 못했습니다."); // 한 달을 통째로 되돌리고 다시 한다
                _db.Execute("INSERT INTO dice_prizes (month, avatar_id, place, gp) VALUES (?, ?, ?, ?);", month, r.AvatarId, r.Rank, prize);
                paid.Add(new(month, r.AvatarId, r.Avatar, r.Rank!.Value, prize, newGp));
            }
        }
        return paid;
    });

    internal void DicePrizeTold(string month, long avatarId) => _db.Execute("UPDATE dice_prizes SET told = 1 WHERE month = ? AND avatar_id = ?;", month, avatarId);

    /// <summary>아바타가 받고 아직 알리지 않은 보상을 돌려주고 알린 것으로 적는다.</summary>
    internal List<(string Month, int Rank, long Gp)> TakeUntoldDicePrizes(long avatarId) => _db.Transaction(() =>
    {
        var prizes = _db.Query("SELECT month, place, gp FROM dice_prizes WHERE avatar_id = ? AND told = 0 ORDER BY month;", avatarId)
            .ConvertAll(r => ((string)r["month"]!, Convert.ToInt32(r["place"]), Convert.ToInt64(r["gp"])));
        if (prizes.Count > 0) _db.Execute("UPDATE dice_prizes SET told = 1 WHERE avatar_id = ? AND told = 0;", avatarId);
        return prizes;
    });

    /// <summary>한 달의 순위에 그 달에 준 보상을 붙인다.</summary>
    internal List<AdminDiceRank> DiceRanksWithPrizes(string month)
    {
        var prizes = _db.Query("SELECT avatar_id, gp FROM dice_prizes WHERE month = ?;", month).ToDictionary(r => Convert.ToInt64(r["avatar_id"]), r => Convert.ToInt64(r["gp"]));
        return DiceRanks(month).ConvertAll(r => r with { PrizeGp = prizes.GetValueOrDefault(r.AvatarId) });
    }
}
