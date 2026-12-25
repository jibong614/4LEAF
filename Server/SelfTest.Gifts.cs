using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 54. GP 선물: 거절하는 경우, 하루 한도, 두 기록, 접속 중·접속하지 않은 동안의 알림, /송금
    private static async Task RunGiftTestAsync(Encoding cp949, ItemCatalog catalog)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_giftgp_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        var clients = new List<TcpClient>();
        try
        {
            var tuning = ServerTuning.Defaults with { StreakGp = 0, StreakFp = 0, MissionCount = 0, ExpPerMinute = 0 };
            var now = DateTimeOffset.UtcNow;
            var repo = new GameRepository(db, path + ".key");
            foreach (var (id, name) in new[] { ("bori", "보리"), ("narae", "나래 별"), ("sol", "솔") }) { repo.CreateAccount(id, "pw", "", Gender.Male, "", ""); repo.CreateAvatar(id, 1, name); }
            repo.CreateAvatar("bori", 2, "둘째");
            AvatarRecord Av(string id, int i = 0) => repo.GetAvatars(id)[i];
            void SetGp(string id, uint gp) => db.Execute("UPDATE avatars SET gp = ?, level = 3 WHERE account_id = ?;", gp, id);
            SetGp("bori", 50_000); SetGp("narae", 0); SetGp("sol", 50_000);
            GiftReply Send(string from, string to, long gp, DateTimeOffset? at = null, ServerTuning? t = null, bool op = false) => repo.SendGift(Av(from), to, gp, at ?? now, t ?? tuning, op);

            // 보내지 못하는 경우에는 아무것도 바뀌지 않는다
            Assert(Send("bori", "나래 별", 99).Answer.StartsWith("100 GP부터") && Send("bori", "나래 별", -500).Id == 0 && Send("bori", "없음", 100).Answer.Contains("찾지 못했") && Send("bori", "둘째", 100).Answer.StartsWith("내 아바타"), "gifts: refused");
            Assert(Send("bori", "나래 별", 100, t: tuning with { GiftDailyGp = 0 }).Id == 0 && Send("bori", "나래 별", 100, t: tuning with { GiftLevel = 4 }).Answer.Contains("레벨 4부터"), "gifts: turned off, level");
            Assert(Send("narae", "보리", 100).Answer.StartsWith("GP가 모자랍니다") && Send("bori", "나래 별", 10_001).Answer == "오늘은 10,000 GP까지 더 보낼 수 있습니다.", "gifts: balance, daily limit");
            repo.Refuse("narae", "보리", now);
            Assert(Send("bori", "나래 별", 100).Answer == "상대가 선물을 받지 않습니다." && Av("bori").Gp == 50_000 && Av("narae").Gp == 0, "gifts: refusal, nothing moved");
            Assert(Send("bori", "나래 별", 100, op: true).Id != 0 && Av("narae").Gp == 100, "gifts: an operator gets through");
            repo.StopRefusing("narae", "보리");

            // 보내면 한쪽에서 빠진 만큼 다른 쪽에 들어가고, 하루 한도는 계정마다 센다
            var sent = Send("bori", "나래 별", 9_900);
            Assert(sent.Answer == "나래 별 님에게 9,900 GP를 보냈습니다.\n남은 GP : 40,000" && sent.SenderGp == 40_000 && sent.ReceiverGp == 10_000 && Av("bori").Gp == 40_000 && Av("narae").Gp == 10_000, "gifts: moved");
            Assert(Send("bori", "나래 별", 100).Answer.StartsWith("오늘은 더 보낼 수 없습니다") && repo.SendGift(Av("bori", 1), "나래 별", 100, now, tuning).Answer.StartsWith("오늘은 더"), "gifts: the limit is per account");
            Assert(Send("bori", "나래 별", 100, now.AddDays(1)).Id != 0, "gifts: a new day");
            string Log(string id) => string.Join('|', repo.GetPointLog(Av(id).Id, null, null, 10, r => Program.PointReasonText(r, catalog))!.Entries);
            Assert(Log("bori").Contains("나래 별 님에게 선물함") && Log("narae").Contains("보리 님의 선물"), "gifts: in both point logs");
            Assert(repo.DailyStats(now).Sum(d => d.EarnedGp) == 0, "gifts: not counted as earned");

            // 받는 한도와 GP 상한
            Assert(Send("sol", "나래 별", 5_000, t: tuning with { GiftReceiveGp = 12_000 }).Answer == "나래 별 님은 오늘 그만큼 받을 수 없습니다." && Send("sol", "나래 별", 5_000, t: tuning with { GiftReceiveGp = 0 }).Id != 0, "gifts: receiving limit");
            SetGp("narae", 2_000_000_000 - 50);
            Assert(Send("sol", "나래 별", 100).Id == 0 && Av("sol").Gp == 45_000, "gifts: the receiver is full");
            SetGp("narae", 1_000);

            // ── 접속해서 ──
            var world = new WorldState { Repo = repo, Catalog = catalog, Tuning = tuning };
            async Task<NetworkStream> Enter(string id)
            {
                var c = new TcpClient();
                clients.Add(c);
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"gifts: login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"gifts: avatar {id}");
                return s;
            }
            async Task Go(NetworkStream s, string where)
            {
                await SendFrameAsync(s, 2, [0, 0, 0, 0, 0, 0, 0, 0, .. cp949.GetBytes(where + "\0")]);
                while (await RecvFrameAsync(s) is var (ch, _) && ch != 2) { }
                await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]);
            }
            async Task<string> Notice(NetworkStream s)
            {
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 1 && U32At(d, 4) == 3) return ReadCString(d, 9, d[8], cp949) + "|" + NoticeBody(d, cp949);
                }
            }
            async Task<string> Line(NetworkStream s)
            {
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 1 && U32At(d, 4) == 3) throw new Exception("gifts: a window where a chat line was expected");
                    if (ch == 10 && d.Length > 9 && cp949.GetString(d, 8, d.Length - 9) is var text && (text.StartsWith("[선물]") || text.StartsWith('/'))) return text;
                }
            }
            Task Street(NetworkStream s, string text) => SendFrameAsync(s, 10, [.. Req(0), .. cp949.GetBytes(text + "\0")]);

            // 접속하지 않은 동안 받은 것(위의 네 번)은 처음 여는 화면에서 한 줄로 한 번만 알린다
            db.Execute("UPDATE gp_gifts SET day = ? WHERE day > ?;", Program.KstDay(now), Program.KstDay(now)); // 위에서 만든 내일 기록
            var narae = await Enter("narae");
            await Go(narae, "/WorldMap");
            Assert(await Notice(narae) == "GP 선물|보리, 솔 님이 15,100 GP를 선물했습니다.", "gifts: told once at the first screen");
            db.Execute("DELETE FROM gp_gifts;");
            var bori = await Enter("bori");
            await Go(bori, "/WorldMap/MainStreet");
            async Task<string> Ask(string text) { await Street(bori, text); return await Notice(bori); }
            Assert(await Ask("/송금") == "GP 선물|가진 GP : 39,900\n오늘 더 보낼 수 있는 GP : 10,000\n/송금 이름 1000 처럼 입력하세요.\n보낸 GP는 되돌릴 수 없습니다.", "gifts: /송금");
            Assert((await Ask("/송금 나래 별")).EndsWith("처럼 입력하세요.") && (await Ask("/송금 나래 별 99999999999999")).Contains("까지 더 보낼"), "gifts: typed wrong, too much");
            await Street(bori, "/송금해줘");
            Assert(await Line(bori) == "/송금해줘", "gifts: ordinary words");

            // 월드맵에는 채팅 칸이 없으므로 다음 화면의 안내 창에서, 거리에서는 채팅 줄로 알린다
            var them = world.Sessions.Values.Single(x => x.AccountId == "narae");
            var me = world.Sessions.Values.Single(x => x.AccountId == "bori");
            Assert(await Ask("/송금 나래 별 1,000") == "GP 선물|나래 별 님에게 1,000 GP를 보냈습니다.\n남은 GP : 38,900" && me.Avatar!.Gp == 38_900, "gifts: sent");
            for (int i = 0; i < 100 && !them.GiftsWaiting; i++) await Task.Delay(20);
            Assert(them.GiftsWaiting && them.Avatar!.Gp == 2_000, "gifts: waiting for a screen");
            await Go(narae, "/WorldMap/MainStreet");
            Assert(await Notice(narae) == "GP 선물|보리 님이 1,000 GP를 선물했습니다.", "gifts: told at the next screen");
            Assert((await Ask("/송금 나래 별 500 gp")).Contains("500 GP를 보냈습니다") && await Line(narae) == "[선물] 보리 님이 500 GP를 보냈습니다." && them.Avatar!.Gp == 2_500, "gifts: a chat line");
            for (int i = 0; i < 100 && db.Query("SELECT 1 AS x FROM gp_gifts WHERE told = 0;").Count > 0; i++) await Task.Delay(20);
            Assert(repo.TakeUntoldGifts(them.Avatar!.Id).Count == 0 && !them.GiftsWaiting, "gifts: not told twice");
            repo.DeleteAccount("sol"); repo.DeleteAccount("bori");
            Assert(db.Query("SELECT 1 AS x FROM gp_gifts;").Count == 0, "gifts: go with the account");
        }
        finally
        {
            foreach (var c in clients) c.Dispose();
            listener.Stop();
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 54. GP gifts: refusals, limits per account and day, both logs, told once by chat line or window, /송금");
    }
}
