using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace FourLeafServer;

/// <summary>대기실 슬롯.</summary>
public sealed class D1Slot
{
    public required ClientSession S { get; init; }
    public bool Ready { get; set; }
    public byte Team { get; set; }
    public byte[] Cards { get; } = new byte[4];
    public ushort Cost { get; set; }
    public int Stage { get; set; }                           // 봇: 단계별 도전의 상대면 그 단계
    public int MatchedCost { get; set; }                     // 봇: 자동 난이도로 맞춘 사람들의 평균 소환 수치(0 = 아직 안 맞춤)
    public bool ChatBanned { get; set; }
}

/// <summary>주사위의 잔영 방 (D1_* 마을 하나에 여러 개, roomNo 0부터).</summary>
public sealed class D1Room
{
    public const int SlotCount = 8;

    public required byte No { get; init; }
    public required string Town { get; init; }
    public string Title { get; set; } = "";
    public string Password { get; set; } = "";
    public uint MapId { get; set; }
    public byte Level { get; set; }
    public byte Max { get; set; } = 4;
    public byte TeamMode { get; set; }
    public byte Limit { get; set; } = 9; // 소환 비용 한도 = Limit x 50, 9 이상 = 무제한
    public D1Slot?[] Slots { get; } = new D1Slot?[SlotCount];
    public int HostSlot { get; set; }

    // 게임 진행 (lockstep 중계 + 배리어)
    public bool Playing { get; set; }
    public uint Seed { get; set; }
    public long? NextSyncMs { get; set; }
    public int MapBonus { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public List<ClientSession> Players { get; } = new();      // gameIdx 순서
    public HashSet<int> Active { get; } = new();             // 나가지 않은 참가자
    public HashSet<int> Arrived { get; } = new();            // 배리어 도착
    public HashSet<int> Returned { get; } = new();           // 게임 창을 닫고 대기실로 돌아온 참가자
    public Dictionary<int, bool> Votes { get; } = new();
    public bool ResultPending { get; set; }
    public uint ElapsedAtEnd { get; set; }
    public byte[]? Results { get; set; }                     // 3009 를 대조해 정한 5B x N (gameIdx 순서)
    public Dictionary<int, byte[]> Reports { get; } = new();  // 참가자별 C→S 3009
    public Dictionary<int, (uint Gp, int Fp)> Awards { get; } = new(); // 3013 시점에 확정
    public Dictionary<int, int> ExpAwards { get; } = new(); // 전적에 넣는 판의 경험치
    internal Dictionary<int, DiceResult> MissionGames { get; } = new(); // 대기실로 돌아올 때 임무에 셀 결과
    public int LadderStage { get; set; }                      // 이 판이 단계별 도전이면 그 단계
    public byte[] TeamAtStart { get; set; } = [];             // gameIdx → 팀
    public DateTimeOffset? InputDeadline { get; set; }       // 이때까지 입력이 없으면 3006(자동 진행)
    public int TurnIdx { get; set; } = -1;                   // 마지막 3004 val = 그때 차례인 참가자의 gameIdx (Dice.dll 410271F0)
    public DateTimeOffset? BotActAt { get; set; }            // 봇 차례: 이때 3006 을 보내 봇 대신 자동 진행
    public bool BotFollowUp { get; set; }
    public List<int>[] BotHands { get; set; } = [];           // gameIdx → 봇의 남은 시작 손패(카드 번호, 클라와 같은 순서). 사람은 빈 목록
    public int LastTurnStart { get; set; } = -1;             // 마지막 차례 시작(3004 kind 0x11)의 참가자
    public bool TurnPassed { get; set; }                     // 차례가 한 번이라도 넘어갔다(클라의 시작 연출이 끝났다)
    public uint? BarrierKind { get; set; }
    public readonly SemaphoreSlim Lock = new(1, 1);

    public int Cur => Slots.Count(x => x is not null);
    public bool HasHuman => Slots.Any(x => x is not null && !x.S.IsBot);
    public byte Flags => (byte)((Password.Length > 0 ? 1 : 0) | (Playing ? 2 : 0));
    public int SlotOf(int sid) => Array.FindIndex(Slots, x => x?.S.SessionId == sid);
    public IEnumerable<ClientSession> Members => Slots.Where(x => x is not null).Select(x => x!.S);
}

public sealed class D1World
{
    public ConcurrentDictionary<string, ConcurrentDictionary<byte, D1Room>> Rooms { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ConcurrentDictionary<byte, D1Room> Town(string town) => Rooms.GetOrAdd(town, _ => new());
}

/// <summary>
/// 주사위의 잔영 (Ch10 [u32 op][data]). 4Leaf.dll D1Win/D1Lobby/D1WaitRoom + Dice.dll 분석 기준.
///   로비  S→C: 200 로비 전환, 102 방 정보, 201 [flags(bit1=Dice.dll 로드)][42B..], 202/203 입퇴장, 204 방 목록, 205 추가, 206 삭제, 207 갱신, 208 입장 실패, 209 채팅, 210 인원
///   대기실 S→C: 300 전환, 301 입장, 302 퇴장, 303 슬롯 목록, 304 방 정보, 305 옵션, 306 슬롯 상태, 307 오류, 308 채팅, 309 귓속말, 310 강퇴, 311 금지, 312 게임 시작, 313 시작 실패, 314 GP
///   게임: 2000/2007/4004/4006/4008/4010/4011 전원 중계(보낸 사람 포함), 3004/3005/3008/3009 배리어 → 3003, 결과 → 3013
/// </summary>
public static partial class Program
{
    private static readonly HashSet<uint> D1RelayOps = [2000, 2007, 4004, 4006, 4008, 4010, 4011];
    private static readonly HashSet<uint> D1BarrierOps = [3004, 3005, 3008, 3009];

    private static List<ClientSession> D1Lobby(WorldState world, string town)
        => world.GetRoomMembers(town).Where(s => s.D1Room is null).ToList();

    private static PacketWriter D1RoomRecord(PacketWriter w, D1Room r)
        => w.U8(r.No).U8(0).U8(r.Flags).U8(r.Max).U8(r.Cur).LenStr(r.Title, 60);

    /// <summary>방 옵션 12B 블록 {u32 roomNo, u16 map, u8 level, u8 teamMode, u8 limit, 3B}</summary>
    private static PacketWriter D1OptBlock(PacketWriter w, D1Room r)
        => w.U32(r.No).U16((int)r.MapId).U8(r.Level).U8(r.TeamMode).U8(r.Limit).U8(0).U8(0).U8(0);

    private static Task D1ToLobbyAsync(WorldState world, string town, byte[] pkt, int exceptId = 0)
        => SendAllAsync(D1Lobby(world, town), 10, pkt, exceptId);

    private static Task D1ToRoomAsync(D1Room r, byte[] pkt, int exceptId = 0)
        => SendAllAsync(r.Members.ToList(), 10, pkt, exceptId);

    /// <summary>207 방 갱신: mask bit0 flags, bit1 title, bit2 max, bit3 cur.</summary>
    private static Task D1RoomUpdateAsync(WorldState world, D1Room r, byte mask)
    {
        var w = Pw(207).U8(r.No).U8(mask);
        if ((mask & 1) != 0) w.U8(r.Flags);
        if ((mask & 2) != 0) { var t = Cp949.GetBytes(r.Title); w.U8(t.Length).Bytes(t); }
        if ((mask & 4) != 0) w.U8(r.Max);
        if ((mask & 8) != 0) w.U8(r.Cur);
        return D1ToLobbyAsync(world, r.Town, w.ToArray());
    }

    // ───────────────────────── 로비 ─────────────────────────

    private static async Task SendD1LobbyInitAsync(ClientSession session, WorldState world)
    {
        string town = session.CurrentAgent;
        var users = Pw(201).U8(0x02); // bit1: 클라가 Dice.dll 을 로드하고 103 [dllVersion] 을 보낸다
        foreach (var m in D1Lobby(world, town)) User42(users, m);
        await SendPacketAsync(session, 10, users.ToArray());

        var rooms = Pw(204).U8(0x01);
        foreach (var r in world.D1.Town(town).Values.OrderBy(r => r.No)) D1RoomRecord(rooms, r);
        await SendPacketAsync(session, 10, rooms.ToArray());

        await SendPacketAsync(session, 10, Pw(210).U32(world.GetRoomMembers(town).Count).ToArray());
    }

    internal static async Task D1OnCh10OpenAsync(ClientSession session, WorldState world)
    {
        session.D1Room = null;
        // 로비 창은 200 을 받아야 화면에 나온다(ShowWindow). 처음 들어올 때도 보내지 않으면 가운데가 검게 남는다(실클라 확인).
        await SendPacketAsync(session, 10, Op(200));
        await SendD1LobbyInitAsync(session, world);
        await D1ToLobbyAsync(world, session.CurrentAgent, User42(Pw(202), session).ToArray(), session.SessionId);
    }

    /// <summary>Agent 변경/접속 종료.</summary>
    internal static async Task D1LeaveTownAsync(ClientSession session, string town, WorldState world)
    {
        if (session.D1Room is { } r) await D1LeaveRoomAsync(session, r, world, toLobby: false);
        else await D1ToLobbyAsync(world, town, Pw(203).U32(session.SessionId).ToArray(), session.SessionId);
    }

