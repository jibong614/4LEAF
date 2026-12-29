using System.Globalization;

namespace FourLeafServer;

/// <summary>
/// 도전 과제. 지금까지 쌓은 전적·출석·접속 시간·레벨·구매가 목표에 닿으면 GP·FP 를 계정마다 한 번 준다. 목록은 DB 에 있고 관리 프로그램에서 고친다.
/// 진행은 쌓인 기록에서 바로 읽으므로 일이 일어날 때마다 세지 않는다. 지역 화면을 열 때, 주사위가 끝났을 때, 상점에서 샀을 때 CheckAchievements 가 확인한다.
/// </summary>
public static partial class Program
{
    private const string AchievementHelp = "/도전 을 입력하면 도전 과제를 봅니다.";
    private const string AchievementMore = "/도전 을 입력하면 모두 봅니다.";
    private const int AchievementLines = 2; // 한꺼번에 이보다 많이 이루면(기능이 생기기 전의 기록 등) 한 줄로 묶어 알린다

    /// <summary>새로 이룬 도전 과제의 보상을 주고 true. 안내는 ShowRewardsAsync 가 한다. 클라에 잔액을 보내기 전에 부른다.</summary>
    internal static bool CheckAchievements(ClientSession session, WorldState world, DateTimeOffset now)
    {
        if (!world.AchievementsOn || session.IsBot || session.Avatar is not { } av || world.Repo is not { } repo) return false;
        try
        {
            var (paid, made) = repo.PayAchievements(av, SessionSeconds(session, now), now);
            if (made.Count == 0) return false;
            // 그 사이 장착 등이 바뀌었을 수 있으므로 포인트만 옮긴다
            if (session.Avatar is { } current) session.Avatar = current with { Gp = paid.Gp, Fp = paid.Fp };
            foreach (var (goal, gp, fp) in made) Console.WriteLine($"    -> Achievement {goal.Kind} {goal.Target}: +{gp} GP, +{fp} FP (avatar={av.Name})");
            if (made.Count > AchievementLines)
            {
                long gp = made.Sum(m => m.Gp);
                int fp = made.Sum(m => m.Fp);
                session.UnseenAchievements.Enqueue($"그동안의 기록으로 도전 과제 {made.Count}개를 이뤘습니다." + (gp > 0 || fp > 0 ? $" 모두 {GiftText(gp, fp)}를 받았습니다." : ""));
                session.UnseenAchievements.Enqueue(AchievementMore);
                return true;
            }
            foreach (var (goal, gp, fp) in made) session.UnseenAchievements.Enqueue($"도전 과제 달성: {goal.Name}" + (gp > 0 || fp > 0 ? $" ({GiftText(gp, fp)})" : ""));
            var left = repo.AchievementProgress(av.AccountId, SessionSeconds(session, now)).Where(p => !p.Done).ToList();
            var next = left.Find(p => p.Goal.Kind == made[^1].Goal.Kind);
            session.UnseenAchievements.Enqueue(next.Goal is null ? AchievementMore : $"다음: {GoalLine(next.Goal, next.Amount)}. {AchievementMore}");
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Achievement] #{session.SessionId} 확인하지 못했습니다: {ex.Message}"); // 도전 과제 때문에 접속이나 게임이 끊기지 않게
            return false;
        }
    }

    private static long SessionSeconds(ClientSession session, DateTimeOffset now) => Math.Max(0, (long)(now - session.ConnectedAt).TotalSeconds);

    private static string GoalLine(AdminAchievement goal, long amount) => $"{goal.Name} ({goal.ProgressText(amount)})";

    /// <summary>출석 안내에 붙일 한 줄. 오늘의 임무 안내와 하루씩 번갈아 나온다. 알릴 것이 없으면 null.</summary>
    private static string? DailyHint(ClientSession session, WorldState world, DateTimeOffset now)
    {
        string? mission = MissionsOf(KstDay(now), world.Tuning).Count > 0 ? "오늘의 임무는 채팅 칸에 /임무 를 입력하면 봅니다." : null;
        bool turn = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(9)).Date).DayNumber % 2 == 0;
        if (mission is not null && !turn) return mission;
        if (!world.AchievementsOn || session.AccountId is not { } account || world.Repo is not { } repo) return mission;
        return NearestAchievement(repo.AchievementProgress(account, SessionSeconds(session, now))) is { } near ? $"다음 도전 과제: {near}. {AchievementMore}" : mission;
    }

    /// <summary>남은 것 가운데 가장 많이 채운 도전 과제.</summary>
    internal static string? NearestAchievement(List<(AdminAchievement Goal, long Amount, bool Done)> progress)
        => progress.Where(p => !p.Done).OrderByDescending(p => (double)p.Amount / p.Goal.Target).FirstOrDefault() is { Goal: { } goal } near ? GoalLine(goal, near.Amount) : null;

    /// <summary>"/도전", "/도전 완료" 의 답. 이 명령이 아니면 null.</summary>
    internal static string? AchievementText(string text, ClientSession session, WorldState world, DateTimeOffset now)
    {
        string command = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        bool done = command is "/도전완료" or "/도전과제완료";
        if (!done && command is not ("/도전" or "/도전과제")) return null;
        var all = world.AchievementsOn && session.AccountId is { } account && world.Repo is { } repo ? repo.AchievementProgress(account, SessionSeconds(session, now)) : [];
        if (all.Count == 0) return "지금은 도전 과제가 없습니다.";
        int count = all.Count(p => p.Done);
        if (done) return count == 0 ? "아직 이룬 도전 과제가 없습니다."
            : $"이룬 도전 과제 {count}개\n" + string.Join('\n', all.Where(p => p.Done).Select(p => p.Goal.Name).Chunk(3).Select(names => string.Join(", ", names)));
        var lines = new List<string> { $"도전 과제 {all.Count}개 가운데 {count}개를 이뤘습니다." };
        // 종류마다 다음 것 하나만 보여 창이 길어지지 않게 한다
        lines.AddRange(all.Where(p => !p.Done).DistinctBy(p => p.Goal.Kind).Select(p => GoalLine(p.Goal, p.Amount) + (p.Goal.Gp > 0 || p.Goal.Fp > 0 ? $" : {GiftText(p.Goal.Gp, p.Goal.Fp)}" : "")));
        if (count > 0) lines.Add("/도전 완료 를 입력하면 이룬 것을 봅니다.");
        return string.Join('\n', lines);
    }

    private static AdminResponse HandleAchievementAdmin(AdminRequest req, GameRepository repo)
    {
        if (req.Cmd == "achievements") return new(true) { Achievements = repo.ListAchievements() };
        if (req.Achievement is not { } asked) return Fail("도전 과제를 고르세요.");
        if (req.Cmd == "deleteAchievement")
        {
            if (repo.ListAchievements().Find(a => a.Id == asked.Id) is not { } old || !repo.DeleteAchievement(asked.Id)) return Fail("이미 지워진 도전 과제입니다.");
            Console.WriteLine($"[Admin] 도전 과제 삭제: {old.Name}");
            return Done($"도전 과제를 지웠습니다: {old.Name} ({old.GoalText})");
        }
        var goal = asked with { Name = (asked.Name ?? "").Trim() };
        if (!Enum.IsDefined(goal.Kind)) return Fail("종류를 고르세요.");
        if (goal.Target < 1 || goal.Target > goal.MaxTarget) return Fail($"목표는 1 ~ {goal.MaxTarget:N0} 이어야 합니다.");
        if (goal.Name.Length == 0) goal = goal with { Name = goal.GoalText };
        if (goal.Name.Length > AdminAchievement.MaxName || goal.Name.Any(char.IsControl) || Cp949.GetString(Cp949.GetBytes(goal.Name)) != goal.Name)
            return Fail($"이름은 {AdminAchievement.MaxName}자까지, 게임에서 쓸 수 있는 글자로 정하세요.");
        if (goal.Gp is < 0 or > MaxGiftGp) return Fail($"GP 는 0 ~ {MaxGiftGp:N0} 이어야 합니다.");
        if (goal.Fp is < 0 or > ushort.MaxValue) return Fail("FP 는 0 ~ 65,535 이어야 합니다.");
        if (repo.SaveAchievement(goal) is { } problem) return Fail(problem);
        string what = $"{goal.Name} ({goal.GoalText}, {(goal.Gp > 0 || goal.Fp > 0 ? GiftText(goal.Gp, goal.Fp) : "보상 없음")}{(goal.On ? "" : ", 쉬는 중")})";
        Console.WriteLine($"[Admin] 도전 과제 {(goal.Id == 0 ? "추가" : "수정")}: {what}");
        return Done((goal.Id == 0 ? "도전 과제를 추가했습니다: " : "도전 과제를 고쳤습니다: ") + what);
    }
}

