using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

/// <summary>사무실 회원 검색·내 정보 수정(Ch1 op1/2/3/5), 강제 로그인(Ch1 op2 + 푸시 2), 구 카드 이전 시험.</summary>
public static partial class SelfTest
{
    private static byte[] Ch1Req(uint op, byte[] body)
    {
        var b = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(b, 0x0FF1CE);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), op);
        body.CopyTo(b, 8);
        return b;
    }

    /// <summary>클라 파서와 같은 순서로 회원정보 레코드를 걸어 필드 오프셋을 구한다(키 = mask 비트, 0 = 끝).</summary>
    private static Dictionary<uint, int> ParseMemberRecord(byte[] p, int start, bool edit)
    {
        uint mask = U32At(p, start);
        int o = start + 4;
        var d = new Dictionary<uint, int>();
        void F(uint bit, int size) { if ((mask & bit) != 0) { d[bit] = o; o += size; } }
        F(0x00020000, 16); F(0x00040000, 12);
        if (!edit) F(0x00200000, 4);
        F(0x00080000, 8); F(0x00010000, 4);
        if ((mask & 3) != 0) { d[1] = o; o += 5; }
        F(0x00400000, 1); F(0x00100000, 1); F(0x00800000, 1);
        F(0x01000000, edit ? 0x74 : 0x70);
        F(0x04, 8); F(0x08, 64); F(0x10, 2); F(0x20, 2); F(0x40, 36); F(0x80, 128);
        F(0x02000000, 0x78);
        F(0x0800, 4); F(0x0400, 4); F(0x0200, 4); F(0x0100, 4);
        if ((mask & 0x04000000) != 0) { d[0x04000000] = o; o += 1 + p[o] * 52; }
        d[0] = o;
        return d;
    }

    private static async Task RunOfficeTestsAsync(NetworkStream s, Encoding cp949, GameRepository repo, WorldState world, TcpListener listener, int port)
    {
        byte[] Id16(string id, int extra) { var b = new byte[16 + extra]; cp949.GetBytes(id).CopyTo(b, 0); return b; }

        // ── 회원 검색 op2 [id16][1] ──
        var q = Id16("test", 1); q[16] = 1;
        await SendFrameAsync(s, 3, Ch1Req(2, q));
        var (ch, p) = await RecvFrameAsync(s);
        Assert(ch == 3 && U32At(p, 0) == 0x0FF1CE && U32At(p, 4) == 0, "Office search (Ch3) -> code 0");
        var f = ParseMemberRecord(p, 8, edit: false);
        Assert(f[0] == p.Length, "search record length matches its mask");
        Assert(ReadCString(p, f[0x20000], 16, cp949) == "test" && ReadCString(p, f[0x40000], 12, cp949) == "테스터", "search record ID/name");
        Assert(f.ContainsKey(0x200000) && U32At(p, f[0x200000]) > 1_000_000_000, "search record join date (time_t)");
        Assert(f.ContainsKey(0x800) && f.ContainsKey(0x200) && U32At(p, f[0x200]) >= 1, "search record last login + login count");
        int al = f[0x04000000];
        Assert(p[al] == 1 && ReadCString(p, al + 2, 19, cp949) == "test", "search record avatar list (52B entries)");
        Assert(!f.ContainsKey(0x02000000) && !f.ContainsKey(0x80000), "search record hides hint/SSN");

        var qn = Id16("nobody", 1); qn[16] = 1;
        await SendFrameAsync(s, 3, Ch1Req(2, qn));
        (ch, p) = await RecvFrameAsync(s);
        Assert(p.Length == 8 && U32At(p, 4) == 0x0C, "Office search unknown ID -> [reqPtr][0x0C]");

        // ── 접속 위치 op5 (ID, NUL 없음) ──
        q = Id16("test", 1); q[16] = 1;
        await SendFrameAsync(s, 3, Ch1Req(2, q));
        (ch, p) = await RecvFrameAsync(s);
        await SendFrameAsync(s, 3, Ch1Req(5, cp949.GetBytes("test")));
        (ch, p) = await RecvFrameAsync(s);
        Assert(U32At(p, 4) == 0 && p.Length - 8 > 0x1C && p[8 + 0x1C] == 0, "Office op5 offline -> empty location string");
        q = Id16("newuser", 1); q[16] = 1;
        await SendFrameAsync(s, 3, Ch1Req(2, q));
        (ch, p) = await RecvFrameAsync(s);
        await SendFrameAsync(s, 3, Ch1Req(5, cp949.GetBytes("newuser")));
        (ch, p) = await RecvFrameAsync(s);
        Assert(U32At(p, 4) == 0 && ReadCString(p, 8, 16, cp949) == "newuser" && p[8 + 0x1C] != 0, "Office op5 online -> location at +0x1C");

        // 아바타 이름으로 찾으면 로그인 ID 와 실명을 알리지 않는다
        q = Id16("보리스", 1); q[16] = 1;
        await SendFrameAsync(s, 3, Ch1Req(2, q));
        (ch, p) = await RecvFrameAsync(s);
        f = ParseMemberRecord(p, 8, edit: false);
        Assert(U32At(p, 4) == 0 && f[0] == p.Length && ReadCString(p, f[0x20000], 16, cp949) == "보리스"
               && ReadCString(p, f[0x40000], 12, cp949) == Program.HiddenRealName, "search by avatar name hides login ID and real name");
        await SendFrameAsync(s, 3, Ch1Req(5, cp949.GetBytes("보리스")));
        (ch, p) = await RecvFrameAsync(s);
        Assert(U32At(p, 4) == 0 && ReadCString(p, 8, 16, cp949) == "보리스" && ReadCString(p, 24, 12, cp949) == Program.HiddenRealName
               && p[8 + 0x1C] != 0, "location by avatar name hides login ID and real name");
        Console.WriteLine("[PASS] 21a. Office member search (Ch3 op2 record, unknown ID 0x0C) & location (op5)");

        // ── 내 정보 수정: 본인 확인 op2 [id16][0][pw16] ──
        var auth = Id16("newuser", 17);
        cp949.GetBytes("wrong").CopyTo(auth, 17);
        await SendFrameAsync(s, 3, Ch1Req(2, auth));
        (ch, p) = await RecvFrameAsync(s);
        Assert(p.Length == 8 && U32At(p, 4) == 0x0F, "Office edit auth wrong password -> 0x0F");

        auth = Id16("newuser", 17);
        cp949.GetBytes("pass123").CopyTo(auth, 17);
        await SendFrameAsync(s, 3, Ch1Req(2, auth));
        (ch, p) = await RecvFrameAsync(s);
        Assert(U32At(p, 4) == 0, "Office edit auth ok");
        f = ParseMemberRecord(p, 8, edit: true);
        Assert(f[0] == p.Length && f.ContainsKey(0x02000000) && f.ContainsKey(0x01000000) && !f.ContainsKey(0x200000), "edit record: hint + 0x74 address block, no join date");
        Assert(!f.ContainsKey(0x80000) && f.ContainsKey(0x100000) && p[f[0x100000]] == 1, "edit record: no SSN, gender radio = 여(1)");

        // 저장 op3 (484B) → 다시 읽으면 반영
        var prof = new byte[Program.ProfileSize];
        cp949.GetBytes("안녕하세요 보리스입니다").CopyTo(prof, 0x0EA);
        cp949.GetBytes("내 고향은?").CopyTo(prof, 0x16A);
        cp949.GetBytes("켈티카").CopyTo(prof, 0x1C4);
        prof[0x00C] = 4;
        await SendFrameAsync(s, 3, Ch1Req(3, prof));
        (ch, p) = await RecvFrameAsync(s);
        Assert(p.Length == 8 && U32At(p, 4) == 0, "Office profile save -> code 0");
        Assert(repo.GetAccount("newuser")!.HintQuestion == "내 고향은?", "hint question persisted");
        await SendFrameAsync(s, 3, Ch1Req(2, auth));
        (ch, p) = await RecvFrameAsync(s);
        f = ParseMemberRecord(p, 8, edit: true);
        Assert(ReadCString(p, f[0x80], 128, cp949) == "안녕하세요 보리스입니다" && p[f[0x800000]] == 4
               && ReadCString(p, f[0x02000000] + 90, 30, cp949) == "켈티카", "edit record reflects saved profile");

        // 비밀번호 변경 op1 [현재 16][새 16]
        var pw = new byte[32];
        cp949.GetBytes("nope").CopyTo(pw, 0); cp949.GetBytes("newpass").CopyTo(pw, 16);
        await SendFrameAsync(s, 3, Ch1Req(1, pw));
        (ch, p) = await RecvFrameAsync(s);
        Assert(U32At(p, 4) == 0x0F && repo.VerifyPassword("newuser", "pass123"), "password change with wrong current -> 0x0F");
        pw = new byte[32];
        cp949.GetBytes("pass123").CopyTo(pw, 0); cp949.GetBytes("newpass").CopyTo(pw, 16);
        await SendFrameAsync(s, 3, Ch1Req(1, pw));
        (ch, p) = await RecvFrameAsync(s);
        Assert(U32At(p, 4) == 0 && repo.VerifyPassword("newuser", "newpass") && !repo.VerifyPassword("newuser", "pass123"), "password changed");
        Console.WriteLine("[PASS] 21b. Office profile edit (auth, 484B save, reload) & password change (Ch3 op1)");

        // ── 구 카드 테이블 이전 + 중복 로그인(0x14) → 강제 로그인(op2) → 기존 접속에 푸시 2 ──
        long testAv = repo.GetAvatars("test")[0].Id;
        uint cardId = world.Catalog.AllCards.First().CardId, cardKey = 0x30000u | cardId;
        int before = repo.GetAvatarItems(testAv).Count(i => i.ItemId == cardKey);
        repo.AddAvatarCard(testAv, cardId, 2);

        async Task<(TcpClient, NetworkStream)> ConnectAsync()
        {
            var accept = Task.Run(async () => { var sc = await listener.AcceptTcpClientAsync(); _ = Program.HandleClientAsync(sc, repo, world); });
            var c = new TcpClient();
            await c.ConnectAsync(IPAddress.Loopback, port);
            await accept;
            return (c, c.GetStream());
        }
        byte[] Login(uint op)
        {
            var l = new byte[8 + 1 + 20];
            BinaryPrimitives.WriteUInt32LittleEndian(l.AsSpan(4, 4), op);
            l[8] = 4;
            Encoding.ASCII.GetBytes("test").CopyTo(l, 9);
            Encoding.ASCII.GetBytes("1234").CopyTo(l, 13);
            return l;
        }

        var (cli2, s2) = await ConnectAsync();
        await SendFrameAsync(s2, 1, Login(1));
        (ch, p) = await RecvFrameAsync(s2);
        Assert(ch == 1 && U32At(p, 4) == 0, "first login ok");
        await SendFrameAsync(s2, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
        (ch, p) = await RecvFrameAsync(s2);
        Assert(ch == 1 && U32At(p, 4) == 0, "first login select avatar");
        Assert(repo.GetAvatarItems(testAv).Count(i => i.ItemId == cardKey) == before + 2 && repo.GetAvatarCards(testAv).All(c => c.CardId != cardId),
            "legacy avatar_cards rows moved into the bag (key 0x30000|id)");
        int slot = repo.GetAvatarItems(testAv).Last(i => i.ItemId == cardKey).Pos;
        Assert(U32At(p, 8 + 128 + 4 + slot * 4) == cardKey, "migrated card visible in the 160B bag blob");

        var (cli3, s3) = await ConnectAsync();
        await SendFrameAsync(s3, 1, Login(1));
        (ch, p) = await RecvFrameAsync(s3);
        Assert(ch == 1 && U32At(p, 4) == 1 && U32At(p, 8) == 0x14, "duplicate login -> error 0x14 (client asks to kick)");
        await SendFrameAsync(s3, 1, Login(2));
        (ch, p) = await RecvFrameAsync(s3);
        Assert(ch == 1 && p.Length == 8 + 1045 && U32At(p, 4) == 0, "forced login (op2) succeeds");

        (ch, p) = await RecvFrameAsync(s2);
        Assert(ch == 1 && p.Length == 12 && U32At(p, 0) == 0 && U32At(p, 4) == 2 && U32At(p, 8) == 0, "old session gets Ch1 push 2 [reason 0]");
        bool closed;
        try { var rd = s2.ReadAsync(new byte[1]).AsTask(); closed = await Task.WhenAny(rd, Task.Delay(3000)) == rd && rd.Result == 0; }
        catch (IOException) { closed = true; }
        Assert(closed, "old session is disconnected after the kick push");
        Assert(world.Sessions.Values.Count(x => string.Equals(x.AccountId, "test", StringComparison.OrdinalIgnoreCase)) == 1, "only the new session remains for the account");
        cli2.Dispose();
        cli3.Dispose();
        Console.WriteLine("[PASS] 21c. Legacy card migration, duplicate login 0x14, forced login (Ch1 op2) & kick push 2");
    }
}
