using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

/// <summary>주사위의 잔영 (로비 / 대기실 / 게임 lockstep 중계) 시험.</summary>
public static partial class SelfTest
{
    private static byte[] D1Create(Encoding cp949, string title, byte max, byte teamMode, byte limit, string? pass)
    {
        var t = cp949.GetBytes(title + "\0");
        var w = new List<byte>();
        w.AddRange(BitConverter.GetBytes(201u));
        w.Add((byte)t.Length);
        w.AddRange(t);
        w.AddRange(BitConverter.GetBytes(205u)); // mapId
        w.Add(0); w.Add(max); w.Add(teamMode); w.Add(limit);
        if (pass is not null) { var pb = new byte[16]; cp949.GetBytes(pass).CopyTo(pb, 0); w.AddRange(pb); }
        return w.ToArray();
    }

    private static byte[] Pass16(Encoding cp949, string s) { var b = new byte[16]; cp949.GetBytes(s).CopyTo(b, 0); return b; }

    private static async Task RunDiceSoloTestAsync(NetworkStream s, Encoding cp949)
    {
        await EnterAgentAsync(s, cp949, "/WorldMap/D1Region/D1_Ispin_1", "D1_Ispin_1");
        await ExpectAsync(s, 10, 200, "D1 lobby 200 (show lobby window) comes first");
        var p = await ExpectAsync(s, 10, 201, "D1 lobby 201 users");
        Assert(p[4] == 0x02 && p.Length == 5 + 42, "201 flag bit1 (load Dice.dll) + 1 user");
        p = await ExpectAsync(s, 10, 204, "D1 lobby 204 rooms");
        Assert(p[4] == 0x01 && p.Length == 5, "204 flag bit0, no rooms");
        p = await ExpectAsync(s, 10, 210, "D1 lobby 210 count");
        Assert(U32At(p, 4) == 1, "210 = 1 user");

        await SendFrameAsync(s, 10, [.. Req(103, 0x1234)]); // Dice.dll 버전 보고 → 응답 없음
        await SendFrameAsync(s, 10, [202, 0, 0, 0, .. cp949.GetBytes("주사위 한판!\0")]);
        p = await ExpectAsync(s, 10, 209, "lobby chat 202 -> 209");
        Assert(ReadCString(p, 8, 64, cp949) == "주사위 한판!", "lobby chat text");

        await SendFrameAsync(s, 10, D1Create(cp949, "즐거운 주사위", 4, 0, 9, null));
        await ExpectAsync(s, 10, 300, "create -> 300 waitroom");
        p = await ExpectAsync(s, 10, 304, "create -> 304 room info");
        int tl = p[8];
        Assert(p[5] == 0 && p[6] == 4 && p[7] == 1 && ReadCString(p, 9, tl, cp949) == "즐거운 주사위", "304 [d0][flags][max][cur][len][title]");
        Assert(U32At(p, 9 + tl) == 0 && p.Length == 9 + tl + 12 + 4 && U32At(p, 9 + tl + 12) == 0, "304 opt block roomNo=0, hostSlot=0 (slot index, not session id)");
        p = await ExpectAsync(s, 10, 303, "create -> 303 slots");
        Assert(p[4] == 0 && p.Length == 5 + 44 && p[5 + 0x27] == 0 && p[5 + 0x28] == 0, "303 [mySlot] + 44B {ready@0x27, slot@0x28}");

        await SendFrameAsync(s, 10, [48, 1, 0, 0, .. cp949.GetBytes("준비하세요!\0")]); // 304 채팅
        p = await ExpectAsync(s, 10, 308, "waitroom chat 304 -> 308");
        Assert(ReadCString(p, 8, 64, cp949) == "준비하세요!", "waitroom chat text");

        await SendFrameAsync(s, 10, [46, 1, 0, 0, 0x40, 1]); // 302 팀 모드 켜기
        p = await ExpectAsync(s, 10, 305, "options 302 -> 305 (team)");
        Assert(p[4] == 0x40 && p[5] == 1, "305 teamMode=1");
        await SendFrameAsync(s, 10, [.. Req(303, 1), 2]); // 팀 2
        p = await ExpectAsync(s, 10, 306, "team -> 306");
        Assert(p[4] == 0 && U32At(p, 5) == 1 && p[9] == 2, "306 [slot][1][team]");

        // C→S 302 순서(pass 다음 max) → S→C 305 순서(max 다음 pass)로 재직렬화
        await SendFrameAsync(s, 10, [46, 1, 0, 0, 0x14, .. Pass16(cp949, "abc"), 3]);
        p = await ExpectAsync(s, 10, 305, "options 302 -> 305 (max+pass)");
        Assert(p[4] == 0x14 && p[5] == 3 && ReadCString(p, 6, 16, cp949) == "abc", "305 reorders max before pass");

        await SendFrameAsync(s, 10, Req(308));
        p = await ExpectAsync(s, 10, 313, "start alone -> 313");
        Assert(U32At(p, 4) == 0x12, "313 code 0x12 (need 2+ players)");

        await SendFrameAsync(s, 10, Req(300)); // 나가기
        await ExpectAsync(s, 10, 200, "leave -> 200 lobby");
        p = await ExpectAsync(s, 10, 201, "leave -> 201 refill users");
        Assert(p[4] == 0x02, "201 flag bit1 again");
        p = await ExpectAsync(s, 10, 204, "leave -> 204 rooms");
        Assert(p.Length == 5, "empty room removed");
        await ExpectAsync(s, 10, 210, "leave -> 210");
        Console.WriteLine("[PASS] 17. D1 lobby(201 bit1/204/210/chat), waitroom(300/304/303/308/305 reorder/306), start check(313), leave");
    }

