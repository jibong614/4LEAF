using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FourLeafServer;

// 서버와 관리 프로그램(Manager/)이 함께 쓰는 자료형. Manager 프로젝트가 이 파일을 링크해서 컴파일한다.
// 통신: 로컬 파이프에 JSON 한 줄(AdminRequest) → JSON 한 줄(AdminResponse). 명령은 Admin.cs 참고.

/// <summary>
/// 서버 설정 파일(server-settings.json). null 인 값은 기본값을 쓴다. 같은 항목의 환경 변수(FOURLEAF_*)가 있으면 그쪽이 먼저다.
/// 접속·경로·채널·정원·상품 가격 설정은 서버 재시작 시 반영한다.
/// </summary>
public sealed record ServerSettings
{
    public string? Bind { get; init; }
    public int? Port { get; init; }
    public const int DefaultChannelCount = 3;
    public int? ChannelCount { get; init; }
    public int? ChannelLimit { get; init; }
    public int? RegionLimit { get; init; }
    public Dictionary<string, int>? RegionLimits { get; init; }
    public string? DbPath { get; init; }
    public string? ClientDir { get; init; }
    public List<string>? Operators { get; init; }
    public string? News { get; init; }
    public string? MapNotice { get; init; }
    public string? RegistrationNotice { get; init; }
    public string? DiceNotice { get; init; }
    public int? D1BotTargetCost { get; init; }
    public int? D1BotDifficulty { get; init; }
    public bool? D1BotChat { get; init; }
    public bool? D1BotItems { get; init; }
    public Dictionary<uint, int>? D1MapBonuses { get; init; }
    public Dictionary<uint, int>? ShopPrices { get; init; }
    public ServerTuning? Tuning { get; init; }
    public bool? LogPackets { get; init; }
    public int? StartGp { get; init; }
    public int? StartFp { get; init; }
    public int? AttendanceFp { get; init; }
    /// <summary>남겨 둘 자동 백업 수. 0 이면 자동 백업을 하지 않는다.</summary>
    public int? BackupKeep { get; init; }
    public string? BackupDir { get; init; }
    /// <summary>서버 로그 파일을 남겨 둘 날 수. 0 이면 파일로 남기지 않는다.</summary>
    public int? LogKeep { get; init; }
    public int? D1WinFp { get; init; }
    public List<string>? ModerationTerms { get; init; }
    /// <summary>금칙어. 이 말이 든 채팅, 쪽지, 제목은 보내지 않는다.</summary>
    public List<string>? BlockedWords { get; init; }
    public const int DefaultAttendanceFp = 10, DefaultD1WinFp = 5;

    public const string FileName = "server-settings.json";
    public const int DefaultPort = 33000, DefaultStartGp = 5000, DefaultStartFp = 500;

    public static ServerSettings Load(string path)
        => File.Exists(path) ? JsonSerializer.Deserialize<ServerSettings>(File.ReadAllText(path), AdminJson.Options) ?? new() : new();

    public void Save(string path)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions(AdminJson.Options) { WriteIndented = true }));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>실행 중 변경할 수 있는 운영 수치. 이전 설정 파일은 각 항목의 기본값을 사용한다.</summary>
public sealed record ServerTuning
{
    public static ServerTuning Defaults { get; } = new();

    public int SessionGpIntervalSeconds { get; init; } = 60;
    public int SessionGpPerInterval { get; init; } = 1;
    public int SessionGpMinimum { get; init; } = 1;
    public int ExpPerMinute { get; init; } = 1;
    public int ExpPerDiceGame { get; init; } = 20;
    public int ExpPerDiceWin { get; init; } = 20;
    public int ExpPerAttendance { get; init; } = 30;
    public int ExpPerLevel { get; init; } = 100;
    public int StreakDays { get; init; } = 7;
    public int StreakGp { get; init; } = 500;
    public int StreakFp { get; init; } = 20;
    internal bool HasStreakBonus => StreakGp > 0 || StreakFp > 0;
    public int LevelUpGp { get; init; } = 100;
    public int SpeechCapacity { get; init; } = 30;
    public int SpeechDurationSeconds { get; init; } = 300;
    public int SpeechPrepareSeconds { get; init; } = 60;
    public int SpeechResultSeconds { get; init; } = 5;
    public int SpeechPassAverage { get; init; } = 4;
    public int SpeechBaseGp { get; init; } = 100;
    public int SpeechGpPerPoint { get; init; } = 10;
    public int SeminarCapacity { get; init; } = 20;
    public int SeminarBonusGp { get; init; } = 100;
    public int SeminarBonusMinMembers { get; init; } = 2;
    public int SeminarBonusCooldownMinutes { get; init; } = 30;
    public int MissionCount { get; init; } = 3;      // 하루에 뽑는 임무 수. 0 = 임무를 쓰지 않는다
    public int MissionGp { get; init; } = 200;
    public int MissionExp { get; init; } = 50;
    public int MissionAllGp { get; init; } = 300;
    public int MissionPlayMinutes { get; init; } = 30; // 임무마다 채울 양. 0 이면 그 임무는 뽑지 않는다
    public int MissionDiceGames { get; init; } = 3;
    public int MissionDiceWins { get; init; } = 1;
    public int MissionDicePeople { get; init; } = 0;   // 사람이 적은 서버에서는 마칠 수 없으므로 처음에는 쓰지 않는다
    public int MissionPurchases { get; init; } = 1;
    public int MissionVisits { get; init; } = 5;
    public int WeeklyCount { get; init; } = 2;         // 한 주에 뽑는 임무 수. 0 = 이번 주 임무를 쓰지 않는다
    public int WeeklyGp { get; init; } = 1500;
    public int WeeklyExp { get; init; } = 300;
    public int WeeklyPlayMinutes { get; init; } = 180; // 임무마다 채울 양. 0 이면 그 임무는 뽑지 않는다
    public int WeeklyDiceGames { get; init; } = 12;
    public int WeeklyDiceWins { get; init; } = 5;
    public int WeeklyDicePeople { get; init; } = 0;
    public int WeeklyPurchases { get; init; } = 5;
    public int WeeklyDays { get; init; } = 3;
    public int LadderStages { get; init; } = 10;       // 컴퓨터 단계별 도전의 단계 수. 0 = 쓰지 않는다
    public int LadderFirstCost { get; init; } = 150;   // 1단계 컴퓨터의 소환 수치와 단계마다 더하는 양
    public int LadderStepCost { get; init; } = 60;
    public int LadderGp { get; init; } = 300;          // 처음 이긴 단계의 번호를 곱해 준다
    public int QuizEveryMinutes { get; init; } = 30;   // 0 = 저절로 내지 않는다. 낼 문제가 없어도 내지 않는다
    public int QuizFromHour { get; init; } = 19;       // 한국 시각. 시작과 끝이 같으면 하루 내내
    public int QuizToHour { get; init; } = 23;
    public int QuizSeconds { get; init; } = 120;
    public int QuizGp { get; init; } = 500;
    public int QuizDailyWins { get; init; } = 3;       // 한 계정이 하루에 보상을 받는 횟수
    public int DicePrize1 { get; init; } = 5000;      // 주사위 월간 순위 1~3위에게 다음 달에 주는 GP
    public int DicePrize2 { get; init; } = 3000;
    public int DicePrize3 { get; init; } = 1000;
    public int DicePrizeGames { get; init; } = 5;     // 보상을 받으려면 사람과 해야 하는 판 수
    [JsonIgnore] public bool HasDicePrize => DicePrize1 > 0 || DicePrize2 > 0 || DicePrize3 > 0;
    public int GiftDailyGp { get; init; } = 10_000;   // 한 계정이 하루에 보낼 수 있는 GP. 0 = 선물을 쓰지 않는다
    public int GiftReceiveGp { get; init; } = 30_000; // 한 계정이 하루에 받을 수 있는 GP. 0 = 제한 없음
    public int GiftLevel { get; init; } = 3;
    public int GiftDailyItems { get; init; } = 3;     // 한 계정이 하루에 보낼 수 있는 아이템 수. 0 = 아이템 선물을 쓰지 않는다
    public int GuildCost { get; init; } = 10_000;
    public int GuildMembers { get; init; } = 30;
    public int ShopBuybackPercent { get; init; } = 50;
    public int ShopSameCardLimit { get; init; } = 3;
    public int ShopClothingBasePercent { get; init; } = 100;
    public int ShopClothingVariantGp { get; init; } = 100;
    public int ShopBasicCardGp { get; init; } = 300;
    public int ShopOtherCardGp { get; init; } = 1500;
    public int ShopCardSummonGp { get; init; } = 10;
    public int ShopCardVariantGp { get; init; } = 50;