    internal static async Task HandleD1PacketAsync(ClientSession session, byte[] p, WorldState world)
    {
        if (p.Length < 4 || session.Avatar is null) return;
        uint op = BinaryPrimitives.ReadUInt32LittleEndian(p);
        if (op != 3014) Console.WriteLine($"    -> D1 op={op} len={p.Length} room={(session.D1Room is { } rr ? rr.No : -1)}");
        if (op == 103) return; // Dice.dll 버전 보고 (검증 생략)

        if (session.D1Room is { } room) await D1RoomPacketAsync(session, room, op, p, world);
        else await D1LobbyPacketAsync(session, op, p, world);
    }

    /// <summary>가방에 있는 카드의 말 번호(CSItemInfo +0x5B) → 소환 비용. 같은 말 번호가 여럿이면 낮은 값. 저장소가 없으면 카탈로그 전체.</summary>
    private static Dictionary<byte, int> D1OwnedSummons(ClientSession session, WorldState world)
    {
        var cards = world.Repo is null || session.Avatar is null
            ? world.Catalog.AllCards
            : LoadBag(session.Avatar.Id, world.Repo)
                .Select(b => b is not null && world.Catalog.TryGetByKey(b.ItemId, out _, out var c) ? c : null)
                .OfType<CatalogCard>();
        var map = new Dictionary<byte, int>();
        foreach (var c in cards.Where(c => c.ChrId != 0))
        {
            int s = Math.Max(0, (int)c.Summon);
            map[c.ChrId] = map.TryGetValue(c.ChrId, out var v) ? Math.Min(v, s) : s;
        }
        return map;
    }

    /// <summary>
    /// 덱의 cardSlot 칸을 chrId(0 = 비우기)로 바꿨을 때의 총 소환 비용. 덱에 가방에 없는 카드가 있으면 null.
    /// 총비용 = 카드 소환 비용의 합(실캡처: 노포크 소환 112 한 장 → 클라 0x70).
    /// </summary>
    internal static int? D1DeckCost(byte[] cards, int cardSlot, byte chrId, IReadOnlyDictionary<byte, int> owned)
    {
        int total = 0;
        for (int i = 0; i < cards.Length; i++)
        {
            byte id = i == cardSlot ? chrId : cards[i];
            if (id == 0) continue;
            if (!owned.TryGetValue(id, out int s)) return null;
            total += s;
        }
        return total;
    }

    /// <summary>방 소환 비용 제한: limit × 50, limit 9 이상은 무제한.</summary>
    internal static bool D1CostAllowed(byte limit, int total) => limit >= 9 || total <= limit * 50;

    private static async Task D1LobbyPacketAsync(ClientSession session, uint op, byte[] p, WorldState world)
    {
        string town = session.CurrentAgent;
        var rooms = world.D1.Town(town);
        switch (op)
        {
            case 202 when p.Length > 4: // 로비 채팅
            {
                string text = ReadText(p, 4);
                if (await TryD1CommandAsync(session, text, 209, world)) break;
                if (await RefuseTextAsync(session, text, world)) break;
                await D1ToLobbyAsync(world, town, Pw(209).U32(session.SessionId).CStr(text).ToArray());
                break;
            }

            case 102 when p.Length >= 5: // 방 정보
            {
                if (!rooms.TryGetValue(p[4], out var r)) { await SendPacketAsync(session, 10, Pw(102).U8(0xFF).ToArray()[..5]); break; }
                var host = r.Slots[r.HostSlot] is { } hs ? IdOf(hs.S) : "";
                var w = D1RoomRecord(Pw(102), r);
                D1OptBlock(w, r).CStr(host);
                await SendPacketAsync(session, 10, w.ToArray());
                break;
            }

            case 201 when p.Length >= 5: // 방 만들기 [titleLen][title][8B opts]{pass16}
            {
                int tlen = p[4];
                if (5 + tlen + 8 > p.Length) { await SendPacketAsync(session, 10, Pw(208).U32(1).ToArray()); break; }
                string title = TruncateCp949(ReadCString(p, 5, tlen), DiceTitleBytes);
                bool badTitle = world.Words.Find(title) is not null;
                int o = 5 + tlen;
                uint mapId = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(o));
                // 없는 맵이면 들어온 사람의 클라가 맵을 찾지 못한다
                if (D1Maps.All(m => m.Id != mapId)) { await SendPacketAsync(session, 10, Pw(208).U32(1).ToArray()); break; }
                byte no = 0;
                while (no < 255 && rooms.ContainsKey(no)) no++;
                if (no == 255) { await SendPacketAsync(session, 10, Pw(208).U32(4).ToArray()); break; }
                var r = new D1Room
                {
                    No = no,
                    Town = town,
                    Title = badTitle || string.IsNullOrWhiteSpace(title) ? "주사위의 잔영" : title,
                    MapId = mapId,
                    Level = Math.Min(p[o + 4], (byte)2),
                    Max = (byte)Math.Clamp((int)p[o + 5], 2, D1Room.SlotCount),
                    TeamMode = p[o + 6],
                    Limit = p[o + 7],
                    Password = p.Length >= o + 8 + 16 ? ReadCString(p, o + 8, 16) : "",
                };
                rooms[no] = r;
                Console.WriteLine($"    -> D1 room #{no} '{r.Title}' map={r.MapId} max={r.Max} team={r.TeamMode} limit={r.Limit} pw={(r.Password.Length > 0)}");
                await D1EnterRoomAsync(session, r, world, created: true);
                if (badTitle) await WordNoticeAsync(session, "제목에 쓸 수 없는 말이 있어 기본 제목으로 열었습니다.");
                break;
            }

            case 200 when p.Length >= 5: // 입장 [roomNo]{pass16}
            {
                uint err = uint.MaxValue;
                if (!rooms.TryGetValue(p[4], out var r)) err = 0;
                else if (r.Playing) err = 21;
                else if (r.Cur >= r.Max) err = 3;
                else if (r.Password.Length > 0 && p.Length < 21) err = 6; // 클라가 비밀번호 창을 띄우고 다시 보낸다
                else if (r.Password.Length > 0 && ReadCString(p, 5, 16) != r.Password) err = 7;
                if (err != uint.MaxValue) { await SendPacketAsync(session, 10, Pw(208).U32(err).ToArray()); break; }
                await D1EnterRoomAsync(session, r!, world, created: false);
                break;
            }
        }
    }

    private static async Task D1EnterRoomAsync(ClientSession session, D1Room r, WorldState world, bool created)
    {
        int slot = Array.FindIndex(r.Slots, x => x is null);
        if (slot < 0) { await SendPacketAsync(session, 10, Pw(208).U32(3).ToArray()); return; }
        r.Slots[slot] = new D1Slot { S = session };
        if (created) r.HostSlot = slot;
        session.D1Room = r;

        await SendPacketAsync(session, 10, Op(300));
        await SendD1RoomInfoAsync(session, r);
        await SendD1SlotsAsync(session, r);

        // 기존 멤버에게 301 [id][name16][col2 19][slot]
        var w = Pw(301).U32(session.SessionId).Fixed(IdOf(session), 16).Fixed(session.Avatar!.Name, 19).U8(slot);
        await D1ToRoomAsync(r, w.ToArray(), session.SessionId);

        // 로비: 나는 로비 목록에서 빠지고(203), 방 목록 갱신
        await D1ToLobbyAsync(world, r.Town, Pw(203).U32(session.SessionId).ToArray());
        if (created) await D1ToLobbyAsync(world, r.Town, D1RoomRecord205(r));
        else await D1RoomUpdateAsync(world, r, 0x08);
    }

    private static byte[] D1RoomRecord205(D1Room r)
        => Pw(205).U8(r.No).U8(0).U8(r.Flags).U8(r.Max).U8(r.Cur).CStr(r.Title).ToArray();

    private static Task SendD1RoomInfoAsync(ClientSession to, D1Room r)
    {
        // 304: [d0][flags][max][cur][len][title] + 12B + u32 hostSlot + (비번방이면 pass16)
        var w = Pw(304).U8(0).U8(r.Flags).U8(r.Max).U8(r.Cur).LenStr(r.Title, 60);
        D1OptBlock(w, r).U32(r.HostSlot);
        if (r.Password.Length > 0) w.Fixed(r.Password, 16);
        return SendPacketAsync(to, 10, w.ToArray());
    }

    private static Task SendD1SlotsAsync(ClientSession to, D1Room r)
    {
        // 303: [mySlot] + N x 44B {u32 id, name16, col2 19, u8 ready, u8 slot, u8 team, u16 cost}
        var w = Pw(303).U8(r.SlotOf(to.SessionId));
        for (int i = 0; i < D1Room.SlotCount; i++)
        {
            if (r.Slots[i] is not { } sl) continue;
            w.U32(sl.S.SessionId).Fixed(IdOf(sl.S), 16).Fixed(sl.S.Avatar?.Name, 19)
             .Bool(sl.Ready).U8(i).U8(sl.Team).U16(sl.Cost);
        }
        return SendPacketAsync(to, 10, w.ToArray());
    }

