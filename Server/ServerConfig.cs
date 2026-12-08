using System.Net;

namespace FourLeafServer;

/// <summary>
/// 실행 환경(로컬 Windows / Docker Linux)에 따라 달라지는 설정.
/// 환경 변수가 없으면 기존 로컬 동작(127.0.0.1:33000, Server\4leaf.db, 상위 폴더의 DBInfo.pak)을 유지한다.
///   FOURLEAF_BIND        수신 주소 (기본 127.0.0.1, Docker 에서는 0.0.0.0)
///   FOURLEAF_PORT        수신 포트 (기본 33000)
///   FOURLEAF_DB          SQLite DB 파일 경로
///   FOURLEAF_CLIENT_DIR  클라이언트 폴더(DBInfo.pak 위치)
///   FOURLEAF_OPERATORS   운영자 계정 ID 목록(쉼표 구분). 로그인 플래그 bit1 이 켜져 클라의 운영 명령(/대화중지 등)이 열린다
///   FOURLEAF_NEWS        로그인 창 News 칸 문구. 줄바꿈은 \n 으로 쓴다. 첫 줄은 News 칸에, 나머지는 툴팁에 나온다
/// </summary>
public sealed record ServerConfig(IPAddress BindAddress, int Port, string DbPath, string ClientDir)
{
    public HashSet<string> Operators { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string News { get; init; } = DefaultNews;

    /// <summary>
    /// 로그인 창 News 기본 문구(첫 줄 = News 칸, 나머지 = 마우스를 올리면 나오는 툴팁).
    /// News 칸은 반각 약 23자(한글 11자) 너비라 첫 줄이 길면 잘린다(실클라 확인).
    /// </summary>
    public const string DefaultNews =
        "어서 오세요! 4LEAF 서버\r\n"
        + "4LEAF 로컬 서버에 오신 것을 환영합니다. "
        + "계정이 없으면 '가입' 버튼으로 새로 만들 수 있습니다. 문의는 서버 운영자에게 해 주세요.";

    public string DbInfoPakPath => Path.Combine(ClientDir, "DBInfo.pak");

    public static ServerConfig Load()
    {
        string serverRoot = ResolveServerRoot();

        string bindText = Environment.GetEnvironmentVariable("FOURLEAF_BIND") ?? "127.0.0.1";
        if (!IPAddress.TryParse(bindText, out var bind))
            bind = IPAddress.Loopback;

        int port = int.TryParse(Environment.GetEnvironmentVariable("FOURLEAF_PORT"), out int p) && p is > 0 and < 65536
            ? p
            : 33000;

        string dbPath = Environment.GetEnvironmentVariable("FOURLEAF_DB") is { Length: > 0 } db
            ? Path.GetFullPath(db)
            : Path.Combine(serverRoot, "4leaf.db");

        string clientDir = Environment.GetEnvironmentVariable("FOURLEAF_CLIENT_DIR") is { Length: > 0 } cd
            ? Path.GetFullPath(cd)
            : Path.GetFullPath(Path.Combine(serverRoot, ".."));

        var ops = (Environment.GetEnvironmentVariable("FOURLEAF_OPERATORS") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 환경 변수에는 줄바꿈을 글자 그대로 \n 으로 쓴다. 클라는 CR LF 로 줄을 나눈다
        string news = Environment.GetEnvironmentVariable("FOURLEAF_NEWS") is { Length: > 0 } n
            ? n.Replace("\\n", "\n").Replace("\r\n", "\n").Replace("\n", "\r\n")
            : DefaultNews;

        return new ServerConfig(bind, port, dbPath, clientDir) { Operators = ops, News = news };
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