public sealed partial class GameRepository
{
    /// <summary>처음 목록. DB 에 처음 한 번만 넣으므로 운영자가 지운 것이 되살아나지 않는다.</summary>
    internal static readonly AdminAchievement[] FirstAchievements =
    [
        new(0, AchievementKind.DiceWin, 1, "주사위 첫 승", 500, 0), new(0, AchievementKind.DiceWin, 10, "주사위 10승", 1000, 0),
        new(0, AchievementKind.DiceWin, 50, "주사위 50승", 3000, 0), new(0, AchievementKind.DiceWin, 100, "주사위 100승", 5000, 50),
        new(0, AchievementKind.DicePeopleWin, 1, "사람에게 첫 승", 1000, 0),
        new(0, AchievementKind.DiceGame, 30, "주사위 30판", 1000, 0), new(0, AchievementKind.DiceGame, 200, "주사위 200판", 4000, 0),
        new(0, AchievementKind.Attend, 3, "출석 3일", 500, 0), new(0, AchievementKind.Attend, 10, "출석 10일", 1500, 0),
        new(0, AchievementKind.Attend, 30, "출석 30일", 4000, 50), new(0, AchievementKind.Attend, 100, "출석 100일", 10000, 100),
        new(0, AchievementKind.PlayHours, 1, "함께한 1시간", 500, 0), new(0, AchievementKind.PlayHours, 10, "함께한 10시간", 2000, 0), new(0, AchievementKind.PlayHours, 50, "함께한 50시간", 6000, 0),
        new(0, AchievementKind.Level, 5, "레벨 5", 1000, 0), new(0, AchievementKind.Level, 10, "레벨 10", 2000, 0), new(0, AchievementKind.Level, 20, "레벨 20", 5000, 0),
        new(0, AchievementKind.Buy, 1, "상점에서 첫 구매", 300, 0), new(0, AchievementKind.Buy, 10, "상점에서 10개", 1000, 0), new(0, AchievementKind.Buy, 50, "상점에서 50개", 3000, 0),
    ];

