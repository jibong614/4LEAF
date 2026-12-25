using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

/// <summary>강연홀과 세미나홀 1인 및 2인 흐름 시험.</summary>
public static partial class SelfTest
{
    private static uint Op(byte[] p) => p.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(p) : uint.MaxValue;

    private static byte[] Ch11(uint op, params byte[] body)
    {
        var b = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(b, op);
        body.CopyTo(b, 4);
        return b;
    }

    private static async Task<byte[]> ExpectAsync(NetworkStream s, ushort ch, uint op, string msg)
    {
        var (c, p) = await RecvFrameAsync(s);
        Assert(c == ch && Op(p) == op, $"{msg} (got ch={c} op={Op(p)} len={p.Length})");
        return p;
    }

    private static async Task ExpectCh0Async(NetworkStream s, byte cmd, byte chan, string msg)
    {
        var (c, p) = await RecvFrameAsync(s);
        Assert(c == 0 && p.Length >= 4 && p[0] == cmd && p[2] == chan, $"{msg} (got ch={c} [{Convert.ToHexString(p)}])");
    }

    private static async Task OpenCh11Async(NetworkStream s, string msg)
    {
        await SendFrameAsync(s, 0, [0x01, 0x00, 0x0B, 0x00]);
        await ExpectCh0Async(s, 2, 11, $"OpenAck(11) {msg}");
    }

    private static uint CurrentGp(GameRepository repo, WorldState world, uint sessionId)
    {
        var sess = world.Sessions[(int)sessionId];
        return repo.GetAvatars(sess.AccountId!).First(a => a.Id == sess.Avatar!.Id).Gp;
    }

    private static async Task HallFramesAsync(NetworkStream client, params uint[] ops)
    {
        foreach (uint op in ops) await ExpectAsync(client, 11, op, "hall state");
    }

    private static async Task JoinHallRoomAsync(NetworkStream client, Encoding cp949, string agent, bool guest, bool inHall = false)
    {
        bool speech = agent == "SpeechHall";
        uint init = speech ? 0u : 1u;
        if (guest && !inHall)
        {
            await EnterAgentAsync(client, cp949, "/WorldMap/MainStreet/EventHall/" + agent, agent);
            await ExpectAsync(client, 10, init, agent);
            await OpenCh11Async(client, agent);
            await HallFramesAsync(client, 0, 2);
        }
        await SendFrameAsync(client, 11, Ch11(0, speech ? (byte)1 : (byte)0));
        await ExpectCh0Async(client, 3, 11, "switch to room");
        await ExpectAsync(client, 10, init, "switch to room");
        await OpenCh11Async(client, "room");
        await ExpectAsync(client, 11, 0, "room info");
        var users = await ExpectAsync(client, 11, 1, "room members");
        Assert(users.Length == 5 + (guest ? 2 : 1) * (speech ? 42 : 83), "room participant count");
        if (speech) await HallFramesAsync(client, 10, 11, 14, 13);
        else await HallFramesAsync(client, 7);
    }

