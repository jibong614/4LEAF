using System.Buffers.Binary;

namespace FourLeafServer;

/// <summary>
/// Region 계열 화면(WorldMap / MainStreet / EventHall / Office / ChatRegion·ChatRegion2·KnightsRegion / D1Region).
/// 4Leaf.dll 정적 분석 결과(CLIENT_ANALYSIS.md 의 Region 절)에 맞춘 Ch10 프로토콜.
/// 공통: 클라는 Ch10 OpenAck 뒤 아무것도 보내지 않으므로 서버가 초기 상태를 먼저 보낸다. 채팅 C→S 는 모두 op0 [text\0].
/// </summary>
public enum RegionKind { None, WorldMap, MainStreet, EventHall, Office, ChatRegion, D1Region }

/// <summary>화면별 S→C op 번호. -1 = 해당 기능 없음.</summary>
internal sealed record RegionOps(int List, int Enter, int Leave, int Chat, int Mute, int Unmute, int CurChannel, int ChannelCounts, int ChannelError);

public static partial class Program
{
    private static readonly RegionOps MainStreetOps = new(List: 2, Enter: 3, Leave: 4, Chat: 5, Mute: 6, Unmute: 7, CurChannel: 8, ChannelCounts: 9, ChannelError: 10);
    private static readonly RegionOps EventHallOps = new(List: 2, Enter: 3, Leave: 4, Chat: 5, Mute: -1, Unmute: -1, CurChannel: -1, ChannelCounts: -1, ChannelError: -1);
    private static readonly RegionOps OfficeOps = new(List: 0, Enter: 1, Leave: 2, Chat: 3, Mute: 4, Unmute: 5, CurChannel: 6, ChannelCounts: 7, ChannelError: 10);
    private static readonly RegionOps ChatRegionOps = new(List: 3, Enter: 4, Leave: 5, Chat: 6, Mute: 7, Unmute: 8, CurChannel: -1, ChannelCounts: -1, ChannelError: -1);

    /// <summary>WorldMap 라벨 순서: 0=ChatRegion(북) 1=ChatRegion2(남) 2=MainStreet 3=KnightsRegion 4=D1Region 5=m4Leaf(웹)</summary>
    private static readonly string[] WorldMapLabels = ["ChatRegion", "ChatRegion2", "MainStreet", "KnightsRegion", "D1Region", "m4Leaf"];

