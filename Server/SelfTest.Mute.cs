using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    /// <summary>
    /// 대화 금지 중이거나 금칙어가 든 말을 하면 본인에게 안내만 오는지. 상대에게 가지 않은 것은 이어지는 시험이 받는 순서로 확인한다.
    /// 여러 곳의 2인 시험이 그 장소에 있을 때 부른다.
    /// </summary>
    private static async Task ExpectMutedAsync(NetworkStream s, WorldState world, string account, ushort ch, params byte[][] speeches)
    {
        var session = world.Sessions.Values.Single(x => x.AccountId == account);
        Volatile.Write(ref session.MutedUntil, AdminAccount.Forever.ToUnixTimeSeconds());
        foreach (byte[] speech in speeches)
        {
            session.MuteNoticeAt = 0;
            await SendFrameAsync(s, ch, speech);
            var (c, p) = await RecvFrameAsync(s);
            Assert(c == 1 && U32At(p, 0) == 0 && U32At(p, 4) == 3, $"muted speech in {session.CurrentAgent} is stopped with a notice (got ch={c} op={U32At(p, 0)}, sent ch={ch} op={U32At(speech, 0)})");
        }

        // 대화 금지 중에도 신고는 된다. 글 자리에 이름 없는 신고 명령을 넣어 쓰는 법 안내가 오는지 본다
        var cp949 = Encoding.GetEncoding(949);
        byte[] words = cp949.GetBytes("금지"), report = cp949.GetBytes("/신고");
        foreach (byte[] speech in speeches)
        {
            int at = speech.AsSpan().LastIndexOf(words);
            await SendFrameAsync(s, ch, [.. speech.AsSpan(0, at), .. report, .. speech.AsSpan(at + words.Length)]);
            var (c, p) = await RecvFrameAsync(s);
            Assert(c == 1 && U32At(p, 4) == 3 && NoticeBody(p, cp949).StartsWith("/신고 이름 내용"), $"a report works in {session.CurrentAgent} (got ch={c} op={U32At(p, 0)}, sent ch={ch} op={U32At(speech, 0)})");
        }
        Volatile.Write(ref session.MutedUntil, 0);

        // 같은 글을 금칙어로도 막는지
        var before = world.Words;
        world.Words = new WordFilter(["금지"]);
        foreach (byte[] speech in speeches)
        {
            session.WordNoticeAt = 0;
            await SendFrameAsync(s, ch, speech);
            var (c, p) = await RecvFrameAsync(s);
            Assert(c == 1 && U32At(p, 0) == 0 && U32At(p, 4) == 3, $"a blocked word in {session.CurrentAgent} is stopped with a notice (got ch={c} op={U32At(p, 0)}, sent ch={ch} op={U32At(speech, 0)})");
        }
        world.Words = before;
    }

    // 36. 대화 금지: 접속 중 적용과 알림, 채팅·쪽지, 안내 간격, 다시 로그인, 끝난 뒤, 해제, 잘못된 요청
    private static async Task RunMuteTestAsync(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_mute_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string id in new[] { "loud", "calm" }) { repo.CreateAccount(id, "pw", "", Gender.Male, "", ""); repo.CreateAvatar(id, 1, id + "Av"); }
            var world = new WorldState { Repo = repo };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            Task<AdminResponse> Do(AdminRequest r) => Program.HandleAdminAsync(r, config, repo, world);
            AdminAccount Row(string id) => repo.ListAccounts(new HashSet<string>()).Single(a => a.Id == id);

            async Task<(TcpClient, NetworkStream)> Enter(string id)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"mute: login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"mute: avatar {id}");
                await EnterAgentAsync(s, cp949, "/WorldMap/MainStreet", "MainStreet");
                return (c, s);
            }
            // 친구 찾기 응답이 올 때까지 받은 채팅·안내·쪽지를 모은다
            async Task<List<string>> Got(NetworkStream s)
            {
                await SendFrameAsync(s, 3, [77, 0, 0, 0, 5, 0, 0, 0, .. cp949.GetBytes("nobody")]);
                var got = new List<string>();
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 3 && U32At(d, 0) == 77) return got;
                    if (ch == 10 && U32At(d, 0) == 5) got.Add("채팅:" + ReadCString(d, 8, 99, cp949));
                    if (ch == 1 && U32At(d, 4) == 3) got.Add("안내:" + NoticeBody(d, cp949));
                    if (ch == 1 && U32At(d, 4) == 5) got.Add($"쪽지{d[24]}:" + ReadCString(d, 25, 99, cp949));
                }
            }
            Task Say(NetworkStream s, string text) => SendFrameAsync(s, 10, [.. Req(0), .. cp949.GetBytes(text + "\0")]);
            async Task Memo(NetworkStream s, string to, string text, byte kind = 1)
            {
                byte[] id = new byte[16];
                cp949.GetBytes(to).CopyTo(id, 0);
                await SendFrameAsync(s, 3, [66, 0, 0, 0, 6, 0, 0, 0, .. id, kind, .. cp949.GetBytes(text + "\0")]);
            }

            var (c1, loud) = await Enter("loud");
            var (c2, calm) = await Enter("calm");
            using var _1 = c1; using var _2 = c2;
            await Say(loud, "처음");
            Assert((await Got(loud)).SequenceEqual(["채팅:처음"]) && (await Got(calm)).SequenceEqual(["채팅:처음"]), "mute: chat works before");

            var done = await Do(new("mute") { Account = "LOUD", Minutes = 60 });
            Assert(done.Ok && Row("loud").MutedUntil is { } until && Math.Abs((until - DateTimeOffset.UtcNow).TotalMinutes - 60) < 0.1 && Row("calm").MutedUntil is null, "mute: shown in the account list");
            for (int i = 0; i < 3; i++) await Say(loud, "금지된 말");
            await Memo(loud, "calmAv", "금지된 쪽지");
            await Memo(loud, "calmAv", "자동 답장", 3);
            var told = await Got(loud);
            Assert(told.Count == 3 && told.Take(2).All(t => t.StartsWith("안내:운영자가 ") && t.EndsWith("까지 대화를 금지했습니다.")) && told[2].StartsWith("쪽지3:- 대화 금지 중"),
                "mute: told at once, once for repeated chat, and in the memo window: " + string.Join(" / ", told));
            Assert((await Got(calm)).Count == 0 && repo.GetMemos("calmAv").Count == 0, "mute: nobody hears it");
            await Say(calm, "나는 말한다");
            await Got(calm); // 보낸 쪽 처리가 끝난 뒤에 받는 쪽을 본다
            Assert((await Got(loud)).SequenceEqual(["채팅:나는 말한다"]), "mute: others can still talk");
            await Memo(calm, "loudAv", "받는 쪽지");
            await Got(calm);
            Assert((await Got(loud)).SequenceEqual(["쪽지1:받는 쪽지"]), "mute: can still receive memos");

            // 다시 접속해도 이어진다
            c1.Close();
            await WaitUntilAsync(() => world.Sessions.Values.All(x => x.AccountId != "loud"), "mute: left");
            var (c3, again) = await Enter("loud");
            using var _3 = c3;
            await Got(calm);
            await Say(again, "다시 와서");
            Assert((await Got(again)) is [var one] && one.StartsWith("안내:") && (await Got(calm)).Count == 0, "mute: survives a new login");

            Assert((await Do(new("unmute") { Account = "loud" })).Ok && Row("loud").MutedUntil is null, "mute: lifted");
            await Say(again, "풀렸다");
            Assert((await Got(again)).SequenceEqual(["안내:대화 금지가 풀렸습니다.", "채팅:풀렸다"]) && (await Got(calm)).SequenceEqual(["채팅:풀렸다"]), "mute: can talk again");

            Assert((await Do(new("mute") { Account = "loud" })).Message!.Contains("무기한") && (await Got(again)).SequenceEqual(["안내:운영자가 대화를 금지했습니다."]), "mute: without an end");
            Volatile.Write(ref world.Sessions.Values.Single(x => x.AccountId == "loud").MutedUntil, DateTimeOffset.UtcNow.AddSeconds(-1).ToUnixTimeSeconds());
            await Say(again, "시간이 지났다");
            Assert((await Got(again)).SequenceEqual(["채팅:시간이 지났다"]), "mute: ends by itself");
            repo.SetMute("loud", DateTimeOffset.UtcNow.AddSeconds(-1));
            Assert(Row("loud").MutedUntil is null && repo.MutedUntil("loud", DateTimeOffset.UtcNow) is null, "mute: an ended mute is not shown");

            Assert(!(await Do(new("mute") { Account = "nobody" })).Ok && !(await Do(new("mute") { Account = "calm", Minutes = 0 })).Ok
                   && !(await Do(new("mute") { Account = "calm", Minutes = int.MaxValue })).Ok && Row("calm").MutedUntil is null, "mute: refusals change nothing");
        }
        finally
        {
            listener.Stop();
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 36. Mute: chat and memos stopped, notices, new login, expiry, lifting");
    }
}