    /// <summary>처음 켤 때 목록을 넣고, 이 기능이 생기기 전의 출석 날수와 구매 수를 포인트 기록에서 옮긴다.</summary>
    private void SeedAchievements() => _db.Transaction(() =>
    {
        if (_db.Query("SELECT name FROM meta WHERE name = 'achievements';").Count > 0) return false;
        foreach (var a in FirstAchievements) InsertAchievement(a);
        _db.Exec("""
            UPDATE accounts SET
                attendance_days = MAX(attendance_streak, (SELECT COUNT(DISTINCT p.reason) FROM point_logs p JOIN avatars v ON v.id = p.avatar_id
                    WHERE v.account_id = accounts.id AND p.reason LIKE 'Attendance %')),
                purchases = (SELECT COUNT(*) FROM point_logs p JOIN avatars v ON v.id = p.avatar_id WHERE v.account_id = accounts.id AND p.reason LIKE 'Buy %');
            """);
        _db.Execute("INSERT INTO meta (name, value) VALUES ('achievements', '1');");
        return true;
    });

    private void InsertAchievement(AdminAchievement a)
        => _db.Execute("INSERT INTO achievements (kind, target, name, gp, fp, is_on) VALUES (?, ?, ?, ?, ?, ?);", (int)a.Kind, a.Target, a.Name, a.Gp, a.Fp, a.On);

    /// <summary>모든 도전 과제와 이룬 계정 수. 종류와 목표 순서다.</summary>
    internal List<AdminAchievement> ListAchievements()
        => _db.Query("SELECT a.*, (SELECT COUNT(*) FROM achievement_done d WHERE d.achievement_id = a.id) AS done FROM achievements a ORDER BY kind, target, id;")
            .ConvertAll(r => new AdminAchievement(Convert.ToInt64(r["id"]), (AchievementKind)Convert.ToInt32(r["kind"]), Convert.ToInt32(r["target"]), (string)r["name"]!,
                Convert.ToInt64(r["gp"]), Convert.ToInt32(r["fp"]), Convert.ToInt32(r["is_on"]) != 0, Convert.ToInt32(r["done"])));

