using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

/// <summary>출석 FP 시험: 하루 한 번, 재접속과 다른 아바타, 접속한 채 자정, 안내 창, 상한과 끄기.</summary>
public static partial class SelfTest
{
    private static async Task RunAttendanceTestAsync(Encoding cp949)
    {
        static DateTimeOffset Kst(int day, int h, int m = 0, int s = 0) => new(2026, 12, day, h, m, s, TimeSpan.FromHours(9));
        Assert(Program.KstDay(Kst(25, 23, 59, 59).ToUniversalTime()) == "2026-12-25" && Program.KstDay(Kst(26, 0).ToUniversalTime()) == "2026-12-26", "day changes at Korean midnight");

        string path = Path.Combine(Path.GetTempPath(), $"4leaf_attendance_{Guid.NewGuid():N}.db");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            repo.CreateAccount("ann", "pw", "", Gender.Male, "", "");
            repo.CreateAvatar("ann", 1, "앤");
            repo.CreateAvatar("ann", 2, "앤둘");
            var world = new WorldState { Repo = repo, AttendanceFp = 10, Tuning = ServerTuning.Defaults with { MissionCount = 0 } };
            int start = repo.GetAvatars("ann")[0].Fp, start2 = repo.GetAvatars("ann")[1].Fp;
            int Fp(int slot = 0) => repo.GetAvatars("ann")[slot].Fp;
            async Task<(TcpClient, NetworkStream)> Login(byte slot = 0)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var accepted = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Program.HandleClientAsync(accepted, repo, world));
                var s = c.GetStream();
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, 3, .. cp949.GetBytes("ann"), .. Pass16(cp949, "pw")]);
                Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, "login");
                await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, slot]);
                var p = (await RecvFrameAsync(s)).payload;
                Assert(U32At(p, 4) == 0 && U16At(p, 8 + 0x70) == Fp(slot), "avatar answer carries the new FP");
                return (c, s);
            }
            // 월드맵을 열고 끝 표시(친구 찾기 응답)까지 받은 안내 창(Ch1 푸시 3)의 본문
            async Task<List<string>> OpenMap(NetworkStream s)
            {
                await SendFrameAsync(s, 2, [.. new byte[8], .. cp949.GetBytes("/WorldMap\0")]);
                await SendFrameAsync(s, 0, [1, 0, 10, 0]);
                return await Notices(s);
            }
            async Task<List<string>> Notices(NetworkStream s)
            {
                await SendFrameAsync(s, 3, [77, 0, 0, 0, 5, 0, 0, 0, .. cp949.GetBytes("nobody")]);
                var got = new List<string>();
                while (true)
                {
                    var (ch, d) = await RecvFrameAsync(s);
                    if (ch == 3 && U32At(d, 0) == 77) return got;
                    if (ch == 1 && U32At(d, 0) == 0 && U32At(d, 4) == 3) got.Add(ReadCString(d, 10 + d[8], d.Length - 10 - d[8], cp949));
                }
            }
            async Task Gone()
            {
                for (int i = 0; i < 100 && !world.Sessions.IsEmpty; i++) await Task.Delay(20);
                Assert(world.Sessions.IsEmpty, "left");
            }

            // 첫 접속: 지급하고, 월드맵에서 한 번만 알린다
            var (c1, ann) = await Login();
            Assert(Fp() == start + 10, "first login of the day");
            var told = await OpenMap(ann);
            Assert(told is ["출석 보상으로 10 FP를 받았습니다.\n연속 출석 1일째입니다. 6일 더 출석하면 500 GP와 20 FP를 드립니다."], "told on the first map");
            Assert((await OpenMap(ann)).Count == 0, "told once");

            // 같은 날에는 다시 주지 않는다
            var today = DateTimeOffset.UtcNow;
            Program.TickAttendance(world, today);
            Assert(Fp() == start + 10, "no second payment while connected");

            // 접속한 채 날짜가 바뀌면 바로 주고, 안내는 다음 지역 화면에서 한다
            Program.TickAttendance(world, today.AddDays(1));
            Program.TickAttendance(world, today.AddDays(1).AddSeconds(1));
            var session = world.Sessions.Values.Single();
            Assert(Fp() == start + 20 && session.Avatar!.Fp == start + 20, "paid once at midnight");
            Assert((await Notices(ann)).Count == 0, "no box in the middle of play");
            told = await OpenMap(ann);
            Assert(told.Count == 1 && told[0].Contains("10 FP") && told[0].Contains("연속 출석 2일째"), "told on the next map");
            Program.TickAttendance(world, today);
            Assert(Fp() == start + 20, "clock going back pays nothing");
            Assert(db.Query("SELECT 1 FROM point_logs WHERE reason LIKE 'Attendance %';").Count == 2, "two log rows");
            c1.Dispose();
            await Gone();

            // 다시 접속하거나 다른 아바타를 골라도 하루 한 번
            var (c2, again) = await Login(1);
            Assert(Fp(1) == start2 && Fp() == start + 20 && (await OpenMap(again)).Count == 0, "other avatar on the same day");
            // 상한에 가까우면 받은 만큼만 알린다
            db.Execute("UPDATE avatars SET fp = 65531;");
            Program.TickAttendance(world, today.AddDays(2));
            told = await OpenMap(again);
            Assert(Fp(1) == ushort.MaxValue && told.Count == 1 && told[0].Contains("로 4 FP"), "near the FP limit");
            // 끄면 주지 않는다
            db.Execute("UPDATE avatars SET fp = 0;");
            world.AttendanceFp = 0;
            Program.TickAttendance(world, today.AddDays(3));
            Assert(Fp(1) == 0, "turned off");
            c2.Dispose();
            await Gone();
        }
        finally
        {
            listener.Stop();
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 29. Attendance FP: once a day per account, paid at midnight while connected, told on the next map");
    }
}
