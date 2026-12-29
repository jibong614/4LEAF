using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    /// <summary>받지 않고 버티는 상대. 취소될 때까지 쓰기가 끝나지 않는다.</summary>
    private sealed class StuckStream : MemoryStream
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => await Task.Delay(Timeout.Infinite, ct);
    }

    // 60. 접속하자마자 끊기, 자리 채우기, 여러 계정에 비밀번호 넣어 보기, 글 쏟아붓기, 쪽지 가로채기, 처음 비밀번호 운영자, 로그 채우기
    private static async Task RunAbuseTestAsync(Encoding cp949, ItemCatalog catalog)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"4leaf_abuse_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var end = (IPEndPoint)listener.LocalEndpoint;
        using var stop = new CancellationTokenSource();
        var open = new List<TcpClient>();
        try
        {
            using var db = new SqliteDb(Path.Combine(dir, "t.db"));
            var repo = new GameRepository(db, Path.Combine(dir, "t.key"));
            foreach (var (id, name) in new[] { ("ann", "annAv"), ("bob", "victim"), ("victim", "thief") })
            {
                repo.CreateAccount(id, "pw", "", Gender.Male, "", "");
                repo.CreateAvatar(id, 1, name);
            }
            var world = new WorldState { Repo = repo, Catalog = catalog };
            const int seats = 6;
            var accepting = Program.AcceptClientsAsync(listener, repo, world, stop.Token, seats);
            async Task<(TcpClient, NetworkStream)> Connect()
            {
                var c = new TcpClient();
                open.Add(c);
                await c.ConnectAsync(end);
                return (c, c.GetStream());
            }
            async Task<bool> Answers(NetworkStream s) // 서버가 받아 주었는지
            {
                try
                {
                    await SendFrameAsync(s, 0, [1, 0, 1, 0]);
                    return (await RecvFrameAsync(s).WaitAsync(TimeSpan.FromSeconds(5))).ch == 0;
                }
                catch (Exception ex) when (ex is IOException or SocketException) { return false; }
            }

            // 접속하자마자 끊는 상대가 몰려와도 서버가 꺼지지 않는다
            for (int i = 0; i < 400; i++)
            {
                using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { LingerState = new(true, 0), Blocking = false };
                try { s.Connect(end); } catch (SocketException) { }
                if (i % 20 == 0) await Task.Delay(1);
            }
            await WaitUntilAsync(() => world.Sessions.IsEmpty, "abuse: resets are cleaned up");
            Assert(!accepting.IsCompleted, "abuse: resets do not stop the server");

            // 한꺼번에 몰려와도 한도를 넘지 못한다. 로그인하지 않고 오래 있던 접속은 자리를 내준다
            var many = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(async () =>
            {
                var c = new TcpClient();
                lock (open) open.Add(c);
                await c.ConnectAsync(end);
                return await Answers(c.GetStream());
            })));
            Assert(many.Count(x => x) == seats && world.Sessions.Count == seats, $"abuse: the limit holds for a burst ({many.Count(x => x)})");
            var oldest = world.Sessions.Values.MinBy(s => s.OpenedAt)!;
            typeof(ClientSession).GetField("<OpenedAt>k__BackingField", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(oldest, DateTimeOffset.UtcNow - Program.IdleBeforeLogin);
            var (_, late) = await Connect();
            Assert(await Answers(late) && !world.Sessions.ContainsKey(oldest.SessionId) && world.Sessions.Count == seats, "abuse: an idle connection makes room");
            var (_, refused) = await Connect();
            Assert(!await Answers(refused), "abuse: new connections do not push out fresh ones");
            foreach (var c in open) c.Dispose();
            await WaitUntilAsync(() => world.Sessions.IsEmpty, "abuse: everyone left");

            var now = DateTimeOffset.UtcNow;
            var gate = new ConnectionGate();
            Assert(Enumerable.Range(0, 200).Count(_ => gate.Allow("10.0.0.1", now)) == ConnectionGate.MaxNewPerMinute && gate.Allow("10.0.0.2", now)
                && gate.Allow("10.0.0.1", now.AddMinutes(1)) && Enumerable.Range(0, 200).All(_ => gate.Allow("127.0.0.1", now)), "abuse: reconnecting over and over");
            Assert(Enumerable.Range(0, 50).Count(_ => gate.ShouldLog("10.0.0.1", now)) == 1 && gate.ShouldLog("10.0.0.1", now.AddMinutes(1)), "abuse: refusals do not fill the log");

            // 계정을 바꿔 가며 틀려도 주소로 막는다. 맞게 넣은 것은 세지 않는다
            if (!Program.InContainer)
            {
                var guard = new LoginGuard();
                for (int i = 0; i < LoginGuard.MaxAddressFailures; i++) Assert(await guard.CheckAsync(repo, "10.0.0.1", "none" + i, "1234", now) == (false, false), "abuse: guesses");
                Assert(await guard.CheckAsync(repo, "10.0.0.1", "ann", "pw", now) == (false, true) && await guard.CheckAsync(repo, "10.0.0.2", "ann", "pw", now) == (true, false)
                    && await guard.CheckAsync(repo, "10.0.0.1", "ann", "pw", now + LoginGuard.AddressBlock) == (true, false), "abuse: one address, many accounts");
            }

            // 비밀번호를 바꾸지 않은 test 는 다른 PC 에서 운영자가 될 수 없다
            var ops = new WorldState { Operators = new(StringComparer.OrdinalIgnoreCase) { "test" } };
            Assert(Program.IsOpenDoor("TEST", "1234", ops, "10.0.0.1:5") == !Program.InContainer && !Program.IsOpenDoor("test", "1234", ops, "127.0.0.1:5")
                && !Program.IsOpenDoor("test", "other", ops, "10.0.0.1:5") && !Program.IsOpenDoor("test", "1234", new WorldState(), "10.0.0.1:5"), "abuse: the first password of an operator");

            // 글 쏟아붓기. 한 요청은 한 번만 센다
            var texts = new TextLimit();
            Assert(Enumerable.Range(0, 60).Count(i => !texts.TooFast(i / 2, 1000 + i)) == TextLimit.Max * 2 && !texts.TooFast(99, 1000 + TextLimit.WindowMs), "abuse: text limit");

            // 받지 않고 버티는 사람이 여럿이어도 한 사람 몫만 기다린다
            var stuck = Enumerable.Range(1, 4).Select(i => new ClientSession { SessionId = i, Stream = new StuckStream() }).ToList();
            var watch = Stopwatch.StartNew();
            await (Task)typeof(Program).GetMethod("SendAllAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [stuck, (ushort)11, new byte[4], 0])!;
            Assert(stuck.All(s => s.SendFailed) && watch.Elapsed.TotalSeconds < 9, $"abuse: stuck receivers wait together ({watch.Elapsed.TotalSeconds:0.0}s)");

            // 쪽지: 남의 아바타 이름과 같은 ID 로 가입해도 그 사람의 쪽지를 받지 못한다
            async Task<NetworkStream> Login(string id)
            {
                var (_, s) = await Connect();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                await RecvFrameAsync(s);
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                await RecvFrameAsync(s);
                return s;
            }
            var ann = await Login("ann");
            var thief = await Login("victim");
            async Task<(int Answers, List<string> Told)> Memo(int times)
            {
                for (int i = 0; i < times; i++) await SendFrameAsync(ann, 3, [9, 0, 0, 0, 6, 0, 0, 0, .. Pass16(cp949, "victim"), 1, .. cp949.GetBytes("비밀" + i)]);
                await SendFrameAsync(ann, 3, [77, 0, 0, 0, 5, 0, 0, 0, .. cp949.GetBytes("nobody")]);
                int answers = 0;
                var told = new List<string>();
                while (true)
                {
                    var (ch, p) = await RecvFrameAsync(ann);
                    if (ch == 3 && U32At(p, 0) == 77) return (answers, told);
                    if (ch == 3) answers++;
                    else if (ch == 1 && U32At(p, 4) == 5) told.Add(ReadCString(p, 25, 100, cp949));
                }
            }
            var (_, first) = await Memo(1);
            await SendFrameAsync(thief, 3, [77, 0, 0, 0, 5, 0, 0, 0, .. cp949.GetBytes("nobody")]);
            Assert(first is [var kept] && kept.Contains("접속하면") && (await RecvFrameAsync(thief)).ch == 3 && repo.GetKeptMemos("bob").Count == 1, "abuse: a memo goes to the owner of the name");
            var bob = await Login("bob");
            var (_, direct) = await Memo(1);
            var (memoCh, memo) = await RecvFrameAsync(bob);
            Assert(direct.Count == 0 && memoCh == 1 && U32At(memo, 4) == 5 && repo.GetMemos("victim").Count == 1, "abuse: a memo delivered at once is not stored");
            var (all, flood) = await Memo(30);
            Assert(all == 30 && flood.Count == 30 - (TextLimit.Max - 2) && flood.All(t => t.Contains("너무 빨리")), $"abuse: memo flood ({flood.Count})");

            // 로그: 절반이 차면 요청마다 남는 줄을 빼고, 운영자 조치와 오류는 계속 남긴다
            string logDb = Path.Combine(dir, "log.db");
            var log = new LogFile(logDb, keep: 3, maxBytes: 2000);
            for (int i = 0; i < 200; i++) log.Add(new(i, now, "    -> 요청 " + i));
            log.Add(new(999, now, "[Admin] 조치"));
            log.Flush(now);
            string text = File.ReadAllText(LogFiles.PathOf(logDb, LogFiles.DayOf(now)));
            Assert(text.Contains("요청 1") && !text.Contains("요청 199") && text.Contains("[Admin] 조치") && !text.Contains("최대 크기"), "abuse: requests cannot push operator lines out of the log");

            stop.Cancel();
            await accepting.WaitAsync(TimeSpan.FromSeconds(5));
            foreach (var c in open) c.Dispose();
            await WaitUntilAsync(() => world.Sessions.IsEmpty, "abuse: closed");
        }
        finally
        {
            stop.Cancel();
            listener.Stop();
            foreach (var c in open) c.Dispose();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
        Console.WriteLine("[PASS] 60. Abuse: resets, connection bursts, many-account guesses, text floods, memo owner, first password, log filling");
    }
}
