using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 31. 계정 이용 정지: 접속 끊기, 로그인 거절(0x1F), 기간 끝, 해제, 사유 암호화, 정지와 동시에 하는 로그인
    private static async Task RunSuspensionTestAsync(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_suspend_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string id in new[] { "bad", "good" }) { repo.CreateAccount(id, "pw", "", Gender.Male, "", ""); repo.CreateAvatar(id, 1, id + "Av"); }
            var world = new WorldState { Repo = repo };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            Task<AdminResponse> Do(AdminRequest r) => Program.HandleAdminAsync(r, config, repo, world);
            AdminAccount Row(string id) => repo.ListAccounts(new HashSet<string>()).Single(a => a.Id == id);

            async Task<(TcpClient Client, NetworkStream Stream)> Connect()
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                return (c, c.GetStream());
            }
            async Task<uint> Login(NetworkStream s, string id, string pw = "pw", byte op = 1) // 0 = 성공, 그 밖은 오류 코드
            {
                await SendFrameAsync(s, 1, [0, 0, 0, 0, op, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, pw)]);
                var (_, p) = await RecvFrameAsync(s);
                return U32At(p, 4) == 0 ? 0 : U32At(p, 8);
            }

            var (c1, s1) = await Connect();
            using var _1 = c1;
            Assert(await Login(s1, "BAD") == 0, "suspend: login before");
            await SendFrameAsync(s1, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
            Assert(U32At((await RecvFrameAsync(s1)).payload, 4) == 0, "suspend: avatar"); // 그 전에는 클라가 푸시를 받지 못한다
            var done = await Do(new("suspend") { Account = "bad", Days = 3, Text = " 도배\r\n사유표식 " });
            var push = await ExpectAsync(s1, 1, 0, "suspend: kick push");
            Assert(done.Ok && done.Message!.Contains("접속을 끊었습니다") && U32At(push, 4) == 2 && U32At(push, 8) == 1, "suspend: online user is told and disconnected");
            var row = Row("bad");
            Assert(row.SuspendReason == "도배 사유표식" && row.SuspendedUntil is { } t && Math.Abs((t - DateTimeOffset.UtcNow).TotalDays - 3) < 0.01
                   && Row("good").SuspendedUntil is null, "suspend: shown in the account list");
            Assert(db.Query("SELECT suspend_reason AS r FROM accounts WHERE id = 'bad';")[0]["r"] is byte[] sealedReason && FieldCipher.IsSealed(sealedReason), "suspend: reason is encrypted");

            var (c2, s2) = await Connect();
            using var _2 = c2;
            Assert(await Login(s2, "bad", "wrong") == 0x0F, "suspend: a wrong password does not reveal the suspension");
            Assert(await Login(s2, "bad") == 0x1F && await Login(s2, "bad", op: 2) == 0x1F, "suspend: login refused, forced login too");
            Assert(world.Sessions.Values.All(x => x.AccountId != "bad"), "suspend: refused login leaves no session");

            repo.SetSuspension("bad", DateTimeOffset.UtcNow.AddSeconds(-1), "지난 정지");
            Assert(Row("bad") is { SuspendedUntil: null, SuspendReason: null } && await Login(s2, "bad") == 0, "suspend: ends by itself");
            Assert((await Do(new("suspend") { Account = "bad" })).Message!.Contains("무기한") && Row("bad").SuspendedUntil == AdminAccount.Forever, "suspend: without an end");
            Assert((await Do(new("unsuspend") { Account = "bad" })).Ok && Row("bad").SuspendedUntil is null, "suspend: lifted");
            Assert(!(await Do(new("suspend") { Account = "nobody" })).Ok && !(await Do(new("suspend") { Account = "good", Days = 0 })).Ok
                   && !(await Do(new("suspend") { Account = "good", Days = 99999 })).Ok && !(await Do(new("suspend") { Account = "good", Text = new string('가', 101) })).Ok
                   && Row("good").SuspendedUntil is null, "suspend: refusals change nothing");

            // 정지와 로그인이 겹쳐도 정지된 계정이 접속해 있으면 안 된다
            for (int i = 0; i < 20; i++)
            {
                repo.SetSuspension("good", null, null);
                var (c, s) = await Connect();
                using var _c = c;
                var login = Task.Run(async () => { try { await Login(s, "good"); } catch (Exception ex) when (ex is IOException or EndOfStreamException) { } });
                await Task.Delay(i % 5);
                await Do(new("suspend") { Account = "good" });
                await login;
                await WaitUntilAsync(() => world.Sessions.Values.All(x => x.AccountId != "good"), "suspend: no session survives a simultaneous login");
            }
        }
        finally
        {
            listener.Stop();
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 31. Account suspension: kick, refused login, expiry, lifting, simultaneous login");
    }
}
