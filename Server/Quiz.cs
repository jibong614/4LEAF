namespace FourLeafServer;

/// <summary>지금 낸 문제. 누가 맞히거나 시간이 다 되면 WorldState.Quiz 를 비운다.</summary>
internal sealed record QuizRound(long Id, string Question, string[] Answers, DateTimeOffset EndsAt);

/// <summary>
/// 퀴즈. 운영자가 적어 둔 문제를 정한 시간대에 일정한 간격으로 채팅 칸에 낸다. "/정답 답"으로 먼저 맞힌 사람이 GP 를 받는다.
/// 답은 본인만 보는 명령이라 다른 사람이 베낄 수 없다. 창은 띄우지 않으므로 채팅 칸이 없는 화면에서는 보이지 않는다.
/// </summary>
public static partial class Program
{
    private const string AnswerCommand = "/정답";

    /// <summary>시간이 다 된 문제를 끝내고, 낼 때가 됐으면 새로 낸다. 1초마다 부른다.</summary>
    internal static void TickQuiz(WorldState world, DateTimeOffset now)
    {
        if (world.Quiz is { } over && over.EndsAt <= now && Interlocked.CompareExchange(ref world.Quiz, null, over) == over)
            TellAll(world, $"[퀴즈] 시간이 다 됐습니다. 정답은 {over.Answers[0]}입니다.");
        if (world.Repo is not { } repo || QuizSlot(now, world.Tuning) is not { } slot || world.QuizSlot == slot) return;
        world.QuizSlot = slot;
        if (world.Quiz is not null || !world.Sessions.Values.Any(s => !s.IsBot && s.Avatar is not null)) return; // 볼 사람이 없으면 문제를 아낀다
        if (repo.NextQuiz(now) is { } quiz) AskQuiz(world, repo, quiz, now);
    }

    /// <summary>지금이 문제를 낼 분이면 그 분의 이름. 아니면 null. 시작 시각부터 간격마다이고, 끝 시각에는 내지 않는다.</summary>
    internal static string? QuizSlot(DateTimeOffset now, ServerTuning tuning)
    {
        if (tuning.QuizEveryMinutes <= 0) return null;
        var kst = now.ToOffset(TimeSpan.FromHours(9));
        int from = tuning.QuizFromHour * 60, length = ((tuning.QuizToHour - tuning.QuizFromHour + 24) % 24) * 60;
        if (length == 0) length = 1440;
        int passed = (kst.Hour * 60 + kst.Minute - from + 1440) % 1440;
        return passed < length && passed % tuning.QuizEveryMinutes == 0 ? kst.ToString("yyyy-MM-dd HH:mm") : null;
    }

    private static bool AskQuiz(WorldState world, GameRepository repo, AdminQuiz quiz, DateTimeOffset now)
    {
        var round = new QuizRound(quiz.Id, quiz.Question, [.. quiz.AnswerList()], now.AddSeconds(world.Tuning.QuizSeconds));
        if (round.Answers.Length == 0 || Interlocked.CompareExchange(ref world.Quiz, round, null) is not null) return false;
        repo.QuizAsked(quiz.Id, now);
        Console.WriteLine($"[퀴즈] #{quiz.Id} 문제를 냈습니다.");
        TellAll(world, "[퀴즈] " + quiz.Question, $"[퀴즈] {world.Tuning.QuizSeconds}초 안에 /정답 답 으로 맞혀 보세요.");
        return true;
    }

    private static bool AnswerCommandHandled(ClientSession session, string text, WorldState world)
    {
        text = text.Trim();
        if (!text.StartsWith(AnswerCommand, StringComparison.Ordinal)) return false;
        string answer = text[AnswerCommand.Length..];
        if (answer.Length > 0 && !char.IsWhiteSpace(answer[0])) return false; // "/정답은요" 같은 보통 글
        if (session.Avatar is not null && world.Repo is { } repo) TellLines(session, world, AnswerQuiz(session, answer, repo, world, DateTimeOffset.UtcNow));
        return true;
    }

