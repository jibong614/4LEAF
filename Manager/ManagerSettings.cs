using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using FourLeafServer;

namespace FourLeafManager;

/// <summary>화면의 모양. 배치와 기능은 모두 같다.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Theme>))]
internal enum Theme
{
    /// <summary>이전 설정 파일을 읽기 위해 남긴 값. 현재 화면에서는 어두운 모드로 전환한다.</summary>
    FourLeaf,
    /// <summary>그림 없이 개발 도구처럼 수수한 모양(어둡게·밝게).</summary>
    SimpleDark,
    SimpleLight,
}

/// <summary>관리 프로그램 자체의 설정. 서버 설정(server-settings.json)과 따로 사용자 폴더에 둔다.</summary>
internal sealed class ManagerSettings
{
    /// <summary>관리 프로그램을 켜면 서버도 켠다.</summary>
    public bool AutoStartServer { get; set; }
    /// <summary>서버가 갑자기 꺼지면 다시 켠다.</summary>
    public bool RecoverServer { get; set; } = true;
    /// <summary>새 신고가 들어오면 Windows 알림으로 알린다.</summary>
    public bool NotifyReports { get; set; } = true;
    /// <summary>휴대폰 알림을 받을 주소. 이 Windows 사용자만 풀 수 있게 잠가 둔다(PhoneAlert).</summary>
    public string? PhoneAddress { get; set; }
    /// <summary>새 신고를 휴대폰으로 알린다.</summary>
    public bool PhoneReports { get; set; }
    /// <summary>서버가 갑자기 꺼진 것을 휴대폰으로 알린다.</summary>
    public bool PhoneCrashes { get; set; }
    /// <summary>X 를 누르면 false = 작업 표시줄로 최소화, true = 작업 표시줄에서도 숨기고 알림 영역 아이콘만 남긴다.</summary>
    public bool CloseToTray { get; set; }
    public Theme Theme { get; set; } = Theme.SimpleDark;
    /// <summary>X 를 눌러도 꺼지지 않는다는 안내를 이미 보여 줬다.</summary>
    public bool CloseHintShown { get; set; }

    /// <summary>서울 날씨를 하루 두 번(6시, 18시) 받아 모든 채팅마을에 적용한다.</summary>
    public bool SeoulWeather { get; set; } = true;
    /// <summary>서울 날씨를 마지막으로 적용한 시각(UTC).</summary>
    public DateTime? SeoulWeatherAt { get; set; }

    private static string FilePath => Path.Combine(
        Environment.GetEnvironmentVariable("FOURLEAF_MANAGER_DATA") is { Length: > 0 } d ? d
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "4LEAF-Manager"),
        "manager-settings.json");

    public static ManagerSettings Load()
    {
        try
        {
            var settings = JsonSerializer.Deserialize<ManagerSettings>(File.ReadAllText(FilePath), AdminJson.Options) ?? new();
            if (settings.Theme != Theme.SimpleLight) settings.Theme = Theme.SimpleDark;
            return settings;
        }
        catch { return new(); } // 없거나 깨졌으면 기본값
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, AdminJson.Options));
    }
}
