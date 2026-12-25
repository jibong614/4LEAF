using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

/// <summary>채팅마을 2인 시험: 방 만들기 바이트, 지도 갱신(op6), 입장 실패(op7), 방 설정(op1), 귓속말(op7), 금지(op10), 방장 위임, 강퇴(op9), 빈 방 제거(op5).</summary>
public static partial class SelfTest
{
    /// <summary>마을로 들어가 지도(Ch11)까지 연다. 유저 목록(op0)과 방 목록(op3)을 돌려준다.</summary>
    private static async Task<(byte[] users, byte[] rooms)> EnterTownMapAsync(NetworkStream s, Encoding cp949, string path, string agent)
    {
        await EnterAgentAsync(s, cp949, path, agent);
        await ExpectAsync(s, 10, 4, "town Ch10 op4 (open Ch11)");
        return await OpenTownCh11Async(s);
    }

    private static async Task<(byte[] users, byte[] rooms)> OpenTownCh11Async(NetworkStream s)
    {
        await SendFrameAsync(s, 0, [0x01, 0x00, 0x0B, 0x00]);
        await ExpectCh0Async(s, 2, 11, "OpenAck(11)");
        var users = await ExpectAsync(s, 11, 0, "map op0 users");
        var rooms = await ExpectAsync(s, 11, 3, "map op3 rooms");
        var sky = await ExpectAsync(s, 11, 9, "map op9 sky");
        Assert(sky.Length == 9 && sky[4] != 0 && sky[5] == 48 && sky[6] < 48, "map op9 sky: speed != 0, 48 steps, step < 48");
        return (users, rooms);
    }

    /// <summary>지도 → 방 전환(CloseCh 11 + Ch10 op4) 뒤 Ch11 을 다시 열어 방 정보(op0)와 유저 목록(op2)을 받는다.</summary>
    private static async Task<(byte[] info, byte[] list, byte[] entry)> SwitchToRoomAsync(NetworkStream s, Func<Task>? beforeOpen = null)
    {
        await ExpectCh0Async(s, 3, 11, "CloseChannel(11)");
        await ExpectAsync(s, 10, 4, "Ch10 op4 (reopen Ch11)");
        if (beforeOpen is not null) await beforeOpen();
        await SendFrameAsync(s, 0, [0x01, 0x00, 0x0B, 0x00]);
        await ExpectCh0Async(s, 2, 11, "OpenAck(11) room");
        var (ch, info) = await RecvFrameAsync(s);
        Assert(ch == 11 && U32At(info, 0) == 0, "room info precedes all room traffic");
        var (listChannel, list) = await RecvFrameAsync(s);
        Assert(listChannel == 11 && U32At(list, 0) == 2, "room list follows room info");
        var (entryChannel, entry) = await RecvFrameAsync(s);
        Assert(entryChannel == 11 && U32At(entry, 0) == 3, "own arrival is the first room notification");
        return (info, list, entry);
    }

