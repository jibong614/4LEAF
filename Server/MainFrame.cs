using System.Buffers.Binary;

namespace FourLeafServer;

/// <summary>
/// MainFrame Ch3 요청(툴바 기능)과 Ch1 서버 푸시.
///   Ch3: [reqPtr][op][data] → [reqPtr echo][u32 code][data]. code 자체가 결과(0 성공, 그 외 오류표 코드).
///        reqPtr 를 널 체크 없이 역참조하므로 Ch3 로는 서버 푸시를 보내면 안 된다.
///   Ch1 푸시: [0][code][data] — 2 강퇴사유, 3 공지, 4 시스템 알림, 5 쪽지 도착, 6 GP 획득 (아바타 선택 후에만).
/// </summary>
public static partial class Program
{
    private const uint ErrProcessing = 0x02;
    private const uint ErrInvalidData = 0x0D;
    private const uint ErrNotFound = 0x15;
    private const uint ErrAccessDenied = 0x1E;

    private static Task SendCh3Async(ClientSession session, ReadOnlySpan<byte> reqPtr, uint code, byte[]? data = null)
    {
        var w = new PacketWriter(Cp949).Bytes(reqPtr).U32(code);
        if (data is not null) w.Bytes(data);
        return SendPacketAsync(session, 3, w.ToArray());
    }

    /// <summary>CP949 바이트 길이가 maxBytes 이하가 되도록 잘라낸다(2바이트 한글이 중간에 잘리지 않도록, 4Leaf.dll 패치와 동일 규칙).</summary>
    internal static string TruncateCp949(string s, int maxBytes)
    {
        if (string.IsNullOrEmpty(s)) return "";
        byte[] raw = Cp949.GetBytes(s);
        if (raw.Length <= maxBytes) return s;
        int len = 0;
        while (len < raw.Length)
        {
            if (raw[len] >= 0x81)
            {
                if (len + 2 > maxBytes || len + 1 >= raw.Length) break;
                len += 2;
            }
            else
            {
                if (len + 1 > maxBytes) break;
                len += 1;
            }
        }
        return Cp949.GetString(raw, 0, len);
    }

    /// <summary>클라가 'ID' 로 다루는 문자열 = 선택된 아바타 이름(CP949 최대 15B, 4Leaf.dll 패치와 일치). 아바타 선택 전에는 계정 ID.</summary>
    internal static string IdOf(ClientSession s)
        => s.Avatar is { Name.Length: > 0 } av ? TruncateCp949(av.Name, 15) : (s.AccountId ?? "").ToLowerInvariant();

