using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 55. 월간 순위 보상: 받을 사람, 한 달에 한 번, 꺼져 있던 달, 끈 달, 접속 중·접속하지 않은 사람에게 알림, /순위 지난달
    private static async Task RunDicePrizeTestAsync(Encoding cp949, ItemCatalog catalog)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_prize_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        var clients = new List<TcpClient>();
        try
        {
            var repo = new GameRepository(db, path + ".key");
            var ids = new Dictionary<string, long>();
            foreach (var (id, name) in new[] { ("a", "가람"), ("b", "나래 별"), ("c", "다온"), ("d", "라온"), ("e", "마루") })
            {
                repo.CreateAccount(id, "pw", "", Gender.Male, "", "");
                ids[id] = repo.CreateAvatar(id, 1, name).Id;
            }
            ids["a2"] = repo.CreateAvatar("a", 2, "가람둘").Id;
            uint Gp(string who) => Convert.ToUInt32(db.Query("SELECT gp FROM avatars WHERE id = ?;", ids[who]).Single()["gp"]);
            void Record(string who, string month, int wins, int losses, int bots = 0)
                => db.Execute("INSERT INTO dice_records (avatar_id, month, wins, losses, bot_wins, last_at) VALUES (?, ?, ?, ?, ?, 1);", ids[who], month, wins, losses, bots);
            var tuning = ServerTuning.Defaults with { StreakGp = 0, StreakFp = 0, MissionCount = 0, ExpPerMinute = 0 };
            string Pay(string month, ServerTuning? t = null) => string.Join(' ', repo.PayDiceMonths(month, t ?? tuning).Select(p => $"{p.Month}:{p.Rank}{p.Name}+{p.Gp}"));

            Assert(Program.AddMonths("2026-12", 1) == "2027-01" && Program.AddMonths("2026-01", -1) == "2025-12", "prizes: months");
            // 처음 켠 달의 앞 달은 전적이 있어도 주지 않는다
            Record("a", "2026-09", 9, 0);
            Assert(Pay("2026-10") == "" && Pay("2026-10") == "" && Gp("a") == Gp("b"), "prizes: nothing for months before the feature");

            // 10월: a 의 두 아바타가 1·2위, b 3위, c 는 4위. 한 계정은 높은 순위 하나만
            Record("a", "2026-10", 9, 1); Record("a2", "2026-10", 8, 1); Record("b", "2026-10", 6, 1); Record("c", "2026-10", 5, 1); Record("d", "2026-10", 0, 0, bots: 50);
            uint before = Gp("a"), second = Gp("a2");
            Assert(Pay("2026-11") == "2026-10:1가람+5000 2026-10:3나래 별+1000" && Gp("a") == before + 5_000 && Gp("a2") == second && Pay("2026-11") == "", "prizes: once a month, once per account");
            Assert(string.Join('|', repo.GetPointLog(ids["a"], null, null, 5, r => Program.PointReasonText(r, catalog))!.Entries).Contains("주사위 월간 순위 1위 (2026-10)"), "prizes: point log");

            // 11월: 공동 1위는 둘 다 받고 다음은 3위, 판 수가 모자라거나 한 번도 못 이기면 받지 못한다. 서버가 꺼져 있어 1월에 켠 경우 12월까지 함께 준다
            Record("a", "2026-11", 5, 1); Record("b", "2026-11", 5, 1); Record("c", "2026-11", 4, 0);
            Record("d", "2026-12", 0, 9); Record("e", "2026-12", 7, 7);
            Assert(Pay("2027-01") == "2026-11:1가람+5000 2026-11:1나래 별+5000 2026-12:1마루+5000", "prizes: ties, too few games, no win, the server was off");

            // 끈 달은 나중에 켜도 주지 않는다. GP 가 가득 차면 들어가는 만큼만
            Record("a", "2027-01", 9, 0); Record("b", "2027-02", 9, 0);
            Assert(Pay("2027-02", tuning with { DicePrize1 = 0, DicePrize2 = 0, DicePrize3 = 0 }) == "" && Pay("2027-02") == "", "prizes: turned off");
            db.Execute("UPDATE avatars SET gp = ? WHERE id = ?;", 2_000_000_000 - 70, ids["b"]);
            Assert(Pay("2027-03") == "2027-02:1나래 별+70" && Pay("2026-05") == "", "prizes: GP limit, the clock went back");

            // 채팅 명령
            var now = new DateTimeOffset(2026, 11, 30, 14, 59, 0, TimeSpan.Zero); // 한국 시각 11월의 마지막 1분
            var av = repo.GetAvatars("a")[0];
            Assert(Program.DiceRecordLines("/순위 지난 달", av, repo, now, tuning)!.SequenceEqual(["[지난달 순위] 사람과 한 판의 승수로 정합니다.", "1위 가람 9승 1패 (+5,000 GP)", "2위 가람둘 8승 1패", "3위 나래 별 6승 1패 (+1,000 GP)", "4위 다온 5승 1패"]), "prizes: /순위 지난달");
            var month = Program.DiceRecordLines("/순위 이번달", av, repo, now, tuning)!;
            Assert(month.Count == 6 && month[^2] == "[보상] 1위 5,000, 2위 3,000, 3위 1,000 GP" && month[^1].Contains("5판 이상") && Program.DiceRecordLines("/순위 이번달", av, repo, now, tuning with { DicePrize1 = 0, DicePrize2 = 0, DicePrize3 = 0 })!.Count == 4, "prizes: the rule under /순위 이번달");

            // ── 접속해서 ── a 는 거리에 있어 채팅 줄로, b 는 월드맵에 있어 다음 화면의 창에서, c 는 다음 접속에서 안다
            db.Execute("DELETE FROM dice_prizes;"); db.Execute("DELETE FROM dice_records;"); db.Execute("DELETE FROM dice_month_ends;");
            var world = new WorldState { Repo = repo, Catalog = catalog, Tuning = tuning };
            async Task<NetworkStream> Enter(string id, string where)
            {
                var c = new TcpClient();
                clients.Add(c);
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"prizes: login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"prizes: avatar {id}");
                await Go(s, where);
                return s;
            }
            async Task Go(NetworkStream s, string where)
            {
                await SendFrameAsync(s, 2, [0, 0, 0, 0, 0, 0, 0, 0, .. cp949.GetBytes(where + "\0")]);
                while (await RecvFrameAsync(s) is var (ch, _) && ch != 2) { }
                await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]);
            }
            async Task<string> Told(NetworkStream s) // 창이면 "제목|글", 채팅 줄이면 글
            {
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 1 && U32At(d, 4) == 3) return ReadCString(d, 9, d[8], cp949) + "|" + NoticeBody(d, cp949);
                    if (ch == 10 && d.Length > 9 && cp949.GetString(d, 8, d.Length - 9) is var text && text.StartsWith("[순위")) return text;
                }
            }
            var utc = new DateTimeOffset(2027, 3, 31, 14, 0, 0, TimeSpan.Zero);
            Program.TickDicePrizes(world, utc);
            Record("a", "2027-03", 9, 0); Record("b", "2027-03", 8, 0); Record("c", "2027-03", 7, 0);
            db.Execute("UPDATE avatars SET gp = 100 WHERE account_id IN ('a', 'b', 'c');");
            var a = await Enter("a", "/WorldMap/MainStreet");
            var b = await Enter("b", "/WorldMap");
            var (me, them) = (world.Sessions.Values.Single(x => x.AccountId == "a"), world.Sessions.Values.Single(x => x.AccountId == "b"));
            for (int i = 0; i < 100 && (me.PrizesWaiting || them.PrizesWaiting); i++) await Task.Delay(20); // 첫 화면을 다 열 때까지
            Program.TickDicePrizes(world, utc.AddMinutes(60).AddSeconds(30)); // 한국 시각 4월 1일 0시 0분 30초
            Assert(Gp("a") == 100, "prizes: not in the first minute");
            Program.TickDicePrizes(world, utc.AddMinutes(61)); Program.TickDicePrizes(world, utc.AddMinutes(62));
            Assert(Gp("a") == 5_100 && Gp("b") == 3_100 && Gp("c") == 1_100 && me.Avatar!.Gp == 5_100 && them.Avatar!.Gp == 3_100, "prizes: paid when the month changes");
            Assert(await Told(a) == "[순위 보상] 3월 주사위 순위 1위로 5,000 GP를 받았습니다.", "prizes: a chat line");
            for (int i = 0; i < 100 && !them.PrizesWaiting; i++) await Task.Delay(20);
            await Go(b, "/WorldMap/MainStreet");
            Assert(await Told(b) == "순위 보상|3월 주사위 순위 2위로 3,000 GP를 받았습니다.", "prizes: told at the next screen");
            var c3 = await Enter("c", "/WorldMap");
            Assert(await Told(c3) == "순위 보상|3월 주사위 순위 3위로 1,000 GP를 받았습니다.", "prizes: told at the next login");
            for (int i = 0; i < 100 && db.Query("SELECT 1 AS x FROM dice_prizes WHERE told = 0;").Count > 0; i++) await Task.Delay(20);
            Assert(ids.Values.All(id => repo.TakeUntoldDicePrizes(id).Count == 0), "prizes: told once");
            repo.DeleteAccount("c");
            Assert(db.Query("SELECT 1 AS x FROM dice_prizes;").Count == 2, "prizes: go with the avatar");
        }
        finally
        {
            foreach (var c in clients) c.Dispose();
            listener.Stop();
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 55. Monthly dice prizes: who gets them, once per month and account, missed and disabled months, told once, /순위 지난달");
    }
}