    private static async Task RunDiceMultiTestAsync(NetworkStream s, Encoding cp949, GameRepository repo, WorldState world, TcpListener listener, int port)
    {
        await EnterAgentAsync(s, cp949, "/WorldMap/D1Region/D1_Ispin_1", "D1_Ispin_1");
        await ExpectAsync(s, 10, 200, "c1 200");
        await ExpectAsync(s, 10, 201, "c1 201");
        await ExpectAsync(s, 10, 204, "c1 204");
        await ExpectAsync(s, 10, 210, "c1 210");

        var accept2 = Task.Run(async () =>
        {
            var sc2 = await listener.AcceptTcpClientAsync();
            _ = Program.HandleClientAsync(sc2, repo, world);
        });
        using var cli2 = new TcpClient();
        await cli2.ConnectAsync(IPAddress.Loopback, port);
        using var s2 = cli2.GetStream();

        await LoginGuestAsync(s2);
        byte[] p;

        await EnterAgentAsync(s2, cp949, "/WorldMap/D1Region/D1_Ispin_1", "D1_Ispin_1");
        await ExpectAsync(s2, 10, 200, "c2 200");
        p = await ExpectAsync(s2, 10, 201, "c2 201");
        Assert(p.Length == 5 + 2 * 42, "c2 sees 2 lobby users");
        await ExpectAsync(s2, 10, 204, "c2 204");
        p = await ExpectAsync(s2, 10, 210, "c2 210");
        Assert(U32At(p, 4) == 2, "210 = 2");
        p = await ExpectAsync(s, 10, 202, "c1 gets 202 for c2");
        uint id2 = U32At(p, 4);
        Assert(ReadCString(p, 8, 17, cp949) == "test", "202 entry name");
        await ExpectMutedAsync(s2, world, "test", 10, [.. Req(202), .. cp949.GetBytes("금지\0")]);

        // 두 사람 가방에 카드 넣기 (대기실 덱은 가방의 class 3 항목에서 고른다)
        var cardRec = world.Catalog.AllCards.First();
        byte cardId = cardRec.ChrId; // 클라는 카드 키가 아니라 말 번호(+0x5B)를 보낸다
        Assert(cardId != 0 && cardId != (byte)cardRec.CardId, "card ChrId differs from card key");
        long av1 = repo.GetAvatars("newuser")[0].Id, av2 = repo.GetAvatars("test")[0].Id;
        repo.AddAvatarItem(av1, cardRec.Key, pos: 20, subType: 3);
        repo.AddAvatarItem(av2, cardRec.Key, pos: 20, subType: 3);

        // c1 비밀방 생성 → c2(로비)에게 203 + 205
        await SendFrameAsync(s, 10, D1Create(cp949, "멀티 주사위", 4, 0, 9, "pw"));
        await ExpectAsync(s, 10, 300, "c1 300");
        p = await ExpectAsync(s, 10, 304, "c1 304");
        Assert((p[5] & 1) == 1 && ReadCString(p, p.Length - 16, 16, cp949) == "pw", "304 private room carries pass16");
        await ExpectAsync(s, 10, 303, "c1 303");
        p = await ExpectAsync(s2, 10, 203, "c2 gets 203 (c1 left lobby list)");
        uint id1 = U32At(p, 4);
        p = await ExpectAsync(s2, 10, 205, "c2 gets 205 room add");
        byte roomNo = p[4];
        Assert(roomNo == 0 && (p[6] & 1) == 1 && p[7] == 4 && p[8] == 1 && ReadCString(p, 9, 40, cp949) == "멀티 주사위", "205 [no][b0][flags][max][cur][title]");

        await SendFrameAsync(s2, 10, [200, 0, 0, 0, roomNo]);
        p = await ExpectAsync(s2, 10, 208, "enter without pass -> 208");
        Assert(U32At(p, 4) == 6, "208 code 6 = ask password");
        await SendFrameAsync(s2, 10, [200, 0, 0, 0, roomNo, .. Pass16(cp949, "xx")]);
        p = await ExpectAsync(s2, 10, 208, "wrong pass -> 208");
        Assert(U32At(p, 4) == 7, "208 code 7 = wrong password");
        await SendFrameAsync(s2, 10, [200, 0, 0, 0, roomNo, .. Pass16(cp949, "pw")]);
        await ExpectAsync(s2, 10, 300, "c2 300");
        await ExpectAsync(s2, 10, 304, "c2 304");
        p = await ExpectAsync(s2, 10, 303, "c2 303");
        Assert(p[4] == 1 && p.Length == 5 + 2 * 44, "c2 mySlot=1, 2 slots");
        p = await ExpectAsync(s, 10, 301, "c1 gets 301");
        Assert(U32At(p, 4) == id2 && p[4 + 4 + 16 + 19] == 1, "301 [id][name16][col2 19][slot]");
        await ExpectMutedAsync(s2, world, "test", 10, [.. Req(304), .. cp949.GetBytes("금지\0")], [.. Req(305), .. Pass16(cp949, "newuser"), .. cp949.GetBytes("금지\0")]);
        await ExpectWhisperRefusedAsync(s2, world, "test", "newuser", 10, [.. Req(305), .. Pass16(cp949, "newuser"), .. cp949.GetBytes("거부\0")]);

        await SendFrameAsync(s, 10, Req(308));
        p = await ExpectAsync(s, 10, 313, "start with c2 not ready -> 313");
        Assert(U32At(p, 4) == 0x11, "313 code 0x11");

        // 카드 선택: 가방에 없는 카드는 거부(307 code12), 있는 카드는 306 sub2
        await SendFrameAsync(s2, 10, [.. Req(303, 2), 10, 0, 0, (byte)(cardId + 1)]);
        p = await ExpectAsync(s2, 10, 307, "card not owned -> 307");
        Assert(U32At(p, 4) == 12 && p[8] == 0, "307 [12][cardSlot]");
        foreach (var (cs, slot) in new[] { (s, 0), (s2, 1) })
        {
            await SendFrameAsync(cs, 10, [.. Req(303, 2), 10, 0, 0, cardId]);
            foreach (var rs in new[] { s, s2 })
            {
                p = await ExpectAsync(rs, 10, 306, "card -> 306 sub2");
                // 클라가 보낸 10 이 아니라 서버가 계산한 카드 소환 비용
                Assert(p[4] == slot && U32At(p, 5) == 2 && BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(9)) == Math.Max(0, (int)cardRec.Summon), "306 [slot][2][u16 server cost]");
            }
        }

