using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    /// <summary>안내 창 푸시(Ch1 op3)의 본문. 창을 넓히려고 첫 줄 끝에 채운 빈칸은 뺀다.</summary>
    private static string NoticeBody(byte[] d, Encoding cp949)
    {
        string body = ReadCString(d, 9 + d[8] + 1, 1200, cp949);
        int end = body.IndexOf('\n');
        return end < 0 ? body : body[..end].TrimEnd(' ') + body[end..];
    }

    /// <summary>귓속말을 받을 계정이 수신거부하면 보낸 사람에게만 안내가 오는지. 장소마다의 2인 시험이 부른다. 받는 쪽에 아무것도 가지 않은 것은 그 시험의 다음 확인이 본다.</summary>
    private static async Task ExpectWhisperRefusedAsync(NetworkStream s, WorldState world, string account, string receiver, ushort ch, byte[] whisper)
    {
        var repo = world.Repo!;
        var session = world.Sessions.Values.Single(x => x.AccountId == account);
        string name = session.Avatar!.Name;
        Assert(repo.Refuse(receiver, name, DateTimeOffset.UtcNow).Contains("받지 않습니다"), $"refuse {name}");
        session.WordNoticeAt = 0;
        await SendFrameAsync(s, ch, whisper);
        var (c, p) = await RecvFrameAsync(s);
        Assert(c == 1 && U32At(p, 4) == 3 && NoticeBody(p, Encoding.GetEncoding(949)) == "상대가 귓속말을 받지 않습니다.", $"whisper refused in {session.CurrentAgent} (got ch={c} op={U32At(p, 0)})");
        session.WordNoticeAt = 0;
        Assert(repo.StopRefusing(receiver, name).Contains("풀었습니다"), $"stop refusing {name}");
    }

    // 52. 친구와 수신거부: 추가·삭제·한도, 접속 알림과 위치, 쪽지·친구 찾기·회원 검색·기사단 초대 거부, 계정 단위, 이름 변경과 삭제. 귓속말은 장소마다의 2인 시험이 본다
    private static async Task RunFriendTestAsync(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_friend_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        var clients = new List<TcpClient>();
        try
        {
            var repo = new GameRepository(db, path + ".key");
            void Make(string account, int slot, string name)
            {
                if (!repo.AccountExists(account)) repo.CreateAccount(account, "pw", "", Gender.Male, "", "");
                repo.CreateAvatar(account, (byte)slot, name);
            }
            AvatarRecord Avatar(string account, string name) => repo.GetAvatars(account).Single(a => a.Name == name);
            Make("bori", 1, "보리"); Make("narae", 1, "나래 별"); Make("daon", 1, "다온"); Make("daon", 2, "둘째"); Make("sol", 1, "솔");
            var now = DateTimeOffset.UtcNow;
            string Names(string account) => string.Join(',', repo.Friends(account).Select(f => f.Name + (f.Hidden ? "*" : "")));

            // 추가와 삭제
            var added = repo.AddFriend("bori", "보리", "나래 별", now);
            Assert(added.Answer.StartsWith("나래 별 님을 친구로") && added.Tell == Avatar("narae", "나래 별").Id && added.Line == "보리 님이 친구로 추가했습니다.", "friends: added, told");
            Assert(repo.AddFriend("BORI", "보리", "나래 별", now).Answer.Contains("이미 친구") && repo.AddFriend("bori", "보리", "보리", now).Answer.StartsWith("내 아바타") && repo.AddFriend("bori", "보리", "없는이", now).Answer.Contains("찾지 못했") && repo.AddFriend("bori", "보리", "narae", now).Answer.Contains("찾지 못했") && repo.AddFriend("bori", "보리", "", now).Tell == 0, "friends: refused adds; a login id is not a name");
            repo.AddFriend("bori", "보리", "다온", now.AddSeconds(1)); repo.AddFriend("bori", "보리", "둘째", now.AddSeconds(2));
            Assert(Names("bori") == "나래 별,다온,둘째" && Names("narae") == "" && repo.RemoveFriend("bori", "다온").Contains("뺐습니다") && repo.RemoveFriend("bori", "다온").Contains("없는 이름") && Names("bori") == "나래 별,둘째", "friends: one-sided list");
            for (int i = 0; i < GameRepository.MaxFriends; i++) Make($"many{i}", 1, $"여럿{i}");
            Assert(Enumerable.Range(0, GameRepository.MaxFriends).Count(i => repo.AddFriend("sol", "솔", $"여럿{i}", now).Tell != 0) == GameRepository.MaxFriends && repo.AddFriend("sol", "솔", "보리", now).Answer.Contains("50명까지"), "friends: limit");

            // 수신거부는 상대 계정 전체에 걸리고, 목록에는 적은 이름만 보인다
            Assert(repo.Refuse("daon", "보리", now).StartsWith("보리 님의 쪽지") && repo.IsRefused("DAON", "Bori") && !repo.IsRefused("bori", "daon"), "refusals: one way");
            Assert(Names("bori") == "나래 별,둘째*" && repo.FriendOwners(Avatar("daon", "둘째").Id, "daon").Count == 0 && repo.FriendOwners(Avatar("narae", "나래 별").Id, "narae").Single() == "bori", "refusals: online state is hidden");
            Assert(repo.AddFriend("bori", "보리", "다온", now) is { Tell: 0 } quiet && quiet.Answer.Contains("친구로 추가"), "refusals: no news to the one who refused");
            Assert(repo.Refuse("bori", "다온", now).Contains("친구 목록에서도") && Names("bori") == "나래 별,둘째*" && string.Join(',', repo.Refusals("bori")) == "다온" && repo.IsRefused("bori", "daon"), "refusals: leaves the friend list, shows one name only");
            Assert(repo.AddFriend("bori", "보리", "다온", now).Answer.StartsWith("수신거부한 사람") && repo.Refuse("bori", "다온", now).Contains("이미") && repo.Refuse("bori", "보리", now).StartsWith("내 아바타") && repo.StopRefusing("bori", "둘째").Contains("없는 이름"), "refusals: answers do not tie avatars together");
            Assert(repo.RenameAvatar(Avatar("daon", "다온"), "새다온") && repo.Refusals("bori").Single() == "새다온", "refusals: follow a new name");
            repo.DeleteAvatar(Avatar("daon", "새다온"));
            Assert(repo.IsRefused("bori", "daon") && repo.StopRefusing("bori", "새다온").Contains("풀었습니다") && !repo.IsRefused("bori", "daon"), "refusals: stay after the avatar is deleted, and can be lifted");
            repo.DeleteAvatar(Avatar("daon", "둘째"));
            Assert(Names("bori") == "나래 별", "friends: a deleted avatar leaves the list");
            repo.DeleteAccount("daon");
            Assert(!repo.IsRefused("daon", "bori") && db.Query("SELECT 1 AS x FROM refusals;").Count == 0, "refusals: go with the account");

            // 기사단 초대
            repo.CreateGuild(Avatar("bori", "보리").Id, "여명", 0, now);
            repo.Refuse("sol", "보리", now);
            Assert(repo.InviteToGuild(Avatar("bori", "보리").Id, "솔", 30, now) is { Tell.Count: 0 } no && no.Answer.Contains("받지 않습니다"), "refusals: guild invitation");
            repo.StopRefusing("sol", "보리");

            // ── 접속해서 ──
            var world = new WorldState { Repo = repo, AttendanceFp = 0, Tuning = ServerTuning.Defaults with { StreakGp = 0, StreakFp = 0, MissionCount = 0 } };
            async Task<NetworkStream> Enter(string id)
            {
                var c = new TcpClient();
                clients.Add(c);
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"friends: login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"friends: avatar {id}");
                return s;
            }
            async Task<string> Notice(NetworkStream s)
            {
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 1 && U32At(d, 4) == 3) return NoticeBody(d, cp949);
                }
            }
            // 다음 채팅 줄(메인 거리)
            async Task<string> Line(NetworkStream s)
            {
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 10 && d.Length > 9 && cp949.GetString(d, 8, d.Length - 9) is var text && (text.Contains("친구") || text.StartsWith('/') || text.StartsWith("끝"))) return text;
                }
            }
            Task Street(NetworkStream s, string text) => SendFrameAsync(s, 10, [.. Req(0), .. cp949.GetBytes(text + "\0")]);
            async Task<string> Ask(NetworkStream s, string text) { await Street(s, text); return await Notice(s); }

            var bori = await Enter("bori");
            await EnterAgentAsync(bori, cp949, "/WorldMap/MainStreet", "MainStreet");
            Assert(await Ask(bori, "/친구") == "친구 1명, 접속 중 0명\n접속 안 함: 나래 별\n명령은 /친구도움말", "friends: list, nobody online");
            var narae = await Enter("narae");
            await EnterAgentAsync(narae, cp949, "/WorldMap", "WorldMap");
            Assert(await Line(bori) == "[친구] 나래 별 님이 접속했습니다.", "friends: login news");
            Assert(await Ask(bori, "/친구") == "친구 1명, 접속 중 1명\n나래 별 : 상공\n명령은 /친구도움말", "friends: list with the place");
            await SendFrameAsync(narae, 2, [0, 0, 0, 0, 0, 0, 0, 0, .. cp949.GetBytes("/WorldMap/MainStreet\0")]);
            while (await RecvFrameAsync(narae) is var (ch, _) && ch != 2) { }
            await SendFrameAsync(narae, 0, [0x01, 0x00, 0x0A, 0x00]);
            Assert((await Ask(narae, "/친구 추가 보리")).StartsWith("보리 님을 친구로") && await Line(bori) == "[친구] 나래 별 님이 친구로 추가했습니다.", "friends: the other one hears of it");
            await Street(narae, "/친구야 안녕");
            Assert(await Line(narae) == "/친구야 안녕" && await Line(bori) == "/친구야 안녕" && (await Ask(narae, "/친구 뭐지")) == Program.FriendUsage && (await Ask(narae, "/친구도움말")) == Program.FriendUsage, "friends: ordinary words and usage");

            // 수신거부: 쪽지, 친구 찾기, 회원 검색의 접속 위치
            async Task<(uint Code, byte[] Data)> Ch3(NetworkStream s, byte op, byte[] data)
            {
                await SendFrameAsync(s, 3, [9, 0, 0, 0, op, 0, 0, 0, .. data]);
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 3) return (U32At(d, 4), d[8..]);
                }
            }
            async Task<(byte Kind, string Text)> Memo(NetworkStream s)
            {
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 1 && U32At(d, 4) == 5) return (d[24], ReadCString(d, 25, 100, cp949));
                }
            }
            byte[] To(string name, byte kind, string text) => [.. Pass16(cp949, name), kind, .. cp949.GetBytes(text + "\0")];
            Assert((await Ch3(narae, 5, cp949.GetBytes("보리"))).Code == 0, "friends: search before the refusal");
            Assert(await Ask(bori, "/수신거부") is var none && none.StartsWith("수신거부한 사람이 없습니다") && (await Ask(bori, "/수신거부 나래 별")).Contains("친구 목록에서도") && (await Ask(bori, "/수신거부")).StartsWith("수신거부한 사람 1명\n나래 별\n"), "refusals: in chat");
            Assert((await Ch3(narae, 6, To("보리", 1, "막힌 쪽지"))).Code == 0 && await Memo(narae) == (3, "- 상대가 쪽지를 받지 않습니다. -"), "refusals: memo");
            Assert((await Ch3(narae, 6, To("bori", 1, "막힌 쪽지"))).Code == 0 && (await Memo(narae)).Kind == 3 && (await Ch3(narae, 6, To("보리", 3, "- 자동 -"))).Code == 0, "refusals: memo by login id, automatic answers");
            Assert((await Ch3(narae, 5, cp949.GetBytes("보리"))).Code == 0x15, "refusals: friend search finds nobody");
            Assert((await Ch3(narae, 2, [.. Pass16(cp949, "보리"), 1])).Code == 0 && (await Ch3(narae, 5, cp949.GetBytes("보리"))) is { Code: 0 } at && at.Data[16] == 0 && at.Data[28] == 0, "refusals: member search shows no place");
            Assert(await Ask(narae, "/친구") == "친구 1명, 접속 중 0명\n접속 안 함: 보리\n명령은 /친구도움말", "refusals: shown as offline");
            await Street(bori, "끝");
            Assert(await Line(bori) == "끝", "refusals: nothing reached the one who refused");
            var sender = world.Sessions.Values.Single(x => x.AccountId == "narae");
            sender.IsOperator = true;
            Assert((await Ch3(narae, 6, To("보리", 1, "운영자 쪽지"))).Code == 0 && await Memo(bori) == (1, "운영자 쪽지"), "refusals: an operator gets through");
            sender.IsOperator = false;
            Assert((await Ask(bori, "/수신거부해제 나래 별")).Contains("풀었습니다") && (await Ch3(narae, 6, To("보리", 1, "다시"))).Code == 0 && await Memo(bori) == (1, "다시"), "refusals: lifted");
            await Street(bori, "/수신거부하지마");
            Assert(await Line(bori) == "/수신거부하지마", "refusals: ordinary words");

            // 접속하지 않은 사람에게 보내는 쪽지도 보관하지 않고, 5분 안에 다시 들어오면 알리지 않는다
            repo.Refuse("sol", "나래 별", now);
            Assert((await Ch3(narae, 6, To("솔", 1, "막힌 쪽지"))).Code == 0 && (await Memo(narae)).Kind == 3 && repo.GetKeptMemos("sol").Count == 0, "refusals: nothing is kept");
            repo.StopRefusing("sol", "나래 별");
            repo.AddFriend("bori", "보리", "나래 별", now);
            clients[1].Close();
            for (int i = 0; world.Sessions.Values.Any(x => x.AccountId == "narae") && i < 200; i++) await Task.Delay(10);
            narae = await Enter("narae");
            await EnterAgentAsync(narae, cp949, "/WorldMap/MainStreet", "MainStreet");
            await Street(narae, "끝1");
            Assert(await Line(bori) == "끝1", "friends: no news again within five minutes");
        }
        finally
        {
            foreach (var c in clients) c.Dispose();
            listener.Stop();
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 52. Friends: list, login news, places, limits; refused memos, searches and guild invitations, whole accounts, new names, deletions");
    }
}
