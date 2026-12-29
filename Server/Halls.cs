using System.Buffers.Binary;

namespace FourLeafServer;

// 강연홀(SpeechHall) / 세미나홀(SeminarHall)
// 근거: CLIENT_ANALYSIS.md "강연홀/세미나홀" 절 (4Leaf.dll 0x40054610~0x40074FC0 정적 분석)
//  - Hall 은 Ch10/Ch11 두 채널과 Map(로비)/Room(방) 두 화면을 가진다.
//  - 클라는 Ch11 이 "닫힐 때" Map<->Room 모드를 토글하고, Ch10 초기화 op(Speech=0, Seminar=1)를 받으면 Ch11 을 연다.
//  - 따라서 로비<->방 이동은 항상 서버 주도: CloseChannel(11) -> Ch10 op(0|1) -> (클라 OpenCh11) -> 대상 화면 초기화.

public enum HallKind { None, Speech, Seminar }

public sealed class SpeechReservation
{
    public required int No { get; init; }
    public required int SessionId { get; init; }
    public required string Name { get; init; }
    public required string Topic { get; init; }
}

public sealed class SpeechRoomState
{
    public required byte Index { get; init; }
    public required string Title { get; init; }
    public bool IsOpen { get; set; } = true;
    public bool EventStopped { get; set; }     // 운영 시간이 아니면 true. 예약을 받지 않는다
    /// <summary>운영자가 /설정 으로 정한 매일 운영 시간(한국 시간 자정부터의 초). null 이면 하루 종일.</summary>
    public (int Start, int End)? Hours { get; set; }
    public int NextNo { get; set; } = 1;
    public List<SpeechReservation> Queue { get; } = new();
    public SpeechReservation? Current { get; set; }
    public byte State { get; set; }            // 0=대기 1=준비 2=발표중 3=종료
    public DateTimeOffset StateSince { get; set; } = DateTimeOffset.UtcNow;
    public ServerTuning PresentationRules { get; set; } = ServerTuning.Defaults;
    public DateTimeOffset LastTick { get; set; } = DateTimeOffset.UtcNow;
    public Dictionary<int, int> Votes { get; } = new();
    public List<(int Score, string Name)> Top3 { get; } = new();
    public readonly SemaphoreSlim Lock = new(1, 1);

    /// <summary>운영 종료까지 남은 초. 운영 시간이 아니면 0, 제한이 없으면 null. 시작이 끝보다 늦으면 자정을 넘긴다.</summary>
    public int? SecondsLeft(DateTimeOffset now)
    {
        if (Hours is not var (start, end)) return null;
        int t = (int)now.ToOffset(TimeSpan.FromHours(9)).TimeOfDay.TotalSeconds;
        if (start < end) return t >= start && t < end ? end - t : 0;
        return t >= start ? DaySeconds - t + end : Math.Max(0, end - t);
    }

    /// <summary>운영 시간을 정한다. 00:00-24:00 은 제한 없음. 잘못된 값이면 false.</summary>
    public bool TrySetHours(uint start, uint end)
    {
        if (start >= DaySeconds || end > DaySeconds || start == end) return false;
        Hours = start == 0 && end == DaySeconds ? null : ((int)start, (int)end);
        return true;
    }

    /// <summary>지금 예약하면 앞사람들과 본인의 발표를 마치는 데 필요한 시간.</summary>
    public int SecondsToFinish(int speechSeconds) => (Queue.Count + 1) * speechSeconds +
        State switch { 1 => PresentationRules.SpeechDurationSeconds, 2 => RemainingSeconds, _ => 0 };

    public const int DaySeconds = 24 * 60 * 60;

    public int VoteSum => Votes.Values.Sum();
    public int RemainingSeconds => Math.Max(0, PresentationRules.SpeechDurationSeconds - (int)(DateTimeOffset.UtcNow - StateSince).TotalSeconds);
}

public sealed class SeminarState
{
    public const int SeatCount = 20;
    public string Title { get; set; } = "4LEAF 세미나";
    public bool IsOpen { get; set; } = true;
    public ushort MaxUsers { get; set; } = SeatCount;
    public int Capacity(ServerTuning tuning) => Math.Min(MaxUsers, tuning.SeminarCapacity);
    public string Password { get; set; } = "";
    public int HostId { get; set; }
    public int HeroId { get; set; }
    public byte StageMode { get; set; }
    public bool AllMuted { get; set; }
    public Dictionary<int, byte> Seats { get; } = new();
    public HashSet<int> ChatBanned { get; } = new();
    public HashSet<int> MoveBanned { get; } = new();
    public readonly SemaphoreSlim Lock = new(1, 1);

    /// <summary>
    /// from 부터 비어 있는 자리 번호(클라 자리는 0~19, 0 은 주인공 자리). 빈 자리가 없으면 null.
    /// 주인공이 없으면 일반 참가자는 1~19 의 19명까지다.
    /// </summary>
    public byte? FindFreeSeat(byte from)
    {
        var used = Seats.Values.ToHashSet();
        for (int s = from; s < SeatCount; s++)
            if (!used.Contains((byte)s)) return (byte)s;
        return null;
    }

    /// <summary>이벤트 끝 보너스(op7 sub3)는 세미나 한 번에 한 번만 준다. 방이 비어 Reset 되면 풀린다.</summary>
    public bool BonusPaid { get; set; }
    /// <summary>아바타별 마지막 보너스 시각. Reset 해도 남겨 나갔다 들어와 다시 받는 것을 막는다.</summary>
    public Dictionary<long, DateTime> LastBonusAt { get; } = new();

    /// <summary>
    /// 이벤트 끝 보너스를 받을 아바타를 고르고 지급 기록을 남긴다(Lock 안에서 부른다).
    /// 세미나별 한 번만 지급하며 최소 인원과 아바타별 재지급 간격을 확인한다.
    /// </summary>
    public List<long> TakeBonusRecipients(IReadOnlyCollection<long> avatarIds, DateTime now, ServerTuning tuning)
    {
        if (BonusPaid || tuning.SeminarBonusGp == 0 || avatarIds.Count < tuning.SeminarBonusMinMembers) return [];
        BonusPaid = true;
        var cooldown = TimeSpan.FromMinutes(tuning.SeminarBonusCooldownMinutes);
        var due = avatarIds.Where(id => !LastBonusAt.TryGetValue(id, out var t) || now - t >= cooldown).ToList();
        foreach (var id in due) LastBonusAt[id] = now;
        return due;
    }

    public void Reset()
    {
        Title = "4LEAF 세미나";
        IsOpen = true;
        MaxUsers = SeatCount;
        Password = "";
        HostId = 0;
        HeroId = 0;
        StageMode = 0;
        AllMuted = false;
        BonusPaid = false; // LastBonusAt 은 남긴다
        Seats.Clear();
        ChatBanned.Clear();
        MoveBanned.Clear();
    }
}