    internal sealed record NumericField(string Group, string Label, int Min, int Max,
        Func<ServerTuning, int> Read, Func<ServerTuning, int, ServerTuning> Write);

    // 관리 화면의 입력 범위와 서버가 설정 파일을 읽을 때 사용하는 범위를 일치시킨다.
    internal static IReadOnlyList<NumericField> Fields { get; } =
    [
        new("Session", "지급 간격 (초)", 1, 86400, t => t.SessionGpIntervalSeconds, (t, v) => t with { SessionGpIntervalSeconds = v }),
        new("Session", "간격당 GP", 0, 1000000, t => t.SessionGpPerInterval, (t, v) => t with { SessionGpPerInterval = v }),
        new("Session", "최소 지급 GP", 0, 1000000, t => t.SessionGpMinimum, (t, v) => t with { SessionGpMinimum = v }),
        new("Streak", "연속 출석 보너스 간격 (일)", 2, 365, t => t.StreakDays, (t, v) => t with { StreakDays = v }),
        new("Streak", "연속 출석 보너스 GP", 0, 1000000, t => t.StreakGp, (t, v) => t with { StreakGp = v }),
        new("Streak", "연속 출석 보너스 FP", 0, 65535, t => t.StreakFp, (t, v) => t with { StreakFp = v }),
        new("Level", "접속 1분당 경험치", 0, 10000, t => t.ExpPerMinute, (t, v) => t with { ExpPerMinute = v }),
        new("Level", "주사위 한 판 경험치", 0, 100000, t => t.ExpPerDiceGame, (t, v) => t with { ExpPerDiceGame = v }),
        new("Level", "주사위 승리 추가 경험치", 0, 100000, t => t.ExpPerDiceWin, (t, v) => t with { ExpPerDiceWin = v }),
        new("Level", "출석 경험치", 0, 100000, t => t.ExpPerAttendance, (t, v) => t with { ExpPerAttendance = v }),
        new("Level", "레벨당 필요 경험치", 1, 1000000, t => t.ExpPerLevel, (t, v) => t with { ExpPerLevel = v }),
        new("Level", "레벨당 보상 GP", 0, 1000000, t => t.LevelUpGp, (t, v) => t with { LevelUpGp = v }),
        new("Speech", "발표방 정원 (명)", 2, 30, t => t.SpeechCapacity, (t, v) => t with { SpeechCapacity = v }),
        new("Speech", "발표 제한 시간 (초)", 10, 3600, t => t.SpeechDurationSeconds, (t, v) => t with { SpeechDurationSeconds = v }),
        new("Speech", "발표 준비 시간 (초)", 1, 600, t => t.SpeechPrepareSeconds, (t, v) => t with { SpeechPrepareSeconds = v }),
        new("Speech", "결과 표시 시간 (초)", 1, 60, t => t.SpeechResultSeconds, (t, v) => t with { SpeechResultSeconds = v }),
        new("Speech", "합격 평균 점수", 0, 10, t => t.SpeechPassAverage, (t, v) => t with { SpeechPassAverage = v }),
        new("Speech", "합격 기본 GP", 0, 1000000, t => t.SpeechBaseGp, (t, v) => t with { SpeechBaseGp = v }),
        new("Speech", "합계 1점당 GP", 0, 1000000, t => t.SpeechGpPerPoint, (t, v) => t with { SpeechGpPerPoint = v }),
        new("Seminar", "세미나 정원 상한 (명)", 2, 20, t => t.SeminarCapacity, (t, v) => t with { SeminarCapacity = v }),
        new("Seminar", "1인당 종료 보너스 GP", 0, 1000000, t => t.SeminarBonusGp, (t, v) => t with { SeminarBonusGp = v }),
        new("Seminar", "보너스 최소 참가 인원", 2, 20, t => t.SeminarBonusMinMembers, (t, v) => t with { SeminarBonusMinMembers = v }),
        new("Seminar", "개인별 보너스 재지급 간격 (분)", 0, 1440, t => t.SeminarBonusCooldownMinutes, (t, v) => t with { SeminarBonusCooldownMinutes = v }),
        new("Mission", "하루 임무 수 (개)", 0, 6, t => t.MissionCount, (t, v) => t with { MissionCount = v }),
        new("Mission", "임무당 GP", 0, 1000000, t => t.MissionGp, (t, v) => t with { MissionGp = v }),
        new("Mission", "임무당 경험치", 0, 100000, t => t.MissionExp, (t, v) => t with { MissionExp = v }),
        new("Mission", "모두 마치면 더 주는 GP", 0, 1000000, t => t.MissionAllGp, (t, v) => t with { MissionAllGp = v }),
        new("Mission", "접속하기 (분)", 0, 1440, t => t.MissionPlayMinutes, (t, v) => t with { MissionPlayMinutes = v }),
        new("Mission", "주사위 하기 (판)", 0, 100, t => t.MissionDiceGames, (t, v) => t with { MissionDiceGames = v }),
        new("Mission", "주사위 이기기 (번)", 0, 100, t => t.MissionDiceWins, (t, v) => t with { MissionDiceWins = v }),
        new("Mission", "사람과 주사위 하기 (판)", 0, 100, t => t.MissionDicePeople, (t, v) => t with { MissionDicePeople = v }),
        new("Mission", "상점에서 사기 (개)", 0, 100, t => t.MissionPurchases, (t, v) => t with { MissionPurchases = v }),
        new("Mission", "서로 다른 곳 가기 (곳)", 0, 20, t => t.MissionVisits, (t, v) => t with { MissionVisits = v }),
        new("Weekly", "한 주 임무 수 (개)", 0, 6, t => t.WeeklyCount, (t, v) => t with { WeeklyCount = v }),
        new("Weekly", "이번 주 임무당 GP", 0, 1000000, t => t.WeeklyGp, (t, v) => t with { WeeklyGp = v }),
        new("Weekly", "이번 주 임무당 경험치", 0, 100000, t => t.WeeklyExp, (t, v) => t with { WeeklyExp = v }),
        new("Weekly", "한 주 접속하기 (분)", 0, 10080, t => t.WeeklyPlayMinutes, (t, v) => t with { WeeklyPlayMinutes = v }),
        new("Weekly", "한 주 주사위 하기 (판)", 0, 1000, t => t.WeeklyDiceGames, (t, v) => t with { WeeklyDiceGames = v }),
        new("Weekly", "한 주 주사위 이기기 (번)", 0, 1000, t => t.WeeklyDiceWins, (t, v) => t with { WeeklyDiceWins = v }),
        new("Weekly", "한 주 사람과 주사위 하기 (판)", 0, 1000, t => t.WeeklyDicePeople, (t, v) => t with { WeeklyDicePeople = v }),
        new("Weekly", "한 주 상점에서 사기 (개)", 0, 1000, t => t.WeeklyPurchases, (t, v) => t with { WeeklyPurchases = v }),
        new("Weekly", "오늘의 임무를 모두 마친 날 (일)", 0, 7, t => t.WeeklyDays, (t, v) => t with { WeeklyDays = v }),
        new("Ladder", "단계 수", 0, 30, t => t.LadderStages, (t, v) => t with { LadderStages = v }),
        new("Ladder", "1단계 소환 수치", 64, 1000, t => t.LadderFirstCost, (t, v) => t with { LadderFirstCost = v }),
        new("Ladder", "단계마다 더하는 소환 수치", 0, 500, t => t.LadderStepCost, (t, v) => t with { LadderStepCost = v }),
        new("Ladder", "첫 보상 GP (단계 번호를 곱함)", 0, 1000000, t => t.LadderGp, (t, v) => t with { LadderGp = v }),
        new("Quiz", "문제를 내는 간격 (분)", 0, 1440, t => t.QuizEveryMinutes, (t, v) => t with { QuizEveryMinutes = v }),
        new("Quiz", "퀴즈 시작 시각 (시)", 0, 23, t => t.QuizFromHour, (t, v) => t with { QuizFromHour = v }),
        new("Quiz", "퀴즈 끝 시각 (시)", 0, 24, t => t.QuizToHour, (t, v) => t with { QuizToHour = v }),
        new("Quiz", "문제 제한 시간 (초)", 20, 600, t => t.QuizSeconds, (t, v) => t with { QuizSeconds = v }),
        new("Quiz", "맞힌 사람에게 주는 GP", 0, 1000000, t => t.QuizGp, (t, v) => t with { QuizGp = v }),
        new("Quiz", "하루에 보상받는 횟수", 1, 100, t => t.QuizDailyWins, (t, v) => t with { QuizDailyWins = v }),
        new("DicePrize", "월간 1위 GP", 0, 10000000, t => t.DicePrize1, (t, v) => t with { DicePrize1 = v }),
        new("DicePrize", "월간 2위 GP", 0, 10000000, t => t.DicePrize2, (t, v) => t with { DicePrize2 = v }),
        new("DicePrize", "월간 3위 GP", 0, 10000000, t => t.DicePrize3, (t, v) => t with { DicePrize3 = v }),
        new("DicePrize", "보상받을 최소 판 수", 1, 1000, t => t.DicePrizeGames, (t, v) => t with { DicePrizeGames = v }),
        new("Gift", "하루에 보낼 수 있는 GP", 0, 1000000, t => t.GiftDailyGp, (t, v) => t with { GiftDailyGp = v }),
        new("Gift", "하루에 받을 수 있는 GP", 0, 10000000, t => t.GiftReceiveGp, (t, v) => t with { GiftReceiveGp = v }),
        new("Gift", "하루에 보낼 수 있는 아이템 (개)", 0, 100, t => t.GiftDailyItems, (t, v) => t with { GiftDailyItems = v }),
        new("Gift", "보낼 수 있는 레벨", 1, 255, t => t.GiftLevel, (t, v) => t with { GiftLevel = v }),
        new("Guild", "기사단 만드는 비용 GP", 0, 1000000, t => t.GuildCost, (t, v) => t with { GuildCost = v }),
        new("Guild", "기사단 정원 (명)", 2, 100, t => t.GuildMembers, (t, v) => t with { GuildMembers = v }),
        new("Shop", "중고 매입 비율 (%)", 0, 100, t => t.ShopBuybackPercent, (t, v) => t with { ShopBuybackPercent = v }),
        new("Shop", "같은 카드 구매 보유 한도", 1, 35, t => t.ShopSameCardLimit, (t, v) => t with { ShopSameCardLimit = v }),
        new("Shop", "의류 기본 가격 배율 (%)", 0, 10000, t => t.ShopClothingBasePercent, (t, v) => t with { ShopClothingBasePercent = v }),
        new("Shop", "의류 품목별 가격 가산 단위 GP", 0, 1000000, t => t.ShopClothingVariantGp, (t, v) => t with { ShopClothingVariantGp = v }),
        new("Shop", "일반 카드 기본 GP", 0, 1000000, t => t.ShopBasicCardGp, (t, v) => t with { ShopBasicCardGp = v }),
        new("Shop", "기타 카드 기본 GP", 0, 1000000, t => t.ShopOtherCardGp, (t, v) => t with { ShopOtherCardGp = v }),
        new("Shop", "카드 소환 수치 1당 GP", 0, 1000000, t => t.ShopCardSummonGp, (t, v) => t with { ShopCardSummonGp = v }),
        new("Shop", "카드 품목별 가격 가산 단위 GP", 0, 1000000, t => t.ShopCardVariantGp, (t, v) => t with { ShopCardVariantGp = v }),
    ];