    /// <summary>Id 가 0 이면 더하고 아니면 고친다. 이미 이룬 사람은 그대로 둔다. 할 수 없으면 이유를 돌려준다.</summary>
    internal string? SaveAchievement(AdminAchievement a) => _db.Transaction(() =>
    {
        var all = ListAchievements();
        if (all.Exists(x => x.Id != a.Id && x.Kind == a.Kind && x.Target == a.Target)) return $"목표가 같은 도전 과제가 이미 있습니다. ({a.GoalText})";
        if (a.Id == 0)
        {
            if (all.Count >= AdminAchievement.MaxCount) return $"도전 과제는 {AdminAchievement.MaxCount}개까지 둘 수 있습니다.";
            InsertAchievement(a);
            return null;
        }
        if (all.Find(x => x.Id == a.Id) is not { } old) return "이미 지워진 도전 과제입니다.";
        if (old.Kind != a.Kind) return "만든 뒤에는 종류를 바꿀 수 없습니다. 새로 추가하세요.";
        _db.Execute("UPDATE achievements SET target = ?, name = ?, gp = ?, fp = ?, is_on = ? WHERE id = ?;", a.Target, a.Name, a.Gp, a.Fp, a.On, a.Id);
        return null;
    });

    internal bool DeleteAchievement(long id) => _db.Transaction(() =>
    {
        if (_db.Query("SELECT id FROM achievements WHERE id = ?;", id).Count == 0) return false;
        _db.Execute("DELETE FROM achievements WHERE id = ?;", id); // 이룬 기록은 외래 키로 함께 지워진다
        return true;
    });

    internal void AddPurchase(string account) => _db.Execute("UPDATE accounts SET purchases = purchases + 1 WHERE id = ?;", account);

    /// <summary>쓰는 도전 과제마다 계정이 쌓은 양과 이뤘는지. seconds 는 이번 접속의 시간으로, 끊을 때에야 DB 에 더해진다.</summary>
    internal List<(AdminAchievement Goal, long Amount, bool Done)> AchievementProgress(string account, long seconds)
    {
        var goals = ListAchievements().FindAll(a => a.On);
        if (goals.Count == 0 || _db.Query("""
            SELECT a.attendance_days, a.purchases, a.total_seconds, (SELECT MAX(level) FROM avatars WHERE account_id = a.id) AS level,
                SUM(r.wins) AS wins, SUM(r.losses) AS losses, SUM(r.leaves) AS leaves, SUM(r.bot_wins) AS bot_wins, SUM(r.bot_losses) AS bot_losses
            FROM accounts a LEFT JOIN avatars v ON v.account_id = a.id LEFT JOIN dice_records r ON r.avatar_id = v.id WHERE a.id = ? GROUP BY a.id;
            """, account).SingleOrDefault() is not { } row) return [];
        long L(string name) => Convert.ToInt64(row[name] ?? 0L, CultureInfo.InvariantCulture);
        long Amount(AchievementKind kind) => kind switch
        {
            AchievementKind.DiceWin => L("wins") + L("bot_wins"),
            AchievementKind.DicePeopleWin => L("wins"),
            AchievementKind.DiceGame => L("wins") + L("losses") + L("bot_wins") + L("bot_losses") - L("leaves"),
            AchievementKind.Attend => L("attendance_days"),
            AchievementKind.PlayHours => (L("total_seconds") + seconds) / 3600,
            AchievementKind.Level => L("level"),
            AchievementKind.Buy => L("purchases"),
            _ => 0
        };
        var done = _db.Query("SELECT achievement_id FROM achievement_done WHERE account_id = ?;", account).Select(r => Convert.ToInt64(r["achievement_id"])).ToHashSet();
        return goals.ConvertAll(g => (g, Amount(g.Kind), done.Contains(g.Id)));
    }

    /// <summary>목표에 닿은 도전 과제를 적고 지금 아바타에게 보상을 준다. 한도 때문에 못 준 만큼은 주지 않고 넘어간다.</summary>
    internal (AvatarRecord Avatar, List<(AdminAchievement Goal, long Gp, int Fp)> Made) PayAchievements(AvatarRecord av, long seconds, DateTimeOffset now) => _db.Transaction(() =>
    {
        var made = new List<(AdminAchievement, long, int)>();
        var (current, _) = AwardPointsCore(av, 0, 0, ""); // 지금 잔액
        foreach (var (goal, amount, done) in AchievementProgress(av.AccountId, seconds))
        {
            if (done || amount < goal.Target) continue;
            _db.Execute("INSERT INTO achievement_done (achievement_id, account_id, done_at) VALUES (?, ?, ?);", goal.Id, av.AccountId, now.ToUnixTimeSeconds());
            uint before = current.Gp;
            (current, int fp) = AwardPointsCore(current, (int)Math.Clamp(MaxGp - before, 0, goal.Gp), goal.Fp, "Achievement " + goal.Name);
            made.Add((goal, current.Gp - before, fp));
        }
        return (current, made);
    });
}
