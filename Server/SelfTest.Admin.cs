using System.Buffers.Binary;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace FourLeafServer;

public static partial class SelfTest
{
    /// <summary>관리 명령(Admin.cs): 상태 조회, 공지, 방·아바타·계정 관리, 설정 적용, 로컬 파이프, 민감한 패킷 가리기.</summary>
    private static async Task RunAdminTestsAsync(NetworkStream s, Encoding cp949, GameRepository repo, WorldState world)
    {
        var config = new ServerConfig(IPAddress.Loopback, 33000, "test.db", ".");
        Task<AdminResponse> Do(AdminRequest r) => Program.HandleAdminAsync(r, config, repo, world);
        var me = world.Sessions.Values.Single(x => x.AccountId == "newuser");

        // 상태
        repo.CreateAccount("admtest", "s3cretPw!", "관리시험", Gender.Female, "힌트질문", "힌트답");
        var av = repo.CreateAvatar("admtest", 1, "관리아바타");
        var town = world.GetTownRooms("CT_Snow02")[0];
        var snap = (await Do(new("snapshot"))).Snapshot!;
        Assert(snap.Port == 33000 && snap.Sessions.Any(x => x.Sid == me.SessionId && x.Account == "newuser" && x.Avatar == me.Avatar!.Name && x.Place.Length > 0), "admin snapshot: session");
        Assert(snap.ChatRooms.Any(r => r.Town == "CT_Snow02" && r.RoomId == town.RoomId && r.Permanent && r.Count == 0), "admin snapshot: chat room");
        Assert(snap.Halls.Count == 4 && snap.AccountCount == repo.CountAccounts() && snap.AvatarCount == repo.CountAvatars(), "admin snapshot: halls, counts");

        // 공지 → Ch1 푸시 3 [u8 L][제목][NUL][본문 NUL]
        var notice = Do(new("notice") { Title = "점검", Text = "10분 뒤 점검합니다" });
        var (ch, p) = await RecvFrameAsync(s);
        Assert((await notice).Ok && ch == 1 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4)) == 3 && p[8] == 4
               && cp949.GetString(p, 9, 4) == "점검" && p[13] == 0 && cp949.GetString(p, 14, p.Length - 15) == "10분 뒤 점검합니다", "admin notice push");
        Assert(!(await Do(new("notice") { Text = " " })).Ok && !(await Do(new("notice") { Sid = 999999, Text = "x" })).Ok, "admin notice refusals");

        // 방
        town.Password = "pw"; town.Flags |= 2;
        Assert((await Do(new("clearRoomPassword") { Town = "CT_Snow02", RoomId = town.RoomId })).Ok && town.Password == "" && (town.Flags & 2) == 0, "admin clears room password");
        Assert((await Do(new("renameRoom") { Town = "CT_Snow02", RoomId = town.RoomId, Title = "새 제목" })).Ok && town.Title == "새 제목", "admin renames room");
        Assert(!(await Do(new("renameRoom") { Town = "CT_Nowhere", RoomId = 1, Title = "x" })).Ok && !world.TownRooms.ContainsKey("CT_Nowhere"), "admin: unknown town");

        // 아바타·계정
        Assert((await Do(new("setAvatar") { AvatarId = av.Id, Gp = 123456, Fp = 777, Level = 42 })).Ok, "admin setAvatar");
        var now = repo.GetAvatars("admtest")[0];
        Assert(now is { Gp: 123456, Fp: 777, Level: 42 }, "admin setAvatar stored");
        uint myGp = me.Avatar!.Gp;
        Assert((await Do(new("setAvatar") { AvatarId = me.Avatar.Id, Gp = myGp + 5 })).Ok && me.Avatar.Gp == myGp + 5, "admin setAvatar updates online session");
        var gpPush = await ExpectAsync(s, 1, 0, "admin GP increase");
        Assert(gpPush.Length == 16 && U32At(gpPush, 4) == 6 && U32At(gpPush, 8) == 1 && U32At(gpPush, 12) == 5,
            "online avatar receives GP delta only");
        Assert((await Do(new("setAvatar") { AvatarId = me.Avatar.Id, Gp = myGp })).Ok, "admin setAvatar restore");
        // 알림을 보낼 소켓이 이미 닫혔어도 저장은 성공으로 답한다
        var closed = new MemoryStream();
        closed.Dispose();
        var gone = new ClientSession { SessionId = 900001, Stream = closed, AccountId = "admtest", Avatar = now };
        world.Sessions[gone.SessionId] = gone;
        var saved = await Do(new("setAvatar") { AvatarId = av.Id, Gp = 123460 });
        world.Sessions.TryRemove(gone.SessionId, out _);
        Assert(saved.Ok && repo.GetAvatars("admtest")[0].Gp == 123460, "admin setAvatar succeeds even if the GP push fails");
        Assert((await Do(new("setAvatar") { AvatarId = av.Id, Gp = 123456 })).Ok, "admin setAvatar restore fixture");
        Assert(!(await Do(new("setAvatar") { AvatarId = av.Id, Fp = 70000 })).Ok && !(await Do(new("setAvatar") { AvatarId = -1, Gp = 1 })).Ok, "admin setAvatar refusals");
        Assert((await Do(new("setPassword") { Account = "admtest", Password = "n3wPw" })).Ok && repo.VerifyPassword("admtest", "n3wPw") && !repo.VerifyPassword("admtest", "s3cretPw!"), "admin setPassword");
        Assert(!(await Do(new("setPassword") { Account = "admtest", Password = "한글" })).Ok && !(await Do(new("setPassword") { Account = "admtest", Password = new string('a', 16) })).Ok, "admin setPassword refusals");

        var list = await Do(new("accounts"));
        string json = JsonSerializer.Serialize(list, AdminJson.Options);
        Assert(list.Accounts!.Single(a => a.Id == "newuser").Online && !list.Accounts!.Single(a => a.Id == "admtest").Online, "admin accounts online flag");
        Assert(json.Contains("관리아바타") && !json.Contains("n3wPw") && !json.Contains("힌트답"), "admin accounts: no password or hint");

        // 신고·채팅 감시와 이용 기록: 보너스의 출처 구분, 감시 단어 설정, 최근 접속량.
        var secondAvatar = repo.CreateAvatar("admtest", 1, "감시시험");
        Assert(repo.AdjustPoints(av.Id, 800, 0, "Monitoring test").Ok &&
            repo.AdjustPoints(secondAvatar.Id, -200, 0, "Monitoring test").Ok, "monitor: fixture activity");
        var monitorSettings = new ServerSettings { ModerationTerms = ["  테스트감시 ", "테스트감시", "가"] };
        Assert((await Do(new("applySettings") { Settings = monitorSettings })).Ok, "monitor: apply configured chat terms");
        world.Monitoring.PublicChat(me, "정상 공개 채팅");
        world.Monitoring.PublicChat(me, "테스트감시 단어 확인");
        world.Monitoring.GameSignal(me, "검증 거부", "운영 화면 테스트");
        long second = Environment.TickCount64 / 1000;
        me.Traffic.Add(second, 1024 * 20);
        var monitor = (await Do(new("monitor") { MinimumGpIncrease = 600, GpActivityOnly = true, TrafficRateThreshold = 1 })).Monitoring!;
        var increase = monitor.Gp!.Single(row => row.Account == "admtest");
        Assert(increase.GameplayGp == 600 && increase.NetGp == increase.InitialGp + increase.AdminGp + 600 &&
            increase.InitialGp > 0 && increase.AdminGp > 0, "monitor: daily GP aggregates avatars and separates grants");
        Assert(!(await Do(new("monitor") { MinimumGpIncrease = 601, GpActivityOnly = true })).Monitoring!.Gp!
            .Any(row => row.Account == "admtest"), "monitor: activity threshold excludes grants");
        // 앞선 시험들이 금칙어로 막은 채팅도 남아 있다
        Assert(monitor.Chat.Where(x => !x.Reason.StartsWith("막음: ")).ToList() is [{ Reason: "테스트감시", Account: "newuser" }] &&
            monitor.Game.First().Reason == "검증 거부" &&
            monitor.Traffic.Any(x => x.Sid == me.SessionId && x.Elevated && x.KiBPerSecond >= 2), "monitor: findings and traffic");
        var trafficWindow = new IncomingTraffic();
        trafficWindow.Add(10, 1024);
        Assert(trafficWindow.Rates(19).Packets == 0.1 && trafficWindow.Rates(20) == (0, 0), "monitor: expire traffic after ten seconds");
        var largeTerms = Enumerable.Range(1, ServerConfig.ModerationTermLimit - 1).Select(i => $"감시단어{i:D5}")
            .Append("마지막FLAG").Append("마지막flag").ToList();
        var largeConfig = ServerConfig.From(new() { ModerationTerms = largeTerms });
        var matcher = new ModerationMatcher(largeConfig.ModerationTerms);
        Assert(matcher.Terms.Length == ServerConfig.ModerationTermLimit &&
            matcher.Find("이 문장의 마지막flag를 찾습니다.") is ("마지막FLAG", 6) &&
            matcher.Find("등록하지 않은 정상 채팅") is null, "monitor: last keyword of a large list matches case-insensitively");
        var overlapping = new ModerationMatcher(["길고긴단어", "긴단어"]);
        Assert(overlapping.Find("긴단어와 길고긴단어") is ("길고긴단어", 5), "monitor: matching preserves configured order and excerpt offset");
        Program.ApplyLiveSettings(world, ServerConfig.From(new()));
        Assert((await Do(new("deleteAccount") { Account = "admtest" })).Ok && !repo.AccountExists("admtest") && repo.GetAvatars("admtest").Count == 0, "admin deleteAccount");

        // 범위를 벗어난 설정 값
        var limits = ServerConfig.From(new()
        {
            D1MapBonuses = new() { [197] = int.MaxValue, [200] = -5 }, D1BotDifficulty = 9,
            Tuning = new() { SeminarCapacity = 4, SeminarBonusMinMembers = 9 },
        });
        Assert(limits.D1MapBonuses[197] == ServerConfig.MaxD1MapBonus && limits.D1MapBonuses[200] == 0 && limits.D1BotDifficulty == ServerConfig.D1BotAuto,
            "dice settings clamped");
        Assert(limits.Tuning.SeminarBonusMinMembers == 4 && new ServerTuning { SeminarBonusMinMembers = 1 }.Normalized().SeminarBonusMinMembers == 2,
            "seminar bonus needs at least two members and fits the capacity");

        // 상품별 가격은 저장하면 바로 적용된다
        var oldPrices = world.ShopPrices;
        Program.ApplyLiveSettings(world, ServerConfig.From(new() { ShopPrices = new() { [0x1006F] = 321, [0x10070] = 0 } }));
        Assert(world.ShopPrices.Count == 1 && world.ShopPrices[0x1006F] == 321, "item prices apply without restart");
        world.ShopPrices = oldPrices;

        // 설정
        string oldNews = world.News;
        var tuning = new ServerTuning { SessionGpIntervalSeconds = 30, SessionGpPerInterval = 7, SessionGpMinimum = 0, SpeechCapacity = 999 };
        Assert((await Do(new("applySettings") { Settings = new() { News = "첫 줄\n둘째 줄", Operators = ["Boss"], StartGp = 9, MapNotice = "제목\n본문", Tuning = tuning } })).Ok, "admin applySettings");
        Assert(world.News == "첫 줄\r\n둘째 줄" && world.Operators.Contains("boss") && world.StartGp == 9 && world.MapNotice == "제목\n\r본문", "admin applySettings stored");
        Assert(world.Tuning.SpeechCapacity == 30 && Program.SessionTimeGp(29, world.Tuning) == 0 &&
            Program.SessionTimeGp(60, world.Tuning) == 14, "live settings normalize and change session rewards");
        Program.ApplyLiveSettings(world, ServerConfig.From(new()));
        Assert(world.News == oldNews && world.Operators.Count == 0, "settings defaults");
        Assert(world.Tuning == ServerTuning.Defaults && Program.SessionTimeGp(5, world.Tuning) == 1, "default minimum session reward");
        string file = Path.Combine(Path.GetTempPath(), $"4leaf_settings_{Guid.NewGuid():N}.json");
        try
        {
            new ServerSettings { Port = 34000, News = "한글 공지" }.Save(file);
            Assert(ServerSettings.Load(file) is { Port: 34000, News: "한글 공지", Bind: null, Tuning: null }, "old settings file loads without tuning");
            new ServerSettings { Tuning = tuning, ShopPrices = new() { [0x1006F] = 500 } }.Save(file);
            var loaded = ServerConfig.From(ServerSettings.Load(file));
            Assert(loaded.Tuning == tuning with { SpeechCapacity = 30 } && loaded.ShopPrices[0x1006F] == 500, "tuning and item overrides survive restart");
        }
        finally { File.Delete(file); }

        // 로컬 파이프: 한 연결로 여러 요청, stop 은 응답을 준 뒤 실행
        string name = $"FourLeafServer.Test.{Guid.NewGuid():N}";
        using var cts = new CancellationTokenSource();
        var stopped = new TaskCompletionSource();
        var serving = Program.RunAdminPipeAsync(name, config, repo, world, stopped.SetResult, cts.Token);
        using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await pipe.ConnectAsync(3000);
            using var r = new StreamReader(pipe, leaveOpen: true);
            async Task<AdminResponse> Ask(string line)
            {
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
                return JsonSerializer.Deserialize<AdminResponse>((await r.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)))!, AdminJson.Options)!;
            }
            Assert((await Ask("{\"cmd\":\"ping\"}")).Ok && !(await Ask("{broken")).Ok && !(await Ask("{\"cmd\":\"nope\"}")).Ok, "admin pipe requests");
            Assert((await Ask("{\"cmd\":\"monitor\"}")).Monitoring is { Gp: null, Chat: [{ Account: "newuser", Reason: "테스트감시" }, ..] },
                "admin pipe monitoring without a GP query");
            Assert((await Ask("{\"cmd\":\"stop\"}")).Ok, "admin pipe stop reply");
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        cts.Cancel();
        await serving.WaitAsync(TimeSpan.FromSeconds(3));

        // 로그 버퍼와 비밀번호가 든 패킷
        var buf = new LogBuffer(TextWriter.Null, capacity: 2);
        buf.WriteLine("a"); buf.Write("b"); buf.WriteLine("c"); buf.WriteLine("\nd");
        Assert(buf.Since(0).Select(l => l.Text).SequenceEqual(["bc", "d"]) && buf.Since(2).Count == 1, "log buffer");
        static byte[] Req(byte op) => [0, 0, 0, 0, op, 0, 0, 0, 1];
        Assert(new byte[] { 1, 2, 5 }.All(o => Program.IsSensitivePacket(1, Req(o))) && Program.IsSensitivePacket(3, Req(3))
               && !Program.IsSensitivePacket(1, Req(7)) && !Program.IsSensitivePacket(11, Req(1)), "login/registration/office packets are masked in the log");
        Console.WriteLine("[PASS] 21f. Admin: snapshot, notice, rooms, accounts, settings, local pipe, log masking");
    }
}