public sealed class HallWorld
{
    public SpeechRoomState[] SpeechRooms { get; } =
    [
        new SpeechRoomState { Index = 0, Title = "제1 강연실" },
        new SpeechRoomState { Index = 1, Title = "제2 강연실" },
        new SpeechRoomState { Index = 2, Title = "제3 강연실" },
    ];
    public SeminarState Seminar { get; } = new();
}

public static partial class Program
{
    private static readonly byte[] CloseCh11 = [0x03, 0x00, 0x0B, 0x00];

    internal static HallKind GetHallKind(string agent)
        => agent.Equals("SpeechHall", StringComparison.OrdinalIgnoreCase) ? HallKind.Speech
         : agent.Equals("SeminarHall", StringComparison.OrdinalIgnoreCase) ? HallKind.Seminar
         : HallKind.None;

    private static uint HallCh10InitOp(HallKind kind) => kind == HallKind.Speech ? 0u : 1u;

    private static byte[] Op(uint op)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, op);
        return b;
    }

    private static PacketWriter Pw(uint op) => new(Cp949, op);

    // 같은 홀의 로비/방 구성원
    private static List<ClientSession> HallLobby(WorldState world, string agent)
        => world.GetRoomMembers(agent).Where(m => !m.InChatRoom).ToList();

    private static List<ClientSession> HallRoom(WorldState world, string agent, ushort roomIdx)
        => world.GetRoomMembers(agent).Where(m => m.InChatRoom && m.CurrentChatRoomId == roomIdx).ToList();

    private static async Task SendAllAsync(IEnumerable<ClientSession> targets, ushort ch, byte[] pkt, int exceptId = 0)
    {
        // 한 사람씩 기다리면 받지 않고 버티는 접속마다 5초씩 방 전체가 멈춘다
        await Task.WhenAll(targets.Where(m => m.SessionId != exceptId).Select(async m =>
        {
            try { await SendPacketAsync(m, ch, pkt); } catch { }
        }));
    }

    // 42B 사용자 엔트리: [u32 id][ID 17B = 계정 ID][NickName 21B = 아바타 이름]
    private static PacketWriter User42(PacketWriter w, ClientSession s)
    {
        var e = new byte[42];
        WriteUser42(e, s);
        return w.Bytes(e);
    }

    // 76B 아바타 정보: [계정 ID 16B][아바타 구조 앞 60B] — 방 안 이름표이자 자기 판별 키
    private static PacketWriter AvatarInfo76(PacketWriter w, ClientSession s)
    {
        var buf = new byte[76];
        WriteAvatarInfo76(buf, s);
        return w.Bytes(buf);
    }

    // ───────────────────────── 공통 진입점 ─────────────────────────

    /// <summary>Ch10 OpenAck 직후: 홀 Map 초기화 op 를 보내 클라가 Ch11 을 열게 한다.</summary>
    internal static Task HallOnCh10OpenAsync(ClientSession session)
    {
        session.InChatRoom = false;
        session.CurrentChatRoomId = 0;
        return SendPacketAsync(session, 10, Op(HallCh10InitOp(GetHallKind(session.CurrentAgent))));
    }

    /// <summary>Ch11 OpenAck 직후: 현재 모드(로비/방)의 초기 데이터를 보낸다.</summary>
    internal static async Task HallOnCh11OpenAsync(ClientSession session, WorldState world)
    {
        var kind = GetHallKind(session.CurrentAgent);
        if (kind == HallKind.Speech)
        {
            if (session.InChatRoom) await SpeechRoomInitAsync(session, world);
            else await SpeechLobbyInitAsync(session, world);
        }
        else if (kind == HallKind.Seminar)
        {
            if (session.InChatRoom) await SeminarRoomInitAsync(session, world);
            else await SeminarLobbyInitAsync(session, world);
        }
    }

    internal static async Task HandleHallPacketAsync(ClientSession session, ushort ch, byte[] payload, WorldState world)
    {
        if (ch != 11 || payload.Length < 4 || session.Avatar is null) return;
        uint op = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(0, 4));
        var kind = GetHallKind(session.CurrentAgent);
        Console.WriteLine($"    -> {kind}Hall Ch11 op={op} len={payload.Length} inRoom={session.InChatRoom} room={session.CurrentChatRoomId}");
        if (kind == HallKind.Speech)
        {
            if (session.InChatRoom) await SpeechRoomPacketAsync(session, op, payload, world);
            else await SpeechLobbyPacketAsync(session, op, payload, world);
        }
        else if (kind == HallKind.Seminar)
        {
            if (session.InChatRoom) await SeminarRoomPacketAsync(session, op, payload, world);
            else await SeminarLobbyPacketAsync(session, op, payload, world);
        }
    }

    /// <summary>Agent 변경/접속 종료 시 홀에서 빠진다.</summary>
    internal static async Task HallLeaveAsync(ClientSession session, string agent, WorldState world)
    {
        var kind = GetHallKind(agent);
        if (kind == HallKind.None || session.Avatar is null) return;
        if (!session.InChatRoom)
        {
            await SendAllAsync(HallLobby(world, agent), 11, Pw(4).U32(session.SessionId).ToArray(), session.SessionId);
            return;
        }
        if (kind == HallKind.Speech) await SpeechRoomLeaveAsync(session, agent, world);
        else await SeminarRoomLeaveAsync(session, agent, world);
    }

    /// <summary>로비 &lt;-&gt; 방 전환 (서버 주도).</summary>
    private static async Task HallSwitchAsync(ClientSession session, bool toRoom, ushort roomIdx)
    {
        session.InChatRoom = toRoom;
        session.CurrentChatRoomId = toRoom ? roomIdx : (ushort)0;
        await SendPacketAsync(session, 0, CloseCh11);
        await SendPacketAsync(session, 10, Op(HallCh10InitOp(GetHallKind(session.CurrentAgent))));
    }

    // ───────────────────────── 강연홀 로비 (SpeechMap) ─────────────────────────

    private static byte[] SpeechRoomRecords(WorldState world, string agent)
    {
        // op0: 반복 [u8 idx][u8 isOpen][u8 max][u8 cur][u8 tlen][title]
        var w = Pw(0);
        foreach (var r in world.Halls.SpeechRooms)
        {
            int cur = HallRoom(world, agent, r.Index).Count;
            w.U8(r.Index).Bool(r.IsOpen).U8(world.Tuning.SpeechCapacity).U8(cur).LenStr(r.Title, 60);
        }
        return w.ToArray();
    }

    private static byte[]? SpeechLabels(WorldState world)
    {
        // op6: N x 55B [u8 idx][3 x (i16 value, char name[16])] — 방별 상위 3명
        var w = Pw(6);
        int n = 0;
        foreach (var r in world.Halls.SpeechRooms)
        {
            if (r.Top3.Count == 0) continue;
            n++;
            w.U8(r.Index);
            for (int i = 0; i < 3; i++)
            {
                if (i < r.Top3.Count) w.I16(r.Top3[i].Score).Fixed(r.Top3[i].Name, 16);
                else w.I16(-1).Fixed("", 16);
            }
        }
        return n == 0 ? null : w.ToArray();
    }

    private static async Task SpeechLobbyInitAsync(ClientSession session, WorldState world)
    {
        string agent = session.CurrentAgent;
        await SendPacketAsync(session, 11, SpeechRoomRecords(world, agent));
        if (SpeechLabels(world) is { } labels) await SendPacketAsync(session, 11, labels);
        var lobby = HallLobby(world, agent);
        var list = Pw(2).U8(0);
        foreach (var m in lobby) User42(list, m);
        await SendPacketAsync(session, 11, list.ToArray());
        await SendAllAsync(lobby, 11, User42(Pw(3), session).ToArray(), session.SessionId);
    }

    private static Task SpeechLobbyCountAsync(WorldState world, string agent, SpeechRoomState r, int exceptId = 0)
    {
        // op1: [u8 idx][u8 flags=4][u8 cur]
        int cur = HallRoom(world, agent, r.Index).Count(m => m.SessionId != exceptId);
        return SendAllAsync(HallLobby(world, agent), 11, Pw(1).U8(r.Index).U8(4).U8(cur).ToArray(), exceptId);
    }

    private static async Task SpeechLobbyPacketAsync(ClientSession session, uint op, byte[] p, WorldState world)
    {
        string agent = session.CurrentAgent;
        if (op == 1 && p.Length > 4) // 로비 채팅 -> op5 [u32 id][text]
        {
            string text = ReadText(p, 4);
            if (await RefuseTextAsync(session, text, world)) return;
            await SendAllAsync(HallLobby(world, agent), 11, Pw(5).U32(session.SessionId).CStr(text).ToArray());
        }
        else if (op == 0 && p.Length >= 5) // 강연실 입장 [u8 idx]
        {
            byte idx = p[4];
            var rooms = world.Halls.SpeechRooms;
            uint err = idx >= rooms.Length ? 0u
                     : !rooms[idx].IsOpen ? 2u
                     : HallRoom(world, agent, idx).Count >= world.Tuning.SpeechCapacity ? 1u
                     : uint.MaxValue;
            if (err != uint.MaxValue)
            {
                await SendPacketAsync(session, 11, Pw(7).U32(err).ToArray());
                return;
            }
            await SendAllAsync(HallLobby(world, agent), 11, Pw(4).U32(session.SessionId).ToArray(), session.SessionId);
            await HallSwitchAsync(session, toRoom: true, idx);
            await SpeechLobbyCountAsync(world, agent, rooms[idx]);
        }
    }

    // ───────────────────────── 강연실 (SpeechRoom) ─────────────────────────

    private static SpeechRoomState? SpeechRoomOf(ClientSession s, WorldState world)
        => s.CurrentChatRoomId < world.Halls.SpeechRooms.Length ? world.Halls.SpeechRooms[s.CurrentChatRoomId] : null;

    private static byte[] SpeechReservationList(SpeechRoomState r)
    {
        // op11: [u16 count][N x 18B (i16 no, char name[16])]
        var w = Pw(11).U16(r.Queue.Count);
        foreach (var q in r.Queue) w.I16(q.No).Fixed(q.Name, 16);
        return w.ToArray();
    }

    private static byte[] SpeechTop3(SpeechRoomState r)
    {
        var w = Pw(14);
        for (int i = 0; i < 3; i++)
        {
            if (i < r.Top3.Count) w.I16(r.Top3[i].Score).Fixed(r.Top3[i].Name, 16);
            else w.I16(-1).Fixed("", 16);
        }
        return w.ToArray();
    }

    private static byte[] SpeechStatePacket(SpeechRoomState r, WorldState world, bool shortForm = false)
    {
        var w = Pw(10).U8(r.State);
        var cur = r.Current;
        if (r.State == 0 || cur is null) return Pw(10).U8(0).ToArray();
        if (r.State == 2 && shortForm)
            return w.U32(0).U16(cur.No).U16(r.RemainingSeconds).ToArray();
        if (r.State is 1 or 2)
        {
            int timeSec = r.State == 1 ? r.PresentationRules.SpeechDurationSeconds : r.RemainingSeconds;
            w.U32(0).U16(cur.No).U16(timeSec).U8(0).LenStr(cur.Topic, 63);
            if (world.Sessions.TryGetValue(cur.SessionId, out var sp)) AvatarInfo76(w, sp);
            else w.Bytes(new byte[76]);
            w.U8(0).U8(0); // dirFlag, pose
            return w.ToArray();
        }
        return Pw(10).U8(0).ToArray();
    }

    /// <summary>op0 방 정보: [u8 idx][u8 eventStopped][u8 max][u8 cur][u8 tlen][title]. 클라는 제목과 '이벤트 진행중/중단중' 안내를 다시 쓴다.</summary>
    private static byte[] SpeechRoomInfo(SpeechRoomState r, int members, WorldState world)
        => Pw(0).U8(r.Index).Bool(r.EventStopped).U8(world.Tuning.SpeechCapacity).U8(members).LenStr(r.Title, 60).ToArray();

    /// <summary>
    /// 운영 시간의 시작과 끝을 방에 반영한다. (r.Lock 보유 상태)
    /// 끝나면 기다리던 예약과 아직 시작하지 않은 발표를 취소하고, 진행 중인 발표는 마치게 둔다.
    /// </summary>
    private static async Task SpeechApplyHoursLockedAsync(SpeechRoomState r, string agent, WorldState world, DateTimeOffset now)
    {
        bool stopped = r.SecondsLeft(now) == 0;
        if (stopped == r.EventStopped) return;
        r.EventStopped = stopped;
        var members = HallRoom(world, agent, r.Index);
        await SendAllAsync(members, 11, SpeechRoomInfo(r, members.Count, world));
        if (!stopped) return;

        var cancelled = r.Queue.Select(q => q.SessionId).ToHashSet();
        r.Queue.Clear();
        if (r.State == 1 && r.Current is { } waiting)
        {
            cancelled.Add(waiting.SessionId);
            await SpeechAdvanceLockedAsync(r, agent, world); // 대기 상태와 빈 예약 목록을 알린다
        }
        else if (cancelled.Count > 0) await SendAllAsync(members, 11, SpeechReservationList(r));
        await SendAllAsync(members.Where(m => cancelled.Contains(m.SessionId)), 11, Pw(9).U8(2).ToArray());
    }

    private static async Task SpeechRoomInitAsync(ClientSession session, WorldState world)
    {
        var r = SpeechRoomOf(session, world);
        if (r is null) return;
        string agent = session.CurrentAgent;
        var members = HallRoom(world, agent, r.Index);

        await SendPacketAsync(session, 11, SpeechRoomInfo(r, members.Count, world));
        // op1 사용자 목록: [u8 flags][N x 42B]
        var list = Pw(1).U8(0);
        foreach (var m in members) User42(list, m);
        await SendPacketAsync(session, 11, list.ToArray());

        await r.Lock.WaitAsync();
        try
        {
            await SendPacketAsync(session, 11, SpeechStatePacket(r, world));
            await SendPacketAsync(session, 11, SpeechReservationList(r));
            await SendPacketAsync(session, 11, SpeechTop3(r));
            await SendPacketAsync(session, 11, Pw(13).I16(r.VoteSum).ToArray());
        }
        finally { r.Lock.Release(); }

        await SendAllAsync(members, 11, User42(Pw(2), session).ToArray(), session.SessionId);
    }

    private static async Task SpeechRoomLeaveAsync(ClientSession session, string agent, WorldState world)
    {
        var r = SpeechRoomOf(session, world);
        ushort idx = session.CurrentChatRoomId;
        if (r is null) return;
        var members = HallRoom(world, agent, idx).Where(m => m.SessionId != session.SessionId).ToList();
        await SendAllAsync(members, 11, Pw(3).U32(session.SessionId).ToArray());

        await r.Lock.WaitAsync();
        try
        {
            int removed = r.Queue.RemoveAll(q => q.SessionId == session.SessionId);
            if (removed > 0) await SendAllAsync(members, 11, SpeechReservationList(r));
            if (r.Current?.SessionId == session.SessionId && r.State is 1 or 2)
            {
                session.InChatRoom = false; // 결과 방송 대상에서 제외
                await SpeechFinishLockedAsync(r, agent, world, forfeit: true);
                session.InChatRoom = true;
            }
        }
        finally { r.Lock.Release(); }
        await SpeechLobbyCountAsync(world, agent, r, session.SessionId);
        session.InChatRoom = false;
    }

    private static async Task SpeechRoomPacketAsync(ClientSession session, uint op, byte[] p, WorldState world)
    {
        var r = SpeechRoomOf(session, world);
        if (r is null) return;
        string agent = session.CurrentAgent;
        var members = HallRoom(world, agent, r.Index);

        switch (op)
        {
            case 0 when p.Length >= 5: // 채팅 [1][text] / 이모티콘 [2][e][0] -> op4
            {
                byte type = p[4];
                var w = Pw(4).U32(session.SessionId).U8(type);
                if (type == 1)
                {
                    string text = ReadText(p, 5);
                    if (await RefuseTextAsync(session, text, world)) return;
                    w.CStr(text);
                }
                else if (type == 2 && p.Length >= 6) w.U8(p[5]);
                else return;
                await SendAllAsync(members, 11, w.ToArray());
                break;
            }
            case 1 when p.Length >= 20: // 귓속말 [name16][text]
            {
                string target = ReadCString(p, 4, 16);
                string text = ReadText(p, 20);
                var t = FindByIdIn(members, target);
                if (t is null)
                {
                    await SendPacketAsync(session, 11, Pw(5).U8(0).U32(0).CStr(target).ToArray());
                    break;
                }
                if (await RefuseTextAsync(session, text, world, secret: true) || await WhisperRefusedAsync(session, t, world)) break;
                await SendPacketAsync(t, 11, Pw(5).U8(2).U32(session.SessionId).CStr(text).ToArray());
                await SendPacketAsync(session, 11, Pw(5).U8(1).U32(t.SessionId).CStr(text).ToArray());
                break;
            }
            case 2 when p.Length >= 6: // 발표자 동작 [kind][val] -> op6 [id][kind][val]
            {
                if (r.Current?.SessionId != session.SessionId) break;
                await SendAllAsync(members, 11, Pw(6).U32(session.SessionId).U8(p[4]).U8(p[5]).ToArray());
                break;
            }
            case 3 when p.Length >= 5: // 발표 예약 [u8 len][topic]
            {
                int tlen = Math.Min(p[4], p.Length - 5);
                string topic = tlen > 0 ? TruncateCp949(ReadCString(p, 5, tlen), 62) : "";
                if (string.IsNullOrWhiteSpace(topic) || await RefuseTitleAsync(session, topic, world)) topic = "자유 주제";
                await r.Lock.WaitAsync();
                try
                {
                    if (r.Queue.Any(q => q.SessionId == session.SessionId) || r.Current?.SessionId == session.SessionId)
                    {
                        await SendPacketAsync(session, 11, Pw(8).U8(1).LenStr(topic, 63).ToArray());
                        break;
                    }
                    if (r.EventStopped)
                    {
                        await SendPacketAsync(session, 11, Pw(8).U8(0).LenStr(topic, 63).ToArray());
                        break;
                    }
                    if (r.SecondsLeft(DateTimeOffset.UtcNow) is { } left && r.SecondsToFinish(world.Tuning.SpeechDurationSeconds) > left)
                    {
                        await SendPacketAsync(session, 11, Pw(8).U8(2).LenStr(topic, 63).ToArray()); // 시간이 모자라 예약할 수 없다
                        break;
                    }
                    var resv = new SpeechReservation { No = r.NextNo++, SessionId = session.SessionId, Name = IdOf(session), Topic = topic };
                    r.Queue.Add(resv);
                    await SendPacketAsync(session, 11, Pw(8).U8(3).I16(resv.No).LenStr(topic, 63).ToArray());
                    await SendAllAsync(members, 11, SpeechReservationList(r));
                    if (r.State == 0) await SpeechAdvanceLockedAsync(r, agent, world);
                }
                finally { r.Lock.Release(); }
                break;
            }
            case 4: // 예약 취소 -> op9
            {
                await r.Lock.WaitAsync();
                try
                {
                    if (r.Current?.SessionId == session.SessionId && r.State == 2)
                    {
                        await SendPacketAsync(session, 11, Pw(9).U8(1).ToArray());
                        break;
                    }
                    int removed = r.Queue.RemoveAll(q => q.SessionId == session.SessionId);
                    if (r.Current?.SessionId == session.SessionId && r.State == 1)
                    {
                        removed++;
                        await SpeechAdvanceLockedAsync(r, agent, world);
                    }
                    await SendPacketAsync(session, 11, Pw(9).U8(removed > 0 ? 2 : 0).ToArray());
                    if (removed > 0) await SendAllAsync(members, 11, SpeechReservationList(r));
                }
                finally { r.Lock.Release(); }
                break;
            }
            case 5 when p.Length >= 5: // 발표 시작[0] / 끝[1]
            {
                await r.Lock.WaitAsync();
                try
                {
                    if (r.Current?.SessionId != session.SessionId) break;
                    if (p[4] == 0 && r.State == 1)
                    {
                        r.State = 2;
                        r.StateSince = DateTimeOffset.UtcNow;
                        r.LastTick = r.StateSince;
                        r.Votes.Clear();
                        await SendAllAsync(members, 11, SpeechStatePacket(r, world));
                        await SendAllAsync(members, 11, Pw(13).I16(0).ToArray());
                    }
                    else if (p[4] == 1 && r.State == 2)
                    {
                        await SpeechFinishLockedAsync(r, agent, world, forfeit: false);
                    }
                }
                finally { r.Lock.Release(); }
                break;
            }
            case 6 when p.Length >= 5: // 평점 [u8 score]
            {
                await r.Lock.WaitAsync();
                try
                {
                    if (r.State != 2 || r.Current?.SessionId == session.SessionId) break;
                    r.Votes[session.SessionId] = Math.Clamp((int)p[4], 0, 10);
                    await SendAllAsync(members, 11, Pw(13).I16(r.VoteSum).ToArray());
                }
                finally { r.Lock.Release(); }
                break;
            }
            case 7 or 9 when !IsOperator(session): // 강퇴와 운영 시간은 운영자만
                await SendPacketAsync(session, 11, Pw(17).U8(4).ToArray());
                break;
            case 7 when p.Length > 4: // /강퇴 [name16] -> op15
            {
                string name = ReadCString(p, 4, Math.Min(16, p.Length - 4));
                var t = FindByIdIn(members, name);
                if (t is null || t.SessionId == session.SessionId)
                {
                    await SendPacketAsync(session, 11, Pw(15).U8(0).Fixed(name, 16).ToArray());
                    break;
                }
                // 클라는 방 사용자 목록에서 이름을 찾으므로 퇴장(op3)보다 먼저 보낸다
                await SendAllAsync(members, 11, Pw(15).U8(1).U32(t.SessionId).ToArray(), t.SessionId);
                await SendAllAsync([t], 11, Pw(15).U8(2).U32(session.SessionId).ToArray());
                await SpeechRoomLeaveAsync(t, agent, world);
                try { await HallSwitchAsync(t, toRoom: false, 0); } catch { } // 막 끊긴 접속
                break;
            }
            case 9: // /설정 [u32 시작초][u32 끝초] 또는 조회(데이터 없음) -> op16
            {
                await r.Lock.WaitAsync();
                try
                {
                    var now = DateTimeOffset.UtcNow;
                    if (p.Length > 4)
                    {
                        bool ok = p.Length >= 12 && r.TrySetHours(BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4)),
                            BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(8)));
                        await SendPacketAsync(session, 11, Pw(16).U8(ok ? 1 : 0).ToArray());
                        if (ok) await SpeechApplyHoursLockedAsync(r, agent, world, now);
                        break;
                    }
                    var (start, end) = r.Hours ?? (0, SpeechRoomState.DaySeconds);
                    await SendPacketAsync(session, 11, Pw(16).U8(2).U32(start).U32(end).ToArray());
                    if (r.SecondsLeft(now) is > 0 and var left) // 종료까지 남은 시간
                        await SendPacketAsync(session, 11, Pw(16).U8(3).U32(start).U32(end).U32(left).ToArray());
                }
                finally { r.Lock.Release(); }
                break;
            }
            case 8:
                // 나가기: 나가기 버튼(+0x180, 4005F0E0) 또는 /ㅂ. 발표자가 자리를 비우면 30초마다 자동으로도 온다.
                // 방에서 빼고 서버 주도 전환(Close(11) -> Ch10 op0)으로 로비에 돌려보낸다(실클라 확인).
                await SpeechRoomLeaveAsync(session, agent, world);
                await HallSwitchAsync(session, toRoom: false, 0);
                break;
        }
    }

    /// <summary>다음 예약자를 준비 상태로 올리거나 대기 상태로 돌린다. (r.Lock 보유 상태)</summary>
    private static async Task SpeechAdvanceLockedAsync(SpeechRoomState r, string agent, WorldState world)
    {
        var members = HallRoom(world, agent, r.Index);
        r.Current = null;
        while (r.Queue.Count > 0)
        {
            var next = r.Queue[0];
            r.Queue.RemoveAt(0);
            if (members.Any(m => m.SessionId == next.SessionId))
            {
                r.Current = next;
                break;
            }
        }
        r.State = r.Current is null ? (byte)0 : (byte)1;
        r.PresentationRules = world.Tuning;
        r.StateSince = DateTimeOffset.UtcNow;
        r.Votes.Clear();
        await SendAllAsync(members, 11, SpeechStatePacket(r, world));
        await SendAllAsync(members, 11, SpeechReservationList(r));
    }

    /// <summary>발표 종료: 점수 집계, GP 지급, 상위 3명 갱신. (r.Lock 보유 상태)</summary>
    private static async Task SpeechFinishLockedAsync(SpeechRoomState r, string agent, WorldState world, bool forfeit)
    {
        var cur = r.Current;
        if (cur is null) return;
        var members = HallRoom(world, agent, r.Index);
        int score = r.VoteSum;
        int voters = r.Votes.Count;
        var rules = r.PresentationRules;
        bool pass = !forfeit && voters > 0 && score >= voters * rules.SpeechPassAverage;
        uint gp = pass ? (uint)Math.Min(2_000_000_000L, rules.SpeechBaseGp + (long)score * rules.SpeechGpPerPoint) : 0u;

        r.State = 3;
        r.StateSince = DateTimeOffset.UtcNow;
        var basePkt = Pw(10).U8(3).U32(0).U16(cur.No).I16(score).U8(pass ? 0 : 1).ToArray();
        foreach (var m in members)
        {
            if (m.SessionId == cur.SessionId && pass)
            {
                if (gp > 0 && world.Repo is not null && m.Avatar is not null)
                {
                    var (ok, newGp, newFp) = world.Repo.AdjustPoints(m.Avatar.Id, (int)gp, 0, $"Speech #{cur.No} score {score}");
                    if (ok) m.Avatar = m.Avatar with { Gp = newGp, Fp = newFp };
                }
                var withGp = new byte[basePkt.Length + 4];
                basePkt.CopyTo(withGp, 0);
                BinaryPrimitives.WriteUInt32LittleEndian(withGp.AsSpan(basePkt.Length), gp);
                try { await SendPacketAsync(m, 11, withGp); } catch { }
            }
            else
            {
                try { await SendPacketAsync(m, 11, basePkt); } catch { }
            }
        }

        if (pass)
        {
            r.Top3.Add((score, cur.Name));
            var top = r.Top3.OrderByDescending(t => t.Score).Take(3).ToList();
            r.Top3.Clear();
            r.Top3.AddRange(top);
            await SendAllAsync(members, 11, SpeechTop3(r));
            if (SpeechLabels(world) is { } labels) await SendAllAsync(HallLobby(world, agent), 11, labels);
        }
    }

    /// <summary>1초 주기: 발표 남은 시간 갱신, 시간 초과 처리.</summary>
    internal static async Task TickHallsAsync(WorldState world)
    {
        foreach (var r in world.Halls.SpeechRooms)
        {
            string agent = "SpeechHall";
            await r.Lock.WaitAsync();
            try
            {
                var now = DateTimeOffset.UtcNow;
                await SpeechApplyHoursLockedAsync(r, agent, world, now);
                double elapsed = (now - r.StateSince).TotalSeconds;
                if (r.State == 1 && elapsed >= r.PresentationRules.SpeechPrepareSeconds)
                {
                    await SpeechAdvanceLockedAsync(r, agent, world);
                }
                else if (r.State == 2)
                {
                    if (r.RemainingSeconds <= 0)
                        await SpeechFinishLockedAsync(r, agent, world, forfeit: false);
                    else if ((now - r.LastTick).TotalSeconds >= 10)
                    {
                        r.LastTick = now;
                        await SendAllAsync(HallRoom(world, agent, r.Index), 11, SpeechStatePacket(r, world, shortForm: true));
                    }
                }
                else if (r.State == 3 && elapsed >= r.PresentationRules.SpeechResultSeconds)
                {
                    await SpeechAdvanceLockedAsync(r, agent, world);
                }
            }
            finally { r.Lock.Release(); }
        }
    }

    // ───────────────────────── 세미나홀 대기실 (SeminarMap) ─────────────────────────

    private static byte[] SeminarLobbyRecord(WorldState world, string agent)
    {
        var sm = world.Halls.Seminar;
        int cur = HallRoom(world, agent, 0).Count;
        // op0: [u8 flags][u8 idx][u8 status][u8 sub][u16 max][u16 cur][u8 tlen][title]
        var (status, sub) = SeminarStatus(sm);
        return Pw(0).U8(0x03).U8(0).U8(status).U8(sub).U16(sm.Capacity(world.Tuning)).U16(cur).LenStr(sm.Title, 60).ToArray();
    }

    /// <summary>
    /// 대기실 아이콘(SeminarHall/Btn2 의 4칸: ON AIR / READY / PANEL ONLY / CLOSED). 클라 40063100:
    /// status 2 이면 sub 3 → CLOSED, 2 → READY, 1 → PANEL ONLY, 그 밖 → ON AIR.
    /// status 1 → READY(잠김), 그 밖의 status → 아이콘 없음. 열림은 (2,0) 이다(실클라 확인).
    /// </summary>
    private static (byte Status, byte Sub) SeminarStatus(SeminarState sm) => sm.IsOpen ? ((byte)2, (byte)0) : ((byte)2, (byte)3);

    private static Task SeminarLobbyCountAsync(WorldState world, string agent, int exceptId = 0)
    {
        int cur = HallRoom(world, agent, 0).Count(m => m.SessionId != exceptId);
        // op1: [u8 idx][u8 flags=8][u16 cur]
        return SendAllAsync(HallLobby(world, agent), 11, Pw(1).U8(0).U8(8).U16(cur).ToArray(), exceptId);
    }

    private static async Task SeminarLobbyInitAsync(ClientSession session, WorldState world)
    {
        string agent = session.CurrentAgent;
        await SendPacketAsync(session, 11, SeminarLobbyRecord(world, agent));
        var lobby = HallLobby(world, agent);
        var list = Pw(2).U8(0);
        foreach (var m in lobby) User42(list, m);
        await SendPacketAsync(session, 11, list.ToArray());
        await SendAllAsync(lobby, 11, User42(Pw(3), session).ToArray(), session.SessionId);
    }

    private static async Task SeminarLobbyPacketAsync(ClientSession session, uint op, byte[] p, WorldState world)
    {
        string agent = session.CurrentAgent;
        var sm = world.Halls.Seminar;
        if (op == 1 && p.Length > 4) // 대기실 채팅 -> op6 [id][text]
        {
            string text = ReadText(p, 4);
            if (await RefuseTextAsync(session, text, world)) return;
            await SendAllAsync(HallLobby(world, agent), 11, Pw(6).U32(session.SessionId).CStr(text).ToArray());
            return;
        }
        if (op != 0 || p.Length < 5) return;

        // 입장 [u8 0]{char pw[16]}
        string pw = p.Length >= 21 ? ReadCString(p, 5, 16) : "";
        await sm.Lock.WaitAsync();
        try
        {
            int cur = HallRoom(world, agent, 0).Count;
            uint err = !sm.IsOpen ? 3u
                     : cur >= sm.Capacity(world.Tuning) || sm.Seats.Count >= SeminarState.SeatCount ? 2u
                     : sm.Password.Length > 0 && p.Length < 21 ? 4u
                     : sm.Password.Length > 0 && pw != sm.Password ? 5u
                     : uint.MaxValue;
            if (err != uint.MaxValue)
            {
                await SendPacketAsync(session, 11, Pw(7).U32(err).ToArray());
                return;
            }
            bool becomesHost = sm.HostId == 0 || !world.Sessions.ContainsKey(sm.HostId);
            // 자리 0 은 주인공 몫이라 정원 검사를 통과해도 일반 자리가 없을 수 있다 → 만원(2)으로 거절
            if (sm.FindFreeSeat(becomesHost ? (byte)1 : (byte)2) is not byte seat)
            {
                await SendPacketAsync(session, 11, Pw(7).U32(2).ToArray());
                return;
            }
            if (becomesHost) sm.HostId = session.SessionId;
            sm.Seats[session.SessionId] = seat;
        }
        finally { sm.Lock.Release(); }

        await SendAllAsync(HallLobby(world, agent), 11, Pw(4).U32(session.SessionId).ToArray(), session.SessionId);
        await HallSwitchAsync(session, toRoom: true, 0);
        await SeminarLobbyCountAsync(world, agent);
    }

    // ───────────────────────── 세미나장 (SeminarRoom) ─────────────────────────

    // 83B 참가자 엔트리: [u32 id][76B info][u8 dirFlag][u8 seat 0..19][u8 pose]
    private static PacketWriter SeminarEntry(PacketWriter w, ClientSession s, SeminarState sm)
    {
        w.U32(s.SessionId);
        AvatarInfo76(w, s);
        byte seat = sm.Seats.TryGetValue(s.SessionId, out var st) ? st : (byte)2;
        return w.U8(0).U8(seat).U8(0);
    }

    private static async Task SeminarRoomInitAsync(ClientSession session, WorldState world)
    {
        string agent = session.CurrentAgent;
        var sm = world.Halls.Seminar;
        var members = HallRoom(world, agent, 0);
        await sm.Lock.WaitAsync();
        try
        {
            // op0: [u8 idx][u32 ?][u16 ?][u8 tlen][title][u8 Zlo][u8 stageMode]
            await SendPacketAsync(session, 11, Pw(0).U8(0).U32(sm.HostId).U16(sm.Capacity(world.Tuning)).LenStr(sm.Title, 60).U8(0).U8(sm.StageMode).ToArray());
            var list = Pw(1).U8(0);
            foreach (var m in members) SeminarEntry(list, m, sm);
            await SendPacketAsync(session, 11, list.ToArray());
            if (world.Sessions.TryGetValue(sm.HostId, out var host) && host.Avatar is not null)
                await SendPacketAsync(session, 11, Pw(7).U8(5).U32(sm.HostId).ToArray());
            await SendAllAsync(members, 11, SeminarEntry(Pw(2), session, sm).ToArray(), session.SessionId);
        }
        finally { sm.Lock.Release(); }
    }

    private static async Task SeminarRoomLeaveAsync(ClientSession session, string agent, WorldState world)
    {
        var sm = world.Halls.Seminar;
        var members = HallRoom(world, agent, 0).Where(m => m.SessionId != session.SessionId).ToList();
        await SendAllAsync(members, 11, Pw(3).U32(session.SessionId).ToArray());
        await sm.Lock.WaitAsync();
        try
        {
            sm.Seats.Remove(session.SessionId);
            sm.ChatBanned.Remove(session.SessionId);
            sm.MoveBanned.Remove(session.SessionId);
            if (sm.HeroId == session.SessionId) sm.HeroId = 0;
            if (members.Count == 0)
            {
                sm.Reset();
            }
            else if (sm.HostId == session.SessionId)
            {
                sm.HostId = members[0].SessionId;
                await SendAllAsync(members, 11, Pw(7).U8(5).U32(sm.HostId).ToArray());
            }
        }
        finally { sm.Lock.Release(); }
        await SeminarLobbyCountAsync(world, agent, session.SessionId);
        session.InChatRoom = false;
    }

    private static async Task SeminarToLobbyAsync(ClientSession s, WorldState world)
    {
        string agent = s.CurrentAgent;
        await SeminarRoomLeaveAsync(s, agent, world);
        await HallSwitchAsync(s, toRoom: false, 0);
    }

    private static async Task SeminarRoomPacketAsync(ClientSession session, uint op, byte[] p, WorldState world)
    {
        string agent = session.CurrentAgent;
        var sm = world.Halls.Seminar;
        var members = HallRoom(world, agent, 0);
        bool isHost = sm.HostId == session.SessionId;
        ClientSession? FindByName(int off)
        {
            string name = ReadCString(p, off, 16);
            return FindByIdIn(members, name);
        }

        switch (op)
        {
            case 0 when p.Length >= 5: // 채팅/이모티콘 -> op4
            {
                if (p[4] == 1 && await PersonalCommandAsync(session, ReadText(p, 5), world)) break;
                if (!isHost && (sm.AllMuted || sm.ChatBanned.Contains(session.SessionId)))
                {
                    await SendPacketAsync(session, 11, Pw(11).U32(7).ToArray());
                    break;
                }
                byte type = p[4];
                var w = Pw(4).U32(session.SessionId).U8(type);
                if (type == 1)
                {
                    string text = ReadText(p, 5);
                    if (await RefuseTextAsync(session, text, world)) return;
                    w.CStr(text);
                }
                else if (type == 2 && p.Length >= 6) w.U8(p[5]);
                else break;
                await SendAllAsync(members, 11, w.ToArray());
                break;
            }
            case 1 when p.Length >= 21: // 귓속말/정보 요청 중계 [name16][sub][...]
            {
                var t = FindByName(4);
                if (t is null)
                {
                    await SendPacketAsync(session, 11, Pw(5).U8(0).CStr(ReadCString(p, 4, 16)).ToArray());
                    break;
                }
                if (p[20] == 1 && (await RefuseTextAsync(session, ReadText(p, 21), world, secret: true) || await WhisperRefusedAsync(session, t, world))) break;
                // 1 = 귓속말, 3 = 정보 요청, 4 = 정보 응답 [GP][FP][이름 19B]
                byte[] rest = p[20] == 1 ? new PacketWriter(Cp949).CStr(ReadText(p, 21)).ToArray()
                    : p[20] == 4 && p.Length >= 21 + 27 ? [.. p.AsSpan(21, 26), 0]
                    : [];
                if (p[20] is not (1 or 3 or 4) || p[20] == 4 && rest.Length == 0) break;
                await SendPacketAsync(t, 11, Pw(5).U8(2).U32(session.SessionId).U8(p[20]).Bytes(rest).ToArray());
                if (p[20] == 1)
                    await SendPacketAsync(session, 11, Pw(5).U8(1).U32(t.SessionId).U8(1).Bytes(rest).ToArray());
                break;
            }
            case 2 when p.Length >= 6: // 아바타 동작 -> op6 [id][kind][val]
                if (p[4] == 1 && !isHost && sm.MoveBanned.Contains(session.SessionId))
                {
                    await SendPacketAsync(session, 11, Pw(11).U32(5).ToArray());
                    break;
                }
                await SendAllAsync(members, 11, Pw(6).U32(session.SessionId).U8(p[4]).U8(p[5]).ToArray());
                break;
            case 3 when p.Length >= 5: // 방 설정 (방장)
            {
                if (!isHost) { await SendPacketAsync(session, 11, Pw(11).U32(4).ToArray()); break; }
                byte kind = p[4];
                byte[]? bc = null;
                if (kind == 3 && await RefuseTitleAsync(session, ReadText(p, 5, SeminarTitleBytes), world)) break;
                await sm.Lock.WaitAsync();
                try
                {
                    switch (kind)
                    {
                        case 0: sm.IsOpen = true; bc = Pw(7).U8(0).ToArray(); break;
                        case 1: sm.IsOpen = false; bc = Pw(7).U8(1).ToArray(); break;
                        case 2 when p.Length >= 7:
                            sm.MaxUsers = (ushort)Math.Clamp((int)BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(5, 2)), 2, world.Tuning.SeminarCapacity);
                            bc = Pw(7).U8(2).U16(sm.MaxUsers).ToArray();
                            break;
                        case 3:
                            string title = ReadText(p, 5, SeminarTitleBytes);
                            if (!string.IsNullOrWhiteSpace(title)) sm.Title = title;
                            bc = Pw(7).U8(3).CStr(sm.Title).ToArray();
                            break;
                        case 4:
                            string pw = p.Length > 5 ? ReadCString(p, 5, 16) : "";
                            byte mode = pw.Length == 0 ? (byte)0 : sm.Password.Length == 0 ? (byte)2 : (byte)1;
                            sm.Password = pw;
                            bc = Pw(7).U8(4).U8(mode).ToArray();
                            break;
                        case 5 when p.Length >= 21:
                            var t = FindByName(5);
                            if (t is not null) { sm.HostId = t.SessionId; bc = Pw(7).U8(5).U32(t.SessionId).ToArray(); }
                            break;
                    }
                }
                finally { sm.Lock.Release(); }
                if (bc is not null) await SendAllAsync(members, 11, bc);
                if (kind <= 3)
                {
                    // 대기실 표시 갱신 (status/max/title)
                    await SendAllAsync(HallLobby(world, agent), 11, SeminarLobbyRecord(world, agent));
                }
                break;
            }
            case 4 when p.Length >= 22: // 발언/이동 금지·허용 [u8 what][u8 2금지/3허용][name16]
            {
                if (!isHost) { await SendPacketAsync(session, 11, Pw(11).U32(4).ToArray()); break; }
                byte what = p[4];
                bool ban = p[5] == 2;
                var t = FindByName(6);
                if (t is null) { await SendPacketAsync(session, 11, Pw(8).U8(0).U8(what).CStr(ReadCString(p, 6, 16)).ToArray()); break; }
                var set = what == 0 ? sm.ChatBanned : sm.MoveBanned;
                if (ban) set.Add(t.SessionId); else set.Remove(t.SessionId);
                await SendPacketAsync(t, 11, Pw(8).U8(ban ? 1 : 2).U8(what).U32(session.SessionId).ToArray());
                await SendPacketAsync(session, 11, Pw(8).U8(ban ? 3 : 4).U8(what).U32(t.SessionId).ToArray());
                break;
            }
            case 5 when p.Length >= 20: // 강퇴 [name16]
            {
                if (!isHost) { await SendPacketAsync(session, 11, Pw(11).U32(4).ToArray()); break; }
                var t = FindByName(4);
                if (t is null || t.SessionId == session.SessionId) { await SendPacketAsync(session, 11, Pw(9).U8(0).CStr(ReadCString(p, 4, 16)).ToArray()); break; }
                await SendAllAsync(members, 11, Pw(9).U8(1).U32(t.SessionId).ToArray(), t.SessionId);
                await SendPacketAsync(t, 11, Pw(9).U8(2).U32(session.SessionId).ToArray());
                await SeminarToLobbyAsync(t, world);
                break;
            }
            case 6: // 나가기: 나가기 버튼(+0x308, 4006DA10) 또는 /ㅂ -> 대기실로
                await SeminarToLobbyAsync(session, world);
                break;
            case 7 when p.Length >= 5: // 진행 명령 (방장)
            {
                if (!isHost) { await SendPacketAsync(session, 11, Pw(11).U32(4).ToArray()); break; }
                switch (p[4])
                {
                    case 0 when p.Length >= 21: // 주인공 지정 -> op10 [0][name] + op12 좌석 이동
                    {
                        var t = FindByName(5);
                        if (t is null) break;
                        await sm.Lock.WaitAsync();
                        try
                        {
                            if (sm.HeroId != 0 && sm.HeroId != t.SessionId && sm.Seats.ContainsKey(sm.HeroId))
                            {
                                // 예전 주인공은 새 주인공이 비우는 자리(또는 빈 일반 자리)로 옮긴다. 자리 0~19 밖으로는 보내지 않는다
                                byte free = sm.Seats.TryGetValue(t.SessionId, out var vacated) && vacated != 0
                                    ? vacated
                                    : sm.FindFreeSeat(2) ?? 1;
                                sm.Seats[sm.HeroId] = free;
                                if (world.Sessions.TryGetValue(sm.HeroId, out var old))
                                    await SendAllAsync(members, 11, SeminarEntry(Pw(12), old, sm).ToArray());
                            }
                            sm.HeroId = t.SessionId;
                            sm.Seats[t.SessionId] = 0;
                            await SendAllAsync(members, 11, Pw(10).U8(0).CStr(IdOf(t)).ToArray());
                            await SendAllAsync(members, 11, SeminarEntry(Pw(12), t, sm).ToArray());
                        }
                        finally { sm.Lock.Release(); }
                        break;
                    }
                    case 1 when p.Length >= 6: // 무대 조명/모드
                        sm.StageMode = (byte)Math.Min(2, (int)p[5]);
                        await SendAllAsync(members, 11, Pw(10).U8(1).U8(sm.StageMode).ToArray());
                        break;
                    case 2 when p.Length >= 6: // 전체 발언 금지(1)/허용(0)
                        sm.AllMuted = p[5] != 0;
                        await SendAllAsync(members, 11, Pw(10).U8(2).U8(sm.AllMuted ? 1 : 0).ToArray());
                        break;
                    case 3: // 이벤트 끝: 참가자 보너스 GP
                    {
                        var rules = world.Tuning;
                        uint bonus = (uint)rules.SeminarBonusGp;
                        List<long> due;
                        await sm.Lock.WaitAsync();
                        try
                        {
                            var ids = members.Where(m => m.Avatar is not null).Select(m => m.Avatar!.Id).Distinct().ToList();
                            due = sm.TakeBonusRecipients(ids, DateTime.UtcNow, rules);
                        }
                        finally { sm.Lock.Release(); }
                        if (due.Count == 0)
                        {
                            Console.WriteLine($"    -> Seminar bonus refused (paid={sm.BonusPaid}, members={members.Count})");
                            break;
                        }
                        foreach (var m in members.Where(m => m.Avatar is not null && due.Contains(m.Avatar.Id)))
                        {
                            if (world.Repo is not null)
                            {
                                var (ok, newGp, newFp) = world.Repo.AdjustPoints(m.Avatar!.Id, (int)bonus, 0, "Seminar event bonus");
                                if (ok) m.Avatar = m.Avatar! with { Gp = newGp, Fp = newFp };
                            }
                            try { await SendPacketAsync(m, 11, Pw(10).U8(3).U32(bonus).ToArray()); } catch { }
                        }
                        break;
                    }
                    case 6: // 끝: 모두 대기실로
                        foreach (var m in members.Where(m => m.SessionId != session.SessionId))
                            await SeminarToLobbyAsync(m, world);
                        await SeminarToLobbyAsync(session, world);
                        break;
                }
                break;
            }
        }
    }
}
