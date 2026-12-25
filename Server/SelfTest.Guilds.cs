using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 51. 기사단: 만들기와 비용, 초대·신청·수락·거절, 탈퇴·추방·위임·해산, 정원과 한도와 기한, 장소마다 단원 대화, 접속할 때 알림, 매니저, 아바타·계정 삭제
    private static async Task RunGuildTestAsync(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_guild_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            foreach (string bad in new[] { "", "가", "가나 다", "가나다라마바사아자차카", "abc!", "abcdefghijklmnopqrstu", "하이\n", "가나😀" }) Assert(Program.GuildNameProblem(bad) is not null, $"guild: bad name '{bad}'");
            foreach (string good in new[] { "여명", "가나다라마바사아자차", "abcdefghijklmnopqrst", "4LEAF단" }) Assert(Program.GuildNameProblem(good) is null, $"guild: good name '{good}'");
            Assert(string.Join('|', Program.SplitCp949("가나a다라", 5)) == "가나a|다라" && string.Join('|', Program.SplitCp949("a가나다", 4)) == "a가|나다" && Program.SplitCp949("", 5).Count == 0, "guild: lines are cut between letters");

            var repo = new GameRepository(db, path + ".key");
            var ids = new Dictionary<string, long>();
            void Make(string account, int slot, string name)
            {
                if (!repo.AccountExists(account)) repo.CreateAccount(account, "pw", "", Gender.Male, "", "");
                repo.CreateAvatar(account, (byte)slot, name);
                ids[name] = repo.GetAvatars(account).Single(a => a.Name == name).Id;
            }
            Make("bori", 1, "보리"); Make("narae", 1, "나래 별"); Make("daon", 1, "다온"); Make("daon", 2, "둘째"); Make("sol", 1, "솔");
            var now = DateTimeOffset.UtcNow;
            string In(string name) => repo.GuildColumns(ids[name])!.Value.Name;
            string Leader(string guild) => repo.ListGuilds().Single(g => g.Name == guild).Members.Single(m => m.Leader).Name;

            // 만들기: GP 를 내고, 모자라면 만들지 않는다
            uint gp = repo.GuildColumns(ids["보리"])!.Value.Gp;
            Assert(repo.CreateGuild(ids["보리"], "여명", (int)gp + 1, now).Answer.Contains("필요합니다") && In("보리") == "" && repo.ListGuilds().Count == 0, "guild: not enough GP");
            Assert(repo.CreateGuild(ids["보리"], "여명", 1000, now).Answer.StartsWith("여명 기사단을 만들었습니다. 1,000 GP") && repo.GuildColumns(ids["보리"]) is var made && made == ("여명", gp - 1000), "guild: made and paid");
            Assert(repo.GetPointLog(ids["보리"], null, null, 10, r => Program.PointReasonText(r, new ItemCatalog()))!.Entries[0].ToString() is var log && log.Contains("-1000") && log.Contains("기사단 만들기: 여명"), "guild: point log");
            Assert(repo.CreateGuild(ids["보리"], "다른이름", 0, now).Answer.StartsWith("이미 기사단에") && repo.CreateGuild(ids["솔"], "여명", 1000, now).Answer.StartsWith("이미 있는") && repo.GuildColumns(ids["솔"])!.Value.Gp == gp, "guild: one guild each, one name each, nothing paid");

            // 초대와 신청
            var invite = repo.InviteToGuild(ids["보리"], "나래 별", 30, now);
            Assert(invite.Tell.Single().AvatarId == ids["나래 별"] && invite.Tell[0].Text.Contains("/기사단수락 여명") && In("나래 별") == "", "guild: invited, not in yet");
            Assert(repo.InviteToGuild(ids["보리"], "나래 별", 30, now).Answer.StartsWith("이미 초대") && repo.InviteToGuild(ids["보리"], "없는이", 30, now).Answer.Contains("찾지 못했") && repo.InviteToGuild(ids["솔"], "다온", 30, now).Answer.Contains("들어 있지 않"), "guild: invitation refusals");
            Assert(repo.AnswerGuild(ids["솔"], "여명", true, 30, now).Answer.Contains("받은 초대가 없") && In("솔") == "", "guild: cannot accept someone else's invitation");
            Assert(repo.AnswerGuild(ids["나래 별"], "", true, 30, now).Say == "나래 별 님이 들어왔습니다." && In("나래 별") == "여명", "guild: the only invitation needs no name");
            var apply = repo.ApplyToGuild(ids["다온"], "여명", 30, now);
            Assert(apply.Tell.Single().AvatarId == ids["보리"] && In("다온") == "" && repo.ApplyToGuild(ids["다온"], "여명", 30, now).Answer.StartsWith("이미 신청"), "guild: applied");
            Assert(repo.AnswerGuild(ids["나래 별"], "다온", true, 30, now).Answer.StartsWith("단장만") && repo.AnswerGuild(ids["보리"], "솔", true, 30, now).Answer.Contains("신청이 없습니다") && In("다온") == "", "guild: only the leader, only applicants");
            Assert(repo.AnswerGuild(ids["보리"], "다온", false, 30, now).Tell.Single().AvatarId == ids["다온"] && In("다온") == "" && repo.AnswerGuild(ids["보리"], "다온", true, 30, now).Answer.StartsWith("받은 신청이 없"), "guild: declined");
            repo.ApplyToGuild(ids["다온"], "여명", 30, now);
            Assert(repo.InviteToGuild(ids["보리"], "다온", 2, now).Answer.Contains("2명까지") && repo.AnswerGuild(ids["보리"], "다온", true, 2, now).Answer.Contains("2명까지") && repo.ApplyToGuild(ids["솔"], "여명", 2, now).Answer.Contains("가득") && In("다온") == "", "guild: full");
            Assert(repo.InviteToGuild(ids["보리"], "다온", 30, now).Say is not null && In("다온") == "여명" && In("둘째") == "", "guild: inviting an applicant lets them in, one avatar only");
            repo.InviteToGuild(ids["보리"], "솔", 30, now.AddDays(-8));
            Assert(repo.GuildsWaiting(ids["솔"], now).Invites.Count == 0 && repo.AnswerGuild(ids["솔"], "여명", true, 30, now).Answer.StartsWith("받은 초대가 없"), "guild: invitations end after seven days");

            // 나가기, 내보내기, 넘기기, 해산
            Assert(repo.LeaveGuild(ids["보리"]).Answer.Contains("위임") && repo.ExpelFromGuild(ids["나래 별"], "다온").Answer.StartsWith("단장만") && repo.ExpelFromGuild(ids["보리"], "보리").Answer.StartsWith("자신은") && repo.ExpelFromGuild(ids["보리"], "솔").Answer.Contains("단원이 없"), "guild: refusals");
            Assert(repo.ExpelFromGuild(ids["보리"], "다온").Tell.Single().AvatarId == ids["다온"] && In("다온") == "", "guild: expelled");
            Assert(repo.HandOverGuild(ids["보리"], "나래 별").Say is not null && Leader("여명") == "나래 별" && repo.DisbandGuild(ids["보리"], "여명").Answer.StartsWith("단장만") && repo.LeaveGuild(ids["보리"]).Say is not null && In("보리") == "", "guild: handed over, then left");
            Assert(repo.DisbandGuild(ids["나래 별"], "").Answer.Contains("되돌릴 수 없") && repo.ListGuilds().Count == 1, "guild: disbanding needs the name");
            repo.InviteToGuild(ids["나래 별"], "솔", 30, now);
            Assert(repo.DisbandGuild(ids["나래 별"], "여명").Answer.StartsWith("여명 기사단을 해산") && In("나래 별") == "" && db.Query("SELECT 1 AS x FROM guild_members UNION ALL SELECT 1 FROM guild_requests;").Count == 0, "guild: disbanded with nothing left");
            for (int i = 0; i < 4; i++) { Make($"lord{i}", 1, $"영주{i}"); repo.CreateGuild(ids[$"영주{i}"], $"성{i}", 0, now); }
            Assert(Enumerable.Range(0, 4).Select(i => repo.ApplyToGuild(ids["솔"], $"성{i}", 30, now).Tell.Count).SequenceEqual([1, 1, 1, 0]), "guild: three applications at a time");

            // 아바타나 계정을 지우면 다음 단원이 단장이 되고, 아무도 없으면 기사단도 없어진다
            repo.CreateGuild(ids["둘째"], "새벽", 0, now);
            repo.InviteToGuild(ids["둘째"], "보리", 30, now); repo.AnswerGuild(ids["보리"], "새벽", true, 30, now.AddMinutes(1));
            repo.InviteToGuild(ids["둘째"], "나래 별", 30, now); repo.AnswerGuild(ids["나래 별"], "새벽", true, 30, now.AddMinutes(2));
            repo.DeleteAvatar(repo.GetAvatars("daon").Single(a => a.Name == "둘째"));
            Assert(Leader("새벽") == "보리", "guild: the oldest member takes over");
            repo.DeleteAccount("lord0");
            Assert(repo.ListGuilds().All(g => g.Name != "성0") && repo.GuildsWaiting(ids["솔"], now).Applied.Count == 2, "guild: gone with its last member");

            // ── 접속해서 ──
            var world = new WorldState { Repo = repo, Tuning = ServerTuning.Defaults with { StreakGp = 0, StreakFp = 0, MissionCount = 0 } };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            Task<AdminResponse> Do(AdminRequest r) => Program.HandleAdminAsync(r, config, repo, world);
            async Task<(TcpClient, NetworkStream)> Enter(string id)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"guild: login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"guild: avatar {id}");
                return (c, s);
            }
            async Task<string> Notice(NetworkStream s)
            {
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 1 && U32At(d, 4) == 3) return NoticeBody(d, cp949);
                }
            }
            // 이 글이 든 채팅 패킷이 올 때까지 읽는다
            async Task<(ushort Ch, byte[] Frame)> Line(NetworkStream s, string text)
            {
                byte[] words = [.. cp949.GetBytes(text), 0];
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch >= 10 && d.AsSpan().EndsWith(words)) return (ch, d);
                }
            }
            Task Street(NetworkStream s, string text) => SendFrameAsync(s, 10, [.. Req(0), .. cp949.GetBytes(text + "\0")]);

            repo.ApplyToGuild(ids["솔"], "새벽", 30, now);
            var (c1, bori) = await Enter("bori");
            var (c2, sol) = await Enter("sol");
            using var _1 = c1; using var _2 = c2;
            await EnterAgentAsync(bori, cp949, "/WorldMap/MainStreet", "MainStreet");
            Assert((await Notice(bori)).Contains("신청이 1건"), "guild: the leader hears about it at login");
            await EnterAgentAsync(sol, cp949, "/WorldMap/MainStreet/CardShop", "CardShop");
            await Street(bori, "/기사단");
            Assert((await Notice(bori)) is var mine && mine.StartsWith("새벽 기사단\n단장 보리, 단원 2/30명\n접속 중: 보리\n접속 안 함: 나래 별\n신청: 솔"), "guild: my guild");
            await Street(bori, "/단 아직 혼자");
            await Line(bori, "[기사단] 보리: 아직 혼자");
            await Street(bori, "/기사단 수락 솔");
            Assert(await Notice(bori) == "솔 님을 단원으로 받았습니다." && (await Notice(sol)).StartsWith("새벽 기사단에 들어갔습니다."), "guild: accepted, both told");
            Assert((await Line(sol, "님이 들어왔습니다.")).Ch == 10 && world.Sessions.Values.Single(s => s.AccountId == "sol").Avatar!.GuildName == "새벽", "guild: members see it, the session knows");
            db.Execute("INSERT INTO guild_dice (guild_id, month, wins, losses) SELECT id, ?, 5, 2 FROM guilds WHERE name = '새벽';", Program.MonthOf(DateTimeOffset.UtcNow));
            await Street(bori, "/기사단순위");
            Assert((await Notice(bori)).StartsWith("이번 달 기사단 순위\n1위 새벽 5승 2패\n단원이"), "guild: ranks in chat");
            await Street(bori, "/기사단");
            Assert((await Notice(bori)).EndsWith("이번 달 주사위 1위 (5승 2패)\n명령은 /기사단도움말"), "guild: our rank");
            await Street(bori, "/기사단원 모집해요");
            await Line(bori, "/기사단원 모집해요");
            await Street(bori, "/기사단 뭐지");
            Assert((await Notice(bori)).StartsWith("/기사단목록"), "guild: usage");

            // 대화 금지와 금칙어
            var talker = world.Sessions.Values.Single(s => s.AccountId == "bori");
            Volatile.Write(ref talker.MutedUntil, AdminAccount.Forever.ToUnixTimeSeconds());
            await Street(bori, "/단 막힌 말");
            Assert(!(await Notice(bori)).Contains("막힌"), "guild: muted");
            Volatile.Write(ref talker.MutedUntil, 0);
            world.Words = new WordFilter(["나쁜말"]);
            await Street(bori, "/단 나쁜말");
            Assert((await Notice(bori)).StartsWith("쓸 수 없는 말"), "guild: blocked word");
            await Street(bori, "/단 가나다라마바사아자차카타파하가나다라마바사아자차카타파하");
            var first = await Line(sol, "[기사단] 보리: 가나다라마바사아자차카타파하가나다라마바사아"); // 앞의 두 글은 오지 않았어야 한다. 60바이트에서 나뉜다
            Assert(first.Frame.Length <= 8 + Program.ChatBytes + 1 && (await Line(sol, "[기사단] 자차카타파하")).Ch == 10, "guild: long lines are split");

            // 장소마다: 서버가 돌려주는 자신의 보통 채팅과 똑같은 패킷이어야 클라가 바르게 그린다
            var me = world.Sessions.Values.Single(s => s.AccountId == "sol");
            async Task Same(string place, ushort ch, byte[] head)
            {
                await SendFrameAsync(sol, ch, [.. head, .. cp949.GetBytes("같은 글\0")]);
                var own = await Line(sol, "같은 글");
                await Program.SendOwnLineAsync(me, "같은 글", world);
                var sent = await Line(sol, "같은 글");
                Assert(own.Ch == sent.Ch && own.Frame.AsSpan().SequenceEqual(sent.Frame), $"guild: line in {place} ({Convert.ToHexString(own.Frame)} / {Convert.ToHexString(sent.Frame)})");
            }
            async Task Room(uint reopen)
            {
                await Reopen(3);
                await Reopen(0);
                async Task Reopen(byte closed)
                {
                    while (true)
                    {
                        var (ch, d) = await RecvFrameAsync(sol);
                        if (closed == 3 ? ch == 0 && d[0] == 3 && d[2] == 11 : ch == 10 && U32At(d, 0) == reopen) return;
                    }
                }
                await SendFrameAsync(sol, 0, [0x01, 0x00, 0x0B, 0x00]);
            }
            await Same("CardShop", 10, Req(0));
            foreach (var (where, agent) in new[] { ("/WorldMap/MainStreet/DressShop", "DressShop"), ("/WorldMap/MainStreet/EventHall", "EventHall"), ("/WorldMap/MainStreet/Office", "Office"), ("/WorldMap/ChatRegion", "ChatRegion"), ("/WorldMap/KnightsRegion", "KnightsRegion"), ("/WorldMap/D1Region", "D1Region") })
            {
                await Go(where, agent);
                await Same(agent, 10, Req(0));
            }
            async Task Go(string where, string agent)
            {
                await SendFrameAsync(sol, 2, [0, 0, 0, 0, 0, 0, 0, 0, .. cp949.GetBytes(where + "\0")]);
                while (await RecvFrameAsync(sol) is var (ch, _) && ch != 2) { }
                await SendFrameAsync(sol, 0, [0x01, 0x00, 0x0A, 0x00]);
                while (await RecvFrameAsync(sol) is var (ch, d) && !(ch == 0 && d[0] == 2 && d[2] == 10)) { }
                Assert(me.CurrentAgent == agent, $"guild: go to {agent}");
            }
            await Go("/WorldMap/D1Region/D1_Ispin_1", "D1_Ispin_1");
            await Same("dice lobby", 10, Req(202));
            await SendFrameAsync(sol, 10, [.. Req(201), 3, (byte)'a', (byte)'b', 0, 197, 0, 0, 0, 0, 4, 0, 0]);
            for (int i = 0; me.D1Room is null && i < 100; i++) await Task.Delay(20);
            Assert(me.D1Room is not null, "guild: dice room");
            await Same("dice room", 10, Req(304));
            await Go("/WorldMap/ChatRegion/CT_Snow01", "CT_Snow01");
            await SendFrameAsync(sol, 0, [0x01, 0x00, 0x0B, 0x00]);
            await Same("town map", 11, Req(4));
            await SendFrameAsync(sol, 11, [0, 0, 0, 0, 99, 0]);
            await Room(4);
            await Same("town room", 11, [.. Req(1), 1]);
            foreach (var (hall, room, open) in new[] { ("SpeechHall", (byte)1, 0u), ("SeminarHall", (byte)0, 1u) })
            {
                await Go("/WorldMap/MainStreet/EventHall/" + hall, hall);
                await SendFrameAsync(sol, 0, [0x01, 0x00, 0x0B, 0x00]);
                await Same(hall + " lobby", 11, Ch11(1));
                await SendFrameAsync(sol, 11, Ch11(0, room));
                await Room(open);
                await Same(hall + " room", 11, [.. Ch11(0, 1)]);
            }
            await Go("/WorldMap", "WorldMap");
            await Program.SendOwnLineAsync(me, "월드맵", world); // 채팅 칸이 없다. 아래에서 다음 안내가 바로 오는지로 확인한다

            // 매니저
            var seen = (await Do(new("guilds"))).Guilds!.Single(g => g.Name == "새벽");
            Assert(seen.Members.Select(m => (m.Name, m.Leader, m.Online)).SequenceEqual([("보리", true, true), ("솔", false, true), ("나래 별", false, false)]), "guild: manager list");
            Assert(seen is { ThisMonth: { Rank: 1, Wins: 5, Losses: 2 }, LastMonth: null }, "guild: manager ranks");
            Assert(!(await Do(new("renameGuild") { GuildId = seen.Id, Text = "성1" })).Ok && !(await Do(new("renameGuild") { GuildId = seen.Id, Text = "빈 칸" })).Ok && (await Do(new("renameGuild") { GuildId = seen.Id, Text = "노을" })).Ok
                && In("솔") == "노을" && me.Avatar!.GuildName == "노을", "guild: renamed by the manager");
            await Line(bori, "바꿨습니다.");
            Assert((await Do(new("setGuildLeader") { GuildId = seen.Id, AvatarId = ids["나래 별"] })).Ok && Leader("노을") == "나래 별" && !(await Do(new("setGuildLeader") { GuildId = seen.Id, AvatarId = ids["나래 별"] })).Ok, "guild: leader set by the manager");
            Assert((await Do(new("removeGuildMember") { GuildId = seen.Id, AvatarId = ids["솔"] })).Ok && In("솔") == "" && !(await Do(new("removeGuildMember") { GuildId = seen.Id, AvatarId = ids["솔"] })).Ok, "guild: removed by the manager");
            while (await RecvFrameAsync(sol) is var (ch, d) && !(ch == 1 && U32At(d, 4) == 3))
                Assert(d.AsSpan().IndexOf(cp949.GetBytes("월드맵")) < 0, "guild: no chat line on the world map");
            Assert((await Do(new("deleteGuild") { GuildId = seen.Id })).Ok && In("보리") == "" && !(await Do(new("deleteGuild") { GuildId = seen.Id })).Ok, "guild: disbanded by the manager");
            while (!(await Notice(bori)).Contains("해산")) { }
            Assert(repo.ListActions(null).Select(a => (a.Cmd, a.Account)).SequenceEqual([("deleteGuild", ""), ("removeGuildMember", "sol"), ("setGuildLeader", "narae"), ("renameGuild", "")]), "guild: action log");

            // 채팅으로 만들기: 비용을 접속 중인 아바타에서도 뺀다
            world.Tuning = world.Tuning with { GuildCost = 700 };
            uint had = talker.Avatar!.Gp;
            await Street(bori, "/기사단만들기 나쁜말단");
            Assert((await Notice(bori)).StartsWith("이름에 쓸 수 없는"), "guild: blocked name");
            await Street(bori, "/기사단만들기 샛별");
            Assert((await Notice(bori)).StartsWith("샛별 기사단을 만들었습니다. 700 GP") && talker.Avatar!.Gp == had - 700 && talker.Avatar.GuildName == "샛별", "guild: made in chat");
        }
        finally
        {
            listener.Stop();
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 51. Guilds: cost, invitations and applications, leaving and disbanding, limits, lines in every place, login news, manager, successors");
    }
}
