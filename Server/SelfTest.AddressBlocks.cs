using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 40. 접속 주소 차단: 주소 읽기, 접속 끊기, 새 연결 거절, 기간 끝, 해제, 메모 암호화, 차단과 동시에 하는 접속
    private static async Task RunAddressBlockTestAsync(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_block_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            repo.CreateAccount("user", "pw", "", Gender.Male, "", "");
            var world = new WorldState { Repo = repo };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            Task<AdminResponse> Do(AdminRequest r) => Program.HandleAdminAsync(r, config, repo, world);
            async Task<List<AdminBlock>> List() => (await Do(new("blocks"))).Blocks!;

            foreach (var (text, key) in new[] { (" 203.0.113.5 ", "203.0.113.5"), ("203.0.113.5:4321", "203.0.113.5"), ("::ffff:203.0.113.5", "203.0.113.5"), ("[2001:DB8::1]:80", "2001:db8::1") })
                Assert(Program.ParseBlockAddress(text) == (key, null), $"block: reads {text}");
            foreach (string? bad in new[] { null, "", "1", "203.0.113", "010.0.0.1", "010.0.0.1:80", "203.0.113.500", "example.com", "0.0.0.0", "::", "127.0.0.1", "127.0.0.2:80", "::1", "::ffff:127.0.0.1" })
                Assert(Program.ParseBlockAddress(bad).Problem is not null && !(await Do(new("blockAddress") { Address = bad })).Ok, $"block: refuses '{bad}'");
            Assert(!(await Do(new("blockAddress") { Address = "203.0.113.5", Days = 0 })).Ok && !(await Do(new("blockAddress") { Address = "203.0.113.5", Days = 99999 })).Ok
                   && !(await Do(new("blockAddress") { Address = "203.0.113.5", Text = new string('가', 101) })).Ok && (await List()).Count == 0, "block: refusals change nothing");

            ClientSession Fake(int sid, string remote, string? account)
                => world.Sessions[sid] = new ClientSession { SessionId = sid, Stream = Stream.Null, Remote = remote, AccountId = account };
            Fake(901, "203.0.113.5:1000", "user"); Fake(902, "[::ffff:203.0.113.5]:1001", null); Fake(903, "203.0.113.50:1002", "other");
            var preview = await Do(new("blockAddress") { Address = "203.0.113.5", Preview = true });
            Assert(preview is { Ok: true, Count: 2 } && preview.Message!.Contains("user") && (await List()).Count == 0 && world.Sessions.Count == 3, "block: preview only counts");
            var done = await Do(new("blockAddress") { Address = "203.0.113.5:1000", Days = 7, Text = " 도배\r\n메모표식 " });
            Assert(done.Ok && done.Message!.Contains("2명") && world.Sessions.Keys.SequenceEqual([903]), "block: everyone at that address is disconnected, others stay");
            var row = (await List()).Single();
            Assert(row is { Address: "203.0.113.5", Note: "도배 메모표식", Tries: 0 } && Math.Abs((row.Until - DateTimeOffset.UtcNow).TotalDays - 7) < 0.01, "block: shown in the list");
            Assert(db.Query("SELECT note FROM blocked_addresses;")[0]["note"] is byte[] note && FieldCipher.IsSealed(note), "block: note is encrypted");
            Assert((await Do(new("blockAddress") { Address = "203.0.113.5" })).Message!.Contains("무기한") && (await List()).Single() is { Note: "" } forever
                   && forever.Until == AdminAccount.Forever, "block: blocking again replaces the period and note");
            Assert((await Do(new("unblockAddress") { Address = "203.0.113.5" })).Ok && !(await Do(new("unblockAddress") { Address = "203.0.113.5" })).Ok
                   && (await List()).Count == 0, "block: lifted once");

            // 실제 연결. 시험은 서버 PC 에서 접속하므로 저장소에 바로 넣는다
            async Task<(TcpClient Client, Task Served)> Connect()
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                return (c, Task.Run(() => Program.HandleClientAsync(accepted, repo, world)));
            }
            async Task<bool> LoggedIn(TcpClient c)
            {
                try
                {
                    await SendFrameAsync(c.GetStream(), 1, [0, 0, 0, 0, 1, 0, 0, 0, 4, .. cp949.GetBytes("user"), .. Pass16(cp949, "pw")]);
                    return U32At((await RecvFrameAsync(c.GetStream())).payload, 4) == 0;
                }
                catch (Exception ex) when (ex is IOException or EndOfStreamException) { return false; }
            }
            world.Sessions.Clear();
            repo.BlockAddress("127.0.0.1", DateTimeOffset.UtcNow.AddDays(1), "", DateTimeOffset.UtcNow);
            for (int i = 0; i < 2; i++)
            {
                var (c, served) = await Connect();
                using var _c = c;
                Assert(!await LoggedIn(c), "block: connection is closed without an answer");
                await served;
            }
            Assert(world.Sessions.IsEmpty && (await List()).Single() is { Tries: 2, LastTry: not null }, "block: refused connections are counted and leave no session");
            repo.BlockAddress("127.0.0.1", DateTimeOffset.UtcNow.AddSeconds(-1), "", DateTimeOffset.UtcNow);
            var (c2, served2) = await Connect();
            Assert(await LoggedIn(c2) && (await List()).Count == 0, "block: ends by itself");
            c2.Close();
            await served2;

            // 차단과 접속이 겹쳐도 막은 주소의 접속이 남으면 안 된다(관리 명령과 같은 순서: 저장 → 목록에서 끊기)
            for (int i = 0; i < 20; i++)
            {
                var connecting = Connect();
                await Task.Delay(i % 4);
                repo.BlockAddress("127.0.0.1", AdminAccount.Forever, "", DateTimeOffset.UtcNow);
                foreach (var s in world.Sessions.Values) await Program.KickAsync(s, world, reason: 1);
                var (c, served) = await connecting;
                using var _c = c;
                await served.WaitAsync(TimeSpan.FromSeconds(5));
                Assert(world.Sessions.IsEmpty, "block: no session survives a simultaneous connection");
                repo.UnblockAddress("127.0.0.1");
            }
        }
        finally
        {
            listener.Stop();
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 40. Address block: parsing, disconnect, refused connection, expiry, lifting, simultaneous connection");
    }
}