        // 덱 비용: 클라 값과 무관하게 소유 카드로 계산하고 방 한도를 넘으면 거부
        var owned = new Dictionary<byte, int> { [5] = 112, [6] = 30 };
        Assert(Program.D1DeckCost([0, 0, 0, 0], 0, 5, owned) == 112, "deck cost = summon of added card");
        Assert(Program.D1DeckCost([5, 0, 0, 0], 1, 6, owned) == 142, "deck cost sums existing slots");
        Assert(Program.D1DeckCost([5, 6, 0, 0], 0, 0, owned) == 30, "removing a card lowers cost");
        Assert(Program.D1DeckCost([0, 0, 0, 0], 0, 7, owned) is null, "unowned card -> rejected");
        Assert(!Program.D1CostAllowed(2, 112) && Program.D1CostAllowed(3, 142) && Program.D1CostAllowed(9, 9999), "room limit x50, 9 = unlimited");
        await SendFrameAsync(s2, 10, Req(303, 0)); // 레디
        foreach (var rs in new[] { s, s2 }) { p = await ExpectAsync(rs, 10, 306, "ready -> 306"); Assert(p[4] == 1 && U32At(p, 5) == 0, "306 [1][0]"); }

        // 게임 시작: 방장 레디 보정(306) 후 312 [seed][참가자별 38B]
        await SendFrameAsync(s, 10, Req(308));
        uint seed = 0;
        foreach (var rs in new[] { s, s2 })
        {
            p = await ExpectAsync(rs, 10, 306, "host auto-ready 306");
            Assert(p[4] == 0 && U32At(p, 5) == 0, "306 [hostSlot][0]");
            p = await ExpectAsync(rs, 10, 312, "game start 312");
            Assert(p.Length == 8 + 2 * 38 && p[8] == cardId && p[8 + 38] == cardId, "312 [seed] + 2 x 38B {card[4], chr, pad, look32}");
            if (seed == 0) seed = U32At(p, 4); else Assert(U32At(p, 4) == seed, "same seed for all players");
        }

        // 배리어: 전원 도착해야 3003
        await SendFrameAsync(s, 10, Req(3004, 12, 8));
        await SendFrameAsync(s2, 10, Req(3014)); // keepalive (무시)
        await SendFrameAsync(s2, 10, Req(3004, 12, 8));
        foreach (var rs in new[] { s, s2 }) await ExpectAsync(rs, 10, 3003, "barrier released -> 3003");

        // 입력 대기 시간 초과: 서버가 3006(자동 진행)을 보내야 클라가 자동 굴림을 한다
        await Program.TickD1Async(world, DateTimeOffset.UtcNow);
        await Program.TickD1Async(world, DateTimeOffset.UtcNow.AddSeconds(Program.D1InputTimeoutSec + 5));
        foreach (var rs in new[] { s, s2 }) { p = await ExpectAsync(rs, 10, 3006, "input timeout -> 3006"); Assert(p.Length == 4, "3006 has no data"); }

        // lockstep 중계: 보낸 사람 포함 전원
        await SendFrameAsync(s2, 10, Req(2000));
        foreach (var rs in new[] { s, s2 }) { p = await ExpectAsync(rs, 10, 2000, "relay 2000"); Assert(p.Length == 4, "2000 relayed as-is"); }
        await SendFrameAsync(s, 10, Req(4011, 0x138E, 0x41414141, 0x10000)); // 받는 클라의 임의 주소에 쓰는 값: 아무에게도 가지 않아야 한다
        await SendFrameAsync(s2, 10, Req(4011, 0x7D2, 0, 5));                 // 남의 번호로 보낸 것
        await SendFrameAsync(s, 10, Req(4011, 0x7D2, 0, 5));
        foreach (var rs in new[] { s, s2 }) { p = await ExpectAsync(rs, 10, 4011, "relay 4011"); Assert(U32At(p, 12) == 5, "4011 payload intact"); }

        await ExpectMutedAsync(s2, world, "test", 10, [.. Req(5003), .. cp949.GetBytes("금지\0")], [.. Req(5004), .. cp949.GetBytes("금지\0")]);
        await Program.SendOwnLineAsync(world.Sessions[(int)id1], "[기사단] 단원", world); // 단원 대화. 본인에게만 간다
        p = await ExpectAsync(s, 10, 5003, "guild line in game");
        Assert(U32At(p, 4) == id1 && p[8] == 1 && ReadCString(p, 9, 64, cp949) == "[기사단] 단원", "guild line in game layout");
        await SendFrameAsync(s, 10, [0x8B, 0x13, 0, 0, .. cp949.GetBytes("주사위 굴려!\0")]);
        foreach (var rs in new[] { s, s2 }) { p = await ExpectAsync(rs, 10, 5003, "game chat 5003"); Assert(U32At(p, 4) == id1 && p[8] == 1 && ReadCString(p, 9, 64, cp949) == "주사위 굴려!", "5003 [sid][color 1][text]"); }
        // 게임 창은 / 로 시작하는 글을 보내지 않으므로 ! 로 쓴다. 다른 사람에게는 가지 않는다
        async Task<string> InGameAsync(string text, int lines)
        {
            await SendFrameAsync(s2, 10, [.. Req(5003), .. cp949.GetBytes(text + "\0")]);
            var said = new List<string>();
            for (int i = 0; i < lines; i++) { var d = await ExpectAsync(s2, 10, 5003, text); said.Add(ReadCString(d, 9, 99, cp949)); }
            return string.Join("\n", said);
        }
        Assert(await InGameAsync("!순위", 1) == "[순위] 아직 사람과 끝까지 한 판이 없습니다." && (await InGameAsync(" !도움말", 10)).Contains("\n!임무 , !도전 , !레벨 : "), "! commands during a game");
        await SendFrameAsync(s2, 10, [.. Req(5003), .. cp949.GetBytes("!신고\0")]);
        var (noticeCh, notice) = await RecvFrameAsync(s2);
        Assert(noticeCh == 1 && U32At(notice, 4) == 3 && NoticeBody(notice, cp949).StartsWith("/신고 이름 내용"), "!신고 during a game");
        await SendFrameAsync(s2, 10, [.. Req(5003), .. cp949.GetBytes("!레벨\0")]);
        (noticeCh, notice) = await RecvFrameAsync(s2);
        Assert(noticeCh == 1 && U32At(notice, 4) == 3 && NoticeBody(notice, cp949).StartsWith("레벨 "), "!레벨 during a game");
        await SendFrameAsync(s2, 10, [.. Req(5003), .. cp949.GetBytes("!쿠폰 ABCD\0")]);
        (noticeCh, notice) = await RecvFrameAsync(s2);
        Assert(noticeCh == 1 && U32At(notice, 4) == 3 && NoticeBody(notice, cp949).StartsWith("없는 쿠폰"), "!쿠폰 during a game");
        await SendFrameAsync(s2, 10, [.. Req(5003), .. cp949.GetBytes("!기사단\0")]);
        (noticeCh, notice) = await RecvFrameAsync(s2);
        Assert(noticeCh == 1 && U32At(notice, 4) == 3 && NoticeBody(notice, cp949).StartsWith("기사단에 들어"), "!기사단 during a game");
        await SendFrameAsync(s2, 10, [.. Req(5003), .. cp949.GetBytes("!운영자\0")]);
        (noticeCh, notice) = await RecvFrameAsync(s2);
        Assert(noticeCh == 1 && U32At(notice, 4) == 3 && NoticeBody(notice, cp949).StartsWith("운영자만"), "!운영자 during a game");
        Assert(await InGameAsync("!안녕", 1) == "!안녕", "other words with ! are chat");
        await ExpectAsync(s, 10, 5003, "only the chat line reaches the other player");

