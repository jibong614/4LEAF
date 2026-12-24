using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Data;

namespace FourLeafManager.Skin;

/// <summary>채팅 마을. 이름은 게임의 마을 간판(ChatTown.pak 의 SnowBtn·PlainBtn·SeaBtn)에 적힌 그대로다.</summary>
internal sealed record Town(string Code, string Name, string Sheet, int Row);

public sealed class PlaceConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c) => Towns.Rename(value as string ?? "");
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

internal static partial class Towns
{
    public static readonly Town[] All =
    [
        .. Make("CT_Snow", "SnowBtn", "실버 호라이즌", "화이트 크리스탈", "퓨어 시린", "윈트리 아이스", "스노우 풀"),
        .. Make("CT_Plain", "PlainBtn", "샤이닝 브리즈", "스위트 쟈스민", "그린 에메랄드", "매쉬 메리골드", "엘핀 포레스트", "블랜드 제피르"),
        .. Make("CT_Sea", "SeaBtn", "블루 사파이어", "헤이즐리 웨이브", "아쿠아 코럴", "블래싱 마린", "미스틱 머메이드"),
    ];

    private static IEnumerable<Town> Make(string code, string sheet, params string[] names)
        => names.Select((n, i) => new Town($"{code}{i + 1:00}", n, sheet, i));

    [GeneratedRegex(@"마을 (CT_\w+)")]
    private static partial Regex TownCode();

    /// <summary>서버가 보낸 "마을 CT_Snow01" 을 "실버 호라이즌" 으로 바꾼다.</summary>
    public static string Rename(string place)
        => TownCode().Replace(place, m => All.FirstOrDefault(t => t.Code.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase))?.Name ?? m.Value);

    /// <summary>월드맵 이름표 순서: 0 켈티카의 거리, 1 레코르다블(기사단), 2 북 하이아칸, 3 남 하이아칸, 4 주사위의 잔영, 5 아노마라드 상공. 로그인 중이면 -1.</summary>
    public static int RegionOf(string place)
    {
        string p = place.Split(" · ")[0];
        if (p is "로그인 창" or "아바타 선택" or "알 수 없음") return -1;
        if (p == "상공") return 5;
        if (p == "기사단 지역" || p.Contains("KT_")) return 1;
        if (p is "북 하이아칸" or "채팅 지역" || p.Contains("CT_Snow") || p.Contains("CT_Plain01") || p.Contains("CT_Plain02") || p.Contains("CT_Plain03")) return 2;
        if (p == "남 하이아칸" || p.Contains("CT_Sea") || p.Contains("CT_Plain")) return 3;
        if (p.StartsWith("주사위의 잔영", StringComparison.Ordinal)) return 4;
        return 0; // 거리의 건물·홀·학원·가게
    }
}
