namespace FourLeafServer;

/// <summary>
/// 조치 기록. 관리 프로그램이나 게임 안 운영자 명령으로 한 일이 성공할 때마다 남긴다. HandleAdminAsync 한곳에서 하므로 새 명령은 AdminAction.Kinds 에만 넣으면 된다.
/// 이름이나 지워질 내용은 하기 전에(ActionBefore) 읽어 둔다. 비밀번호는 남기지 않고 내용은 암호화한다. 지우는 기능은 없고 1년이 지나면 없어진다.
/// </summary>
public static partial class Program
{
    /// <summary>하기 전의 계정, 이름·내용, 아바타나 설정의 값.</summary>
    private sealed record ActionBefore(string Account = "", string Subject = "", (string Name, long Gp, int Fp, int Level)? Avatar = null, Dictionary<string, string>? Settings = null);

    /// <summary>by: 게임 안에서 명령한 운영자의 계정. 관리 프로그램이면 빈 글. 요청에 적어 보낼 수 없게 따로 받는다.</summary>
    internal static async Task<AdminResponse> HandleAdminAsync(AdminRequest req, ServerConfig config, GameRepository repo, WorldState world, string by = "")
    {
        if (req.Preview || !AdminAction.Kinds.Any(k => k.Cmd == req.Cmd)) return await RunAdminAsync(req, config, repo, world);
        var before = new ActionBefore(req.Account ?? "");
        try { before = ReadBefore(req, repo, world); }
        catch (Exception ex) { Console.WriteLine($"[조치 기록] {ex.Message}"); }
        var res = await RunAdminAsync(req, config, repo, world);
        if (!res.Ok) return res;
        // 이미 한 일이므로 기록하지 못해도 실패로 답하지 않는다
        try { if (ActionText(req, res, before, world) is { } text) repo.AddAction(DateTimeOffset.UtcNow, req.Cmd, before.Account, text, by); }
        catch (Exception ex) { Console.WriteLine($"[조치 기록] 남기지 못했습니다: {ex.Message}"); }
        return res;
    }

    private static ActionBefore ReadBefore(AdminRequest req, GameRepository repo, WorldState world)
    {
        switch (req.Cmd)
        {
            case "kick" or "notice" when req.Sid is { } sid:
                return world.Sessions.TryGetValue(sid, out var s) ? new(s.AccountId ?? "", s.Avatar?.Name ?? "") : new();
            case "setAvatar" when req.AvatarId is { } id && repo.FindAvatar(id) is { } av:
                return new(av.Account, av.Name, (av.Name, av.Gp, av.Fp, av.Level));
            case "setGuildLeader" or "removeGuildMember" when req.AvatarId is { } id && repo.FindAvatar(id) is { } av:
                return new(av.Account);
            case "renameRoom" or "clearRoomPassword" when req.Town is { } town && req.RoomId is { } no && world.TownRooms.ContainsKey(town):
                return new(Subject: FindTownRoom(world, town, (ushort)no)?.Title ?? "");
            case "closeReport" or "reopenReport":
                return repo.ListReports().Find(r => r.Id == req.ReportId) is { } report ? new(report.Target, report.TargetAvatar) /* 내용은 90일 뒤 지우므로 옮겨 적지 않는다 */ : new();
            case "deleteNotice":
                return new(Subject: repo.ListNotices().Find(n => n.Id == req.NoticeId)?.Text ?? "");
            case "deleteRewardEvent":
                return new(Subject: repo.ListRewardEvents().Find(e => e.Id == req.EventId)?.Name ?? "");
            case "applySettings":
                return new(Settings: LiveSettings(world));
            default:
                return new(req.Account ?? "");
        }
    }

    /// <summary>기록할 글. 바뀐 것이 없으면 null.</summary>
    private static string? ActionText(AdminRequest req, AdminResponse res, ActionBefore before, WorldState world)
    {
        string done = res.Message ?? "", note = (req.Text ?? "").Trim();
        string With(string text, string label, string more) => more.Length == 0 ? text : $"{text} {label}: {more}";
        switch (req.Cmd)
        {
            case "kick": return With("접속을 끊었습니다.", "아바타", before.Subject);
            case "notice": return With(With(done, "아바타", before.Subject), "내용", note);
            case "suspend": return With(done, "사유", note);
            case "planStop" or "giveAll": return With(done, "안내 글", note);
            case "blockAddress": return With(done, "메모", note);
            case "planNotice": return With(done, "내용", note);
            case "deleteNotice": return With(done, "내용", before.Subject);
            case "closeReport" or "reopenReport": return With(done, "대상", before.Subject);
            case "renameRoom": return With(done, "전 제목", before.Subject);
            case "stop": return "서버를 중지했습니다.";
            case "addCoupon":
                return $"쿠폰 {AdminCoupon.Normalize(note)}: {GiftText(req.Gp ?? 0, req.Fp ?? 0)}, {(req.MaxUses is > 0 and var n ? $"{n:N0}명까지" : "인원 제한 없음")}, {(req.Days is { } d ? $"{d}일 뒤까지" : "기한 없음")}";
            case "deleteRewardEvent": return With(done, "이름", before.Subject);
            case "addRewardEvent":
                return world.Events.Where(e => e.Name == note).MaxBy(e => e.Id) is not { } made ? done
                    : $"{made.Name}: {made.StartAt.ToOffset(TimeSpan.FromHours(9)):MM-dd HH:mm} ~ {AdminRewardEvent.EndLabel(made.EndAt.ToOffset(TimeSpan.FromHours(9)), "MM-dd")}, {made.TimesText}";
            case "setAvatar" when before.Avatar is { } old:
            {
                var changed = new List<string>();
                if (req.Level is { } level && level != old.Level) changed.Add($"레벨 {old.Level} → {level}");
                if (req.Gp is { } gp && gp != old.Gp) changed.Add($"GP {old.Gp:N0} → {gp:N0}");
                if (req.Fp is { } fp && fp != old.Fp) changed.Add($"FP {old.Fp:N0} → {fp:N0}");
                return changed.Count == 0 ? null : $"{old.Name}: {string.Join(", ", changed)}";
            }
            case "applySettings" when before.Settings is { } was:
            {
                // 긴 글과 표는 바꿨다는 것만 적는다
                var changed = LiveSettings(world).Where(now => was[now.Key] != now.Value)
                    .Select(now => now.Key.StartsWith('*') ? now.Key[1..] : $"{now.Key} {was[now.Key]} → {now.Value}").ToList();
                return changed.Count == 0 ? null : "바꾼 설정: " + string.Join(", ", changed.Take(20)) + (changed.Count > 20 ? $" 외 {changed.Count - 20}개" : "");
            }
            default: return done;
        }
    }