    private static async Task RunChatTownMultiTestAsync(NetworkStream s, Encoding cp949, GameRepository repo, WorldState world, TcpListener listener, int port)
    {
        const string Path = "/WorldMap/ChatRegion2/CT_Sea01", Town = "CT_Sea01";
        byte[] Id16(string id) { var b = new byte[16]; cp949.GetBytes(id).CopyTo(b, 0); return b; }
        byte[] Z(string t) => cp949.GetBytes(t + "\0");

        // c1 = newuser(방장), c2 = test
        var (_, rooms1) = await EnterTownMapAsync(s, cp949, Path, Town);
        Assert(rooms1[4] == 0x03 && U16At(rooms1, 5) == 96 && rooms1[7] == 3 && (rooms1[8] & 1) == 0 && rooms1[11] == 0,
            "room list entry: [slot 96 = CT_Sea01 map center][state 3 = open][flags][shape][max][cur 0]");

        var accept = Task.Run(async () => { var sc = await listener.AcceptTcpClientAsync(); _ = Program.HandleClientAsync(sc, repo, world); });
        using var cli2 = new TcpClient();
        await cli2.ConnectAsync(IPAddress.Loopback, port);
        await accept;
        var s2 = cli2.GetStream();
        await LoginGuestAsync(s2);
        byte[] p;
        var (users2, _) = await EnterTownMapAsync(s2, cp949, Path, Town);
        Assert(users2.Length == 5 + 2 * 42, "c2 sees 2 map users");
        p = await ExpectAsync(s, 11, 1, "c1 gets map op1 (c2 entered)");
        uint sid2 = U32At(p, 4);
        await ExpectMutedAsync(s2, world, "test", 11, [.. Req(4), .. Z("금지")]);
        await ExpectMutedAsync(s2, world, "test", 10, [.. Req(8), .. Z("금지")]);

        // 빈 터 예약: 요청자는 [slot] 2바이트(방 만들기 창), 남은 사람은 [slot][이름]
        await SendFrameAsync(s, 11, [1, 0, 0, 0, 0x20, 0]);
        p = await ExpectAsync(s, 11, 4, "reserve -> op4 to requester");
        Assert(p.Length == 6 && U16At(p, 4) == 0x20, "requester gets [slot] only");
        p = await ExpectAsync(s2, 11, 4, "reserve -> op4 to others");
        Assert(U16At(p, 4) == 0x20 && ReadCString(p, 6, 17, cp949) == "보리스", "others get [slot][builder avatar name] -> '공사중 (ID)'");
        await SendFrameAsync(s2, 11, [1, 0, 0, 0, 0x20, 0]);
        p = await ExpectAsync(s2, 11, 7, "reserving a taken slot -> op7");
        Assert(U32At(p, 4) == 2, "op7 code 2 (under construction)");

        // 만들기 [집모양 4][인원 12][방 종류 4|0x80][tLen][title][pw16] → 정원 11 로 잘리고 0x80 은 떼어진다
        byte[] title = Z("비밀의 방");
        await SendFrameAsync(s, 11, [3, 0, 0, 0, 4, 12, 0x84, (byte)title.Length, .. title, .. Id16("pw1")]);
        var (info, list, entry) = await SwitchToRoomAsync(s);
        int tl = info[11];
        Assert(U16At(info, 4) == 0x20 && info[7] == 2 && info[8] == 4 && info[9] == 11 && info[10] == 1, "room info hdr [state][flags = pw][shape 4][max 11][cur 1]");
        Assert(info[12 + tl] == 4 && ReadCString(info, 12 + tl + 8, 16, cp949) == "보리스", "room info: kind 4 in the 8B block, host avatar name after it");
        uint sid1 = U32At(entry, 4);
        Assert(list.Length == 4, "new room has no other users in snapshot");
        p = await ExpectAsync(s2, 11, 2, "c2 map: creator left the map");
        p = await ExpectAsync(s2, 11, 6, "c2 map op6: site -> open room");
        Assert(U16At(p, 4) == 0x20 && p[6] == 0x3F && p[7] == 3 && p[8] == 2 && p[9] == 4 && p[10] == 11 && p[11] == 1
               && ReadCString(p, 12, 40, cp949) == "비밀의 방", "op6 [slot][3F][3][flags][shape][max][cur][title]");

        // 입장: 비밀번호 없으면 5(입력 창), 틀리면 6, 맞으면 입장
        await SendFrameAsync(s2, 11, [0, 0, 0, 0, 0x20, 0]);
        p = await ExpectAsync(s2, 11, 7, "enter locked room without password");
        Assert(U32At(p, 4) == 5, "op7 code 5 (ask password)");
        await SendFrameAsync(s2, 11, [0, 0, 0, 0, 0x20, 0, .. Id16("nope")]);
        p = await ExpectAsync(s2, 11, 7, "enter with wrong password");
        Assert(U32At(p, 4) == 6, "op7 code 6 (wrong password)");
        await SendFrameAsync(s2, 11, [0, 0, 0, 0, 0x20, 0, .. Id16("pw1")]);
        (info, list, entry) = await SwitchToRoomAsync(s2, async () =>
        {
            await SendFrameAsync(s, 11, [1, 0, 0, 0, 1, .. Z("입장 전에 보낸 대화")]);
            var (channel, pendingChat) = await RecvFrameAsync(s);
            Assert(channel == 11 && U32At(pendingChat, 0) == 6, "host does not see an arrival before initialization");
        });
        Assert(info[10] == 2 && list.Length == 4 + 83 && U32At(list, 4) == sid1 && U32At(entry, 4) == sid2,
            "c2 gets the existing member in the list and its own entry as a join");
        Assert(list[4 + 81] != entry[4 + 81], "seats do not collide");
        p = await ExpectAsync(s, 11, 3, "c1 gets room op3 (c2 entered)");
        Assert(U32At(p, 4) == sid2 && ReadCString(p, 8, 16, cp949) == "test", "op3 entry = c2");

        // 채팅: 글 [1][text], 이모티콘 [2][icon][0]
        await SendFrameAsync(s2, 11, [1, 0, 0, 0, 1, .. Z("안녕")]);
        foreach (var st in new[] { s, s2 })
        {
            p = await ExpectAsync(st, 11, 6, "room chat");
            Assert(U32At(p, 4) == sid2 && p[8] == 1 && ReadCString(p, 9, 32, cp949) == "안녕", "op6 [sid][1][text]");
        }
        await SendFrameAsync(s2, 11, [1, 0, 0, 0, 2, 7, 0]);
        foreach (var st in new[] { s, s2 })
        {
            p = await ExpectAsync(st, 11, 6, "room emoticon");
            Assert(p[8] == 2 && p[9] == 7, "op6 [sid][2][icon]");
        }

        // 귓속말 op2 [ID16][1][text] → 대상 [2][보낸이 sid][1][text], 보낸이 [1][대상 sid][1][text], 없는 ID → [0][ID]
        await ExpectMutedAsync(s2, world, "test", 11, [.. Req(1), 1, .. Z("금지")], [.. Req(2), .. Id16("newuser"), 1, .. Z("금지")]);
        await ExpectWhisperRefusedAsync(s2, world, "test", "newuser", 11, [.. Req(2), .. Id16("newuser"), 1, .. Z("거부")]);
        await SendFrameAsync(s2, 11, [2, 0, 0, 0, .. Id16("newuser"), 1, .. Z("쉿")]);
        p = await ExpectAsync(s, 11, 7, "whisper to target");
        Assert(p[4] == 2 && U32At(p, 5) == sid2 && p[9] == 1 && ReadCString(p, 10, 16, cp949) == "쉿", "target gets op7 [2][sender sid][1][text]");
        p = await ExpectAsync(s2, 11, 7, "whisper echo");
        Assert(p[4] == 1 && U32At(p, 5) == sid1 && p[9] == 1, "sender gets op7 [1][target sid][1][text]");
        await SendFrameAsync(s2, 11, [2, 0, 0, 0, .. Id16("ghost"), 1, .. Z("?")]);
        p = await ExpectAsync(s2, 11, 7, "whisper to unknown ID");
        Assert(p[4] == 0 && ReadCString(p, 5, 16, cp949) == "ghost", "op7 [0][ID] (not in this room)");
        // 정보 요청 [ID16][3] → 요청자에게 [2][대상 sid][4][GP][FP][이름 19B]
        await SendFrameAsync(s2, 11, [2, 0, 0, 0, .. Id16("newuser"), 3, 0, 0, 0]);
        p = await ExpectAsync(s2, 11, 7, "info request");
        Assert(p[4] == 2 && U32At(p, 5) == sid1 && p[9] == 4 && p.Length == 10 + 8 + 19 && ReadCString(p, 18, 19, cp949) == "보리스", "op7 [2][sid][4][GP][FP][name 19B]");

        // 방 설정은 방장만: c2 의 요청은 무시되고, 방장 것도 값이 그대로면 알리지 않는다
        await SendFrameAsync(s2, 11, [4, 0, 0, 0, 3, .. Z("탈취")]);
        await SendFrameAsync(s, 11, [4, 0, 0, 0, 0]); // 이미 열린 문 → 알림 없음
        await SendFrameAsync(s, 11, [4, 0, 0, 0, 3, .. Z("새 제목")]);
        foreach (var st in new[] { s, s2 })
        {
            p = await ExpectAsync(st, 11, 1, "title change");
            Assert(p[4] == 3 && ReadCString(p, 5, 40, cp949) == "새 제목", "op1 [3][title] (non-host request and no-op door were skipped)");
        }
        await SendFrameAsync(s, 11, [4, 0, 0, 0, 4]); // 비밀번호 해제
        foreach (var st in new[] { s, s2 }) { p = await ExpectAsync(st, 11, 1, "password cleared"); Assert(p[4] == 4 && p[5] == 1, "op1 [4][1]"); }
        await SendFrameAsync(s, 11, [4, 0, 0, 0, 2, 5]); // 인원 5
        foreach (var st in new[] { s, s2 }) { p = await ExpectAsync(st, 11, 1, "capacity"); Assert(p[4] == 2 && p[5] == 5, "op1 [2][n]"); }
        await SendFrameAsync(s, 11, [4, 0, 0, 0, 1]); // 문 닫기
        foreach (var st in new[] { s, s2 }) { p = await ExpectAsync(st, 11, 1, "door closed"); Assert(p[4] == 1, "op1 [1]"); }

        // 발언 금지 op6 [0][1][ID16] → 방장 [0][1][대상 sid], 대상 [0][3][방장 sid]. 금지된 사람의 채팅은 버린다
        await SendFrameAsync(s, 11, [6, 0, 0, 0, 0, 1, .. Id16("test")]);
        p = await ExpectAsync(s, 11, 10, "ban talk (host)");
        Assert(p[4] == 0 && p[5] == 1 && U32At(p, 6) == sid2, "op10 [0][1][target sid]");
        p = await ExpectAsync(s2, 11, 10, "ban talk (target)");
        Assert(p[4] == 0 && p[5] == 3 && U32At(p, 6) == sid1, "op10 [0][3][host sid]");
        await SendFrameAsync(s2, 11, [1, 0, 0, 0, 1, .. Z("들리나요")]);           // 버려진다
        await SendFrameAsync(s, 11, [6, 0, 0, 0, 1, 1, .. Id16("test")]);           // 이동 금지
        p = await ExpectAsync(s, 11, 10, "ban move (host)");
        Assert(p[4] == 1 && p[5] == 1, "muted chat was dropped; op10 [1][1][sid]");
        p = await ExpectAsync(s2, 11, 10, "ban move (target)");
        await SendFrameAsync(s2, 11, [3, 0, 0, 0, 2, 9]);                           // 자리 이동도 버려진다
        await SendFrameAsync(s2, 11, [3, 0, 0, 0, 1, 1]);                           // 방향은 통과
        foreach (var st in new[] { s, s2 }) { p = await ExpectAsync(st, 11, 8, "direction"); Assert(p[8] == 1 && p[9] == 1, "frozen move was dropped; op8 [sid][1][dir]"); }

        // 방장 위임: 클라는 먼저 모든 사람에게 허용(op6 flag 0)을 보낸 뒤 op4 [5][ID16] 을 보낸다
        await SendFrameAsync(s, 11, [6, 0, 0, 0, 0, 0, .. Id16("newuser")]);        // 바뀐 것 없음 → 알림 없음
        await SendFrameAsync(s, 11, [6, 0, 0, 0, 0, 0, .. Id16("test")]);
        p = await ExpectAsync(s, 11, 10, "unban talk (host)");
        Assert(p[5] == 2, "op10 [0][2][sid]");
        p = await ExpectAsync(s2, 11, 10, "unban talk (target)");
        Assert(p[5] == 4, "op10 [0][4][host sid]");
        await SendFrameAsync(s, 11, [4, 0, 0, 0, 5, .. Id16("test")]);
        foreach (var st in new[] { s, s2 }) { p = await ExpectAsync(st, 11, 1, "host delegate"); Assert(p[4] == 5 && U32At(p, 5) == sid2, "op1 [5][new host sid]"); }

        // 새 방장(c2)이 c1 을 강퇴: 대상 op9 [2][방장 sid] + 지도로 전환, 나머지 op9 [1][대상 sid]
        await SendFrameAsync(s, 11, [5, 0, 0, 0, .. Id16("test")]);                 // 이제 방장이 아니므로 무시
        await SendFrameAsync(s2, 11, [5, 0, 0, 0, .. Id16("newuser")]);
        p = await ExpectAsync(s, 11, 9, "kick (target)");
        Assert(p[4] == 2 && U32At(p, 5) == sid2, "op9 [2][host sid]");
        p = await ExpectAsync(s2, 11, 9, "kick (others)");
        Assert(p[4] == 1 && U32At(p, 5) == sid1, "op9 [1][target sid]");
        await ExpectCh0Async(s, 3, 11, "kicked: CloseChannel(11)");
        await ExpectAsync(s, 10, 4, "kicked: Ch10 op4");
        var (_, rooms) = await OpenTownCh11Async(s);
        int rtl = rooms[12];
        Assert(U16At(rooms, 13 + rtl) == 0x20 && rooms[13 + rtl + 3] == 4 && rooms[13 + rtl + 5] == 5 && rooms[13 + rtl + 6] == 1,
            "back on the map: room 0x20 listed with closed flag, max 5, cur 1");
        await SendFrameAsync(s, 11, [0, 0, 0, 0, 0x20, 0]);
        p = await ExpectAsync(s, 11, 7, "enter closed room");
        Assert(U32At(p, 4) == 4, "op7 code 4 (closed)");

        // 마지막 사람이 나가면 방이 지워진다 → 지도에 op5 [slot]
        await SendFrameAsync(s2, 11, [0, 0, 0, 0]);
        p = await ExpectAsync(s, 11, 5, "room removed");
        Assert(U16At(p, 4) == 0x20, "map op5 [slot] when the last member leaves");
        await ExpectCh0Async(s2, 3, 11, "last member closes room channel");
        await ExpectAsync(s2, 10, 4, "last member returns to map");
        await SendFrameAsync(s2, 0, [4, 0, 1, 0]);
        p = await ExpectAsync(s, 11, 2, "c2 left the map (disconnect)");
        Assert(U32At(p, 4) == sid2, "map departure identifies the last member");
        Console.WriteLine("[PASS] 21d. ChatTown 2 clients: create bytes, map op6/op7, room settings, whisper, bans, host delegate, kick, room removal");
    }

    private static ushort U16At(byte[] p, int o) => BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(o, 2));
}
