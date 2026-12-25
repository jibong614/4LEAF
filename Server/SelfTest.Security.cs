using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

/// <summary>저장 보호(해시·암호화·이전)와 악의적인 클라이언트 막기 시험.</summary>
public static partial class SelfTest
{
    private static string[] DbFiles(string path) => [path, path + "-wal", path + "-shm"];

    private static bool FilesContain(string path, byte[] needle)
        => DbFiles(path).Where(File.Exists).Any(f =>
        {
            using var file = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var data = new byte[file.Length];
            file.ReadExactly(data);
            return data.AsSpan().IndexOf(needle) >= 0;
        });

    private static bool FailsWithKeyError(Action work)
    {
        try { work(); return false; }
        catch (DataKeyException) { return true; }
    }

    private static void TestDataProtection()
    {
        // 비밀번호 해시
        string hash = PasswordHash.Create("pässwörd1");
        Assert(PasswordHash.IsHash(hash) && !hash.Contains("pässwörd1") && hash != PasswordHash.Create("pässwörd1"), "hash is salted");
        Assert(PasswordHash.Verify("pässwörd1", hash) && !PasswordHash.Verify("pässwörd2", hash) && !PasswordHash.Verify("", hash), "hash verify");
        Assert(!PasswordHash.Verify("x", "x") && !PasswordHash.Verify("x", "pbkdf2-sha256$abc$!$!") && !PasswordHash.Verify("x", "pbkdf2-sha256$1000$AAAA$"), "plain or broken hashes never match");

        string dir = Path.Combine(Path.GetTempPath(), $"4leaf_protect_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "a.db"), key = Path.Combine(dir, "keys", "a.key"), otherKey = Path.Combine(dir, "b.key");
        try
        {
            // 암호문: 같은 값도 매번 다르고, 다른 칸·다른 키·바뀐 값은 열리지 않는다
            var cipher = FieldCipher.Create(otherKey);
            byte[] plain = Encoding.UTF8.GetBytes("홍길동"), sealedData = cipher.Seal(plain, "a|1");
            Assert(FieldCipher.IsSealed(sealedData) && sealedData.AsSpan().IndexOf(plain) < 0 && !sealedData.AsSpan().SequenceEqual(cipher.Seal(plain, "a|1")), "sealed value");
            Assert(cipher.Open(sealedData, "a|1")!.AsSpan().SequenceEqual(plain) && cipher.Open(sealedData, "a|2") is null, "sealed value is bound to its field");
            sealedData[^1] ^= 1;
            Assert(cipher.Open(sealedData, "a|1") is null, "changed value is refused");
            Assert(FieldCipher.Load(otherKey) is not null && FieldCipher.Load(key) is null && FailsWithKeyError(() => FieldCipher.Create(otherKey)), "key file is never overwritten");

            // 예전 DB: 평문을 옮기고 파일에 흔적이 남지 않아야 한다
            byte[] info = Encoding.UTF8.GetBytes("REGINFO-MARKER-1"), crafted = [0x34, 0x4C, 0x58, 0x01, .. Encoding.UTF8.GetBytes("PROFILE-MARKER-1 표식이 같은 옛 프로필")];
            string[] secrets = ["pw-MARKER-1", "real-MARKER-1", "hintq-MARKER-1", "hinta-MARKER-1", "REGINFO-MARKER-1", "PROFILE-MARKER-1", "memo-MARKER-1"];
            using (var old = new SqliteDb(path))
            {
                old.Exec("""
                    CREATE TABLE accounts (id TEXT PRIMARY KEY COLLATE NOCASE, password TEXT NOT NULL, real_name TEXT NOT NULL DEFAULT '',
                        hint_question TEXT NOT NULL DEFAULT '', hint_answer TEXT NOT NULL DEFAULT '', max_slots INTEGER NOT NULL DEFAULT 3,
                        created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, last_login_at TEXT, reg_info BLOB, profile_blob BLOB);
                    CREATE TABLE memos (id INTEGER PRIMARY KEY AUTOINCREMENT, sender_name TEXT NOT NULL, receiver_name TEXT NOT NULL COLLATE NOCASE,
                        content TEXT NOT NULL, is_read INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
                    """);
                old.Execute("INSERT INTO accounts (id, password, real_name, hint_question, hint_answer, reg_info, profile_blob) VALUES ('OldUser', ?, ?, ?, ?, ?, ?);",
                    secrets[0], secrets[1], secrets[2], secrets[3], info, crafted);
                for (int i = 0; i < 150; i++) old.Execute("INSERT INTO accounts (id, password) VALUES (?, ?);", $"many{i}", $"pw{i}");
                old.Execute("INSERT INTO memos (sender_name, receiver_name, content) VALUES ('갑', '을', ?);", secrets[6]);
            }
            Assert(secrets.All(x => FilesContain(path, Encoding.UTF8.GetBytes(x))), "legacy fixture holds plain values");

            void CheckValues(GameRepository repo)
            {
                var p = repo.GetAccountProfile("olduser")!;
                Assert(p.Id == "OldUser" && p.RealName == secrets[1] && p.HintQuestion == secrets[2] && p.HintAnswer == secrets[3]
                       && p.RegInfo!.AsSpan().SequenceEqual(info) && p.ProfileBlob!.AsSpan().SequenceEqual(crafted), "migrated values are unchanged");
                Assert(repo.VerifyPassword("OLDUSER", secrets[0]) && !repo.VerifyPassword("olduser", "wrong")
                       && repo.VerifyPassword("many149", "pw149"), "migrated passwords still work");
                Assert(repo.GetMemos("을").Single().Content == secrets[6] && repo.ListAccounts(new HashSet<string>()).Single(a => a.Id == "OldUser").RealName == secrets[1], "migrated memo and admin list");
            }
            using (var db = new SqliteDb(path)) CheckValues(new GameRepository(db, key));
            Assert(!secrets.Any(x => FilesContain(path, Encoding.UTF8.GetBytes(x))), "no plain value is left in the DB files");
            using (var db = new SqliteDb(path))
            {
                var repo = new GameRepository(db, key);
                CheckValues(repo);
                Assert(Convert.ToInt32(db.Query("PRAGMA user_version;")[0]["user_version"]) == 2, "DB marked as protected");
                // 앞으로 쓰는 값도 보호된다(아이디 대소문자가 달라도 읽힌다)
                repo.UpdateProfile("olduser", Encoding.UTF8.GetBytes("NEW-MARKER-2"), "NEW-MARKER-3", "");
                repo.SendMemo("갑", "을", "NEW-MARKER-4");
                repo.UpdatePassword("olduser", "NEW-MARKER-5");
                Assert(repo.GetAccountProfile("OLDUSER")!.HintQuestion == "NEW-MARKER-3" && repo.GetAccount("olduser")!.HintAnswer == "" && repo.VerifyPassword("olduser", "NEW-MARKER-5"), "new values readable");
                Assert(!FilesContain(path, "NEW-MARKER"u8.ToArray()), "new values are protected on disk");
                // 예전 서버가 나중에 평문을 더 쓴 경우: 다음에 열 때 다시 바꾼다
                db.Execute("INSERT INTO accounts (id, password, real_name) VALUES ('late', 'late-MARKER-6', 'late-MARKER-7');");
            }
            using (var db = new SqliteDb(path))
            {
                var repo = new GameRepository(db, key);
                Assert(repo.VerifyPassword("late", "late-MARKER-6") && repo.GetAccount("late")!.RealName == "late-MARKER-7", "late plain rows converted");
                // 다른 계정으로 옮긴 암호문은 풀리지 않는다
                db.Execute("UPDATE accounts SET real_name = (SELECT real_name FROM accounts WHERE id = 'late') WHERE id = 'OldUser';");
                Assert(repo.GetAccount("olduser")!.RealName == "", "moved value is not readable");
            }
            Assert(!FilesContain(path, "late-MARKER"u8.ToArray()), "late plain rows erased from files");

            // 키가 없거나 다르면 멈추고, 새 키를 만들지 않는다
            string missing = Path.Combine(dir, "missing.key");
            using (var db = new SqliteDb(path))
            {
                Assert(FailsWithKeyError(() => _ = new GameRepository(db, missing)) && !File.Exists(missing), "missing key refuses to start");
                Assert(FailsWithKeyError(() => _ = new GameRepository(db, otherKey)), "wrong key refuses to start");
                Assert(FailsWithKeyError(() => _ = new GameRepository(db, key, newKey: true)), "--new-key is refused while the key works");
                CheckNoChange(db);
                var before = new GameRepository(db, key);
                before.BlockAddress("203.0.113.5", AdminAccount.Forever, "메모", DateTimeOffset.UtcNow);
                Assert(before.AddReport("late", "갑", "OldUser", "을", "Office", "신고 글", DateTimeOffset.UtcNow) && before.ListReports()[0].Text == "신고 글", "fixture report");
                var repo = new GameRepository(db, missing, newKey: true);
                Assert(repo.ListReports() is [{ Text: "", Target: "OldUser" }] && repo.ListBlocks(DateTimeOffset.UtcNow) is [{ Note: "" }]
                       && Convert.ToInt32(db.Query("SELECT COUNT(*) AS n FROM reports WHERE typeof(body) = 'blob';")[0]["n"]) == 0, "--new-key keeps reports and blocks without their text");
                Assert(File.Exists(missing) && repo.VerifyPassword("olduser", "NEW-MARKER-5") && repo.GetAccountProfile("olduser") is { RealName: "", HintQuestion: "", ProfileBlob: null }
                       && repo.GetMemos("을").Count == 0, "--new-key keeps accounts and clears unreadable values");
            }
            void CheckNoChange(SqliteDb db) => Assert(new GameRepository(db, key).GetAccountProfile("olduser")!.HintQuestion == "NEW-MARKER-3", "refusals change nothing");

            // 물건 하나를 동시에 팔아도 한 번만 지워진다
            using (var db = new SqliteDb(path))
            {
                var repo = new GameRepository(db, missing);
                var av = repo.CreateAvatar("olduser", 1, "동시판매");
                for (int i = 0; i < 20; i++)
                {
                    long row = repo.AddAvatarItem(av.Id, 0x10001);
                    int removed = 0;
                    Parallel.For(0, 8, _ => { if (repo.RemoveAvatarItemById(row)) Interlocked.Increment(ref removed); });
                    Assert(removed == 1, "one item is removed exactly once");
                }
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
        Console.WriteLine("[PASS] 23. Stored data: password hashes, encrypted personal fields, legacy migration, key handling");
    }

    private static async Task TestLoginGuardAsync(GameRepository repo)
    {
        var guard = new LoginGuard();
        var now = DateTimeOffset.UtcNow;
        for (int i = 0; i < LoginGuard.MaxFailures; i++)
            Assert(await guard.CheckAsync(repo, "10.0.0.1", "test", "bad", now) == (false, false), "wrong password");
        Assert(await guard.CheckAsync(repo, "10.0.0.1", "TEST", "1234", now) == (false, true), "blocked even with the right password");
        Assert(await guard.CheckAsync(repo, "10.0.0.2", "test", "1234", now) == (true, false), "other address is not blocked");
        Assert(await guard.CheckAsync(repo, "10.0.0.1", "test", "1234", now + LoginGuard.Block + TimeSpan.FromSeconds(1)) == (true, false), "block ends");
        for (int i = 0; i < 20; i++) Assert((await guard.CheckAsync(repo, "10.0.0.3", "test", "1234", now)).Ok, "success resets the count");
        var burst = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => guard.CheckAsync(repo, "10.0.0.4", "test", "bad", now)));
        Assert(burst.Count(x => !x.Blocked) == LoginGuard.MaxFailures, "parallel guesses share one limit");
        Assert(Enumerable.Range(0, 11).Select(_ => guard.AllowRegistration("10.0.0.1", now)).Count(x => x) == 10 && guard.AllowRegistration("10.0.0.1", now.AddMinutes(11)), "registration limit per address");
        Assert(Program.IsValidNewId("abc_12-X") && !new[] { "", "a%s", "한글", "a b", "a\nb", new string('a', 16) }.Any(Program.IsValidNewId), "new account ID rule");
        Assert(Program.IsValidNewAvatarName("보리스 2") && !new[] { "", "  ", "　", "%s%n" }.Any(Program.IsValidNewAvatarName), "new avatar name rule");
        var crowd = Enumerable.Range(0, Program.MaxConnectionsPerIp).Select(i => new ClientSession { SessionId = i, Stream = Stream.Null, Remote = $"10.0.0.9:{1000 + i}" }).ToList();
        Assert(Program.ConnectionRefusal(crowd, "10.0.0.9:5") is not null && Program.ConnectionRefusal(crowd, "10.0.0.8:5") is null
               && Program.ConnectionRefusal(crowd.Skip(1), "10.0.0.9:5") is null, "connection limit per address");
        Console.WriteLine("[PASS] 24. Login guard, registration rules, connection limits");
    }

    private static void TestDiceRelayRules()
    {
        static string? Check(params uint[] v) => Program.D1RelayProblem(v[0], Req(v[0], v[1..]), me: 1, players: 3, itemCards: 40);
        uint[][] good =
        [
            [2000], [2007, 0], [2007, 7], [4004, 3], [4006, 1, 4], [4008, 0x7F000102], [4010, 0x7D1, 1], [4010, 0x7D1, 36], [4010, 0x7D3, 0],
            [4010, 0xFA2, 3], [4010, 0x7D4, 0xFFFFFFFF], [4010, 0x7D5, 0], [4011, 0x7D2, 1, 39], [4011, 0xBC3, 2, 1], [4011, 0xFA6, 1, 0], [4011, 0x138E, 32, 1],
        ];
        uint[][] bad =
        [
            [2000, 1], [2007], [2007, 0x80000000], [4004, 4], [4004, 0xFFFFFFFF], [4006, 0, 0], [4006, 1, 5], [4008, 0x000000FF], [4008, 1, 2],
            [4010, 0x7D1, 0], [4010, 0x7D1, 37], [4010, 0x7D1, 0xFFFFFFFF], [4010, 0xFA2, 4], [4010, 0x138E, 0], [4010, 0x7D1], [4011, 0x7D2, 0, 1], [4011, 0x7D2, 1, 40],
            [4011, 0xBC3, 3, 1], [4011, 0xFA6, 1, 5], [4011, 0x138E, 0x41414141, 1], [4011, 0x138E, 0, 0x10000], [4011, 0x138E, 0, 1, 0], [4011, 0xBB8, 0, 0], [3003],
        ];
        foreach (var v in good) Assert(Check(v) is null, $"relay allowed: {string.Join(',', v)}");
        foreach (var v in bad) Assert(Check(v) is not null, $"relay refused: {string.Join(',', v)}");
        Console.WriteLine("[PASS] 25. Dice relay: only known commands with in-range values pass");
    }

    /// <summary>실제 소켓으로: 너무 긴 글, 로그 줄 꾸미기, 로그인 전 요청, 가입 규칙, 비밀번호 추측, 받지 않는 상대.</summary>
    private static async Task RunHostileClientTestAsync(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_hostile_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string id in new[] { "hostile", "victim" })
            {
                repo.CreateAccount(id, "pw", "", Gender.Male, "", "");
                repo.CreateAvatar(id, 1, id + "Av");
            }
            var world = new WorldState { Repo = repo, Operators = new(StringComparer.OrdinalIgnoreCase) { "boss" } };
            var serving = Task.Run(async () =>
            {
                try { while (true) { var c = await listener.AcceptTcpClientAsync(); _ = Task.Run(() => Program.HandleClientAsync(c, repo, world)); } }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { }
            });
            async Task<TcpClient> Connect(int receiveBuffer = 0)
            {
                var c = new TcpClient();
                if (receiveBuffer > 0) c.ReceiveBufferSize = receiveBuffer;
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                return c;
            }
            byte[] Login(string id, string pw, uint op = 1) => [0, 0, 0, 0, (byte)op, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, pw)];
            async Task<NetworkStream> Enter(TcpClient c, string id)
            {
                var s = c.GetStream();
                await SendFrameAsync(s, 1, Login(id, "pw"));
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"avatar {id}");
                return s;
            }
            static async Task<bool> Closed(NetworkStream s)
            {
                try { using var limit = new CancellationTokenSource(8000); return await s.ReadAsync(new byte[1], limit.Token) == 0; }
                catch (IOException) { return true; }
            }

            // 로그인 전: 친구 찾기(Ch3)와 지역 이동(Ch2)에 답하지 않는다. 다음 답은 ID 확인 응답이어야 한다
            using var early = await Connect();
            var e = early.GetStream();
            await SendFrameAsync(e, 3, Ch1Req(5, cp949.GetBytes("victim")));
            await SendFrameAsync(e, 2, [0, 0, 0, 0, 0, 0, 0, 0, .. cp949.GetBytes("/WorldMap\0")]);
            await SendFrameAsync(e, 1, Ch1Req(4, cp949.GetBytes("free-id_1\0")));
            var (ch, p) = await RecvFrameAsync(e);
            Assert(ch == 1 && U32At(p, 4) == 1 && U32At(p, 8) == 0x0C, "nothing is answered before login");
            await SendFrameAsync(e, 1, Ch1Req(4, cp949.GetBytes("bad%s\0")));
            (_, p) = await RecvFrameAsync(e);
            Assert(U32At(p, 8) == 0, "unsuitable ID is not offered");

            async Task<uint> Register(string id, string pw)
            {
                var r = new byte[60];
                r[4] = 5;
                cp949.GetBytes(id).CopyTo(r, 8);
                cp949.GetBytes(pw).CopyTo(r, 44);
                await SendFrameAsync(e, 1, r);
                var (_, a) = await RecvFrameAsync(e);
                return a.Length == 12 ? U32At(a, 8) : 0;
            }
            Assert(await Register("a%n", "pw") == 0x32 && await Register("nopw", "") == 0x0D && await Register("victim", "pw") == 0x14 && !repo.AccountExists("nopw"), "registration refusals");
            Assert(await Register("first", "pw") == 0 && await Register("second", "pw") == 6 && !repo.AccountExists("second"), "one registration per connection");
            var make = new byte[52];
            make[4] = 6; make[8] = 1;
            cp949.GetBytes("%s%s").CopyTo(make, 9);
            await SendFrameAsync(e, 1, make);
            Assert(U32At((await RecvFrameAsync(e)).payload, 8) == 0x33, "format characters in an avatar name are refused");
            make[8] = 0x47;
            cp949.GetBytes("okname").CopyTo(make, 9);
            await SendFrameAsync(e, 1, make);
            Assert(U32At((await RecvFrameAsync(e)).payload, 8) == 0x0D && repo.GetAvatars("first").Count == 0, "unknown body is refused");

            // 비밀번호 추측: 5번 뒤에는 맞아도 거절, 10번을 넘으면 연결을 끊는다
            using var guess = await Connect();
            var g = guess.GetStream();
            for (int i = 0; i < 10; i++)
            {
                await SendFrameAsync(g, 1, Login("victim", i < 5 ? "bad" : "pw"));
                (_, p) = await RecvFrameAsync(g);
                Assert(U32At(p, 8) == (i < 5 ? 0x0Fu : 6u), $"guess {i}");
            }
            await SendFrameAsync(g, 1, Login("victim", "pw"));
            Assert(await Closed(g), "guessing connection is closed");
            await Task.Delay(50);
            repo.CreateAccount("third", "pw", "", Gender.Male, "", "");
            repo.CreateAvatar("third", 1, "thirdAv");

            // 긴 글과 제어 문자: 받는 쪽에는 입력 한도 안의 글만 간다
            using var c1 = await Connect();
            using var c2 = await Connect();
            var bad = await Enter(c1, "hostile");
            var ok = await Enter(c2, "third");
            foreach (var s in new[] { ok, bad }) await EnterAgentAsync(s, cp949, "/WorldMap/MainStreet", "MainStreet");
            async Task<byte[]> Until(NetworkStream s, ushort channel, uint op, int at = 0)
            {
                while (true) { var (c, d) = await RecvFrameAsync(s); if (c == channel && d.Length >= at + 4 && U32At(d, at) == op) return d; }
            }
            await SendFrameAsync(bad, 10, [0, 0, 0, 0, .. cp949.GetBytes("가\n[Admin] 거짓\r" + new string('나', 20_000) + "\0")]);
            p = await Until(ok, 10, 5);
            string got = ReadCString(p, 8, p.Length - 8, cp949);
            Assert(p.Length <= 8 + Program.ChatBytes + 1 && got.StartsWith("가[Admin] 거짓나") && !got.Any(char.IsControl), "long chat is cut, control characters removed");
            await SendFrameAsync(bad, 3, Ch1Req(6, [.. Pass16(cp949, "thirdAv"), 1, .. new byte[5000].Select(_ => (byte)'A')]));
            p = await Until(ok, 1, 5, at: 4);
            Assert(p.Length == 8 + 17 + Program.MemoBytes + 1, "long memo is cut");

            // 받지 않고 버티는 상대: 시간이 지나면 끊고, 다른 사람의 채팅은 계속된다
            using var stuck = await Connect(receiveBuffer: 1024);
            repo.CreateAccount("stuck", "pw", "", Gender.Male, "", "");
            repo.CreateAvatar("stuck", 1, "stuckAv");
            await Enter(stuck, "stuck");
            var target = world.Sessions.Values.Single(x => x.AccountId == "stuck");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 400 && !target.SendFailed; i++) await Program.PushCh1Async(target, 4, new byte[60_000]);
            Assert(target.SendFailed && sw.Elapsed < TimeSpan.FromSeconds(20), "stalled receiver is dropped");
            await WaitUntilAsync(() => world.Sessions.Values.All(x => x.AccountId != "stuck"), "stalled session is cleaned up");
            await SendFrameAsync(bad, 10, [0, 0, 0, 0, .. cp949.GetBytes("still here\0")]);
            Assert(ReadCString(await Until(ok, 10, 5), 8, 40, cp949) == "still here", "others keep working");

            // 요청 폭주
            var flood = new byte[8 * 3000];
            for (int i = 0; i < 3000; i++) { flood[i * 8] = 1; flood[i * 8 + 2] = 4; }
            try { await bad.WriteAsync(flood); } catch (IOException) { }
            await WaitUntilAsync(() => world.Sessions.Values.All(x => x.AccountId != "hostile"), "flooding client is dropped");
            Assert(world.Sessions.Values.Any(x => x.AccountId == "third"), "other client stays");
            listener.Stop();
            await serving;
        }
        finally
        {
            listener.Stop();
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 26. Hostile client: pre-login requests, registration, guessing, long text, stalled receiver, flood");
    }
}