    /// <summary>강연실 운영자 명령(/설정 운영 시간, /강퇴). 두 접속 모두 제2 강연실에 있는 상태에서 시작해 같은 상태로 끝난다.</summary>
    private static async Task RunSpeechOperatorTestsAsync(NetworkStream s, NetworkStream guest, Encoding cp949, WorldState world, uint myId, uint guestId)
    {
        // 운영 시간 계산 (한국 시간)
        var h = new SpeechRoomState { Index = 0, Title = "" };
        DateTimeOffset At(int hour, int minute) => new(2026, 1, 2, hour, minute, 0, TimeSpan.FromHours(9));
        Assert(h.SecondsLeft(At(3, 0)) is null, "no limit by default");
        Assert(h.TrySetHours(10 * 3600, 12 * 3600) && h.SecondsLeft(At(11, 30).ToUniversalTime()) == 1800 &&
            h.SecondsLeft(At(9, 59)) == 0 && h.SecondsLeft(At(12, 0)) == 0, "daytime window");
        Assert(h.TrySetHours(22 * 3600, 2 * 3600) && h.SecondsLeft(At(23, 0)) == 3 * 3600 && h.SecondsLeft(At(1, 0)) == 3600 &&
            h.SecondsLeft(At(2, 0)) == 0 && h.SecondsLeft(At(21, 0)) == 0, "window across midnight");
        Assert(!h.TrySetHours(0, 0) && !h.TrySetHours(86400, 3600) && !h.TrySetHours(0, 86401) && h.Hours == (22 * 3600, 2 * 3600), "bad window keeps the old one");
        Assert(h.TrySetHours(0, 86400) && h.Hours is null, "00:00-24:00 removes the limit");

        var me = world.Sessions[(int)myId];
        me.IsOperator = true;
        var both = new[] { s, guest };
        var room = world.Halls.SpeechRooms[1];
        byte[] Hours(int start, int end) => [.. Ch11(9), .. BitConverter.GetBytes((uint)start), .. BitConverter.GetBytes((uint)end)];
        // 지금을 기준으로 한 하루 안의 초
        int Clock(int offset) => ((int)DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(9)).TimeOfDay.TotalSeconds + offset + 86400) % 86400;

        // 결과 표시가 끝나 대기 상태가 될 때까지 기다리지 않고 바로 넘긴다
        room.StateSince = DateTimeOffset.UtcNow.AddMinutes(-1);
        await Program.TickHallsAsync(world);
        foreach (var client in both)
        {
            Assert((await ExpectAsync(client, 11, 10, "back to idle"))[4] == 0, "idle");
            await HallFramesAsync(client, 11);
        }

        // 조회와 잘못된 값
        await SendFrameAsync(s, 11, Ch11(9));
        var p = await ExpectAsync(s, 11, 16, "hours query");
        Assert(p.Length == 13 && p[4] == 2 && U32At(p, 5) == 0 && U32At(p, 9) == 86400, "no limit shown as 00:00-24:00");
        await SendFrameAsync(s, 11, Hours(0, 0));
        Assert((await ExpectAsync(s, 11, 16, "bad hours"))[4] == 0 && room.Hours is null, "hours refused");

        // 끝나기 직전이면 시간이 모자라 예약할 수 없다
        var topic = cp949.GetBytes("늦은 발표");
        byte[] reserve = [.. Ch11(3, (byte)topic.Length), .. topic];
        int start = Clock(-3600), end = Clock(world.Tuning.SpeechDurationSeconds - 30);
        await SendFrameAsync(s, 11, Hours(start, end));
        Assert((await ExpectAsync(s, 11, 16, "hours set"))[4] == 1, "hours accepted");
        await SendFrameAsync(s, 11, Ch11(9));
        p = await ExpectAsync(s, 11, 16, "hours query");
        Assert(p[4] == 2 && U32At(p, 5) == start && U32At(p, 9) == end, "current hours");
        p = await ExpectAsync(s, 11, 16, "time left");
        Assert(p.Length == 17 && p[4] == 3 && U32At(p, 13) is > 200 and <= 270, "seconds until closing");
        await SendFrameAsync(guest, 11, reserve);
        p = await ExpectAsync(guest, 11, 8, "not enough time");
        Assert(p[4] == 2 && ReadCString(p, 6, p[5], cp949) == "늦은 발표" && room.Queue.Count == 0, "op8 code 2");