    /// <summary>채팅 지역의 마을 버튼 순서 (클라 40031170).</summary>
    private static readonly Dictionary<string, string[]> ChatRegionTowns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ChatRegion"] = ["CT_Snow01", "CT_Snow02", "CT_Snow03", "CT_Snow04", "CT_Snow05", "CT_Plain01", "CT_Plain02", "CT_Plain03"],
        ["ChatRegion2"] = ["CT_Sea01", "CT_Sea02", "CT_Sea03", "CT_Sea04", "CT_Sea05", "CT_Plain04", "CT_Plain05", "CT_Plain06"],
        ["KnightsRegion"] = ["KT_Plain01", "KT_Snow01", "KT_Sea01", "KT_Plain02", "KT_Sea02", "KT_Sea03"],
    };

    /// <summary>D1Region 의 7그룹 x 4방 (D1_{이름}_{1..4}).</summary>
    internal static readonly string[] D1Groups = ["Ispin", "Nayatrei", "Cloe", "Mila", "Anais", "Tichiel", "Benya"];

    /// <summary>MainStreet 건물 이름(정확히 이 문자열) → 인원을 셀 Agent 목록. 4개 미용실은 모두 HairShop 으로 가므로 첫 이름에만 인원을 싣는다.</summary>
    private static readonly (string Name, string[] Agents)[] MainStreetBuildings =
    [
        ("댄디캣 클래식", ["DressShop"]),
        ("실키필", ["HairShop"]),
        ("스위트 얌", []),
        ("프레쉬 센트", ["EventHall", "SpeechHall", "SeminarHall"]),
        ("네냐플마법학원", ["Office"]),
        ("나이츠러스터", []),
        ("쁘띠아미", []),
        ("매직카덴", ["CardShop"]),
        ("댄디캣 모던", ["DressShop2"]),
        ("캐즈팝", ["AccessoryShop"]),
    ];

    internal static RegionKind GetRegionKind(string agent) => agent switch
    {
        _ when agent.Equals("WorldMap", StringComparison.OrdinalIgnoreCase) => RegionKind.WorldMap,
        _ when agent.Equals("MainStreet", StringComparison.OrdinalIgnoreCase) => RegionKind.MainStreet,
        _ when agent.Equals("EventHall", StringComparison.OrdinalIgnoreCase) => RegionKind.EventHall,
        _ when agent.Equals("Office", StringComparison.OrdinalIgnoreCase) => RegionKind.Office,
        _ when ChatRegionTowns.ContainsKey(agent) => RegionKind.ChatRegion,
        _ when agent.Equals("D1Region", StringComparison.OrdinalIgnoreCase) => RegionKind.D1Region,
        _ => RegionKind.None,
    };

    private static RegionOps? OpsOf(RegionKind k) => k switch
    {
        RegionKind.MainStreet => MainStreetOps,
        RegionKind.EventHall => EventHallOps,
        RegionKind.Office => OfficeOps,
        RegionKind.ChatRegion or RegionKind.D1Region => ChatRegionOps,
        _ => null,
    };

    private static int CountAgents(WorldState world, IEnumerable<string> agents)
    {
        var set = agents.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return world.Sessions.Values.Count(s => s.Avatar is not null && set.Contains(s.CurrentAgent));
    }

    /// <summary>운영자 판정: 로그인 때 정해진 플래그(FOURLEAF_OPERATORS). 클라도 로그인 플래그 bit1 이 있어야 운영 명령을 보낸다.</summary>
    private static bool IsOperator(ClientSession s) => s.IsOperator;

    // ───────────────────────── WorldMap ─────────────────────────

    private static int WorldMapIndexOf(string a)
    {
        if (a.Equals("ChatRegion", StringComparison.OrdinalIgnoreCase) || ChatRegionTowns["ChatRegion"].Contains(a, StringComparer.OrdinalIgnoreCase)) return 0;
        if (a.Equals("ChatRegion2", StringComparison.OrdinalIgnoreCase) || ChatRegionTowns["ChatRegion2"].Contains(a, StringComparer.OrdinalIgnoreCase)) return 1;
        if (a.Equals("KnightsRegion", StringComparison.OrdinalIgnoreCase) || a.StartsWith("KT_", StringComparison.OrdinalIgnoreCase)) return 3;
        if (a.Equals("D1Region", StringComparison.OrdinalIgnoreCase) || IsDiceTownAgent(a)) return 4;
        if (IsPlazaAgent(a) || IsShopAgent(a) || GetHallKind(a) != HallKind.None) return 2;
        return -1;
    }

    internal static ushort[] GetWorldMapRegionCounts(WorldState world)
    {
        var counts = new ushort[WorldMapLabels.Length];
        foreach (var s in world.Sessions.Values)
        {
            if (s.Avatar is null || string.IsNullOrEmpty(s.CurrentAgent)) continue;
            int idx = WorldMapIndexOf(s.CurrentAgent);
            if (idx >= 0) counts[idx]++;
        }
        return counts;
    }

    /// <summary>op0: N x 36B [char name[34]][u16 count]</summary>
    private static byte[] NameCountRecords(uint op, IEnumerable<(string Name, int Count)> rows)
    {
        var w = Pw(op);
        foreach (var (name, count) in rows) w.Fixed(name, 34).U16(Math.Min(count, ushort.MaxValue));
        return w.ToArray();
    }

    /// <summary>op1/op2: N x 4B [u16 idx(무시)][u16 count]</summary>
    private static byte[] CountRecords(uint op, IReadOnlyList<int> counts)
    {
        var w = Pw(op);
        for (int i = 0; i < counts.Count; i++) w.U16(i).U16(Math.Min(counts[i], ushort.MaxValue));
        return w.ToArray();
    }

    private static Task SendWorldMapInitAsync(ClientSession session, WorldState world)
    {
        var counts = GetWorldMapRegionCounts(world);
        return SendPacketAsync(session, 10, NameCountRecords(0, WorldMapLabels.Select((n, i) => (n, (int)counts[i]))));
    }

    // 4Leaf.dll 4002E776은 제목 뒤 한 바이트만 건너뛴다. 4002E7B2는
    // 자동 줄바꿈을 제외한 본문 토큰마다 20px을 더한다. 빈 줄도 공백으로 유지한다.
    private static string FormatWorldMapNotice(string notice)
    {
        var lines = notice.Replace("\n\r", "\n").ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        const int lineBytes = 24; // 약 144px. 좌우 여백을 남겨 클라이언트 자동 줄바꿈을 줄인다.
        string title = string.IsNullOrWhiteSpace(lines[0]) ? "4LEAF" : lines[0].Trim();
        var output = new List<string> { TruncateCp949(title, lineBytes) };
        var body = lines.Skip(1);
        if (title.Length > output[0].Length)
            body = body.Prepend(title[output[0].Length..].TrimStart());
        foreach (string line in body)
        {
            string rest = line.TrimEnd();
            if (rest.Length == 0) output.Add(" ");
            while (rest.Length > 0)
            {
                string part = TruncateCp949(rest, lineBytes);
                int space = part.LastIndexOf(' ');
                if (part.Length < rest.Length && rest[part.Length] != ' ' && space > 0)
                    part = part[..space];
                output.Add(part);
                rest = rest[part.Length..].TrimStart();
            }
        }
        // 본문 시작 위치와 테두리 여백을 확보한다. 빈 문자열은 클라의 줄 수 계산에서 빠진다.
        if (output.Count > 1) output.Add(" ");
        output.Add(" ");
        return string.Join('\n', output);
    }

    /// <summary>월드맵 공지 요청에 같은 채널로 제목과 본문을 보낸다.</summary>
    private static Task SendWorldMapNoticeAsync(ClientSession session, ReadOnlySpan<byte> reqPtr, WorldState world, ushort channel = 1)
    {
        var w = new PacketWriter(Cp949).Bytes(reqPtr).U32(0).CStr(FormatWorldMapNotice(world.MapNotice));
        return SendPacketAsync(session, channel, w.ToArray());
    }

    private static string FormatDiceRegionNotice(string notice)
    {
        // 로비 Notice 패널에는 텍스트 줄 두 칸이 있다. 구분자는 한 번만 보낸다.
        var (first, second) = ServerConfig.DiceNoticeLines(notice);
        const int maxTextBytes = 255;
        first = TruncateCp949(first, maxTextBytes);
        return second.Length == 0 ? first : first + @"\n" + TruncateCp949(second, maxTextBytes);
    }

    // ───────────────────────── 공통 진입/퇴장 ─────────────────────────

    /// <summary>Ch10 OpenAck 직후 지역 화면 초기화.</summary>
    internal static async Task RegionOnCh10OpenAsync(ClientSession session, WorldState world)
    {
        var kind = GetRegionKind(session.CurrentAgent);
        if (kind == RegionKind.WorldMap) { await SendWorldMapInitAsync(session, world); return; }
        var ops = OpsOf(kind);
        if (ops is null || session.Avatar is null) return;
        string agent = session.CurrentAgent;

        switch (kind)
        {
            case RegionKind.MainStreet:
                await SendPacketAsync(session, 10, NameCountRecords(0, MainStreetBuildings.Select(b => (b.Name, CountAgents(world, b.Agents)))));
                session.ChannelReady = true;
                await SendPacketAsync(session, 10, ChannelCounts(world, agent));
                await SendPacketAsync(session, 10, Pw(8).U8(session.LocalChannel).ToArray());
                break;
            case RegionKind.EventHall:
                await SendPacketAsync(session, 10, Op(0)); // Speech/Seminar 버튼 활성화
                break;
            case RegionKind.Office:
                break; // 목록(op0) 뒤에 채널 정보
            case RegionKind.ChatRegion:
                var towns = ChatRegionTowns[agent];
                await SendPacketAsync(session, 10, NameCountRecords(1, towns.Select(t => (t, CountAgents(world, [t])))));
                break;
            case RegionKind.D1Region:
                await SendPacketAsync(session, 10, NameCountRecords(1, D1RoomAgents().Select(t => (t, CountAgents(world, [t])))));
                // 주사위 공지 바는 실제 개행 대신 두 문자 '\'와 'n'으로 줄을 구분한다.
                await SendPacketAsync(session, 10, Pw(0).U32(0).CStr(FormatDiceRegionNotice(world.DiceNotice)).ToArray());
                break;
        }

        if (kind == RegionKind.Office) session.ChannelReady = true;
        var members = HasChannels(agent) ? ChannelMembers(world, session) : world.GetRoomMembers(agent);
        var list = Pw((uint)ops.List).U8(1);
        foreach (var m in members) User42(list, m);
        await SendPacketAsync(session, 10, list.ToArray());

        if (kind == RegionKind.Office)
        {
            await SendPacketAsync(session, 10, ChannelCounts(world, agent));
            await SendPacketAsync(session, 10, Pw(6).U8(session.LocalChannel).ToArray());
        }

        await SendAllAsync(members, 10, User42(Pw((uint)ops.Enter), session).ToArray(), session.SessionId);
        if (HasChannels(agent)) await UpdateCountsAsync(world, agent, session.SessionId);

        // 환영 문구는 보내지 않는다: 채팅 op 는 화자를 sid 로 찾으므로 본인이 말한 것처럼 찍힌다(실클라 확인).
    }

    internal static async Task RegionLeaveAsync(ClientSession session, string agent, WorldState world)
    {
        var ops = OpsOf(GetRegionKind(agent));
        if (ops is null) return;
        var others = world.GetRoomMembers(agent).Where(m => m.SessionId != session.SessionId);
        await SendAllAsync(others, 10, Pw((uint)ops.Leave).U32(session.SessionId).ToArray());
    }

    internal static async Task HandleRegionPacketAsync(ClientSession session, byte[] p, WorldState world)
    {
        if (p.Length < 4 || session.Avatar is null) return;
        var kind = GetRegionKind(session.CurrentAgent);
        var ops = OpsOf(kind);
        if (ops is null) return;
        string agent = session.CurrentAgent;
        uint op = BinaryPrimitives.ReadUInt32LittleEndian(p);
        var members = HasChannels(agent) ? ChannelMembers(world, session) : world.GetRoomMembers(agent);

        // 관리자 명령 번호: MainStreet/Office 1=중지 2=허용, ChatRegion/D1Region 2=중지 3=허용, D1Region 1=공지
        bool chatRegion = kind is RegionKind.ChatRegion or RegionKind.D1Region;
        uint muteOp = chatRegion ? 2u : 1u, unmuteOp = chatRegion ? 3u : 2u;

        if (op == 0 && p.Length > 4)
        {
            string text = ReadText(p, 4);
            if (text.Length == 0) return;
            if (kind == RegionKind.D1Region && await TryD1CommandAsync(session, text, (uint)ops.Chat, world)) return;
            if (await RefuseTextAsync(session, text, world)) return;
            await SendAllAsync(members, 10, Pw((uint)ops.Chat).U32(session.SessionId).CStr(text).ToArray());
        }
        else if (kind == RegionKind.D1Region && op == 1)
        {
            if (!IsOperator(session)) return;
            string text = ReadText(p, 4, 255);
            await SendAllAsync(members, 10, Pw(0).U32(0).CStr(text).ToArray());
        }
        else if (kind != RegionKind.EventHall && (op == muteOp || op == unmuteOp))
        {
            if (!IsOperator(session) || ops.Mute < 0) return;
            await SendAllAsync(members, 10, Op((uint)(op == muteOp ? ops.Mute : ops.Unmute)));
        }
        else if (op == 3 && p.Length >= 5 && ops.ChannelError >= 0)
        {
            await ChangeChannelAsync(session, world, p[4]);
        }
        else
        {
            Console.WriteLine($"    [Unhandled Region op] {kind} op={op} len={p.Length}");
        }
    }

    internal static IEnumerable<string> D1RoomAgents()
    {
        foreach (var g in D1Groups)
            for (int i = 1; i <= 4; i++) yield return $"D1_{g}_{i}";
    }

    /// <summary>인원 변화 시 WorldMap(op1)·채팅지역/D1(op2)·MainStreet(op1) 화면의 인원 라벨 갱신.</summary>
    /// <param name="exceptId">방금 이동한 세션 — 새 화면 초기화에서 이미 최신 인원을 받으므로 제외.</param>
    internal static async Task BroadcastRegionCountsAsync(WorldState world, int exceptId = 0)
    {
        var viewers = world.Sessions.Values.Where(s => s.Avatar is not null && s.SessionId != exceptId).ToList();
        if (viewers.Count == 0) return;

        int Count(IEnumerable<string> agents)
        {
            var set = agents.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return world.Sessions.Values.Count(s => s.Avatar is not null && set.Contains(s.CurrentAgent));
        }

        byte[]? worldMap = null, mainStreet = null, d1 = null;
        var chat = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var sending = new List<Task>();
        foreach (var v in viewers)
        {
            byte[]? pkt = null;
            switch (GetRegionKind(v.CurrentAgent))
            {
                case RegionKind.WorldMap:
                    worldMap ??= CountRecords(1, Enumerable.Range(0, WorldMapLabels.Length)
                        .Select(i => world.Sessions.Values.Count(s => s.Avatar is not null && WorldMapIndexOf(s.CurrentAgent) == i)).ToList());
                    pkt = worldMap;
                    break;
                case RegionKind.MainStreet:
                    mainStreet ??= CountRecords(1, MainStreetBuildings.Select(b => Count(b.Agents)).ToList());
                    pkt = mainStreet;
                    break;
                case RegionKind.ChatRegion:
                    if (!chat.TryGetValue(v.CurrentAgent, out pkt))
                        chat[v.CurrentAgent] = pkt = CountRecords(2, ChatRegionTowns[v.CurrentAgent].Select(t => Count([t])).ToList());
                    break;
                case RegionKind.D1Region:
                    d1 ??= CountRecords(2, D1RoomAgents().Select(t => Count([t])).ToList());
                    pkt = d1;
                    break;
            }
            if (pkt is not null) sending.Add(SendAllAsync([v], 10, pkt));
        }
        await Task.WhenAll(sending);
    }
}
