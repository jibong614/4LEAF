namespace FourLeafServer;

/// <summary>
/// 신고. 채팅 칸에 "/신고 이름 내용"을 치면 다른 사람에게는 보내지 않고 운영자 화면에 남긴다.
/// 귓속말과 쪽지는 운영자에게 보이지 않으므로 받은 사람이 알려야 운영자가 알 수 있다.
/// </summary>
public static partial class Program
{
    internal const int MaxReportsPerHour = 5; // 한 계정이 한 시간에 할 수 있는 신고
    private const string ReportCommand = "/신고";
    private const string ReportHelp = "/신고 이름 내용 을 입력하면 운영자에게 알립니다.";

    /// <summary>
    /// 신고 명령이면 처리하고 true. RefuseTextAsync 가 부르므로 대부분의 채팅 칸에서 저절로 된다.
    /// 방장이 발언을 막을 수 있는 곳은 막힌 사람도 신고할 수 있게 그 검사보다 먼저 부른다.
    /// </summary>
    private static async Task<bool> ReportCommandAsync(ClientSession session, string text, WorldState world)
    {
        text = text.Trim();
        if (!text.StartsWith(ReportCommand, StringComparison.Ordinal) || text.Length > ReportCommand.Length && !char.IsWhiteSpace(text[ReportCommand.Length])) return false;
        if (session.AccountId is null || session.Avatar is null || world.Repo is not { } repo) return true;
        await PushNoticeAsync(session, "신고", Report(session, LogText(text[ReportCommand.Length..]).Trim(), repo, DateTimeOffset.UtcNow));
        return true;
    }

    /// <summary>신고를 남기고 본인에게 보여 줄 말을 돌려준다.</summary>
    private static string Report(ClientSession session, string rest, GameRepository repo, DateTimeOffset now)
    {
        if (rest.Length == 0) return "/신고 이름 내용 처럼 적어 주세요.";
        // 이름에 공백이 있을 수 있으므로 긴 쪽부터 맞춰 본다
        for (int end = rest.Length; end > 0; end = rest.LastIndexOf(' ', end - 1))
        {
            if (repo.FindReportTarget(rest[..end].TrimEnd()) is not { } target) continue;
            if (string.Equals(target.Account, session.AccountId, StringComparison.OrdinalIgnoreCase)) return "자신은 신고할 수 없습니다.";
            string body = rest[end..].Trim();
            if (body.Length == 0) return $"무슨 일이 있었는지도 적어 주세요. 예: /신고 {target.Avatar} 욕설";
            if (!repo.AddReport(session.AccountId!, session.Avatar!.Name, target.Account, target.Avatar, session.CurrentAgent, body, now))
                return "신고를 너무 많이 했습니다. 잠시 뒤에 다시 해 주세요.";
            Console.WriteLine($"[Report] '{session.AccountId}' → '{target.Account}'");
            return $"{target.Avatar} 님을 신고했습니다. 운영자가 확인합니다.";
        }
        return "그런 이름을 찾지 못했습니다. /신고 이름 내용 처럼 적어 주세요.";
    }

    private static AdminResponse HandleReportAdmin(AdminRequest req, GameRepository repo)
    {
        bool close = req.Cmd == "closeReport";
        if (req.ReportId is not { } id || !repo.SetReportHandled(id, close ? DateTimeOffset.UtcNow : null)) return Fail("신고를 찾지 못했습니다.");
        return Done(close ? "신고를 처리한 것으로 표시했습니다." : "신고를 다시 열었습니다.");
    }
}

public sealed partial class GameRepository
{
    private const int MaxListedReports = 300;
    private static readonly TimeSpan KeepHandledReports = TimeSpan.FromDays(90);

    private static string ReportContext(string reporter, string target) => $"reports.body|{reporter}|{target}";

    /// <summary>신고할 사람. 아바타 이름, 게임에 보이는 앞 15바이트, 계정 ID 로 찾는다.</summary>
    internal (string Account, string Avatar)? FindReportTarget(string name)
    {
        if (FindMemoReceiver(name) is not { } account) return null;
        var avatars = _db.Query("SELECT name FROM avatars WHERE account_id = ? ORDER BY slot_index;", account).ConvertAll(r => (string)r["name"]!);
        return (account, avatars.Find(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase))
            ?? avatars.Find(a => string.Equals(Program.TruncateCp949(a, 15), name, StringComparison.OrdinalIgnoreCase)) ?? account);
    }

    /// <summary>신고를 남긴다. 한 시간 한도를 넘으면 남기지 않고 false. 처리한 지 오래된 신고는 이때 지운다.</summary>
    internal bool AddReport(string reporter, string reporterAvatar, string target, string targetAvatar, string place, string body, DateTimeOffset now) => _db.Transaction(() =>
    {
        if (_db.Query("SELECT id FROM reports WHERE reporter = ? AND created_at > ?;", reporter, now.AddHours(-1).ToUnixTimeSeconds()).Count >= Program.MaxReportsPerHour) return false;
        _db.Execute("DELETE FROM reports WHERE handled_at <= ?;", (now - KeepHandledReports).ToUnixTimeSeconds());
        _db.Execute("INSERT INTO reports (created_at, reporter, reporter_avatar, target, target_avatar, place, body) VALUES (?, ?, ?, ?, ?, ?, ?);",
            now.ToUnixTimeSeconds(), reporter, reporterAvatar, target, targetAvatar, place, SealText(body, ReportContext(reporter, target)));
        return true;
    });

    internal bool SetReportHandled(long id, DateTimeOffset? at) => _db.Transaction(() =>
    {
        if (_db.Query("SELECT id FROM reports WHERE id = ?;", id).Count == 0) return false;
        _db.Execute("UPDATE reports SET handled_at = ? WHERE id = ?;", at?.ToUnixTimeSeconds(), id);
        return true;
    });

    /// <summary>처리하지 않은 신고 수, 마지막 신고의 번호, 처리하지 않은 신고 가운데 마지막 것.</summary>
    internal (int Open, long LastId, AdminOpenReport? Last) OpenReports()
    {
        var row = _db.Query("SELECT COALESCE(MAX(id), 0) AS last, COUNT(*) - COUNT(handled_at) AS n FROM reports;")[0];
        var open = _db.Query("SELECT id, target_avatar FROM reports WHERE handled_at IS NULL ORDER BY id DESC LIMIT 1;");
        return (Convert.ToInt32(row["n"]), Convert.ToInt64(row["last"]), open.Count == 0 ? null : new(Convert.ToInt64(open[0]["id"]), (string)open[0]["target_avatar"]!));
    }

    /// <summary>처리하지 않은 신고부터, 최근 것부터.</summary>
    internal List<AdminReport> ListReports()
        => _db.Query("SELECT * FROM reports ORDER BY handled_at IS NOT NULL, id DESC LIMIT ?;", MaxListedReports).ConvertAll(r =>
        {
            string reporter = (string)r["reporter"]!, target = (string)r["target"]!;
            return new AdminReport(Convert.ToInt64(r["id"]), DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(r["created_at"])),
                reporter, (string)r["reporter_avatar"]!, target, (string)r["target_avatar"]!, (string)r["place"]!, OpenText(r["body"], ReportContext(reporter, target)))
            {
                HandledAt = r["handled_at"] is { } at ? DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(at)) : null,
            };
        });
}