    internal ServerTuning Normalized()
    {
        ServerTuning result = this;
        foreach (var field in Fields)
        {
            int value = field.Read(this);
            int clamped = Math.Clamp(value, field.Min, field.Max);
            if (value != clamped) result = field.Write(result, clamped);
        }
        // 최소 인원이 정원보다 크면 보너스를 아무도 받을 수 없다
        if (result.SeminarBonusMinMembers > result.SeminarCapacity)
            result = result with { SeminarBonusMinMembers = result.SeminarCapacity };
        return result;
    }
}

public static class AdminJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string PipeName(int port) => $"FourLeafServer.Admin.{port}";
}

public sealed record AdminRequest(string Cmd)
{
    public long? LogSince { get; init; }
    public int? Sid { get; init; }
    public string? Account { get; init; }
    /// <summary>blockAddress, unblockAddress: 접속 주소. 포트가 붙어 있어도 된다.</summary>
    public string? Address { get; init; }
    public long? AvatarId { get; init; }
    /// <summary>closeReport, reopenReport: 신고 번호(AdminReport.Id).</summary>
    public long? ReportId { get; init; }
    public long? GuildId { get; init; }
    /// <summary>diceRanks: 이번 달(한국 날짜)만. 아니면 전체 기간.</summary>
    public bool ThisMonth { get; init; }
    /// <summary>diceRanks: 지난달만. 준 순위 보상(PrizeGp)도 붙는다.</summary>
    public bool LastMonth { get; init; }
    /// <summary>giveItem: 상품 키(class&lt;&lt;16 | 번호).</summary>
    public uint? ItemKey { get; init; }
    /// <summary>takeItem: 가방 줄 번호(AdminBagItem.Id).</summary>
    public long? ItemId { get; init; }
    /// <summary>pointLog: 이 번호보다 오래된 기록부터. 없으면 최근부터.</summary>
    public long? BeforeId { get; init; }
    /// <summary>pointLog: shop, admin, reward. 없으면 전체. giveAll: online, all. actions: AdminAction.Groups 의 값.</summary>
    public string? Kind { get; init; }
    public string? Town { get; init; }
    public int? RoomId { get; init; }
    public string? Title { get; init; }
    public string? Text { get; init; }
    public string? Password { get; init; }
    /// <summary>suspend, blockAddress: 막을 날 수. 없으면 무기한. addCoupon: 쓸 수 있는 날 수. 없으면 기한이 없다.</summary>
    public int? Days { get; init; }
    /// <summary>mute: 대화를 금지할 분(없으면 무기한). planStop: 몇 분 뒤에 끌지. planNotice: 되풀이할 간격(분), 없으면 한 번.</summary>
    public int? Minutes { get; init; }
    public bool Restart { get; init; }
    /// <summary>addRewardEvent: 끝나는 시각과 보상의 배수. 배수가 없으면 그대로다. 시작 시각은 At 이고, 없으면 지금부터.</summary>
    public DateTimeOffset? EndAt { get; init; }
    public int? ExpTimes { get; init; }
    public int? GpTimes { get; init; }
    public int? FpTimes { get; init; }
    public long? EventId { get; init; }
    /// <summary>addCoupon: 받을 수 있는 인원. 없으면 제한이 없다.</summary>
    public int? MaxUses { get; init; }
    /// <summary>saveAchievement: 저장할 값. deleteAchievement: 번호(Id)만 본다.</summary>
    public AdminAchievement? Achievement { get; init; }
    /// <summary>saveFpGoods, saveQuiz: 저장할 값(번호가 0 이면 추가). addSale, addTournament: 새로 만들 값. 지우는 명령은 번호만 본다.</summary>
    public AdminFpGoods? FpGoods { get; init; }
    public AdminShopSale? Sale { get; init; }
    public AdminQuiz? Quiz { get; init; }
    public AdminTournament? Tournament { get; init; }
    /// <summary>setMatchWinner: 경기 번호와 이긴 참가자의 번호.</summary>
    public long? MatchId { get; init; }
    public long? PlayerId { get; init; }
    /// <summary>planNotice: 처음 보낼 시각.</summary>
    public DateTimeOffset? At { get; init; }
    /// <summary>deleteNotice: 공지 예약 번호(AdminPlannedNotice.Id).</summary>
    public long? NoticeId { get; init; }
    /// <summary>giveAll: 지급하지 않고 받을 아바타 수만 센다. blockAddress: 차단하지 않고 끊길 접속만 알려 준다.</summary>
    public bool Preview { get; init; }
    public long? Gp { get; init; }
    public int? Fp { get; init; }
    public int? Level { get; init; }
    public ServerSettings? Settings { get; init; }
    public int? MinimumGpIncrease { get; init; }
    public bool GpActivityOnly { get; init; }
    public int? PacketRateThreshold { get; init; }
    public int? TrafficRateThreshold { get; init; }
    /// <summary>setWeather: 0시부터 23시까지의 마을 날씨 값.</summary>
    public List<int>? WeatherHours { get; init; }
}

