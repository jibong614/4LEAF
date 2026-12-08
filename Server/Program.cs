using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public sealed class ClientSession
{
    public required int SessionId { get; init; }
    public required NetworkStream Stream { get; init; }
    public string? AccountId { get; set; }
    public AvatarRecord? Avatar { get; set; }
    public string CurrentAgent { get; set; } = "";
    public byte CurrentDiceRoomId { get; set; } = 0;
    public bool InChatRoom { get; set; } = false;
    public ushort CurrentChatRoomId { get; set; } = 0;
    public ushort PendingChatRoomSlot { get; set; } = 0;
    public ushort PosX { get; set; } = 320;
    public ushort PosY { get; set; } = 240;
    public DateTimeOffset ConnectedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool SessionGpAwarded { get; set; }
    public readonly SemaphoreSlim SendLock = new(1, 1);
}

public sealed record TownRoom(ushort RoomId, string TownAgent, string Title, byte CurUsers, byte MaxUsers, byte Flags);
public sealed class DiceRoom
{
    public required byte RoomId { get; init; }
    public required string TownAgent { get; init; }
    public required string Title { get; set; }
    public int HostSessionId { get; set; }
    public byte State { get; set; } // 0=waiting, 1=playing
    public byte[] Options { get; set; } = new byte[8];
    public string Password { get; set; } = "";
    public List<int> MemberSessionIds { get; } = new();
}

public sealed class WorldState
{
    private int _nextId = 1;
    private int _nextDiceRoomId = 0;
    public ConcurrentDictionary<int, ClientSession> Sessions { get; } = new();
    public ConcurrentDictionary<string, List<TownRoom>> TownRooms { get; } = new();
    public ConcurrentDictionary<string, ConcurrentDictionary<byte, DiceRoom>> DiceRooms { get; } = new();
    public ItemCatalog Catalog { get; set; } = new();

    public int AllocSessionId() => Interlocked.Increment(ref _nextId);
    public byte AllocDiceRoomId() => (byte)((Interlocked.Increment(ref _nextDiceRoomId) - 1) % 250 + 1);

    public List<ClientSession> GetRoomMembers(string agent)
        => Sessions.Values.Where(s => s.CurrentAgent == agent && s.Avatar is not null).ToList();

    public ConcurrentDictionary<byte, DiceRoom> GetDiceRooms(string townAgent)
        => DiceRooms.GetOrAdd(townAgent, _ => new ConcurrentDictionary<byte, DiceRoom>());

    public List<TownRoom> GetTownRooms(string townAgent)
    {
        return TownRooms.GetOrAdd(townAgent, _ =>
        [
            new TownRoom(1, townAgent, "4LEAF 자유방", 1, 8, 0x01)
        ]);
    }
}

public static class Program
{
    private static Encoding Cp949 = null!;

