using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

/// <summary>부재중 쪽지 시험: 보관, 다음 접속 때 전달, 한도, 자동 답장·없는 ID 거절, 예전 쪽지 무시.</summary>
public static partial class SelfTest
{
    private static async Task RunMemoTestAsync(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_memo_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (var (id, name) in new[] { ("ann", "앤"), ("bob", "가나다라마바사아"), ("s1", "일"), ("s2", "이"), ("s3", "삼"), ("s4", "사"), ("s5", "오") })
            {
                repo.CreateAccount(id, "pw", "", Gender.Male, "", "");
                repo.CreateAvatar(id, 1, name);
            }
            const string BobId = "가나다라마바사"; // 클라가 아는 앞 15바이트(한글이 잘리지 않게 14)
            var world = new WorldState { Repo = repo };
            async Task<(TcpClient, NetworkStream)> Login(string id)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"avatar {id}");
                return (c, s);
            }
            // 받은 쪽지(Ch1 푸시 5)를 모으며 끝 표시(친구 찾기 응답)까지 읽는다
            async Task<List<(string From, byte Kind, string Text)>> Memos(NetworkStream s, List<string>? notices = null)
            {
                await SendFrameAsync(s, 3, [77, 0, 0, 0, 5, 0, 0, 0, .. cp949.GetBytes("nobody")]);
                var got = new List<(string, byte, string)>();
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 3 && U32At(d, 0) == 77) return got;
                    if (ch == 1 && U32At(d, 0) == 0 && U32At(d, 4) == 5) got.Add((ReadCString(d, 8, 16, cp949), d[24], ReadCString(d, 25, d.Length - 25, cp949)));
                    if (ch == 1 && U32At(d, 0) == 0 && U32At(d, 4) == 4) notices?.Add(ReadCString(d, 8, d.Length - 8, cp949));
                }
            }
            async Task<uint> Send(NetworkStream s, string to, string text, byte kind = 1)
            {
                byte[] id = new byte[16];
                cp949.GetBytes(to).CopyTo(id, 0);
                await SendFrameAsync(s, 3, [66, 0, 0, 0, 6, 0, 0, 0, .. id, kind, .. cp949.GetBytes(text + "\0")]);
                while (true) { var (ch, d) = await RecvFrameAsync(s); if (ch == 3 && U32At(d, 0) == 66) return U32At(d, 4); }
            }
            async Task<NetworkStream> EnterMap(NetworkStream s)
            {
                await SendFrameAsync(s, 2, [.. new byte[8], .. cp949.GetBytes("/WorldMap\0")]);
                await SendFrameAsync(s, 0, [1, 0, 10, 0]);
                return s;
            }
            async Task Gone(string id)
            {
                for (int i = 0; i < 100 && world.Sessions.Values.Any(x => x.AccountId == id); i++) await Task.Delay(20);
                Assert(world.Sessions.Values.All(x => x.AccountId != id), $"{id} left");
            }

            // 이 기능이 없던 때의 쪽지는 다시 전하지 않는다
            repo.SendMemo("앤", "가나다라마바사아", "옛 쪽지");
            var (c1, ann) = await Login("ann");
            using var _1 = c1;
            Assert(await Send(ann, BobId, "첫째") == 0, "kept for an offline user");
            var told = await Memos(ann);
            Assert(told.Count == 1 && told[0].From == BobId && told[0].Kind == 3 && told[0].Text.Contains("접속하면"), "sender is told in the same window");
            Assert(await Send(ann, "BOB", "둘째", 4) == 0, "account id also works");
            Assert(await Send(ann, "없는사람", "x") == 0x15 && await Send(ann, BobId, "", 1) == 0x15, "unknown id or empty text");
            Assert(await Send(ann, BobId, "- 쪽지 거부 중입니다.-", 3) == 0x15 && await Send(ann, BobId, "바쁨", 2) == 0x15, "automatic replies are not kept");
            Assert(db.Query("SELECT content FROM memos WHERE to_account IS NOT NULL;").All(r => r["content"] is byte[] { Length: > 0 }), "kept memos are encrypted");

            // 아바타를 골라도 월드맵에 들어오기 전에는 보내지 않고, 들어오면 순서대로 한 번만 보낸다
            var (c2, bob) = await Login("bob");
            Assert((await Memos(bob)).Count == 0, "not before the map");
            var got = await Memos(await EnterMap(bob));
            Assert(got.Count == 4 && got.All(m => m.From == "앤") && got[0] is { Kind: 1, Text: "첫째" } && got[2] is { Kind: 1, Text: "둘째" }
                   && got[1].Kind == 3 && System.Text.RegularExpressions.Regex.IsMatch(got[1].Text, @"^- \d\d/\d\d \d\d:\d\d에 온 쪽지 -$"), "kept memos in order with the time");
            Assert((await Memos(await EnterMap(bob))).Count == 0, "once per login");
            Assert(await Send(ann, BobId, "바로") == 0, "online memo");
            got = await Memos(bob);
            Assert(got.Count == 1 && got[0] == ("앤", 1, "바로"), "online memo is pushed at once");
            c2.Dispose();
            await Gone("bob");

            // 한도: 한 사람이 5개, 모두 20개. 여섯 사람이 보내면 다섯 사람 것만 먼저 전한다
            await Memos(ann);
            for (int i = 0; i < 6; i++) Assert(await Send(ann, BobId, $"글{i}") == 0, "limit answers normally");
            told = await Memos(ann);
            Assert(told.Count == 1 && told[0].Text.Contains("가득") && repo.GetKeptMemos("bob").Count == Program.MaxPendingPerSender, "five from one sender");
            foreach (string id in new[] { "s1", "s2", "s3", "s4", "s5" })
            {
                var (c, s) = await Login(id);
                for (int i = 0; i < (id == "s5" ? 4 : 3); i++) await Send(s, BobId, $"{id}-{i}");
                c.Dispose();
            }
            Assert(repo.GetKeptMemos("bob").Count == Program.MaxPendingMemos, "twenty in all");
            (c2, bob) = await Login("bob");
            var notices = new List<string>();
            got = await Memos(await EnterMap(bob), notices);
            Assert(got.Select(m => m.From).Distinct().SequenceEqual(["앤", "일", "이", "삼", "사"]) && notices.Any(n => n.Contains("더 있습니다")), "five windows at most");
            c2.Dispose();
            await Gone("bob");
            (c2, bob) = await Login("bob");
            got = await Memos(await EnterMap(bob));
            Assert(got.Count == 6 && got.All(m => m.From == "오") && repo.GetKeptMemos("bob").Count == 0, "the rest comes at the next login");
            c2.Dispose();
            await Gone("bob");

            // 계정을 지우면 보관한 쪽지도 지운다
            Assert(await Send(ann, BobId, "남은 글") == 0 && repo.GetKeptMemos("bob").Count == 1, "one more");
            repo.DeleteAccount("bob");
            Assert(Convert.ToInt32(db.Query("SELECT COUNT(*) AS n FROM memos WHERE to_account = 'bob';")[0]["n"]) == 0 && await Send(ann, BobId, "x") == 0x15, "gone with the account");
        }
        finally
        {
            listener.Stop();
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 28. Offline memos: kept, delivered on next world map, limits, auto replies refused");
    }
}
