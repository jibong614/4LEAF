using System.Globalization;

namespace FourLeafServer;

/// <summary>
/// 서버 로그 파일의 위치와 이름. 서버와 관리 프로그램이 함께 쓴다(Manager 프로젝트가 이 파일을 링크한다).
/// DB 옆 logs 폴더에 한국 날짜로 하루 한 파일: 4leaf-20261225.log
/// </summary>
public static class LogFiles
{
    public const int DefaultKeep = 14, MaxKeep = 365;

    public static string Folder(string dbPath) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dbPath))!, "logs");

    public static string PathOf(string dbPath, DateOnly day)
        => Path.Combine(Folder(dbPath), $"{Path.GetFileNameWithoutExtension(dbPath)}-{day.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.log");

    /// <summary>이 DB 의 로그 파일. 이름이 규칙과 다른 파일은 우리가 만든 것이 아니므로 넣지 않는다.</summary>
    public static List<(string Path, DateOnly Day)> List(string dbPath)
    {
        var found = new List<(string, DateOnly)>();
        string folder = Folder(dbPath), head = Path.GetFileNameWithoutExtension(dbPath) + "-";
        if (!Directory.Exists(folder)) return found;
        foreach (string file in Directory.EnumerateFiles(folder, "*.log"))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (name.StartsWith(head, StringComparison.OrdinalIgnoreCase)
                && DateOnly.TryParseExact(name[head.Length..], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                found.Add((file, day));
        }
        return found;
    }

    public static DateTimeOffset Kst(DateTimeOffset time) => time.ToOffset(TimeSpan.FromHours(9));
    public static DateOnly DayOf(DateTimeOffset time) => DateOnly.FromDateTime(Kst(time).DateTime);

    /// <summary>패킷 내용 줄. 귓속말 같은 내용의 바이트가 들어 있을 수 있어 파일에는 남기지 않는다.</summary>
    public static bool IsPacketLine(string text) => text.StartsWith("  C->S", StringComparison.Ordinal) || text.StartsWith("  S->C", StringComparison.Ordinal);
}
