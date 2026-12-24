using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace FourLeafServer;

/// <summary>
/// 마을 한 곳의 날씨 시간표. 실제 하루(한국 시각 0시부터)를 Terms 개로 나눈 것이 게임 속 하루(Term)이고,
/// 게임 속 하루를 Periods 개로 나눈 칸마다 u16 하나가 있다. 순서는 [Term][Period] 이다.
/// u16 은 3비트씩 반디(&gt;&gt;12), 안개(&gt;&gt;9), 구름(&gt;&gt;6), 비(&gt;&gt;3), 눈(&amp;7) 의 양이다: 0 없음, 1 적음, 2 약간, 3 보통, 4 많음.
/// </summary>
internal sealed record TownWeather(int Terms, int Periods, ushort[] Cells)
{
    private const int DaySeconds = 86400;
    internal const int SkySteps = 48; // 클라가 게임 속 하루를 나누는 단계 수
    internal const int MaxAmount = 4;

    /// <summary>운영자가 정하지 않은 마을: 실제 하루가 게임 속 하루이고 늘 맑다.</summary>
    internal static readonly TownWeather Clear = new(1, 24, new ushort[24]);

    /// <summary>
    /// 날씨 창이 만들 수 있는 표인지 본다. 창(4001B630, 4001CF10)은 Term 96 이하, Period 48 이하이고 초 단위로 나누어떨어지는 값만 고르게 한다.
    /// 0 을 되돌려주면 클라가 0 으로 나누어 종료된다(4001A600).
    /// </summary>
    internal static TownWeather? Parse(int terms, int periods, ReadOnlySpan<byte> table)
    {
        if (terms is < 1 or > 96 || periods is < 1 or > SkySteps || DaySeconds % terms != 0
            || DaySeconds / terms % periods != 0 || SkySteps % periods != 0 || table.Length != terms * periods * 2) return null;
        var cells = new ushort[terms * periods];
        for (int i = 0; i < cells.Length; i++)
        {
            ushort cell = BinaryPrimitives.ReadUInt16LittleEndian(table[(i * 2)..]);
            if (cell > 0x7FFF) return null;
            for (int shift = 0; shift <= 12; shift += 3)
                if ((cell >> shift & 7) > MaxAmount) return null;
            cells[i] = cell;
        }
        return new(terms, periods, cells);
    }

    internal byte[] TableBytes()
    {
        var bytes = new byte[Cells.Length * 2];
        for (int i = 0; i < Cells.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), Cells[i]);
        return bytes;
    }

    /// <summary>하루 종일 같은 날씨. 하늘색은 실제 시각을 따른다.</summary>
    internal static TownWeather Always(int cell) => new(1, 24, [.. Enumerable.Repeat((ushort)cell, 24)]);

    /// <summary>그 시각의 하늘 단계(0~47)와 날씨 칸.</summary>
    internal (int Step, ushort Cell) At(DateTime utcNow)
    {
        int second = (int)utcNow.AddHours(9).TimeOfDay.TotalSeconds, termLength = DaySeconds / Terms;
        int inTerm = second % termLength;
        return (inTerm * SkySteps / termLength, Cells[second / termLength * Periods + inTerm / (termLength / Periods)]);
    }
}

/// <summary>
/// 채팅마을 날씨: 운영자의 조회·설정(Ch3 op 0x0A/0x0B, DWeatherDialog)과 마을 지도 전달(Ch11 op9).
/// 날씨 창의 표와 op9 의 u16 은 같은 값이다(4001A6F0 이 만들고 400526E0 이 다섯 효과에 나누어 준다).
/// </summary>
public static partial class Program
{
    internal static TownWeather WeatherOf(WorldState world, string town)
        => world.Weather.GetOrAdd(town, name => world.Repo?.GetTownWeather(name) ?? TownWeather.Clear);

    /// <summary>
    /// 지도 op9: [u8 하루의 Term 수][u8 Term 의 칸 수][u8 지금 칸][u16 날씨].
    /// 클라(400526E0)는 단계 = 지금*48/칸 수(최대 48), 한 단계 길이 = 1800/Term 수 초로 놓고, 지도 틱(40051820)마다
    /// 시간이 차면 단계를 하나 올려(48이면 0) 하늘·지형 색을 바꾼다. 처음 받은 op9 는 바로, 이후는 서서히 바뀐다.
    /// 이것을 받지 못하면 한 단계 길이가 0(생성자 초기값)이라 매 틱 단계가 올라 배경이 반짝인다(실클라 확인).
    /// 표의 Period 수가 적어도 하늘색이 시각에 맞도록 칸 수는 늘 48 로 보낸다.
    /// </summary>
    internal static byte[] BuildTownSkyPacket(TownWeather weather, DateTime utcNow)
    {
        var (step, cell) = weather.At(utcNow);
        return Pw(9).U8(weather.Terms).U8(TownWeather.SkySteps).U8(step).U16(cell).ToArray();
    }

