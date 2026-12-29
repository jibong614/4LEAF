using System.Globalization;

namespace FourLeafServer;

/// <summary>
/// 쪽지(E 카드): Ch3 op6 보내기와 Ch1 푸시 5 [발신ID16][u8 종류][글] 전달.
/// 종류 1 일반, 4 대화 중 모드, 2 창이 꽉 참, 3 거부 같은 안내. 클라(4000DE00)는 1·4 를 받으면 보낸 사람의 창을 새로 열고(최대 5개),
/// 2·3 은 그 사람의 창이 이미 열려 있을 때만 색을 넣어 한 줄로 보여 준다. 창이 5개면 2번 종류를 자동으로 답하고 글은 버린다.
/// </summary>
public static partial class Program
{
    private const byte MemoNormal = 1, MemoInfo = 3, MemoTalking = 4;
    internal const int MemoWindows = 5;          // 클라가 여는 쪽지 창 수
    internal const int MaxPendingMemos = 20;     // 받는 계정 하나에 보관할 수
    internal const int MaxPendingPerSender = 5;  // 그중 한 사람이 보낼 수 있는 수

    private static Task PushMemoAsync(ClientSession target, string fromId, byte kind, string text)
        => PushCh1Async(target, 5, new PacketWriter(Cp949).Fixed(fromId, 16).U8(kind).CStr(text).ToArray());

    /// <summary>쪽지 [수신ID16][u8 종류][글]. 받는 사람이 없으면 보관했다가 다음 접속 때 전한다.</summary>
    private static async Task HandleMemoAsync(ClientSession session, byte[] reqPtr, byte[] payload, GameRepository repo, WorldState world)
    {
        string to = ReadCString(payload, 8, 16);
        byte kind = payload[24];
        string text = ReadText(payload, 25, MemoBytes), sender = session.Avatar!.Name;
        if (await TooFastAsync(session, world, notify: false))
        {
            await SendCh3Async(session, reqPtr, 0);
            if (kind is MemoNormal or MemoTalking) await PushMemoAsync(session, to, MemoInfo, "- 너무 빨리 보내 전하지 못했습니다. -");
            return;
        }
        if (await MutedAsync(session, notify: false))
        {
            await SendCh3Async(session, reqPtr, 0);
            if (kind is MemoNormal or MemoTalking) await PushMemoAsync(session, to, MemoInfo, "- 대화 금지 중이라 쪽지를 보낼 수 없습니다. -");
            return;
        }
        if (world.Words.Find(text) is not null)
        {
            await SendCh3Async(session, reqPtr, 0);
            if (kind is MemoNormal or MemoTalking) await PushMemoAsync(session, to, MemoInfo, "- 쓸 수 없는 말이 있어 못 보냈습니다. -");
            return;
        }
        string? receiver = repo.FindMemoReceiver(to);
        if (Refuses(receiver, session, world)) // 자동 답장(2·3)은 조용히 버린다
        {
            await SendCh3Async(session, reqPtr, 0);
            if (kind is MemoNormal or MemoTalking) await PushMemoAsync(session, to, MemoInfo, "- 상대가 쪽지를 받지 않습니다. -");
            return;
        }
        // 접속하지 않은 사람의 아바타 이름과 같은 계정 ID 를 쓰는 다른 사람에게 가지 않게 주인을 맞춰 본다.
        // 바로 전한 쪽지는 저장하지 않는다. 다시 볼 곳이 없는데 남의 대화가 끝없이 쌓인다
        if (FindOnline(world, to) is { } t && (receiver is null || string.Equals(t.AccountId, receiver, StringComparison.OrdinalIgnoreCase)))
        {
            await PushMemoAsync(t, IdOf(session), kind, text);
            await SendCh3Async(session, reqPtr, 0);
            Console.WriteLine($"    -> Memo delivered '{IdOf(session)}' -> '{t.Avatar!.Name}' kind={kind}");
            return;
        }
        // 클라가 스스로 보내는 자동 답장(2·3)은 보관하지 않는다
        if (kind is not (MemoNormal or MemoTalking) || text.Length == 0 || receiver is not { } account)
        {
            await SendCh3Async(session, reqPtr, ErrNotFound); // "접속해있지 않거나 존재하지 않는 아이디"
            return;
        }
        bool kept = repo.KeepMemo(sender, to, account, text, MaxPendingMemos, MaxPendingPerSender);
        await SendCh3Async(session, reqPtr, 0);
        // 보낸 사람의 창은 받는 사람을 적은 그대로 구분한다
        await PushMemoAsync(session, to, MemoInfo, kept ? "- 접속하면 전하겠습니다. -" : "- 쪽지함이 가득 차 못 보냈습니다. -");
        Console.WriteLine($"    -> Memo {(kept ? "kept" : "refused (full)")} '{IdOf(session)}' -> '{LogText(to)}'");
    }

    /// <summary>
    /// 접속하지 않은 동안 온 쪽지를 오래된 것부터 전한다. 창 수에 맞춰 다섯 사람 것까지만 보내고 나머지는 다음 접속 때 전한다.
    /// 월드맵에 처음 들어왔을 때 부른다.
    /// </summary>
    private static async Task DeliverKeptMemosAsync(ClientSession session, GameRepository repo)
    {
        if (session.MemosDelivered || session.AccountId is not { } account || session.Avatar is null) return;
        session.MemosDelivered = true;
        var bySender = repo.GetKeptMemos(account).GroupBy(m => m.SenderName, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var group in bySender.Take(MemoWindows))
        {
            string fromId = TruncateCp949(group.Key, 15);
            foreach (var memo in group)
            {
                await PushMemoAsync(session, fromId, MemoNormal, memo.Content);
                await PushMemoAsync(session, fromId, MemoInfo, $"- {KstText(memo.CreatedAt)}에 온 쪽지 -");
                if (session.SendFailed) return; // 못 받았으면 다음 접속 때 다시 전한다
                repo.MarkMemoRead(memo.Id);
            }
        }
        if (bySender.Count == 0) return;
        if (bySender.Count > MemoWindows)
            await PushCh1Async(session, 4, Cp949.GetBytes("쪽지가 더 있습니다. 다음에 접속하면 전하겠습니다.\0"));
        Console.WriteLine($"    -> Kept memos: {bySender.Take(MemoWindows).Sum(g => g.Count())} delivered to '{session.Avatar.Name}'");
    }

    /// <summary>DB 의 UTC 시각을 한국 시각 "12/25 04:11" 로.</summary>
    private static string KstText(string utc)
        => DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t.AddHours(9).ToString("MM'/'dd HH:mm", CultureInfo.InvariantCulture) : "전";
}
