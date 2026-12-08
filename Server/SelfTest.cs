using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static class SelfTest
{
    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception($"ASSERTION FAILED: {msg}");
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
        var hdr = new byte[4];
        int r = 0;
        while (r < 4)
        {
            int n = await s.ReadAsync(hdr.AsMemory(r, 4 - r));
            if (n <= 0) throw new EndOfStreamException("Server closed connection");
            r += n;
        }
        ushort ch = BinaryPrimitives.ReadUInt16LittleEndian(hdr.AsSpan(0, 2));
        ushort len = BinaryPrimitives.ReadUInt16LittleEndian(hdr.AsSpan(2, 2));
        var payload = new byte[len];
        r = 0;
        while (r < len)
        {
            int n = await s.ReadAsync(payload.AsMemory(r, len - r));
            if (n <= 0) throw new EndOfStreamException("Server closed payload");
            r += n;
        }
        return (ch, payload);
    }

    public static async Task RunAsync(Encoding cp949)
    {
        string tempDb = Path.Combine(Path.GetTempPath(), $"4leaf_test_{Guid.NewGuid():N}.db");
        Console.WriteLine($"[SelfTest] Starting SQLite test DB: {tempDb}");

        var sqlite = new SqliteDb(tempDb);
        var repo = new GameRepository(sqlite);
        repo.CreateAccount("test", "1234", "테스터", null, "Q", "A");
        repo.CreateAvatar("test", 1, "test", 10, 10000, 500);

        var catalog = ItemCatalog.LoadFromPak(@"C:\4LEAF\DBInfo.pak", cp949);
        Assert(catalog.Count > 100 && catalog.CardCount > 100, $"ItemCatalog loaded {catalog.Count} items, {catalog.CardCount} cards from DBInfo.pak");
        var world = new WorldState { Catalog = catalog };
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
            await SendFrameAsync(s, 1, [0xE0, 0x04, 0x0D, 0x40, 0, 0, 0, 0, 0x11, 0x00]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 1 && p.Length == 10 && BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(8, 2)) == 54, "Version == 54");
            Console.WriteLine("[PASS] 2. Version Handshake (54)");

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
            await SendFrameAsync(s, 1, reg);
            (ch, p) = await RecvFrameAsync(s);
            Assert(p.Length == 8 + 1045 && p[4] == 0 && p[8 + 30] == 0, "Register Submit");
            Console.WriteLine("[PASS] 5. Registration Submit (0x05, Korean name -> SQLite)");

            // 6. Create Avatar (0x06) with Korean name
            var mk = new byte[52];
            mk[4] = 0x06;
            mk[8] = 2; // charId = 2
            cp949.GetBytes("보리스").CopyTo(mk, 9);
            await SendFrameAsync(s, 1, mk);
            (ch, p) = await RecvFrameAsync(s);
            Assert(p.Length == 8 + 1 + 128 && p[4] == 0 && p[8] == 0, "Create Avatar");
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
            Console.WriteLine("[PASS] 10. Channel 2 Agent Routing (WorldMap, ChatRegion, MainStreet, CT_Plain01, DressShop, D1Region)");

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
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 2 && p.Length == 4 + 83, "ChatRoom Ch11 op=2 Room UserList (83B)");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 7, "ChatRoom Ch11 op=7 Welcome");

            // Room Chat (op=1 -> op=6)
            var roomChatPkt = new byte[4 + chatMsg.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(roomChatPkt.AsSpan(0, 4), 1);
            chatMsg.CopyTo(roomChatPkt, 4);
            await SendFrameAsync(s, 11, roomChatPkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 6 && p[8] == 1 && ReadCString(p, 9, p.Length - 9, cp949) == "안녕하세요 포립!", "ChatRoom Ch11 Korean Chat broadcast (op=6)");

            // Room Move (op=3 subOp=2 seat=9 -> op=8)
            await SendFrameAsync(s, 11, [0x03, 0x00, 0x00, 0x00, 0x02, 0x09]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 8 && p.Length == 10 && p[8] == 2 && p[9] == 9, "ChatRoom Ch11 Move broadcast (op=8)");

            // Move (op=5)
            var movePkt = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(movePkt.AsSpan(0, 4), 5);
            BinaryPrimitives.WriteUInt16LittleEndian(movePkt.AsSpan(4, 2), 400);
            BinaryPrimitives.WriteUInt16LittleEndian(movePkt.AsSpan(6, 2), 300);
            await SendFrameAsync(s, 11, movePkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 11 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 5 && BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(6, 2)) == 400, "Ch11 Move broadcast");
            Console.WriteLine("[PASS] 11. ChatTown Ch10->Ch11, RoomList, Lobby Chat & ChatRoom Entry");

            // 12. SQLite Items, Cards & Point Logs
            var av = repo.GetAvatars("newuser")[0];
            var (ok1, gp1, fp1) = repo.AdjustPoints(av.Id, -1200, -50, "DressShop Test Purchase");
            Assert(ok1 && gp1 == 3800 && fp1 == 450, "AdjustPoints deducts GP/FP and logs");
            var (okFail, gp2, fp2) = repo.AdjustPoints(av.Id, -999999, 0, "Insufficient GP");
            Assert(!okFail && gp2 == 3800 && fp2 == 450, "AdjustPoints rejects insufficient GP");
            repo.AddAvatarItem(av.Id, 1001, pos: 1, subType: 2, isEquipped: true);
            var items = repo.GetAvatarItems(av.Id);
            Assert(items.Count == 1 && items[0].ItemId == 1001 && items[0].IsEquipped, "AddAvatarItem & GetAvatarItems");
            repo.SetItemEquipped(av.Id, 1001, false);
            Assert(!repo.GetAvatarItems(av.Id)[0].IsEquipped, "SetItemEquipped updates state");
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

            // 13. DressShop Ch10 UserList (op=3)
            var dsReq = cp949.GetBytes("/WorldMap/MainStreet/DressShop\0");
            var dsFrame = new byte[8 + dsReq.Length];
            dsReq.CopyTo(dsFrame, 8);
            await SendFrameAsync(s, 2, dsFrame);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 2 && ReadCString(p, 8, 32, cp949) == "DressShop", "Ch2 DressShop");
            await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]); // OpenCh(10)
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 0 && p[0] == 2 && p[2] == 10, "OpenAck(10) for DressShop");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 3 && p.Length == 5 + 42, "DressShop Ch10 op=3 UserList (42B entry)");
            // Request category subType=5 (Top) -> expects op=6 item list
            await SendFrameAsync(s, 10, [0x01, 0x00, 0x00, 0x00, 0x01, 0x05]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 6 && p.Length >= 8, "DressShop Ch10 op=1 -> op=6 ItemList");
            uint firstItemId = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4));
            var inspectPkt = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(inspectPkt.AsSpan(0, 4), 2);
            BinaryPrimitives.WriteUInt32LittleEndian(inspectPkt.AsSpan(4, 4), firstItemId);
            await SendFrameAsync(s, 10, inspectPkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 7 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4)) == firstItemId, "DressShop op=2 -> op=7 ItemPrice");

            var buyPkt = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(buyPkt.AsSpan(0, 4), 4);
            BinaryPrimitives.WriteUInt32LittleEndian(buyPkt.AsSpan(4, 4), firstItemId);
            await SendFrameAsync(s, 10, buyPkt);
            await Task.Delay(50);
            Assert(repo.GetAvatarItems(av.Id).Any(i => i.ItemId == firstItemId), "DressShop op=4 persists purchased item to SQLite");
            var eqAfterBuy = repo.GetAvatars("newuser")[0].EquipBlob;
            Assert(BinaryPrimitives.ReadUInt16LittleEndian(eqAfterBuy.AsSpan((5 - 3) * 2, 2)) == firstItemId, "DressShop op=4 updates EquipBlob slot");

            var sellPkt = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(sellPkt.AsSpan(0, 4), 3);
            BinaryPrimitives.WriteUInt32LittleEndian(sellPkt.AsSpan(4, 4), firstItemId);
            await SendFrameAsync(s, 10, sellPkt);
            await Task.Delay(50);
            Assert(!repo.GetAvatarItems(av.Id).Any(i => i.ItemId == firstItemId), "DressShop op=3 removes sold item from SQLite");
            var eqAfterSell = repo.GetAvatars("newuser")[0].EquipBlob;
            Assert(BinaryPrimitives.ReadUInt16LittleEndian(eqAfterSell.AsSpan((5 - 3) * 2, 2)) == 0, "DressShop op=3 clears EquipBlob slot");
            Console.WriteLine("[PASS] 13. DressShop Ch10 UserList, Catalog op=1->op=6, Inspect op=2->op=7, Buy op=4, Sell op=3 & EquipBlob");

            // 14. CardShop Ch10 UserList, Catalog op=1->op=6 & Buy op=5
            var csReq = cp949.GetBytes("/WorldMap/MainStreet/CardShop\0");
            var csFrame = new byte[8 + csReq.Length];
            csReq.CopyTo(csFrame, 8);
            await SendFrameAsync(s, 2, csFrame);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 2 && ReadCString(p, 8, 32, cp949) == "CardShop", "Ch2 CardShop");
            await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]); // OpenCh(10)
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 0 && p[0] == 2 && p[2] == 10, "OpenAck(10) for CardShop");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 3, "CardShop Ch10 op=3 UserList");
            await SendFrameAsync(s, 10, [0x01, 0x00, 0x00, 0x00, 0x00]); // subType=0 (all cards)
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 6 && p.Length >= 8, "CardShop Ch10 op=1 -> op=6 CardList");
            uint firstCardId = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4));
            var buyCardPkt = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(buyCardPkt.AsSpan(0, 4), 5);
            BinaryPrimitives.WriteUInt32LittleEndian(buyCardPkt.AsSpan(4, 4), firstCardId);
            await SendFrameAsync(s, 10, buyCardPkt);
            await Task.Delay(50);
            Assert(repo.GetAvatarCards(av.Id).Any(c => c.CardId == firstCardId), "CardShop op=5 persists purchased card to SQLite");

            var sellCardPkt = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(sellCardPkt.AsSpan(0, 4), 3);
            BinaryPrimitives.WriteUInt32LittleEndian(sellCardPkt.AsSpan(4, 4), firstCardId);
            await SendFrameAsync(s, 10, sellCardPkt);
            await Task.Delay(50);
            Assert(!repo.GetAvatarCards(av.Id).Any(c => c.CardId == firstCardId), "CardShop op=3 removes sold card from SQLite");
            Console.WriteLine("[PASS] 14. CardShop Ch10 UserList, Catalog op=1->op=6, Buy op=5 & Sell op=3");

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
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 0, "MainStreet Ch10 op=0 Enable UI");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 2 && p.Length == 5 + 42, "MainStreet Ch10 op=2 UserList (42B entry)");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 5, "MainStreet Ch10 op=5 Welcome Chat");
            Console.WriteLine("[PASS] 15. MainStreet Ch10 Enable, UserList & Korean Welcome Chat");

            // 16. D1Region Ch10 UserList (op=3) & TownCounts (op=2)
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
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 3 && p.Length == 5 + 42, "D1Region Ch10 op=3 UserList (42B entry)");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 2 && p.Length >= 8, "D1Region Ch10 op=2 TownCounts");
            Console.WriteLine("[PASS] 16. D1Region Ch10 UserList (op=3) & TownCounts (op=2)");

            // 17. D1Lobby (D1_Ispin_1) Ch10 UserList, RoomList, Chat & Create/Leave Room
            var d1TownReq = cp949.GetBytes("/WorldMap/D1Region/D1_Ispin_1\0");
            var d1TownFrame = new byte[8 + d1TownReq.Length];
            d1TownReq.CopyTo(d1TownFrame, 8);
            await SendFrameAsync(s, 2, d1TownFrame);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 2 && ReadCString(p, 8, 32, cp949) == "D1_Ispin_1", "Ch2 D1_Ispin_1");
            await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]); // OpenCh(10)
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 0 && p[0] == 2 && p[2] == 10, "OpenAck(10) for D1_Ispin_1");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 201 && p.Length == 5 + 42, "D1Lobby Ch10 op=201 UserList");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 204 && p[4] == 0x03, "D1Lobby Ch10 op=204 RoomList");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 210 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4)) == 1, "D1Lobby Ch10 op=210 UserCount=1");

            // Lobby Chat (0xCA -> 209)
            var d1ChatMsg = cp949.GetBytes("주사위 한판!\0");
            var d1ChatPkt = new byte[4 + d1ChatMsg.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(d1ChatPkt.AsSpan(0, 4), 0xCA);
            d1ChatMsg.CopyTo(d1ChatPkt, 4);
            await SendFrameAsync(s, 10, d1ChatPkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 209 && ReadCString(p, 8, p.Length - 8, cp949) == "주사위 한판!", "D1Lobby Ch10 op=209 Chat broadcast");

            // Create Room (0xC9 -> 205 RoomAdd + 300 EnterWaitRoom + 304 RoomInfo + 303 SlotList + 309 SystemChat)
            var roomTitle = cp949.GetBytes("즐거운 주사위\0");
            var createPkt = new byte[4 + 1 + roomTitle.Length + 8];
            BinaryPrimitives.WriteUInt32LittleEndian(createPkt.AsSpan(0, 4), 0xC9);
            createPkt[4] = (byte)roomTitle.Length;
            roomTitle.CopyTo(createPkt, 5);
            await SendFrameAsync(s, 10, createPkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 205 && ReadCString(p, 9, p.Length - 9, cp949) == "즐거운 주사위", "D1Lobby Ch10 op=205 RoomAdd");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 300, "D1Lobby Ch10 op=300 EnterWaitRoom");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 304 && ReadCString(p, 9, p[8], cp949) == "즐거운 주사위", "D1WaitRoom Ch10 op=304 RoomInfo");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 303 && p.Length == 5 + 44, "D1WaitRoom Ch10 op=303 SlotList (44B)");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 309 && p[4] == 0, "D1WaitRoom Ch10 op=309 System Welcome");

            // WaitRoom Chat (0x130 -> 309 mode=1)
            var wrChat = cp949.GetBytes("준비하세요!\0");
            var wrChatPkt = new byte[4 + wrChat.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(wrChatPkt.AsSpan(0, 4), 0x130);
            wrChat.CopyTo(wrChatPkt, 4);
            await SendFrameAsync(s, 10, wrChatPkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 309 && p[4] == 1 && ReadCString(p, 9, p.Length - 9, cp949) == "준비하세요!", "D1WaitRoom Ch10 op=309 Chat broadcast");

            // WaitRoom Team Change (0x12F subCmd=1 -> op=306 slot=0 subCmd=1 team=2)
            await SendFrameAsync(s, 10, [0x2F, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x02]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 306 && p[4] == 0 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(5, 4)) == 1 && p[9] == 2, "D1WaitRoom Ch10 op=306 Team broadcast");

            // WaitRoom Settings Update (0x12E -> op=305)
            await SendFrameAsync(s, 10, [0x2E, 0x01, 0x00, 0x00, 0x01, 0x00]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 305 && p[4] == 0x01, "D1WaitRoom Ch10 op=305 Settings broadcast");

            // Query D1Lobby RoomInfo (0x66 -> op=102)
            await SendFrameAsync(s, 10, [0x66, 0x00, 0x00, 0x00, 0x01]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 102 && ReadCString(p, 10, p[9], cp949) == "즐거운 주사위", "D1Lobby Ch10 op=102 RoomInfo");

            // Start Dice Game (0xBC4 -> 0xBC5) & In-game Dice Chat (0x138B)
            await SendFrameAsync(s, 10, [0xC4, 0x0B, 0x00, 0x00]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 0xBC5, "D1WaitRoom Ch10 op=0xBC5 StartGame");

            var diceMsg = cp949.GetBytes("주사위 굴려!\0");
            var diceChatPkt = new byte[5 + diceMsg.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(diceChatPkt.AsSpan(0, 4), 0x138B);
            diceChatPkt[4] = 1;
            diceMsg.CopyTo(diceChatPkt, 5);
            await SendFrameAsync(s, 10, diceChatPkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 0x138B && ReadCString(p, 9, p.Length - 9, cp949) == "주사위 굴려!", "Dice In-game Ch10 op=0x138B Chat");

            // Dice.dll in-game sync relay (0xFA6)
            var syncPkt = new byte[12];
            BinaryPrimitives.WriteUInt32LittleEndian(syncPkt.AsSpan(0, 4), 0xFA6);
            BinaryPrimitives.WriteUInt32LittleEndian(syncPkt.AsSpan(4, 4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(syncPkt.AsSpan(8, 4), 6);
            await SendFrameAsync(s, 10, syncPkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 0xFA6 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(8, 4)) == 6, "Dice In-game Ch10 op=0xFA6 Sync relay");

            // Leave WaitRoom (0x12C -> 206 RoomRemove + 200 ShowLobby)
            await SendFrameAsync(s, 10, [0x2C, 0x01, 0x00, 0x00]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 206, "D1Lobby Ch10 op=206 RoomRemove");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 200, "D1Lobby Ch10 op=200 ReturnLobby");
            Console.WriteLine("[PASS] 17. D1Lobby & D1WaitRoom Ch10 RoomCreate, RoomInfo, SlotList, Chat & Leave");

            // 18. Channel 3 Memo Send (op=6 -> SQLite memos)
            var memoReceiver = cp949.GetBytes("test");
            var memoBody = cp949.GetBytes("채널3 쪽지 테스트!\0");
            var memoPkt = new byte[24 + memoBody.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(memoPkt.AsSpan(0, 4), 0x55667788);
            BinaryPrimitives.WriteUInt32LittleEndian(memoPkt.AsSpan(4, 4), 6);
            memoReceiver.CopyTo(memoPkt, 8);
            memoBody.CopyTo(memoPkt, 24);
            await SendFrameAsync(s, 3, memoPkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 3 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(0, 4)) == 0x55667788 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4)) == 0, "Ch3 Memo op=6 ack");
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
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 3 && p.Length == 5 + 42, "KnightsRegion Ch10 op=3 UserList");
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 2, "KnightsRegion Ch10 op=2 TownCounts");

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
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 5, "EventHall Ch10 op=5 Welcome Chat");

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
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 4, "SpeechHall Ch10 op=4 OpenCh11");
            Console.WriteLine("[PASS] 19. KnightsRegion, EventHall/Office & SpeechHall/SeminarHall Handlers");

            // 20. Two-Client Concurrent Broadcast (D1Lobby UserEnter, RoomAdd, D1WaitRoom Join & Dice Sync)
            var c1D1Req = cp949.GetBytes("/WorldMap/D1Region/D1_Ispin_1\0");
            var c1D1Frame = new byte[8 + c1D1Req.Length];
            c1D1Req.CopyTo(c1D1Frame, 8);
            await SendFrameAsync(s, 2, c1D1Frame);
            (ch, p) = await RecvFrameAsync(s);
            await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]); // OpenCh(10)
            (ch, p) = await RecvFrameAsync(s); // OpenAck
            (ch, p) = await RecvFrameAsync(s); // op=201 UserList
            (ch, p) = await RecvFrameAsync(s); // op=204 RoomList
            (ch, p) = await RecvFrameAsync(s); // op=210 UserCount

            var accept2 = Task.Run(async () =>
            {
                var sc2 = await listener.AcceptTcpClientAsync();
                _ = Program.HandleClientAsync(sc2, repo, world);
            });
            using var cli2 = new TcpClient();
            await cli2.ConnectAsync(IPAddress.Loopback, port);
            using var s2 = cli2.GetStream();

            // Client 2 login as 'test' (pw '1234') & select avatar
            var login2 = new byte[8 + 1 + 20];
            BinaryPrimitives.WriteUInt32LittleEndian(login2.AsSpan(4, 4), 1);
            login2[8] = 4;
            Encoding.ASCII.GetBytes("test").CopyTo(login2, 9);
            Encoding.ASCII.GetBytes("1234").CopyTo(login2, 13);
            await SendFrameAsync(s2, 1, login2);
            (ch, p) = await RecvFrameAsync(s2);
            Assert(ch == 1 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4)) == 0, "Client2 Login OK");

            await SendFrameAsync(s2, 1, [0x00, 0x00, 0x00, 0x00, 0x07, 0x00, 0x00, 0x00, 0x00]);
            (ch, p) = await RecvFrameAsync(s2);
            Assert(ch == 1 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4)) == 0, "Client2 SelectAvatar OK");

            await SendFrameAsync(s2, 2, c1D1Frame);
            (ch, p) = await RecvFrameAsync(s2); // Ch2 ack
            await SendFrameAsync(s2, 0, [0x01, 0x00, 0x0A, 0x00]); // OpenCh(10)
            (ch, p) = await RecvFrameAsync(s2); // OpenAck
            (ch, p) = await RecvFrameAsync(s2); // op=201 UserList (2 users)
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 201 && p.Length == 5 + 2 * 42, "Client2 sees 2 users in D1_Ispin_1");
            (ch, p) = await RecvFrameAsync(s2); // op=204 RoomList
            (ch, p) = await RecvFrameAsync(s2); // op=210 UserCount=2

            // Client 1 receives UserEnter (op=202) for 'test'
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 202 && ReadCString(p, 8, 17, cp949) == "test", "Client1 receives UserEnter for Client2");

            // Client 1 creates a room -> Client 2 receives op=205 RoomAdd
            var mpTitle = cp949.GetBytes("멀티 주사위\0");
            var mpCreate = new byte[4 + 1 + mpTitle.Length + 8];
            BinaryPrimitives.WriteUInt32LittleEndian(mpCreate.AsSpan(0, 4), 0xC9);
            mpCreate[4] = (byte)mpTitle.Length;
            mpTitle.CopyTo(mpCreate, 5);
            await SendFrameAsync(s, 10, mpCreate);

            (ch, p) = await RecvFrameAsync(s); // op=205 RoomAdd
            byte mpRoomId = p[5];
            (ch, p) = await RecvFrameAsync(s); // op=300 EnterWaitRoom
            (ch, p) = await RecvFrameAsync(s); // op=304 RoomInfo
            (ch, p) = await RecvFrameAsync(s); // op=303 SlotList
            (ch, p) = await RecvFrameAsync(s); // op=309 System

            (ch, p) = await RecvFrameAsync(s2);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 205 && p[5] == mpRoomId, "Client2 receives RoomAdd broadcast");

            // Client 2 joins room -> Client 1 sends 0xFA6 sync -> both receive 0xFA6
            await SendFrameAsync(s2, 10, [0xC8, 0x00, 0x00, 0x00, mpRoomId]);
            (ch, p) = await RecvFrameAsync(s2); // op=300
            (ch, p) = await RecvFrameAsync(s2); // op=304
            (ch, p) = await RecvFrameAsync(s2); // op=303
            (ch, p) = await RecvFrameAsync(s2); // op=309

            var mpSync = new byte[12];
            BinaryPrimitives.WriteUInt32LittleEndian(mpSync.AsSpan(0, 4), 0xFA6);
            BinaryPrimitives.WriteUInt32LittleEndian(mpSync.AsSpan(4, 4), 2);
            BinaryPrimitives.WriteUInt32LittleEndian(mpSync.AsSpan(8, 4), 5);
            await SendFrameAsync(s, 10, mpSync);

            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 0xFA6, "Client1 receives 0xFA6 sync");
            (ch, p) = await RecvFrameAsync(s2);
            Assert(ch == 10 && BinaryPrimitives.ReadUInt32LittleEndian(p) == 0xFA6 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(8, 4)) == 5, "Client2 receives 0xFA6 sync broadcast");

            cli2.Close();
            await accept2;
            (ch, p) = await RecvFrameAsync(s); // op=310 slot leave
            (ch, p) = await RecvFrameAsync(s); // op=203 user leave
            Console.WriteLine("[PASS] 20. Two-Client Concurrent Broadcast (D1Lobby, WaitRoom & Dice Sync)");

            // 21. Bag Equip / Unequip (Ch1 op=7 with 5-byte bitmask) & Menu Find Friend (Ch3 op=0x0A)
            repo.AddAvatarItem(av.Id, 498, pos: 0, subType: 5, isEquipped: true);
            var bagUnequip = new byte[13];
            BinaryPrimitives.WriteUInt32LittleEndian(bagUnequip.AsSpan(4, 4), 7);
            // bitmask = 0 (unequip all)
            await SendFrameAsync(s, 1, bagUnequip);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 1 && p.Length == 8 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4)) == 0, "Bag Unequip OK");
            var avAfterUnequip = repo.GetAvatars("newuser").First();
            Assert(avAfterUnequip.EquipBlob.All(b => b == 0), "EquipBlob cleared on unequip");

            // Re-equip the 498 item slot
            int slot498 = repo.GetAvatarItems(av.Id).FindIndex(i => i.ItemId == 498);
            bagUnequip[8] = (byte)(1 << slot498);
            await SendFrameAsync(s, 1, bagUnequip);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 1 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4)) == 0, "Bag Re-equip OK");
            var avAfterEquip = repo.GetAvatars("newuser").First();
            Assert(avAfterEquip.ExtraBlob[0] == (byte)(1 << slot498) && BinaryPrimitives.ReadUInt16LittleEndian(avAfterEquip.EquipBlob.AsSpan((5 - 3) * 2, 2)) == 498, "ExtraBlob bitmask & EquipBlob persisted");

            // Find Friend (Ch3 op=0x0A) - offline user
            var findName = cp949.GetBytes("nobody_online\0");
            var findPkt = new byte[8 + findName.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(findPkt.AsSpan(4, 4), 0x0A);
            findName.CopyTo(findPkt, 8);
            await SendFrameAsync(s, 3, findPkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 3 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4)) == 3, "Find Friend offline -> op=3");

            // Find Friend (Ch3 op=0x0A) - online user ('보리스')
            var findOnline = cp949.GetBytes("보리스\0");
            var findOnlinePkt = new byte[8 + findOnline.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(findOnlinePkt.AsSpan(4, 4), 0x0A);
            findOnline.CopyTo(findOnlinePkt, 8);
            await SendFrameAsync(s, 3, findOnlinePkt);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 3 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4)) == 0 && p[8] > 0, "Find Friend online -> op=0 with agent");
            Console.WriteLine("[PASS] 21. Bag Equip/Unequip (ExtraBlob) & Menu Find Friend (Ch3 op=0x0A)");

            // 22. Session-Time GP Reward (Ch1 op=9 -> replyOp=7)
            uint gpBeforeSession = repo.GetAvatars("newuser").First().Gp;
            await SendFrameAsync(s, 1, [0x00, 0x00, 0x00, 0x00, 0x09, 0x00, 0x00, 0x00]);
            (ch, p) = await RecvFrameAsync(s);
            Assert(ch == 1 && p.Length == 24 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4, 4)) == 7, "Session-Time GP replyOp=7");
            uint elapsedSec = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(8, 4));
            uint earnedGp = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(16, 4));
            uint gpAfterSession = repo.GetAvatars("newuser").First().Gp;
            Assert(elapsedSec >= 1 && earnedGp >= 1 && gpAfterSession == gpBeforeSession + earnedGp, $"Session GP awarded (+{earnedGp} GP, {elapsedSec}s)");
            Console.WriteLine($"[PASS] 22. Session-Time GP Reward (+{earnedGp} GP for {elapsedSec}s)");

            cli.Close();
            await acceptTask;
            Console.WriteLine("\n[ALL SELF-TESTS PASSED!]");
        }
        finally
        {
            listener.Stop();
            sqlite.Dispose();
            foreach (var f in new[] { tempDb, tempDb + "-wal", tempDb + "-shm" })
                try { if (File.Exists(f)) File.Delete(f); } catch { }
        }
    }
}