public sealed record AdminResponse(bool Ok)
{
    public string? Message { get; init; }
    public AdminSnapshot? Snapshot { get; init; }
    public List<AdminAccount>? Accounts { get; init; }
    public AdminBag? Bag { get; init; }
    public AdminPointLog? PointLog { get; init; }
    public List<AdminDiceRank>? DiceRanks { get; init; }
    public List<AdminLogLine>? Log { get; init; }
    public AdminMonitoring? Monitoring { get; init; }
    public List<AdminBlock>? Blocks { get; init; }
    public List<AdminPlannedNotice>? PlannedNotices { get; init; }
    public List<AdminCoupon>? Coupons { get; init; }
    public List<AdminAchievement>? Achievements { get; init; }
    public List<AdminAction>? Actions { get; init; }
    public List<AdminFpGoods>? FpGoods { get; init; }
    public List<AdminShopSale>? Sales { get; init; }
    public List<AdminQuiz>? Quizzes { get; init; }
    public List<AdminTournament>? Tournaments { get; init; }
    public List<AdminGuild>? Guilds { get; init; }
    public List<AdminRewardEvent>? RewardEvents { get; init; }
    /// <summary>giveAll: 받은(Preview 면 받을) 아바타 수. blockAddress: Preview 일 때 끊길 접속 수. applySettings: 적용한 금칙어 수.</summary>
    public int? Count { get; init; }
}

