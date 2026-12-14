using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FourLeafServer;

// 서버와 관리 프로그램(Manager/)이 함께 쓰는 자료형. Manager 프로젝트가 이 파일을 링크해서 컴파일한다.
// 통신: 로컬 파이프에 JSON 한 줄(AdminRequest) → JSON 한 줄(AdminResponse). 명령은 Admin.cs 참고.

/// <summary>
/// 서버 설정 파일(server-settings.json). null 인 값은 기본값을 쓴다. 같은 항목의 환경 변수(FOURLEAF_*)가 있으면 그쪽이 먼저다.
/// Bind, Port, DbPath, ClientDir 은 서버를 다시 시작해야 바뀌고 나머지는 실행 중에도 바꿀 수 있다.
/// </summary>
public sealed record ServerSettings
{
    public string? Bind { get; init; }
    public int? Port { get; init; }
    public string? DbPath { get; init; }
    public string? ClientDir { get; init; }
    public List<string>? Operators { get; init; }
    public string? News { get; init; }
    public string? MapNotice { get; init; }
    public string? RegistrationNotice { get; init; }
    public string? DiceNotice { get; init; }
    public int? D1BotTargetCost { get; init; }
    public Dictionary<uint, int>? D1MapBonuses { get; init; }
    public bool? LogPackets { get; init; }
    public int? StartGp { get; init; }
    public int? StartFp { get; init; }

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
}

public sealed record AdminResponse(bool Ok)
{
    public string? Message { get; init; }
    public AdminSnapshot? Snapshot { get; init; }
    public List<AdminAccount>? Accounts { get; init; }
    public List<AdminLogLine>? Log { get; init; }
}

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