        await SendFrameAsync(s, 10, Req(3001));
        await SendFrameAsync(s2, 10, Req(3002));
        foreach (var rs in new[] { s, s2 }) { p = await ExpectAsync(rs, 10, 3000, "vote -> 3000"); Assert(U32At(p, 4) == 5, "any 'no' -> rejected with 5 (0 would hang the dialog)"); }
        await SendFrameAsync(s, 10, Req(3001));
        await SendFrameAsync(s2, 10, Req(3001));
        foreach (var rs in new[] { s, s2 }) { p = await ExpectAsync(rs, 10, 3000, "vote -> 3000"); Assert(U32At(p, 4) == 4, "unanimous -> passed (4)"); }

        // 결과 배리어(0xBC1) → 3003 → 3013 [elapsed][numPlayers]
        // 결과 = 플레이어당 5B {등급 'A', 자기 진행률, 팀 진행률, 전투 수, 승수}
        var previousFp = world.D1WinFp;
        world.D1WinFp = ServerSettings.DefaultD1WinFp;
        var shortGameWinner = repo.GetAvatars("newuser")[0];
        byte[] result = [0xC1, 0x0B, 0, 0, (byte)'A', 100, 0, 3, 2, (byte)'A', 40, 0, 3, 1];
        byte[] forged = [0xC1, 0x0B, 0, 0, (byte)'A', 100, 0, 3, 2, (byte)'A', 100, 0, 3, 1]; // 두 번째 참가자가 자기 진행률을 올려 먼저 보낸다
        await SendFrameAsync(s2, 10, forged);
        await SendFrameAsync(s, 10, result);
        foreach (var rs in new[] { s, s2 })
        {
            await ExpectAsync(rs, 10, 3003, "result barrier 3003");
            p = await ExpectAsync(rs, 10, 3013, "game over 3013");
            Assert(U32At(p, 4) >= 1 && U32At(p, 8) == 2, "3013 [elapsedSec][2]");
        }