public sealed record AdminMonitoring(
    List<AdminTraffic> Traffic, List<AdminWatchEvent> Chat, List<AdminWatchEvent> Game,
    List<AdminGpIncrease>? Gp, string GpDate)
{
    /// <summary>처리하지 않은 신고부터. 이 기능이 없던 서버는 보내지 않는다.</summary>
    public List<AdminReport>? Reports { get; init; }
    /// <summary>이용 통계. GP 증가를 함께 물을 때만 온다. 최근 날짜부터.</summary>
    public List<AdminDay>? Days { get; init; }
}

/// <summary>주사위의 잔영 전적. Wins, Losses 는 사람과 한 판이고 Rank 는 사람과 한 판이 없으면 null. 도중에 나간 판(Leaves)은 패배에도 들어 있다.</summary>
public sealed record AdminDiceRank(long AvatarId, string Avatar, string Account, int Wins, int Losses)
{
    public int? Rank { get; init; }
    public int Leaves { get; init; }
    public int BotWins { get; init; }
    public int BotLosses { get; init; }
    public long PrizeGp { get; init; } // 월간 순위 보상. 지난달을 볼 때만 채운다
    public DateTimeOffset LastAt { get; init; }
    [JsonIgnore] public double Rate => Wins + Losses == 0 ? -1 : (double)Wins / (Wins + Losses);
    [JsonIgnore] public string RateText => Rate < 0 ? "–" : $"{Math.Floor(Rate * 100):0}%";
    [JsonIgnore] public string PrizeText => PrizeGp == 0 ? "–" : $"{PrizeGp:N0} GP";
    [JsonIgnore] public string BotText => BotWins + BotLosses == 0 ? "–" : $"{BotWins:N0}승 {BotLosses:N0}패";
}

/// <summary>한국 날짜 하루의 이용 통계. 방문·접속·동시 접속은 이 기능이 생기기 전 날짜에는 없다(null).</summary>
public sealed record AdminDay(string Day)
{
    public int? Visitors { get; init; }
    public int? Logins { get; init; }
    public int? Peak { get; init; }
    public DateTimeOffset? PeakAt { get; init; }
    public int NewAccounts { get; init; }
    /// <summary>게임에서 얻은 GP. 운영자 지급, 아바타 생성 지급, 판매는 뺀다.</summary>
    public long EarnedGp { get; init; }
    /// <summary>상점에서 쓴 GP. 판매로 돌려받은 만큼 뺀다.</summary>
    public long ShopGp { get; init; }
}

public sealed record AdminTraffic(int Sid, string Account, string Avatar, string Place, string Remote,
    double PacketsPerSecond, double KiBPerSecond, bool Elevated)
{
    [JsonIgnore]
    public string Status => Elevated ? "확인 후보" : "";
}

/// <summary>게임에서 /신고 로 보낸 신고. 아바타 이름은 신고한 때의 것이다.</summary>
public sealed record AdminReport(long Id, DateTimeOffset Time, string Reporter, string ReporterAvatar, string Target, string TargetAvatar, string Place, string Text)
{
    public DateTimeOffset? HandledAt { get; init; }
    [JsonIgnore] public string Status => HandledAt is null ? "" : "처리함";
}

public sealed record AdminWatchEvent(DateTimeOffset Time, string Account, string Avatar, string Place, string Reason, string Detail);

public sealed record AdminGpIncrease(string Account, long NetGp, long AdminGp, long InitialGp, long GameplayGp);

public sealed record AdminSnapshot
{
    public int Pid { get; init; }
    public string Bind { get; init; } = "";
    public int Port { get; init; }
    public string DbPath { get; init; } = "";
    public DateTimeOffset StartedAt { get; init; }
    public long TotalConnections { get; init; }
    public long PacketsIn { get; init; }
    public long PacketsOut { get; init; }
    public long MemoryBytes { get; init; }
    /// <summary>마지막 자동 백업이 실패한 이유. 정상이면 null.</summary>
    public string? BackupError { get; init; }
    /// <summary>예고한 중지 시각. 없으면 null. StopRestarts 면 끈 뒤 관리 프로그램이 다시 켠다.</summary>
    public DateTimeOffset? StopAt { get; init; }
    public bool StopRestarts { get; init; }
    /// <summary>처리하지 않은 신고 수.</summary>
    public int OpenReports { get; init; }
    /// <summary>지금까지 들어온 마지막 신고의 번호와, 처리하지 않은 신고 가운데 마지막 것. 관리 프로그램이 새 신고를 알릴 때 쓴다.</summary>
    public long LastReportId { get; init; }
    public AdminOpenReport? OpenReport { get; init; }
    public int AccountCount { get; init; }
    public int AvatarCount { get; init; }
    public List<AdminSession> Sessions { get; init; } = [];
    public List<AdminChatRoom> ChatRooms { get; init; } = [];
    public List<AdminDiceRoom> DiceRooms { get; init; } = [];
    public List<AdminHall> Halls { get; init; } = [];
}

/// <summary>CharId 는 캐릭터 번호(0x80 = 여성). 아바타를 고르기 전이면 null.</summary>
public sealed record AdminSession(
    int Sid, string Account, string Avatar, int Level, long Gp, int Fp, string Place, string Remote,
    DateTimeOffset ConnectedAt, DateTimeOffset LastActiveAt, bool IsOperator, int? CharId = null);