    private static int WeatherKey(TownWeather weather, DateTime utcNow) => weather.Terms << 16 | weather.At(utcNow).Cell;

    private static Task SendTownSkyAsync(ClientSession target, WorldState world, DateTime utcNow)
    {
        var weather = WeatherOf(world, target.CurrentAgent);
        target.ShownWeather = WeatherKey(weather, utcNow);
        return SendPacketAsync(target, 11, BuildTownSkyPacket(weather, utcNow));
    }

    /// <summary>지도를 보고 있는 사람 가운데 화면의 날씨가 지금과 다른 사람에게만 보낸다. 1초마다, 그리고 운영자가 바꾼 직후 부른다.</summary>
    internal static async Task TickWeatherAsync(WorldState world, DateTime utcNow)
    {
        foreach (var s in world.Sessions.Values)
        {
            if (s.ShownWeather < 0 || s.InChatRoom || !IsChatTownAgent(s.CurrentAgent)) continue;
            if (s.ShownWeather != WeatherKey(WeatherOf(world, s.CurrentAgent), utcNow)) await SendTownSkyAsync(s, world, utcNow);
        }
    }

    private static void SetWeather(WorldState world, GameRepository repo, IReadOnlyCollection<string> towns, TownWeather weather)
    {
        repo.SetTownWeather(towns, weather);
        foreach (string town in towns) world.Weather[town] = weather;
    }

