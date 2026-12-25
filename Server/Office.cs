using System.Buffers.Binary;

namespace FourLeafServer;

/// <summary>
/// 사무실(Office)의 회원 검색·내 정보 수정 — Ch1 요청 (docs/protocol/region_office.md §5.4~5.6).
/// 로그인 단계의 Ch1 op(1 로그인, 2 강제 로그인, 3 입학 공지, 5 가입)와 번호가 겹치므로 아바타 선택 뒤에만 이 분기를 탄다.
///   op2 [id16][u8 1]            회원 검색      → [reqPtr][0][회원정보 레코드]
///   op2 [id16][u8 0][pw16]      수정 전 본인 확인 → [reqPtr][0][회원정보 레코드(수정 화면용)]
///   op3 [484B]                  내 정보 저장    → [reqPtr][0]
///   op1 [현재 pw16][새 pw16]    비밀번호 변경   → [reqPtr][0]
///   op5 [id, NUL 없음]          접속 위치       → [reqPtr][0][ID16][이름12][위치\0]
/// 오류는 [reqPtr][u32 code] (code 자체가 오류: 0x0C 잘못된 ID, 0x0F 패스워드 틀림).
/// </summary>
public static partial class Program
{
    internal const int ProfileSize = 484;
    private const uint ErrBadId = 0x0C;
    private const uint ErrBadPassword = 0x0F;

    private static Task SendCh1Async(ClientSession session, ReadOnlySpan<byte> reqPtr, uint code, byte[]? data = null)
    {
        var w = new PacketWriter(Cp949).Bytes(reqPtr).U32(code);
        if (data is not null) w.Bytes(data);
        return SendPacketAsync(session, 1, w.ToArray());
    }

    /// <summary>가입 정보 블록(508B)을 내 정보 저장 형식(484B)으로 옮긴다. 두 형식은 같은 필드를 다른 오프셋에 둔다.</summary>
    internal static byte[] ProfileFromRegInfo(byte[]? reg, string hintQ, string hintA)
    {
        var p = new byte[ProfileSize];
        if (reg is { Length: >= 508 })
        {
            void Copy(int src, int dst, int n) => Array.Copy(reg, src, p, dst, n);
            Copy(0x00, 0x000, 4);    // 체크박스 플래그
            Copy(0x80, 0x004, 8);    // 전화번호(패킹)
            p[0x00C] = reg[0x0B];    // 콤보(거주지 추정)
            Copy(0x10, 0x012, 64);
            Copy(0x50, 0x052, 48);
            Copy(0x88, 0x082, 64);
            Copy(0xC8, 0x0C2, 4);    // 직업군/세부직업/장르1/장르2
            Copy(0xCC, 0x0C6, 18);
            Copy(0xDE, 0x0D8, 18);
            Copy(0xF0, 0x0EA, 128);
            Copy(0x170, 0x16A, 90);  // 힌트 질문
            Copy(0x1CA, 0x1C4, 30);  // 힌트 답
        }
        else
        {
            WriteCString(p.AsSpan(0x16A, 90), hintQ);
            WriteCString(p.AsSpan(0x1C4, 30), hintA);
        }
        return p;
    }

    private static byte[] ProfileOf(AccountProfile acc)
        => acc.ProfileBlob is { Length: >= ProfileSize } b ? b : ProfileFromRegInfo(acc.RegInfo, acc.HintQuestion, acc.HintAnswer);

    /// <summary>상위 니블 = 띠(쥐 0 … 돼지 11), 하위 니블 = 별자리(물병 0 … 염소 11).</summary>
    internal static byte ZodiacByte(int year, int month1, int day)
    {
        int animal = ((year - 4) % 12 + 12) % 12;
        // 각 별자리가 시작하는 (월, 일): 물병 1/20 … 염소 12/22
        ReadOnlySpan<int> startDay = [20, 19, 21, 20, 21, 22, 23, 23, 23, 23, 22, 22];
        int star = month1 - 1;                    // 그 달에 시작하는 별자리 번호
        if (day < startDay[month1 - 1]) star--;   // 시작일 전이면 앞 별자리
        star = (star + 12) % 12;
        return (byte)((animal << 4) | star);
    }