public sealed record AdminChatRoom(
    string Town, string TownName, int RoomId, string Title, string Host, int Count, int Max,
    bool HasPassword, bool Closed, bool Permanent, string Members);

public sealed record AdminDiceRoom(
    string Town, string TownName, int RoomId, string Title, string Host, int Count, int Max,
    bool HasPassword, bool Playing, bool TeamMode, uint MapId, DateTimeOffset? StartedAt, string Members);

public sealed record AdminHall(string Name, string Title, string State, int Count, int Max, string Detail);

/// <summary>계정과 그 아바타. 비밀번호·비밀번호 힌트·가입 정보는 넣지 않는다.</summary>
public sealed record AdminAccount(
    string Id, string RealName, string Gender, long LoginCount, long TotalSeconds,
    DateTimeOffset? CreatedAt, DateTimeOffset? LastLoginAt, bool Online, List<AdminAvatar> Avatars)
{
    /// <summary>무기한 정지의 끝 시각.</summary>
    public static readonly DateTimeOffset Forever = new(9999, 12, 31, 0, 0, 0, TimeSpan.Zero);
    public const int MaxSuspendDays = 3650, MaxSuspendReason = 100;

    /// <summary>이용 정지가 끝나는 시각. 정지가 아니면 null.</summary>
    public DateTimeOffset? SuspendedUntil { get; init; }
    public string? SuspendReason { get; init; }
    /// <summary>대화 금지가 끝나는 시각. 금지가 아니면 null.</summary>
    public DateTimeOffset? MutedUntil { get; init; }
    /// <summary>이어지고 있는 연속 출석 날수. 끊겼으면 0.</summary>
    public int AttendanceStreak { get; init; }
}

/// <summary>신고 알림에 쓰는 신고의 번호와 신고당한 아바타.</summary>
public sealed record AdminOpenReport(long Id, string Target);

/// <summary>기사단. Members 는 단장, 들어온 순서대로다.</summary>
public sealed record AdminGuild(long Id, string Name, DateTimeOffset CreatedAt, List<AdminGuildMember> Members)
{
    /// <summary>한국 날짜로 이번 달과 지난달의 기사단 순위. 전적이 없으면 null.</summary>
    public GuildScore? ThisMonth { get; init; }
    public GuildScore? LastMonth { get; init; }
}

/// <summary>기사단이 주사위의 잔영에서 쌓은 전적과 순위.</summary>
public sealed record GuildScore(long GuildId, string Name, int Rank, int Wins, int Losses);

public sealed record AdminGuildMember(long AvatarId, string Name, string Account, bool Leader, DateTimeOffset JoinedAt, bool Online = false);

/// <summary>운영자가 한 일. Account 는 대상 계정이고 없으면 빈 글이다. Actor 는 게임 안에서 명령한 운영자의 계정이고 매니저에서 했으면 빈 글이다.</summary>
public sealed record AdminAction(long Id, DateTimeOffset Time, string Cmd, string Account, string Text, string Actor = "")
{
    public static readonly (string Group, string Label)[] Groups =
        [("account", "계정·아바타"), ("sanction", "제재·신고"), ("reward", "지급·이벤트"), ("notice", "공지"), ("server", "설정·서버")];

    /// <summary>기록하는 명령. 날씨는 하루 두 번 저절로 바뀌므로 남기지 않는다.</summary>
    public static readonly (string Cmd, string Label, string Group)[] Kinds =
    [
        ("setAvatar", "아바타 수정", "account"), ("renameAvatar", "이름 변경", "account"), ("deleteAvatar", "아바타 삭제", "account"),
        ("giveItem", "가방에 넣음", "account"), ("takeItem", "가방에서 뺌", "account"), ("setPassword", "비밀번호 변경", "account"), ("deleteAccount", "계정 삭제", "account"),
        ("renameGuild", "기사단 이름", "account"), ("setGuildLeader", "기사단 단장", "account"), ("removeGuildMember", "기사단 내보냄", "account"), ("deleteGuild", "기사단 해산", "account"),
        ("kick", "접속 끊기", "sanction"), ("suspend", "이용 정지", "sanction"), ("unsuspend", "정지 해제", "sanction"), ("mute", "대화 금지", "sanction"), ("unmute", "금지 해제", "sanction"),
        ("blockAddress", "주소 차단", "sanction"), ("unblockAddress", "차단 해제", "sanction"), ("closeReport", "신고 처리", "sanction"), ("reopenReport", "신고 다시 열기", "sanction"),
        ("renameRoom", "방 제목 변경", "sanction"), ("clearRoomPassword", "방 비밀번호 풀기", "sanction"),
        ("giveAll", "전체 지급", "reward"), ("addCoupon", "쿠폰 만들기", "reward"), ("deleteCoupon", "쿠폰 삭제", "reward"), ("saveAchievement", "도전 과제 저장", "reward"), ("deleteAchievement", "도전 과제 삭제", "reward"), ("addRewardEvent", "이벤트 정하기", "reward"), ("deleteRewardEvent", "이벤트 종료·삭제", "reward"),
        ("saveFpGoods", "FP 상품 저장", "reward"), ("deleteFpGoods", "FP 상품 삭제", "reward"), ("addSale", "할인 정하기", "reward"), ("deleteSale", "할인 삭제", "reward"),
        ("saveQuiz", "퀴즈 저장", "reward"), ("deleteQuiz", "퀴즈 삭제", "reward"), ("askQuiz", "퀴즈 내기", "reward"),
        ("addTournament", "대회 만들기", "reward"), ("deleteTournament", "대회 취소·삭제", "reward"), ("setMatchWinner", "대회 승자 정하기", "reward"),
        ("notice", "공지", "notice"), ("planNotice", "공지 예약", "notice"), ("deleteNotice", "공지 예약 삭제", "notice"),
        ("applySettings", "설정 변경", "server"), ("planStop", "점검 예고", "server"), ("cancelStop", "예고 취소", "server"), ("backup", "백업", "server"), ("stop", "서버 중지", "server"),
    ];

    [JsonIgnore] public string Label => Kinds.FirstOrDefault(k => k.Cmd == Cmd).Label ?? Cmd;
    [JsonIgnore] public string By => Actor.Length > 0 ? Actor : "매니저";
    [JsonIgnore] public string Line => Text.ReplaceLineEndings(" ");
    public override string ToString() => $"{Label} {Account} {Line} {By}"; // 화면 낭독기가 읽는 이름
}

public enum RewardEventState { Waiting, Running, Ended }

