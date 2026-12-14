using System.Net;

namespace FourLeafServer;

/// <summary>
/// 실행 환경(로컬 Windows / Docker Linux)에 따라 달라지는 설정.
/// 우선순위: 환경 변수 → 설정 파일(server-settings.json, 관리 프로그램이 쓴다) → 기본값(127.0.0.1:33000, Server\4leaf.db, 상위 폴더의 DBInfo.pak).
///   FOURLEAF_SETTINGS    설정 파일 경로 (기본 Server\server-settings.json)
///   FOURLEAF_BIND        수신 주소 (기본 127.0.0.1, Docker 에서는 0.0.0.0)
///   FOURLEAF_PORT        수신 포트 (기본 33000)
///   FOURLEAF_DB          SQLite DB 파일 경로
///   FOURLEAF_CLIENT_DIR  클라이언트 폴더(DBInfo.pak 위치)
///   FOURLEAF_OPERATORS   운영자 계정 ID 목록(쉼표 구분). 로그인 플래그 bit1 이 켜져 클라의 운영 명령(/대화중지 등)이 열린다
///   FOURLEAF_LOG_PACKETS 0 이면 패킷 16진수 로그를 남기지 않는다
///   FOURLEAF_NEWS        로그인 창 News 칸 문구. 줄바꿈은 \n 으로 쓴다. 첫 줄은 News 칸에, 나머지는 툴팁에 나온다
/// </summary>
public sealed record ServerConfig(IPAddress BindAddress, int Port, string DbPath, string ClientDir)
{
    public HashSet<string> Operators { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string News { get; init; } = DefaultNews;
    public string MapNotice { get; init; } = DefaultMapNotice;
    public string RegistrationNotice { get; init; } = DefaultRegistrationNotice;
    public string DiceNotice { get; init; } = DefaultDiceNotice;
    public int D1BotTargetCost { get; init; } = DefaultD1BotTargetCost;
    public Dictionary<uint, int> D1MapBonuses { get; init; } = DefaultD1MapBonuses;
    public bool LogPackets { get; init; } = true;
    public uint StartGp { get; init; } = ServerSettings.DefaultStartGp;
    public ushort StartFp { get; init; } = ServerSettings.DefaultStartFp;

    public const string DefaultRegistrationNotice =
        "네냐플 마법학원 입학신청 안내\r\n\r\n" +
        "포립(4LEAF) 로컬 서버에 오신 것을 환영합니다!\r\n\r\n" +
        "[OK] 버튼을 누르시면 이용자약관 동의 후\r\n" +
        "입학신청서(회원가입) 작성 화면으로 이동합니다.\r\n\r\n" +
        "모든 계정·포인트·의상·아이템 정보는 SQLite DB에 저장됩니다.";
    public const string DefaultDiceNotice =
        "주사위의 잔영\n방을 골라 입장하세요. 카드가 있어야 게임을 시작할 수 있습니다.";
    public const int DefaultD1BotTargetCost = 400;
    public static readonly Dictionary<uint, int> DefaultD1MapBonuses = new()
    {
        [197] = 20, [200] = 20, [159] = 25, [191] = 25, [193] = 25,
        [149] = 35, [173] = 35, [187] = 35, [189] = 35, [190] = 35, [192] = 35, [198] = 35,
        [199] = 40, [205] = 40, [153] = 45, [160] = 45, [165] = 45, [180] = 45, [183] = 45,
        [202] = 45, [207] = 45, [219] = 45, [221] = 45, [172] = 55, [195] = 55,
    };

    /// <summary>월드맵 공지 기본 문구(첫 줄 = 제목).</summary>
    public const string DefaultMapNotice =
        "4LEAF 로컬 서버\n\r지역을 클릭해 이동하세요.";

    /// <summary>
    /// 로그인 창 News 기본 문구(첫 줄 = News 칸, 나머지 = 마우스를 올리면 나오는 툴팁).
    /// News 칸은 반각 약 23자(한글 11자) 너비라 첫 줄이 길면 잘린다(실클라 확인).
    /// </summary>
    public const string DefaultNews =
        "어서 오세요! 4LEAF 서버\r\n"
        + "4LEAF 로컬 서버에 오신 것을 환영합니다. "
        + "계정이 없으면 '가입' 버튼으로 새로 만들 수 있습니다. 문의는 서버 운영자에게 해 주세요.";

    public string DbInfoPakPath => Path.Combine(ClientDir, "DBInfo.pak");

    public static string SettingsPath
        => Env("FOURLEAF_SETTINGS") is { } p ? Path.GetFullPath(p) : Path.Combine(ResolveServerRoot(), ServerSettings.FileName);

    private static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

    public static ServerConfig Load()
    {
        ServerSettings settings = new();
        try { settings = ServerSettings.Load(SettingsPath); }
        catch (Exception ex) { Console.WriteLine($"[설정] {SettingsPath} 을(를) 읽지 못해 기본값을 씁니다: {ex.Message}"); }
        return From(settings);
    }

    public static ServerConfig From(ServerSettings file)
    {
        string serverRoot = ResolveServerRoot();

        string bindText = Env("FOURLEAF_BIND") ?? file.Bind ?? "127.0.0.1";
        if (!IPAddress.TryParse(bindText, out var bind))
            bind = IPAddress.Loopback;

        int port = int.TryParse(Env("FOURLEAF_PORT"), out int p) && p is > 0 and < 65536 ? p
            : file.Port is > 0 and < 65536 ? file.Port.Value
            : ServerSettings.DefaultPort;

        string dbPath = (Env("FOURLEAF_DB") ?? file.DbPath) is { Length: > 0 } db
            ? Path.GetFullPath(db)
            : Path.Combine(serverRoot, "4leaf.db");

        string clientDir = (Env("FOURLEAF_CLIENT_DIR") ?? file.ClientDir) is { Length: > 0 } cd
            ? Path.GetFullPath(cd)
            : Path.GetFullPath(Path.Combine(serverRoot, ".."));

        var ops = (Env("FOURLEAF_OPERATORS") ?? string.Join(',', file.Operators ?? []))
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 환경 변수에는 줄바꿈을 글자 그대로 \n 으로 쓴다. 클라는 CR LF 로 줄을 나눈다
        string news = (Env("FOURLEAF_NEWS")?.Replace("\\n", "\n") ?? file.News) is { Length: > 0 } n
            ? n.Replace("\r\n", "\n").Replace("\n", "\r\n")
            : DefaultNews;

        // 월드맵 공지는 LF CR 로 줄을 나눈다(클라 공지 바)
        string mapNotice = file.MapNotice is { Length: > 0 } m
            ? m.Replace("\r\n", "\n").Replace("\n", "\n\r")
            : DefaultMapNotice;

        return new ServerConfig(bind, port, dbPath, clientDir)
        {
            Operators = ops,
            News = news,
            MapNotice = mapNotice,
            RegistrationNotice = string.IsNullOrWhiteSpace(file.RegistrationNotice)
                ? DefaultRegistrationNotice : file.RegistrationNotice.ReplaceLineEndings("\r\n"),
            DiceNotice = string.IsNullOrWhiteSpace(file.DiceNotice)
                ? DefaultDiceNotice : file.DiceNotice.ReplaceLineEndings("\n"),
            D1BotTargetCost = Math.Clamp(file.D1BotTargetCost ?? DefaultD1BotTargetCost, 1, 2000),
            D1MapBonuses = file.D1MapBonuses is { Count: > 0 } bonuses
                ? bonuses.Where(x => x.Key > 0 && x.Value >= 0).ToDictionary()
                : new Dictionary<uint, int>(DefaultD1MapBonuses),
            LogPackets = Env("FOURLEAF_LOG_PACKETS") is { } lp ? lp != "0" : file.LogPackets ?? true,
            StartGp = (uint)Math.Clamp(file.StartGp ?? ServerSettings.DefaultStartGp, 0, 2_000_000_000),
            StartFp = (ushort)Math.Clamp(file.StartFp ?? ServerSettings.DefaultStartFp, 0, ushort.MaxValue),
        };
    }

    private static string ResolveServerRoot()
    {
        // bin\Release\net10.0 에서 실행되면 csproj 가 있는 Server 폴더를 루트로 쓴다.
        string fromBin = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
        if (File.Exists(Path.Combine(fromBin, "FourLeafServer.csproj")))
            return fromBin;
        string cwd = Directory.GetCurrentDirectory();
        if (File.Exists(Path.Combine(cwd, "FourLeafServer.csproj")))
            return cwd;
        return AppContext.BaseDirectory;
    }
}
