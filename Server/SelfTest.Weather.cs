using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

/// <summary>마을 날씨 시험: 시간표 계산, 운영자 조회·설정(Ch3 op 0x0A/0x0B), 지도 전달(Ch11 op9), 재시작 뒤 유지.</summary>
public static partial class SelfTest
{
    private static byte[] WeatherTable(int count, Func<int, ushort> cell)
    {
        var table = new byte[count * 2];
        for (int i = 0; i < count; i++) BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(i * 2), cell(i));
        return table;
    }

    private static void TestWeatherTable()
    {
        // 실제 하루 = 게임 속 이틀, 게임 속 하루 = 4칸 → 한 칸 3시간
        var w = TownWeather.Parse(2, 4, WeatherTable(8, i => (ushort)(i % 5)))!;
        static DateTime Kst(int h, int m = 0, int s = 0) => new DateTime(2026, 12, 25, h, m, s, DateTimeKind.Utc).AddHours(-9);
        Assert(w.At(Kst(0)) == (0, 0) && w.At(Kst(2, 59, 59)) == (11, 0) && w.At(Kst(3)) == (12, 1) && w.At(Kst(11, 59, 59)) == (47, 3), "first term");
        Assert(w.At(Kst(12)) == (0, 4) && w.At(Kst(23, 59, 59)) == (47, 2), "second term starts a new sky day");
        Assert(TownWeather.Clear.At(Kst(19, 46)) == (39, 0), "default keeps the real half-hour sky");
        Assert(Program.BuildTownSkyPacket(w, Kst(3)).SequenceEqual(new byte[] { 9, 0, 0, 0, 2, 48, 12, 1, 0 }), "op9 [terms][48][step][weather]");
        // 창에서 고를 수 있는 가장 큰 표들
        foreach (var (t, p) in new[] { (72, 48), (96, 12), (48, 24), (30, 48), (1, 48) })
        {
            var big = TownWeather.Parse(t, p, WeatherTable(t * p, _ => 0x4924))!;
            for (int s = 0; s < 86400; s += 299) Assert(big.At(Kst(0).AddSeconds(s)) is { Step: >= 0 and < 48, Cell: 0x4924 }, "every second has a cell");
        }
        foreach (var (t, p, n) in new[] { (0, 4, 0), (4, 0, 0), (1, 4, 3), (1, 4, 5), (7, 4, 28), (1, 5, 5), (96, 48, 4608), (100, 4, 400), (1, 96, 96) })
            Assert(TownWeather.Parse(t, p, WeatherTable(n, _ => 0)) is null, $"refused table {t}x{p}/{n}");
        foreach (ushort bad in new ushort[] { 5, 5 << 3, 5 << 6, 5 << 9, 5 << 12, 0x8000 })
            Assert(TownWeather.Parse(1, 4, WeatherTable(4, i => i == 3 ? bad : (ushort)0)) is null, $"refused cell {bad:X4}");
    }

    private static void TestForecast()
    {
        static string Json(Func<int, string> code, Func<int, string> cloud, int hours = 48) => "{\"hourly\":{\"time\":["
            + string.Join(",", Enumerable.Range(0, hours).Select(i => $"\"{new DateTime(2026, 12, 25).AddHours(i):yyyy-MM-dd'T'HH:mm}\"")) + "],\"weather_code\":["
            + string.Join(",", Enumerable.Range(0, hours).Select(code)) + "],\"cloud_cover\":[" + string.Join(",", Enumerable.Range(0, hours).Select(cloud)) + "]}}";
        var now = new DateTime(2026, 12, 25, 18, 5, 0);
        // 오늘 비, 내일 눈: 18시에 받으면 18~23시는 오늘 비, 0~17시는 내일 눈
        var cells = WeatherForecast.Read(Json(i => i < 24 ? "63" : "73", _ => "90"), now);
        Assert(cells.Count == 24 && cells.Skip(18).All(c => c == (4 << 6 | 3 << 3)) && cells.Take(18).All(c => c == (4 << 6 | 3)), "next 24 hours by clock hour");
        Assert(WeatherForecast.Read(Json(_ => "0", _ => "0"), now).All(c => c == 0) && WeatherForecast.Read(Json(i => i < 18 ? "null" : "0", _ => "null"), now).All(c => c == 0), "clear sky, past gaps ignored");
        foreach (string bad in new[] { "", "[]", "{}", "{\"error\":true}", "{\"hourly\":{\"time\":[1],\"weather_code\":[1],\"cloud_cover\":[1]}}",
                     Json(_ => "0", _ => "0", 30), Json(i => i == 30 ? "null" : "0", _ => "0"), Json(_ => "\"x\"", _ => "0") })
        {
            bool refused = false;
            try { WeatherForecast.Read(bad, now); } catch (InvalidDataException) { refused = true; }
            Assert(refused, "broken forecast is refused");
        }
        for (int code = 0; code < 100; code++)
            Assert(TownWeather.Parse(1, 1, WeatherTable(1, _ => (ushort)WeatherForecast.Cell(code, code))) is not null, $"WMO {code} fits the town table");
        Assert(WeatherForecast.Describe(0) == "맑음" && WeatherForecast.Describe(WeatherForecast.Cell(75, 50)) == "눈 많음, 구름 약간", "weather text");
        Assert(WeatherForecast.LastSlot(now) == now.Date.AddHours(18) && WeatherForecast.LastSlot(now.Date.AddHours(6)) == now.Date.AddHours(6)
               && WeatherForecast.LastSlot(now.Date.AddHours(17.9)) == now.Date.AddHours(6) && WeatherForecast.LastSlot(now.Date.AddHours(5)) == now.Date.AddHours(-6), "twice a day");
    }

    private static async Task RunWeatherTestAsync(Encoding cp949)
    {
        TestWeatherTable();
        TestForecast();
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_weather_{Guid.NewGuid():N}.db");
        const string Town = "CT_Snow01", TownPath = "/WorldMap/ChatRegion/CT_Snow01";
        const ushort Snow = 4 | 2 << 6, Mixed = 1 << 12 | 2 << 9 | 3 << 6 | 4 << 3; // 눈 많음·구름 약간 / 반디·안개·구름·비
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string id in new[] { "boss", "guest", "other" })
            {
                repo.CreateAccount(id, "pw", "", Gender.Male, "", "");
                repo.CreateAvatar(id, 1, id + "Av");
            }
            var world = new WorldState { Repo = repo, Operators = new(StringComparer.OrdinalIgnoreCase) { "boss" } };
            async Task<(TcpClient, NetworkStream)> Enter(string id, byte flag)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                var (_, p) = await RecvFrameAsync(s);
                Assert(U32At(p, 4) == 0 && (p[8 + 0x1C] & 2) == flag, $"weather button only for operators ({id})");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"avatar {id}");
                return (c, s);
            }
            byte[] Query(string town) => [7, 0, 0, 0, 0x0A, 0, 0, 0, .. cp949.GetBytes(town + "\0")]; // 클라는 NUL 까지 보낸다
            byte[] Set(string town, int t, int p, byte[] table) => [8, 0, 0, 0, 0x0B, 0, 0, 0, (byte)town.Length, .. cp949.GetBytes(town), (byte)t, (byte)p, .. table];
            async Task<byte[]> Until(NetworkStream s, ushort channel, uint op, int at = 0)
            {
                while (true) { var (c, d) = await RecvFrameAsync(s); if (c == channel && d.Length >= at + 4 && U32At(d, at) == op) return d; }
            }
            async Task<uint> Code(NetworkStream s, byte[] request)
            {
                await SendFrameAsync(s, 3, request);
                var d = await Until(s, 3, U32At(request, 0));
                Assert(U32At(d, 4) == 0 || d.Length == 8, "error reply carries no data");
                return U32At(d, 4);
            }
            // 다음 지도 채팅보다 먼저 op9 가 오면 실패. 날씨를 다시 보내지 않는 경우를 확인한다
            async Task NoSky(NetworkStream s, string text)
            {
                await SendFrameAsync(s, 11, [4, 0, 0, 0, .. cp949.GetBytes(text + "\0")]);
                while (true)
                {
                    var (c, d) = await RecvFrameAsync(s);
                    Assert(!(c == 11 && U32At(d, 0) == 9), $"no weather packet expected ({text})");
                    if (c == 11 && U32At(d, 0) == 8 && ReadCString(d, 8, d.Length - 8, cp949) == text) return;
                }
            }

            var (c1, boss) = await Enter("boss", 2);
            var (c2, guest) = await Enter("guest", 0);
            var (c3, other) = await Enter("other", 0);
            using var _1 = c1; using var _2 = c2; using var _3 = c3;

            // 권한과 잘못된 요청
            byte[] snow = WeatherTable(2 * 48, _ => Snow);
            Assert(await Code(guest, Query(Town)) == 0x1E && await Code(guest, Set(Town, 2, 48, snow)) == 0x1E, "not an operator");
            Assert(await Code(boss, Query("CT_None")) == 0x15 && await Code(boss, Set("D1_Plain", 2, 48, snow)) == 0x15 && await Code(boss, Query("%s%n")) == 0x15, "unknown town");
            byte[] longName = [8, 0, 0, 0, 0x0B, 0, 0, 0, 200, .. new byte[20]];
            foreach (var bad in new[] { [8, 0, 0, 0, 0x0B, 0, 0, 0], [8, 0, 0, 0, 0x0B, 0, 0, 0, 0], longName, [8, 0, 0, 0, 0x0A, 0, 0, 0],
                         Set(Town, 0, 48, []), Set(Town, 2, 0, []), Set(Town, 2, 48, snow[1..]), Set(Town, 2, 48, [.. snow, 0, 0]), Set(Town, 1, 4, WeatherTable(4, _ => 5)) })
                Assert(await Code(boss, bad) == 0x0D, "malformed weather request");
            Assert(repo.GetTownWeather(Town) is null, "refused requests store nothing");

            // 정하지 않은 마을은 맑음: Term 1, Period 24
            await SendFrameAsync(boss, 3, Query("ct_snow01"));
            var p = await Until(boss, 3, 7);
            Assert(U32At(p, 4) == 0 && p[8] == Town.Length && ReadCString(p, 9, Town.Length, cp949) == Town && p[18] == 1 && p[19] == 24
                   && p.Length == 20 + 48 && p.Skip(20).All(b => b == 0), "default weather [L][name][1][24][48 zero bytes]");

            // 두 사람이 같은 지도를 보고, 한 사람은 다른 마을에 있다
            await EnterTownMapAsync(boss, cp949, TownPath, Town);
            await EnterTownMapAsync(guest, cp949, TownPath, Town);
            await EnterTownMapAsync(other, cp949, "/WorldMap/KnightsRegion/KT_Sea01", "KT_Sea01");
            Assert(await Code(boss, Set(Town, 2, 48, snow)) == 0, "operator sets weather");
            foreach (var s in new[] { boss, guest })
            {
                p = await Until(s, 11, 9);
                Assert(p.Length == 9 && p[4] == 2 && p[5] == 48 && p[6] < 48 && U16At(p, 7) == Snow, "everyone on the map sees it at once");
            }
            await NoSky(other, "other town");
            Assert(await Code(boss, Set(Town, 2, 48, snow)) == 0, "same weather again");
            await NoSky(guest, "unchanged");
            await SendFrameAsync(boss, 3, Query(Town));
            p = await Until(boss, 3, 7);
            Assert(p[18] == 2 && p[19] == 48 && p.AsSpan(20).SequenceEqual(snow), "query returns what was set");

            // 시간이 지나 다음 칸으로 넘어가면 바뀐 날씨만 보낸다
            Assert(await Code(boss, Set(Town, 1, 4, WeatherTable(4, i => i == 2 ? Mixed : Snow))) == 0, "weather by time");
            var midnight = new DateTime(2026, 12, 24, 15, 0, 0, DateTimeKind.Utc); // 한국 시각 0시
            await Program.TickWeatherAsync(world, midnight.AddHours(1));
            await NoSkyAfterDrain(guest, "settle");
            await Program.TickWeatherAsync(world, midnight.AddHours(7));
            await NoSky(guest, "same cell value");
            await Program.TickWeatherAsync(world, midnight.AddHours(12));
            p = await Until(guest, 11, 9);
            Assert(p[4] == 1 && p[6] == 24 && U16At(p, 7) == Mixed, "next period brings fireflies, fog, clouds and rain");
            await Program.TickWeatherAsync(world, midnight.AddHours(13));
            await NoSky(guest, "sent once");

            // 채팅방 안에서는 보내지 않고, 지도로 돌아오면 다시 받는다
            await SendFrameAsync(guest, 11, [0, 0, 0, 0, 99, 0]);
            await SwitchToRoomAsync(guest);
            Assert(await Code(boss, Set(Town, 1, 4, WeatherTable(4, _ => Mixed))) == 0, "change while guest is in a room");
            Assert(world.Sessions.Values.Single(x => x.AccountId == "guest").ShownWeather == -1, "room has no weather");
            await SendFrameAsync(guest, 11, [0, 0, 0, 0]);
            await Until(guest, 10, 4);
            await SendFrameAsync(guest, 0, [1, 0, 11, 0]);
            p = await Until(guest, 11, 9);
            Assert(U16At(p, 7) == Mixed, "map shows current weather again");

            // 창에서 CT_Snow01 을 고른 채 '모든 타운' 을 누르면 다른 마을 하나만 온다 → 모든 마을에 적용
            Assert(await Code(boss, Set("CT_Snow02", 2, 48, snow)) == 0, "all towns button");
            p = await Until(other, 11, 9);
            Assert(U16At(p, 7) == Snow, "a map in another region changes too");
            Assert(new[] { Town, "CT_Snow02", "CT_Plain01", "KT_Snow01" }.All(t => repo.GetTownWeather(t) is { Terms: 2, Periods: 48 } w && w.Cells.All(c => c == Snow))
                   && Convert.ToInt32(db.Query("SELECT COUNT(*) AS n FROM town_weather;")[0]["n"]) == 22, "all 22 towns stored");
            // 다른 마을을 고르면(조회) 그 마을만 바뀐다
            Assert(await Code(boss, Query("CT_Snow02")) == 0 && await Code(boss, Set("CT_Snow02", 1, 4, WeatherTable(4, _ => 0))) == 0, "one town after selecting it");
            Assert(repo.GetTownWeather("CT_Snow02")!.Terms == 1 && repo.GetTownWeather(Town)!.Terms == 2 && repo.GetTownWeather("CT_Plain01")!.Terms == 2, "others are untouched");
            // 조회한 적이 없는 접속은 한 마을만 바꾼다
            world.Sessions.Values.Single(x => x.AccountId == "boss").WeatherTown = null;
            Assert(await Code(boss, Set("CT_Plain01", 1, 4, WeatherTable(4, _ => 0))) == 0 && repo.GetTownWeather(Town)!.Terms == 2, "no selection means one town");

            // 매니저가 보낸 서울 날씨
            var config = ServerConfig.From(new());
            async Task<bool> Manager(List<int>? hours) => (await Program.HandleAdminAsync(new("setWeather") { WeatherHours = hours }, config, repo, world)).Ok;
            Assert(!await Manager(null) && !await Manager([1, 2]) && !await Manager([.. Enumerable.Repeat(5, 24)]) && !await Manager([.. Enumerable.Repeat(-1, 24)])
                   && !await Manager([.. Enumerable.Repeat(0x10000, 24)]) && repo.GetTownWeather(Town)!.Terms == 2, "bad manager weather is refused");
            Assert(await Manager([.. Enumerable.Repeat((int)Mixed, 24)]), "manager weather");
            p = await Until(other, 11, 9);
            Assert(p[4] == 1 && U16At(p, 7) == Mixed && repo.GetTownWeather("KT_Sea03") is { Terms: 1, Periods: 24 }, "manager weather reaches every town");
            Assert(await Code(boss, Query(Town)) == 0 && await Code(boss, Set(Town, 1, 4, WeatherTable(4, _ => Mixed))) == 0, "back to one table");

            // 운영자에서 빠지면 접속 중이어도 바로 막힌다
            world.Operators = new(StringComparer.OrdinalIgnoreCase);
            Assert(await Code(boss, Query(Town)) == 0x1E, "revoked operator");

            // 재시작: DB 를 다시 열어도 남고, 망가진 표는 맑음으로 본다
            db.Dispose();
            db = new SqliteDb(path);
            var again = new WorldState { Repo = new GameRepository(db, path + ".key") };
            var kept = Program.WeatherOf(again, "ct_snow01");
            Assert(kept.Terms == 1 && kept.Periods == 4 && kept.Cells.All(c => c == Mixed) && Program.WeatherOf(again, "CT_Sea01") is { Terms: 1, Periods: 24 }, "weather survives a restart");
            db.Execute("UPDATE town_weather SET periods = 0;");
            Assert(Program.WeatherOf(new WorldState { Repo = again.Repo }, Town) == TownWeather.Clear, "broken row is ignored");

            // 앞선 설정으로 이미 와 있을 수 있는 op9 를 비운다
            async Task NoSkyAfterDrain(NetworkStream s, string text)
            {
                await SendFrameAsync(s, 11, [4, 0, 0, 0, .. cp949.GetBytes(text + "\0")]);
                while (ReadCString(await Until(s, 11, 8), 8, 40, cp949) != text) { }
            }
        }
        finally
        {
            listener.Stop();
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 27. Town weather: schedule, operator query/set (Ch3 op 0x0A/0x0B), map delivery (Ch11 op9), restart");
    }
}