    private static async Task D1LeaveRoomAsync(ClientSession session, D1Room r, WorldState world, bool toLobby)
    {
        int slot = r.SlotOf(session.SessionId);
        if (slot < 0) { session.D1Room = null; return; }

        if (r.Playing) await D1GameLeaveAsync(session, r, world);

        r.Slots[slot] = null;
        session.D1Room = null;
        if (r.HostSlot == slot)
        {
            // 방장은 사람에게만 넘긴다
            int next = Array.FindIndex(r.Slots, x => x is not null && !x.S.IsBot);
            r.HostSlot = next < 0 ? 0 : next;
        }

        var rooms = world.D1.Town(r.Town);
        if (!r.HasHuman)
        {
            // 봇만 남은 방은 닫는다
            Array.Clear(r.Slots);
            r.Playing = false;
            rooms.TryRemove(r.No, out _);
            await D1ToLobbyAsync(world, r.Town, Pw(206).U8(r.No).ToArray(), session.SessionId);
        }
        else
        {
            await D1ToRoomAsync(r, Pw(302).U32(session.SessionId).U32(slot).U32(r.HostSlot).ToArray());
            await D1RoomUpdateAsync(world, r, 0x08);
        }

        if (toLobby)
        {
            // 로비 200 은 채팅·유저 목록을 지우므로 다시 채운다
            await SendPacketAsync(session, 10, Op(200));
            await SendD1LobbyInitAsync(session, world);
            await D1ToLobbyAsync(world, r.Town, User42(Pw(202), session).ToArray(), session.SessionId);
        }
    }

    // ───────────────────────── 대기실 ─────────────────────────

    private static async Task D1RoomPacketAsync(ClientSession session, D1Room r, uint op, byte[] p, WorldState world)
    {
        int mySlot = r.SlotOf(session.SessionId);
        if (mySlot < 0) { session.D1Room = null; return; }
        var me = r.Slots[mySlot]!;
        bool isHost = r.HostSlot == mySlot;
        Task Err(uint code, params byte[] data) => SendPacketAsync(session, 10, Pw(307).U32(code).Bytes(data).ToArray());
        ClientSession? ByName(int off)
        {
            string n = ReadCString(p, off, 16);
            return FindByIdIn(r.Members, n);
        }

        if (D1RelayOps.Contains(op) || D1BarrierOps.Contains(op) || op is 5001 or 5003 or 5004 or 3001 or 3002 or 3010 or 3014)
        {
            await D1GamePacketAsync(session, r, op, p, world);
            return;
        }

        // 312 이후에는 참가자·팀·맵을 유지한다. 강퇴로 배리어에 남은 참가자가 사라지면 진행이 멈춘다.
        if (r.Playing && op is 302 or 303 or 306) return;

        switch (op)
        {
            case 300: // 나가기
                if (r.Playing && r.Active.Contains(session.SessionId)) break;
                await D1LeaveRoomAsync(session, r, world, toLobby: true);
                break;

            case 304 when p.Length > 4: // 채팅
            {
                string text = ReadText(p, 4);
                if (await TryD1CommandAsync(session, text, 308, world)) break;
                if (text.Trim() == "/랜덤맵")
                {
                    if (!isHost) { await Err(8); break; }
                    if (r.Playing) break;
                    var choices = D1Maps.Where(m => m.Level == r.Level && m.Id != r.MapId).ToArray();
                    if (choices.Length == 0) { await D1NoticeAsync(session, "현재 난이도에 선택할 맵이 없습니다."); break; }
                    var chosen = choices[Random.Shared.Next(choices.Length)];
                    await D1OptionsAsync(session, r, [0, 0, 0, 0, 0x20, chosen.Id, chosen.Level], true, world);
                    break;
                }
                // 클라는 모르는 슬래시 명령을 일반 채팅으로 보낸다(4Leaf.dll 400A7240) → /봇 은 서버 명령
                if (LadderJoin(text)) { await LadderJoinAsync(session, r, isHost, world); break; }
                if (D1BotCommand(text) is { } add) { await D1BotCommandAsync(session, r, add, isHost, world); break; }
                if (await PersonalCommandAsync(session, text, world)) break;
                if (me.ChatBanned) { await Err(10); break; }
                if (await RefuseTextAsync(session, text, world)) break;
                await D1ToRoomAsync(r, Pw(308).U32(session.SessionId).CStr(text).ToArray());
                break;
            }

            case 305 when p.Length >= 20: // 귓속말 [name16][msg]
            {
                var t = ByName(4);
                string msg = ReadText(p, 20);
                if (t is null) { await SendPacketAsync(session, 10, Pw(309).U8(0).CStr(ReadCString(p, 4, 16)).ToArray()); break; }
                if (await RefuseTextAsync(session, msg, world, secret: true) || await WhisperRefusedAsync(session, t, world)) break;
                await SendPacketAsync(t, 10, Pw(309).U8(2).U32(session.SessionId).CStr(msg).ToArray());
                await SendPacketAsync(session, 10, Pw(309).U8(1).U32(t.SessionId).CStr(msg).ToArray());
                break;
            }

            case 303 when p.Length >= 8: // 슬롯 상태 [u32 sub]...
            {
                uint sub = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4));
                if (sub == 0) // 레디 토글
                {
                    me.Ready = !me.Ready;
                    await D1ToRoomAsync(r, Pw(306).U8(mySlot).U32(0).ToArray());
                }
                else if (sub == 1 && p.Length >= 9) // 팀
                {
                    me.Team = r.TeamMode == 0 ? (byte)0 : Math.Min(p[8], (byte)D1Room.SlotCount);
                    await D1ToRoomAsync(r, Pw(306).U8(mySlot).U32(1).U8(me.Team).ToArray());
                }
                else if (sub == 2 && p.Length >= 12) // 카드 [u16 totalCost][u8 cardSlot][u8 chrId(0=제거)], chrId = CSItemInfo +0x5B
                {
                    // 클라가 보낸 총비용은 믿지 않고 가방 카드의 소환 비용으로 다시 계산한다(0 을 보내 비용 제한을 넘는 것 방지)
                    byte cs = p[10], cardId = p[11];
                    int? total = cs < 4 ? D1DeckCost(me.Cards, cs, cardId, D1OwnedSummons(session, world)) : null;
                    if (total is null || !D1CostAllowed(r.Limit, total.Value))
                    {
                        string reason = total is null ? "카드 보유·슬롯 검사 실패" : "소환 비용 한도 초과";
                        world.Monitoring.GameSignal(session, "주잔 덱 선택 거부", $"방 {r.No} · {reason}");
                        await Err(12, cs);
                        break;
                    }
                    me.Cards[cs] = cardId;
                    me.Cost = (ushort)total.Value;
                    await D1ToRoomAsync(r, Pw(306).U8(mySlot).U32(2).U16(me.Cost).ToArray());
                    await D1MatchBotsAsync(r, world);
                }
                break;
            }

            case 302 when p.Length >= 5: // 옵션 변경 (방장)
                await D1OptionsAsync(session, r, p, isHost, world);
                break;

            case 306 when p.Length >= 20: // 강퇴 (방장)
            {
                if (!isHost) { await Err(8); break; }
                var t = ByName(4);
                if (t is null || t.SessionId == session.SessionId) { await SendPacketAsync(session, 10, Pw(310).U8(0).U8(0).U32(0).ToArray()); break; }
                int ts = r.SlotOf(t.SessionId);
                if (t.IsBot)
                {
                    await D1RemoveBotAsync(r, ts, world);
                    break;
                }
                await D1ToRoomAsync(r, Pw(310).U8(1).U8(ts).U32(t.SessionId).ToArray(), t.SessionId);
                await SendPacketAsync(t, 10, Pw(310).U8(2).U8(ts).U32(session.SessionId).ToArray());
                // 대상 클라는 스스로 로비 화면으로 돌아간다 → 서버는 소속만 정리하고 로비 데이터를 다시 보낸다
                r.Slots[ts] = null;
                t.D1Room = null;
                await D1RoomUpdateAsync(world, r, 0x08);
                await SendD1LobbyInitAsync(t, world);
                await D1ToLobbyAsync(world, r.Town, User42(Pw(202), t).ToArray(), t.SessionId);
                break;
            }

            case 307 when p.Length >= 22: // 금지/허용 [u8 type][u8 on][name16]
            {
                if (!isHost) { await Err(8); break; }
                byte type = p[4];
                bool on = p[5] != 0;
                var t = ByName(6);
                if (t is null) { await SendPacketAsync(session, 10, Pw(311).U8(0).U8(type).CStr(ReadCString(p, 6, 16)).ToArray()); break; }
                if (type == 0) r.Slots[r.SlotOf(t.SessionId)]!.ChatBanned = on;
                await SendPacketAsync(session, 10, Pw(311).U8(on ? 1 : 2).U8(type).CStr(IdOf(t)).ToArray());
                await SendPacketAsync(t, 10, Pw(311).U8(on ? 3 : 4).U8(type).CStr(IdOf(session)).ToArray());
                break;
            }

            case 308: // 게임 시작 (방장)
                await D1StartGameAsync(session, r, isHost, world);
                break;

            case 3012: // 게임 창 닫힘 (D1Main 반환)
                await D1GameReturnAsync(session, r, world);
                break;

