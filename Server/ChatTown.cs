using System.Buffers.Binary;

namespace FourLeafServer;

/// <summary>
/// 채팅마을(CT_*/KT_*)의 지도(ChatTownMap)와 방(ChatRoom) — Ch11 [u32 op][data]. 형식은 4Leaf.dll 40043430(지도), 40036950(방) 기준.
///
/// 방 한 칸의 공통 머리 5B = [상태][플래그][집모양][최대][현재].
///   상태  1 "공사중 (이름)", 2 "공사중", 3 열린 방
///   플래그 bit0 방장 없는 시스템 방, bit1 비밀번호 있음, bit2 문 닫힘
///   집모양 0~6 (지도의 집 그림), 방 종류 0~5 (방 안 배경과 자리 수) 는 따로 간다
///
/// 지도 S→C  op3 목록 [flags]{[u16 slot][5B][tLen][title\0]}, op4 예약 [slot] / [slot][이름\0], op5 제거 [slot],
///           op6 부분 갱신 [slot][mask]{0x01 상태, 0x02 플래그, 0x04 집모양, 0x08 최대, 0x10 현재, 0x20 title\0}, op7 입장 실패 [u32 code], op9 하늘색 [속도][하루 칸][지금 칸][u16 팔레트]
/// 지도 C→S  op0 입장 [slot](+pw16), op1 빈 터 [slot], op2 취소, op3 만들기 [집모양][인원][방 종류][tLen][title](+pw16), op4 채팅
/// 방 S→C    op1 설정 변경 [sub], op6 채팅 [sid][type], op7 귓속말·정보 [k], op8 동작 [sid][sub][v], op9 강퇴 [k], op10 금지 [kind][sub]
/// 방 C→S    op0 나가기, op1 채팅 [type], op2 귓속말·정보 [ID16][k], op3 동작 [sub][v], op4 방 설정 [sub], op5 강퇴 [ID16], op6 금지 [kind][flag][ID16]
/// </summary>
public static partial class Program
{
    // 4Leaf.dll 4003CF6E: /? 는 글 대신 물음표 아이콘(23)으로 전송된다.
    private const byte QuestionIcon = 23;
    private const string HelpPrivacyNotice = "(이 메시지는 다른사람에게는 노출되지 않습니다.)";
    private static readonly string[] RoomHelp =
    [
        "[도움말] /이모티콘 입력 시 목록을 보여줍니다.",
        "내 캐릭터를 클릭하면 방향을 바꿉니다.",
        LevelHelp,
        MissionHelp,
        AchievementHelp,
        GiftHelp,
        ItemGiftHelp,
        CouponHelp,
        GuildHelp,
        FriendHelp,
        ReportHelp,
        HelpPrivacyNotice
    ];

    private static readonly string[] RoomIcons =
    [
        "[이모티콘] 채팅창에 /땀 처럼 입력하세요.",
        "/땀 /작은땀 /메롱 /빠직 /짜증 /해골 /팡",
        "/사랑 /하트 /꽃 /선물 /반짝 /전구 /불",
        "/랄라 /음표 /오리발 /잠수 /잠 /졸림 /휴지",
        "/커피 /차 /술 /와인 /사탕 /알사탕 /막대사탕",
        "/도시락 /고구마 /주먹김밥 /고기 /붕어빵",
        "/축구공 /매너모드 /pcs /핸드폰 /최고 /원츄",
        "/방송중 /윈앰프방송 /게임 /게임중 /시험중",
        "/돈 /크리스마스 /성탄절 /가위 /바위 /보",
        "/찌 /묵 /빠 /오 /엑스 /? /물음표 /! /!!",
        "/0 /1 /2 /3 /4 /5 /6 /7 /8 /9"
    ];

    /// <summary>방 종류별 자리 수(클라 내장 표). 자리 번호는 이 값 미만이고 방 안에서 겹치면 안 된다.</summary>
    private static readonly byte[] ChatRoomSeatTable = [15, 15, 12, 8, 11, 10];

    private static int SeatsOf(TownRoom rm) => ChatRoomSeatTable[rm.Kind < ChatRoomSeatTable.Length ? rm.Kind : 0];