    public static async Task Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Cp949 = Encoding.GetEncoding(949);
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Contains("--test"))
        {
            await SelfTest.RunAsync(Cp949);
            return;
        }

        string baseDir = AppContext.BaseDirectory;
        string serverRoot = Path.GetFullPath(Path.Combine(baseDir, "..", "..", ".."));
        if (!Directory.Exists(serverRoot) || !File.Exists(Path.Combine(serverRoot, "FourLeafServer.csproj")))
            serverRoot = Directory.GetCurrentDirectory();

        string dbPath = Path.Combine(serverRoot, "4leaf.db");
        using var sqlite = new SqliteDb(dbPath);
        var repo = new GameRepository(sqlite);

        if (repo.CountAccounts() == 0)
        {
            repo.CreateAccount("test", "1234", "테스터", null, "기본계정", "test");
            repo.CreateAvatar("test", charId: 1, name: "test", level: 10, gp: 10000, fp: 500);
            Console.WriteLine("[DB] Seeded default 'test' / '1234' account.");
        }

        Console.WriteLine($"[4LEAF SQLite Server] DB: {dbPath} (Accounts: {repo.CountAccounts()})");

        string pakPath = Path.GetFullPath(Path.Combine(serverRoot, "..", "DBInfo.pak"));
        var catalog = ItemCatalog.LoadFromPak(pakPath, Cp949);
        Console.WriteLine($"[4LEAF Catalog] Loaded {catalog.Count} items, {catalog.CardCount} cards from {pakPath}");

        const int port = 33000;
        var world = new WorldState { Catalog = catalog };
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        Console.WriteLine($"[4LEAF SQLite Server] Listening on 127.0.0.1:{port} ...");

        while (true)
        {
            var client = await listener.AcceptTcpClientAsync();
            _ = Task.Run(() => HandleClientAsync(client, repo, world));
        }
    }

    private static bool IsChatTownAgent(string agent)
        => agent.StartsWith("CT_", StringComparison.OrdinalIgnoreCase)
        || agent.StartsWith("KT_", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("SpeechHall", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("SeminarHall", StringComparison.OrdinalIgnoreCase);

    private static bool IsShopAgent(string agent)
        => agent.Equals("DressShop", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("DressShop2", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("HairShop", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("AccessoryShop", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("CardShop", StringComparison.OrdinalIgnoreCase);

    private static bool IsDiceTownAgent(string agent)
        => agent.StartsWith("D1_", StringComparison.OrdinalIgnoreCase);

    private static bool IsPlazaAgent(string agent)
        => agent.Equals("MainStreet", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("EventHall", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("Office", StringComparison.OrdinalIgnoreCase);

    private static bool IsRegionSelectAgent(string agent)
        => agent.Equals("D1Region", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("ChatRegion", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("ChatRegion2", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("KnightsRegion", StringComparison.OrdinalIgnoreCase);

    private static ushort[] GetWorldMapRegionCounts(WorldState world)
    {
        var counts = new ushort[6];
        foreach (var s in world.Sessions.Values)
        {
            if (s.Avatar is null || string.IsNullOrEmpty(s.CurrentAgent)) continue;
            string a = s.CurrentAgent;
            int idx = a switch
            {
                "ChatRegion" or "CT_Plain01" or "CT_Plain02" or "CT_Plain03" or "CT_Snow01" or "CT_Snow02" or "CT_Snow03" or "CT_Snow04" or "CT_Snow05" => 0,
                "ChatRegion2" or "CT_Plain04" or "CT_Plain05" or "CT_Plain06" or "CT_Sea01" or "CT_Sea02" or "CT_Sea03" or "CT_Sea04" or "CT_Sea05" => 1,
                "KnightsRegion" => 2,
                _ when a.StartsWith("KT_", StringComparison.OrdinalIgnoreCase) => 2,
                _ when IsPlazaAgent(a) || IsShopAgent(a) || a.Equals("SpeechHall", StringComparison.OrdinalIgnoreCase) || a.Equals("SeminarHall", StringComparison.OrdinalIgnoreCase) => 3,
                "D1Region" => 4,
                _ when IsDiceTownAgent(a) => 4,
                _ => -1
            };
            if (idx >= 0) counts[idx]++;
        }
        return counts;
    }

    internal static async Task HandleClientAsync(TcpClient client, GameRepository repo, WorldState? world = null)
    {
        world ??= new WorldState();
        string remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
        int sid = world.AllocSessionId();
        using NetworkStream stream = client.GetStream();
        var session = new ClientSession { SessionId = sid, Stream = stream };
        world.Sessions[sid] = session;

        Console.WriteLine($"\n[Connected] #{sid} {remote}");

        try
        {
            var hdr = new byte[4];

            while (client.Connected)
            {
                if (!await ReadExactAsync(stream, hdr)) break;
                ushort ch = BinaryPrimitives.ReadUInt16LittleEndian(hdr.AsSpan(0, 2));
                ushort len = BinaryPrimitives.ReadUInt16LittleEndian(hdr.AsSpan(2, 2));

                var payload = len > 0 ? new byte[len] : Array.Empty<byte>();
                if (len > 0 && !await ReadExactAsync(stream, payload)) break;

                LogPacket("C->S", ch, payload);

                if (ch == 0 && len == 4)
                {
                    ushort cmd = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(0, 2));
                    ushort arg = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(2, 2));
                    Console.WriteLine($"    -> ControlMsg cmd={cmd} arg={arg}");
                    if (cmd == 1)
                    {
                        var ack = new byte[4];
                        BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(0, 2), 2); // OpenAck
                        BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(2, 2), arg);
                        await SendPacketAsync(session, 0, ack);

                        // WorldMap opens Channel 10 and expects op=0 region user counts
                        if (arg == 10 && session.CurrentAgent == "WorldMap")
                        {
                            ushort[] counts = GetWorldMapRegionCounts(world);
                            var wm = new byte[4 + 24];
                            BinaryPrimitives.WriteUInt32LittleEndian(wm.AsSpan(0, 4), 0);
                            for (int i = 0; i < 6; i++)
                            {
                                BinaryPrimitives.WriteUInt16LittleEndian(wm.AsSpan(4 + i * 4, 2), (ushort)i);
                                BinaryPrimitives.WriteUInt16LittleEndian(wm.AsSpan(4 + i * 4 + 2, 2), counts[i]);
                            }
                            await SendPacketAsync(session, 10, wm);
                        }
                        // ChatTown opens Channel 10 and expects op=4 to open Channel 11
                        else if (arg == 10 && IsChatTownAgent(session.CurrentAgent))
                        {
                            byte[] openCh11 = [0x04, 0x00, 0x00, 0x00];
                            await SendPacketAsync(session, 10, openCh11);
                        }
                        else if (arg == 10 && IsPlazaAgent(session.CurrentAgent) && session.Avatar is not null)
                        {
                            await SendPacketAsync(session, 10, [0x00, 0x00, 0x00, 0x00]); // op=0 enable UI
                            await SendUserListPacketAsync(session, channel: 10, op: 2, flagByte: 0, world);
                            await BroadcastUserEnterAsync(session, channel: 10, op: 3, world);
                            string welcome = session.CurrentAgent switch
                            {
                                "EventHall" => "[EventHall] 이벤트홀에 오신 것을 환영합니다!",
                                "Office" => "[Office] 네냐플 사무실에 오신 것을 환영합니다!",
                                _ => "[MainStreet] 켈티카의 거리에 오신 것을 환영합니다!"
                            };
                            await SendChatPacketAsync(session, channel: 10, op: 5, welcome);
                        }
                        else if (arg == 10 && IsRegionSelectAgent(session.CurrentAgent) && session.Avatar is not null)
                        {
                            await SendUserListPacketAsync(session, channel: 10, op: 3, flagByte: 1, world);
                            await BroadcastUserEnterAsync(session, channel: 10, op: 4, world);
                            var counts = new byte[4 + 8 * 4];
                            BinaryPrimitives.WriteUInt32LittleEndian(counts.AsSpan(0, 4), 2); // op=2 TownCounts
                            for (int i = 0; i < 8; i++)
                                BinaryPrimitives.WriteUInt16LittleEndian(counts.AsSpan(4 + i * 4, 2), (ushort)i);
                            await SendPacketAsync(session, 10, counts);
                        }
                        else if (arg == 10 && IsDiceTownAgent(session.CurrentAgent) && session.Avatar is not null)
                        {
                            await SendUserListPacketAsync(session, channel: 10, op: 201, flagByte: 0, world);
                            await BroadcastUserEnterAsync(session, channel: 10, op: 202, world);
                            await SendDiceRoomsAsync(session, world);
                            await SendDiceUserCountAsync(session, world);
                        }
                        else if (arg == 10 && IsShopAgent(session.CurrentAgent) && session.Avatar is not null)
                        {
                            await SendUserListPacketAsync(session, channel: 10, op: 3, flagByte: 1, world);
                            await BroadcastUserEnterAsync(session, channel: 10, op: 1, world);
                        }
                        else if (arg == 11 && IsChatTownAgent(session.CurrentAgent) && session.Avatar is not null)
                        {
                            if (!session.InChatRoom)
                            {
                                await SendLobbyInitAsync(session, world);
                                await BroadcastLobbyUserEnterAsync(session, world);
                            }
                            else
                            {
                                await SendChatRoomInitAsync(session, world);
                            }
                        }
                    }
                }
                else if (ch == 1 && len >= 10 && BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4)) == 0 && payload[8] == 0x11)
                {
                    byte[] resp = [0, 0, 0, 0, 0, 0, 0, 0, 0x36, 0x00];
                    await SendPacketAsync(session, 1, resp);
                }
                else if (ch == 1 && len >= 8)
                {
                    uint op = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4));
                    switch (op)
                    {
                        case 0x01 when len >= 9: // Login
                        {
                            int idLen = payload[8];
                            string loginId = (idLen > 0 && 9 + idLen <= len)
                                ? Cp949.GetString(payload, 9, idLen)
                                : "";
                            string pw = ReadCString(payload, 9 + idLen, 16);
                            Console.WriteLine($"    -> Login ID='{loginId}'");

                            var acc = repo.GetAccount(loginId);
                            if (acc is null)
                            {
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 0x0E);
                            }
                            else if (acc.Password != pw)
                            {
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 0x0F);
                            }
                            else
                            {
                                repo.TouchLogin(acc.Id);
                                session.AccountId = acc.Id;
                                var avatars = repo.GetAvatars(acc.Id);
                                Console.WriteLine($"    -> Login OK '{acc.Id}' (avatars={avatars.Count})");

                                var resp = new byte[8 + 1045];
                                payload.AsSpan(0, 4).CopyTo(resp.AsSpan(0, 4));
                                int bOff = 8;
                                resp[bOff + 29] = (byte)Math.Clamp(acc.MaxSlots, 1, 3);
                                int count = Math.Min(avatars.Count, 3);
                                resp[bOff + 30] = (byte)count;
                                for (int i = 0; i < count; i++)
                                    WriteAvatarStruct(resp.AsSpan(bOff + 153 + i * 128, 128), avatars[i]);

                                await SendPacketAsync(session, 1, resp);
                            }
                            break;
                        }

                        case 0x03: // Register Notice
                        {
                            string msg =
                                "네냐플 마법학원 입학신청 안내\r\n\r\n" +
                                "포립(4LEAF) 로컬 서버에 오신 것을 환영합니다!\r\n\r\n" +
                                "[OK] 버튼을 누르시면 이용자약관 동의 후\r\n" +
                                "입학신청서(회원가입) 작성 화면으로 이동합니다.\r\n\r\n" +
                                "모든 계정·포인트·의상·아이템 정보는 SQLite DB에 저장됩니다.";
                            byte[] msgBytes = Cp949.GetBytes(msg);
                            var resp = new byte[8 + msgBytes.Length + 1];
                            payload.AsSpan(0, 4).CopyTo(resp.AsSpan(0, 4));
                            msgBytes.CopyTo(resp.AsSpan(8));
                            await SendPacketAsync(session, 1, resp);
                            break;
                        }

                        case 0x04: // ID Check
                        {
                            string checkId = ReadCString(payload, 8, len - 8);
                            bool exists = repo.AccountExists(checkId);
                            Console.WriteLine($"    -> ID Check '{checkId}' exists={exists}");
                            await SendErrorAsync(session, 1, payload.AsSpan(0, 4), exists ? 0u : 0x0Cu);
                            break;
                        }

                        case 0x05 when len >= 60: // Registration Submit
                        {
                            string regId = ReadCString(payload, 8, 16);
                            string realName = ReadCString(payload, 24, 12);
                            byte[] ssnBlob = payload.AsSpan(36, 8).ToArray();
                            string regPw = ReadCString(payload, 44, 16);
                            string hintQ = len >= 514 ? ReadCString(payload, 424, 90) : "";
                            string hintA = len >= 544 ? ReadCString(payload, 514, 30) : "";

                            Console.WriteLine($"    -> Register Submit ID='{regId}' Name='{realName}'");
                            if (string.IsNullOrWhiteSpace(regId) || repo.AccountExists(regId))
                            {
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 0x14);
                            }
                            else
                            {
                                repo.CreateAccount(regId, regPw, realName, ssnBlob, hintQ, hintA);
                                session.AccountId = regId;

                                var resp = new byte[8 + 1045];
                                payload.AsSpan(0, 4).CopyTo(resp.AsSpan(0, 4));
                                resp[8 + 29] = 3;
                                resp[8 + 30] = 0;
                                await SendPacketAsync(session, 1, resp);
                            }
                            break;
                        }

                        case 0x06 when len >= 28: // Create Avatar
                        {
                            byte charId = payload[8];
                            string avName = ReadCString(payload, 9, 19);
                            Console.WriteLine($"    -> Create Avatar charId={charId} name='{avName}' (acc={session.AccountId})");

                            if (session.AccountId is null)
                            {
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 0x0A);
                                break;
                            }

                            var existing = repo.GetAvatars(session.AccountId);
                            if (existing.Count >= 3)
                            {
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 0x36);
                                break;
                            }
                            if (repo.AvatarNameExists(avName))
                            {
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 0x37);
                                break;
                            }

                            var created = repo.CreateAvatar(session.AccountId, charId, avName, level: 1, gp: 5000, fp: 500);
                            var resp = new byte[8 + 1 + 128];
                            payload.AsSpan(0, 4).CopyTo(resp.AsSpan(0, 4));
                            resp[8] = (byte)created.SlotIndex;
                            WriteAvatarStruct(resp.AsSpan(9, 128), created);
                            await SendPacketAsync(session, 1, resp);
                            break;
                        }

                        case 0x07 when session.Avatar is not null && len >= 13: // Bag Equip / Unequip bitmask
                        {
                            var items = repo.GetAvatarItems(session.Avatar.Id);
                            var extra = new byte[160];
                            if (session.Avatar.ExtraBlob.Length > 0)
                                session.Avatar.ExtraBlob.AsSpan(0, Math.Min(160, session.Avatar.ExtraBlob.Length)).CopyTo(extra);

                            int maskLen = Math.Min(4, len - 8);
                            payload.AsSpan(8, maskLen).CopyTo(extra.AsSpan(0, maskLen));

                            int maxSlots = Math.Min(items.Count, 32);
                            for (int i = 0; i < maxSlots; i++)
                            {
                                bool eq = (extra[i >> 3] & (1 << (i & 7))) != 0;
                                if (items[i].IsEquipped != eq)
                                    repo.SetItemEquippedById(items[i].Id, eq);
                            }

                            session.Avatar = SyncBagAndEquipBlobs(session.Avatar with { ExtraBlob = extra }, repo);
                            Console.WriteLine($"    -> Bag Equip/Unequip OK (avatar={session.Avatar.Name})");

                            var ack = new byte[8];
                            payload.AsSpan(0, 4).CopyTo(ack.AsSpan(0, 4));
                            await SendPacketAsync(session, 1, ack);
                            break;
                        }

                        case 0x07 when len >= 9: // Select Avatar
                        {
                            int slot = payload[8];
                            Console.WriteLine($"    -> Select Avatar slot={slot} (acc={session.AccountId})");
                            var avatars = session.AccountId is not null ? repo.GetAvatars(session.AccountId) : [];
                            var av = avatars.FirstOrDefault(a => a.SlotIndex == slot) ?? avatars.FirstOrDefault();
                            if (av is null)
                            {
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 0x11);
                                break;
                            }

                            av = SyncBagAndEquipBlobs(av, repo);
                            session.Avatar = av;
                            session.ConnectedAt = DateTimeOffset.UtcNow;
                            session.SessionGpAwarded = false;
                            var resp = new byte[8 + 288];
                            payload.AsSpan(0, 4).CopyTo(resp.AsSpan(0, 4));
                            WriteAvatarStruct(resp.AsSpan(8, 128), av);
                            av.ExtraBlob.AsSpan(0, Math.Min(160, av.ExtraBlob.Length)).CopyTo(resp.AsSpan(8 + 128));
                            await SendPacketAsync(session, 1, resp);
                            break;
                        }

                        case 0x09: // Session-Time GP Reward on Disconnect
                        {
                            var (elapsedSec, earnedGp) = AwardSessionTimeGp(session, repo);
                            var resp = new byte[24];
                            payload.AsSpan(0, 4).CopyTo(resp.AsSpan(0, 4));
                            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(4, 4), 7); // replyOp=7
                            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(8, 4), elapsedSec);
                            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(16, 4), earnedGp);
                            await SendPacketAsync(session, 1, resp);
                            break;
                        }

                        default:
                            Console.WriteLine($"    [Unhandled Ch1] op=0x{op:X} len={len} (avatar={session.Avatar?.Name})");
                            break;
                    }
                }
                else if (ch == 2 && len > 8)
                {
                    string prevAgent = session.CurrentAgent;
                    string reqPath = ReadCString(payload, 8, len - 8);
                    string trimmed = reqPath.Trim('/');
                    int lastSlash = trimmed.LastIndexOf('/');
                    string agentName = lastSlash >= 0 ? trimmed[(lastSlash + 1)..] : trimmed;

                    if (prevAgent != agentName)
                        await BroadcastAgentLeaveIfNeededAsync(session, prevAgent, world);

                    session.CurrentAgent = agentName;
                    session.CurrentDiceRoomId = 0;
                    session.InChatRoom = false;
                    session.CurrentChatRoomId = 0;
                    Console.WriteLine($"    -> Channel 2 Agent Request: '{reqPath}' -> '{agentName}' (avatar={session.Avatar?.Name})");

                    var resp = new byte[8 + 128];
                    WriteCString(resp.AsSpan(8 + 0, 32), agentName);
                    WriteCString(resp.AsSpan(8 + 32, 41), reqPath);
                    WriteCString(resp.AsSpan(8 + 73, 55), reqPath);
                    await SendPacketAsync(session, 2, resp);
                }
                else if (ch == 3 && len >= 8)
                {
                    await HandleChannel3PacketAsync(session, payload, repo, world);
                }
                else if ((ch == 10 || ch == 11) && len >= 4 && IsChatTownAgent(session.CurrentAgent))
                {
                    await HandleChatTownPacketAsync(session, ch, payload, world);
                }
                else if (ch == 10 && len >= 4 && IsShopAgent(session.CurrentAgent))
                {
                    await HandleShopPacketAsync(session, payload, repo, world);
                }
                else if (ch == 10 && len >= 4 && IsPlazaAgent(session.CurrentAgent))
                {
                    uint msOp = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(0, 4));
                    if (msOp == 5 && payload.Length > 4)
                    {
                        string chatText = ReadCString(payload, 4, payload.Length - 4);
                        byte[] textBytes = Cp949.GetBytes(chatText);
                        var outPkt = new byte[8 + textBytes.Length + 1];
                        BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), 5);
                        BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(4, 4), (uint)session.SessionId);
                        textBytes.CopyTo(outPkt.AsSpan(8));
                        foreach (var m in world.GetRoomMembers(session.CurrentAgent))
                            await SendPacketAsync(m, 10, outPkt);
                    }
                }
                else if (ch == 10 && len >= 4 && IsDiceTownAgent(session.CurrentAgent))
                {
                    await HandleDiceLobbyPacketAsync(session, payload, world);
                }
                else if (ch == 10 && len >= 4 && IsRegionSelectAgent(session.CurrentAgent))
                {
                    uint regOp = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(0, 4));
                    if (regOp == 6 && len > 4 && session.Avatar is not null)
                    {
                        string chatText = ReadCString(payload, 4, len - 4);
                        byte[] textBytes = Cp949.GetBytes(chatText);
                        var outPkt = new byte[8 + textBytes.Length + 1];
                        BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), 6);
                        BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(4, 4), (uint)session.SessionId);
                        textBytes.CopyTo(outPkt.AsSpan(8));
                        foreach (var m in world.GetRoomMembers(session.CurrentAgent))
                            await SendPacketAsync(m, 10, outPkt);
                    }
                }
                else
                {
                    Console.WriteLine($"    [Unhandled Ch{ch}] len={len} agent='{session.CurrentAgent}'");
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Error] #{sid} {ex.Message}");
        }
        finally
        {
            AwardSessionTimeGp(session, repo);
            world.Sessions.TryRemove(sid, out _);
            try { await BroadcastAgentLeaveIfNeededAsync(session, session.CurrentAgent, world); } catch { }
            client.Close();
            Console.WriteLine($"[Disconnected] #{sid} {remote}");
        }
    }

    private static async Task BroadcastAgentLeaveIfNeededAsync(ClientSession session, string agent, WorldState world)
    {
        if (IsChatTownAgent(agent))
            await BroadcastUserLeaveAsync(session, agent, channel: 11, op: session.InChatRoom ? 4u : 2u, world);
        else if (IsShopAgent(agent))
            await BroadcastUserLeaveAsync(session, agent, channel: 10, op: 2, world);
        else if (IsPlazaAgent(agent))
            await BroadcastUserLeaveAsync(session, agent, channel: 10, op: 4, world);
        else if (IsRegionSelectAgent(agent))
            await BroadcastUserLeaveAsync(session, agent, channel: 10, op: 5, world);
        else if (IsDiceTownAgent(agent))
        {
            await LeaveDiceRoomIfInOneAsync(session, agent, world);
            await BroadcastUserLeaveAsync(session, agent, channel: 10, op: 203, world);
        }
    }

    private static async Task SendDiceRoomsAsync(ClientSession target, WorldState world)
    {
        var rooms = world.GetDiceRooms(target.CurrentAgent).Values.OrderBy(r => r.RoomId).ToList();
        using var ms = new MemoryStream();
        Span<byte> buf4 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf4, 204); // 0xCC = RoomList
        ms.Write(buf4);
        ms.WriteByte(0x03); // bit 0: clear list, bit 1: update UI
        foreach (var rm in rooms)
        {
            byte[] titleBytes = Cp949.GetBytes(rm.Title);
            byte titleLen = (byte)Math.Min(titleBytes.Length + 1, 255);
            ms.WriteByte(rm.State);
            BinaryPrimitives.WriteUInt32LittleEndian(buf4, rm.RoomId);
            ms.Write(buf4);
            ms.WriteByte(titleLen);
            ms.Write(titleBytes, 0, titleLen - 1);
            ms.WriteByte(0);
        }
        await SendPacketAsync(target, 10, ms.ToArray());
    }

    private static async Task SendDiceUserCountAsync(ClientSession target, WorldState world)
    {
        int count = world.GetRoomMembers(target.CurrentAgent).Count;
        var resp = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), 210); // 0xD2
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(4, 4), (uint)count);
        await SendPacketAsync(target, 10, resp);
    }

    private static async Task LeaveDiceRoomIfInOneAsync(ClientSession session, string townAgent, WorldState world)
    {
        byte rid = session.CurrentDiceRoomId;
        if (rid == 0) return;
        session.CurrentDiceRoomId = 0;

        var rooms = world.GetDiceRooms(townAgent);
        if (rooms.TryGetValue(rid, out var room))
        {
            int leftSlot = -1;
            List<int> remainingIds;
            bool removeRoom;
            lock (room)
            {
                leftSlot = room.MemberSessionIds.IndexOf(session.SessionId);
                if (leftSlot >= 0) room.MemberSessionIds.RemoveAt(leftSlot);
                removeRoom = room.MemberSessionIds.Count == 0;
                if (!removeRoom && room.HostSessionId == session.SessionId)
                    room.HostSessionId = room.MemberSessionIds[0];
                remainingIds = room.MemberSessionIds.ToList();
            }
            if (removeRoom && rooms.TryRemove(rid, out _))
            {
                var rmPkt = new byte[5];
                BinaryPrimitives.WriteUInt32LittleEndian(rmPkt.AsSpan(0, 4), 206); // 0xCE = RoomRemove
                rmPkt[4] = rid;
                foreach (var m in world.GetRoomMembers(townAgent))
                    await SendPacketAsync(m, 10, rmPkt);
            }
            else if (leftSlot >= 0)
            {
                var leavePkt = new byte[6];
                BinaryPrimitives.WriteUInt32LittleEndian(leavePkt.AsSpan(0, 4), 310); // 0x136 = WaitRoom UserLeave
                leavePkt[4] = 1; // mode=1: other user left
                leavePkt[5] = (byte)leftSlot;
                foreach (var mid in remainingIds)
                {
                    if (world.Sessions.TryGetValue(mid, out var m))
                        await SendPacketAsync(m, 10, leavePkt);
                }
            }
        }
    }

    private static async Task EnterDiceWaitRoomAsync(ClientSession session, DiceRoom room, WorldState world)
    {
        var enterWait = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(enterWait, 300); // 0x12C = Show D1WaitRoom
        await SendPacketAsync(session, 10, enterWait);

        List<int> memberIds;
        int mySlot;
        lock (room)
        {
            memberIds = room.MemberSessionIds.ToList();
            mySlot = memberIds.IndexOf(session.SessionId);
            if (mySlot < 0) mySlot = 0;
        }

        // op=304 (0x130): RoomInfo Snapshot
        byte[] titleBytes = Cp949.GetBytes(room.Title);
        byte titleLen = (byte)Math.Min(titleBytes.Length + 1, 32);
        bool hasPass = !string.IsNullOrEmpty(room.Password);
        int extraPass = hasPass ? 16 : 0;
        var infoPkt = new byte[4 + 4 + 1 + titleLen + 12 + 4 + extraPass];
        BinaryPrimitives.WriteUInt32LittleEndian(infoPkt.AsSpan(0, 4), 304);
        infoPkt[5] = hasPass ? (byte)1 : (byte)0;
        infoPkt[6] = 8; // maxPlayers
        infoPkt[7] = (byte)memberIds.Count;
        infoPkt[8] = titleLen;
        titleBytes.AsSpan(0, titleLen - 1).CopyTo(infoPkt.AsSpan(9));
        int off = 9 + titleLen;
        BinaryPrimitives.WriteUInt32LittleEndian(infoPkt.AsSpan(off, 4), room.RoomId);
        BinaryPrimitives.WriteUInt16LittleEndian(infoPkt.AsSpan(off + 4, 2), 100);
        BinaryPrimitives.WriteUInt32LittleEndian(infoPkt.AsSpan(off + 12, 4), (uint)room.HostSessionId);
        if (hasPass) WriteCString(infoPkt.AsSpan(off + 16, 16), room.Password);
        await SendPacketAsync(session, 10, infoPkt);

        // op=303 (0x12F): WaitRoom Slot/User List (44B entries)
        var slotsPkt = new byte[4 + 1 + memberIds.Count * 44];
        BinaryPrimitives.WriteUInt32LittleEndian(slotsPkt.AsSpan(0, 4), 303);
        slotsPkt[4] = (byte)mySlot;
        for (int i = 0; i < memberIds.Count; i++)
        {
            if (!world.Sessions.TryGetValue(memberIds[i], out var m) || m.Avatar is null) continue;
            int eOff = 5 + i * 44;
            BinaryPrimitives.WriteUInt32LittleEndian(slotsPkt.AsSpan(eOff, 4), (uint)m.SessionId);
            WriteCString(slotsPkt.AsSpan(eOff + 4, 17), m.Avatar.Name);
            WriteCString(slotsPkt.AsSpan(eOff + 21, 19), "4LEAF");
            slotsPkt[eOff + 40] = (byte)i; // +0x24 slotIdx
            slotsPkt[eOff + 41] = 0;       // +0x25 readyFlag
            BinaryPrimitives.WriteUInt16LittleEndian(slotsPkt.AsSpan(eOff + 42, 2), (ushort)m.Avatar.CharId);
        }
        await SendPacketAsync(session, 10, slotsPkt);

        // op=309 (0x135) mode=0: WaitRoom System Welcome Chat
        byte[] sysBytes = Cp949.GetBytes($"[{room.Title}] 대기실에 입장했습니다.");
        var sysPkt = new byte[5 + sysBytes.Length + 1];
        BinaryPrimitives.WriteUInt32LittleEndian(sysPkt.AsSpan(0, 4), 309);
        sysPkt[4] = 0;
        sysBytes.CopyTo(sysPkt.AsSpan(5));
        await SendPacketAsync(session, 10, sysPkt);
    }

    private static async Task HandleDiceLobbyPacketAsync(ClientSession session, byte[] payload, WorldState world)
    {
        uint op = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(0, 4));
        Console.WriteLine($"    -> D1Lobby Ch10 op=0x{op:X} ({op}) len={payload.Length} (agent={session.CurrentAgent})");

        if (op == 0xCA && payload.Length > 4) // 202: Lobby Chat
        {
            string chatText = ReadCString(payload, 4, payload.Length - 4);
            byte[] textBytes = Cp949.GetBytes(chatText);
            var outPkt = new byte[8 + textBytes.Length + 1];
            BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), 209); // 0xD1
            BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(4, 4), (uint)session.SessionId);
            textBytes.CopyTo(outPkt.AsSpan(8));
            foreach (var m in world.GetRoomMembers(session.CurrentAgent))
                await SendPacketAsync(m, 10, outPkt);
        }
        else if (op == 0x135) // 309: User count query
        {
            await SendDiceUserCountAsync(session, world);
        }
        else if (op == 0xC9 && payload.Length >= 6) // 201: Create Room
        {
            int titleLen = payload[4];
            int titleAvail = Math.Min(titleLen, payload.Length - 5);
            string title = titleAvail > 0 ? ReadCString(payload, 5, titleAvail) : "주사위의 잔영";
            int optOff = 5 + titleAvail;
            byte[] opts = new byte[8];
            if (payload.Length >= optOff + 8)
                Array.Copy(payload, optOff, opts, 0, 8);
            string pass = payload.Length >= optOff + 24 ? ReadCString(payload, optOff + 8, 16) : "";

            byte rid = world.AllocDiceRoomId();
            var room = new DiceRoom
            {
                RoomId = rid,
                TownAgent = session.CurrentAgent,
                Title = title,
                HostSessionId = session.SessionId,
                State = 0,
                Options = opts,
                Password = pass
            };
            lock (room) { room.MemberSessionIds.Add(session.SessionId); }
            world.GetDiceRooms(session.CurrentAgent)[rid] = room;
            session.CurrentDiceRoomId = rid;

            byte[] titleBytes = Cp949.GetBytes(room.Title);
            var addPkt = new byte[4 + 1 + 4 + titleBytes.Length + 1];
            BinaryPrimitives.WriteUInt32LittleEndian(addPkt.AsSpan(0, 4), 205); // 0xCD = RoomAdd
            addPkt[4] = room.State;
            BinaryPrimitives.WriteUInt32LittleEndian(addPkt.AsSpan(5, 4), room.RoomId);
            titleBytes.CopyTo(addPkt.AsSpan(9));
            foreach (var m in world.GetRoomMembers(session.CurrentAgent))
                await SendPacketAsync(m, 10, addPkt);

            await EnterDiceWaitRoomAsync(session, room, world);
        }
        else if (op == 0x66 && payload.Length >= 5) // 102: Get Room Info in D1Lobby
        {
            byte rid = payload[4];
            if (world.GetDiceRooms(session.CurrentAgent).TryGetValue(rid, out var room))
            {
                byte[] titleBytes = Cp949.GetBytes(room.Title);
                byte titleLen = (byte)Math.Min(titleBytes.Length + 1, 32);
                string hostName = world.Sessions.TryGetValue(room.HostSessionId, out var host) && host.Avatar is not null
                    ? host.Avatar.Name
                    : "Host";
                byte[] hostBytes = Cp949.GetBytes(hostName);
                int curPlayers;
                lock (room) { curPlayers = room.MemberSessionIds.Count; }

                var resp = new byte[4 + 1 + 4 + 1 + titleLen + 12 + hostBytes.Length + 1];
                BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), 102); // 0x66
                resp[5 + 1] = string.IsNullOrEmpty(room.Password) ? (byte)0 : (byte)1;
                resp[5 + 2] = 8; // maxPlayers
                resp[5 + 3] = (byte)curPlayers;
                resp[9] = titleLen;
                titleBytes.AsSpan(0, titleLen - 1).CopyTo(resp.AsSpan(10));
                int off = 10 + titleLen;
                BinaryPrimitives.WriteUInt16LittleEndian(resp.AsSpan(off + 4, 2), 100);
                hostBytes.CopyTo(resp.AsSpan(off + 12));
                await SendPacketAsync(session, 10, resp);
            }
        }
        else if (op == 0xC8 && payload.Length >= 5) // 200: Join Room
        {
            byte rid = payload[4];
            var rooms = world.GetDiceRooms(session.CurrentAgent);
            if (rooms.TryGetValue(rid, out var room))
            {
                lock (room)
                {
                    if (!room.MemberSessionIds.Contains(session.SessionId))
                        room.MemberSessionIds.Add(session.SessionId);
                }
                session.CurrentDiceRoomId = rid;
                await EnterDiceWaitRoomAsync(session, room, world);
            }
        }
        else if (op == 0x130 && payload.Length > 4 && session.CurrentDiceRoomId != 0) // 304: WaitRoom Chat
        {
            if (world.GetDiceRooms(session.CurrentAgent).TryGetValue(session.CurrentDiceRoomId, out var room))
            {
                string chatText = ReadCString(payload, 4, payload.Length - 4);
                byte[] textBytes = Cp949.GetBytes(chatText);
                var chatPkt = new byte[4 + 1 + 4 + textBytes.Length + 1];
                BinaryPrimitives.WriteUInt32LittleEndian(chatPkt.AsSpan(0, 4), 309); // 0x135
                chatPkt[4] = 1; // mode=1: user chat
                BinaryPrimitives.WriteUInt32LittleEndian(chatPkt.AsSpan(5, 4), (uint)session.SessionId);
                textBytes.CopyTo(chatPkt.AsSpan(9));
                List<int> memberIds;
                lock (room) { memberIds = room.MemberSessionIds.ToList(); }
                foreach (var mid in memberIds)
                {
                    if (world.Sessions.TryGetValue(mid, out var m))
                        await SendPacketAsync(m, 10, chatPkt);
                }
            }
        }
        else if (op == 0x12F && payload.Length >= 8 && session.CurrentDiceRoomId != 0) // 303: WaitRoom Slot State (Ready/Team/Deck)
        {
            if (world.GetDiceRooms(session.CurrentAgent).TryGetValue(session.CurrentDiceRoomId, out var room))
            {
                uint subCmd = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4));
                List<int> memberIds;
                int slotIdx;
                lock (room)
                {
                    memberIds = room.MemberSessionIds.ToList();
                    slotIdx = memberIds.IndexOf(session.SessionId);
                }
                if (slotIdx >= 0)
                {
                    int extraLen = payload.Length - 8;
                    var outPkt = new byte[4 + 1 + 4 + extraLen];
                    BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), 306); // 0x132 = Slot Update
                    outPkt[4] = (byte)slotIdx;
                    BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(5, 4), subCmd);
                    if (extraLen > 0)
                        payload.AsSpan(8).CopyTo(outPkt.AsSpan(9));
                    foreach (var mid in memberIds)
                    {
                        if (world.Sessions.TryGetValue(mid, out var m))
                            await SendPacketAsync(m, 10, outPkt);
                    }
                }
            }
        }
        else if (op == 0x67 && payload.Length >= 8) // 103: Dice.dll version report
        {
            uint diceVer = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4));
            Console.WriteLine($"    -> D1WaitRoom Dice.dll version=0x{diceVer:X8}");
        }
        else if (op == 0x12E && payload.Length >= 5 && session.CurrentDiceRoomId != 0) // 302: Room Settings Update
        {
            if (world.GetDiceRooms(session.CurrentAgent).TryGetValue(session.CurrentDiceRoomId, out var room))
            {
                var outPkt = new byte[payload.Length];
                BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), 305); // 0x131 = RoomSettingsUpdate
                payload.AsSpan(4).CopyTo(outPkt.AsSpan(4));
                List<int> memberIds;
                lock (room) { memberIds = room.MemberSessionIds.ToList(); }
                foreach (var mid in memberIds)
                {
                    if (world.Sessions.TryGetValue(mid, out var m))
                        await SendPacketAsync(m, 10, outPkt);
                }
            }
        }
        else if (op == 0xBC4 && session.CurrentDiceRoomId != 0) // 3012: Start Dice Game
        {
            if (world.GetDiceRooms(session.CurrentAgent).TryGetValue(session.CurrentDiceRoomId, out var room))
            {
                room.State = 1; // playing
                List<int> memberIds;
                lock (room) { memberIds = room.MemberSessionIds.ToList(); }
                var startPkt = new byte[12];
                BinaryPrimitives.WriteUInt32LittleEndian(startPkt.AsSpan(0, 4), 0xBC5); // 3013 -> Dice.dll
                BinaryPrimitives.WriteUInt32LittleEndian(startPkt.AsSpan(4, 4), (uint)room.RoomId);
                BinaryPrimitives.WriteUInt32LittleEndian(startPkt.AsSpan(8, 4), (uint)memberIds.Count);
                foreach (var mid in memberIds)
                {
                    if (world.Sessions.TryGetValue(mid, out var m))
                        await SendPacketAsync(m, 10, startPkt);
                }
            }
        }
        else if (op == 0x138B && payload.Length > 5 && session.CurrentDiceRoomId != 0) // 5003: In-game Dice Chat
        {
            if (world.GetDiceRooms(session.CurrentAgent).TryGetValue(session.CurrentDiceRoomId, out var room))
            {
                byte color = payload[4];
                string chatText = ReadCString(payload, 5, payload.Length - 5);
                byte[] textBytes = Cp949.GetBytes(chatText);
                var outPkt = new byte[4 + 4 + 1 + textBytes.Length + 1];
                BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), 0x138B);
                BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(4, 4), (uint)session.SessionId);
                outPkt[8] = color;
                textBytes.CopyTo(outPkt.AsSpan(9));
                List<int> memberIds;
                lock (room) { memberIds = room.MemberSessionIds.ToList(); }
                foreach (var mid in memberIds)
                {
                    if (world.Sessions.TryGetValue(mid, out var m))
                        await SendPacketAsync(m, 10, outPkt);
                }
            }
        }
        else if (op >= 0xFA0 && op <= 0x138A && session.CurrentDiceRoomId != 0) // Dice.dll in-game sync relay
        {
            if (world.GetDiceRooms(session.CurrentAgent).TryGetValue(session.CurrentDiceRoomId, out var room))
            {
                List<int> memberIds;
                lock (room) { memberIds = room.MemberSessionIds.ToList(); }
                foreach (var mid in memberIds)
                {
                    if (world.Sessions.TryGetValue(mid, out var m))
                        await SendPacketAsync(m, 10, payload);
                }
            }
        }
        else if (op == 0x12C) // 300: Leave WaitRoom -> Return to D1Lobby
        {
            await LeaveDiceRoomIfInOneAsync(session, session.CurrentAgent, world);
            var backLobby = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(backLobby, 200); // 0xC8 = Show D1Lobby
            await SendPacketAsync(session, 10, backLobby);
        }
    }

    private static async Task HandleChannel3PacketAsync(ClientSession session, byte[] payload, GameRepository repo, WorldState world)
    {
        ReadOnlySpan<byte> targetPtr = payload.AsSpan(0, 4);
        uint op = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4));
        Console.WriteLine($"    -> Channel 3 op={op} len={payload.Length} (avatar={session.Avatar?.Name})");

        if (op == 6 && payload.Length >= 24 && session.Avatar is not null)
        {
            string receiverName = ReadCString(payload, 8, 16);
            string message = ReadCString(payload, 24, payload.Length - 24);
            long memoId = repo.SendMemo(session.Avatar.Name, receiverName, message);
            Console.WriteLine($"    -> Memo #{memoId} saved: '{session.Avatar.Name}' -> '{receiverName}': '{message}'");

            var ack = new byte[8];
            targetPtr.CopyTo(ack.AsSpan(0, 4));
            BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(4, 4), 0); // 0 = OK
            await SendPacketAsync(session, 3, ack);
        }
        else if (op == 0x0A && payload.Length >= 9)
        {
            string targetName = ReadCString(payload, 8, payload.Length - 8);
            var targetSession = world.Sessions.Values.FirstOrDefault(s =>
                s.Avatar is not null && s.Avatar.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase));

            if (targetSession is not null)
            {
                string agent = string.IsNullOrEmpty(targetSession.CurrentAgent) ? "MainStreet" : targetSession.CurrentAgent;
                byte[] agentBytes = Cp949.GetBytes(agent);
                byte[] infoBytes = Cp949.GetBytes(targetName);
                var resp = new byte[8 + 1 + agentBytes.Length + 2 + infoBytes.Length + 1];
                targetPtr.CopyTo(resp.AsSpan(0, 4));
                BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(4, 4), 0);
                resp[8] = (byte)Math.Min(agentBytes.Length, 255);
                agentBytes.AsSpan(0, resp[8]).CopyTo(resp.AsSpan(9));
                int off = 9 + resp[8];
                resp[off] = 0;
                resp[off + 1] = 0;
                infoBytes.CopyTo(resp.AsSpan(off + 2));
                await SendPacketAsync(session, 3, resp);
            }
            else
            {
                var resp = new byte[8];
                targetPtr.CopyTo(resp.AsSpan(0, 4));
                BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(4, 4), 3); // 3 = Not found
                await SendPacketAsync(session, 3, resp);
            }
        }
        else
        {
            var ack = new byte[8];
            targetPtr.CopyTo(ack.AsSpan(0, 4));
            BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(4, 4), 0);
            await SendPacketAsync(session, 3, ack);
        }
    }

    private static async Task SendLobbyInitAsync(ClientSession target, WorldState world)
    {
        var lobbyMembers = world.GetRoomMembers(target.CurrentAgent).Where(m => !m.InChatRoom && m.Avatar is not null).ToList();
        // ChatTownMap Ch11 op=0: [uint32 0][byte flag=0][N * 42B]
        var listPkt = new byte[5 + lobbyMembers.Count * 42];
        BinaryPrimitives.WriteUInt32LittleEndian(listPkt.AsSpan(0, 4), 0);
        listPkt[4] = 0;
        for (int i = 0; i < lobbyMembers.Count; i++)
        {
            var m = lobbyMembers[i];
            var entry = listPkt.AsSpan(5 + i * 42, 42);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0, 4), (uint)m.SessionId);
            WriteCString(entry.Slice(4, 17), m.Avatar!.Name);
            WriteCString(entry.Slice(21, 21), m.Avatar.GuildName);
        }
        await SendPacketAsync(target, 11, listPkt);
        await SendTownRoomsAsync(target, world);
    }

    private static async Task BroadcastLobbyUserEnterAsync(ClientSession joined, WorldState world)
    {
        if (joined.Avatar is null) return;
        var resp = new byte[4 + 42];
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), 1); // ChatTownMap Ch11 op=1 UserEnter
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(4, 4), (uint)joined.SessionId);
        WriteCString(resp.AsSpan(8, 17), joined.Avatar.Name);
        WriteCString(resp.AsSpan(25, 21), joined.Avatar.GuildName);
        foreach (var m in world.GetRoomMembers(joined.CurrentAgent).Where(m => !m.InChatRoom && m.SessionId != joined.SessionId))
            await SendPacketAsync(m, 11, resp);
    }

    private static async Task SendTownRoomsAsync(ClientSession target, WorldState world)
    {
        var rooms = world.GetTownRooms(target.CurrentAgent);
        using var ms = new MemoryStream();
        Span<byte> buf4 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf4, 3); // ChatTownMap Ch11 op=3 RoomList
        ms.Write(buf4);
        ms.WriteByte(0x03); // bit0: clear/init, bit1: refresh UI
        foreach (var rm in rooms)
        {
            byte[] titleBytes = Cp949.GetBytes(rm.Title);
            byte tLen = (byte)Math.Min(titleBytes.Length + 1, 255);
            BinaryPrimitives.WriteUInt16LittleEndian(buf4.Slice(0, 2), rm.RoomId);
            ms.Write(buf4.Slice(0, 2)); // uint16 roomId
            ms.WriteByte(2);            // status = 2 (open)
            ms.WriteByte(rm.Flags);     // lock/flags
            ms.WriteByte(0);            // type
            ms.WriteByte(rm.MaxUsers);
            ms.WriteByte(rm.CurUsers);
            ms.WriteByte(tLen);
            ms.Write(titleBytes, 0, tLen - 1);
            ms.WriteByte(0);
        }
        await SendPacketAsync(target, 11, ms.ToArray());
    }

    private static byte[] BuildRoomInfoPacket(uint op, TownRoom rm, int ownerSessionId)
    {
        byte[] titleBytes = Cp949.GetBytes(rm.Title);
        byte tLen = (byte)Math.Min(titleBytes.Length + 1, 255);
        // [uint32 op][uint16 roomId][5B hdr: status=1, flags=1(no pw), type=0, max, cur=0][byte tLen][title\0][uint32 0][uint32 owner]
        var pkt = new byte[4 + 2 + 5 + 1 + tLen + 8];
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(0, 4), op);
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(4, 2), rm.RoomId);
        pkt[6] = 1;           // status
        pkt[7] = 0x01;        // bit 0 = 1 (no 16B password follows)
        pkt[8] = 0;           // type
        pkt[9] = rm.MaxUsers;
        pkt[10] = 0;          // 0 inline user structs (members sent via Ch11 op=2)
        pkt[11] = tLen;
        titleBytes.AsSpan(0, tLen - 1).CopyTo(pkt.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(12 + tLen + 4, 4), (uint)ownerSessionId);
        return pkt;
    }

    private static byte[] BuildChatRoomUserEntry(ClientSession m, byte slot, uint opPrefix = 0, bool includeOp = false)
    {
        int offset = includeOp ? 4 : 0;
        var buf = new byte[offset + 83];
        if (includeOp) BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), opPrefix);
        var entry = buf.AsSpan(offset, 83);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0, 4), (uint)m.SessionId);
        WriteCString(entry.Slice(4, 17), m.Avatar!.Name);
        WriteCString(entry.Slice(21, 21), m.Avatar.GuildName);
        m.Avatar.EquipBlob.AsSpan(0, Math.Min(16, m.Avatar.EquipBlob.Length)).CopyTo(entry.Slice(44, 16));
        entry[80] = 0;
        entry[81] = slot;
        entry[82] = 0;
        return buf;
    }

    private static async Task SendChatRoomInitAsync(ClientSession target, WorldState world)
    {
        ushort roomId = target.CurrentChatRoomId == 0 ? (ushort)1 : target.CurrentChatRoomId;
        var rooms = world.GetTownRooms(target.CurrentAgent);
        var rm = rooms.FirstOrDefault(r => r.RoomId == roomId) ?? rooms.FirstOrDefault()
            ?? new TownRoom(roomId, target.CurrentAgent, "4LEAF 자유방", 1, 8, 0x01);

        // Ch11 op=0 Room Info
        await SendPacketAsync(target, 11, BuildRoomInfoPacket(0, rm, target.SessionId));

        // Ch11 op=2 Room UserList: [uint32 2][N * 83B]
        var members = world.GetRoomMembers(target.CurrentAgent)
            .Where(m => m.InChatRoom && m.CurrentChatRoomId == roomId && m.Avatar is not null)
            .ToList();
        var listPkt = new byte[4 + members.Count * 83];
        BinaryPrimitives.WriteUInt32LittleEndian(listPkt.AsSpan(0, 4), 2);
        for (int i = 0; i < members.Count; i++)
            BuildChatRoomUserEntry(members[i], (byte)i).CopyTo(listPkt.AsSpan(4 + i * 83, 83));
        await SendPacketAsync(target, 11, listPkt);

        // Ch11 op=7 System Chat: [uint32 7][byte 0][text\0]
        byte[] msgBytes = Cp949.GetBytes($"[{rm.Title}] 채팅방에 입장했습니다.");
        var sysPkt = new byte[5 + msgBytes.Length + 1];
        BinaryPrimitives.WriteUInt32LittleEndian(sysPkt.AsSpan(0, 4), 7);
        sysPkt[4] = 0;
        msgBytes.CopyTo(sysPkt.AsSpan(5));
        await SendPacketAsync(target, 11, sysPkt);
    }

    private static async Task SendUserListPacketAsync(ClientSession target, ushort channel, uint op, byte flagByte, WorldState world)
    {
        var members = world.GetRoomMembers(target.CurrentAgent);
        // [uint32 op][byte flag][N * 42B entries]
        // 42B entry: [0..3 uint32 sessionId][4..20 char[17] name][21..41 char[21] guild/extra]
        var resp = new byte[4 + 1 + members.Count * 42];
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), op);
        resp[4] = flagByte;

        for (int i = 0; i < members.Count; i++)
        {
            var m = members[i];
            var entry = resp.AsSpan(5 + i * 42, 42);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0, 4), (uint)m.SessionId);
            WriteCString(entry.Slice(4, 17), m.Avatar!.Name);
            WriteCString(entry.Slice(21, 21), m.Avatar.GuildName);
        }
        await SendPacketAsync(target, channel, resp);
    }

    private static async Task BroadcastUserEnterAsync(ClientSession joined, ushort channel, uint op, WorldState world)
    {
        if (joined.Avatar is null) return;
        var resp = new byte[4 + 42];
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), op);
        var entry = resp.AsSpan(4, 42);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0, 4), (uint)joined.SessionId);
        WriteCString(entry.Slice(4, 17), joined.Avatar.Name);
        WriteCString(entry.Slice(21, 21), joined.Avatar.GuildName);

        foreach (var m in world.GetRoomMembers(joined.CurrentAgent))
        {
            if (m.SessionId != joined.SessionId)
                await SendPacketAsync(m, channel, resp);
        }
    }

    private static async Task BroadcastUserLeaveAsync(ClientSession left, string agent, ushort channel, uint op, WorldState world)
    {
        var resp = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), op);
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(4, 4), (uint)left.SessionId);
        foreach (var m in world.GetRoomMembers(agent))
        {
            if (m.SessionId != left.SessionId)
                await SendPacketAsync(m, channel, resp);
        }
    }

    private static async Task SendChatPacketAsync(ClientSession target, ushort channel, uint op, string message)
    {
        byte[] textBytes = Cp949.GetBytes(message);
        var outPkt = new byte[8 + textBytes.Length + 1];
        BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), op);
        BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(4, 4), (uint)target.SessionId);
        textBytes.CopyTo(outPkt.AsSpan(8));
        await SendPacketAsync(target, channel, outPkt);
    }

    private static async Task HandleShopPacketAsync(ClientSession session, byte[] payload, GameRepository repo, WorldState world)
    {
        uint shopOp = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(0, 4));
        bool isCardShop = session.CurrentAgent.Equals("CardShop", StringComparison.OrdinalIgnoreCase);
        Console.WriteLine($"    -> Shop Ch10 op=0x{shopOp:X} len={payload.Length} (agent={session.CurrentAgent})");

        if (isCardShop)
        {
            await HandleCardShopPacketAsync(session, shopOp, payload, repo, world);
            return;
        }

        if (shopOp == 1 && payload.Length >= 6)
        {
            byte subType = payload[5];
            var items = world.Catalog.GetBySubType(subType, limit: 50);
            var resp = new byte[4 + items.Count * 4];
            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), 6); // opcode 6 = ItemList
            for (int i = 0; i < items.Count; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(4 + i * 4, 4), items[i].ItemId);
            await SendPacketAsync(session, 10, resp);
        }
        else if (shopOp == 2 && payload.Length >= 8 && session.Avatar is not null)
        {
            // Select/Inspect shop item -> respond with op=7 [uint32 7][uint32 itemId][uint32 gp][uint32 price][byte flag=0]
            uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4));
            const uint defaultPrice = 500;
            var resp = new byte[17];
            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), 7);
            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(4, 4), itemId);
            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(8, 4), session.Avatar.Gp);
            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(12, 4), defaultPrice);
            resp[16] = 0;
            await SendPacketAsync(session, 10, resp);
        }
        else if (shopOp == 3 && payload.Length >= 8 && session.Avatar is not null)
        {
            // Sell owned item -> remove from avatar_items, sync blobs, and refund 250 GP
            uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4));
            if (repo.RemoveAvatarItem(session.Avatar.Id, itemId))
            {
                const int refundGp = 250;
                var (ok, newGp, newFp) = repo.AdjustPoints(session.Avatar.Id, refundGp, 0, $"Sell item {itemId}");
                if (ok)
                {
                    session.Avatar = SyncBagAndEquipBlobs(session.Avatar with { Gp = newGp, Fp = newFp }, repo);
                    Console.WriteLine($"    -> Shop Sell OK: item={itemId} newGP={newGp}");
                }
            }
        }
        else if (shopOp == 4 && payload.Length >= 8 && session.Avatar is not null)
        {
            // Buy shop item -> deduct GP, persist to avatar_items, and sync EquipBlob + ExtraBlob
            uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4));
            if (world.Catalog.TryGetItem(itemId, out var item))
            {
                const int defaultPrice = 500;
                var (ok, newGp, newFp) = repo.AdjustPoints(session.Avatar.Id, -defaultPrice, 0, $"Buy {item.Name}");
                if (ok)
                {
                    int nextPos = repo.GetAvatarItems(session.Avatar.Id).Count;
                    repo.AddAvatarItem(session.Avatar.Id, itemId, pos: nextPos, subType: item.SubType, isEquipped: true);
                    session.Avatar = SyncBagAndEquipBlobs(session.Avatar with { Gp = newGp, Fp = newFp }, repo);
                    Console.WriteLine($"    -> Shop Buy OK: item={itemId} '{item.Name}' newGP={newGp}");
                }
            }
        }
    }

    private static async Task HandleCardShopPacketAsync(ClientSession session, uint shopOp, byte[] payload, GameRepository repo, WorldState world)
    {
        if (shopOp == 1 && payload.Length >= 5)
        {
            byte subType = payload[4];
            var cards = world.Catalog.GetCardsBySubType(subType, limit: 50);
            var resp = new byte[4 + cards.Count * 4];
            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), 6); // CardList
            for (int i = 0; i < cards.Count; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(4 + i * 4, 4), cards[i].CardId);
            await SendPacketAsync(session, 10, resp);
        }
        else if (shopOp == 2 && payload.Length >= 8 && session.Avatar is not null)
        {
            uint cardId = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4));
            const uint cardPrice = 300;
            var resp = new byte[17];
            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), 7);
            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(4, 4), cardId);
            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(8, 4), session.Avatar.Gp);
            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(12, 4), cardPrice);
            resp[16] = 0;
            await SendPacketAsync(session, 10, resp);
        }
        else if (shopOp == 3 && payload.Length >= 8 && session.Avatar is not null)
        {
            uint cardId = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4));
            var owned = repo.GetAvatarCards(session.Avatar.Id).FirstOrDefault(c => c.CardId == cardId && c.Quantity > 0);
            if (owned is not null)
            {
                const int sellPrice = 150;
                repo.AddAvatarCard(session.Avatar.Id, cardId, -1);
                var (ok, newGp, newFp) = repo.AdjustPoints(session.Avatar.Id, sellPrice, 0, $"Sell Card {cardId}");
                if (ok)
                {
                    session.Avatar = session.Avatar with { Gp = newGp, Fp = newFp };
                    Console.WriteLine($"    -> CardShop Sell OK: card={cardId} newGP={newGp}");
                }
            }
        }
        else if (shopOp == 4 && payload.Length >= 5 && session.Avatar is not null)
        {
            byte subType = payload[4];
            var pool = world.Catalog.GetCardsBySubType(subType, limit: 150);
            if (pool.Count > 0)
            {
                var card = pool[Random.Shared.Next(pool.Count)];
                const int packPrice = 300;
                var (ok, newGp, newFp) = repo.AdjustPoints(session.Avatar.Id, -packPrice, 0, $"Buy CardPack {card.Name}");
                if (ok)
                {
                    session.Avatar = session.Avatar with { Gp = newGp, Fp = newFp };
                    repo.AddAvatarCard(session.Avatar.Id, card.CardId, 1);
                    Console.WriteLine($"    -> CardShop Pack OK: card={card.CardId} '{card.Name}' newGP={newGp}");
                }
            }
        }
        else if (shopOp == 5 && payload.Length >= 8 && session.Avatar is not null)
        {
            uint cardId = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4));
            if (world.Catalog.TryGetCard(cardId, out var card))
            {
                const int cardPrice = 300;
                var (ok, newGp, newFp) = repo.AdjustPoints(session.Avatar.Id, -cardPrice, 0, $"Buy Card {card.Name}");
                if (ok)
                {
                    session.Avatar = session.Avatar with { Gp = newGp, Fp = newFp };
                    repo.AddAvatarCard(session.Avatar.Id, cardId, 1);
                    Console.WriteLine($"    -> CardShop Buy OK: card={cardId} '{card.Name}' newGP={newGp}");
                }
            }
        }
    }

    private static async Task HandleChatTownPacketAsync(ClientSession session, ushort ch, byte[] payload, WorldState world)
    {
        uint op = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(0, 4));
        Console.WriteLine($"    -> ChatTown Ch{ch} op=0x{op:X} len={payload.Length} (agent={session.CurrentAgent}, inRoom={session.InChatRoom})");

        if (ch == 11 && !session.InChatRoom)
        {
            if (op == 0 && payload.Length >= 6 && session.Avatar is not null)
            {
                // Enter ChatRoom from ChatTownMap: [uint32 0][uint16 roomId]
                ushort reqId = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(4, 2));
                var rooms = world.GetTownRooms(session.CurrentAgent);
                var rm = rooms.FirstOrDefault(r => r.RoomId == reqId) ?? rooms.FirstOrDefault();
                if (rm is null) return;
                ushort roomId = rm.RoomId;

                var leavePkt = new byte[8];
                BinaryPrimitives.WriteUInt32LittleEndian(leavePkt.AsSpan(0, 4), 2); // ChatTownMap Ch11 op=2 UserLeave
                BinaryPrimitives.WriteUInt32LittleEndian(leavePkt.AsSpan(4, 4), (uint)session.SessionId);
                foreach (var m in world.GetRoomMembers(session.CurrentAgent).Where(m => !m.InChatRoom && m.SessionId != session.SessionId))
                    await SendPacketAsync(m, 11, leavePkt);

                session.InChatRoom = true;
                session.CurrentChatRoomId = roomId;

                // Close Ch11 and send Ch10 op=4 so ChatTown::OnConnected(11) toggles 0->1 (ChatRoom)
                await SendPacketAsync(session, 0, [0x03, 0x00, 0x0B, 0x00]); // CloseChannel(11)
                await SendPacketAsync(session, 10, [0x04, 0x00, 0x00, 0x00]); // Ch10 op=4 -> OpenCh(11)

                byte slot = (byte)Math.Max(0, world.GetRoomMembers(session.CurrentAgent).Count(m => m.InChatRoom && m.CurrentChatRoomId == roomId) - 1);
                var enterPkt = BuildChatRoomUserEntry(session, slot, opPrefix: 3, includeOp: true); // ChatRoom Ch11 op=3 UserEnter
                foreach (var m in world.GetRoomMembers(session.CurrentAgent).Where(m => m.InChatRoom && m.CurrentChatRoomId == roomId && m.SessionId != session.SessionId))
                    await SendPacketAsync(m, 11, enterPkt);
                return;
            }
            if (op == 1 && payload.Length >= 6 && session.Avatar is not null)
            {
                // Empty slot clicked -> reserve slot and reply Ch11 op=4 (6B) to open CreateRoom dialog
                ushort slotId = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(4, 2));
                session.PendingChatRoomSlot = slotId;
                var resp = new byte[6];
                BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), 4); // ChatTownMap Ch11 op=4 RoomAdd/Reserve
                BinaryPrimitives.WriteUInt16LittleEndian(resp.AsSpan(4, 2), slotId);
                await SendPacketAsync(session, 11, resp);
                return;
            }
            if (op == 2)
            {
                // Cancel CreateRoom -> remove reserved slot via Ch11 op=5
                if (session.PendingChatRoomSlot != 0)
                {
                    var remPkt = new byte[6];
                    BinaryPrimitives.WriteUInt32LittleEndian(remPkt.AsSpan(0, 4), 5); // ChatTownMap Ch11 op=5 RoomRemove
                    BinaryPrimitives.WriteUInt16LittleEndian(remPkt.AsSpan(4, 2), session.PendingChatRoomSlot);
                    await SendPacketAsync(session, 11, remPkt);
                    session.PendingChatRoomSlot = 0;
                }
                return;
            }
            if (op == 3 && payload.Length >= 8 && session.Avatar is not null)
            {
                // CreateRoom from ChatTownMap: [uint32 3][byte roomType][byte maxUsers][byte lockFlag][byte titleLen][title\0][optional 16B pw]
                byte maxUsers = payload[5] == 0 ? (byte)8 : payload[5];
                byte lockFlag = payload[6];
                byte titleLen = payload[7];
                string title = titleLen > 0 && 8 + titleLen <= payload.Length
                    ? ReadCString(payload, 8, titleLen)
                    : $"{session.Avatar.Name}의 방";
                if (string.IsNullOrWhiteSpace(title)) title = $"{session.Avatar.Name}의 방";

                var rooms = world.GetTownRooms(session.CurrentAgent);
                ushort newId = session.PendingChatRoomSlot != 0
                    ? session.PendingChatRoomSlot
                    : (rooms.Count == 0 ? (ushort)1 : (ushort)(rooms.Max(r => r.RoomId) + 1));
                session.PendingChatRoomSlot = 0;
                byte flags = (byte)(lockFlag == 0 ? 0x01 : 0x00);
                var rm = new TownRoom(newId, session.CurrentAgent, title, 1, maxUsers, flags);
                lock (rooms) { rooms.Add(rm); }

                var leavePkt = new byte[8];
                BinaryPrimitives.WriteUInt32LittleEndian(leavePkt.AsSpan(0, 4), 2); // ChatTownMap Ch11 op=2 UserLeave
                BinaryPrimitives.WriteUInt32LittleEndian(leavePkt.AsSpan(4, 4), (uint)session.SessionId);
                foreach (var m in world.GetRoomMembers(session.CurrentAgent).Where(m => !m.InChatRoom && m.SessionId != session.SessionId))
                    await SendPacketAsync(m, 11, leavePkt);

                session.InChatRoom = true;
                session.CurrentChatRoomId = newId;

                await SendPacketAsync(session, 0, [0x03, 0x00, 0x0B, 0x00]); // CloseChannel(11)
                await SendPacketAsync(session, 10, [0x04, 0x00, 0x00, 0x00]); // Ch10 op=4 -> OpenCh(11) in ChatRoom
                return;
            }
            if (op == 4 && payload.Length > 4)
            {
                // Lobby Chat: [uint32 4][text\0] -> broadcast Ch11 op=8 [uint32 8][uint32 sessionId][text\0]
                string chatText = ReadCString(payload, 4, payload.Length - 4);
                byte[] textBytes = Cp949.GetBytes(chatText);
                var outPkt = new byte[8 + textBytes.Length + 1];
                BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), 8);
                BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(4, 4), (uint)session.SessionId);
                textBytes.CopyTo(outPkt.AsSpan(8));
                foreach (var m in world.GetRoomMembers(session.CurrentAgent).Where(m => !m.InChatRoom))
                    await SendPacketAsync(m, 11, outPkt);
                return;
            }
        }
        else if (ch == 11 && session.InChatRoom)
        {
            if (op == 1 && payload.Length > 4)
            {
                // ChatRoom Chat: [uint32 1][text\0] -> broadcast Ch11 op=6 [uint32 6][uint32 sessionId][byte chatType=1][text\0]
                string chatText = ReadCString(payload, 4, payload.Length - 4);
                byte[] textBytes = Cp949.GetBytes(chatText);
                var outPkt = new byte[9 + textBytes.Length + 1];
                BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), 6);
                BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(4, 4), (uint)session.SessionId);
                outPkt[8] = 1; // normal chat
                textBytes.CopyTo(outPkt.AsSpan(9));
                foreach (var m in world.GetRoomMembers(session.CurrentAgent).Where(m => m.InChatRoom && m.CurrentChatRoomId == session.CurrentChatRoomId))
                    await SendPacketAsync(m, 11, outPkt);
                return;
            }
            if (op == 3 && payload.Length >= 5)
            {
                // ChatRoom Action/Move: [uint32 3][byte subOp][data...] -> broadcast Ch11 op=8 [uint32 8][uint32 sessionId][byte subOp][data...]
                if (payload.Length >= 6 && payload[4] == 2)
                    session.PosX = payload[5];
                var outPkt = new byte[8 + (payload.Length - 4)];
                BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), 8);
                BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(4, 4), (uint)session.SessionId);
                payload.AsSpan(4).CopyTo(outPkt.AsSpan(8));
                foreach (var m in world.GetRoomMembers(session.CurrentAgent).Where(m => m.InChatRoom && m.CurrentChatRoomId == session.CurrentChatRoomId))
                    await SendPacketAsync(m, 11, outPkt);
                return;
            }
            if (op == 0)
            {
                // ChatRoom Exit: [uint32 0]
                ushort oldRoom = session.CurrentChatRoomId;
                var leavePkt = new byte[8];
                BinaryPrimitives.WriteUInt32LittleEndian(leavePkt.AsSpan(0, 4), 4); // ChatRoom Ch11 op=4 UserLeave
                BinaryPrimitives.WriteUInt32LittleEndian(leavePkt.AsSpan(4, 4), (uint)session.SessionId);
                foreach (var m in world.GetRoomMembers(session.CurrentAgent).Where(m => m.InChatRoom && m.CurrentChatRoomId == oldRoom && m.SessionId != session.SessionId))
                    await SendPacketAsync(m, 11, leavePkt);

                session.InChatRoom = false;
                session.CurrentChatRoomId = 0;
                await SendPacketAsync(session, 0, [0x03, 0x00, 0x0B, 0x00]); // CloseChannel(11)
                await SendPacketAsync(session, 10, [0x04, 0x00, 0x00, 0x00]); // Ch10 op=4 -> OpenCh(11) in ChatTownMap
                return;
            }
        }

        // Legacy/fallback chat (op=8) or move (op=5)
        if (op == 8 && payload.Length > 4)
        {
            string chatText = ReadCString(payload, 4, payload.Length - 4);
            byte[] textBytes = Cp949.GetBytes(chatText);
            var outPkt = new byte[8 + textBytes.Length + 1];
            BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), 8); // opcode 8 = Chat
            BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(4, 4), (uint)session.SessionId);
            textBytes.CopyTo(outPkt.AsSpan(8));
            foreach (var m in world.GetRoomMembers(session.CurrentAgent))
                await SendPacketAsync(m, ch, outPkt);
        }
        else if (op == 5 && payload.Length >= 8)
        {
            ushort x = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(4, 2));
            ushort y = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(6, 2));
            session.PosX = x;
            session.PosY = y;

            var outPkt = new byte[10];
            BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), 5); // opcode 5 = Move
            BinaryPrimitives.WriteUInt16LittleEndian(outPkt.AsSpan(4, 2), (ushort)session.SessionId);
            BinaryPrimitives.WriteUInt16LittleEndian(outPkt.AsSpan(6, 2), x);
            BinaryPrimitives.WriteUInt16LittleEndian(outPkt.AsSpan(8, 2), y);
            foreach (var m in world.GetRoomMembers(session.CurrentAgent))
                await SendPacketAsync(m, ch, outPkt);
        }
    }

    private static AvatarRecord SyncBagAndEquipBlobs(AvatarRecord av, GameRepository repo)
    {
        var items = repo.GetAvatarItems(av.Id);
        var extra = new byte[160];
        var equip = new byte[16];

        int count = Math.Min(items.Count, 32);
        for (int i = 0; i < count; i++)
        {
            var item = items[i];
            int slotOff = 4 + i * 4;
            BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(slotOff, 2), (ushort)item.ItemId);
            BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(slotOff + 2, 2), (ushort)item.SubType);
            if (item.IsEquipped)
            {
                extra[i >> 3] |= (byte)(1 << (i & 7));
                int slotIdx = item.SubType >= 3 && item.SubType <= 9 ? item.SubType - 3 : -1;
                if (slotIdx < 0 || BinaryPrimitives.ReadUInt16LittleEndian(equip.AsSpan(slotIdx * 2, 2)) != 0)
                {
                    slotIdx = -1;
                    for (int s = 0; s < 8; s++)
                    {
                        if (BinaryPrimitives.ReadUInt16LittleEndian(equip.AsSpan(s * 2, 2)) == 0)
                        {
                            slotIdx = s;
                            break;
                        }
                    }
                }
                if (slotIdx >= 0)
                    BinaryPrimitives.WriteUInt16LittleEndian(equip.AsSpan(slotIdx * 2, 2), (ushort)item.ItemId);
            }
        }

        repo.UpdateAvatarEquipBlob(av.Id, equip);
        repo.UpdateAvatarExtraBlob(av.Id, extra);
        return av with { EquipBlob = equip, ExtraBlob = extra };
    }

    private static (uint ElapsedSeconds, uint EarnedGp) AwardSessionTimeGp(ClientSession session, GameRepository repo)
    {
        if (session.Avatar is null) return (0, 0);
        uint elapsedSec = (uint)Math.Max(1L, (long)(DateTimeOffset.UtcNow - session.ConnectedAt).TotalSeconds);
        uint earnedGp = Math.Max(1u, elapsedSec / 60u);
        if (!session.SessionGpAwarded)
        {
            session.SessionGpAwarded = true;
            var (ok, newGp, newFp) = repo.AdjustPoints(session.Avatar.Id, (int)earnedGp, 0, $"SessionTime ({elapsedSec}s)");
            if (ok)
            {
                session.Avatar = session.Avatar with { Gp = newGp, Fp = newFp };
                Console.WriteLine($"    -> Session GP awarded: +{earnedGp} GP ({elapsedSec}s) -> total={newGp} GP (avatar={session.Avatar.Name})");
            }
        }
        return (elapsedSec, earnedGp);
    }

    private static void WriteAvatarStruct(Span<byte> dest, AvatarRecord av)
    {
        dest.Clear();
        dest[0x00] = av.CharId;
        WriteCString(dest.Slice(0x01, 20), av.Name);
        dest[0x15] = (byte)Math.Clamp(av.Level - 1, 0, 254);
        av.EquipBlob.AsSpan(0, Math.Min(16, av.EquipBlob.Length)).CopyTo(dest.Slice(0x1C, 16));
        if (!string.IsNullOrEmpty(av.GuildName))
            WriteCString(dest.Slice(0x54, 24), av.GuildName);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(0x6C, 4), av.Gp);
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(0x70, 2), av.Fp);
    }

    private static string ReadCString(byte[] buf, int offset, int maxLen)
    {
        if (offset >= buf.Length || maxLen <= 0) return "";
        int avail = Math.Min(maxLen, buf.Length - offset);
        int end = 0;
        while (end < avail && buf[offset + end] != 0) end++;
        return end == 0 ? "" : Cp949.GetString(buf, offset, end);
    }

    private static void WriteCString(Span<byte> dest, string text)
    {
        dest.Clear();
        if (string.IsNullOrEmpty(text) || dest.Length <= 1) return;
        byte[] bytes = Cp949.GetBytes(text);
        int n = Math.Min(bytes.Length, dest.Length - 1);
        bytes.AsSpan(0, n).CopyTo(dest);
    }

    private static Task SendErrorAsync(ClientSession session, ushort ch, ReadOnlySpan<byte> targetPtr, uint errCode)
    {
        var resp = new byte[12];
        targetPtr.CopyTo(resp.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(4, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(8, 4), errCode);
        return SendPacketAsync(session, ch, resp);
    }

    private static async Task SendPacketAsync(ClientSession session, ushort ch, byte[] payload)
    {
        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(0, 2), ch);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2, 2), (ushort)payload.Length);
        payload.CopyTo(frame.AsSpan(4));
        await session.SendLock.WaitAsync();
        try
        {
            await session.Stream.WriteAsync(frame);
            await session.Stream.FlushAsync();
        }
        finally
        {
            session.SendLock.Release();
        }
        LogPacket("S->C", ch, payload);
    }

    private static void LogPacket(string dir, ushort ch, byte[] payload)
    {
        int showLen = Math.Min(payload.Length, 36);
        string hex = BitConverter.ToString(payload, 0, showLen).Replace("-", " ");
        string more = payload.Length > showLen ? $" ... ({payload.Length}B)" : "";
        Console.WriteLine($"  {dir} [ch={ch} len={payload.Length}]: {hex}{more}");
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buf)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = await stream.ReadAsync(buf.AsMemory(read, buf.Length - read));
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }
}

