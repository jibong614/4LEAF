using System.Text.Json;

namespace FourLeafServer;

/// <summary>
/// 서울 날씨 예보(Open-Meteo)를 마을 날씨 값으로 바꾼다. 내려받기는 매니저가 하고 서버는 결과만 받는다.
/// 매니저도 이 파일을 함께 빌드하므로 서버의 다른 자료형을 쓰지 않는다.
/// </summary>
public static class WeatherForecast
{
    /// <summary>서울 좌표만 보낸다. 시각은 한국 시각, 오늘과 내일 48시간.</summary>
    public const string Url = "https://api.open-meteo.com/v1/forecast?latitude=37.57&longitude=126.98&hourly=weather_code,cloud_cover&timezone=Asia%2FSeoul&forecast_days=2";
    public const int Hours = 24;
    private static readonly int[] ApplyHours = [6, 18];

    /// <summary>한국 시각. PC 의 시간대와 상관없다.</summary>
    public static DateTime Kst(DateTime utc) => utc.AddHours(9);

    /// <summary>가장 최근에 지난 적용 시각(6시 또는 18시). 마지막 적용이 이보다 앞이면 새로 받을 때다.</summary>
    public static DateTime LastSlot(DateTime kst)
        => ApplyHours.Select(h => kst.Date.AddHours(h)).Where(t => t <= kst).DefaultIfEmpty(kst.Date.AddDays(-1).AddHours(ApplyHours[^1])).Max();

    /// <summary>
    /// 지금부터 24시간의 예보를 시각별 칸(0시~23시)에 넣는다. 이미 지난 시각의 칸에는 내일 예보가 들어간다.
    /// 한 시간이라도 비어 있으면 <see cref="InvalidDataException"/>.
    /// </summary>
    public static List<int> Read(string json, DateTime kst)
    {
        var cells = new int?[Hours];
        var from = kst.Date.AddHours(kst.Hour);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var hourly = doc.RootElement.GetProperty("hourly");
            var times = hourly.GetProperty("time");
            var codes = hourly.GetProperty("weather_code");
            var clouds = hourly.GetProperty("cloud_cover");
            for (int i = 0; i < times.GetArrayLength(); i++)
            {
                var time = DateTime.ParseExact(times[i].GetString()!, "yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                if (time < from || time >= from.AddHours(Hours) || codes[i].ValueKind == JsonValueKind.Null) continue;
                cells[time.Hour] = Cell((int)codes[i].GetDouble(), clouds[i].ValueKind == JsonValueKind.Null ? 0 : clouds[i].GetDouble());
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException or ArgumentNullException)
        {
            throw new InvalidDataException("예보 자료의 모양이 예상과 다릅니다.", ex);
        }
        if (cells.Any(c => c is null)) throw new InvalidDataException("예보 자료에 빠진 시각이 있습니다.");
        return cells.Select(c => c!.Value).ToList();
    }

    /// <summary>WMO 날씨 번호와 구름양(%)을 마을 날씨 u16 으로 바꾼다. 반디는 실제 날씨에 없으므로 늘 0.</summary>
    internal static int Cell(int code, double cloudPercent)
    {
        int cloud = cloudPercent switch { < 20 => 0, < 40 => 1, < 60 => 2, < 85 => 3, _ => 4 };
        int fog = code is 45 or 48 ? 3 : 0;
        int rain = code switch
        {
            51 or 53 or 56 => 1,
            55 or 57 or 61 or 66 or 80 => 2,
            63 or 81 or 95 or 96 => 3,
            65 or 67 or 82 or 99 => 4,
            _ => 0,
        };
        int snow = code switch { 77 => 1, 71 or 85 => 2, 73 => 3, 75 or 86 => 4, _ => 0 };
        return fog << 9 | cloud << 6 | rain << 3 | snow;
    }

    private static readonly string[] Amounts = ["없음", "적음", "약간", "보통", "많음"];
    private static readonly (string Name, int Shift)[] Effects = [("눈", 0), ("비", 3), ("안개", 9), ("구름", 6), ("반디", 12)];

    /// <summary>칸 하나를 말로: "구름 약간, 비 보통". 모두 0 이면 "맑음".</summary>
    public static string Describe(int cell)
    {
        var parts = Effects.Select(e => (e.Name, Amount: Math.Min(cell >> e.Shift & 7, 4))).Where(e => e.Amount > 0)
            .Select(e => $"{e.Name} {Amounts[e.Amount]}").ToList();
        return parts.Count == 0 ? "맑음" : string.Join(", ", parts);
    }

    /// <summary>말을 칸 하나로: "비 많음 안개", "맑음". 양을 안 적으면 보통. 모르는 말이 있으면 null.</summary>
    internal static int? ParseWords(IReadOnlyList<string> words)
    {
        if (words is ["맑음"]) return 0;
        int cell = 0;
        for (int i = 0; i < words.Count; i++)
        {
            int effect = Array.FindIndex(Effects, e => e.Name == words[i]);
            if (effect < 0) return null;
            int amount = i + 1 < words.Count ? Array.IndexOf(Amounts, words[i + 1]) : -1;
            if (amount >= 0) i++; else amount = 3;
            cell = cell & ~(7 << Effects[effect].Shift) | amount << Effects[effect].Shift;
        }
        return words.Count == 0 ? null : cell;
    }
}
