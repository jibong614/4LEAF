using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 41. 금칙어: 찾는 규칙, 채팅·쪽지·방 제목·아바타 이름, 운영 화면에 남는 것, 설정 바꾸기.
    // 다른 장소의 채팅과 귓속말은 그 장소의 2인 시험이 ExpectMutedAsync 로 본다
    private static async Task RunWordFilterTestAsync(Encoding cp949)
    {
        var filter = new WordFilter(["바보", "카톡 아이디", "a.b", "XyZ"]);
        foreach (var (text, term, offset) in new[]
        {
            ("너 바보지", "바보", 2), ("바.보", "바보", 0), ("야 바~!보야", "바보", 2), ("바 보", "바보", 0), ("너 바  보!", "바보", 2), ("(바 . 보)", "바보", 1),
            ("카톡아이디", "카톡아이디", 0), ("내 카톡 아이디는", "카톡 아이디", 2), ("A.B 로 와", "a.b", 0), ("ｘＹz", "XyZ", 0),
        })
            Assert(filter.Find(text) is { } hit && hit == (term, offset), $"word filter finds '{term}' in '{text}' (got {filter.Find(text)})");
        foreach (string text in new[] { "", "바", "나는 바 보러 간다", "우리바 보", "바 보자기", "ab", "x y zoo", "보바", "..." })
            Assert(filter.Find(text) is null, $"word filter leaves '{text}' alone (got {filter.Find(text)})");
        Assert(new WordFilter([]).Find("바보") is null, "word filter: empty list");

        string path = Path.Combine(Path.GetTempPath(), $"4leaf_words_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string id in new[] { "loud", "calm", "away" }) { repo.CreateAccount(id, "pw", "", Gender.Male, "", ""); repo.CreateAvatar(id, 1, id + "Av"); }
            repo.CreateAccount("fresh", "pw", "", Gender.Male, "", "");
            var world = new WorldState { Repo = repo };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            async Task Apply(params string[] words)
                => Assert(await Program.HandleAdminAsync(new("applySettings") { Settings = new() { BlockedWords = [.. words] } }, config, repo, world) is { Ok: true } done
                    && done.Count == world.Words.Terms.Length, "words: apply");

            async Task<(TcpClient, NetworkStream)> Login(string id)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"words: login {id}");
                return (c, s);
            }
            async Task Pick(NetworkStream s)
            {
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, "words: avatar");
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
            void NoticeAgain() { foreach (var x in world.Sessions.Values) x.WordNoticeAt = 0; }

            var (c1, loud) = await Login("loud");
            var (c2, calm) = await Login("calm");
            using var _1 = c1; using var _2 = c2;
            foreach (var s in new[] { loud, calm }) { await Pick(s); await EnterAgentAsync(s, cp949, "/WorldMap/MainStreet", "MainStreet"); }
            await Say(loud, "나쁜말");
            Assert((await Got(loud)).SequenceEqual(["채팅:나쁜말"]) && (await Got(calm)).SequenceEqual(["채팅:나쁜말"]), "words: nothing is refused without a list");

            await Apply(" 나쁜말 ", "가", "나쁜말");
            Assert(world.Words.Terms.SequenceEqual(["나쁜말"]), "words: list is cleaned");
            await Say(loud, "이런 나쁜.말 하기");
            await Say(loud, "나쁜말 또");
            await Memo(loud, "calmAv", "쪽지로 나쁜말");
            await Memo(loud, "awayAv", "나쁜말 남기기");
            await Memo(loud, "calmAv", "나쁜말 자동 답장", 2);
            const string MemoRefused = "쪽지3:- 쓸 수 없는 말이 있어 못 보냈습니다. -";
            var told = await Got(loud);
            Assert(told.SequenceEqual(["안내:쓸 수 없는 말이 들어 있어 보내지 않았습니다.", MemoRefused, MemoRefused]), "words: told once for quick repeats, and in the memo window: " + string.Join(" / ", told));
            Assert((await Got(calm)).Count == 0 && repo.GetMemos("calmAv").Count == 0 && repo.GetMemos("awayAv").Count == 0, "words: nobody receives them");
            var seen = world.Monitoring.Recent().Chat;
            Assert(seen is [{ Reason: "막음: 나쁜말", Detail: "나쁜말 또", Account: "loud" }, { Detail: "이런 나쁜.말 하기" }], "words: refused public chat is shown to the operator, memos are not");
            await Say(loud, "고운 말");
            await Got(loud); // 보낸 쪽 처리가 끝난 뒤에 받는 쪽을 본다
            Assert((await Got(calm)).SequenceEqual(["채팅:고운 말"]), "words: other chat passes");

            // 새 아바타 이름: 0x33 적합하지 않은 이름
            var (c3, fresh) = await Login("fresh");
            using var _3 = c3;
            async Task<uint> Create(string name)
            {
                byte[] raw = new byte[20];
                raw[0] = 1;
                cp949.GetBytes(name).CopyTo(raw, 1);
                await SendFrameAsync(fresh, 1, [0, 0, 0, 0, 6, 0, 0, 0, .. raw]);
                byte[] answer = (await RecvFrameAsync(fresh)).payload;
                return U32At(answer, 4) == 0 ? 0 : U32At(answer, 8);
            }
            Assert(await Create("나쁜말왕") == 0x33 && repo.GetAvatars("fresh").Count == 0, "words: avatar name refused");
            Assert(await Create("고운말왕") == 0 && repo.GetAvatars("fresh").Count == 1, "words: other avatar name is fine");
            c3.Close();

            // 채팅방: 만들 때는 기본 제목, 바꿀 때는 그대로
            const string Town = "CT_Sea01", Opened = "제목에 쓸 수 없는 말이 있어 기본 제목으로 열었습니다.", Refused = "제목에 쓸 수 없는 말이 들어 있습니다.";
            async Task ExpectNoticeAsync(NetworkStream s, string text)
            {
                var (ch, d) = await RecvFrameAsync(s);
                Assert(ch == 1 && U32At(d, 4) == 3 && NoticeBody(d, cp949) == text, $"words: notice '{text}' (got ch={ch} op={U32At(d, 0)})");
            }
            NoticeAgain();
            await EnterTownMapAsync(loud, cp949, "/WorldMap/ChatRegion2/" + Town, Town);
            byte[] bad = cp949.GetBytes("나쁜말 방\0");
            await SendFrameAsync(loud, 11, [1, 0, 0, 0, 0x20, 0]);
            await ExpectAsync(loud, 11, 4, "words: site");
            await SendFrameAsync(loud, 11, [3, 0, 0, 0, 0, 4, 0, (byte)bad.Length, .. bad]);
            await ExpectCh0Async(loud, 3, 11, "words: leave the map");
            await ExpectAsync(loud, 10, 4, "words: reopen");
            await ExpectNoticeAsync(loud, Opened);
            await SendFrameAsync(loud, 0, [0x01, 0x00, 0x0B, 0x00]);
            await ExpectCh0Async(loud, 2, 11, "words: room opened");
            foreach (uint op in new uint[] { 0, 2, 3 }) await ExpectAsync(loud, 11, op, "words: room");
            var room = world.GetTownRooms(Town).Single(r => r.RoomId == 0x20);
            Assert(room.Title == "loudAv의 방", $"words: room opens with the default title (got '{room.Title}')");
            NoticeAgain();
            await SendFrameAsync(loud, 11, [4, 0, 0, 0, 3, .. bad]);
            await ExpectNoticeAsync(loud, Refused);
            Assert(room.Title == "loudAv의 방", "words: room keeps its title");

            // 주사위 방
            NoticeAgain();
            await Got(calm); // 거리를 떠난 사람 알림
            await EnterAgentAsync(calm, cp949, "/WorldMap/D1Region/D1_Ispin_1", "D1_Ispin_1");
            foreach (uint op in new uint[] { 200, 201, 204, 210 }) await ExpectAsync(calm, 10, op, "words: dice lobby");
            await SendFrameAsync(calm, 10, D1Create(cp949, "나쁜말", 4, 0, 9, null));
            foreach (uint op in new uint[] { 300, 304, 303 }) await ExpectAsync(calm, 10, op, "words: dice room");
            await ExpectNoticeAsync(calm, Opened);
            var dice = world.D1.Town("D1_Ispin_1").Values.Single();
            Assert(dice.Title == "주사위의 잔영", "words: dice room opens with the default title");
            NoticeAgain();
            byte[] option = cp949.GetBytes("또 나쁜말\0");
            await SendFrameAsync(calm, 10, [.. Req(302), 0x02, (byte)option.Length, .. option]);
            await ExpectNoticeAsync(calm, Refused);
            await ExpectAsync(calm, 10, 305, "words: dice options answered");
            Assert(dice.Title == "주사위의 잔영", "words: dice room keeps its title");

            await Apply();
            await SendFrameAsync(loud, 11, [4, 0, 0, 0, 3, .. bad]);
            await ExpectAsync(loud, 11, 1, "words: title change");
            Assert(room.Title == "나쁜말 방", "words: an empty list allows everything again");
        }
        finally
        {
            listener.Stop();
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 41. Word filter: matching, chat, memos, titles, avatar names, live list");
    }
}
