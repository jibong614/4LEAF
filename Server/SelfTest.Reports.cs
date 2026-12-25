using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 42. 신고: 이름 찾기, 안내, 한도, 운영 화면, 처리 표시, 암호화, 계정 삭제.
    // 다른 장소의 채팅 칸에서 되는지는 그 장소의 2인 시험이 ExpectMutedAsync 로 본다
    private static async Task RunReportTestAsync(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_reports_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (var (id, name) in new[] { ("calm", "calmAv"), ("loud", "나쁜 사람"), ("other", "나쁜"), ("long", "가나다라마바사아") })
            {
                repo.CreateAccount(id, "pw", "", Gender.Male, "", "");
                repo.CreateAvatar(id, 1, name);
            }
            var world = new WorldState { Repo = repo };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            Task<AdminResponse> Do(AdminRequest r) => Program.HandleAdminAsync(r, config, repo, world);
            async Task<(int Open, List<AdminReport> List)> Screen()
                => ((await Do(new("snapshot"))).Snapshot!.OpenReports, (await Do(new("monitor"))).Monitoring!.Reports!);

            async Task<(TcpClient, NetworkStream)> Enter(string id)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. cp949.GetBytes(id), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"reports: login {id}");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"reports: avatar {id}");
                await EnterAgentAsync(s, cp949, "/WorldMap/MainStreet", "MainStreet");
                return (c, s);
            }
            async Task<string> Say(NetworkStream s, string text)
            {
                await SendFrameAsync(s, 10, [.. Req(0), .. cp949.GetBytes(text + "\0")]);
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 10 && U32At(d, 0) == 5 && ReadCString(d, 8, 99, cp949) == text) return "채팅:" + text; // 남이 앞서 한 말은 넘긴다
                    if (ch == 1 && U32At(d, 4) == 3) return NoticeBody(d, cp949);
                }
            }

            var (c1, calm) = await Enter("calm");
            var (c2, loud) = await Enter("loud");
            using var _1 = c1; using var _2 = c2;
            Assert((await Say(calm, "/신고")).StartsWith("/신고 이름 내용") && (await Say(calm, " /신고  ")).StartsWith("/신고 이름 내용"), "reports: usage");
            Assert(await Say(calm, "/신고합니다") == "채팅:/신고합니다", "reports: other words are chat");
            Assert((await Say(calm, "/신고 없는이름 욕설")).StartsWith("그런 이름을 찾지") && await Say(calm, "/신고 CALMAV 나") == "자신은 신고할 수 없습니다."
                   && (await Say(calm, "/신고 나쁜 사람")).StartsWith("무슨 일이"), "reports: refusals");
            Assert(await Screen() is { Open: 0, List.Count: 0 } && (await Do(new("snapshot"))).Snapshot is { LastReportId: 0, OpenReport: null }, "reports: refusals leave nothing");

            Assert(await Say(calm, "/신고 나쁜 사람 귓속말로 욕을 해요") == "나쁜 사람 님을 신고했습니다. 운영자가 확인합니다.", "reports: name with a space");
            Assert((await Say(calm, "/신고 나쁜 도배")).StartsWith("나쁜 님을") && (await Say(calm, "/신고 가나다라마바사 광고")).StartsWith("가나다라마바사아 님을") && (await Say(calm, "/신고 LOUD 또")).StartsWith("loud 님을"),
                "reports: shorter name, name as the game shows it, account id");
            var (open, list) = await Screen();
            Assert(open == 4 && list.Select(r => (r.Target, r.TargetAvatar, r.Text)).SequenceEqual([("loud", "loud", "또"), ("long", "가나다라마바사아", "광고"), ("other", "나쁜", "도배"), ("loud", "나쁜 사람", "귓속말로 욕을 해요")])
                   && list.All(r => r is { Reporter: "calm", ReporterAvatar: "calmAv", Place: "MainStreet", HandledAt: null } && Math.Abs((DateTimeOffset.UtcNow - r.Time).TotalMinutes) < 1), "reports: shown to the operator, newest first");
            var newest = (await Do(new("snapshot"))).Snapshot!;
            Assert(newest.OpenReport == new AdminOpenReport(list[0].Id, "loud") && newest.LastReportId == list[0].Id, "reports: newest one for the alert");
            repo.SetReportHandled(list[0].Id, DateTimeOffset.UtcNow);
            var older = (await Do(new("snapshot"))).Snapshot!;
            Assert(older.OpenReport!.Id == list[1].Id && older.LastReportId == list[0].Id && older.OpenReports == 3, "reports: newest open one after handling");
            repo.SetReportHandled(list[0].Id, null);
            Assert(db.Query("SELECT body FROM reports;").All(r => r["body"] is byte[] raw && raw.AsSpan().IndexOf(Encoding.UTF8.GetBytes("욕을")) < 0), "reports: text is encrypted");

            Assert((await Say(calm, "/신고 나쁜 다섯")).StartsWith("나쁜 님을") && (await Say(calm, "/신고 나쁜 여섯")).StartsWith("신고를 너무 많이"), "reports: five in an hour");
            Assert((await Say(loud, "/신고 calmAv 맞신고")).StartsWith("calmAv 님을") && (await Screen()).Open == 6, "reports: the limit is per account");
            Assert(repo.AddReport("calm", "calmAv", "other", "나쁜", "MainStreet", "한 시간 뒤", DateTimeOffset.UtcNow.AddMinutes(61)), "reports: allowed again later");

            // 처리하면 아래로 내려가고, 다시 열 수 있다
            long first = list[3].Id;
            Assert((await Do(new("closeReport") { ReportId = first })).Ok, "reports: close");
            (open, list) = await Screen();
            Assert(open == 6 && list.Count == 7 && list[^1] is { HandledAt: not null, Status: "처리함" } last && last.Id == first && last.Text == "귓속말로 욕을 해요", "reports: handled ones come last");
            Assert((await Do(new("reopenReport") { ReportId = first })).Ok && (await Screen()).Open == 7, "reports: reopen");
            Assert(!(await Do(new("closeReport") { ReportId = 9999 })).Ok && !(await Do(new("closeReport"))).Ok, "reports: unknown");

            // 처리한 지 90일이 지난 것만 다음 신고 때 지운다
            repo.SetReportHandled(first, DateTimeOffset.UtcNow);
            Assert(repo.AddReport("other", "나쁜", "calm", "calmAv", "Office", "나중", DateTimeOffset.UtcNow.AddDays(91)), "reports: later one");
            (open, list) = await Screen();
            Assert(open == 7 && list.All(r => r.Id != first), "reports: old handled reports are removed, open ones stay");

            repo.DeleteAccount("other");
            Assert((await Screen()).List.All(r => r.Target != "other" && r.Reporter != "other"), "reports: go with a deleted account");
        }
        finally
        {
            listener.Stop();
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 42. Reports: names, refusals, limit, operator list, handled, encryption, clean-up");
    }
}