        // 게임 창 닫힘(0xBC4) → 314 [totalGP][u16]
        foreach (var (rs, acc) in new[] { (s, "newuser"), (s2, "test") })
        {
            await SendFrameAsync(rs, 10, Req(3012));
            p = await ExpectAsync(rs, 10, 314, "game window closed -> 314");
            var avNow = repo.GetAvatars(acc)[0];
            if (acc == "newuser")
                Assert(avNow.Gp == shortGameWinner.Gp && avNow.Fp == shortGameWinner.Fp, "short game pays neither GP nor FP");
            Assert(U32At(p, 4) == avNow.Gp && p.Length == 10 && BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(8)) == avNow.Fp, "314 [totalGP][totalFP] (client overwrites both)");
        }
        Assert(world.D1.Town("D1_Ispin_1")[roomNo].Results is { Length: 10 } settled && settled[1] == 100 && settled[6] == 40,
            "3009 compared: a player cannot raise their own progress");
        Assert(world.Monitoring.Recent().Game.Any(x => x.Reason == "주잔 결과 불일치"), "result mismatch reported to the operator");
        byte[] honest = [(byte)'A', 100, 0, 3, 2, (byte)'A', 40, 0, 3, 1], cheat = [(byte)'A', 40, 0, 3, 2, (byte)'A', 100, 0, 9, 9];
        byte[] otherBattles = [(byte)'B', 100, 0, 1, 1, (byte)'A', 40, 0, 1, 0];
        Assert(Program.D1AgreeResults([cheat, honest, otherBattles]) is { } major && major[1] == 100 && major[6] == 40, "majority result wins");
        Assert(Program.D1AgreeResults([cheat, honest]) is { } low && low[1] == 40 && low[6] == 40, "no majority -> lowest progress");
        Assert(Program.D1AgreeResults([cheat, null]) is null && Program.D1AgreeResults([null]) is null, "missing report without majority -> no reward");
        Assert(ReferenceEquals(Program.D1AgreeResults([honest]), honest), "single human result is used as sent");

        // GP 식(클라 결과창과 동일): 맵 197 보너스 20, 2인
        Assert(Program.D1MinSeconds(2) == 180 && Program.D1MinSeconds(3) == 240 && Program.D1MinSeconds(5) == 420 && Program.D1MinSeconds(1) == 180, "GP time threshold = floor(n x 1.5) min");
        byte[] res2 = [(byte)'A', 100, 0, 3, 2, (byte)'A', 40, 0, 3, 1];
        Assert(Program.D1ComputeGp(res2, 0, 2, 200, 197, false, [0, 0], true) == 24, "winner GP = bonus + n^2");
        Assert(Program.D1ComputeGp(res2, 1, 2, 200, 197, false, [0, 0], true) == 8, "loser GP = ((prog x bonus)/100 + n^2) x 2/3");
        Assert(Program.D1ComputeGp(res2, 0, 2, 100, 197, false, [0, 0], true) == 0 && Program.D1ComputeGp(res2, 0, 2, 200, 197, false, [0, 0], false) == 0, "no GP under time threshold or after leaving");
        var room = world.D1.Town("D1_Ispin_1")[roomNo];
        world.D1WinFp = previousFp;
        await WaitUntilAsync(() => !room.Playing, "room back to waiting");
        Assert(room.Slots.Where(x => x is not null).All(x => !x!.Ready), "ready cleared");

        await RunTeamRematchAsync(s, s2, room, repo, world);
        cli2.Close();
        await accept2;
        p = await ExpectAsync(s, 10, 302, "c1 gets 302 when c2 disconnects");
        Assert(U32At(p, 4) == id2 && U32At(p, 8) == 1 && U32At(p, 12) == 0, "302 [id][slot][newHostSlot]");
        Console.WriteLine("[PASS] 20. D1 two players: private room, 208 codes, deck(306/307), start(312), barrier(3003), relay, vote, result(3013), return(314), leave(302)");
    }

    private static async Task RunTeamRematchAsync(NetworkStream host, NetworkStream guest, D1Room room,
        GameRepository repo, WorldState world)
    {
        var clients = new[] { host, guest };
        async Task Broadcast(NetworkStream sender, byte[] request, uint op)
        {
            await SendFrameAsync(sender, 10, request);
            foreach (var client in clients) await ExpectAsync(client, 10, op, "team rematch");
        }

        await Broadcast(host, [.. Req(304), .. Encoding.GetEncoding(949).GetBytes("/랜덤맵\0")], 305);
        Assert(Program.D1Maps.Any(m => m.Id == room.MapId && m.Level == room.Level), "random map remains in difficulty");
        Assert(Program.D1Maps.Select(m => (uint)m.Id).ToHashSet().SetEquals(ServerConfig.DefaultD1MapBonuses.Keys),
            "all 25 maps have GP rules");
        await Broadcast(host, [.. Req(302), 0x60, 197, 0, 1], 305);
        await Broadcast(host, [.. Req(303, 1), 1], 306);
        await Broadcast(guest, [.. Req(303, 1), 2], 306);
        await Broadcast(guest, Req(303, 0), 306);
        await Broadcast(host, Req(308), 306);
        var start = await ExpectAsync(host, 10, 312, "team start");
        var guestStart = await ExpectAsync(guest, 10, 312, "team start");
        Assert(start.SequenceEqual(guestStart), "identical team start");
        Assert(room.TeamAtStart is [1, 2], "two teams");
        var previousFp = world.D1WinFp;
        world.D1WinFp = 7;
        var before = room.Players.Select(player => repo.GetAvatars(player.AccountId!)[0]).ToArray();
        // 이긴 사람은 이 판(경험치 40)으로 레벨이 오르게 맞춘다
        long exp = repo.GetLevel(before[0].Id)!.Value.Exp;
        Assert(before[0].Level == 1 && repo.AddExp(before[0].Id, (int)(70 - exp), world.Tuning) is null, "level 1 before the game");
        long guestExp = repo.GetLevel(before[1].Id)!.Value.Exp;
        // 실제 대기 대신 테스트 방의 시작 시각만 조정한다.
        room.StartedAt = DateTimeOffset.UtcNow.AddSeconds(-181);
        await SendFrameAsync(host, 10, [.. Req(302), 0x60, 1, 0, 0]);
        await SendFrameAsync(host, 10, [.. Req(303, 1), 2]);
        await SendFrameAsync(host, 10, [.. Req(306), .. Pass16(Encoding.ASCII, "test")]);
        await SendFrameAsync(host, 10, Req(3004, 17, 0));
        await Broadcast(guest, Req(3004, 17, 0), 3003);
        Assert(room.TeamMode == 1 && room.MapId == 197 && room.Slots[0]!.Team == 1 && room.Cur == 2, "match locked");
        await Program.TickD1Async(world, DateTimeOffset.UtcNow);
        var sync = await ExpectAsync(host, 10, 3015, "clock sync");
        var otherSync = await ExpectAsync(guest, 10, 3015, "guest clock sync");
        Assert(sync.Length == 8 && sync.SequenceEqual(otherSync), "same server clock for all players");
        await Program.TickD1Async(world, DateTimeOffset.UtcNow);

        // 팀 진행률은 100/40이다. 개인 진행률을 잘못 쓰면 보상이 달라진다.
        byte[] result = [.. Req(3009), (byte)'A', 65, 100, 3, 2, (byte)'B', 20, 40, 3, 1];
        await SendFrameAsync(host, 10, result);
        await Broadcast(guest, result, 3003);
        foreach (var client in clients)
            Assert(U32At(await ExpectAsync(client, 10, 3013, "team finish"), 4) >= 180, "eligible game");
        // 팀전에서 결과가 한 번 더 도착해도 3013과 보상은 한 번만 보낸다.
        await SendFrameAsync(host, 10, result);
        await Broadcast(guest, result, 3003);
        for (int i = 0; i < clients.Length; i++)
        {
            await SendFrameAsync(clients[i], 10, Req(3012));
            var totals = await ExpectAsync(clients[i], 10, 314, "team totals");
            var after = repo.GetAvatars(before[i].AccountId)[0];
            uint levelGp = i == 0 ? 200u : 0;
            Assert(repo.GetLevel(after.Id) == (i == 0 ? (2, 10) : (before[1].Level, guestExp + 20)), $"game exp and level: {repo.GetLevel(after.Id)}, guest had {before[1].Level}/{guestExp}");
            Assert(after.Gp == before[i].Gp + (i == 0 ? 24 : 8) + levelGp && after.Fp == before[i].Fp + (i == 0 ? 7 : 0),
                "team progress GP and win FP");
            Assert(U32At(totals, 4) == after.Gp && U16At(totals, 8) == after.Fp, "team balances match DB");
            var push = await ExpectAsync(clients[i], 1, 0, "game GP notification");
            Assert(push.Length == 16 && U32At(push, 4) == 6 && U32At(push, 12) == after.Gp - before[i].Gp - levelGp,
                "notification matches actual game GP");
            if (i == 0)
            {
                push = await ExpectAsync(clients[i], 1, 0, "level notice");
                Assert(U32At(push, 4) == 3 && ReadCString(push, 10 + push[8], 99, Encoding.GetEncoding(949)) == "2레벨이 되었습니다. 보상으로 200 GP를 받았습니다.", "level up told after the game");
            }
            await SendFrameAsync(clients[i], 10, [.. Req(304), .. Encoding.GetEncoding(949).GetBytes("/레벨\0")]);
            push = await ExpectAsync(clients[i], 1, 0, "/레벨 answer");
            Assert(U32At(push, 4) == 3 && ReadCString(push, 10 + push[8], 99, Encoding.GetEncoding(949)).StartsWith(i == 0 ? "레벨 2, 경험치 10 / 200." : $"레벨 {before[1].Level}, 경험치 {guestExp + 20} / "), "/레벨 in the waiting room");
            await SendFrameAsync(clients[i], 10, Req(3012));
            await SendFrameAsync(clients[i], 10, Req(309));
            await ExpectAsync(clients[i], 10, 308, "duplicate return ignored");
            var again = repo.GetAvatars(before[i].AccountId)[0];
            Assert(again.Gp == after.Gp && again.Fp == after.Fp, "return pays only once");
        }
        world.D1WinFp = previousFp;
        // 앞의 짧은 판은 세지 않고 이 판만 한 번 센다. /전적 의 답은 본인에게만 간다
        var ranks = repo.DiceRanks(null);
        Assert(ranks is [{ Rank: 1, Wins: 1, Losses: 0, Leaves: 0 }, { Rank: 2, Wins: 0, Losses: 1 }] && ranks[0].AvatarId == before[0].Id && ranks[1].AvatarId == before[1].Id, "one counted game");
        await SendFrameAsync(guest, 10, [.. Req(304), .. Encoding.GetEncoding(949).GetBytes("/전적\0")]);
        Assert(ReadCString(await ExpectAsync(guest, 10, 308, "record"), 8, 99, Encoding.GetEncoding(949)) == $"[전적] {before[1].Name}: 0승 1패 (승률 0%), 2위", "/전적 in the waiting room");
        await ExpectAsync(guest, 10, 308, "record this month");
        await Broadcast(host, [.. Req(302), 0x40, 0], 305);
        Console.WriteLine("[PASS] 20c. Team rematch: locked settings, GP/FP totals and duplicate return");
    }

    /// <summary>20b. 방장 혼자 남은 대기실에서 /봇 추가·빼기, 봇과 게임 시작, 봇 차례에 3006.</summary>
    private static async Task RunDiceBotTestAsync(NetworkStream s, Encoding cp949, WorldState world)
    {
        byte[] Chat(string t) => [48, 1, 0, 0, .. cp949.GetBytes(t + "\0")];
        Assert(Program.D1BotCommand("/봇 추가") == true && Program.D1BotCommand(" /봇  빼기 ") == false && Program.D1BotCommand("/봇") is null && Program.D1BotCommand("봇 추가") is null, "bot command parse");
        var room = world.D1.Town("D1_Ispin_1").Values.Single();

        await SendFrameAsync(s, 10, Chat("/봇 추가"));
        var p = await ExpectAsync(s, 10, 301, "/봇 추가 -> 301 join");
        uint botId = U32At(p, 4);
        Assert(botId > 0x40000000 && ReadCString(p, 8, 16, cp949) == "컴퓨터1" && ReadCString(p, 24, 19, cp949) == "컴퓨터1" && p[43] == 1, "301 [botId][컴퓨터1][컴퓨터1][slot 1]");
        p = await ExpectAsync(s, 10, 306, "bot ready 306");
        Assert(p[4] == 1 && U32At(p, 5) == 0, "306 [1][0] bot is ready");
        await ExpectAsync(s, 10, 306, "bot summon cost");

        await SendFrameAsync(s, 10, Chat("/봇 빼기"));
        p = await ExpectAsync(s, 10, 302, "/봇 빼기 -> 302 leave");
        Assert(U32At(p, 4) == botId && U32At(p, 8) == 1 && U32At(p, 12) == 0, "302 [botId][slot 1][host 0]");
        await SendFrameAsync(s, 10, Chat("/봇 빼기"));
        p = await ExpectAsync(s, 10, 308, "no bot -> notice 308");
        Assert(ReadCString(p, 8, 64, cp949) == "뺄 봇이 없습니다.", "notice text");

        // 자동 난이도: 봇 덱을 사람의 소환 수치에 맞추고, 사람 덱이 바뀔 때만 다시 고른다
        var human = room.Slots[0]!;
        ushort oldCost = human.Cost;
        Assert(ServerConfig.From(new()).D1BotDifficulty == ServerConfig.D1BotAuto && world.D1BotDifficulty == ServerConfig.D1BotAuto, "bots match people by default");
        human.Cost = 200;
        await SendFrameAsync(s, 10, Chat("/봇 추가"));
        await ExpectAsync(s, 10, 301, "auto bot joins");
        await ExpectAsync(s, 10, 306, "auto bot ready");
        await ExpectAsync(s, 10, 306, "auto bot cost");
        var auto = room.Slots[1]!;
        Assert(auto.Cost is >= 180 and <= 200 && auto.MatchedCost == 200, "auto bot matches the human deck cost");
        human.Cost = 460; // 설정한 목표(400)보다 높아도 사람을 따라간다
        await Program.D1MatchBotsAsync(room, world);
        p = await ExpectAsync(s, 10, 306, "auto bot deck follows the human");
        Assert(p[4] == 1 && U32At(p, 5) == 2 && U16At(p, 9) == auto.Cost && auto.Cost is > 400 and <= 460, "306 [bot][2][new cost]");
        await Program.D1MatchBotsAsync(room, world); // 그대로면 아무것도 보내지 않는다(다음 프레임이 302)
        human.Cost = 0;
        await Program.D1MatchBotsAsync(room, world);
        await SendFrameAsync(s, 10, Chat("/봇 빼기"));
        await ExpectAsync(s, 10, 302, "auto bot leaves without another deck change");
        (world.D1BotDifficulty, human.Cost) = (2, oldCost); // 아래는 카드 네 장을 채운 봇으로 본다

        await SendFrameAsync(s, 10, Chat("/봇 추가"));
        p = await ExpectAsync(s, 10, 301, "bot re-added");
        botId = U32At(p, 4);
        await ExpectAsync(s, 10, 306, "bot ready again");
        await ExpectAsync(s, 10, 306, "bot summon cost again");

        // 방장 + 봇 = 2인 게임. 봇은 배리어를 보내지 않으므로 활성 참가자는 방장뿐
        await SendFrameAsync(s, 10, Req(308));
        await ExpectAsync(s, 10, 306, "host auto-ready");
        p = await ExpectAsync(s, 10, 312, "start with bot -> 312");
        var botCards = room.Slots[1]!.Cards;
        Assert(p.Length == 8 + 2 * 38 && botCards.All(id => id != 0) && p.AsSpan(8 + 38, 4).SequenceEqual(botCards), "312 has 2 players and the unlimited bot's own four cards");
        Assert(room.Playing && room.Active.Count == 1 && room.Players[1].IsBot, "bot is a player but not in the barrier set");

        var firstMatch = p;
        var avatarBeforeLeaving = room.Players[0].Avatar!;
        await SendFrameAsync(s, 10, Req(3004, 12, 8));
        await ExpectAsync(s, 10, 3003, "loading barrier before closing the window");
        await SendFrameAsync(s, 10, Req(5001));
        await SendFrameAsync(s, 10, Req(3012));
        await ExpectAsync(s, 10, 314, "closing during loading returns to the waiting room");

        await SendFrameAsync(s, 10, Req(308));
        await ExpectAsync(s, 10, 306, "host auto-ready after closing during loading");
        p = await ExpectAsync(s, 10, 312, "restart after closing during loading");
        Assert(p.AsSpan(8).SequenceEqual(firstMatch.AsSpan(8)), "loading cancellation preserves both decks and appearances");

        await SendFrameAsync(s, 10, Req(3004, 0x11, 0));
        await ExpectAsync(s, 10, 3003, "first turn barrier before early exit");
        await SendFrameAsync(s, 10, Req(5001));
        await SendFrameAsync(s, 10, Req(3012));
        p = await ExpectAsync(s, 10, 314, "early exit returns to the waiting room");
        Assert(U32At(p, 4) == avatarBeforeLeaving.Gp &&
            BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(8)) == avatarBeforeLeaving.Fp, "early exit does not award GP or FP");

        await SendFrameAsync(s, 10, Req(308));
        await ExpectAsync(s, 10, 306, "host auto-ready again");
        p = await ExpectAsync(s, 10, 312, "immediate restart with the same bot");
        Assert(p.AsSpan(8).SequenceEqual(firstMatch.AsSpan(8)), "restart preserves participant order, decks, and appearances");
        Assert(room.Playing && room.Active.Count == 1 && room.Returned.Count == 0 &&
            room.NextSyncMs is null, "restart resets prior game return and clock state");

        // 차례가 봇(gameIdx 1)일 때 배리어가 풀리면 잠시 뒤 3006
        await SendFrameAsync(s, 10, Req(3004, 7, 1));
        await ExpectAsync(s, 10, 3003, "barrier (bot turn) -> 3003");
        await Program.TickD1Async(world, DateTimeOffset.UtcNow);
        await Program.TickD1Async(world, DateTimeOffset.UtcNow + Program.D1BotDelay + TimeSpan.FromSeconds(1));
        await ExpectAsync(s, 10, 3006, "bot turn -> 3006 auto");

        // 전투의 방어 굴림은 3004 [2][방어자] 다(41010B26). 사람이 봇을 공격하면 방어자인 봇이 곧바로 굴린다
        await SendFrameAsync(s, 10, Req(3004, 2, 1));
        await ExpectAsync(s, 10, 3003, "barrier (bot defends) -> 3003");
        await Program.TickD1Async(world, DateTimeOffset.UtcNow + Program.D1BotDelay + TimeSpan.FromSeconds(1));
        await ExpectAsync(s, 10, 3006, "bot defence -> 3006 auto");

        // 봇 차례의 콤비·파티 투표(kind 3)는 사람이 답할 때까지 기다린다 (다음 프레임이 곧바로 투표 결과여야 한다)
        await SendFrameAsync(s, 10, Req(3004, 3, 1));
        await ExpectAsync(s, 10, 3003, "barrier (vote on bot turn) -> 3003");
        await Program.TickD1Async(world, DateTimeOffset.UtcNow + Program.D1BotDelay + TimeSpan.FromSeconds(1));
        await SendFrameAsync(s, 10, Req(3002));
        p = await ExpectAsync(s, 10, 3000, "bot does not close the vote window");
        Assert(U32At(p, 4) == 5, "the human's refusal counts");
        await SendFrameAsync(s, 10, Req(3004, 3, 1));
        await ExpectAsync(s, 10, 3003, "barrier (unanswered vote) -> 3003");
        await Program.TickD1Async(world, DateTimeOffset.UtcNow.AddSeconds(Program.D1InputTimeoutSec + 1));
        await ExpectAsync(s, 10, 3006, "unanswered vote closes at the usual timeout");

        // 사람 차례(gameIdx 0)면 봇 자동 진행이 없다 (다음 프레임이 곧바로 2000 중계여야 한다)
        await SendFrameAsync(s, 10, Req(3004, 7, 0));
        await ExpectAsync(s, 10, 3003, "barrier (human turn) -> 3003");
        await Program.TickD1Async(world, DateTimeOffset.UtcNow + Program.D1BotDelay + TimeSpan.FromSeconds(1));
        await SendFrameAsync(s, 10, Req(2000));
        await ExpectAsync(s, 10, 2000, "human roll relayed, no bot 3006");

        // 시작 손패: MSVC rand 의 알려진 값(seed 1 → 41, 18467, 6334)과 CRD.pak 의 비중으로 손으로 구한 카드
        var items = DiceItems.Load(ServerConfig.Load().ClientDir, cp949);
        Assert(items.Count == 21 && items.Sum(c => c.Weight) == 64 && items[7] is { Name: "어빌리티 25", Type: 8 }, "item cards from CRD.pak");
        Assert(DiceItems.DealStartingHands(1, 2, items) is [[13, 1, 9], { Count: 3 }], "starting hand matches the client's deal");
        // 2026-12-25 실제 게임 화면에서 본 손패(seed 153921984, 아래부터)와 봇이 쓴 카드(1번 어빌리티 25)
        Assert(DiceItems.DealStartingHands(153921984, 2, items).Select(h => string.Join(",", h.Select(c => items[c].Name)))
            .SequenceEqual(["여신의 신발,어빌리티 50 감소,아마겟돈", "지혜의반지,어빌리티 25,4칸 전후진"]), "starting hands match a real game");
        Assert(DiceItems.DealStartingHands(1, 1, []) is [{ Count: 0 }] && DiceItems.Load("Z:/none", cp949).Count == 0, "no item file -> no hands");
        Assert(room.BotHands is [{ Count: 0 }, _], "only bots have tracked hands");

        // 봇 아이템: 차례 시작에서 4006 → 모두 3005 → 3006
        var (oldItems, oldCards, oldChance) = (world.D1BotItems, world.DiceItemCards, Program.D1BotItemChance);
        (world.D1BotItems, world.DiceItemCards, Program.D1BotItemChance) = (true, items, 1.0);
        async Task TurnAsync(uint kind, uint idx)
        {
            await SendFrameAsync(s, 10, Req(3004, kind, idx));
            await ExpectAsync(s, 10, 3003, $"barrier kind {kind} turn {idx}");
            if (room.NextSyncMs is not null) room.NextSyncMs = long.MaxValue; // 3015 가 끼어들지 않게
            await Program.TickD1Async(world, DateTimeOffset.UtcNow + Program.D1BotDelay + TimeSpan.FromSeconds(1));
        }
        room.BotHands = [[], [0, 7, 13, 18]]; // 전투용, 어빌리티 +25, 저주, 상대 -25
        await TurnAsync(0x11, 1);
        await ExpectAsync(s, 10, 3006, "no item before the first turn has passed");
        await TurnAsync(0x11, 0);
        await TurnAsync(0x11, 1);
        p = await ExpectAsync(s, 10, 4006, "bot uses an item");
        Assert(p.Length == 12 && U32At(p, 4) == 1 && U32At(p, 8) == 1 && room.BotHands[1] is [0, 13, 18], "4006 [bot][hand 1], later cards shift");
        await SendFrameAsync(s, 10, Req(3005, 1));
        await ExpectAsync(s, 10, 3003, "item effect barrier");
        await Program.TickD1Async(world, DateTimeOffset.UtcNow + Program.D1BotDelay + TimeSpan.FromSeconds(1));
        await ExpectAsync(s, 10, 3006, "bot rolls after the item, one item per turn");
        await TurnAsync(7, 1);
        await ExpectAsync(s, 10, 3006, "no item at a choice");
        await TurnAsync(0x11, 1);
        p = await ExpectAsync(s, 10, 4006, "second item");
        Assert(U32At(p, 8) == 2 && room.BotHands[1] is [0, 13], "4006 [bot][hand 2]");
        await SendFrameAsync(s, 10, Req(3005, 1));
        await ExpectAsync(s, 10, 3003, "second item barrier");
        await TurnAsync(0x11, 1);
        await ExpectAsync(s, 10, 3006, "no usable card left");
        await SendFrameAsync(s, 10, Req(3005, 0));
        await ExpectAsync(s, 10, 3003, "human item barrier");
        await Program.TickD1Async(world, DateTimeOffset.UtcNow + Program.D1BotDelay + TimeSpan.FromSeconds(1));
        (world.D1BotItems, world.DiceItemCards, Program.D1BotItemChance) = (oldItems, oldCards, oldChance);

        await SendFrameAsync(s, 10, Chat("/봇 빼기"));
        p = await ExpectAsync(s, 10, 308, "bot change during game refused");
        Assert(ReadCString(p, 8, 64, cp949).StartsWith("게임 중에는"), "playing notice");

        // 결과 → 게임 창 닫기: 봇은 돌아오지 않아도 방이 대기 상태로 돌아간다
        await SendFrameAsync(s, 10, [0xC1, 0x0B, 0, 0, (byte)'A', 100, 0, 1, 1, (byte)'B', 50, 0, 1, 0]);
        await ExpectAsync(s, 10, 3003, "result barrier");
        await ExpectAsync(s, 10, 3013, "game over");
        await SendFrameAsync(s, 10, Req(3012));
        await ExpectAsync(s, 10, 314, "returned -> 314");
        await WaitUntilAsync(() => !room.Playing, "room waiting again with bot inside");

        // 방장이 나가면 봇만 남은 방은 닫힌다
        await SendFrameAsync(s, 10, Req(300));
        await ExpectAsync(s, 10, 200, "leave -> lobby");
        await ExpectAsync(s, 10, 201, "lobby users");
        p = await ExpectAsync(s, 10, 204, "lobby rooms");
        Assert(p.Length == 5 && world.D1.Town("D1_Ispin_1").IsEmpty, "room with only bots removed");
        await ExpectAsync(s, 10, 210, "lobby count");
        Console.WriteLine("[PASS] 20b. D1 bot: /봇 추가·빼기(301/306/302), start with bot(312), bot turn -> 3006, human turn untouched, room closes without humans");
    }
}