        // 예약을 받은 뒤 운영 시간이 끝나면 준비 중인 발표와 기다리던 예약을 취소하고 모두에게 중단을 알린다
        await SendFrameAsync(s, 11, Hours(0, 86400));
        await HallFramesAsync(s, 16);
        await SendFrameAsync(guest, 11, reserve);
        await HallFramesAsync(guest, 8, 11, 10, 11);
        await HallFramesAsync(s, 11, 10, 11);
        await SendFrameAsync(s, 11, reserve);
        await HallFramesAsync(s, 8, 11);
        await HallFramesAsync(guest, 11);
        await SendFrameAsync(s, 11, Hours(Clock(3600), Clock(7200)));
        await HallFramesAsync(s, 16);
        foreach (var client in both)
        {
            p = await ExpectAsync(client, 11, 0, "event stopped");
            Assert(p[4] == 1 && p[5] == 1 && p[7] == 2, "room info: stopped");
            Assert((await ExpectAsync(client, 11, 10, "prepared speech cancelled"))[4] == 0, "idle again");
            Assert(U16At(await ExpectAsync(client, 11, 11, "queue cleared"), 4) == 0, "no reservations");
            Assert((await ExpectAsync(client, 11, 9, "reservation cancelled"))[4] == 2, "op9 code 2");
        }
        await SendFrameAsync(guest, 11, reserve);
        Assert((await ExpectAsync(guest, 11, 8, "reserve while stopped"))[4] == 0, "op8 code 0");

        // 시작 시각이 되면 주기 처리가 다시 연다
        await room.Lock.WaitAsync();
        room.TrySetHours((uint)Clock(-60), (uint)Clock(7200));
        room.Lock.Release();
        await Program.TickHallsAsync(world);
        foreach (var client in both) Assert((await ExpectAsync(client, 11, 0, "event resumed"))[5] == 0, "room info: running");
        await SendFrameAsync(s, 11, Hours(0, 86400));
        await HallFramesAsync(s, 16);

        // 강퇴: 없는 사람과 자기 자신은 거절, 대상은 안내를 받고 로비로 돌아간다
        foreach (string name in new[] { "없는사람", world.Sessions[(int)myId].Avatar!.Name })
        {
            var raw = new byte[16];
            cp949.GetBytes(name).CopyTo(raw, 0);
            await SendFrameAsync(s, 11, [.. Ch11(7), .. raw]);
            p = await ExpectAsync(s, 11, 15, "kick target not found");
            Assert(p.Length == 21 && p[4] == 0 && ReadCString(p, 5, 16, cp949) == name, "op15 [0][name16]");
        }
        var target = new byte[16];
        cp949.GetBytes(world.Sessions[(int)guestId].Avatar!.Name).CopyTo(target, 0);
        await SendFrameAsync(s, 11, [.. Ch11(7), .. target]);
        p = await ExpectAsync(s, 11, 15, "kick notice to the room");
        Assert(p[4] == 1 && U32At(p, 5) == guestId, "op15 [1][target]");
        Assert(U32At(await ExpectAsync(s, 11, 3, "kicked user leaves"), 4) == guestId, "op3 after the notice");
        p = await ExpectAsync(guest, 11, 15, "kick notice to the target");
        Assert(p[4] == 2 && U32At(p, 5) == myId, "op15 [2][operator]");
        await ExpectCh0Async(guest, 3, 11, "kick -> Close(11)");
        await ExpectAsync(guest, 10, 0, "kick -> lobby");
        await OpenCh11Async(guest, "lobby after kick");
        await HallFramesAsync(guest, 0, 6, 2);
        me.IsOperator = false;