    /// <summary>
    /// 채팅마을(지도와 방 안)의 /날씨. 배포된 클라에는 운영자 날씨 창의 그림이 없어 이 명령으로 바꾼다.
    /// "/날씨" 는 누구나 지금 날씨를 보고, "/날씨 비 많음", "/날씨 전체 눈" 은 운영자만 쓴다. 본인에게만 답한다. 이 명령이 아니면 null.
    /// </summary>
    private static async Task<string[]?> WeatherCommandAsync(ClientSession session, string text, WorldState world)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0 || words[0] != "/날씨") return null;
        string town = session.CurrentAgent;
        bool allowed = session.AccountId is { } account && world.Operators.Contains(account);
        string now = $"[날씨] 지금 {WeatherForecast.Describe(WeatherOf(world, town).At(DateTime.UtcNow).Cell)}";
        string[] usage = ["예) /날씨 비 많음, /날씨 전체 눈, /날씨 맑음", "종류: 비 눈 안개 구름 반디", "양: 적음 약간 보통 많음"];
        if (words.Length == 1) return allowed ? [now, .. usage] : [now];
        if (!allowed) return ["[날씨] 운영자만 바꿀 수 있습니다."];

        bool all = words[1] == "전체";
        if (WeatherForecast.ParseWords(words[(all ? 2 : 1)..]) is not { } cell) return ["[날씨] 알 수 없는 날씨입니다.", .. usage];
        string? name = DefaultTownSlots.Keys.FirstOrDefault(t => t.Equals(town, StringComparison.OrdinalIgnoreCase));
        if (world.Repo is not { } repo || name is null && !all) return ["[날씨] 이곳에서는 바꿀 수 없습니다."];
        try { SetWeather(world, repo, all ? DefaultTownSlots.Keys : [name!], TownWeather.Always(cell)); }
        catch (Exception ex)
        {
            Console.WriteLine($"[Weather] {town} 저장 실패: {ex.Message}");
            return ["[날씨] 저장하지 못했습니다."];
        }
        Console.WriteLine($"    -> 날씨 변경 {(all ? "모든 마을" : name)}: {WeatherForecast.Describe(cell)} (운영자 {LogText(session.AccountId!)})");
        await TickWeatherAsync(world, DateTime.UtcNow);
        return [$"[날씨] {(all ? "모든 마을" : "이 마을")}: {WeatherForecast.Describe(cell)}"];
    }

    /// <summary>
    /// 매니저의 setWeather: 시각별 24칸을 모든 마을에 적용한다. 실제 하루가 게임 속 하루가 된다(Term 1).
    /// </summary>
    internal static async Task<AdminResponse> SetAllWeatherAsync(WorldState world, GameRepository repo, List<int>? hours)
    {
        if (hours is not { Count: WeatherForecast.Hours } || hours.Any(h => h is < 0 or > ushort.MaxValue)) return Fail("날씨 값이 올바르지 않습니다.");
        var table = new byte[WeatherForecast.Hours * 2];
        for (int i = 0; i < hours.Count; i++) BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(i * 2), (ushort)hours[i]);
        if (TownWeather.Parse(1, WeatherForecast.Hours, table) is not { } weather) return Fail("날씨 값이 올바르지 않습니다.");
        SetWeather(world, repo, DefaultTownSlots.Keys, weather);
        Console.WriteLine($"[Admin] 모든 마을 날씨 변경 (지금 {WeatherForecast.Describe(weather.At(DateTime.UtcNow).Cell)})");
        await TickWeatherAsync(world, DateTime.UtcNow);
        return Done("모든 마을에 날씨를 적용했습니다.");
    }

    /// <summary>
    /// 0x0A 조회 [마을 이름] → [u8 L][이름][u8 Term 수][u8 Period 수][표], 0x0B 설정 [u8 L][이름][u8 Term 수][u8 Period 수][표] → 코드만.
    /// 창의 '모든 타운' 단추(4001CBE0)는 22곳에 연달아 보내려 하지만, 전송 함수(40026A60)가 앞 요청의 답을 기다리는 동안의
    /// 요청을 버리므로 첫 마을 하나만 온다. 그 첫 마을은 창에서 고른 마을이 아니다. 반대로 마을 하나를 설정할 때(4001D720)는 늘
    /// 고른 마을이 오고, 창은 마을 칸의 글자가 바뀔 때마다 조회(4001CDE0)를 보낸다. 그래서 마지막으로 조회한 마을과 다른 마을의
    /// 설정은 '모든 타운' 이다. 조회한 적이 없으면 한 마을만 바꾼다.
    /// </summary>
    private static async Task HandleWeatherAsync(ClientSession session, byte[] reqPtr, uint op, byte[] p, GameRepository repo, WorldState world)
    {
        if (session.AccountId is not { } account || !world.Operators.Contains(account))
        {
            await SendCh3Async(session, reqPtr, ErrAccessDenied);
            return;
        }
        bool set = op == 0x0B;
        int nameLength = set && p.Length > 8 ? p[8] : p.Length - 8, nameAt = set ? 9 : 8;
        if (nameLength is < 1 or > 32 || p.Length < nameAt + nameLength + (set ? 2 : 0))
        {
            await SendCh3Async(session, reqPtr, ErrInvalidData);
            return;
        }
        string name = ReadCString(p, nameAt, nameLength);
        if (DefaultTownSlots.Keys.FirstOrDefault(t => t.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } town)
        {
            await SendCh3Async(session, reqPtr, ErrNotFound);
            return;
        }
        if (!set)
        {
            session.WeatherTown = town;
            var now = WeatherOf(world, town);
            await SendCh3Async(session, reqPtr, 0, new PacketWriter(Cp949).U8(town.Length).Bytes(Cp949.GetBytes(town))
                .U8(now.Terms).U8(now.Periods).Bytes(now.TableBytes()).ToArray());
            return;
        }

        int at = nameAt + nameLength;
        if (TownWeather.Parse(p[at], p[at + 1], p.AsSpan(at + 2)) is not { } weather)
        {
            await SendCh3Async(session, reqPtr, ErrInvalidData);
            return;
        }
        bool all = session.WeatherTown is { } selected && selected != town;
        try { SetWeather(world, repo, all ? DefaultTownSlots.Keys : [town], weather); }
        catch (Exception ex)
        {
            Console.WriteLine($"[Weather] {town} 저장 실패: {ex.Message}");
            await SendCh3Async(session, reqPtr, ErrProcessing);
            return;
        }
        Console.WriteLine($"    -> 날씨 변경 {(all ? "모든 마을" : town)}: Term {weather.Terms}, Period {weather.Periods} (운영자 {LogText(account)})");
        await SendCh3Async(session, reqPtr, 0);
        await TickWeatherAsync(world, DateTime.UtcNow);
    }
}