/// <summary>보상 이벤트. StartAt 부터 EndAt 앞까지 경험치, 접속 시간 GP, 출석 FP 를 이 배수로 준다(1 = 그대로).</summary>
public sealed record AdminRewardEvent(long Id, string Name, DateTimeOffset StartAt, DateTimeOffset EndAt, int ExpTimes, int GpTimes, int FpTimes)
{
    public const int MaxTimes = 5, MaxName = 20, MaxDaysAhead = 60, MaxCount = 30;

    public RewardEventState State(DateTimeOffset now) => now < StartAt ? RewardEventState.Waiting : now < EndAt ? RewardEventState.Running : RewardEventState.Ended;

    public string TimesText => string.Join(", ", new[] { (ExpTimes, "경험치"), (GpTimes, "접속 GP"), (FpTimes, "출석 FP") }.Where(x => x.Item1 > 1).Select(x => $"{x.Item2} {x.Item1}배"));

    /// <summary>끝나는 시각. 자정이면 헷갈리지 않게 앞날의 24:00 으로 쓴다.</summary>
    public static string EndLabel(DateTimeOffset end, string day)
        => end.TimeOfDay == TimeSpan.Zero ? end.AddDays(-1).ToString(day) + " 24:00" : end.ToString(day + " HH:mm");
}

public enum CouponState { Open, UsedUp, Expired }

/// <summary>쿠폰. MaxUses 가 0 이면 인원 제한이 없다. ExpiresAt 부터는 쓸 수 없다(한국 시간 자정).</summary>
public sealed record AdminCoupon(string Code, long Gp, int Fp, int MaxUses, int Used, DateTimeOffset? ExpiresAt, DateTimeOffset CreatedAt)
{
    public const int MinCode = 4, MaxCode = 20, MaxPeople = 1_000_000, MaxDays = 365, MaxCount = 200;

    /// <summary>대소문자, 빈칸, 줄표를 가리지 않는다. "abcd-1234" 와 "ABCD 1234" 는 같은 번호다.</summary>
    public static string Normalize(string code) => string.Concat(code.Where(c => !char.IsWhiteSpace(c) && c != '-')).ToUpperInvariant();

    public CouponState State(DateTimeOffset now) => ExpiresAt <= now ? CouponState.Expired : MaxUses > 0 && Used >= MaxUses ? CouponState.UsedUp : CouponState.Open;
}

/// <summary>도전 과제의 종류. 값은 DB 에 남으므로 바꾸지 않는다. 나오는 차례이기도 하다.</summary>
public enum AchievementKind { DiceWin = 1, DicePeopleWin = 2, DiceGame = 3, Attend = 4, PlayHours = 5, Level = 6, Buy = 7 }

/// <summary>도전 과제. On 이 false 면 쉬는 중이라 이용자에게 보이지 않는다. Done 은 이룬 계정 수다.</summary>
public sealed record AdminAchievement(long Id, AchievementKind Kind, int Target, string Name, long Gp, int Fp, bool On = true, int Done = 0)
{
    public const int MaxName = 20, MaxCount = 60;

    public static readonly (AchievementKind Kind, string Label, string Unit)[] Kinds =
    [
        (AchievementKind.DiceWin, "주사위 이기기", "번"), (AchievementKind.DicePeopleWin, "사람에게 주사위 이기기", "번"), (AchievementKind.DiceGame, "주사위 하기", "판"),
        (AchievementKind.Attend, "출석", "일"), (AchievementKind.PlayHours, "접속", "시간"), (AchievementKind.Level, "레벨", ""), (AchievementKind.Buy, "상점에서 사기", "개"),
    ];

    private (AchievementKind Kind, string Label, string Unit) Info => Kinds.FirstOrDefault(k => k.Kind == Kind);
    [JsonIgnore] public int MaxTarget => Kind == AchievementKind.Level ? 255 : 100_000;
    [JsonIgnore] public string GoalText => $"{Info.Label} {Target:N0}{Info.Unit}";
    public string ProgressText(long amount) => $"{Info.Label} {Math.Min(amount, Target):N0}/{Target:N0}{Info.Unit}";
}

/// <summary>FP 교환소의 상품. GP(Gp) 나 아이템(ItemKey) 가운데 하나다. Daily 는 한 계정이 하루에 바꿀 수 있는 횟수이고 0 이면 제한이 없다.</summary>
public sealed record AdminFpGoods(long Id, long Gp, uint ItemKey, int Fp, int Daily, bool On = true)
{
    public const int MaxCount = 30, MaxDaily = 100;
    /// <summary>서버가 채운다: 상품 이름과 지금까지 바꾼 횟수.</summary>
    public string Name { get; init; } = "";
    public int Traded { get; init; }
    [JsonIgnore] public string PriceText => $"{Fp:N0} FP" + (Daily > 0 ? $" (하루 {Daily}번)" : "");
}

/// <summary>상점 할인. Shop 은 ShopKind 의 이름이고 비어 있으면 모든 상점이다. Days 는 요일(1 = 일요일, 2 = 월요일 … 64 = 토요일의 합)이고 0 이면 날마다. 시각은 비어 있을 수 있다.</summary>
public sealed record AdminShopSale(long Id, string Shop, int Percent, int Days, DateTimeOffset? StartAt, DateTimeOffset? EndAt)
{
    public const int MinPercent = 5, MaxPercent = 90, MaxCount = 30, AllDays = 127;
    private const string DayNames = "일월화수목금토";

    public bool Ended(DateTimeOffset now) => EndAt <= now;
    public bool Applies(DateTimeOffset now)
        => !(StartAt > now) && !Ended(now) && (Days == 0 || (Days >> (int)now.ToOffset(TimeSpan.FromHours(9)).DayOfWeek & 1) != 0);

    /// <summary>"월·금요일, 12-29 10:00 ~ 12-31 24:00". 시각은 한국 시간이다.</summary>
    [JsonIgnore]
    public string WhenText
    {
        get
        {
            static DateTimeOffset K(DateTimeOffset t) => t.ToOffset(TimeSpan.FromHours(9));
            string days = Days is 0 or AllDays ? "" : string.Join('·', Enumerable.Range(1, 7).Select(d => d % 7).Where(d => (Days >> d & 1) != 0).Select(d => DayNames[d])) + "요일";
            string span = StartAt is null && EndAt is null ? "" : $"{(StartAt is { } from ? K(from).ToString("MM-dd HH:mm") : "")} ~ {(EndAt is { } to ? AdminRewardEvent.EndLabel(K(to), "MM-dd") : "")}".Trim();
            return days.Length == 0 ? span.Length == 0 ? "날마다" : span : span.Length == 0 ? "매주 " + days : days + ", " + span;
        }
    }
}

