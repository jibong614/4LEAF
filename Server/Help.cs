namespace FourLeafServer;

/// <summary>
/// 도움말. 어디서나 되는 명령은 CommonHelp 한 곳에 적고 채팅방과 주사위 지역의 도움말도 여기서 가져다 쓴다.
/// 거리·상점·지도처럼 자기 도움말이 없는 곳에서는 /도움말 이 모든 명령을 한 창에 보여 준다. 저절로 뜨지 않고 물어볼 때만 나온다.
/// </summary>
public static partial class Program
{
    // 여러 파일의 static 필드는 만들어지는 차례가 정해져 있지 않으므로 속성으로 둔다
    private static string[] CommonHelp =>
    [
        "/임무 , /도전 , /레벨 : 할 일과 내 레벨",
        "/교환 , /쿠폰 번호 : FP 교환소와 쿠폰",
        "/송금 , /아이템선물 : GP와 아이템 선물",
        "/친구 , /기사단 : 친구 목록과 기사단",
        "/정답 답 , /대회 : 퀴즈와 주사위 대회",
        "/신고 이름 내용 : 운영자에게 신고"
    ];

    /// <summary>모든 명령. 창이 화면을 넘지 않게 비슷한 것끼리 한 줄에 묶는다.</summary>
    internal const string AllCommands =
        "채팅 칸에 입력하면 나에게만 답합니다.\n" +
        "할 일 : /임무 , /도전 , /레벨\n" +
        "FP와 쿠폰 : /교환 , /쿠폰 번호\n" +
        "선물 : /송금 , /아이템선물\n" +
        "친구 : /친구 , /친구도움말\n" +
        "기사단 : /기사단 , /기사단도움말\n" +
        "퀴즈와 대회 : /정답 답 , /대회\n" +
        "채팅마을 : /날씨\n" +
        "채팅방 : /굴림 , /대결 , /이모티콘\n" +
        "주사위 방 : /봇 추가 , /단계 , /랜덤맵\n" +
        "주사위 기록 : /전적 , /순위\n" +
        "나쁜 이용자 : /신고";

    private static async Task<bool> HelpCommandAsync(ClientSession session, string text)
    {
        if (text.Trim() is not ("/도움말" or "/명령어")) return false;
        if (session.Avatar is not null) await PushNoticeAsync(session, "도움말", AllCommands);
        return true;
    }

    /// <summary>말머리. 이용자가 놀이의 결과나 안내를 흉내 내지 못하게 채팅의 맨 앞에 쓰지 못한다.</summary>
    private static readonly string[] GameTags = ["[주사위]", "[가위바위보]", "[퀴즈]", "[대회]", "[단계]", "[할인]"];

    private static bool FakesGame(string text)
    {
        string head = string.Concat(text.Where(c => !char.IsWhiteSpace(c)).Take(8));
        return GameTags.Any(tag => head.StartsWith(tag, StringComparison.Ordinal));
    }

    /// <summary>지금 있는 곳의 채팅 칸에 여러 줄을 차례로 띄운다. 방의 잠금을 쥔 채로 불러도 되게 따로 보낸다.</summary>
    private static void TellLines(ClientSession s, WorldState world, params string[] lines) => _ = Task.Run(async () =>
    {
        foreach (string line in lines.SelectMany(l => SplitCp949(l, ChatBytes)))
            if (!await SafeOwnLineAsync(s, line, world)) return;
    });

    /// <summary>채팅 칸이 보이는 모든 사람에게 알린다.</summary>
    private static void TellAll(WorldState world, params string[] lines)
    {
        foreach (var s in world.Sessions.Values) if (!s.IsBot && s.Avatar is not null) TellLines(s, world, lines);
    }
}
