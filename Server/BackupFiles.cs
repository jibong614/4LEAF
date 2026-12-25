using System.Globalization;
using System.Text.RegularExpressions;

namespace FourLeafServer;

/// <summary>백업 파일 하나. Time 은 한국 시각이다.</summary>
public sealed record BackupFile(string Path, DateTime Time, string Tag, long Size)
{
    public string Kind => Tag switch
    {
        BackupFiles.Auto => "자동",
        BackupFiles.Manual => "직접",
        BackupFiles.BeforeRestore => "되돌리기 전",
        _ => Tag,
    };
    public string TimeText => Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    public string SizeText => Size >= 1 << 20 ? $"{Size / 1048576.0:N1} MB" : $"{Math.Max(1, Size / 1024):N0} KB";
    public override string ToString() => $"{TimeText} {Kind}"; // 화면 낭독기가 읽는 이름
}

/// <summary>
/// 백업 폴더와 파일 이름 규칙. 서버와 관리 프로그램이 함께 쓴다(Manager 프로젝트가 이 파일을 링크한다).
/// 이름: 4leaf-20261225-063000-auto.db. 자동 백업만 개수를 넘으면 오래된 것부터 지운다.
/// </summary>
public static partial class BackupFiles
{
    public const string Auto = "auto", Manual = "manual", BeforeRestore = "before-restore";
    public const int DefaultKeep = 14, MaxKeep = 365;
    private const string TimeFormat = "yyyyMMdd-HHmmss";

    [GeneratedRegex(@"-(\d{8}-\d{6})-(auto|manual|before-restore)\.db$")]
    private static partial Regex Tail();

    public static string Folder(string? configured, string dbPath)
        => Path.GetFullPath(string.IsNullOrWhiteSpace(configured) ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dbPath))!, "backups") : configured);

    public static DateTime Kst(DateTimeOffset now) => now.ToOffset(TimeSpan.FromHours(9)).DateTime;

    public static string NewPath(string folder, string dbPath, string tag, DateTimeOffset now)
        => Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(dbPath)}-{Kst(now).ToString(TimeFormat, CultureInfo.InvariantCulture)}-{tag}.db");

    /// <summary>이 DB 의 백업 목록(새것부터). 이름이 규칙과 다른 파일은 우리가 만든 것이 아니므로 넣지 않는다.</summary>
    public static List<BackupFile> List(string folder, string dbPath)
    {
        var found = new List<BackupFile>();
        if (!Directory.Exists(folder)) return found;
        string head = Path.GetFileNameWithoutExtension(dbPath);
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.db"))
        {
            var m = Tail().Match(file.Name);
            if (m.Success && file.Name[..m.Index].Equals(head, StringComparison.OrdinalIgnoreCase)
                && DateTime.TryParseExact(m.Groups[1].Value, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                found.Add(new BackupFile(file.FullName, time, m.Groups[2].Value, file.Length));
        }
        return found.OrderByDescending(b => b.Time).ToList();
    }
}
