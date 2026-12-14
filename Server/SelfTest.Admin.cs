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
        Assert((await Do(new("setAvatar") { AvatarId = me.Avatar.Id, Gp = myGp })).Ok, "admin setAvatar restore");
        Assert(!(await Do(new("setAvatar") { AvatarId = av.Id, Fp = 70000 })).Ok && !(await Do(new("setAvatar") { AvatarId = -1, Gp = 1 })).Ok, "admin setAvatar refusals");
        Assert((await Do(new("setPassword") { Account = "admtest", Password = "n3wPw" })).Ok && repo.GetAccount("admtest")!.Password == "n3wPw", "admin setPassword");
        Assert(!(await Do(new("setPassword") { Account = "admtest", Password = "한글" })).Ok && !(await Do(new("setPassword") { Account = "admtest", Password = new string('a', 16) })).Ok, "admin setPassword refusals");

        var list = await Do(new("accounts"));
        string json = JsonSerializer.Serialize(list, AdminJson.Options);
        Assert(list.Accounts!.Single(a => a.Id == "newuser").Online && !list.Accounts!.Single(a => a.Id == "admtest").Online, "admin accounts online flag");
        Assert(json.Contains("관리아바타") && !json.Contains("n3wPw") && !json.Contains("힌트답"), "admin accounts: no password or hint");
        Assert((await Do(new("deleteAccount") { Account = "admtest" })).Ok && !repo.AccountExists("admtest") && repo.GetAvatars("admtest").Count == 0, "admin deleteAccount");

        // 설정
        string oldNews = world.News;
        Assert((await Do(new("applySettings") { Settings = new() { News = "첫 줄\n둘째 줄", Operators = ["Boss"], StartGp = 9, MapNotice = "제목\n본문" } })).Ok, "admin applySettings");
        Assert(world.News == "첫 줄\r\n둘째 줄" && world.Operators.Contains("boss") && world.StartGp == 9 && world.MapNotice == "제목\n\r본문", "admin applySettings stored");
        Program.ApplyLiveSettings(world, ServerConfig.From(new()));
        Assert(world.News == oldNews && world.Operators.Count == 0, "settings defaults");
        string file = Path.Combine(Path.GetTempPath(), $"4leaf_settings_{Guid.NewGuid():N}.json");
        try
        {
            new ServerSettings { Port = 34000, News = "한글 공지" }.Save(file);
            Assert(ServerSettings.Load(file) is { Port: 34000, News: "한글 공지", Bind: null }, "settings file round trip");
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
