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
    public int? D1WinFp { get; init; }
    public List<string>? ModerationTerms { get; init; }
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
    public long? AvatarId { get; init; }
    public string? Town { get; init; }
    public int? RoomId { get; init; }
    public string? Title { get; init; }
    public string? Text { get; init; }
    public string? Password { get; init; }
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
    public List<AdminLogLine>? Log { get; init; }
    public AdminMonitoring? Monitoring { get; init; }
}

public sealed record AdminMonitoring(
    List<AdminTraffic> Traffic, List<AdminWatchEvent> Chat, List<AdminWatchEvent> Game,
    List<AdminGpIncrease>? Gp, string GpDate);

public sealed record AdminTraffic(int Sid, string Account, string Avatar, string Place, string Remote,
    double PacketsPerSecond, double KiBPerSecond, bool Elevated)
{
    [JsonIgnore]
    public string Status => Elevated ? "확인 후보" : "";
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
    DateTimeOffset? CreatedAt, DateTimeOffset? LastLoginAt, bool Online, List<AdminAvatar> Avatars);

public sealed record AdminAvatar(long Id, string Name, int Level, long Gp, int Fp);

public sealed record AdminLogLine(long Seq, DateTimeOffset Time, string Text);