    /// <summary>목록 안에서 ID(아바타 이름 또는 계정 ID)로 찾기.</summary>
    internal static ClientSession? FindByIdIn(IEnumerable<ClientSession> members, string idOrName)
        => string.IsNullOrWhiteSpace(idOrName) ? null
         : members.FirstOrDefault(m => string.Equals(IdOf(m), idOrName, StringComparison.OrdinalIgnoreCase))
           ?? members.FirstOrDefault(m => m.Avatar is not null && m.Avatar.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase))
           ?? members.FirstOrDefault(m => string.Equals(m.AccountId, idOrName, StringComparison.OrdinalIgnoreCase));

    /// <summary>아바타 이름 또는 계정 ID로 접속 중인 세션 찾기 (클라는 16B 'ID' 로 다룬다).</summary>
    private static ClientSession? FindOnline(WorldState world, string idOrName)
    {
        if (string.IsNullOrWhiteSpace(idOrName)) return null;
        return world.Sessions.Values.FirstOrDefault(s => s.Avatar is not null &&
                   (string.Equals(IdOf(s), idOrName, StringComparison.OrdinalIgnoreCase)
                    || s.Avatar.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(s.AccountId, idOrName, StringComparison.OrdinalIgnoreCase)));
    }

    private static string AgentDisplayName(string agent) => GetRegionKind(agent) switch
    {
        RegionKind.WorldMap => "상공",
        RegionKind.MainStreet => "켈티카의 거리",
        RegionKind.EventHall => "이벤트홀",
        RegionKind.Office => "네냐플 마법학원",
        RegionKind.ChatRegion => agent.Equals("KnightsRegion", StringComparison.OrdinalIgnoreCase) ? "기사단 지역" : "채팅 지역",
        RegionKind.D1Region => "주사위의 잔영",
        _ when GetHallKind(agent) == HallKind.Speech => "강연홀",
        _ when GetHallKind(agent) == HallKind.Seminar => "세미나홀",
        _ when GetShopKind(agent) != ShopKind.None => agent,
        _ when IsDiceTownAgent(agent) => $"주사위의 잔영 ({agent})",
        _ when IsChatTownAgent(agent) => $"마을 {agent}",
        _ => string.IsNullOrEmpty(agent) ? "알 수 없음" : agent,
    };

    /// <summary>Ch1 푸시 (reqPtr = 0). 아바타 선택이 끝난 세션에만 보낸다.</summary>
    internal static Task PushCh1Async(ClientSession target, uint code, byte[] data)
    {
        if (target.Avatar is null) return Task.CompletedTask;
        return SendPacketAsync(target, 1, new PacketWriter(Cp949).U32(0).U32(code).Bytes(data).ToArray());
    }

    private static Task NotifyGpAsync(ClientSession session, uint gp)
        => gp == 0 ? Task.CompletedTask : PushCh1Async(session, 6, new PacketWriter(Cp949).U32(1).U32(gp).ToArray());

    /// <summary>
    /// 접속 종료시키기. Ch1 푸시 2 [u32 사유] 뒤 서버가 끊어야 클라가 사유를 표시한다.
    /// 사유: 0 같은 아이디의 접속, 1 운영자, 2 30분 무행동, 3 프로토콜 오류, 그 외 추방.
    /// </summary>
    internal static async Task KickAsync(ClientSession target, WorldState world, uint reason)
    {
        Console.WriteLine($"    -> Kick #{target.SessionId} (acc={target.AccountId}) reason={reason}");
        world.Sessions.TryRemove(target.SessionId, out _); // 새 로그인과 겹쳐 보이지 않게 먼저 뺀다(퇴장 통지는 그 세션의 종료 처리에서)
        try { await PushCh1Async(target, 2, new PacketWriter(Cp949).U32(reason).ToArray()); } catch { }
        target.CloseRequested = true;
        _ = Task.Delay(300).ContinueWith(_ => { try { target.Stream.Close(); } catch { } });
    }

    /// <summary>
    /// 안내 창(DMsgBox)은 첫 두 줄의 너비는 바르게 재지만 셋째 줄부터는 줄이 내려갈수록 좁게 재어 긴 줄의 끝이 잘린다(실클라로 잼).
    /// 그런 줄이 더 길면 첫 줄 끝을 빈칸으로 채워 창을 넓힌다. 여러 줄은 왼쪽에 맞춰 그리므로 빈칸은 보이지 않는다.
    /// </summary>
    internal static string WidenNotice(string body)
    {
        string[] lines = body.Split('\n');
        if (lines.Length < 3) return body;
        int first = NoticeWidth(lines[0].TrimEnd('\r')), widest = lines.Skip(2).Max(NoticeWidth);
        if (widest <= first) return body;
        lines[0] = lines[0].TrimEnd('\r') + new string(' ', (widest - first + 3) / 4 + 2);
        return string.Join('\n', lines);
    }

    /// <summary>안내 창 글꼴로 그린 너비(픽셀). 실클라 화면에서 잰 값으로 어림한다.</summary>
    private static int NoticeWidth(string line) => line.Sum(c => c switch
    {
        ' ' or '.' or ',' or ':' or ';' or '\'' or '!' or '|' => 4,
        >= '0' and <= '9' => 6,
        >= 'a' and <= 'z' => 7,
        < (char)0x80 => 9,
        _ => 12
    });

    /// <summary>공지 메시지박스: Ch1 푸시 3 [u8 L][제목 L바이트][NUL][본문 NUL].</summary>
    internal static Task PushNoticeAsync(ClientSession target, string title, string body)
    {
        // 게임 창이 떠 있으면 제목과 본문이 작은 버퍼로 들어간다
        if (target.D1Room is { Playing: true })
        {
            title = TruncateCp949(title, 60);
            body = TruncateCp949(body, DiceGameNoticeBytes);
        }
        else body = WidenNotice(body);
        byte[] t = Cp949.GetBytes(TruncateCp949(title, 255));
        return PushCh1Async(target, 3, new PacketWriter(Cp949).U8(t.Length).Bytes(t).U8(0).CStr(body).ToArray());
    }

    /// <summary>친구 찾기·회원 검색의 "본명" 칸(12B). 계정의 실명, 없으면 아바타 이름.</summary>
    internal static string RealNameOf(ClientSession s, GameRepository repo)
        => (s.AccountId is null ? null : repo.GetAccountProfile(s.AccountId)?.RealName) is { Length: > 0 } n ? n : s.Avatar?.Name ?? "";

    internal const string HiddenRealName = "비공개";

    /// <summary>다른 사람에게 보일 "본명". 로그인 ID 로 찾았을 때만 실명을 주고, 아바타 이름으로 찾았으면 감춘다.</summary>
    internal static string RealNameFor(ClientSession target, string searched, GameRepository repo)
        => string.Equals(target.AccountId, searched, StringComparison.OrdinalIgnoreCase) ? RealNameOf(target, repo) : HiddenRealName;

    private static async Task HandleChannel3PacketAsync(ClientSession session, byte[] payload, GameRepository repo, WorldState world)
    {
        var reqPtr = payload.AsSpan(0, 4).ToArray();
        uint op = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4));
        Console.WriteLine($"    -> Channel 3 op={op} len={payload.Length} (avatar={session.Avatar?.Name})");

        switch (op)
        {
            // 월드맵 공지 요청 [u32 2]. 실제 클라는 이 요청을 Ch3 으로 보낸다(본문 없이 code 0 만 주면 공지 바에 쓰레기 글자가 찍힌다).
            case 0 when payload.Length >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(8, 4)) == 2:
                await SendWorldMapNoticeAsync(session, reqPtr, world, 3);
                break;
            // 사무실 창(회원 검색·내 정보 수정·비밀번호 변경). 실제 클라는 Ch1 이 아니라 Ch3 으로 보낸다.
            case 1 or 2 or 3 when session.Avatar is not null:
                await HandleOfficeRequestAsync(session, 3, op, payload, repo, world);
                break;
            // 회원 검색 바로 뒤에 같은 ID 로 오는 op5 는 접속 위치 조회(없어도 code 0). 그 밖의 op5 는 친구 찾기.
            case 5 when session.OfficeSearchId is { } sid && payload.Length > 8
                        && string.Equals(sid, ReadCString(payload, 8, payload.Length - 8), StringComparison.OrdinalIgnoreCase):
                await HandleOfficeRequestAsync(session, 3, op, payload, repo, world);
                break;
            case 5: // 친구찾기 [ID, NUL 없음] -> [ID16][이름12][위치 텍스트]
            {
                string target = ReadCString(payload, 8, payload.Length - 8);
                var t = FindOnline(world, target);
                if (t is null || Refuses(t.AccountId, session, world)) { await SendCh3Async(session, reqPtr, ErrNotFound); break; }
                string where = TruncateCp949($"{t.Avatar!.Name} 님은 지금 [{AgentDisplayName(t.CurrentAgent)}]에 있습니다.", 74); // 받는 버퍼 107B(400A2120)
                var data = new PacketWriter(Cp949).Fixed(IdOf(t), 16).Fixed(RealNameFor(t, target, repo), 12).CStr(where).ToArray();
                await SendCh3Async(session, reqPtr, 0, data);
                break;
            }
            case 6 when payload.Length >= 25 && session.Avatar is not null: // 쪽지 (Memos.cs)
                await HandleMemoAsync(session, reqPtr, payload, repo, world);
                break;
            case 7 when payload.Length >= 9: // 마법가방 적용 [mask 5B]
            {
                byte[] mask = payload.AsSpan(8, Math.Min(5, payload.Length - 8)).ToArray();
                AvatarItemRecord?[] bagBefore = session.Avatar is null ? [] : LoadBag(session.Avatar.Id, repo);
                bool removesBaseClothing = false;
                for (int i = 0; i < bagBefore.Length; i++)
                {
                    if (bagBefore[i] is not { IsEquipped: true } item) continue;
                    uint id = item.ItemId & 0xFFFF;
                    bool isBaseTopOrBottom = id is 498 or 499 or 503 or 504 or 1004 or 1005 or 1007 or 1008;
                    bool remainsEquipped = (i >> 3) < mask.Length && (mask[i >> 3] & (1 << (i & 7))) != 0;
                    if (isBaseTopOrBottom && !remainsEquipped)
                    {
                        removesBaseClothing = true;
                        break;
                    }
                }

                var equipBefore = session.Avatar?.EquipBlob;
                uint code = ApplyEquipMask(session, mask, repo);
                await SendCh3Async(session, reqPtr, code);
                if (code == 0)
                {
                    if (removesBaseClothing)
                    {
                        byte[] notice = Cp949.GetBytes("기본 상·하의는 캐릭터 기본 외형에 포함되어 있어 해제 후에도 계속 표시됩니다.\0");
                        await PushCh1Async(session, 4, notice);
                    }
                    if (equipBefore is not null && session.Avatar is { } avatar &&
                        !equipBefore.AsSpan().SequenceEqual(avatar.EquipBlob))
                        await RefreshChatRoomLookAsync(session, world);
                }
                break;
            }
            case 0x0A or 0x0B: // 운영자 날씨 조회/설정
                await HandleWeatherAsync(session, reqPtr, op, payload, repo, world);
                break;
            default:
                await SendCh3Async(session, reqPtr, 0);
                break;
        }
    }
}