    /// <summary>회원정보 레코드: [u32 mask] + mask 비트 순서대로 가변 필드. 클라는 레코드가 짧으면 그 지점에서 멈춘다.</summary>
    /// <param name="searchedAvatar">아바타 이름으로 찾았을 때 그 이름. 로그인 ID 와 실명 대신 이 이름만 알린다.</param>
    internal static byte[] BuildMemberRecord(AccountProfile acc, List<AvatarRecord> avatars, bool forEdit, string? searchedAvatar = null)
    {
        var w = new PacketWriter(Cp949);
        uint mask = 0;
        var body = new PacketWriter(Cp949);
        var prof = ProfileOf(acc);
        var reg = acc.RegInfo is { Length: >= 508 } ? acc.RegInfo : null;

        mask |= 0x00020000; body.Fixed(searchedAvatar is null ? acc.Id.ToLowerInvariant() : TruncateCp949(searchedAvatar, 15), 16);
        mask |= 0x00040000; body.Fixed(searchedAvatar is null ? acc.RealName : HiddenRealName, 12);

        if (!forEdit)
        {
            mask |= 0x00200000; body.U32(acc.CreatedUnix);        // 가입일 (검색 화면만 읽는다)
        }
        else
        {
            // 주민번호(0x00080000)는 보관하지 않으므로 보내지 않는다. 수정 창의 주민번호 칸은 비고, 저장(op3)에는 영향이 없다.
            mask |= 0x00010000; body.Bytes(prof.AsSpan(0x000, 4)); // 공개 설정 플래그
            if (reg is not null)
            {
                int year = BinaryPrimitives.ReadUInt16LittleEndian(reg.AsSpan(0x04, 2));
                int month0 = reg[0x06] & 0x7F, day = reg[0x07];
                if (year is >= 1 and <= 9999 && month0 < 12 &&
                    day >= 1 && day <= DateTime.DaysInMonth(year, month0 + 1))
                {
                    mask |= 0x00000001 | 0x00400000;
                    body.U16(year).U8(month0).U8(day).U8(reg[0x09] & 1).U8(ZodiacByte(year, month0 + 1, day));
                }
            }
            if (acc.Gender != Gender.Unknown)
            {
                mask |= 0x00100000; body.U8(acc.Gender == Gender.Female ? 1 : 0); // 성별: 가입 양식과 같은 값(0 남, 1 여)
            }
            mask |= 0x00800000; body.U8(prof[0x00C]);              // 거주지
            mask |= 0x01000000; body.U32(0).Bytes(prof.AsSpan(0x012, 64)).Bytes(prof.AsSpan(0x052, 48)); // 수정 화면은 0x74 바이트
            mask |= 0x00000004; body.Bytes(prof.AsSpan(0x004, 8)); // 전화번호
            mask |= 0x00000008; body.Bytes(prof.AsSpan(0x082, 64));
            mask |= 0x00000010; body.Bytes(prof.AsSpan(0x0C2, 2)); // 직업군/세부직업
            mask |= 0x00000020; body.Bytes(prof.AsSpan(0x0C4, 2)); // 선호 장르
            mask |= 0x00000040; body.Bytes(prof.AsSpan(0x0C6, 36));
            mask |= 0x00000080; body.Bytes(prof.AsSpan(0x0EA, 128));
            mask |= 0x02000000; body.Bytes(prof.AsSpan(0x16A, 90)).Bytes(prof.AsSpan(0x1C4, 30));
        }

        if (acc.LastLoginUnix != 0) { mask |= 0x00000800; body.U32(acc.LastLoginUnix); } // 검색 화면은 이 필드가 있으면 op5 를 이어 보낸다
        mask |= 0x00000400; body.U32(acc.TotalSeconds);
        mask |= 0x00000200; body.U32(acc.LoginCount);

        if (!forEdit && avatars.Count > 0)
        {
            mask |= 0x04000000;
            int n = Math.Min(avatars.Count, 3);
            body.U8(n);
            for (int i = 0; i < n; i++) body.Bytes(BuildMemberAvatarEntry(avatars[i]));
        }

        return w.U32(mask).Bytes(body.ToArray()).ToArray();
    }