    internal static string AnswerQuiz(ClientSession session, string typed, GameRepository repo, WorldState world, DateTimeOffset now)
    {
        if (world.Quiz is not { } quiz || quiz.EndsAt <= now) return "[퀴즈] 지금은 낸 문제가 없습니다.";
        typed = AdminQuiz.Normalize(typed);
        if (typed.Length == 0) return "[퀴즈] " + quiz.Question;
        if (!quiz.Answers.Any(a => AdminQuiz.Normalize(a) == typed)) return "[퀴즈] 정답이 아닙니다.";
        var av = session.Avatar!;
        var tuning = world.Tuning;
        string day = KstDay(now);
        // 하루 횟수를 채운 사람은 문제를 닫지 못하게 해 다른 사람이 맞힐 수 있게 한다
        if (repo.QuizWins(av.AccountId, day) >= tuning.QuizDailyWins) return $"[퀴즈] 맞았지만 하루에 {tuning.QuizDailyWins}번까지만 받습니다.";
        if (Interlocked.CompareExchange(ref world.Quiz, null, quiz) != quiz) return "[퀴즈] 다른 사람이 먼저 맞혔습니다.";
        var (gp, total) = repo.PayQuiz(av, day, quiz.Id, tuning.QuizGp);
        if (session.Avatar is { } current) session.Avatar = current with { Gp = total };
        Console.WriteLine($"[퀴즈] #{quiz.Id} '{session.AccountId}' {av.Name} 정답: +{gp} GP");
        foreach (var s in world.Sessions.Values) if (s != session && !s.IsBot && s.Avatar is not null) TellLines(s, world, $"[퀴즈] {av.Name} 님이 맞혔습니다. 정답은 {quiz.Answers[0]}입니다.");
        return "[퀴즈] 정답입니다!" + (gp > 0 ? $" {gp:N0} GP를 받았습니다." : "");
    }

    private static AdminResponse HandleQuizAdmin(AdminRequest req, GameRepository repo, WorldState world)
    {
        var now = DateTimeOffset.UtcNow;
        if (req.Cmd == "quizzes") return new(true) { Quizzes = repo.ListQuizzes() };
        if (req.Cmd == "askQuiz")
        {
            var pick = req.Quiz is { } one ? repo.ListQuizzes().Find(q => q.Id == one.Id) : repo.NextQuiz(now);
            if (pick is null) return Fail(req.Quiz is null ? $"낼 문제가 없습니다. 한 번 낸 문제는 {AdminQuiz.RestDays}일 뒤에 다시 냅니다. 바로 내려면 문제를 고르세요." : "이미 지워진 문제입니다.");
            int people = world.Sessions.Values.Count(s => !s.IsBot && s.Avatar is not null);
            if (people == 0) return Fail("문제를 볼 접속자가 없습니다.");
            return AskQuiz(world, repo, pick, now) ? Done($"{people}명에게 문제를 냈습니다: {pick.Question}") : Fail("앞에 낸 문제가 아직 끝나지 않았습니다.");
        }
        if (req.Quiz is not { } asked) return Fail("문제를 고르세요.");
        if (req.Cmd == "deleteQuiz")
        {
            if (repo.ListQuizzes().Find(q => q.Id == asked.Id) is not { } old || !repo.DeleteQuiz(asked.Id)) return Fail("이미 지워진 문제입니다.");
            Console.WriteLine($"[Admin] 퀴즈 #{asked.Id} 삭제");
            return Done($"문제를 지웠습니다: {old.Question}");
        }
        static bool Playable(string text) => !text.Any(char.IsControl) && Cp949.GetString(Cp949.GetBytes(text)) == text;
        var quiz = asked with { Question = (asked.Question ?? "").ReplaceLineEndings(" ").Trim() };
        quiz = quiz with { Answers = string.Join(", ", (asked with { Answers = asked.Answers ?? "" }).AnswerList()) };
        if (quiz.Question.Length is 0 or > AdminQuiz.MaxQuestion || !Playable(quiz.Question)) return Fail($"문제는 1~{AdminQuiz.MaxQuestion}자, 게임에서 쓸 수 있는 글자로 적으세요.");
        if (!quiz.AnswerList().Any() || quiz.Answers.Length > AdminQuiz.MaxAnswers || !Playable(quiz.Answers)) return Fail($"답은 1~{AdminQuiz.MaxAnswers}자로 적으세요. 답이 여럿이면 쉼표로 나눕니다.");
        if (repo.SaveQuiz(quiz) is { } problem) return Fail(problem);
        Console.WriteLine($"[Admin] 퀴즈 {(quiz.Id == 0 ? "추가" : "수정")}");
        return Done((quiz.Id == 0 ? "문제를 추가했습니다: " : "문제를 고쳤습니다: ") + quiz.Question + (quiz.On ? "" : " (쉬는 중)"));
    }
}