        await JoinHallRoomAsync(guest, cp949, "SpeechHall", guest: true, inHall: true);
        await HallFramesAsync(s, 2);
        Console.WriteLine("[PASS] 19e. SpeechHall operator: opening hours, not enough time, stop/resume, kick");
    }

    private static async Task RunHallTestsAsync(NetworkStream s, NetworkStream guest, Encoding cp949, GameRepository repo, WorldState world)
    {
        // ── 강연홀 로비 ──
        await OpenCh11Async(s, "SpeechHall lobby");
        var p = await ExpectAsync(s, 11, 0, "SpeechMap op0 room records");
        Assert(p[4] == 0 && p[5] == 1 && p[6] == 30 && p[7] == 0, "SpeechMap op0 first room record [idx0][open][30][0]");
        p = await ExpectAsync(s, 11, 2, "SpeechMap op2 lobby users");
        Assert(p.Length == 5 + 42, "SpeechMap op2 contains self only");
        uint myId = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(5));

        await ExpectMutedAsync(s, world, "newuser", 11, [.. Ch11(1), .. cp949.GetBytes("금지\0")]);
        await SendFrameAsync(s, 11, [.. Ch11(1), .. cp949.GetBytes("안녕\0")]);
        p = await ExpectAsync(s, 11, 5, "SpeechMap chat op1 -> op5");
        Assert(BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4)) == myId && ReadCString(p, 8, 64, cp949) == "안녕", "SpeechMap chat echo");

        await SendFrameAsync(s, 11, Ch11(0, 9)); // 없는 방
        p = await ExpectAsync(s, 11, 7, "SpeechMap enter invalid room -> op7");
        Assert(BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4)) == 0, "op7 code 0 (no room)");

        // ── 강연실 입장 ──
        await SendFrameAsync(s, 11, Ch11(0, 0));
        await ExpectCh0Async(s, 3, 11, "Speech enter -> Close(11)");
        await ExpectAsync(s, 10, 0, "Speech enter -> Ch10 op0");
        await OpenCh11Async(s, "SpeechRoom");
        p = await ExpectAsync(s, 11, 0, "SpeechRoom op0 info");
        Assert(p[4] == 0 && p[7] == 1, "SpeechRoom op0 [idx0]..[cur=1]");
        p = await ExpectAsync(s, 11, 1, "SpeechRoom op1 users");
        Assert(p.Length == 5 + 42, "SpeechRoom op1 has 1 user");
        p = await ExpectAsync(s, 11, 10, "SpeechRoom op10 state");
        Assert(p[4] == 0, "SpeechRoom idle state");
        p = await ExpectAsync(s, 11, 11, "SpeechRoom op11 reservations");
        Assert(BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(4)) == 0, "no reservations");
        await ExpectAsync(s, 11, 14, "SpeechRoom op14 top3");
        await ExpectAsync(s, 11, 13, "SpeechRoom op13 vote sum");
        Assert(world.GetRoomMembers("SpeechHall").Any(m => m.SessionId == myId && m.InChatRoom), "session marked in speech room");

        // 채팅 (Room op0 은 채팅이지 나가기가 아님)
        await SendFrameAsync(s, 11, [.. Ch11(0, 1), .. cp949.GetBytes("강연 시작합니다\0")]);
        p = await ExpectAsync(s, 11, 4, "SpeechRoom chat op0 -> op4");
        Assert(p[8] == 1 && ReadCString(p, 9, 64, cp949) == "강연 시작합니다", "SpeechRoom chat text");

        // 발표 예약 -> 즉시 준비 상태
        var topic = cp949.GetBytes("테스트 주제");
        await SendFrameAsync(s, 11, [.. Ch11(3, (byte)topic.Length), .. topic]);
        p = await ExpectAsync(s, 11, 8, "SpeechRoom reserve -> op8");
        Assert(p[4] == 3 && BinaryPrimitives.ReadInt16LittleEndian(p.AsSpan(5)) == 1, "reserve ok, no=1");
        p = await ExpectAsync(s, 11, 11, "reservation list after reserve");
        Assert(BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(4)) == 1, "1 reservation");
        p = await ExpectAsync(s, 11, 10, "advance -> op10 prepare");
        Assert(p[4] == 1 && BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(9)) == 1, "state=1 (prepare), no=1");
        p = await ExpectAsync(s, 11, 11, "reservation list after advance");
        Assert(BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(4)) == 0, "queue empty after advance");

        // 발표 시작 / 종료
        await SendFrameAsync(s, 11, Ch11(5, 0));
        p = await ExpectAsync(s, 11, 10, "speech start -> op10");
        Assert(p[4] == 2, "state=2 (speaking)");
        p = await ExpectAsync(s, 11, 13, "speech start -> op13 reset");
        Assert(BinaryPrimitives.ReadInt16LittleEndian(p.AsSpan(4)) == 0, "vote sum 0");
        await SendFrameAsync(s, 11, Ch11(6, 10)); // 본인 평점은 무시
        await SendFrameAsync(s, 11, Ch11(5, 1));
        p = await ExpectAsync(s, 11, 10, "speech end -> op10 result");
        Assert(p[4] == 3 && p[13] == 1 && p.Length == 14, "state=3, failed (no voters), no GP field");

        // 나가기 버튼(op8) -> 서버 주도로 로비 복귀 (실클라 확인)
        await SendFrameAsync(s, 11, Ch11(8));
        await ExpectCh0Async(s, 3, 11, "Speech leave -> Close(11)");
        await ExpectAsync(s, 10, 0, "Speech leave -> Ch10 op0");
        await OpenCh11Async(s, "SpeechHall lobby again");
        p = await ExpectAsync(s, 11, 0, "SpeechMap op0 after leave");
        Assert(p[4] == 0 && p[7] == 0, "speech room 0 empty after leave");
        await ExpectAsync(s, 11, 2, "SpeechMap op2 after leave");
        Assert(world.GetRoomMembers("SpeechHall").Any(m => m.SessionId == myId && !m.InChatRoom), "back in speech lobby");
        Console.WriteLine("[PASS] 19a. SpeechHall lobby/room/reserve/start/end/leave");

        // 제2 강연실에 청중이 들어와 평점을 수정한다.
        var originalRules = world.Tuning;
        world.Tuning = originalRules with { SpeechDurationSeconds = 90, SpeechPassAverage = 8, SpeechBaseGp = 80, SpeechGpPerPoint = 5 };
        await JoinHallRoomAsync(s, cp949, "SpeechHall", false);
        world.Words = new WordFilter(["테스트 주제"]);
        foreach (var x in world.Sessions.Values) x.WordNoticeAt = 0;
        await SendFrameAsync(s, 11, [.. Ch11(3, (byte)topic.Length), .. topic]);
        await ExpectAsync(s, 1, 0, "blocked word in the topic -> notice");
        await HallFramesAsync(s, 8, 11);
        world.Words = new WordFilter([]);
        Assert(world.Halls.SpeechRooms.Any(r => r.Current?.Topic == "자유 주제"), "a blocked topic becomes the default topic");
        Assert(U16At(await ExpectAsync(s, 11, 10, "custom speech preparation"), 11) == 90, "custom speech duration in prepare packet");
        await HallFramesAsync(s, 11);
        world.Tuning = originalRules;

        // 운영자 명령: 권한이 없으면 op17 [4]
        await SendFrameAsync(s, 11, Ch11(9));
        Assert((await ExpectAsync(s, 11, 17, "hours without permission"))[4] == 4, "op17 code 4");
        await SendFrameAsync(s, 11, [.. Ch11(7), .. new byte[16]]);
        await HallFramesAsync(s, 17);

        await SendFrameAsync(s, 11, Ch11(5, 0));
        await HallFramesAsync(s, 10, 13);
        await JoinHallRoomAsync(guest, cp949, "SpeechHall", true);
        uint guestId = U32At(await ExpectAsync(s, 11, 2, "listener joined"), 4);
        await ExpectMutedAsync(guest, world, "test", 11, [.. Ch11(0, 1), .. cp949.GetBytes("금지\0")], [.. Ch11(1), .. Pass16(cp949, "newuser"), .. cp949.GetBytes("금지\0")]);
        await ExpectWhisperRefusedAsync(guest, world, "test", "newuser", 11, [.. Ch11(1), .. Pass16(cp949, "newuser"), .. cp949.GetBytes("거부\0")]);
        uint speakerGp = CurrentGp(repo, world, myId), listenerGp = CurrentGp(repo, world, guestId);
        var both = new[] { s, guest };
        foreach (byte score in new byte[] { 3, 8 })
        {
            await SendFrameAsync(guest, 11, Ch11(6, score));
            foreach (var client in both)
                Assert(U16At(await ExpectAsync(client, 11, 13, "rating"), 4) == score, "revised vote replaces first");
        }
        await SendFrameAsync(s, 11, Ch11(5, 1));
        foreach (var client in both)
        {
            p = await ExpectAsync(client, 11, 10, "lecture result");
            Assert(p[4] == 3 && U16At(p, 11) == 8 && p[13] == 0, "lecture passed with 8 points");
            Assert(client == s ? p.Length == 18 && U32At(p, 14) == 120 : p.Length == 14, "presenter keeps GP rules from preparation");
            p = await ExpectAsync(client, 11, 14, "ranking");
            Assert(U16At(p, 4) == 8 && ReadCString(p, 6, 16, cp949) == "보리스", "speaker leads ranking");
        }
        Assert(CurrentGp(repo, world, myId) == speakerGp + 120 && CurrentGp(repo, world, guestId) == listenerGp, "lecture balances");
        Console.WriteLine("[PASS] 19c. SpeechHall two clients: revised vote, speaker GP and ranking");
        await RunSpeechOperatorTestsAsync(s, guest, cp949, world, myId, guestId);

        // ── 세미나홀 ──
        var semReq = cp949.GetBytes("/WorldMap/MainStreet/EventHall/SeminarHall\0");
        var semFrame = new byte[8 + semReq.Length];
        semReq.CopyTo(semFrame, 8);
        await SendFrameAsync(s, 2, semFrame);
        var (ch, ap) = await RecvFrameAsync(s);
        Assert(ch == 2 && ReadCString(ap, 8, 32, cp949) == "SeminarHall", "Ch2 SeminarHall");
        // 표시 제목은 32바이트 안(클라 +0xC0 → +0xE0 경로 덮어쓰기 방지), 현재 경로(+0x49)는 전체
        Assert(Array.IndexOf(ap, (byte)0, 8 + 32, 32) >= 0 && ReadCString(ap, 8 + 32, 41, cp949) == "SeminarHall", "Ch2 title fits 32B");
        Assert(ReadCString(ap, 8 + 73, 55, cp949) == "/WorldMap/MainStreet/EventHall/SeminarHall", "Ch2 full path");
        Assert(!world.GetRoomMembers("SpeechHall").Any(m => m.SessionId == myId), "left SpeechHall");
        await HallFramesAsync(guest, 3);
        await SendFrameAsync(s, 0, [0x01, 0x00, 0x0A, 0x00]);
        await ExpectCh0Async(s, 2, 10, "OpenAck(10) SeminarHall");
        p = await ExpectAsync(s, 10, 1, "SeminarHall Ch10 op1");
        Assert(p.Length == 4, "SeminarHall Ch10 op1 bare");

        await OpenCh11Async(s, "SeminarHall lobby");
        p = await ExpectAsync(s, 11, 0, "SeminarMap op0 record");
        Assert(p[4] == 3 && p[6] == 2 && p[7] == 0 && BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(10)) == 0, "seminar ON AIR (status 2, sub 0), 0 users");
        p = await ExpectAsync(s, 11, 2, "SeminarMap op2 users");
        Assert(p.Length == 5 + 42, "SeminarMap op2 self only");

        await ExpectMutedAsync(s, world, "newuser", 11, [.. Ch11(1), .. cp949.GetBytes("금지\0")]);
        await SendFrameAsync(s, 11, [.. Ch11(1), .. cp949.GetBytes("대기중\0")]);
        await ExpectAsync(s, 11, 6, "SeminarMap chat op1 -> op6");

        uint gpBefore = CurrentGp(repo, world, myId);
        await SendFrameAsync(s, 11, Ch11(0, 0));
        await ExpectCh0Async(s, 3, 11, "Seminar enter -> Close(11)");
        await ExpectAsync(s, 10, 1, "Seminar enter -> Ch10 op1");
        await OpenCh11Async(s, "SeminarRoom");
        p = await ExpectAsync(s, 11, 0, "SeminarRoom op0 info");
        Assert(BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(5)) == myId, "first entrant is host");
        p = await ExpectAsync(s, 11, 1, "SeminarRoom op1 list");
        Assert(p.Length == 5 + 83 && p[5 + 82] == 0 && p[5 + 81] == 1, "83B entry, seat 1 (host)");
        p = await ExpectAsync(s, 11, 7, "SeminarRoom op7 host");
        Assert(p[4] == 5 && BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(5)) == myId, "op7 [5][host]");

        world.Words = new WordFilter(["나쁜 세미나"]);
        foreach (var x in world.Sessions.Values) x.WordNoticeAt = 0;
        await SendFrameAsync(s, 11, [.. Ch11(3, 3), .. cp949.GetBytes("나쁜 세미나\0")]);
        await ExpectAsync(s, 1, 0, "blocked word in the seminar title -> notice");
        world.Words = new WordFilter([]);
        var title = cp949.GetBytes("새 세미나\0");
        await SendFrameAsync(s, 11, [.. Ch11(3, 3), .. title]);
        p = await ExpectAsync(s, 11, 7, "host title change -> op7");
        Assert(p[4] == 3 && ReadCString(p, 5, 60, cp949) == "새 세미나", "title broadcast");

        await SendFrameAsync(s, 11, Ch11(7, 2, 1)); // 전체 발언 금지 (방장은 예외)
        p = await ExpectAsync(s, 11, 10, "all mute -> op10");
        Assert(p[4] == 2 && p[5] == 1, "all mute on");
        await SendFrameAsync(s, 11, [.. Ch11(0, 1), .. cp949.GetBytes("방장 발언\0")]);
        await ExpectAsync(s, 11, 4, "host can chat while muted");

        // 이벤트 보너스: 방장 혼자면 주지 않는다(응답 없음 → 다음 프레임은 아래 끝 명령의 Close(11))
        await SendFrameAsync(s, 11, Ch11(7, 3));
        await SendFrameAsync(s, 11, Ch11(7, 3));
        Assert(CurrentGp(repo, world, myId) == gpBefore, $"solo host gets no bonus ({gpBefore} -> {CurrentGp(repo, world, myId)})");

        // 자리: 0 은 주인공 몫, 일반 자리 1~19 가 차면 null(입장 거절) — 자리 20 을 주지 않는다
        var ss = new SeminarState();
        for (int i = 1; i < SeminarState.SeatCount; i++) ss.Seats[1000 + i] = (byte)i;
        Assert(ss.FindFreeSeat(2) is null && ss.FindFreeSeat(1) is null, "seminar: no ordinary seat left -> null");
        Assert(ss.FindFreeSeat(0) == 0, "seminar: seat 0 only for hero");
        ss.Seats.Remove(1007);
        Assert(ss.FindFreeSeat(2) == 7, "seminar: first free ordinary seat");

        // 보너스 규칙: 세미나 한 번에 한 번, 2명 이상, 아바타별 쿨다운
        var bs = new SeminarState();
        var t0 = DateTime.UtcNow;
        var bonusRules = ServerTuning.Defaults;
        Assert(bs.TakeBonusRecipients([1L], t0, bonusRules).Count == 0 && !bs.BonusPaid, "bonus: 1 member -> none");
        Assert(bs.TakeBonusRecipients([1L, 2L], t0, bonusRules with { SeminarBonusGp = 0 }).Count == 0 && !bs.BonusPaid, "disabled bonus leaves event unpaid");
        Assert(bs.TakeBonusRecipients([1L, 2L], t0, bonusRules).Count == 2 && bs.BonusPaid, "bonus: 2 members -> both");
        Assert(bs.TakeBonusRecipients([1L, 2L], t0, bonusRules).Count == 0, "bonus: second end command -> none");
        bs.Reset();
        Assert(bs.TakeBonusRecipients([1L, 2L, 3L], t0.AddMinutes(1), bonusRules) is [3L], "bonus: after reset, cooldown skips 1,2");
        bs.Reset();
        Assert(bs.TakeBonusRecipients([1L, 2L], t0.AddMinutes(3), bonusRules with { SeminarBonusCooldownMinutes = 3 }).Count == 2,
            "bonus: both qualify at configured cooldown boundary");

        await JoinHallRoomAsync(guest, cp949, "SeminarHall", true);
        Assert(U32At(await ExpectAsync(s, 11, 2, "seminar guest"), 4) == guestId, "same guest");
        world.Halls.Seminar.AllMuted = false; // 방의 전체 발언 금지가 먼저 막지 않게
        await ExpectMutedAsync(guest, world, "test", 11, [.. Ch11(0, 1), .. cp949.GetBytes("금지\0")], [.. Ch11(1), .. Pass16(cp949, "newuser"), 1, .. cp949.GetBytes("금지\0")]);
        await ExpectWhisperRefusedAsync(guest, world, "test", "newuser", 11, [.. Ch11(1), .. Pass16(cp949, "newuser"), 1, .. cp949.GetBytes("거부\0")]);
        world.Halls.Seminar.AllMuted = true;
        await SendFrameAsync(s, 11, Ch11(7, 3));
        await SendFrameAsync(s, 11, Ch11(7, 3));
        foreach (var client in both)
        {
            p = await ExpectAsync(client, 11, 10, "seminar bonus");
            Assert(p[4] == 3 && U32At(p, 5) == 100, "seminar bonus 100 GP");
        }
        await SendFrameAsync(s, 11, Ch11(7, 2, 0));
        foreach (var client in both)
            Assert((await ExpectAsync(client, 11, 10, "unmute"))[4] == 2, "no duplicate bonus");
        Assert(CurrentGp(repo, world, myId) == gpBefore + 100 && CurrentGp(repo, world, guestId) == listenerGp + 100, "seminar balances");
        await SendFrameAsync(guest, 11, Ch11(6));
        await ExpectCh0Async(guest, 3, 11, "guest returns to lobby");
        await ExpectAsync(guest, 10, 1, "seminar lobby init");
        await HallFramesAsync(s, 3);
        await SendFrameAsync(guest, 0, [4, 0, 1, 0]);
        await WaitUntilAsync(() => !world.Sessions.ContainsKey((int)guestId), "guest disconnected");
        Console.WriteLine("[PASS] 19d. SeminarHall two clients: 100 GP each, duplicate end ignored");
        await SendFrameAsync(s, 11, Ch11(7, 6)); // 끝: 대기실로
        await ExpectCh0Async(s, 3, 11, "Seminar end -> Close(11)");
        await ExpectAsync(s, 10, 1, "Seminar end -> Ch10 op1");
        await OpenCh11Async(s, "SeminarHall lobby again");
        p = await ExpectAsync(s, 11, 0, "SeminarMap op0 after end");
        Assert(ReadCString(p, 13, 60, cp949) != "새 세미나", "seminar reset when empty");
        await ExpectAsync(s, 11, 2, "SeminarMap op2 after end");
        Assert(world.Halls.Seminar.Seats.Count == 0 && world.Halls.Seminar.HostId == 0, "seminar state reset");

        // 다시 들어갔다가 나가기 버튼(op6)으로 대기실 복귀
        await SendFrameAsync(s, 11, Ch11(0, 0));
        await ExpectCh0Async(s, 3, 11, "Seminar re-enter -> Close(11)");
        await ExpectAsync(s, 10, 1, "Seminar re-enter -> Ch10 op1");
        await OpenCh11Async(s, "SeminarRoom again");
        await ExpectAsync(s, 11, 0, "SeminarRoom op0 again");
        await ExpectAsync(s, 11, 1, "SeminarRoom op1 again");
        await ExpectAsync(s, 11, 7, "SeminarRoom op7 again");
        await SendFrameAsync(s, 11, Ch11(6));
        await ExpectCh0Async(s, 3, 11, "Seminar leave -> Close(11)");
        await ExpectAsync(s, 10, 1, "Seminar leave -> Ch10 op1");
        await OpenCh11Async(s, "SeminarHall lobby after leave");
        p = await ExpectAsync(s, 11, 0, "SeminarMap op0 after leave");
        Assert(BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(10)) == 0, "seminar empty after leave");
        await ExpectAsync(s, 11, 2, "SeminarMap op2 after leave");
        Assert(world.Halls.Seminar.Seats.Count == 0, "seat released after leave");
        Console.WriteLine("[PASS] 19b. SeminarHall lobby/room/host settings/bonus/end/leave");
    }
}
