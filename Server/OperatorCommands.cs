namespace FourLeafServer;

/// <summary>
/// 운영자가 게임 채팅 칸에서 쓰는 명령. 관리 프로그램과 같은 HandleAdminAsync 를 거치므로 하는 일과 조치 기록이 같다.
/// /공지(주사위 지역), /강퇴, /금지, /허용 은 클라가 따로 처리하므로 그 이름과 그 이름으로 시작하는 이름은 쓰지 않는다.
/// </summary>
public static partial class Program
{
    private const string OperatorUsage = "/전체공지 내용\n/접속끊기 이름\n/대화금지 이름 30분\n/대화해제 이름\n기간: 30분, 2시간, 3일, 무기한. 안 적으면 1시간";
    private const int DefaultMuteMinutes = 60;

    /// <summary>운영자 명령이면 처리하고 true. PersonalCommandAsync 가 부른다.</summary>
    private static async Task<bool> OperatorCommandAsync(ClientSession session, string text, WorldState world)
    {
        text = text.Trim();
        int space = text.IndexOf(' ');
        string command = space < 0 ? text : text[..space], rest = space < 0 ? "" : text[space..].Trim();
        if (command is not ("/운영자" or "/전체공지" or "/접속끊기" or "/대화금지" or "/대화해제")) return false;
        if (session.AccountId is not { } account || session.Avatar is null || world.Repo is not { } repo) return true;
        // 접속한 뒤에 운영자에서 빠졌을 수 있으므로 쓸 때마다 확인한다
        if (!world.Operators.Contains(account)) await PushNoticeAsync(session, "운영자", "운영자만 쓸 수 있는 명령입니다.");
        else if (command == "/운영자") await PushNoticeAsync(session, "운영자 명령", OperatorUsage);
        else _ = Task.Run(async () => // 주사위 방의 잠금을 쥔 채로 다른 접속자에게 보내지 않는다
        {
            string? answer;
            try { answer = await RunOperatorCommandAsync(command, rest, account, repo, world); }
            catch (Exception ex)
            {
                Console.WriteLine($"[운영자] {command} 실패: {ex.Message}");
                answer = "처리하지 못했습니다. 서버 로그를 확인하세요.";
            }
            if (answer is not null) await SafeNoticeAsync(session, "운영자", answer);
        });
        return true;
    }

    /// <summary>명령을 하고 운영자에게 보여 줄 말을 돌려준다. 보여 줄 것이 없으면 null.</summary>
    private static async Task<string?> RunOperatorCommandAsync(string command, string rest, string by, GameRepository repo, WorldState world)
    {
        // 여기서 쓰는 명령은 서버 설정(config)을 보지 않는다
        async Task<AdminResponse> Do(AdminRequest req) => await HandleAdminAsync(req, null!, repo, world, by);
        if (command == "/전체공지")
        {
            if (rest.Length == 0) return "/전체공지 내용 처럼 적어 주세요.";
            var sent = await Do(new("notice") { Text = rest });
            return sent.Ok ? null : sent.Message; // 자신도 공지를 받으므로 따로 답하지 않는다
        }

        if (rest.Length == 0) return $"{command} 이름 처럼 적어 주세요.";
        int? minutes = DefaultMuteMinutes;
        var target = repo.FindReportTarget(rest); // 이름에 공백이 있을 수 있으므로 전체를 먼저 찾는다
        if (target is null && command == "/대화금지" && rest.LastIndexOf(' ') is > 0 and var cut && repo.FindReportTarget(rest[..cut].TrimEnd()) is { } named)
        {
            if (!TryMuteTerm(rest[(cut + 1)..], out minutes)) return "기간은 30분, 2시간, 3일, 무기한 처럼 적어 주세요.";
            target = named;
        }
        if (target is not { } who) return "그런 이름을 찾지 못했습니다.";
        if (string.Equals(who.Account, by, StringComparison.OrdinalIgnoreCase)) return "자신에게는 쓸 수 없습니다.";
        if (world.Operators.Contains(who.Account)) return "다른 운영자에게는 쓸 수 없습니다. 매니저에서 하세요.";

        if (command == "/접속끊기")
        {
            var online = world.Sessions.Values.FirstOrDefault(s => string.Equals(s.AccountId, who.Account, StringComparison.OrdinalIgnoreCase));
            if (online is null) return $"{who.Avatar} 님은 접속 중이 아닙니다.";
            var kicked = await Do(new("kick") { Sid = online.SessionId });
            return kicked.Ok ? $"{who.Avatar} 님의 접속을 끊었습니다." : kicked.Message;
        }
        var res = await Do(command == "/대화금지" ? new("mute") { Account = who.Account, Minutes = minutes } : new("unmute") { Account = who.Account });
        return res.Ok ? $"{who.Avatar}: {res.Message}" : res.Message;
    }

    /// <summary>"30분", "2시간", "3일", "무기한"(null). 길이의 한도는 mute 명령이 본다.</summary>
    internal static bool TryMuteTerm(string text, out int? minutes)
    {
        minutes = null;
        if (text == "무기한") return true;
        foreach (var (unit, times) in new[] { ("시간", 60), ("분", 1), ("일", 1440) })
        {
            if (!text.EndsWith(unit, StringComparison.Ordinal)) continue;
            string number = text[..^unit.Length];
            if (number.Length is 0 or > 6 || !number.All(char.IsAsciiDigit)) return false;
            minutes = int.Parse(number) * times;
            return true;
        }
        return false;
    }
}