public sealed partial class GameRepository
{
    internal List<AdminQuiz> ListQuizzes()
        => _db.Query("SELECT * FROM quizzes ORDER BY id;").ConvertAll(r => new AdminQuiz(Convert.ToInt64(r["id"]), (string)r["question"]!, (string)r["answers"]!, Convert.ToInt32(r["is_on"]) != 0,
            r["last_at"] is null ? null : DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(r["last_at"]))));

    /// <summary>저절로 낼 다음 문제. 아직 내지 않은 것부터, 그다음은 오래전에 낸 것부터이고 낼 수 있는 것이 없으면 null.</summary>
    internal AdminQuiz? NextQuiz(DateTimeOffset now)
        => ListQuizzes().Where(q => q.Ready(now)).OrderBy(q => q.LastAt ?? DateTimeOffset.MinValue).ThenBy(_ => Random.Shared.Next()).FirstOrDefault();

    internal void QuizAsked(long id, DateTimeOffset now) => _db.Execute("UPDATE quizzes SET last_at = ? WHERE id = ?;", now.ToUnixTimeSeconds(), id);

    internal string? SaveQuiz(AdminQuiz q) => _db.Transaction(() =>
    {
        var all = ListQuizzes();
        if (all.Exists(x => x.Id != q.Id && string.Equals(x.Question, q.Question, StringComparison.OrdinalIgnoreCase))) return "같은 문제가 이미 있습니다.";
        if (q.Id == 0)
        {
            if (all.Count >= AdminQuiz.MaxCount) return $"문제는 {AdminQuiz.MaxCount}개까지 둘 수 있습니다.";
            _db.Execute("INSERT INTO quizzes (question, answers, is_on) VALUES (?, ?, ?);", q.Question, q.Answers, q.On);
            return null;
        }
        if (!all.Exists(x => x.Id == q.Id)) return "이미 지워진 문제입니다.";
        _db.Execute("UPDATE quizzes SET question = ?, answers = ?, is_on = ? WHERE id = ?;", q.Question, q.Answers, q.On, q.Id);
        return null;
    });

    internal bool DeleteQuiz(long id) => _db.Transaction(() =>
    {
        if (_db.Query("SELECT id FROM quizzes WHERE id = ?;", id).Count == 0) return false;
        _db.Execute("DELETE FROM quizzes WHERE id = ?;", id);
        return true;
    });

    internal int QuizWins(string account, string day)
        => _db.Query("SELECT times FROM quiz_wins WHERE account_id = ? AND day = ?;", account, day).SingleOrDefault() is { } row ? Convert.ToInt32(row["times"]) : 0;

    /// <summary>맞힌 사람에게 GP 를 주고 하루 횟수를 센다. 준 GP 와 잔액을 돌려준다.</summary>
    internal (long Gp, uint TotalGp) PayQuiz(AvatarRecord av, string day, long quiz, int gp) => _db.Transaction(() =>
    {
        _db.Execute("INSERT OR REPLACE INTO quiz_wins (account_id, day, times) VALUES (?, ?, ?);", av.AccountId, day, QuizWins(av.AccountId, day) + 1);
        uint before = AwardPointsCore(av, 0, 0, "").Avatar.Gp; // 지금 잔액
        uint after = AwardPointsCore(av, (int)Math.Clamp(MaxGp - before, 0, gp), 0, $"Quiz #{quiz}").Avatar.Gp;
        return ((long)(after - before), after);
    });
}
