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
/// </summary>
public sealed record ServerConfig(IPAddress BindAddress, int Port, string DbPath, string ClientDir)
{
    public HashSet<string> Operators { get; init; } = new(StringComparer.OrdinalIgnoreCase);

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

        return new ServerConfig(bind, port, dbPath, clientDir) { Operators = ops };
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
