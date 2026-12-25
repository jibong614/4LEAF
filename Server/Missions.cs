using System.Globalization;

namespace FourLeafServer;

/// <summary>임무의 종류. 값은 DB 에 남으므로 바꾸지 않는다. All 은 그날 임무를 모두 마친 보너스다.</summary>
internal enum MissionKind { All = 0, Play = 1, Dice = 2, DiceWin = 3, DicePeople = 4, Buy = 5, Visit = 6 }

internal readonly record struct Mission(MissionKind Kind, int Target)
{
    public string Text => Kind switch
    {
        MissionKind.Play => $"{Target:N0}분 접속하기",
        MissionKind.Dice => $"주사위의 잔영 {Target:N0}판 하기",
        MissionKind.DiceWin => $"주사위의 잔영 {Target:N0}번 이기기",
        MissionKind.DicePeople => $"사람과 주사위 {Target:N0}판 하기",
        MissionKind.Buy => $"상점에서 {Target:N0}개 사기",
        MissionKind.Visit => $"서로 다른 곳 {Target:N0}곳 가기",
        _ => ""
    };
}

/// <summary>마친 임무 하나에 준 것. AllDone 이면 그날 임무를 모두 마쳤고 BonusGp 를 더 받았다.</summary>
internal readonly record struct MissionPay(long Gp, bool AllDone, long BonusGp, uint TotalGp);

/// <summary>
/// 오늘의 임무. 한국 날짜마다 ServerTuning 에 적은 종류 가운데 몇 개를 뽑고, 마치면 GP 와 경험치를 준다.
/// 날짜로만 뽑으므로 모든 사람이 같은 임무를 받고 서버를 다시 켜도 그대로다. 진행은 계정마다 세어 아바타를 바꿔도 한 번만 받는다.
/// 주사위는 전적에 넣는 판만 센다(너무 짧은 판과 도중에 나간 판은 빠진다).
/// </summary>
public static partial class Program
{
    private const string MissionHelp = "/임무 를 입력하면 오늘의 임무를 봅니다.";

    internal static List<Mission> MissionsOf(string day, ServerTuning tuning)
    {
        // string.GetHashCode 는 서버를 켤 때마다 달라진다
        static uint Order(string text)
        {
            uint hash = 2166136261;
            foreach (char c in text) hash = (hash ^ c) * 16777619;
            hash ^= hash >> 15; hash *= 2246822519; // 날짜의 끝자리만 달라도 순서가 고루 섞이게
            return hash ^ hash >> 13;
        }
        Mission[] all =
        [
            new(MissionKind.Play, tuning.MissionPlayMinutes), new(MissionKind.Dice, tuning.MissionDiceGames), new(MissionKind.DiceWin, tuning.MissionDiceWins),
            new(MissionKind.DicePeople, tuning.MissionDicePeople), new(MissionKind.Buy, tuning.MissionPurchases), new(MissionKind.Visit, tuning.MissionVisits)
        ];
        return all.Where(m => m.Target > 0).OrderBy(m => Order($"{day}/{(int)m.Kind}")).Take(tuning.MissionCount).OrderBy(m => m.Kind).ToList();
    }

    /// <summary>임무를 진행한다. place 를 주면 처음 간 곳일 때만 센다. 마쳤으면 보상을 주고 true 이며, 안내는 ShowRewardsAsync 가 한다.</summary>
    internal static bool StepMission(ClientSession session, WorldState world, MissionKind kind, DateTimeOffset now, int amount = 1, string? place = null)
    {
        var tuning = world.Tuning;
        if (tuning.MissionCount <= 0 || session.IsBot || session.Avatar is not { } av || world.Repo is not { } repo) return false;
        string day = KstDay(now);
        var today = MissionsOf(day, tuning);
        var mission = today.Find(m => m.Kind == kind);
        if (mission.Target == 0) return false;
        try
        {
            if (repo.StepMission(av, day, mission, today, amount, place, tuning) is not { } pay) return false;
            int exp = EventExp(world, tuning.MissionExp, now);
            session.UnseenMissions.Enqueue($"임무 완료: {mission.Text}" + (MissionReward(pay.Gp, exp) is { Length: > 0 } reward ? $" ({reward})" : ""));
            if (pay.AllDone) session.UnseenMissions.Enqueue("오늘의 임무를 모두 마쳤습니다." + (pay.BonusGp > 0 ? $" {pay.BonusGp:N0} GP를 더 받았습니다." : ""));
            Console.WriteLine($"    -> Mission {day} {kind}: +{pay.Gp} GP, +{exp} exp, bonus {pay.BonusGp} GP (avatar={av.Name})");
            var after = GiveExp(session, av with { Gp = pay.TotalGp }, repo, exp, tuning);
            // 그 사이 장착 등이 바뀌었을 수 있으므로 레벨과 GP 만 옮긴다
            if (session.Avatar is { } current) session.Avatar = current with { Level = after.Level, Gp = after.Gp };
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Mission] #{session.SessionId} 진행을 남기지 못했습니다: {ex.Message}"); // 임무 때문에 접속이나 게임이 끊기지 않게
            return false;
        }
    }

    /// <summary>전적에 넣은 한 판을 임무에 센다.</summary>
    private static void StepDiceMissions(ClientSession session, DiceResult result, WorldState world)
    {
        if (result.Outcome == DiceOutcome.Leave) return;
        var now = DateTimeOffset.UtcNow;
        StepMission(session, world, MissionKind.Dice, now);
        if (result.Outcome == DiceOutcome.Win) StepMission(session, world, MissionKind.DiceWin, now);
        if (result.VsPeople) StepMission(session, world, MissionKind.DicePeople, now);
    }

    private static string MissionReward(long gp, int exp)
        => string.Join(", ", new[] { gp > 0 ? $"{gp:N0} GP" : "", exp > 0 ? $"경험치 {exp:N0}" : "" }.Where(s => s.Length > 0));

    /// <summary>"/임무" 의 답. 임무를 끄면 그렇게 알린다.</summary>
    internal static string MissionText(string account, GameRepository repo, ServerTuning tuning, DateTimeOffset now)
    {
        string day = KstDay(now);
        var today = MissionsOf(day, tuning);
        if (today.Count == 0) return "오늘은 임무가 없습니다.";
        var progress = repo.MissionProgress(account, day);
        var lines = new List<string> { $"오늘의 임무 ({DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture):M월 d일})" };
        foreach (var m in today)
        {
            var (amount, done) = progress.GetValueOrDefault(m.Kind);
            lines.Add(done ? $"[완료] {m.Text}" : $"{m.Text} : {Math.Min(amount, m.Target):N0}/{m.Target:N0}");
        }
        if (MissionReward(tuning.MissionGp, tuning.MissionExp) is { Length: > 0 } each) lines.Add($"하나 마칠 때마다 {each}");
        if (tuning.MissionAllGp > 0) lines.Add($"모두 마치면 {tuning.MissionAllGp:N0} GP를 더 받습니다.");
        lines.Add("밤 12시에 새 임무로 바뀝니다.");
        return string.Join('\n', lines);
    }
}