            case 309: // /재산 — 전용 응답 op 가 없어 본인에게만 채팅(308)으로 알려 준다
                await SendPacketAsync(session, 10, Pw(308).U32(session.SessionId)
                    .CStr($"{session.Avatar!.Gp} GP {session.Avatar.Fp} FP").ToArray());
                break;

            default:
                Console.WriteLine($"    [Unhandled D1 WaitRoom op] {op} len={p.Length}");
                break;
        }
    }

    private static async Task D1OptionsAsync(ClientSession session, D1Room r, byte[] p, bool isHost, WorldState world)
    {
        if (!isHost) { await SendPacketAsync(session, 10, Pw(307).U32(8).ToArray()); return; }
        byte mask = p[4];
        int o = 5;
        bool Need(int n) => o + n <= p.Length;
        // C→S 302 순서: flags, title, pass16, max, map+level, team, limit
        byte flags = r.Flags; string title = r.Title; string? pass = null; byte max = r.Max; byte map = (byte)r.MapId, level = r.Level, team = r.TeamMode, limit = r.Limit;
        if ((mask & 0x01) != 0 && Need(1)) flags = p[o++];
        if ((mask & 0x02) != 0 && Need(1)) { int n = p[o++]; if (Need(n)) { title = TruncateCp949(ReadCString(p, o, n), DiceTitleBytes); o += n; } }
        if ((mask & 0x10) != 0 && Need(16)) { pass = ReadCString(p, o, 16); o += 16; }
        if ((mask & 0x04) != 0 && Need(1)) max = p[o++];
        if ((mask & 0x20) != 0 && Need(2)) { map = p[o++]; level = p[o++]; }
        if ((mask & 0x40) != 0 && Need(1)) team = p[o++];
        if ((mask & 0x80) != 0 && Need(1)) limit = p[o++];

        if (D1Maps.All(m => m.Id != map) || level > 2) { map = (byte)r.MapId; level = r.Level; } // 없는 맵은 바꾸지 않는다

        if ((mask & 0x04) != 0 && (max < 2 || max < r.Cur || max > D1Room.SlotCount)) { await SendPacketAsync(session, 10, Pw(307).U32(16).ToArray()); return; }

        // 305는 모든 덱을 초기화한다. 봇 덱을 먼저 골라야 실패 시 기존 옵션을 유지할 수 있다.
        var botDecks = new Dictionary<int, (byte[] Cards, ushort Cost)>();
        if ((mask & 0x80) != 0)
        {
            for (int i = 0; i < r.Slots.Length; i++)
            {
                if (r.Slots[i] is not { S.IsBot: true } bot) continue;
                if ((bot.Stage > 0 ? D1PickBotDeck(world, limit, LadderCost(bot.Stage, world.Tuning), full: true) : D1PickBotDeck(world, limit)) is not { } deck)
                {
                    await D1NoticeAsync(session, NoBotDeck);
                    return;
                }
                botDecks.Add(i, deck);
            }
        }
        if ((mask & 0x02) != 0 && !string.IsNullOrWhiteSpace(title) && title != r.Title && !await RefuseTitleAsync(session, title, world)) r.Title = title;
        if ((mask & 0x10) != 0) r.Password = pass ?? "";
        else if ((mask & 0x01) != 0 && (flags & 1) == 0) r.Password = "";
        if ((mask & 0x04) != 0) r.Max = max;
        if ((mask & 0x20) != 0) { r.MapId = map; r.Level = level; }
        if ((mask & 0x40) != 0) { r.TeamMode = team; if (team == 0) foreach (var sl in r.Slots) if (sl is not null) sl.Team = 0; }
        if ((mask & 0x80) != 0)
        {
            r.Limit = limit;
            for (int i = 0; i < r.Slots.Length; i++)
            {
                if (r.Slots[i] is not { } sl) continue;
                Array.Clear(sl.Cards);
                sl.Cost = 0;
                sl.MatchedCost = 0;
                if (botDecks.TryGetValue(i, out var deck))
                {
                    deck.Cards.CopyTo(sl.Cards, 0);
                    sl.Cost = deck.Cost;
                }
            }
        }

        // S→C 305 순서: flags, title, max, pass16, map+level, team, limit
        var w = Pw(305).U8(mask);
        if ((mask & 0x01) != 0) w.U8(r.Flags);
        if ((mask & 0x02) != 0) { var t = Cp949.GetBytes(r.Title); w.U8(t.Length).Bytes(t); }
        if ((mask & 0x04) != 0) w.U8(r.Max);
        if ((mask & 0x10) != 0) w.Fixed(r.Password, 16);
        if ((mask & 0x20) != 0) w.U8((int)r.MapId).U8(r.Level);
        if ((mask & 0x40) != 0) w.U8(r.TeamMode);
        if ((mask & 0x80) != 0) w.U8(r.Limit);
        await D1ToRoomAsync(r, w.ToArray());
        foreach (var (i, deck) in botDecks)
            await D1ToRoomAsync(r, Pw(306).U8(i).U32(2).U16(deck.Cost).ToArray());
        await D1RoomUpdateAsync(world, r, (byte)(0x01 | ((mask & 0x02) != 0 ? 0x02 : 0) | ((mask & 0x04) != 0 ? 0x04 : 0)));
    }

    /// <summary>주사위 지역의 모든 채팅 칸에서 되는 명령(/도움말, /전적, /순위). 본인에게만 답한다.</summary>
    private static async Task<bool> TryD1CommandAsync(ClientSession session, string text, uint chatOp, WorldState world)
    {
        if (await TooFastAsync(session, world)) return true;
        var lines = text.Trim() == "/도움말" ? D1HelpLines(chatOp)
            : session.Avatar is { } me && world.Repo is { } repo ? DiceRecordLines(text, me, repo, DateTimeOffset.UtcNow, world.Tuning) : null;
        if (lines is null) return false;
        foreach (string line in lines)
        {
            var w = Pw(chatOp).U32(session.SessionId);
            if (chatOp == 5003) w.U8(1); // 게임 채팅은 색상 바이트가 필요하다.
            await SendPacketAsync(session, 10, w.CStr(line).ToArray());
        }
        return true;
    }

    private static List<string> D1HelpLines(uint chatOp)
    {
        if (chatOp == 5003)
            return ["[도움말] 게임 중에는 / 대신 !를 씁니다.", .. RecordHelp.Concat(CommonHelp).Select(line => line.Replace('/', '!')), HelpPrivacyNotice];
        List<string> lines =
        [
            "[도움말] 컴퓨터와 대전하는 방법",
            "방장이 대기실 채팅에 /봇 추가를 입력하면 컴퓨터가 참가합니다.",
            "대기실에서 방장이 /랜덤맵을 입력하면 같은 난이도의 다른 맵을 고릅니다.",
            "게임을 시작하려면 START를 누르세요.",
            "/봇 빼기로 마지막에 추가한 컴퓨터를 내보냅니다.",
            LadderHelp
        ];
        if (chatOp == 308) lines.Add("/재산 입력 시 보유 GP와 FP를 확인합니다.");
        lines.AddRange(RecordHelp);
        lines.AddRange(CommonHelp);
        lines.Add("게임 중에는 / 대신 !를 씁니다. 예: !순위");
        lines.Add(HelpPrivacyNotice);
        return lines;
    }

    // ───────────────────────── 봇(컴퓨터 참가자) ─────────────────────────
    //  대기실 채팅 "/봇 추가" · "/봇 빼기"(방장). 봇은 연결 없는 가짜 세션이라 클라 화면은 그대로 쓴다.
    //  게임은 각 클라가 같은 seed 로 똑같이 돌리므로(lockstep) 봇 차례에 서버가 3006(자동 진행)만 보내면
    //  모든 클라가 그 차례를 자동 굴림/자동 선택으로 똑같이 진행한다(Dice.dll 4101DAC0).

    private static int _nextBotId = 0x40000000;

    /// <summary>"/봇 추가" → true, "/봇 빼기" → false, 봇 명령이 아니면 null.</summary>
    internal static bool? D1BotCommand(string text)
    {
        var t = text.Trim();
        if (!t.StartsWith("/봇")) return null;
        var arg = t[2..].Trim();
        return arg switch
        {
            "추가" or "/추가" or "넣기" or "+" => true,
            "빼기" or "/빼기" or "제거" or "삭제" or "-" => false,
            _ => null,
        };
    }

    private static Task D1NoticeAsync(ClientSession to, string text)
        => SendPacketAsync(to, 10, Pw(308).U32(to.SessionId).CStr(text).ToArray());

    private const string NoBotDeck = "봇이 사용할 카드가 없습니다. 소환 한도를 높여 주세요.";

    private static (byte CharId, byte[] EquipBlob) D1RandomBotAppearance(ItemCatalog catalog)
    {
        bool female = Random.Shared.Next(2) != 0;
        // Registry의 SAva00~06, SAva80~86. 몸·표정·기본 머리는 캐릭터에 맡긴다.
        byte charId = (byte)((female ? 0x80 : 0) | Random.Shared.Next(7));
        var outfit = catalog.AllItems
            .Where(i => i.SubType is >= 4 and <= 9 && i.ItemId != 0 && i.Name != "무효 아이템")
            .Where(i => i.Gender == 0 || i.Gender == (female ? 2 : 1))
            .GroupBy(i => i.SubType)
            .Select(g => g.ElementAt(Random.Shared.Next(g.Count())))
            .ToArray();
        Random.Shared.Shuffle(outfit);

        var equip = new byte[32];
        int count = Math.Min(outfit.Length, equip.Length / 2);
        for (int i = 0; i < count; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(equip.AsSpan(i * 2, 2), (ushort)outfit[i].ItemId);
        return (charId, equip);
    }

    /// <summary>카드를 고른 사람들의 평균 소환 수치. 아무도 고르지 않았으면 null.</summary>
    internal static int? D1HumanDeckCost(D1Room r)
    {
        var costs = r.Slots.Where(x => x is { S.IsBot: false, Cost: > 0 }).Select(x => (int)x!.Cost).ToList();
        return costs.Count == 0 ? null : (int)Math.Round(costs.Average());
    }

    /// <summary>자동 난이도(3): 사람들의 덱이 바뀌었으면 봇 덱을 비슷한 소환 수치로 다시 고른다.</summary>
    internal static async Task D1MatchBotsAsync(D1Room r, WorldState world)
    {
        if (world.D1BotDifficulty != ServerConfig.D1BotAuto) return;
        await r.Lock.WaitAsync();
        try
        {
            if (r.Playing || D1HumanDeckCost(r) is not { } match) return;
            for (int i = 0; i < r.Slots.Length; i++)
            {
                if (r.Slots[i] is not { S.IsBot: true, Stage: 0 } sl || sl.MatchedCost == match) continue;
                if (D1PickBotDeck(world, r.Limit, match) is not { } deck) continue;
                Array.Clear(sl.Cards);
                deck.Cards.CopyTo(sl.Cards, 0);
                sl.Cost = deck.Cost;
                sl.MatchedCost = match;
                await D1ToRoomAsync(r, Pw(306).U8(i).U32(2).U16(sl.Cost).ToArray());
            }
        }
        finally { r.Lock.Release(); }
    }

    private static (byte[] Cards, ushort Cost)? D1PickBotDeck(WorldState world, byte limit, int? match = null, bool full = false)
    {
        var pool = world.Catalog.AllCards.Where(c => c.ChrId != 0 && c.Summon > 0)
            .OrderBy(c => c.Summon).DistinctBy(c => c.ChrId).ToArray();
        if (pool.Length == 0) return null;
        Random.Shared.Shuffle(pool);
        // 자동 난이도는 사람들의 평균을 목표로 삼는다. 아직 아무도 카드를 고르지 않았으면 설정한 목표를 쓴다.
        int target = match ?? world.D1BotTargetCost;
        int cap = limit >= 9 ? target : Math.Min(limit * 50, target);
        int percent = full ? 100 : world.D1BotDifficulty switch { 0 => 60, 1 => 80, _ => 100 };
        // 낮은 난이도에서 가장 저렴한 카드도 못 고르면 방 한도 안에서 한 장은 허용한다.
        int max = Math.Min(cap, Math.Max(pool.Min(c => (int)c.Summon), cap * percent / 100));
        if (max <= 0) return null;

        // (장수, 합계)별로 조합을 저장한다. 각 말은 한 덱에 한 번만 사용한다.
        var decks = new byte[5, max + 1][];
        decks[0, 0] = [];
        foreach (var card in pool)
        {
            for (int n = 4; n >= 1; n--)
            for (int cost = card.Summon; cost <= max; cost++)
            {
                if (decks[n, cost] is null && decks[n - 1, cost - card.Summon] is { } prev)
                    decks[n, cost] = [.. prev, card.ChrId];
            }
            if (decks[4, max] is { } exact) return (exact, (ushort)max);
        }
        // 목표 합계에 가장 가까운 조합을 고르고, 동점이면 카드 수가 많은 쪽을 쓴다.
        for (int cost = max; cost > 0; cost--)
        for (int n = 4; n >= 1; n--)
            if (decks[n, cost] is { } best) return (best, (ushort)cost);
        return null;
    }

    private static async Task D1BotCommandAsync(ClientSession session, D1Room r, bool add, bool isHost, WorldState world)
    {
        if (!isHost) { await SendPacketAsync(session, 10, Pw(307).U32(8).ToArray()); return; }
        if (r.Playing) { await D1NoticeAsync(session, "게임 중에는 봇을 바꿀 수 없습니다."); return; }
        if (!add)
        {
            int last = Array.FindLastIndex(r.Slots, x => x is not null && x.S.IsBot);
            if (last < 0) { await D1NoticeAsync(session, "뺄 봇이 없습니다."); return; }
            await D1RemoveBotAsync(r, last, world);
            return;
        }

        int slot = Array.FindIndex(r.Slots, x => x is null);
        if (slot < 0 || r.Cur >= r.Max) { await D1NoticeAsync(session, "빈 자리가 없습니다. 방 인원을 늘려 주세요."); return; }

        int? match = world.D1BotDifficulty == ServerConfig.D1BotAuto ? D1HumanDeckCost(r) : null;
        if (D1PickBotDeck(world, r.Limit, match) is not { } deck)
        {
            await D1NoticeAsync(session, NoBotDeck);
            return;
        }
        int n = 1;
        while (r.Slots.Any(x => x is not null && x.S.Avatar?.Name == $"컴퓨터{n}")) n++;
        await D1AddBotAsync(r, slot, $"컴퓨터{n}", deck, match ?? 0, 0, world);
    }

    private static async Task D1AddBotAsync(D1Room r, int slot, string name, (byte[] Cards, ushort Cost) deck, int matched, int stage, WorldState world)
    {
        var (botCharId, botEquipBlob) = D1RandomBotAppearance(world.Catalog);
        var bot = new ClientSession
        {
            SessionId = Interlocked.Increment(ref _nextBotId),
            Stream = Stream.Null,
            IsBot = true,
            AccountId = name,
            CurrentAgent = r.Town,
            Avatar = new AvatarRecord(0, name, 0, name, botCharId, 1, 0, 0, 0, "", botEquipBlob, []),
        };
        bot.D1Room = r;
        var sl = new D1Slot { S = bot, Ready = true, Team = D1BotTeam(r), Cost = deck.Cost, MatchedCost = matched, Stage = stage };
        deck.Cards.CopyTo(sl.Cards, 0);
        r.Slots[slot] = sl;
        Console.WriteLine($"    -> D1 room #{r.No} bot '{name}' added at slot {slot} (team {sl.Team})");

        // 301 입장(클라는 ready/team 을 0 으로 초기화) → 306 으로 레디·팀을 맞춘다
        await D1ToRoomAsync(r, Pw(301).U32(bot.SessionId).Fixed(IdOf(bot), 16).Fixed(name, 19).U8(slot).ToArray());
        await D1ToRoomAsync(r, Pw(306).U8(slot).U32(0).ToArray());
        if (sl.Team != 0) await D1ToRoomAsync(r, Pw(306).U8(slot).U32(1).U8(sl.Team).ToArray());
        await D1ToRoomAsync(r, Pw(306).U8(slot).U32(2).U16(sl.Cost).ToArray());
        await D1RoomUpdateAsync(world, r, 0x08);
        if (world.D1BotChat)
            await D1BotSayAsync(r, sl, "안녕하세요! 잘 부탁드려요.", "반가워요! 한 판 해요.", "저도 같이 할게요!");
    }

    private static Task D1BotSayAsync(D1Room r, D1Slot? speaker, params string[] lines)
    {
        speaker ??= r.Slots.FirstOrDefault(s => s is { S.IsBot: true, ChatBanned: false });
        if (speaker is null || speaker.ChatBanned) return Task.CompletedTask;
        return D1ToRoomAsync(r, Pw(308).U32(speaker.S.SessionId)
            .CStr(lines[Random.Shared.Next(lines.Length)]).ToArray());
    }

    /// <summary>팀전이면 인원이 가장 적은 팀(1~4), 아니면 0.</summary>
    private static byte D1BotTeam(D1Room r)
    {
        if (r.TeamMode == 0) return 0;
        var counts = new int[5];
        foreach (var s in r.Slots) if (s is not null && s.Team is >= 1 and <= 4) counts[s.Team]++;
        byte best = 1;
        for (byte t = 2; t <= 4; t++) if (counts[t] < counts[best]) best = t;
        return best;
    }

    private static async Task D1RemoveBotAsync(D1Room r, int slot, WorldState world)
    {
        if (r.Slots[slot] is not { S.IsBot: true } sl) return;
        r.Slots[slot] = null;
        sl.S.D1Room = null;
        Console.WriteLine($"    -> D1 room #{r.No} bot '{sl.S.Avatar?.Name}' removed from slot {slot}");
        await D1ToRoomAsync(r, Pw(302).U32(sl.S.SessionId).U32(slot).U32(r.HostSlot).ToArray());
        await D1RoomUpdateAsync(world, r, 0x08);
    }

    /// <summary>봇이 차례를 받고 자동 진행할 때까지의 간격(화면을 따라갈 수 있게 조금 둔다).</summary>
    internal static readonly TimeSpan D1BotDelay = TimeSpan.FromSeconds(2);

    /// <summary>3004 의 kind 3: 콤비·파티로 진행할지 묻는 투표(41013710). 3006 을 받으면 클라가 열린 창을 가결로 닫는다.</summary>
    private const uint D1VoteBarrier = 3;

    /// <summary>배리어가 풀린 직후: 지금 차례가 봇이면 잠시 뒤 3006 을 보내도록 예약한다.</summary>
    private static void D1ScheduleBotLocked(D1Room r)
    {
        // 봇 차례의 투표는 같은 팀 사람이 답한다. 관계없는 클라는 스스로 찬성을 보내므로 봇이 재촉할 일이 없다
        bool botTurn = r.BarrierKind != D1VoteBarrier && r.TurnIdx >= 0 && r.TurnIdx < r.Players.Count && r.Players[r.TurnIdx].IsBot;
        // 7은 일반 선택, 8~10은 방향 선택이다. 한 명일 때만 선택 대기를 줄인다.
        bool soloChoice = r.Active.Count == 1 && r.BarrierKind is >= 7 and <= 10;
        r.BotFollowUp = botTurn && soloChoice;
        var delay = soloChoice ? TimeSpan.FromSeconds(1) : D1BotDelay;
        r.BotActAt = botTurn && r.ElapsedAtEnd == 0 ? DateTimeOffset.UtcNow + delay : null;
    }

    /// <summary>봇이 자기 차례에 아이템을 쓸 확률. 시험에서 바꾼다.</summary>
    internal static double D1BotItemChance = 0.5;

    /// <summary>
    /// 봇 차례가 막 시작됐으면 가끔 시작 손패의 카드를 한 장 쓴다. 사람이 쓸 때와 같은 4006 [gameIdx][손패 번호] 이고,
    /// 모든 클라가 효과를 끝내면 3005 를 보내므로 그 뒤에 3006 으로 굴린다. 도중에 주운 카드는 서버가 알 수 없어 쓰지 않는다.
    /// </summary>
    private static async Task<bool> D1BotUseItemLockedAsync(D1Room r, WorldState world, DateTimeOffset now)
    {
        if (!world.D1BotItems || r.BarrierKind != 0x11 || !r.TurnPassed || r.TurnIdx >= r.BotHands.Length) return false;
        var hand = r.BotHands[r.TurnIdx];
        int index = hand.FindIndex(c => c < world.DiceItemCards.Count && DiceItems.BotCanUse(world.DiceItemCards[c].Type));
        if (index < 0 || Random.Shared.NextDouble() >= D1BotItemChance) return false;

        var card = world.DiceItemCards[hand[index]];
        hand.RemoveAt(index); // 클라도 쓴 카드 뒤를 한 칸씩 당긴다(41005B20). 새로 얻은 카드는 맨 뒤에 붙는다
        r.BotActAt = null;
        r.BotFollowUp = false;
        r.InputDeadline = now.AddSeconds(D1InputTimeoutSec); // 3005 가 오지 않아도 자동 진행으로 이어 간다
        Console.WriteLine($"    -> D1 room #{r.No} bot (gameIdx {r.TurnIdx}) uses item '{card.Name}' at hand {index}");
        await SendAllAsync(D1ActivePlayers(r), 10, Pw(4006).U32(r.TurnIdx).U32(index).ToArray());
        return true;
    }

    // ───────────────────────── 게임 ─────────────────────────

    private static async Task D1StartGameAsync(ClientSession session, D1Room r, bool isHost, WorldState world)
    {
        if (!isHost) { await SendPacketAsync(session, 10, Pw(307).U32(8).ToArray()); return; }
        if (r.Playing) return;
        var slots = r.Slots.Select((sl, i) => (sl, i)).Where(x => x.sl is not null).ToList();
        uint err = 0;
        if (slots.Count < 2) err = 0x12;
        else if (slots.Any(x => x.i != r.HostSlot && !x.sl!.Ready)) err = 0x11;
        else if (r.TeamMode != 0)
        {
            var teams = slots.GroupBy(x => x.sl!.Team).ToList();
            if (teams.Count < 2) err = 0x13;
            else if (teams.Max(g => g.Count()) > (slots.Count + 1) / 2) err = 0x14;
        }
        if (err != 0) { await SendPacketAsync(session, 10, Pw(313).U32(err).ToArray()); return; }
        await D1MatchBotsAsync(r, world); // 카드를 고른 뒤 사람이 들어오거나 나갔을 수 있다

        await r.Lock.WaitAsync();
        try
        {
            // 클라의 myIdx = mySlot - (앞선 레디 안 된 슬롯 수) → 방장도 레디 상태여야 모두 같은 번호를 쓴다
            var host = r.Slots[r.HostSlot]!;
            if (!host.Ready)
            {
                host.Ready = true;
                await D1ToRoomAsync(r, Pw(306).U8(r.HostSlot).U32(0).ToArray());
            }

            r.Seed = (uint)Random.Shared.Next();
            r.NextSyncMs = null;
            r.MapBonus = world.D1MapBonuses.GetValueOrDefault(r.MapId);
            r.Players.Clear(); r.Active.Clear(); r.Arrived.Clear(); r.Returned.Clear(); r.Votes.Clear();
            r.ResultPending = false;
            r.ElapsedAtEnd = 0;
            r.Results = null;
            r.Reports.Clear();
            r.Awards.Clear();
            r.ExpAwards.Clear();
            r.MissionGames.Clear();
            r.InputDeadline = null;
            r.TurnIdx = -1;
            r.BarrierKind = null;
            r.BotFollowUp = false;
            r.BotActAt = null;
            r.LastTurnStart = -1;
            r.TurnPassed = false;
            r.LadderStage = LadderStageOf(r, world);
            r.TeamAtStart = slots.Select(x => x.sl!.Team).ToArray();
            var w = Pw(312).U32(r.Seed);
            foreach (var (sl, _) in slots)
            {
                var av = sl!.S.Avatar!;
                r.Players.Add(sl.S);
                if (!sl.S.IsBot) r.Active.Add(sl.S.SessionId); // 봇은 배리어·투표를 보내지 않는다
                var look = new byte[32];
                av.EquipBlob.AsSpan(0, Math.Min(32, av.EquipBlob.Length)).CopyTo(look);
                w.Bytes(sl.Cards).U8(av.CharId).U8(0).Bytes(look);
            }
            r.BotHands = DiceItems.DealStartingHands(r.Seed, r.Players.Count, world.DiceItemCards);
            for (int i = 0; i < r.Players.Count; i++)
                if (!r.Players[i].IsBot) r.BotHands[i].Clear();
            r.Playing = true;
            if (world.D1BotChat)
                await D1BotSayAsync(r, null, "이번엔 제가 먼저 도착할게요!", "다들 행운을 빌어요!", "주사위야, 잘 부탁해!");
            r.StartedAt = DateTimeOffset.UtcNow;
            Console.WriteLine($"    -> D1 room #{r.No} game start seed={r.Seed} players={r.Players.Count}");
            await D1ToRoomAsync(r, w.ToArray());
        }
        finally { r.Lock.Release(); }
        await D1RoomUpdateAsync(world, r, 0x01);
    }

    private static List<ClientSession> D1ActivePlayers(D1Room r) => r.Players.Where(s => r.Active.Contains(s.SessionId)).ToList();

    private static async Task D1GamePacketAsync(ClientSession session, D1Room r, uint op, byte[] p, WorldState world)
    {
        await r.Lock.WaitAsync();
        try
        {
            if (!r.Playing || !r.Active.Contains(session.SessionId)) return;
            if (D1RelayOps.Contains(op))
            {
                bool item = op == 4006 || op == 4011 && p.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4)) == 4006;
                if (D1RelayProblem(op, p, r.Players.IndexOf(session), r.Players.Count, world.DiceItemCards.Count) is { } problem)
                {
                    world.Monitoring.GameSignal(session, item ? "주잔 아이템 사용 거부" : "주잔 게임 명령 거부", $"방 {r.No} · op {op} · {problem}");
                    return;
                }
                if (item) r.BotActAt = null;
                // lockstep: 보낸 사람 포함 전원에게 도착 순서대로 그대로 중계
                await SendAllAsync(D1ActivePlayers(r), 10, p);
                // 클라의 20초 입력 타이머가 멈추는 명령(굴림 2000, 4010[0x7D1], 4008)이면 자동 진행 대기도 끝낸다
                if (op is 2000 or 4008 || (op == 4010 && p.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4)) == 0x7D1))
                {
                    r.InputDeadline = null;
                    r.BotActAt = null; // 사람이 입력 중이면 봇 차례로 잘못 본 것 → 자동 진행하지 않는다
                }
            }
            else if (D1BarrierOps.Contains(op))
            {
                if (!r.Arrived.Add(session.SessionId)) return;
                if (r.Arrived.Count == 1)
                {
                    r.TurnIdx = -1;
                    r.BarrierKind = null;
                }
                r.InputDeadline = null; // 다음 배리어까지 진행 중
                r.BotActAt = null;
                // 3004 [kind][val]: 대부분 val = 현재 차례 참가자의 gameIdx (410271F0 → 4100EB10). kind 12 는 초기화 값(8)
                if (op == 3004 && p.Length >= 12)
                {
                    uint kind = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4));
                    uint val = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(8));
                    if (r.Arrived.Count == 1 && kind != 12 && val < (uint)r.Players.Count)
                    {
                        r.BarrierKind = kind;
                        r.TurnIdx = (int)val;
                    }
                    else if (r.BarrierKind != kind || val != (uint)r.TurnIdx)
                        r.TurnIdx = -1;
                }
                else if (op == 3005 && p.Length >= 8)
                {
                    // 카드 효과가 끝났다(4101D090 → 41027310): [val] 은 3004 와 같은 현재 차례. 봇이면 이어서 굴리게 한다
                    uint val = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4));
                    if (r.Arrived.Count == 1 && val < (uint)r.Players.Count) r.TurnIdx = (int)val;
                    else if (val != (uint)r.TurnIdx) r.TurnIdx = -1;
                }
                else
                {
                    r.TurnIdx = -1;
                }
                if (op == 3009)
                {
                    r.ResultPending = true;
                    if (r.ElapsedAtEnd == 0 && p.Length >= 4 + 5 * r.Players.Count)
                        r.Reports[session.SessionId] = p.AsSpan(4, 5 * r.Players.Count).ToArray();
                }
                await D1CheckBarrierLockedAsync(r, world);
            }
            else if (op == 5001) // 게임 나가기
            {
                await D1GameLeaveLockedAsync(session, r, world);
            }
            else if (op is 5003 or 5004 && p.Length > 4) // 인게임 채팅 (5004 = 팀 탭에서 입력: 같은 팀에게만)
            {
                // S→C 는 항상 5003 [u32 sid][u8 color][text]. color 0 은 빈 줄로 보인다: 1 흰색(일반), 2 회색(팀)
                string text = ReadText(p, 4, DiceGameChatBytes);
                // 게임 창은 / 로 시작하는 글을 보내지 않고 버린다(앞에 빈칸이 있어도 같다). 그래서 게임 중에는 ! 로도 명령을 받는다
                string command = text.TrimStart() is ['!', .. var name] ? "/" + name : text;
                if (await TryD1CommandAsync(session, command, 5003, world) || await PersonalCommandAsync(session, command, world)) return;
                if (await RefuseTextAsync(session, text, world, secret: op == 5004)) return;
                var targets = D1ActivePlayers(r);
                if (op == 5004)
                {
                    byte team = r.Slots[r.SlotOf(session.SessionId)]?.Team ?? 0;
                    targets = targets.Where(t => r.Slots[r.SlotOf(t.SessionId)]?.Team == team).ToList();
                }
                await SendAllAsync(targets, 10, Pw(5003).U32(session.SessionId).U8(op == 5004 ? 2 : 1).CStr(text).ToArray());
            }
            else if (op is 3001 or 3002) // 투표(콤비/파티 진행) 찬성/반대
            {
                r.BotActAt = null;
                r.Votes[session.SessionId] = op == 3001;
                await D1CheckVotesLockedAsync(r);
            }
            else if (op == 3010)
            {
                Console.WriteLine($"    [D1] OUT OF SYNC reported by #{session.SessionId} room #{r.No}");
            }
        }
        finally { r.Lock.Release(); }
    }

    /// <summary>
    /// 투표 결과 S→C 3000: 4 = 가결, 그 밖의 0 아닌 값 = 부결(0 은 클라가 무시해 창이 닫히지 않는다).
    /// 체스맨 주인이 아닌 클라는 자동으로 찬성을 보내므로 전원 찬성일 때만 가결이다.
    /// </summary>
    private static async Task D1CheckVotesLockedAsync(D1Room r)
    {
        if (r.Votes.Count == 0 || !r.Active.All(r.Votes.ContainsKey)) return;
        uint result = r.Active.All(id => r.Votes[id]) ? 4u : 5u;
        r.Votes.Clear();
        r.InputDeadline = null;
        await SendAllAsync(D1ActivePlayers(r), 10, Pw(3000).U32(result).ToArray());
    }

    /// <summary>클라는 20초 무입력이면 입력만 잠근다. 자동 굴림/선택/창 닫기는 서버가 3006 으로 일으켜야 한다.</summary>
    internal const int D1InputTimeoutSec = 23;

    /// <summary>1초마다: 입력 대기 시간이 지난 방에 3006(자동 진행)을 보낸다.</summary>
    internal static async Task TickD1Async(WorldState world, DateTimeOffset now)
    {
        foreach (var town in world.D1.Rooms.Values)
        foreach (var r in town.Values)
        {
            if (!r.Playing) continue;
            if (r.NextSyncMs is long dueMs && Environment.TickCount64 >= dueMs)
            {
                await r.Lock.WaitAsync();
                try
                {
                    long ms = Environment.TickCount64;
                    if (r.Playing && r.ElapsedAtEnd == 0 && r.NextSyncMs is long next && ms >= next)
                    {
                        r.NextSyncMs = ms + 10_000;
                        await SendAllAsync(D1ActivePlayers(r), 10, Pw(3015).U32(unchecked((uint)ms)).ToArray());
                    }
                }
                finally { r.Lock.Release(); }
            }
            if (r.BotActAt is { } botDue && now >= botDue)
            {
                await r.Lock.WaitAsync();
                try
                {
                    if (r.BotActAt is not { } current || now < current) continue;
                    if (!r.Playing || r.ElapsedAtEnd != 0 || r.Active.Count == 0 ||
                        r.Arrived.Count != 0 || r.Votes.Count != 0 || r.TurnIdx < 0 ||
                        !r.Players[r.TurnIdx].IsBot) { r.BotActAt = null; continue; }
                    if (await D1BotUseItemLockedAsync(r, world, now)) continue;
                    // 한 사람과 봇만 있을 때 한 번 더 확인한다. 새 입력·배리어는 예약을 취소한다.
                    r.BotActAt = r.BotFollowUp && r.Active.Count == 1 ? now.AddSeconds(5) : null;
                    r.BotFollowUp = false;
                    r.InputDeadline = now.AddSeconds(D1InputTimeoutSec);
                    Console.WriteLine($"    -> D1 room #{r.No} bot turn (gameIdx {r.TurnIdx}): 3006 (auto)");
                    await SendAllAsync(D1ActivePlayers(r), 10, Op(3006));
                }
                finally { r.Lock.Release(); }
                continue;
            }
            if (r.InputDeadline is not { } due || now < due) continue;
            await r.Lock.WaitAsync();
            try
            {
                if (!r.Playing || r.ElapsedAtEnd != 0 || r.InputDeadline is null || r.Active.Count == 0) { r.InputDeadline = null; continue; }
                if (now < r.InputDeadline.Value) continue;
                r.Votes.Clear(); // 3006 을 받은 클라는 열려 있는 투표창을 스스로 가결로 닫는다
                r.InputDeadline = now.AddSeconds(D1InputTimeoutSec); // 자동 진행 뒤에도 입력이 또 필요하면 다시
                Console.WriteLine($"    -> D1 room #{r.No} input timeout: 3006 (auto)");
                await SendAllAsync(D1ActivePlayers(r), 10, Op(3006));
            }
            finally { r.Lock.Release(); }
        }
    }

    // Dice/MapList.d1의 25개 맵과 난이도. 기본 GP 설정을 바꿔도 선택 가능한 맵은 바뀌지 않는다.
    internal static readonly (byte Id, byte Level)[] D1Maps =
    [
        (205,0), (197,0), (199,0), (200,0), (193,0),
        (187,1), (198,1), (173,1), (191,1), (189,1), (192,1), (190,1), (153,1), (159,1),
        (219,2), (221,2), (202,2), (207,2), (165,2), (160,2), (172,2), (195,2), (180,2), (183,2), (149,2)
    ];

    /// <summary>맵별 GP 보너스 (Dice.dll 4108F53C, 키 = 맵 id).</summary>
    /// <summary>GP 를 인정하는 최소 경과 시간(초): 인원 x 1.5분(내림), 2명 미만이면 3분 — 클라 결과창과 같은 기준.</summary>
    internal static uint D1MinSeconds(int n) => (uint)((n < 2 ? 3 : n * 3 / 2) * 60);

    /// <summary>
    /// 클라 결과창(Dice.dll 41006050)과 같은 식. results = 플레이어당 5B {등급, 자기 진행률, 팀 진행률, 전투 수, 승수}.
    /// 진행률 100 이면 보너스 + n², 아니면 ((진행률 x 보너스) / 100 + n²) x 2 / 3, 팀전은 같은 팀 인원으로 나눈다. 나간 사람은 0.
    /// </summary>
    internal static uint D1ComputeGp(byte[]? results, int idx, int n, uint elapsed, uint mapId, bool teamMode, byte[] teams, bool active, IReadOnlyDictionary<uint, int>? bonuses = null, int? matchBonus = null)
    {
        if (!active || results is null || results.Length < (idx + 1) * 5 || elapsed < D1MinSeconds(n)) return 0;
        int bonus = matchBonus ?? (bonuses ?? ServerConfig.DefaultD1MapBonuses).GetValueOrDefault(mapId);
        int prog = results[idx * 5 + (teamMode ? 2 : 1)];
        int gp = prog >= 100 ? bonus + n * n : (prog * bonus / 100 + n * n) * 2 / 3;
        if (teamMode && idx < teams.Length)
            gp /= Math.Max(1, teams.Count(t => t == teams[idx]));
        return (uint)Math.Max(0, gp);
    }

    /// <summary>보상을 정하는 값(자기·팀 진행률)이 모두 같은지.</summary>
    private static bool D1SameProgress(byte[] a, byte[] b)
        => a.Length == b.Length && Enumerable.Range(0, a.Length).All(i => i % 5 is not (1 or 2) || a[i] == b[i]);

    /// <summary>
    /// 남은 사람들이 보낸 결과(3009, 안 보냈으면 null)를 대조한다. lockstep 이라 정상 클라는 모두 같은 값을 보낸다.
    /// 과반이 같으면 그 값, 아니면 참가자마다 가장 낮은 진행률을 쓴다(혼자서 자기 보상을 올릴 수 없다).
    /// 과반이 없는데 보내지 않은 사람도 있으면 null(보상 없음). 사람이 한 명이면 대조할 상대가 없어 그대로 쓴다.
    /// </summary>
    internal static byte[]? D1AgreeResults(IReadOnlyList<byte[]?> reports)
    {
        var sent = reports.OfType<byte[]>().ToList();
        if (sent.FirstOrDefault(a => sent.Count(b => D1SameProgress(a, b)) * 2 > reports.Count) is { } agreed) return agreed;
        if (sent.Count == 0 || sent.Count < reports.Count) return null;
        var lowest = sent[0].ToArray();
        for (int i = 0; i < lowest.Length; i++)
            if (i % 5 is 1 or 2) lowest[i] = sent.Min(x => x[i]);
        return lowest;
    }

    /// <summary>활성 참가자 전원이 도착하면 3003, 결과 배리어였으면 이어서 3013 [elapsedSec][numPlayers] (한 게임에 한 번).</summary>
    private static async Task D1CheckBarrierLockedAsync(D1Room r, WorldState world)
    {
        if (r.Active.Count == 0 || !r.Active.All(r.Arrived.Contains)) return;
        r.Arrived.Clear();
        var targets = D1ActivePlayers(r);
        // 3003을 읽은 직후의 틱에서도 현재 차례 예약을 볼 수 있게 먼저 설정한다.
        if (!r.ResultPending && r.ElapsedAtEnd == 0)
        {
            r.InputDeadline = DateTimeOffset.UtcNow.AddSeconds(D1InputTimeoutSec);
            if (r.BarrierKind == 0x11)
            {
                r.NextSyncMs ??= Environment.TickCount64;
                if (r.LastTurnStart >= 0 && r.LastTurnStart != r.TurnIdx) r.TurnPassed = true;
                r.LastTurnStart = r.TurnIdx;
            }
            D1ScheduleBotLocked(r);
        }
        await SendAllAsync(targets, 10, Op(3003));
        if (r.ResultPending)
        {
            r.ResultPending = false;
            r.InputDeadline = null;
            r.NextSyncMs = null;
            if (r.ElapsedAtEnd != 0) return; // 팀전은 결과 배리어가 두 번 올 수 있다
            r.ElapsedAtEnd = (uint)Math.Max(1, (DateTimeOffset.UtcNow - r.StartedAt).TotalSeconds);
            int n = r.Players.Count;
            int winFp = world.D1WinFp;
            var reports = targets.Select(t => r.Reports.GetValueOrDefault(t.SessionId)).ToList();
            r.Results = D1AgreeResults(reports);
            for (int i = 0; i < targets.Count; i++)
                if (reports[i] is not { } mine || r.Results is null || !D1SameProgress(mine, r.Results))
                    world.Monitoring.GameSignal(targets[i], "주잔 결과 불일치", $"방 {r.No} · 참가자끼리 보낸 결과가 다름");
            for (int i = 0; i < n; i++)
            {
                var player = r.Players[i];
                if (player.IsBot || !r.Active.Contains(player.SessionId)) continue;
                uint gp = D1ComputeGp(r.Results, i, n, r.ElapsedAtEnd, r.MapId, r.TeamMode != 0, r.TeamAtStart, true, matchBonus: r.MapBonus);
                int progress = i * 5 + (r.TeamMode == 0 ? 1 : 2);
                bool won = r.ElapsedAtEnd >= D1MinSeconds(n) && r.Results is { } results &&
                    results.Length == n * 5 && results[progress] == 100;
                r.Awards[player.SessionId] = (gp, won ? winFp : 0);
            }
            RecordDiceGame(r, world); // 결과 화면을 본 사람이 바로 /전적 을 쳐도 맞게 먼저 남긴다
            await SendAllAsync(targets, 10, Pw(3013).U32(r.ElapsedAtEnd).U32(n).ToArray());
            Console.WriteLine($"    -> D1 room #{r.No} game over ({r.ElapsedAtEnd}s, GP/FP=[{string.Join(",", r.Players.Select(p => r.Awards.GetValueOrDefault(p.SessionId)))}])");
        }
    }

    private static async Task D1GameLeaveLockedAsync(ClientSession session, D1Room r, WorldState world)
    {
        if (!r.Active.Remove(session.SessionId)) return;
        int idx = r.Players.FindIndex(x => x.SessionId == session.SessionId);
        r.Arrived.Remove(session.SessionId);
        r.Votes.Remove(session.SessionId);
        // 결과(3013)가 나간 뒤 창을 닫는 것은 정상 종료 → 알리지 않는다
        if (r.ElapsedAtEnd == 0)
            await SendAllAsync(D1ActivePlayers(r), 10, Pw(5001).U32(idx).ToArray());
        await D1CheckBarrierLockedAsync(r, world);
        await D1CheckVotesLockedAsync(r);
    }

    private static async Task D1GameLeaveAsync(ClientSession session, D1Room r, WorldState world)
    {
        await r.Lock.WaitAsync();
        try { await D1GameLeaveLockedAsync(session, r, world); }
        finally { r.Lock.Release(); }
        await D1MaybeEndPlayingAsync(r, world, session.SessionId);
    }

    /// <summary>0xBC4: 게임 창이 닫혀 대기실로 돌아옴 → 314 [totalGP][u16], 레디 해제.</summary>
    private static async Task D1GameReturnAsync(ClientSession session, D1Room r, WorldState world)
    {
        await r.Lock.WaitAsync();
        try
        {
            if (!r.Playing || !r.Players.Contains(session) || !r.Returned.Add(session.SessionId)) return;
            await D1GameLeaveLockedAsync(session, r, world);
            uint previousGp = session.Avatar!.Gp;
            if (r.Awards.Remove(session.SessionId, out var award) && world.Repo is { } repo &&
                (award.Gp > 0 || award.Fp > 0))
                session.Avatar = repo.AwardPoints(session.Avatar!, (int)award.Gp, award.Fp,
                    $"D1 game room #{r.No} ({r.ElapsedAtEnd}s, {r.Players.Count}p)");
            if (r.ExpAwards.Remove(session.SessionId, out int exp) && world.Repo is { } store)
                session.Avatar = GiveExp(session, session.Avatar!, store, exp, world.Tuning); // 314 의 총 GP 에 레벨업 보상도 들어가게 먼저 준다
            string? climbed = null;
            if (r.MissionGames.Remove(session.SessionId, out var played))
            {
                StepDiceMissions(session, played, world);
                climbed = LadderWon(session, r, played, world); // 314 의 총 GP 에 단계 보상도 들어가게 먼저 준다
            }
            CheckAchievements(session, world, DateTimeOffset.UtcNow);
            int slot = r.SlotOf(session.SessionId);
            if (slot >= 0 && r.Slots[slot] is { } sl) sl.Ready = false;
            var av = session.Avatar!;
            await SendPacketAsync(session, 10, Pw(314).U32(av.Gp).U16(av.Fp).ToArray());
            if (av.Gp > previousGp && award.Gp > 0)
                await NotifyGpAsync(session, Math.Min(award.Gp, av.Gp - previousGp));
            await ShowRewardsAsync(session, world);
            await D1MaybeEndPlayingAsync(r, world);
            if (climbed is not null) await LadderNextAsync(session, r, climbed, world);
        }
        finally { r.Lock.Release(); }
    }

    private static async Task D1MaybeEndPlayingAsync(D1Room r, WorldState world, int leavingId = 0)
    {
        if (!r.Playing) return;
        bool allBack = r.Players.All(p => p.IsBot || r.Returned.Contains(p.SessionId) || p.SessionId == leavingId || r.SlotOf(p.SessionId) < 0);
        if (!allBack) return;
        r.Playing = false;
        await D1RoomUpdateAsync(world, r, 0x01);
        if (world.D1BotChat && r.ElapsedAtEnd != 0 && leavingId == 0)
        {
            int winner = r.Results is { } results && results.Length == r.Players.Count * 5
                ? Enumerable.Range(0, r.Players.Count).FirstOrDefault(i =>
                    r.Players[i].IsBot && results[i * 5 + (r.TeamMode == 0 ? 1 : 2)] == 100, -1)
                : -1;
            if (winner >= 0 && r.SlotOf(r.Players[winner].SessionId) is >= 0 and var slot)
                await D1BotSayAsync(r, r.Slots[slot], "이번 판은 제가 이겼네요!", "오늘은 주사위 운이 좋았어요!");
            else
                await D1BotSayAsync(r, null, "수고하셨어요!", "재밌었어요. 한 판 더 할까요?", "다음 판도 기대할게요!");
        }
    }
}