    /// <summary>
    /// 마을마다 기본 방(4LEAF 자유방)을 둘 집터 번호. 집터는 MapInfo.pak 의 `{마을}.map` 끝에 있는 0x128B 레코드 목록이고
    /// 방 번호(slot)는 그 목록의 순번이다(지도 표시 번호는 slot+1). 지도는 14×30 타일(256×128)로 화면보다 훨씬 커서
    /// 처음에는 가운데가 보인다. 예전처럼 slot 1 에 두면 맨 위(타일 5,2)라 첫 화면에 없었다(실클라 확인).
    /// 그래서 첫 화면 가운데 조금 위(캡처 기준 이름표 약 (400, 200))에 이름표가 오는 집터를 골라 둔다(지도 파일에서 계산,
    /// 마을 22곳 실클라 확인). 첫 화면은 지도 가운데이고, 집터 (열, 줄) 의 이름표 캡처 좌표는 약
    /// (열*256 + 홀수 줄이면 128 - 가로*128 + 462, 줄*64 - 세로*32 + 235) 이다(예 CT_Snow01 (6,15) → (334, 235)).
    /// 큰 집터(레코드 +0x110 = 2, 예 CT_Plain02 124·CT_Plain03 237)는 이름표가 집보다 약 128px 위에 그려진다.
    /// </summary>
    private static readonly Dictionary<string, ushort> DefaultTownSlots = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CT_Plain01"] = 80, ["CT_Plain02"] = 124, ["CT_Plain03"] = 237, ["CT_Plain04"] = 72, ["CT_Plain05"] = 100, ["CT_Plain06"] = 97,
        ["CT_Sea01"] = 96, ["CT_Sea02"] = 83, ["CT_Sea03"] = 91, ["CT_Sea04"] = 94, ["CT_Sea05"] = 98,
        ["CT_Snow01"] = 99, ["CT_Snow02"] = 111, ["CT_Snow03"] = 99, ["CT_Snow04"] = 98, ["CT_Snow05"] = 93,
        ["KT_Plain01"] = 94, ["KT_Plain02"] = 89, ["KT_Sea01"] = 99, ["KT_Sea02"] = 91, ["KT_Sea03"] = 90, ["KT_Snow01"] = 100,
    };

    internal static ushort DefaultTownSlot(string townAgent) => DefaultTownSlots.TryGetValue(townAgent, out var slot) ? slot : (ushort)1;

    private static TownRoom? FindTownRoom(WorldState world, string agent, ushort roomId)
    {
        var rooms = world.GetTownRooms(agent);
        lock (rooms) return rooms.FirstOrDefault(r => r.RoomId == roomId);
    }

    private static List<ClientSession> TownLobbyMembers(WorldState world, string agent)
        => world.GetRoomMembers(agent).Where(m => !m.InChatRoom).ToList();

    private static byte[] RoomHeader5(WorldState world, TownRoom rm)
        => [3, rm.Flags, rm.Shape, rm.MaxUsers, (byte)ChatRoomMembers(world, rm.TownAgent, rm.RoomId).Count];

    private static PacketWriter TitleZ(PacketWriter w, string title)
    {
        byte[] t = Cp949.GetBytes(title);
        int n = Math.Min(t.Length, 38);
        return w.U8(n + 1).Bytes(t.AsSpan(0, n)).U8(0);
    }

    /// <summary>지도 op6: 한 칸의 일부 필드만 갱신한다. mask 비트 순서대로 값이 이어진다.</summary>
    private static Task TownRoomPatchAsync(WorldState world, TownRoom rm, byte mask, int exceptId = 0)
    {
        var w = Pw(6).U16(rm.RoomId).U8(mask);
        if ((mask & 0x01) != 0) w.U8(3);
        if ((mask & 0x02) != 0) w.U8(rm.Flags);
        if ((mask & 0x04) != 0) w.U8(rm.Shape);
        if ((mask & 0x08) != 0) w.U8(rm.MaxUsers);
        if ((mask & 0x10) != 0) w.U8(ChatRoomMembers(world, rm.TownAgent, rm.RoomId).Count);
        if ((mask & 0x20) != 0) w.CStr(rm.Title);
        return SendAllAsync(TownLobbyMembers(world, rm.TownAgent), 11, w.ToArray(), exceptId);
    }

    private static async Task SendTownRoomsAsync(ClientSession target, WorldState world)
    {
        var rooms = world.GetTownRooms(target.CurrentAgent);
        var w = Pw(3).U8(0x03); // bit1: 지도 표시
        List<TownRoom> snapshot;
        lock (rooms) snapshot = [.. rooms];
        foreach (var rm in snapshot)
            TitleZ(w.U16(rm.RoomId).Bytes(RoomHeader5(world, rm)), rm.Title);
        // 다른 사람이 짓고 있는 터: 상태 1 + 제목 자리에 짓는 사람 ID → "공사중 (ID)"
        foreach (var m in TownLobbyMembers(world, target.CurrentAgent).Where(m => m.PendingChatRoomSlot != 0 && m.SessionId != target.SessionId))
            TitleZ(w.U16(m.PendingChatRoomSlot).Bytes([1, 0, 0, 0, 0]), IdOf(m));
        await SendPacketAsync(target, 11, w.ToArray());
    }

    /// <summary>
    /// 방 정보 op0: [u16 roomId][5B][tLen][title][8B, 첫 바이트 = 방 종류][플래그 bit0 이 0 이면 방장 계정 ID 16B].
    /// 클라는 방장 ID 를 로그인 계정 ID 와 비교해 방장 메뉴를 연다.
    /// </summary>
    private static byte[] BuildRoomInfoPacket(uint op, TownRoom rm, WorldState world)
    {
        var w = TitleZ(Pw(op).U16(rm.RoomId).Bytes(RoomHeader5(world, rm)), rm.Title);
        w.U8(rm.Kind).Bytes(new byte[7]);
        if ((rm.Flags & 1) == 0) w.Fixed(rm.HostId, 16);
        return w.ToArray();
    }

    private static List<ClientSession> ChatRoomMembers(WorldState world, string agent, ushort roomId)
        => world.GetRoomMembers(agent).Where(m => m.InChatRoom && m.CurrentChatRoomId == roomId && m.Avatar is not null).ToList();

    private static List<ClientSession> ReadyChatRoomMembers(WorldState world, string agent, ushort roomId)
        => ChatRoomMembers(world, agent, roomId).Where(m => m.ChatRoomReady).ToList();

    /// <summary>확장 패킷을 지원하는 클라이언트에서만 외형을 즉시 갱신한다.</summary>
    internal static async Task RefreshChatRoomLookAsync(ClientSession session, WorldState world)
    {
        if (!session.ChatRoomReady || session.Avatar is null || !IsChatTownAgent(session.CurrentAgent)) return;
        var rm = FindTownRoom(world, session.CurrentAgent, session.CurrentChatRoomId);
        if (rm is null) return;
        await rm.MembershipLock.WaitAsync();
        try
        {
            var members = ReadyChatRoomMembers(world, rm.TownAgent, rm.RoomId);
            if (!members.Contains(session)) return;
            var remove = Pw(4).U32(session.SessionId).U8(1).ToArray();
            byte[] reinsert = [.. BuildChatRoomUserEntry(session, opPrefix: 3, includeOp: true), 1];
            foreach (var member in members.Where(m => m.SilentChatRoomLook))
                await SendPacketAsync(member, 11, remove, reinsert);
        }
        finally { rm.MembershipLock.Release(); }
    }

    private static byte AllocChatSeat(WorldState world, ClientSession session, ushort roomId)
    {
        var used = ChatRoomMembers(world, session.CurrentAgent, roomId).Where(m => m.SessionId != session.SessionId).Select(m => m.ChatSeat).ToHashSet();
        int seats = FindTownRoom(world, session.CurrentAgent, roomId) is { } rm ? SeatsOf(rm) : ChatRoomSeatTable[0];
        for (byte i = 0; i < seats; i++) if (!used.Contains(i)) return i;
        return 0;
    }

    /// <summary>지도 → 방 화면 전환: Ch11 을 닫고 Ch10 op4 를 주면 클라가 Ch11 을 다시 열면서 지도↔방을 뒤집는다.</summary>
    private static async Task ToggleTownViewAsync(ClientSession session)
    {
        session.ShownWeather = -1; // 지도를 다시 열 때 새로 보낸다
        await SendPacketAsync(session, 0, [0x03, 0x00, 0x0B, 0x00]);
        await SendPacketAsync(session, 10, [0x04, 0x00, 0x00, 0x00]);
    }

    /// <summary>짓던 터를 포기한다(취소, 다른 화면으로 이동, 접속 종료).</summary>
    private static async Task ReleaseTownSlotAsync(ClientSession session, string agent, WorldState world)
    {
        if (session.PendingChatRoomSlot == 0) return;
        ushort slot = session.PendingChatRoomSlot;
        session.PendingChatRoomSlot = 0;
        await SendAllAsync(TownLobbyMembers(world, agent), 11, Pw(5).U16(slot).ToArray());
    }

    /// <summary>
    /// 방에서 빠진 뒤 처리(나가기, 강퇴, 다른 화면으로 이동, 접속 종료). 방 사람들에게 퇴장을 알리고,
    /// 방장이 빠졌으면 남은 사람에게 넘기고, 지도에는 인원을 갱신하거나 빈 방을 지운다.
    /// </summary>
    private static async Task ChatRoomDepartAsync(ClientSession session, string agent, ushort roomId, WorldState world, bool announce = true)
    {
        var rm = FindTownRoom(world, agent, roomId);
        bool wasReady = session.ChatRoomReady;
        session.ChatRoomReady = false;
        if (rm is null) return;
        await rm.MembershipLock.WaitAsync();
        try
        {
            var rest = ChatRoomMembers(world, agent, roomId).Where(m => m.SessionId != session.SessionId).ToList();
            var ready = rest.Where(m => m.ChatRoomReady).ToList();
            if (announce && wasReady) await SendAllAsync(ready, 11, Pw(4).U32(session.SessionId).ToArray());
            rm.NoTalk.Remove(session.SessionId);
            rm.NoMove.Remove(session.SessionId);

            if (rest.Count == 0 && !rm.Permanent)
            {
                var rooms = world.GetTownRooms(agent);
                lock (rooms) rooms.Remove(rm);
                await SendAllAsync(TownLobbyMembers(world, agent), 11, Pw(5).U16(rm.RoomId).ToArray(), session.SessionId);
                return;
            }
            if (rest.Count > 0 && rm.HostId.Length > 0 && string.Equals(rm.HostId, IdOf(session), StringComparison.OrdinalIgnoreCase))
            {
                rm.HostId = IdOf(rest[0]);
                await SendAllAsync(ready, 11, Pw(1).U8(5).U32(rest[0].SessionId).ToArray());
            }
            // 떠난 사람은 아직 방 인원으로 잡혀 있을 수 있으므로 직접 센다
            var patch = Pw(6).U16(rm.RoomId).U8(0x10).U8(rest.Count).ToArray();
            await SendAllAsync(TownLobbyMembers(world, agent), 11, patch, session.SessionId);
        }
        finally { rm.MembershipLock.Release(); }
    }

    private static async Task SetTownRoomTitleAsync(WorldState world, TownRoom rm, string title)
    {
        rm.Title = title;
        await SendAllAsync(ReadyChatRoomMembers(world, rm.TownAgent, rm.RoomId), 11, Pw(1).U8(3).CStr(title).ToArray());
        await TownRoomPatchAsync(world, rm, 0x20);
    }

    /// <summary>비밀번호 지정·해제·변경(빈 문자열 = 해제)을 방과 지도에 알린다.</summary>
    private static async Task SetTownRoomPasswordAsync(WorldState world, TownRoom rm, string pw)
    {
        int k = rm.Password.Length == 0 ? 0 : pw.Length == 0 ? 1 : 2;
        rm.Password = pw;
        rm.Flags = (byte)(pw.Length > 0 ? rm.Flags | 2 : rm.Flags & ~2);
        await SendAllAsync(ReadyChatRoomMembers(world, rm.TownAgent, rm.RoomId), 11, Pw(1).U8(4).U8(k).ToArray());
        await TownRoomPatchAsync(world, rm, 0x02);
    }

    private static bool IsRoomHost(ClientSession s, TownRoom rm)
        => rm.HostId.Length > 0 && string.Equals(rm.HostId, IdOf(s), StringComparison.OrdinalIgnoreCase);

    // ───────────────────────── 지도(로비) ─────────────────────────

    private static async Task HandleTownMapAsync(ClientSession session, uint op, byte[] p, WorldState world)
    {
        string agent = session.CurrentAgent;
        switch (op)
        {
            case 0 when p.Length >= 6: // 방 입장 [slot](+pw16)
            {
                ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(4, 2));
                var rm = FindTownRoom(world, agent, slot);
                if (rm is null) { await SendPacketAsync(session, 11, Pw(7).U32(1).ToArray()); return; }
                var inside = ChatRoomMembers(world, agent, rm.RoomId);
                uint fail = 0;
                if ((rm.Flags & 4) != 0) fail = 4;                 // 닫혀 있는 방
                else if (inside.Count >= rm.MaxUsers) fail = 3;    // 인원 초과
                else if (rm.Password.Length > 0)
                {
                    if (p.Length < 6 + 16) fail = 5;               // 비밀번호 입력 창
                    else if (ReadCString(p, 6, 16) != rm.Password) fail = 6;
                }
                if (fail != 0) { await SendPacketAsync(session, 11, Pw(7).U32(fail).ToArray()); return; }

                await ReleaseTownSlotAsync(session, agent, world);
                await SendAllAsync(TownLobbyMembers(world, agent), 11, Pw(2).U32(session.SessionId).ToArray(), session.SessionId);
                session.InChatRoom = true;
                session.CurrentChatRoomId = rm.RoomId;
                session.ChatSeat = AllocChatSeat(world, session, rm.RoomId);
                session.ChatDir = 0;
                await ToggleTownViewAsync(session);
                await TownRoomPatchAsync(world, rm, 0x10);
                return;
            }
            case 1 when p.Length >= 6: // 빈 터 클릭 → 요청자에게는 [slot] 만(방 만들기 창이 열린다), 나머지에게는 [slot][이름]
            {
                ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(4, 2));
                bool taken = FindTownRoom(world, agent, slot) is not null
                    || TownLobbyMembers(world, agent).Any(m => m.PendingChatRoomSlot == slot && m.SessionId != session.SessionId);
                if (taken) { await SendPacketAsync(session, 11, Pw(7).U32(2).ToArray()); return; } // 공사중인 방
                await ReleaseTownSlotAsync(session, agent, world);
                session.PendingChatRoomSlot = slot;
                await SendPacketAsync(session, 11, Pw(4).U16(slot).ToArray());
                await SendAllAsync(TownLobbyMembers(world, agent), 11, Pw(4).U16(slot).CStr(IdOf(session)).ToArray(), session.SessionId);
                return;
            }
            case 2: // 만들기 취소
                await ReleaseTownSlotAsync(session, agent, world);
                return;
            case 3 when p.Length >= 8: // 만들기 [집모양][인원][방 종류][tLen][title](+pw16). 0x80 = "알 수 없는 ..."(클라가 난수로 고른 값)
            {
                int shape = (p[4] & 0x7F) % 7;
                int kind = p[6] & 0x7F;
                if (kind >= ChatRoomSeatTable.Length) kind = 0;
                int seats = ChatRoomSeatTable[kind];
                int max = Math.Clamp(p[5] == 0 ? seats : p[5], 2, seats);
                int tLen = p[7];
                string title = tLen > 0 && 8 + tLen <= p.Length ? TruncateCp949(ReadCString(p, 8, tLen), TownTitleBytes) : "";
                bool badTitle = world.Words.Find(title) is not null;
                if (badTitle || string.IsNullOrWhiteSpace(title)) title = $"{session.Avatar!.Name}의 방";
                string pw = p.Length >= 8 + tLen + 16 ? ReadCString(p, 8 + tLen, 16) : "";

                var rooms = world.GetTownRooms(agent);
                TownRoom rm;
                lock (rooms)
                {
                    ushort id = session.PendingChatRoomSlot;
                    if (id == 0 || rooms.Any(r => r.RoomId == id))
                        id = (ushort)(rooms.Count == 0 ? 1 : rooms.Max(r => r.RoomId) + 1);
                    rm = new TownRoom(id, agent, title, (byte)max, (byte)(pw.Length > 0 ? 2 : 0), IdOf(session))
                    {
                        Shape = (byte)shape, Kind = (byte)kind, Password = pw,
                    };
                    rooms.Add(rm);
                }
                session.PendingChatRoomSlot = 0;
                session.ChatSeat = 0;
                session.ChatDir = 0;
                await SendAllAsync(TownLobbyMembers(world, agent), 11, Pw(2).U32(session.SessionId).ToArray(), session.SessionId);
                session.InChatRoom = true;
                session.CurrentChatRoomId = rm.RoomId;
                await ToggleTownViewAsync(session);
                await TownRoomPatchAsync(world, rm, 0x3F); // 공사중 → 열린 방
                if (badTitle) await WordNoticeAsync(session, "제목에 쓸 수 없는 말이 있어 기본 제목으로 열었습니다.");
                return;
            }
            case 4 when p.Length > 4: // 지도 채팅
            {
                string text = ReadText(p, 4);
                if (await WeatherCommandAsync(session, text, world) is { } weather)
                {
                    foreach (string line in weather) await SendPacketAsync(session, 11, Pw(8).U32(session.SessionId).CStr(line).ToArray());
                    return;
                }
                if (await RefuseTextAsync(session, text, world)) return;
                var pkt = Pw(8).U32(session.SessionId).CStr(text).ToArray();
                await SendAllAsync(TownLobbyMembers(world, agent), 11, pkt);
                return;
            }
        }
        Console.WriteLine($"    [Unhandled ChatTownMap] op={op} len={p.Length}");
    }

    /// <summary>지도에서 방 정보 보기: Ch10 [u32 0][u32 2][u16 slot] → Ch10 op2 [slot][5B][tLen][title][8B][방장 16B][인원 × 38B]. 38B 세부는 추정(ID 17 + 이름 21).</summary>
    private static async Task SendTownRoomDetailAsync(ClientSession session, ushort slot, WorldState world)
    {
        var rm = FindTownRoom(world, session.CurrentAgent, slot);
        if (rm is null) { await SendPacketAsync(session, 10, Op(3)); return; }
        var w = TitleZ(Pw(2).U16(rm.RoomId).Bytes(RoomHeader5(world, rm)), rm.Title);
        w.U8(rm.Kind).Bytes(new byte[7]);
        if ((rm.Flags & 1) == 0) w.Fixed(rm.HostId, 16);
        foreach (var m in ChatRoomMembers(world, rm.TownAgent, rm.RoomId))
            w.Fixed(IdOf(m), 17).Fixed(m.Avatar!.Name, 21);
        await SendPacketAsync(session, 10, w.ToArray());
    }

    // ───────────────────────── 방 ─────────────────────────

    private static async Task HandleChatRoomAsync(ClientSession session, uint op, byte[] p, WorldState world)
    {
        string agent = session.CurrentAgent;
        ushort roomId = session.CurrentChatRoomId;
        if (!session.ChatRoomReady && op != 0) return;
        var members = ReadyChatRoomMembers(world, agent, roomId);
        var rm = FindTownRoom(world, agent, roomId);
        int sid = session.SessionId;
        string Id16() => ReadCString(p, 4, 16);          // op5: [ID16]
        string Id16At(int o) => p.Length >= o + 1 ? ReadCString(p, o, Math.Min(16, p.Length - o)) : "";

        switch (op)
        {
            case 0: // 나가기
                session.InChatRoom = false;
                session.CurrentChatRoomId = 0;
                await ChatRoomDepartAsync(session, agent, roomId, world);
                await ToggleTownViewAsync(session);
                return;

            case 1 when p.Length > 5: // 채팅 [type]: 1 = 글, 2 = 이모티콘 [icon]
            {
                string? text = p[4] == 1 ? ReadText(p, 5) : null;
                string? command = text?.Trim();
                if (command is "/도움말" or "/이모티콘")
                {
                    foreach (string line in command == "/이모티콘" ? RoomIcons : RoomHelp)
                        await SendPacketAsync(session, 11, Pw(6).U32(sid).U8(1).CStr(line).ToArray());
                    return;
                }
                if (text is not null && await WeatherCommandAsync(session, text, world) is { } weather)
                {
                    foreach (string line in weather) await SendPacketAsync(session, 11, Pw(6).U32(sid).U8(1).CStr(line).ToArray());
                    return;
                }
                if (text is not null && await PersonalCommandAsync(session, text, world)) return; // 방장이 말을 막은 사람도 신고할 수 있게
                if (rm is not null && rm.NoTalk.Contains(sid)) return;
                if (text is not null && command is not ("/?" or "/물음표") && await RefuseTextAsync(session, text, world)) return;
                var w = Pw(6).U32(sid);
                if (command is "/?" or "/물음표") w.U8(2).U8(QuestionIcon).U8(0);
                else if (text is not null)
                {
                    w.U8(1).CStr(text);
                }
                else if (p[4] == 2) w.U8(2).U8(p[5]).U8(0);
                else return;
                await SendAllAsync(members, 11, w.ToArray());
                return;
            }

            case 2 when p.Length >= 4 + 17: // [ID16][k]: 1 귓속말, 3 정보 요청, 4 정보 응답(클라 자동)
            {
                string id = Id16();
                var t = FindByIdIn(members, id);
                if (t is null) { await SendPacketAsync(session, 11, Pw(7).U8(0).CStr(id).ToArray()); return; }
                switch (p[20])
                {
                    case 1:
                    {
                        string text = ReadText(p, 21);
                        if (await RefuseTextAsync(session, text, world, secret: true) || await WhisperRefusedAsync(session, t, world)) return;
                        await SendPacketAsync(t, 11, Pw(7).U8(2).U32(sid).U8(1).CStr(text).ToArray());
                        await SendPacketAsync(session, 11, Pw(7).U8(1).U32(t.SessionId).U8(1).CStr(text).ToArray());
                        break;
                    }
                    case 3: // 서버가 값을 알고 있으므로 대상 클라를 거치지 않고 바로 답한다: "이름 : n GP n FP"
                        await SendPacketAsync(session, 11, Pw(7).U8(2).U32(t.SessionId).U8(4)
                            .U32(t.Avatar!.Gp).U32(t.Avatar.Fp).Fixed(t.Avatar.Name, 19).ToArray());
                        break;
                    case 4 when p.Length >= 21 + 27:
                        await SendPacketAsync(t, 11, Pw(7).U8(2).U32(sid).U8(4).Bytes(p.AsSpan(21, 26)).U8(0).ToArray()); // 마지막 칸은 이름의 끝(NUL)
                        break;
                }
                return;
            }

            case 3 when p.Length >= 6 && p[4] <= 2: // 동작 [sub][v]: 0 표정, 1 방향, 2 자리 → 방 전체에 op8 [sid][sub][v]
            {
                if (p[4] == 2)
                {
                    if (rm is not null && (rm.NoMove.Contains(sid) || p[5] >= SeatsOf(rm))) return;
                    if (members.Any(m => m.SessionId != sid && m.ChatSeat == p[5])) return; // 남이 앉은 자리
                    session.ChatSeat = p[5];
                }
                if (p[4] == 1) session.ChatDir = p[5];
                await SendAllAsync(members, 11, Pw(8).U32(sid).U8(p[4]).U8(p[5]).ToArray());
                return;
            }

            // 방 설정(방장만). Room master 창은 바뀌지 않은 값도 전부 보내므로 실제로 바뀐 것만 알린다.
            case 4 when p.Length >= 5 && rm is not null && IsRoomHost(session, rm):
            {
                switch (p[4])
                {
                    case 0 or 1: // 문 열기 / 닫기
                    {
                        byte nf = (byte)(p[4] == 1 ? rm.Flags | 4 : rm.Flags & ~4);
                        if (nf == rm.Flags) return;
                        rm.Flags = nf;
                        await SendAllAsync(members, 11, Pw(1).U8(p[4]).ToArray());
                        await TownRoomPatchAsync(world, rm, 0x02);
                        return;
                    }
                    case 2 when p.Length >= 6: // 인원
                    {
                        byte n = (byte)Math.Clamp(p[5], Math.Max(2, members.Count), SeatsOf(rm));
                        if (n == rm.MaxUsers) return;
                        rm.MaxUsers = n;
                        await SendAllAsync(members, 11, Pw(1).U8(2).U8(n).ToArray());
                        await TownRoomPatchAsync(world, rm, 0x08);
                        return;
                    }
                    case 3 when p.Length >= 6: // 제목(39바이트면 NUL 없이 온다)
                    {
                        string title = ReadCString(p, 5, Math.Min(38, p.Length - 5));
                        if (title.Length == 0 || title == rm.Title || await RefuseTitleAsync(session, title, world)) return;
                        await SetTownRoomTitleAsync(world, rm, title);
                        return;
                    }
                    case 4: // 비밀번호: [pw16] 지정, 데이터 없으면 해제 → k 0 지정, 1 해제, 2 변경
                    {
                        string pw = p.Length >= 6 ? ReadCString(p, 5, Math.Min(16, p.Length - 5)) : "";
                        if (pw == rm.Password) return;
                        await SetTownRoomPasswordAsync(world, rm, pw);
                        return;
                    }
                    case 5: // 방장 위임 [ID16]
                    {
                        string id = Id16At(5);
                        var t = FindByIdIn(members, id);
                        if (t is null) { await SendPacketAsync(session, 11, Pw(9).U8(0).CStr(id).ToArray()); return; }
                        if (t.SessionId == sid) return;
                        rm.HostId = IdOf(t);
                        await SendAllAsync(members, 11, Pw(1).U8(5).U32(t.SessionId).ToArray());
                        return;
                    }
                }
                return;
            }

            case 5 when p.Length >= 5 && rm is not null && IsRoomHost(session, rm): // 강퇴 [ID16]
            {
                string id = Id16At(4);
                var t = FindByIdIn(members, id);
                if (t is null) { await SendPacketAsync(session, 11, Pw(9).U8(0).CStr(id).ToArray()); return; }
                if (t.SessionId == sid) return;
                await SendPacketAsync(t, 11, Pw(9).U8(2).U32(sid).ToArray());            // "방장 님에의해 추방되었습니다"
                await SendAllAsync(members, 11, Pw(9).U8(1).U32(t.SessionId).ToArray(), t.SessionId); // 나머지: 추방 알림 + 목록에서 제거
                t.InChatRoom = false;
                t.CurrentChatRoomId = 0;
                await ChatRoomDepartAsync(t, agent, roomId, world, announce: false);
                await ToggleTownViewAsync(t);
                return;
            }

            case 6 when p.Length >= 7 && rm is not null && IsRoomHost(session, rm): // 금지/허용 [kind 0 발언, 1 이동][flag][ID16]
            {
                string id = Id16At(6);
                var t = FindByIdIn(members, id);
                if (t is null) { await SendPacketAsync(session, 11, Pw(10).U8(p[4]).U8(0).CStr(id).ToArray()); return; }
                var set = p[4] == 0 ? rm.NoTalk : rm.NoMove;
                bool ban = p[5] != 0;
                bool changed = ban ? set.Add(t.SessionId) : set.Remove(t.SessionId);
                if (!changed) return; // 방장 위임 때 클라가 모든 사람에게 '허용'을 보내는데, 바뀐 게 없으면 알리지 않는다
                await SendPacketAsync(session, 11, Pw(10).U8(p[4]).U8(ban ? 1 : 2).U32(t.SessionId).ToArray());
                if (t.SessionId != sid)
                    await SendPacketAsync(t, 11, Pw(10).U8(p[4]).U8(ban ? 3 : 4).U32(sid).ToArray());
                return;
            }

            case 4 or 5 or 6:
                return; // 방장이 아닌 사람의 요청: 알려 줄 S→C 가 클라에 없다
        }
        Console.WriteLine($"    [Unhandled ChatRoom] op={op} len={p.Length}");
    }
}
