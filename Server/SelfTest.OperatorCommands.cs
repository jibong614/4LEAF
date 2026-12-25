using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 50. 게임 안 운영자 명령: 권한, 이름과 기간 읽기, 전체 공지, 대화 금지와 해제, 접속 끊기, 자신과 다른 운영자 제외, 한 사람이 남는 조치 기록
    private static async Task RunOperatorCommandTestAsync(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_opcmd_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            foreach (var (term, minutes) in new (string, int?)[] { ("30분", 30), ("2시간", 120), ("3일", 4320), ("무기한", null) })
                Assert(Program.TryMuteTerm(term, out int? got) && got == minutes, $"operator: term {term}");
            foreach (string term in new[] { "", "분", "30", "-1분", "1.5시간", "9999999일", "삼일", "30 분" }) Assert(!Program.TryMuteTerm(term, out _), $"operator: bad term '{term}'");

            var repo = new GameRepository(db, path + ".key");
            foreach (var (id, name) in new[] { ("boss", "bossAv"), ("chief", "chiefAv"), ("loud", "나쁜 사람"), ("away", "awayAv") })
            {
                repo.CreateAccount(id, "pw", "", Gender.Male, "", "");
                repo.CreateAvatar(id, 1, name);
            }
            var world = new WorldState { Repo = repo, Operators = new(StringComparer.OrdinalIgnoreCase) { "BOSS", "chief" } };
            async Task<(TcpClient, NetworkStream)> Enter(string id)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"operator: login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"operator: avatar {id}");
                await EnterAgentAsync(s, cp949, "/WorldMap/MainStreet", "MainStreet");
                return (c, s);
            }
            // 다음 안내 창. 앞서 남의 채팅이 오면 그 글을 돌려준다
            async Task<string> Next(NetworkStream s)
            {
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 10 && U32At(d, 0) == 5) return "채팅:" + ReadCString(d, 8, 99, cp949);
                    if (ch == 1 && U32At(d, 4) == 3) return NoticeBody(d, cp949);
                    if (ch == 1 && U32At(d, 4) == 2) return "끊김";
                }
            }
            async Task<string> Say(NetworkStream s, string text)
            {
                await SendFrameAsync(s, 10, [.. Req(0), .. cp949.GetBytes(text + "\0")]);
                return await Next(s);
            }

            var (c1, boss) = await Enter("boss");
            var (c2, loud) = await Enter("loud");
            using var _1 = c1; using var _2 = c2;

            // 운영자가 아니면 아무 일도 없고, 명령은 다른 사람에게 보이지 않는다
            foreach (string text in new[] { "/운영자", "/전체공지 속임수", "/접속끊기 bossAv", "/대화금지 bossAv 1일", "/대화해제 bossAv" })
                Assert((await Say(loud, text)).StartsWith("운영자만"), $"operator: refused {text}");
            Assert(repo.ListActions(null).Count == 0 && world.Sessions.Count == 2, "operator: nothing done by a player");

            Assert((await Say(boss, "/운영자")).StartsWith("/전체공지 내용\n") && (await Say(boss, "/전체공지")).Contains("처럼") && (await Say(boss, "/대화금지")).Contains("처럼"), "operator: usage");
            Assert(await Say(boss, "/전체공지사항") == "채팅:/전체공지사항" && await Next(loud) == "채팅:/전체공지사항", "operator: other words are chat, and nothing earlier was shown");
            Assert(await Say(boss, "/전체공지  곧 이벤트를 시작합니다") == "곧 이벤트를 시작합니다" && await Next(loud) == "곧 이벤트를 시작합니다", "operator: notice to everyone");

            // 이름에 공백이 있어도 되고, 기간이 틀리면 하지 않는다
            Assert((await Say(boss, "/대화금지 없는사람 30분")).Contains("찾지 못했습니다") && (await Say(boss, "/대화금지 나쁜 사람 삼일")).StartsWith("기간은")
                && (await Say(boss, "/대화금지 나쁜 사람 0분")).StartsWith("금지 기간은") && world.Sessions.Values.All(s => s.MutedUntil == 0), "operator: bad name or term");
            long Until() => world.Sessions.Values.Single(s => s.AccountId == "loud").MutedUntil - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Assert((await Say(boss, "/대화금지 나쁜 사람 30분")).StartsWith("나쁜 사람: 'loud' 의 대화를 금지했습니다(") && Math.Abs(Until() - 1800) < 30, "operator: mute for 30 minutes");
            Assert((await Next(loud)).Length > 0 && (await Say(loud, "들려요?")) is var told && !told.StartsWith("채팅:"), "operator: the muted player is told");
            Assert((await Say(boss, "/대화금지 loud")).Contains("금지했습니다") && Math.Abs(Until() - 3600) < 30, "operator: account ID, one hour by default");
            Assert((await Say(boss, "/대화해제 나쁜 사람")).EndsWith("풀었습니다.") && Until() < 0, "operator: unmute");
            Assert((await Say(boss, "/대화금지 awayAv 무기한")).Contains("무기한"), "operator: mute someone offline");

            Assert((await Say(boss, "/접속끊기 bossAv")).StartsWith("자신에게는") && (await Say(boss, "/대화금지 boss")).StartsWith("자신에게는")
                && (await Say(boss, "/접속끊기 chiefAv")).StartsWith("다른 운영자") && (await Say(boss, "/접속끊기 awayAv")).EndsWith("접속 중이 아닙니다."), "operator: not oneself, not another operator, not offline");
            Assert(await Say(boss, "/접속끊기 나쁜 사람") == "나쁜 사람 님의 접속을 끊었습니다.", "operator: kick");
            for (string last = ""; last != "끊김";) last = await Next(loud);
            Assert(world.Sessions.Values.All(s => s.AccountId != "loud"), "operator: kicked player is gone");

            // 조치 기록: 성공한 것만, 한 사람과 함께. 매니저에서 한 일과 구분된다
            var log = repo.ListActions(null);
            Assert(string.Join(' ', log.Select(a => a.Cmd)) == "kick mute unmute mute mute notice" && log.All(a => a.Actor == "boss" && a.By == "boss"), "operator: action log");
            Assert(log[0] is { Account: "loud", Text: "접속을 끊었습니다. 아바타: 나쁜 사람" } && log[^1].Text.EndsWith("내용: 곧 이벤트를 시작합니다"), "operator: action text");
            Assert((await Program.HandleAdminAsync(new("unmute") { Account = "away" }, new ServerConfig(IPAddress.Loopback, 33000, path, "."), repo, world)).Ok
                && repo.ListActions(null)[0] is { Actor: "", By: "매니저", Account: "away" }, "operator: from the manager");
            db.Execute("UPDATE operator_actions SET actor = 'chief' WHERE id = ?;", log[0].Id);
            Assert(repo.ListActions(null).Single(a => a.Id == log[0].Id).Text == "", "operator: changing who did it breaks the text");

            // 운영자에서 빠지면 접속 중이어도 바로 막힌다
            world.Operators = new(StringComparer.OrdinalIgnoreCase);
            Assert((await Say(boss, "/전체공지 아직 되나요")).StartsWith("운영자만"), "operator: revoked");
        }
        finally
        {
            listener.Stop();
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 50. In-game operator commands: operators only, notice, mute with terms, unmute, kick, not on oneself or operators, logged with who did it");
    }
}
