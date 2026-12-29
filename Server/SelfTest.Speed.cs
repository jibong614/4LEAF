using System.Net;
using System.Net.Sockets;

namespace FourLeafServer;

public static partial class SelfTest
{
    /// <summary>콘솔 창이 멈춘 것처럼, 열어 줄 때까지 쓰기가 끝나지 않는다.</summary>
    private sealed class StuckWriter : StringWriter
    {
        public readonly ManualResetEventSlim Open = new(false), Entered = new(false);
        public override void Write(string? value) { Entered.Set(); Open.Wait(); base.Write(value); }
    }

    // 59. 저장 방식과 디스크에 쓰기, 구매를 한 번에 저장, 가방 색인, 콘솔 출력 대기열, 작은 패킷 바로 보내기
    private static async Task RunSpeedTestAsync(ItemCatalog catalog)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"4leaf_speed_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "t.db"), alone = Path.Combine(dir, "alone.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            using (var db = new SqliteDb(path))
            {
                var repo = new GameRepository(db, path + ".key");
                repo.CreateAccount("ann", "pw", "", Gender.Male, "", ""); repo.CreateAvatar("ann", 1, "annAv", gp: 1000);
                AvatarRecord Av() => repo.GetAvatars("ann")[0];
                Assert(Convert.ToInt32(db.Query("PRAGMA synchronous;")[0]["synchronous"]) == 1 && db.Query("PRAGMA journal_mode;")[0]["journal_mode"] as string == "wal", "speed: a save does not wait for the disk");
                Assert(db.Query("EXPLAIN QUERY PLAN SELECT id FROM avatar_items WHERE avatar_id = 1 ORDER BY id;").All(r => ((string)r["detail"]!).Contains("ix_avatar_items_avatar")), "speed: the bag is read by index");

                // 구매: 가방에 넣지 못하면 GP, 기록, 산 수도 그대로다
                long Purchases() => Convert.ToInt64(db.Query("SELECT purchases AS n FROM accounts WHERE id = 'ann';")[0]["n"]);
                int Logs() => db.Query("SELECT id FROM point_logs;").Count;
                int logs = Logs();
                db.Exec("CREATE TRIGGER stop_items BEFORE INSERT ON avatar_items BEGIN SELECT RAISE(ABORT, 'stop'); END;");
                bool threw = false;
                try { repo.BuyItem(Av(), 0x10001, 0, 300, "Buy x (Dress)"); } catch (InvalidOperationException) { threw = true; }
                Assert(threw && Av().Gp == 1000 && Purchases() == 0 && Logs() == logs, "speed: a purchase is saved whole or not at all");
                db.Exec("DROP TRIGGER stop_items;");
                Assert(repo.BuyItem(Av(), 0x10001, 4, 300, "Buy x (Dress)") is (true, 700, _) && Av().Gp == 700 && Purchases() == 1 && Logs() == logs + 1
                    && repo.GetAvatarItems(Av().Id) is [{ ItemId: 0x10001, Pos: 4, SubType: 1, IsEquipped: false }], "speed: a purchase");
                Assert(!repo.BuyItem(Av(), 0x10001, 5, 701, "Buy x (Dress)").Ok && Av().Gp == 700 && Purchases() == 1 && repo.GetAvatarItems(Av().Id).Count == 1, "speed: not enough GP");

                // 디스크에 쓰기: WAL 없이 DB 파일만 복사해도 방금 저장한 것이 들어 있다
                bool InFile(string id)
                {
                    using (var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var to = File.Create(alone)) from.CopyTo(to);
                    using var copy = new SqliteDb(alone);
                    return copy.Query("SELECT id FROM accounts WHERE id = ?;", id).Count == 1;
                }
                using (var flusher = new WalFlusher(path, start: false))
                {
                    flusher.Flush();
                    repo.CreateAccount("later", "pw", "", Gender.Male, "", "");
                    bool before = InFile("later");
                    flusher.Flush();
                    Assert(!before && InFile("later"), "speed: written to the disk every few seconds");

                    // 쓰는 중에 디스크로 옮겨도 서로 막지 않는다
                    using var done = new CancellationTokenSource();
                    var flushing = Task.Run(() => { int n = 0; while (!done.IsCancellationRequested) { flusher.Flush(); n++; } return n; });
                    for (int i = 0; i < 1000; i++) repo.AwardPoints(Av(), 1, 0, "Test");
                    done.Cancel();
                    Assert(await flushing > 0 && Av().Gp == 1700, "speed: saving while writing to the disk");
                    flusher.Dispose(); flusher.Flush();
                }
                Assert(Av().Gp == 1700 && db.Query("PRAGMA quick_check;")[0].Values.First() as string == "ok", "speed: the DB stays sound");

                // 작은 패킷 바로 보내기
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                accepted.NoDelay = false;
                var serving = Program.HandleClientAsync(accepted, repo, new WorldState { Repo = repo, Catalog = catalog });
                Assert(accepted.NoDelay, "speed: small packets go at once");
                client.Close();
                await serving;
            }

            // 콘솔: 창이 멈춰도 쓰는 쪽은 기다리지 않는다. 차례는 그대로고, 넘친 줄은 수를 알린다
            var stuck = new StuckWriter();
            var screen = new QueuedWriter(stuck, max: 3);
            var log = new LogBuffer(screen);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            log.WriteLine("0");
            stuck.Entered.Wait(5000);
            for (int i = 1; i <= 5; i++) log.WriteLine($"{i}");
            Assert(watch.ElapsedMilliseconds < 2000 && log.Since(0).Count == 6, "speed: a stuck console holds nobody up, the log keeps every line");
            stuck.Open.Set();
            screen.Flush();
            string[] shown = stuck.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert(shown is ["0", "1", "2", "3", "[로그] 화면이 밀려 2줄을 건너뛰었습니다."], $"speed: console lines in order ({string.Join('|', shown)})");
        }
        finally
        {
            listener.Stop();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
        Console.WriteLine("[PASS] 59. Speed: saves do not wait, flushed to disk, whole purchases, bag index, console queue, no packet delay");
    }
}