    /// <summary>
    /// 회원 검색 결과의 아바타 한 칸(52B): [아바타 128B 구조의 앞 22B(몸, 이름, 레벨-1)][u32 GP][u16 FP][길드명 24B].
    /// 클라는 그림을 실제 장착이 아니라 기본 교복으로 그린다(4Leaf.dll 4006F140).
    /// </summary>
    internal static byte[] BuildMemberAvatarEntry(AvatarRecord av)
    {
        var e = new byte[52];
        Span<byte> full = stackalloc byte[128];
        WriteAvatarStruct(full, av);
        full.Slice(0, 22).CopyTo(e);
        e[20] = 0; // 이름 20번째 바이트 자리(표시 안 함)
        BinaryPrimitives.WriteUInt32LittleEndian(e.AsSpan(22, 4), av.Gp);
        BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(26, 2), av.Fp);
        WriteCString(e.AsSpan(28, 24), av.GuildName);
        return e;
    }

    /// <summary>사무실 창의 요청. 실제 클라는 아바타 선택 뒤 이 요청을 Ch3 으로 보낸다(Ch1 은 예전 분석값, 호환용으로 남김).</summary>
    private static async Task HandleOfficeRequestAsync(ClientSession session, ushort ch, uint op, byte[] payload, GameRepository repo, WorldState world)
    {
        var reqPtr = payload.AsSpan(0, 4).ToArray();
        int dataLen = payload.Length - 8;
        Console.WriteLine($"    -> Office Ch{ch} op={op} len={dataLen} (acc={session.AccountId})");
        Task SendCh1Async(ClientSession to, byte[] rp, uint code, byte[]? data = null)
        {
            var w = new PacketWriter(Cp949).Bytes(rp).U32(code);
            if (data is not null) w.Bytes(data);
            return SendPacketAsync(to, ch, w.ToArray());
        }

        switch (op)
        {
            case 2 when dataLen >= 17 && payload[24] == 1: // 회원 검색 (계정 ID 또는 아바타 이름)
            {
                string id = ReadCString(payload, 8, 16);
                var acc = repo.GetAccountProfile(id);
                bool byAvatar = acc is null;
                if (byAvatar && repo.FindAccountIdByAvatarName(id) is { } accId) acc = repo.GetAccountProfile(accId);
                if (acc is null) { await SendCh1Async(session, reqPtr, ErrBadId); break; }
                session.OfficeSearchId = byAvatar ? id : acc.Id; // 창이 이어서 같은 ID 로 접속 위치(op5)를 묻는다
                await SendCh1Async(session, reqPtr, 0, BuildMemberRecord(acc, repo.GetAvatars(acc.Id), forEdit: false, byAvatar ? id : null));
                break;
            }
            case 2 when dataLen >= 33: // 내 정보 수정 전 본인 확인 (클라는 MainFrame+0x19C = 아바타 이름 또는 계정 ID를 보낸다)
            {
                string id = ReadCString(payload, 8, 16);
                string pw = ReadCString(payload, 25, 16);
                bool selfMatch = session.AccountId is not null &&
                    (string.Equals(id, session.AccountId, StringComparison.OrdinalIgnoreCase)
                     || string.Equals(id, IdOf(session), StringComparison.OrdinalIgnoreCase)
                     || (session.Avatar is not null && session.Avatar.Name.Equals(id, StringComparison.OrdinalIgnoreCase)));
                var login = selfMatch ? repo.GetAccount(session.AccountId!) : null;
                if (login is null)
                {
                    await SendCh1Async(session, reqPtr, ErrBadId);
                    break;
                }
                var (ok, _) = await world.Logins.CheckAsync(repo, RemoteIp(session.Remote), login.Id, pw, DateTimeOffset.UtcNow);
                if (!ok) { await SendCh1Async(session, reqPtr, ErrBadPassword); break; }
                var acc = repo.GetAccountProfile(login.Id)!;
                await SendCh1Async(session, reqPtr, 0, BuildMemberRecord(acc, [], forEdit: true));
                break;
            }
            case 3 when dataLen >= ProfileSize && session.AccountId is not null: // 내 정보 저장
            {
                var blob = payload.AsSpan(8, ProfileSize).ToArray();
                repo.UpdateProfile(session.AccountId, blob, ReadCString(blob, 0x16A, 90), ReadCString(blob, 0x1C4, 30));
                await SendCh1Async(session, reqPtr, 0);
                break;
            }
            case 1 when dataLen >= 32 && session.AccountId is not null: // 비밀번호 변경
            {
                string cur = ReadCString(payload, 8, 16), next = ReadCString(payload, 24, 16);
                var login = repo.GetAccount(session.AccountId);
                if (login is null || next.Length == 0
                    || !(await world.Logins.CheckAsync(repo, RemoteIp(session.Remote), login.Id, cur, DateTimeOffset.UtcNow)).Ok)
                {
                    await SendCh1Async(session, reqPtr, ErrBadPassword);
                    break;
                }
                repo.UpdatePassword(login.Id, next);
                await SendCh1Async(session, reqPtr, 0);
                break;
            }
            case 5 when dataLen > 0: // 검색한 회원의 접속 위치: data+0x1C 문자열이 비어 있지 않으면 "(접속중)" 표시
            {
                session.OfficeSearchId = null;
                string id = ReadCString(payload, 8, dataLen);
                var t = FindOnline(world, id);
                if (t is not null && Refuses(t.AccountId, session, world)) t = null; // 수신거부한 사람에게는 접속하지 않은 것으로 보인다
                var data = new PacketWriter(Cp949)
                    .Fixed(id, 16) // 물어본 ID 그대로. 아바타 이름으로 물었으면 로그인 ID 를 알리지 않는다
                    .Fixed(t is null ? "" : RealNameFor(t, id, repo), 12)
                    .CStr(t is null ? "" : AgentDisplayName(t.CurrentAgent))
                    .ToArray();
                await SendCh1Async(session, reqPtr, 0, data);
                break;
            }
            default:
                Console.WriteLine($"    [Unhandled Office Ch1] op={op} len={dataLen}");
                await SendCh1Async(session, reqPtr, 0x0D); // 잘못된 데이터
                break;
        }
    }
}