    /// <summary>실행 중에 바뀌는 설정의 지금 값. 이름이 * 로 시작하면 값을 기록에 적지 않는다.</summary>
    private static Dictionary<string, string> LiveSettings(WorldState w)
    {
        static string OnOff(bool on) => on ? "켬" : "끔";
        var all = new Dictionary<string, string>
        {
            ["시작 GP"] = $"{w.StartGp:N0}", ["시작 FP"] = $"{w.StartFp:N0}", ["일일 출석 FP"] = $"{w.AttendanceFp:N0}", ["주사위 승리 FP"] = $"{w.D1WinFp:N0}",
            ["봇 목표 수치"] = $"{w.D1BotTargetCost:N0}", ["봇 난이도"] = w.D1BotDifficulty switch { 0 => "쉬움", 1 => "보통", 2 => "어려움", _ => "자동" },
            ["봇 자동 대화"] = OnOff(w.D1BotChat), ["봇 아이템 카드"] = OnOff(w.D1BotItems), ["백업 보관 수"] = $"{w.BackupKeep:N0}",
            ["금칙어 수"] = $"{w.Words.Terms.Length:N0}", ["감시 단어 수"] = $"{w.Monitoring.Terms.Length:N0}",
            ["*금칙어 목록"] = string.Join('\n', w.Words.Terms), ["*감시 단어 목록"] = string.Join('\n', w.Monitoring.Terms),
            ["운영자"] = string.Join(' ', w.Operators.Order(StringComparer.OrdinalIgnoreCase)) is { Length: > 0 } ids ? ids : "없음",
            ["*로그인 창 News"] = w.News, ["*월드맵 공지"] = w.MapNotice, ["*가입 안내"] = w.RegistrationNotice, ["*주사위 로비 공지"] = w.DiceNotice,
            ["*맵별 GP 보너스"] = string.Join(' ', w.D1MapBonuses.OrderBy(x => x.Key)), ["*상품 가격"] = string.Join(' ', w.ShopPrices.OrderBy(x => x.Key)), ["*백업 폴더"] = w.BackupDir ?? "",
        };
        foreach (var f in ServerTuning.Fields) all[(f.Group == "Session" ? "접속 시간 GP " : f.Group == "Speech" ? "강연 " : "") + f.Label] = $"{f.Read(w.Tuning):N0}";
        return all;
    }
}

public sealed partial class GameRepository
{
    private const int MaxListedActions = 1000;
    private static readonly TimeSpan KeepActions = TimeSpan.FromDays(365);

    private static string ActionContext(string cmd, string account, string actor)
        => $"operator_actions.body|{cmd}|{account}" + (actor.Length > 0 ? $"|{actor}" : "");

    internal (string Account, string Name, long Gp, int Fp, int Level)? FindAvatar(long id)
        => _db.Query("SELECT account_id, name, gp, fp, level FROM avatars WHERE id = ?;", id).SingleOrDefault() is { } r
            ? ((string)r["account_id"]!, (string)r["name"]!, Convert.ToInt64(r["gp"]), Convert.ToInt32(r["fp"]), Convert.ToInt32(r["level"])) : null;

    /// <summary>조치를 남기고 오래된 기록을 지운다. 계정을 지워도 그 계정에 한 조치는 남는다.</summary>
    internal void AddAction(DateTimeOffset now, string cmd, string account, string text, string actor = "") => _db.Transaction(() =>
    {
        _db.Execute("DELETE FROM operator_actions WHERE created_at <= ?;", (now - KeepActions).ToUnixTimeSeconds());
        _db.Execute("INSERT INTO operator_actions (created_at, cmd, account, actor, body) VALUES (?, ?, ?, ?, ?);", now.ToUnixTimeSeconds(), cmd, account, actor, SealText(text, ActionContext(cmd, account, actor)));
        return true;
    });

    /// <summary>최근 조치부터. group 은 AdminAction.Groups 의 값이고 없으면 전체.</summary>
    internal List<AdminAction> ListActions(string? group)
    {
        string only = string.Join(", ", AdminAction.Kinds.Where(k => k.Group == group).Select(k => $"'{k.Cmd}'"));
        return _db.Query($"SELECT * FROM operator_actions {(only.Length > 0 ? $"WHERE cmd IN ({only}) " : "")}ORDER BY id DESC LIMIT ?;", MaxListedActions).ConvertAll(r =>
        {
            string cmd = (string)r["cmd"]!, account = (string)r["account"]!, actor = (string)r["actor"]!;
            return new AdminAction(Convert.ToInt64(r["id"]), DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(r["created_at"])), cmd, account, OpenText(r["body"], ActionContext(cmd, account, actor)), actor);
        });
    }
}
