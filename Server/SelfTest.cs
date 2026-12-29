using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception($"ASSERTION FAILED: {msg}");
    }

    private static async Task WaitUntilAsync(Func<bool> cond, string msg, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!cond())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new Exception($"ASSERTION FAILED (timeout {timeoutMs}ms): {msg}");
            await Task.Delay(20);
        }
    }

    private static string ReadCString(byte[] buf, int offset, int maxLen, Encoding enc)
    {
        if (offset >= buf.Length) return "";
        int avail = Math.Min(maxLen, buf.Length - offset);
        int end = 0;
        while (end < avail && buf[offset + end] != 0) end++;
        return end == 0 ? "" : enc.GetString(buf, offset, end);
    }

    private static async Task SendFrameAsync(NetworkStream s, ushort ch, byte[] payload)
    {
        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(0, 2), ch);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2, 2), (ushort)payload.Length);
        payload.CopyTo(frame.AsSpan(4));
        await s.WriteAsync(frame);
        await s.FlushAsync();
    }

    private static async Task<(ushort ch, byte[] payload)> RecvFrameAsync(NetworkStream s)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var hdr = new byte[4];
        int r = 0;
        while (r < 4)
        {
            int n = await s.ReadAsync(hdr.AsMemory(r, 4 - r), timeout.Token);
            if (n <= 0) throw new EndOfStreamException("Server closed connection");
            r += n;
        }
        ushort ch = BinaryPrimitives.ReadUInt16LittleEndian(hdr.AsSpan(0, 2));
        ushort len = BinaryPrimitives.ReadUInt16LittleEndian(hdr.AsSpan(2, 2));
        var payload = new byte[len];
        r = 0;
        while (r < len)
        {
            int n = await s.ReadAsync(payload.AsMemory(r, len - r), timeout.Token);
            if (n <= 0) throw new EndOfStreamException("Server closed payload");
            r += n;
        }
        return (ch, payload);
    }

    private static async Task LoginGuestAsync(NetworkStream s2)
    {
        var login = new byte[8 + 1 + 20];
        BinaryPrimitives.WriteUInt32LittleEndian(login.AsSpan(4, 4), 1);
        login[8] = 4;
        Encoding.ASCII.GetBytes("test").CopyTo(login, 9);
        Encoding.ASCII.GetBytes("1234").CopyTo(login, 13);
        await SendFrameAsync(s2, 1, login);
        var (ch, p) = await RecvFrameAsync(s2);
        Assert(ch == 1 && U32At(p, 4) == 0, "c2 login");
        await SendFrameAsync(s2, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
        (ch, p) = await RecvFrameAsync(s2);
        Assert(ch == 1 && U32At(p, 4) == 0, "c2 select avatar");
    }

    /// <summary>게임 파일(DBInfo.pak)이 없어도 되는 시험만. "--test-basic"으로 부르고, GitHub 의 자동 확인이 쓴다(.github/workflows/check.yml).</summary>
    public static async Task RunBasicAsync(Encoding cp949)
    {
        PasswordHash.Iterations = 1000; // 시험만 빠르게
        await RunWithoutGameFilesAsync(cp949);
        Console.WriteLine("\n[BASIC SELF-TESTS PASSED! 게임 파일이 필요한 시험은 하지 않았습니다]");
    }

    private static async Task RunWithoutGameFilesAsync(Encoding cp949)
    {
        TestBackup(); // 30. SelfTest.Backup.cs
        TestLogFile(); // 34. SelfTest.LogFile.cs
        await RunWeatherTestAsync(cp949); // 27. 마을 날씨 — SelfTest.Weather.cs
        await RunMemoTestAsync(cp949); // 28. 부재중 쪽지 — SelfTest.Memos.cs
        await RunAttendanceTestAsync(cp949); // 29. 출석 FP — SelfTest.Attendance.cs
        await RunDailyStatsTestAsync(cp949); // 39. 이용 통계 — SelfTest.DailyStats.cs
        await RunGiveAllTestAsync(cp949); // 38. 전체 지급 — SelfTest.GiveAll.cs
        await RunStopPlanTestAsync(cp949); // 37. 점검 예고 — SelfTest.StopPlan.cs
        await RunMuteTestAsync(cp949); // 36. 대화 금지 — SelfTest.Mute.cs
        await RunAddressBlockTestAsync(cp949); // 40. 접속 주소 차단 — SelfTest.AddressBlocks.cs
        await RunDiceRecordTestAsync(); // 43. 주사위 전적 — SelfTest.DiceRecords.cs
        await RunPlannedNoticeTestAsync(cp949); // 45. 예약·반복 공지 — SelfTest.PlannedNotices.cs
        await RunHelpTestAsync(cp949); // 62. 통합 도움말 — SelfTest.Exchange.cs
        await RunWeeklyMissionTestAsync(cp949); // 64. 이번 주 임무 — SelfTest.Sales.cs
        await RunRoomGameTestAsync(cp949); // 66. 채팅방 놀이 — SelfTest.Play.cs
        await RunQuizTestAsync(cp949); // 67. 퀴즈 — SelfTest.Play.cs
        await RunTournamentTestAsync(cp949); // 68. 주사위 대회 — SelfTest.Play.cs
        await RunFriendTestAsync(cp949); // 52. 친구와 수신거부 — SelfTest.Friends.cs
        await RunGuildTestAsync(cp949); // 51. 기사단 — SelfTest.Guilds.cs
        RunGuildRankTest(cp949); // 56. 기사단 순위 — SelfTest.GuildRanks.cs
        await RunOperatorCommandTestAsync(cp949); // 50. 게임 안 운영자 명령 — SelfTest.OperatorCommands.cs
        await RunRewardEventTestAsync(cp949); // 48. 보상 이벤트 — SelfTest.RewardEvents.cs
        await RunCouponTestAsync(cp949); // 47. 쿠폰 — SelfTest.Coupons.cs
        await RunStreakTestAsync(cp949); // 46. 연속 출석 — SelfTest.Streak.cs
        await RunLevelTestAsync(cp949); // 44. 경험치와 레벨업 — SelfTest.Levels.cs
        await RunReportTestAsync(cp949); // 42. 신고 — SelfTest.Reports.cs
        await RunWordFilterTestAsync(cp949); // 41. 금칙어 — SelfTest.WordFilter.cs
        await RunSuspensionTestAsync(cp949); // 31. 계정 이용 정지 — SelfTest.Suspension.cs
    }

    public static async Task RunAsync(Encoding cp949)
    {
        string tempDb = Path.Combine(Path.GetTempPath(), $"4leaf_test_{Guid.NewGuid():N}.db");
        Console.WriteLine($"[SelfTest] Starting SQLite test DB: {tempDb}");

        PasswordHash.Iterations = 1000; // 시험만 빠르게
        var sqlite = new SqliteDb(tempDb);
        var repo = new GameRepository(sqlite, tempDb + ".key");
        repo.CreateAccount("test", "1234", "테스터", Gender.Unknown, "Q", "A");
        repo.CreateAvatar("test", 1, "test", 10, 10000, 500);

        var catalog = ItemCatalog.LoadFromPak(ServerConfig.Load().DbInfoPakPath, cp949);
        Assert(catalog.Count > 900 && catalog.CardCount > 90, $"ItemCatalog loaded {catalog.Count} items, {catalog.CardCount} cards from DBInfo.pak");
        var world = new WorldState { MaxTexts = int.MaxValue, Catalog = catalog, Repo = repo, ChannelLimit = 1, RegionLimits = new() { ["Office"] = 1 } };
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var acceptTask = Task.Run(async () =>
        {
            using var srvClient = await listener.AcceptTcpClientAsync();
            await Program.HandleClientAsync(srvClient, repo, world);
        });

        try
        {
            using var cli = new TcpClient();
            await cli.ConnectAsync(IPAddress.Loopback, port);
            using NetworkStream s = cli.GetStream();

            // 1. OpenChannel(1)
            await SendFrameAsync(s, 0, [0x01, 0x00, 0x01, 0x00]);
            var (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 0 && p.Length == 4 && p[0] == 2 && p[2] == 1, "OpenAck(1)");
            Console.WriteLine("[PASS] 1. DNet OpenChannel(1)");

            // 2. Handshake 0x11 -> PackageVersion 54
            await SendFrameAsync(s, 1, [0xE0, 0x04, 0x0D, 0x40, 0, 0, 0, 0, 0x11, 0x80]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 1 && p.Length > 10 && BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(8, 2)) == 54, "Version == 54");
            // 버전 뒤 News 문자열: \0 으로 끝나고 첫 줄은 클라 버퍼(0x80B)에 들어가야 한다
            Assert(p[^1] == 0, "News \\0");
            string news = cp949.GetString(p, 10, p.Length - 11);
            Assert(news == ServerConfig.DefaultNews && news.Contains("\r\n"), "News 기본 문구");
            Assert(cp949.GetByteCount(news.Split("\r\n")[0]) <= 127, "News 첫 줄 길이");
            byte[] longNews = Program.BuildHandshakeResponse(new string('가', 100) + "\r\n툴팁");
            Assert(Array.IndexOf(longNews, (byte)0x0D) - 10 <= 127 && longNews[^1] == 0, "긴 News 첫 줄 자르기");
            Assert(cp949.GetString(longNews, 10, longNews.Length - 11) == new string('가', 11) + "\r\n" +
                new string('가', 89) + "\r\n툴팁", "News overflow retained in tooltip");
            Console.WriteLine("[PASS] 2. Version Handshake (54) + News");

            // 3. Register Notice (0x03)
            await SendFrameAsync(s, 1, [0x11, 0x22, 0x33, 0x44, 0x03, 0, 0, 0]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 1 && p.Length > 10 && ReadCString(p, 8, p.Length - 8, cp949).Contains("SQLite"), "Register Notice");
            Console.WriteLine("[PASS] 3. Register Notice (0x03)");

            // 4. ID Check (0x04): existing vs new
            var chk1 = new byte[12];
            chk1[4] = 0x04;
            cp949.GetBytes("test").CopyTo(chk1, 8);
            await SendFrameAsync(s, 1, chk1);
            (ch, p) = await RecvFrameAsync(s);
            Assert(p[4] == 1 && p[8] == 0, "ID Check 'test' exists");

            var chk2 = new byte[15];
            chk2[4] = 0x04;
            cp949.GetBytes("newuser").CopyTo(chk2, 8);
            await SendFrameAsync(s, 1, chk2);
            (ch, p) = await RecvFrameAsync(s);
            Assert(p[4] == 1 && p[8] == 0x0C, "ID Check 'newuser' available");
            Console.WriteLine("[PASS] 4. ID Duplicate Check (0x04)");

            // 5. Registration Submit (0x05) with Korean real name
            var reg = new byte[568];
            reg[4] = 0x05;
            cp949.GetBytes("newuser").CopyTo(reg, 8);
            cp949.GetBytes("홍길동").CopyTo(reg, 24);
            cp949.GetBytes("pass123").CopyTo(reg, 44);
            reg[60 + 0x0A] = 1;  // 주민번호 없이 가입 양식의 성별만 보낸다.
            await SendFrameAsync(s, 1, reg);
            (ch, p) = await RecvFrameAsync(s);
            Assert(p.Length == 8 + 1045 && p[4] == 0 && p[8 + 30] == 0, "Register Submit");
            Assert((p[8 + 0x1C] & 1) == 1 && repo.GetAccountProfile("newuser")!.Gender == Gender.Female, "Register: chosen gender with no packed identifier");
            var acctCols = sqlite.Query("PRAGMA table_info(accounts);").Select(c => c["name"] as string).ToList();
            Assert(!acctCols.Contains("ssn_blob"), "Register: SSN is not stored");
            var olderServer = Task.Run(async () =>
            {
                using var peer = await listener.AcceptTcpClientAsync();
                await Program.HandleClientAsync(peer, repo, world);
            });
            using (var olderClient = new TcpClient())
            {
                await olderClient.ConnectAsync(IPAddress.Loopback, port);
                var olderStream = olderClient.GetStream();
                await SendFrameAsync(olderStream, 0, [1, 0, 1, 0]);
                var (olderChannel, olderAck) = await RecvFrameAsync(olderStream);
                Assert(olderChannel == 0 && olderAck[0] == 2 && olderAck[2] == 1, "legacy registration OpenAck");
                var legacyRegistration = (byte[])reg.Clone();
                legacyRegistration.AsSpan(8, 16).Clear();
                cp949.GetBytes("legacyform").CopyTo(legacyRegistration, 8);
                legacyRegistration.AsSpan(36, 8).Fill(1);
                legacyRegistration.AsSpan(60 + 4, 6).Fill(1);
                legacyRegistration[60 + 0x0A] = 1;
                legacyRegistration.AsSpan(60 + 0x0B, 508 - 0x0B).Fill(1);
                await SendFrameAsync(olderStream, 1, legacyRegistration);
                var (legacyChannel, legacyReply) = await RecvFrameAsync(olderStream);
                Assert(legacyChannel == 1 && legacyReply.Length == 8 + 1045 && legacyReply[4] == 0, "legacy registration accepted");
                var profile = repo.GetAccountProfile("legacyform")!;
                Assert(profile.HintQuestion == "" && profile.HintAnswer == "" &&
                    profile.RegInfo is null && profile.Gender == Gender.Female,
                    "Register: legacy profile fields are discarded and chosen gender is kept");
                var member = Program.BuildMemberRecord(profile, [], forEdit: true);
                Assert((U32At(member, 0) & 0x00400001) == 0, "No placeholder birth date or zodiac in the member record");
            }
            await olderServer;
            Assert(Gender.FromRegistration(new byte[] { 0, 0, 0, 0, 0, 0, 0, 3 }, default) == Gender.Male
                   && Gender.FromRegistration(new byte[] { 0, 0, 0, 0, 0, 0, 0, 4 }, default) == Gender.Female
                   && Gender.FromRegistration(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 }, default) == Gender.Female
                   && Gender.FromRegistration(new byte[] { 0, 0, 0, 0, 0, 0, 0, 7 }, default) == Gender.Male
                   && Gender.FromRegistration(new byte[] { 0, 0, 0, 0, 0, 0, 0, 2 }, new byte[508]) == Gender.Male,
                   "Gender: SSN digit (odd male, even female) only when the form has no gender");
            TestLegacySsnErasure();
            Console.WriteLine("[PASS] 5. Registration Submit (0x05, Korean name -> SQLite)");

            // 6. Create Avatar (0x06) with Korean name
            var mk = new byte[52];
            mk[4] = 0x06;
            mk[8] = 2; // charId = 2
            cp949.GetBytes("보리스").CopyTo(mk, 9);
            await SendFrameAsync(s, 1, mk);
            (ch, p) = await RecvFrameAsync(s);
            Assert(p.Length == 8 + 1 + 128 && p[4] == 0 && p[8] == 1, "Create Avatar (count after create = 1)");
            Assert(ReadCString(p, 10, 20, cp949) == "보리스", "Avatar Name == 보리스");
            Console.WriteLine("[PASS] 6. Create Avatar (0x06, '보리스' -> SQLite)");

            // 7. Login (0x01) wrong password & valid login
            var badLogin = new byte[29];
            badLogin[4] = 0x01;
            badLogin[8] = 7;
            cp949.GetBytes("newuser").CopyTo(badLogin, 9);
            cp949.GetBytes("wrong").CopyTo(badLogin, 16);
            await SendFrameAsync(s, 1, badLogin);
            (ch, p) = await RecvFrameAsync(s);
            Assert(p[4] == 1 && p[8] == 0x0F, "Wrong Password -> 0x0F");

            var goodLogin = new byte[29];
            goodLogin[4] = 0x01;
            goodLogin[8] = 7;
            cp949.GetBytes("newuser").CopyTo(goodLogin, 9);
            cp949.GetBytes("pass123").CopyTo(goodLogin, 16);
            await SendFrameAsync(s, 1, goodLogin);
            (ch, p) = await RecvFrameAsync(s);
            Assert(p.Length == 8 + 1045 && p[8 + 30] == 1, "Login avatarCount == 1");
            Assert(ReadCString(p, 8, 16, cp949) == "newuser", "Login header carries account ID (self detection)");
            Assert(ReadCString(p, 8 + 154, 20, cp949) == "보리스", "Loaded Avatar from SQLite");
            Console.WriteLine("[PASS] 7. Login & Password Validation (0x01)");

            // 8. Select Avatar (0x07)
            await SendFrameAsync(s, 1, [0x10, 0x20, 0x30, 0x40, 0x07, 0, 0, 0, 0x00]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(p.Length == 8 + 288 && ReadCString(p, 9, 20, cp949) == "보리스", "Select Avatar");
            Console.WriteLine("[PASS] 8. Select Avatar (0x07)");

            // 9. OpenChannel(2, 3, 10)
            foreach (byte cid in new byte[] { 2, 3, 10 })
            {
                await SendFrameAsync(s, 0, [0x01, 0x00, cid, 0x00]);
                (ch, p) = await RecvFrameAsync(s);
                Assert(ch == 0 && p[0] == 2 && p[2] == cid, $"OpenAck({cid})");
            }
            Console.WriteLine("[PASS] 9. OpenChannel(2, 3, 10)");

            // 10. Channel 2 Agent Requests (WorldMap + Sub-regions)
            var routes = new (string path, string expectedAgent)[]
            {
                ("/WorldMap", "WorldMap"),
                ("/WorldMap/ChatRegion", "ChatRegion"),
                ("/WorldMap/MainStreet", "MainStreet"),
                ("/WorldMap/ChatRegion/CT_Plain01", "CT_Plain01"),
                ("/WorldMap/MainStreet/DressShop", "DressShop"),
                ("/WorldMap/D1Region", "D1Region")
            };
            foreach (var (path, expected) in routes)
            {
                var pathBytes = cp949.GetBytes(path + "\0");
                var req = new byte[8 + pathBytes.Length];
                pathBytes.CopyTo(req, 8);
                await SendFrameAsync(s, 2, req);
                (ch, p) = await RecvFrameAsync(s);
                string got = ReadCString(p, 8, 32, cp949);
                Assert(ch == 2 && got == expected, $"Route '{path}' -> expected '{expected}', got '{got}'");
            }
            // 클라 팩토리에 없는 이름은 code0 으로 주면 클라가 종료되므로 0x28 로 거절한다(데이터 없음)
            var badPath = cp949.GetBytes("/WorldMap/NoSuchRegion\0");
            var badReq = new byte[8 + badPath.Length];
            badPath.CopyTo(badReq, 8);
            await SendFrameAsync(s, 2, badReq);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 2 && p.Length == 8 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4)) == 0x28, $"Unknown agent -> code 0x28 (got len={p.Length})");
            Console.WriteLine("[PASS] 10. Channel 2 Agent Routing (WorldMap, ChatRegion, MainStreet, CT_Plain01, DressShop, D1Region, unknown -> 0x28)");

            // 11. ChatTown (CT_Plain01): OpenCh(10) -> server sends op=4 -> OpenCh(11) -> UserList -> Move -> Korean Chat
            var ctReq = cp949.GetBytes("/WorldMap/ChatRegion/CT_Plain01\0");
            var ctFrame = new byte[8 + ctReq.Length];
            ctReq.CopyTo(ctFrame, 8);
            await SendFrameAsync(s, 2, ctFrame);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 2 && ReadCString(p, 8, 32, cp949) == "CT_Plain01", "Enter CT_Plain01");

            await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]); // OpenCh(10)
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 0 && p[0] == 2 && p[2] == 10, "OpenAck(10)");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 4, "Ch10 op=4 triggers OpenCh(11)");

            await SendFrameAsync(s, 0, [0x01, 0x00, 0x0B, 0x00]); // OpenCh(11)
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 0 && p[0] == 2 && p[2] == 11, "OpenAck(11)");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 0 && p.Length == 5 + 42, "Ch11 op=0 UserList (42B entry)");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 3 && p[4] == 0x03, "Ch11 op=3 RoomList");
            (ch, p) = await RecvFrameAsync(s);
            // op9 하늘색: 속도가 0 이면 클라가 매 틱 색 단계를 넘겨 배경이 반짝인다
            Assert(ch == 11 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 9 && p.Length == 9 && p[4] != 0, "Ch11 op=9 sky (speed != 0)");

            // Lobby Chat (op=4 -> op=8)
            var chatMsg = cp949.GetBytes("안녕하세요 포립!\0");
            var lobbyChatPkt = new byte[4 + chatMsg.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(lobbyChatPkt.AsSpan(0, 4), 4);
            chatMsg.CopyTo(lobbyChatPkt, 4);
            await SendFrameAsync(s, 11, lobbyChatPkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 8 && ReadCString(p, 8, p.Length - 8, cp949) == "안녕하세요 포립!", "Ch11 Lobby Korean Chat broadcast (op=8)");

            // Reserve empty room slot (Ch11 op=1 -> Ch11 op=4 6B)
            await SendFrameAsync(s, 11, [0x01, 0x00, 0x00, 0x00, 0x60, 0x00]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 4 && p.Length == 6 && BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(4, 2)) == 0x60, "Ch11 op=4 ReserveSlot(0x60)");

            // Create ChatRoom (Ch11 op=3 -> CloseCh(11) + Ch10 op=4 -> OpenCh(11) -> Ch11 op=0/2/7)
            var titleBytes = cp949.GetBytes("테스트 방\0");
            var createRoomPkt = new byte[8 + titleBytes.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(createRoomPkt.AsSpan(0, 4), 3); // op=3 CreateRoom
            createRoomPkt[4] = 0; // roomType
            createRoomPkt[5] = 8; // maxUsers
            createRoomPkt[6] = 0; // lockFlag = 0 (open)
            createRoomPkt[7] = (byte)titleBytes.Length;
            titleBytes.CopyTo(createRoomPkt, 8);
            await SendFrameAsync(s, 11, createRoomPkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 0 && p[0] == 3 && p[2] == 11, "CloseChannel(11) for ChatRoom switch");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 4, "Ch10 op=4 re-opens Ch11 in ChatRoom");
            await SendFrameAsync(s, 0, [0x01, 0x00, 0x0B, 0x00]); // OpenCh(11)
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 0 && p[0] == 2 && p[2] == 11, "OpenAck(11) in ChatRoom");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 0 && BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(4, 2)) == 0x60, "ChatRoom Ch11 op=0 RoomInfo(0x60)");
            Assert((p[7] & 1) == 0 && ReadCString(p, p.Length - 16, 16, cp949) == "보리스", "RoomInfo carries host avatar name (flags bit0 = 0) -> host buttons");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && U32At(p, 0) == 2 && p.Length == 4, "ChatRoom initial list excludes the joining user");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && U32At(p, 0) == 3 && p.Length == 4 + 83, "ChatRoom shows own arrival before chat");
            uint roomSid = U32At(p, 4);
            // 83B = [sid][아바타 이름(ID16)][아바타 구조 앞 60B: 몸 @+20, 이름 @+21, 장착 @+48][방향][자리][표정]
            Assert(ReadCString(p, 4 + 4, 16, cp949) == "보리스" && p[4 + 20] == 2 && ReadCString(p, 4 + 21, 20, cp949) == "보리스" && p[4 + 81] < 15,
                "ChatRoom entry: ID = avatar name (self detection key), body byte, avatar name, seat");

            // Room Chat (op=1 -> op=6)
            var roomChatPkt = new byte[5 + chatMsg.Length]; // [op 1][type 1 = 글][text]
            BinaryPrimitives.WriteUInt32LittleEndian(roomChatPkt.AsSpan(0, 4), 1);
            roomChatPkt[4] = 1;
            chatMsg.CopyTo(roomChatPkt, 5);
            await SendFrameAsync(s, 11, roomChatPkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 6 && p[8] == 1 && ReadCString(p, 9, p.Length - 9, cp949) == "안녕하세요 포립!", "ChatRoom Ch11 Korean Chat broadcast (op=6)");

            // Room Move (op=3 subOp=2 seat=9 -> op=8)
            await SendFrameAsync(s, 11, [0x03, 0x00, 0x00, 0x00, 0x02, 0x09]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 8 && p.Length == 10 && p[8] == 2 && p[9] == 9, "ChatRoom Ch11 Move broadcast (op=8)");

            // 방에서 마법가방 적용(Ch3 op7, 마스크 0 = 모두 해제) -> 성공 응답 뒤 방에 op4 퇴장 + op3 새 모습 입장
            await SendFrameAsync(s, 3, [0x21, 0x43, 0x65, 0x07, 0x07, 0, 0, 0, 0, 0, 0, 0, 0]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 3 && p.Length == 8 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4)) == 0, "Ch3 op7 satchel apply in ChatRoom -> code 0");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 1 && U32At(p, 4) == 4 && ReadCString(p, 8, p.Length - 8, cp949).Contains("기본 상·하의"),
                "base clothing notice before room refresh");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && U32At(p, 0) == 4 && p.Length == 9 && p[8] == 1, "ChatRoom look refresh is a silent removal");
            uint lookSid = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4));
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && U32At(p, 0) == 3 && p.Length == 4 + 83 + 1 &&
                U32At(p, 4) == lookSid && lookSid == roomSid && p[4 + 81] == 9 && p[^1] == 1,
                "ChatRoom reinserts the same avatar silently and keeps its seat");
            await SendFrameAsync(s, 3, [0x21, 0x43, 0x65, 0x07, 0x07, 0, 0, 0, 0, 0, 0, 0, 0]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 3 && U32At(p, 4) == 0, "applying the same outfit succeeds");
            await SendFrameAsync(s, 11, roomChatPkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && U32At(p, 0) == 6, "unchanged outfit generates no refresh traffic");

            Console.WriteLine("[PASS] 11. ChatTown Ch10->Ch11, RoomList, Lobby Chat & ChatRoom Entry");

            // 12. SQLite Items, Cards & Point Logs
            var av = repo.GetAvatars("newuser")[0];
            var (ok1, gp1, fp1) = repo.AdjustPoints(av.Id, -1200, -50, "DressShop Test Purchase");
            Assert(ok1 && gp1 == 3800 && fp1 == 450, "AdjustPoints deducts GP/FP and logs");
            var (okFail, gp2, fp2) = repo.AdjustPoints(av.Id, -999999, 0, "Insufficient GP");
            Assert(!okFail && gp2 == 3800 && fp2 == 450, "AdjustPoints rejects insufficient GP");
            int starterCount = Program.SeasonalUniformIds(av.CharId).Length;
            repo.AddAvatarItem(av.Id, 1001, pos: 1, subType: 2, isEquipped: true);
            var items = repo.GetAvatarItems(av.Id);
            Assert(items.Count == starterCount + 1 && items.Any(i => i.ItemId == 1001 && i.IsEquipped), "AddAvatarItem & GetAvatarItems");
            repo.SetItemEquipped(av.Id, 1001, false);
            Assert(!repo.GetAvatarItems(av.Id).First(i => i.ItemId == 1001).IsEquipped, "SetItemEquipped updates state");
            repo.AddAvatarCard(av.Id, 501, 2);
            repo.AddAvatarCard(av.Id, 501, 1);
            var cards = repo.GetAvatarCards(av.Id);
            Assert(cards.Count == 1 && cards[0].CardId == 501 && cards[0].Quantity == 3, "AddAvatarCard increments quantity");
            long memoId = repo.SendMemo("test", av.Name, "포립 테스트 쪽지입니다!");
            var memos = repo.GetMemos(av.Name);
            Assert(memos.Count == 1 && memos[0].Id == memoId && !memos[0].IsRead && memos[0].Content == "포립 테스트 쪽지입니다!", "SendMemo & GetMemos");
            repo.MarkMemoRead(memoId);
            Assert(repo.GetMemos(av.Name)[0].IsRead, "MarkMemoRead updates is_read");
            Console.WriteLine("[PASS] 12. SQLite Items, Cards, Memos & Point Logs");

            // 13~14. 상점 (DressShop / CardShop) — SelfTest.Shops.cs
            await RunShopTestsAsync(s, cp949, repo, av, world);

            // 15. MainStreet Ch10 Enable (op=0), UserList (op=2) & Welcome Chat (op=5)
            var msReq = cp949.GetBytes("/WorldMap/MainStreet\0");
            var msFrame = new byte[8 + msReq.Length];
            msReq.CopyTo(msFrame, 8);
            await SendFrameAsync(s, 2, msFrame);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 2 && ReadCString(p, 8, 32, cp949) == "MainStreet", "Ch2 MainStreet");
            await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]); // OpenCh(10)
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 0 && p[0] == 2 && p[2] == 10, "OpenAck(10) for MainStreet");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 0 && p.Length == 4 + 10 * 36, "MainStreet Ch10 op=0 10 building records (36B)");
            Assert(ReadCString(p, 4 + 7 * 36, 34, cp949) == "매직카덴", "MainStreet building #8 = 매직카덴 (CardShop)");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 9 && p[4] == world.ChannelCount && p.Length == 5 + 2 * world.ChannelCount && U16At(p, 5) == 1, "MainStreet Ch10 op=9 channel counts");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 8 && p[4] == 0, "MainStreet Ch10 op=8 current channel");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 2 && p[4] == 1 && p.Length == 5 + 42, "MainStreet Ch10 op=2 UserList (flag=1, 42B entry)");
            Assert(ReadCString(p, 5 + 4, 17, cp949) == "보리스" && ReadCString(p, 5 + 21, 21, cp949) == "보리스", "42B entry: ID = avatar name, NickName = avatar name");
            Assert(Program.TruncateCp949("가나다라마바사아", 15) == "가나다라마바사" && Program.TruncateCp949("A가나다라마바사", 15) == "A가나다라마바사" && Program.TruncateCp949("123456789012345678", 15) == "123456789012345", "TruncateCp949 matches 4Leaf.dll patch");
            await SendFrameAsync(s, 10, [0, 0, 0, 0, .. cp949.GetBytes("광장 채팅\0")]); // C->S 채팅은 op0
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 5 && ReadCString(p, 8, 64, cp949) == "광장 채팅", "MainStreet chat op0 -> op5");
            await SendFrameAsync(s, 10, [3, 0, 0, 0, 0]); // 같은 채널 선택
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4)) == 3, "MainStreet channel op3 -> op10 err=3");
            Console.WriteLine("[PASS] 15. MainStreet buildings, channels, UserList, chat(op0->op5)");
            await RunChannelTestsAsync(s, cp949, repo, world, listener, port);

            // 16. D1Region Ch10 UserList (op=3) & TownCounts (op=2)
            Assert(ServerConfig.DiceNoticeLines("한 줄 공지") == ("한 줄 공지", ""), "D1Region accepts a one-line notice");
            Assert(ServerConfig.DiceNoticeLines("첫 번째 줄\n두 번째 줄") == ("첫 번째 줄", "두 번째 줄"), "D1Region accepts two display lines");
            world.DiceNotice = "주사위의 잔영\r\n방을 골라 입장하세요.\r\n\r\n카드를 준비하세요.\\n즐거운 게임 되세요.";
            var d1Req = cp949.GetBytes("/WorldMap/D1Region\0");
            var d1Frame = new byte[8 + d1Req.Length];
            d1Req.CopyTo(d1Frame, 8);
            await SendFrameAsync(s, 2, d1Frame);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 2 && ReadCString(p, 8, 32, cp949) == "D1Region", "Ch2 D1Region");
            await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]); // OpenCh(10)
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 0 && p[0] == 2 && p[2] == 10, "OpenAck(10) for D1Region");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 1 && p.Length == 4 + 28 * 36, "D1Region Ch10 op=1 28 room counts (7x4)");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 0 &&
                ReadCString(p, 8, 200, cp949) == "주사위의 잔영\\n방을 골라 입장하세요. 카드를 준비하세요. 즐거운 게임 되세요.",
                "D1Region keeps the first display row and folds older multi-line input into the second row");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 3 && p.Length == 5 + 42, "D1Region Ch10 op=3 UserList (42B entry)");
            await SendFrameAsync(s, 10, [0, 0, 0, 0, .. cp949.GetBytes("지역 채팅\0")]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 6 && ReadCString(p, 8, 64, cp949) == "지역 채팅", "D1Region chat op0 -> op6");
            Console.WriteLine("[PASS] 16. D1Region room counts, notice, UserList & chat(op0->op6)");

            // 17. 주사위의 잔영 로비·대기실 (1인) — SelfTest.Dice.cs
            await RunDiceSoloTestAsync(s, cp949);

            // 18. Channel 3 Memo Send (op=6 -> SQLite memos)
            var memoReceiver = cp949.GetBytes("test");
            var memoBody = cp949.GetBytes("채널3 쪽지 테스트!\0");
            var memoPkt = new byte[25 + memoBody.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(memoPkt.AsSpan(0, 4), 0x55667788);
            BinaryPrimitives.WriteUInt32LittleEndian(memoPkt.AsSpan(4, 4), 6);
            memoReceiver.CopyTo(memoPkt, 8);
            memoPkt[24] = 1; // kind 1 = 일반 쪽지
            memoBody.CopyTo(memoPkt, 25);
            await SendFrameAsync(s, 3, memoPkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 3 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(0, 4)) == 0x55667788 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4)) == 0, "Ch3 Memo op=6 to offline user is kept");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 1 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4)) == 5 && ReadCString(p, 8, 16, cp949) == "test" && p[24] == 3, "sender is told that the memo was kept");
            var savedMemos = repo.GetMemos("test");
            Assert(savedMemos.Any(m => m.SenderName == "보리스" && m.Content == "채널3 쪽지 테스트!"), "Ch3 Memo saved to SQLite");
            Console.WriteLine("[PASS] 18. Channel 3 Memo Send (op=6) & SQLite Persistence");

            // 19. KnightsRegion, EventHall & Office Ch10 Handlers
            var krReq = cp949.GetBytes("/WorldMap/KnightsRegion\0");
            var krFrame = new byte[8 + krReq.Length];
            krReq.CopyTo(krFrame, 8);
            await SendFrameAsync(s, 2, krFrame);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 2 && ReadCString(p, 8, 32, cp949) == "KnightsRegion", "Ch2 KnightsRegion");
            await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]); // OpenCh(10)
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 0 && p[0] == 2 && p[2] == 10, "OpenAck(10) for KnightsRegion");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 1 && p.Length == 4 + 6 * 36 && ReadCString(p, 4, 34, cp949) == "KT_Plain01", "KnightsRegion Ch10 op=1 6 town records");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 3 && p.Length == 5 + 42, "KnightsRegion Ch10 op=3 UserList");

            var ehReq = cp949.GetBytes("/WorldMap/MainStreet/EventHall\0");
            var ehFrame = new byte[8 + ehReq.Length];
            ehReq.CopyTo(ehFrame, 8);
            await SendFrameAsync(s, 2, ehFrame);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 2 && ReadCString(p, 8, 32, cp949) == "EventHall", "Ch2 EventHall");
            await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]); // OpenCh(10)
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 0 && p[0] == 2 && p[2] == 10, "OpenAck(10) for EventHall");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 0, "EventHall Ch10 op=0 Enable");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 2 && p.Length == 5 + 42, "EventHall Ch10 op=2 UserList");

            var shReq = cp949.GetBytes("/WorldMap/MainStreet/EventHall/SpeechHall\0");
            var shFrame = new byte[8 + shReq.Length];
            shReq.CopyTo(shFrame, 8);
            await SendFrameAsync(s, 2, shFrame);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 2 && ReadCString(p, 8, 32, cp949) == "SpeechHall", "Ch2 SpeechHall");
            await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]); // OpenCh(10)
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 0 && p[0] == 2 && p[2] == 10, "OpenAck(10) for SpeechHall");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 0 && p.Length == 4, "SpeechHall Ch10 op=0 (Map init -> OpenCh11)");
            Console.WriteLine("[PASS] 19. KnightsRegion, EventHall & SpeechHall Ch10 init");

            var hallAccept = listener.AcceptTcpClientAsync();
            using (var guest = new TcpClient())
            {
                await guest.ConnectAsync(IPAddress.Loopback, port);
                using var serverSide = await hallAccept;
                var servingGuest = Program.HandleClientAsync(serverSide, repo, world);
                var guestStream = guest.GetStream();
                await LoginGuestAsync(guestStream);
                await RunHallTestsAsync(s, guestStream, cp949, repo, world);
                guest.Close();
                await servingGuest.WaitAsync(TimeSpan.FromSeconds(5));
            }

            // 20. 주사위의 잔영 2인 게임 흐름 — SelfTest.Dice.cs
            await RunDiceMultiTestAsync(s, cp949, repo, world, listener, port);
            await RunDiceBotTestAsync(s, cp949, world);

            // 21. 마법가방(Ch3 op7) / 친구찾기(Ch3 op5) — SelfTest.Shops.cs
            await RunBagAndFriendTestsAsync(s, cp949, repo, av);

            // 21a~c. 사무실 회원 검색·정보 수정, 강제 로그인 — SelfTest.Office.cs
            await RunOfficeTestsAsync(s, cp949, repo, world, listener, port);
            await RunChatTownMultiTestAsync(s, cp949, repo, world, listener, port);

            // 21e. DNet Shutdown (Ch0 cmd 4): 로그인·가입 창 취소 → 서버가 연결을 끊어야 클라가 종료한다
            {
                var accept = Task.Run(async () => { var sc = await listener.AcceptTcpClientAsync(); _ = Program.HandleClientAsync(sc, repo, world); });
                using var cli3 = new TcpClient();
                await cli3.ConnectAsync(IPAddress.Loopback, port);
                await accept;
                var s3 = cli3.GetStream();
                await SendFrameAsync(s3, 0, [0x01, 0x00, 0x01, 0x00]);
                var (ch3, p3) = await RecvFrameAsync(s3);
                Assert(ch3 == 0 && p3.Length == 4 && p3[0] == 2 && p3[2] == 1, "OpenAck(1) before shutdown");
                await SendFrameAsync(s3, 0, [0x04, 0x00, 0x01, 0x00]);
                bool shut;
                try { var rd = s3.ReadAsync(new byte[1]).AsTask(); shut = await Task.WhenAny(rd, Task.Delay(3000)) == rd && rd.Result == 0; }
                catch (IOException) { shut = true; }
                Assert(shut, "Server closes connection on Ch0 cmd 4 (Shutdown)");
                Console.WriteLine("[PASS] 21e. DNet Shutdown (Ch0 cmd 4) closes the connection");
            }

            // 21f. 관리 기능 — SelfTest.Admin.cs
            await RunAdminTestsAsync(s, cp949, repo, world);

            // 22. Session-Time GP Reward (Ch1 op=9 -> replyOp=7)
            uint gpBeforeSession = repo.GetAvatars("newuser").First().Gp;
            await SendFrameAsync(s, 1, [0x00, 0x00, 0x00, 0x00, 0x09, 0x00, 0x00, 0x00]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 1 && p.Length == 24 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4)) == 7, "Session-Time GP replyOp=7");
            uint elapsedSec = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(8, 4));
            uint earnedGp = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(16, 4));
            uint gpAfterSession = repo.GetAvatars("newuser").First().Gp;
            Assert(elapsedSec >= 1 && earnedGp >= 1 && gpAfterSession == gpBeforeSession + earnedGp, $"Session GP awarded (+{earnedGp} GP, {elapsedSec}s)");
            bool closed;
            try { var rd = s.ReadAsync(new byte[1]).AsTask(); closed = await Task.WhenAny(rd, Task.Delay(3000)) == rd && rd.Result == 0; }
            catch (IOException) { closed = true; }
            Assert(closed, "Server closes connection after op9 (client shows play-time dialog on disconnect)");
            Console.WriteLine($"[PASS] 22. Session-Time GP Reward (+{earnedGp} GP for {elapsedSec}s) & disconnect");

            cli.Close();
            await acceptTask;

            // 23~26. 저장 보호와 악의적인 클라이언트 — SelfTest.Security.cs
            TestDataProtection();
            await TestLoginGuardAsync(repo);
            TestDiceRelayRules();
            await RunHostileClientTestAsync(cp949);
            await RunBagAdminTestAsync(cp949, catalog); // 32. 가방 관리 — SelfTest.Bag.cs
            await RunPointLogTestAsync(catalog); // 33. GP·FP 기록 — SelfTest.PointLog.cs
            await RunAvatarAdminTestAsync(catalog); // 35. 아바타 이름·삭제 — SelfTest.Avatar.cs
            await RunMissionTestAsync(cp949, catalog); // 53. 오늘의 임무 — SelfTest.Missions.cs
            await RunAchievementTestAsync(cp949, catalog); // 58. 도전 과제 — SelfTest.Achievements.cs
            await RunAbuseTestAsync(cp949, catalog); // 60. 접속·로그인·글 쏟아붓기 막기 — SelfTest.Abuse.cs
            await RunSpeedTestAsync(catalog); // 59. 저장과 출력이 게임을 붙잡지 않음 — SelfTest.Speed.cs
            await RunExchangeTestAsync(cp949, catalog); // 61. FP 교환소 — SelfTest.Exchange.cs
            await RunSaleTestAsync(cp949, catalog); // 63. 상점 할인 — SelfTest.Sales.cs
            await RunLadderTestAsync(cp949, catalog); // 65. 컴퓨터 단계별 도전 — SelfTest.Play.cs
            await RunGiftTestAsync(cp949, catalog); // 54. GP 선물 — SelfTest.Gifts.cs
            await RunItemGiftTestAsync(cp949, catalog); // 57. 아이템 선물 — SelfTest.ItemGifts.cs
            await RunDicePrizeTestAsync(cp949, catalog); // 55. 월간 순위 보상 — SelfTest.DicePrizes.cs
            await RunActionLogTestAsync(catalog); // 49. 조치 기록 — SelfTest.ActionLog.cs
            await RunWithoutGameFilesAsync(cp949);
            Console.WriteLine("\n[ALL SELF-TESTS PASSED!]");
        }
        finally
        {
            listener.Stop();
            sqlite.Dispose();
            foreach (var f in new[] { tempDb, tempDb + "-wal", tempDb + "-shm", tempDb + ".key" })
                try { if (File.Exists(f)) File.Delete(f); } catch { }
        }
    }
}