/// <summary>퀴즈 문제. Answers 는 맞는 답을 쉼표로 나눈 글이고 빈칸과 대소문자를 가리지 않는다. LastAt 은 마지막으로 낸 때.</summary>
public sealed record AdminQuiz(long Id, string Question, string Answers, bool On = true, DateTimeOffset? LastAt = null)
{
    public const int MaxQuestion = 100, MaxAnswers = 100, MaxCount = 500, RestDays = 7;

    public static string Normalize(string answer) => string.Concat(answer.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
    public IEnumerable<string> AnswerList() => Answers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).DistinctBy(Normalize);
    /// <summary>한 번 낸 문제는 RestDays 가 지난 뒤에 다시 저절로 낸다.</summary>
    public bool Ready(DateTimeOffset now) => On && !(LastAt > now.AddDays(-RestDays));
}

public enum TournamentState { Open, Running, Done, Cancelled }

/// <summary>주사위 대회. StartAt 까지 참가 신청을 받고 그때 대진을 짠다. 한 회전은 RoundMinutes 분이다.</summary>
public sealed record AdminTournament(long Id, string Name, DateTimeOffset StartAt, int RoundMinutes, int MaxPlayers, long Gp1, long Gp2)
{
    public const int MaxName = 20, MinPlayers = 2, MostPlayers = 32, MinRound = 10, MaxRound = 1440, MaxDaysAhead = 60, MaxCount = 30;

    public TournamentState State { get; init; }
    public int Round { get; init; }
    public DateTimeOffset? RoundEndsAt { get; init; }
    public List<AdminTournamentPlayer> Players { get; init; } = [];
    public List<AdminTournamentMatch> Matches { get; init; } = [];

    [JsonIgnore] public bool Active => State is TournamentState.Open or TournamentState.Running;
    public string NameOf(long? player) => Players.Find(p => p.Id == player)?.Name ?? "";
    /// <summary>이번 회전에 남은 사람 수로 정한 이름. 2명이면 결승, 4명이면 준결승이다.</summary>
    public string RoundName(int round)
    {
        int people = Matches.Where(m => m.Round == round).Sum(m => m.B is null ? 1 : 2);
        return people switch { <= 2 => "결승", 3 or 4 => "준결승", _ => $"{round}회전" };
    }
}

/// <summary>대회 참가자. AvatarId 가 null 이면 아바타가 지워졌다. Place 는 1(우승), 2(준우승), 0.</summary>
public sealed record AdminTournamentPlayer(long Id, long? AvatarId, string Name, string Account, int Place = 0, long PrizeGp = 0);

/// <summary>대회의 한 경기. A, B, Winner 는 참가자의 번호이고 B 가 null 이면 상대 없이 올라간다.</summary>
public sealed record AdminTournamentMatch(long Id, int Round, int No, long A, long? B, long? Winner);

public enum PlannedNoticeState { Waiting, Sent, Missed }

/// <summary>예약·반복 공지. At 은 다음에 보낼 시각(한 번짜리를 보냈으면 그 시각), EveryMinutes 는 되풀이할 간격이고 0 이면 한 번만 보낸다.</summary>
public sealed record AdminPlannedNotice(long Id, DateTimeOffset At, int EveryMinutes, string Text)
{
    public const int MinEvery = 10, Daily = 1440, Weekly = 10080, MaxDaysAhead = 60, MaxText = 1000, MaxCount = 30;
    /// <summary>서버가 꺼져 있었거나 멈춰 이보다 늦었으면 보내지 않는다.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(5);

    /// <summary>마지막으로 보낸 시각과 받은 사람 수.</summary>
    public DateTimeOffset? LastAt { get; init; }
    public int LastCount { get; init; }

    public PlannedNoticeState State(DateTimeOffset now)
        => EveryMinutes > 0 ? PlannedNoticeState.Waiting : LastAt is not null ? PlannedNoticeState.Sent : now - At > Grace ? PlannedNoticeState.Missed : PlannedNoticeState.Waiting;

    /// <summary>now 뒤에 처음 오는 차례. 놓친 차례를 몰아서 보내지 않고, 시각은 처음 정한 때에 맞춘다.</summary>
    public DateTimeOffset NextAfter(DateTimeOffset now)
        => EveryMinutes <= 0 || At > now ? At : At.AddMinutes(EveryMinutes * (Math.Floor((now - At).TotalMinutes / EveryMinutes) + 1));
}

/// <summary>차단한 접속 주소. Until 이 AdminAccount.Forever 면 무기한이다.</summary>
public sealed record AdminBlock(string Address, DateTimeOffset Until, string Note, DateTimeOffset CreatedAt)
{
    /// <summary>차단한 뒤 다시 접속하려 한 횟수와 마지막 시각. 서버를 켠 뒤부터 센다.</summary>
    public int Tries { get; init; }
    public DateTimeOffset? LastTry { get; init; }
}

public sealed record AdminAvatar(long Id, string Name, int Level, long Gp, int Fp);

/// <summary>아바타의 GP·FP 기록. 최근 것부터이며, 더 오래된 기록이 남아 있으면 More 가 true.</summary>
public sealed record AdminPointLog(string Avatar, long Gp, int Fp, bool More, List<AdminPointEntry> Entries)
{
    /// <summary>"레벨 3, 경험치 120 / 300". 이 기능이 없던 서버는 보내지 않는다.</summary>
    public string? Level { get; init; }
}

/// <summary>GpAfter·FpAfter 는 이 변화 바로 뒤의 잔액. 지금 값에서 거꾸로 계산한다.</summary>
public sealed record AdminPointEntry(long Id, DateTimeOffset Time, string Text, long Gp, int Fp, long GpAfter, int FpAfter);

/// <summary>아바타의 가방. 계정이 접속 중(Online)이면 바꿀 수 없다.</summary>
public sealed record AdminBag(string Avatar, string Gender, bool Online, int Slots, List<AdminBagItem> Items);

public sealed record AdminBagItem(long Id, int Slot, uint Key, string Name, string Kind, string Gender, bool Equipped);

public sealed record AdminLogLine(long Seq, DateTimeOffset Time, string Text);