public sealed partial class GameRepository
{
    internal Dictionary<MissionKind, (int Amount, bool Done)> MissionProgress(string account, string day)
        => _db.Query("SELECT kind, amount, done FROM mission_progress WHERE account_id = ? AND day = ?;", account, day)
            .ToDictionary(r => (MissionKind)Convert.ToInt32(r["kind"]), r => (Convert.ToInt32(r["amount"]), Convert.ToInt32(r["done"]) != 0));

    /// <summary>계정의 임무를 진행한다. 이번에 마쳤으면 아바타에게 준 GP 를, 아니면 null 을 돌려준다.</summary>
    internal MissionPay? StepMission(AvatarRecord av, string day, Mission mission, List<Mission> today, int amount, string? place, ServerTuning tuning) => _db.Transaction<MissionPay?>(() =>
    {
        int kind = (int)mission.Kind;
        var row = _db.Query("SELECT amount, places, done FROM mission_progress WHERE account_id = ? AND day = ? AND kind = ?;", av.AccountId, day, kind).SingleOrDefault();
        if (row is not null && Convert.ToInt32(row["done"]) != 0) return null;
        string places = row?["places"] as string ?? "";
        if (place is not null)
        {
            if (places.Split('\n').Contains(place, StringComparer.OrdinalIgnoreCase)) return null;
            places = places.Length == 0 ? place : places + "\n" + place;
        }
        int total = (int)Math.Min(int.MaxValue, (row is null ? 0L : Convert.ToInt32(row["amount"])) + amount);
        bool done = total >= mission.Target;
        if (row is null)
        {
            _db.Execute("DELETE FROM mission_progress WHERE day < ?;", day); // 지난 임무는 쓰지 않는다
            _db.Execute("INSERT INTO mission_progress (account_id, day, kind, amount, places, done) VALUES (?, ?, ?, ?, ?, ?);", av.AccountId, day, kind, total, places, done ? 1 : 0);
        }
        else _db.Execute("UPDATE mission_progress SET amount = ?, places = ?, done = ? WHERE account_id = ? AND day = ? AND kind = ?;", total, places, done ? 1 : 0, av.AccountId, day, kind);
        if (!done) return null;

        long Pay(int gp, string reason)
        {
            uint before = AwardPointsCore(av, 0, 0, "").Avatar.Gp; // 지금 잔액
            return AwardPointsCore(av, (int)Math.Clamp(MaxGp - before, 0, gp), 0, reason).Avatar.Gp - before;
        }
        long paid = Pay(tuning.MissionGp, "Mission " + mission.Text), bonus = 0;
        var progress = MissionProgress(av.AccountId, day);
        bool all = !progress.ContainsKey(MissionKind.All) && today.All(m => progress.GetValueOrDefault(m.Kind).Done);
        if (all)
        {
            _db.Execute("INSERT INTO mission_progress (account_id, day, kind, amount, places, done) VALUES (?, ?, 0, 0, '', 1);", av.AccountId, day);
            bonus = Pay(tuning.MissionAllGp, "Mission 모두 마침");
        }
        return new MissionPay(paid, all, bonus, AwardPointsCore(av, 0, 0, "").Avatar.Gp);
    });
}
