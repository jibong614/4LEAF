using System.Globalization;
using System.Text.RegularExpressions;

namespace FourLeafServer;

/// <summary>GP 를 보낸 결과. Answer 는 보낸 사람의 안내 창에 띄운다. Id 가 0 이면 보내지 못했다.</summary>
internal sealed record GiftReply(string Answer, long Id = 0, long ToAvatar = 0, long Gp = 0, uint SenderGp = 0, uint ReceiverGp = 0);

/// <summary>
/// GP 선물하기. 채팅 칸에 "/송금 이름 1000"을 넣으면 지금 아바타의 GP 를 다른 계정의 아바타에게 보낸다.
/// "/선물"은 쓰지 않는다. 채팅방의 클라가 뒤에 글이 붙어도 선물 상자 이모티콘(40)으로 바꿔 보낸다(실클라 확인).
/// 계정을 여러 개 만들어 보상을 한 아바타에 몰아주지 못하게 보내는 레벨과, 계정마다 하루에 보내고 받는 양을 둔다.
/// </summary>
public static partial class Program
{
    private const string GiftCommand = "/송금";
    private const string GiftHelp = "/송금 이름 1000 을 입력하면 GP를 선물합니다.";
    internal const int MinGift = 100; // 1 GP 씩 보내 알림으로 괴롭히지 못하게 한다

    [GeneratedRegex(@"^(?<name>.+?)\s+(?<gp>[0-9][0-9,]{0,14})\s*(?:GP)?$", RegexOptions.IgnoreCase)]
    private static partial Regex GiftPattern();

    /// <summary>송금 명령이면 처리하고 true. PersonalCommandAsync 가 부른다.</summary>
    private static bool GiftCommandHandled(ClientSession session, string text, WorldState world)
    {
        text = text.Trim();
        if (!text.StartsWith(GiftCommand, StringComparison.Ordinal)) return false;
        string rest = text[GiftCommand.Length..];
        var typed = GiftPattern().Match(rest.Trim());
        if (rest.Length > 0 && rest[0] != ' ' && !typed.Success) return false; // "/송금해줘" 같은 보통 글
        if (session.Avatar is not { } av || world.Repo is not { } repo) return true;
        var now = DateTimeOffset.UtcNow;
        GiftReply reply;
        if (rest.Trim().Length == 0) reply = new(repo.GiftText(av, now, world.Tuning));
        else if (!typed.Success || !long.TryParse(typed.Groups["gp"].Value.Replace(",", ""), NumberStyles.None, CultureInfo.InvariantCulture, out long gp))
            reply = new("/송금 이름 1000 처럼 입력하세요.");
        else reply = repo.SendGift(av, typed.Groups["name"].Value.Trim(), gp, now, world.Tuning, session.IsOperator);
        if (reply.Id != 0)
        {
            // 그 사이 장착 등이 바뀌었을 수 있으므로 GP 만 옮긴다
            if (session.Avatar is { } current) session.Avatar = current with { Gp = reply.SenderGp };
            Console.WriteLine($"[송금] '{session.AccountId}' {av.Name} -> 아바타 {reply.ToAvatar}: {reply.Gp} GP");
        }
        _ = Task.Run(async () => // 주사위 방의 잠금을 쥔 채로 다른 접속자에게 보내지 않는다
        {
            await SafeNoticeAsync(session, "GP 선물", reply.Answer);
            if (reply.Id == 0 || !OnlineAvatars(world).TryGetValue(reply.ToAvatar, out var t)) return;
            if (t.Avatar is { } theirs && theirs.Id == reply.ToAvatar) t.Avatar = theirs with { Gp = reply.ReceiverGp };
            try
            {
                if (await SafeOwnLineAsync(t, $"[선물] {av.Name} 님이 {reply.Gp:N0} GP를 보냈습니다.", world)) repo.GiftTold(reply.Id);
                else t.GiftsWaiting = true; // 채팅 칸이 없는 화면이면 다음 지역 화면의 안내 창에서 알린다
            }
            catch (Exception ex) { Console.WriteLine($"[송금] 알림을 남기지 못했습니다: {ex.Message}"); }
        });
        return true;
    }

    /// <summary>아직 알리지 않은 선물을 한 줄로. ShowRewardsAsync 가 다른 소식과 한 창에 띄운다.</summary>
    private static string? UntoldGifts(ClientSession session, WorldState world)
    {
        if (!session.GiftsWaiting || session.Avatar is not { } av || world.Repo is not { } repo) return null;
        session.GiftsWaiting = false;
        var gifts = repo.TakeUntoldGifts(av.Id);
        if (gifts.Count == 0) return null;
        var names = gifts.Select(g => g.From).Distinct().ToList();
        string who = names.Count > 3 ? $"{string.Join(", ", names.Take(3))} 님 외 {names.Count - 3}명" : string.Join(", ", names) + " 님";
        return $"{who}이 {gifts.Sum(g => g.Gp):N0} GP를 선물했습니다.";
    }
}

public sealed partial class GameRepository
{
    private const int KeepGiftDays = 90; // 오래 접속하지 않은 사람에게 알리지 못한 선물을 두는 기간

    private long GiftSum(string column, string account, string day)
        => Convert.ToInt64(_db.Query($"SELECT COALESCE(SUM(gp), 0) AS total FROM gp_gifts WHERE {column} = ? AND day = ?;", account, day).Single()["total"]);

    /// <summary>"/송금"만 넣었을 때의 안내.</summary>
    internal string GiftText(AvatarRecord av, DateTimeOffset now, ServerTuning tuning) => _db.Transaction(() =>
    {
        if (tuning.GiftDailyGp <= 0) return "지금은 GP를 선물할 수 없습니다.";
        var (mine, _) = AwardPointsCore(av, 0, 0, "");
        long left = Math.Max(0, tuning.GiftDailyGp - GiftSum("from_account", av.AccountId, Program.KstDay(now)));
        return $"가진 GP : {mine.Gp:N0}\n오늘 더 보낼 수 있는 GP : {left:N0}\n/송금 이름 1000 처럼 입력하세요."
            + (GetLevel(av.Id)?.Level < tuning.GiftLevel ? $"\n레벨 {tuning.GiftLevel}부터 보낼 수 있습니다." : "\n보낸 GP는 되돌릴 수 없습니다.");
    });

    internal GiftReply SendGift(AvatarRecord av, string name, long gp, DateTimeOffset now, ServerTuning tuning, bool isOperator = false) => _db.Transaction(() =>
    {
        if (tuning.GiftDailyGp <= 0) return new GiftReply("지금은 GP를 선물할 수 없습니다.");
        if (gp < Program.MinGift) return new($"{Program.MinGift} GP부터 보낼 수 있습니다.");
        if (FindPerson(name) is not { } who) return new(NoSuchPerson);
        string theirs = AccountOf(who.Id), day = Program.KstDay(now);
        if (string.Equals(theirs, av.AccountId, StringComparison.OrdinalIgnoreCase)) return new("내 아바타에게는 보낼 수 없습니다.");
        if (GetLevel(av.Id) is not { } me) return new(NoSuchPerson);
        if (me.Level < tuning.GiftLevel) return new($"레벨 {tuning.GiftLevel}부터 GP를 보낼 수 있습니다. 지금은 레벨 {me.Level}입니다.");
        if (!isOperator && IsRefused(theirs, av.AccountId)) return new("상대가 선물을 받지 않습니다.");
        long left = tuning.GiftDailyGp - GiftSum("from_account", av.AccountId, day);
        if (gp > left) return new(left < Program.MinGift ? "오늘은 더 보낼 수 없습니다. 밤 12시가 지나면 다시 보낼 수 있습니다." : $"오늘은 {left:N0} GP까지 더 보낼 수 있습니다.");
        var (mine, _) = AwardPointsCore(av, 0, 0, ""); // 지금 잔액
        if (gp > mine.Gp) return new($"GP가 모자랍니다. 지금 {mine.Gp:N0} GP를 가지고 있습니다.");
        long has = Convert.ToInt64(_db.Query("SELECT gp FROM avatars WHERE id = ?;", who.Id).Single()["gp"]);
        if (has + gp > MaxGp || tuning.GiftReceiveGp > 0 && GiftSum("to_account", theirs, day) + gp > tuning.GiftReceiveGp)
            return new($"{who.Name} 님은 오늘 그만큼 받을 수 없습니다."); // 상대가 얼마를 받았는지는 알려 주지 않는다
        var from = AdjustPointsCore(av.Id, (int)-gp, 0, "Gift to " + who.Name);
        var to = AdjustPointsCore(who.Id, (int)gp, 0, "Gift from " + av.Name);
        if (!from.Ok || !to.Ok) throw new InvalidOperationException("GP 선물을 저장하지 못했습니다."); // 한쪽만 바뀌지 않게 되돌린다
        _db.Execute("DELETE FROM gp_gifts WHERE day < ? AND (told = 1 OR day < ?);", day, Program.KstDay(now.AddDays(-KeepGiftDays)));
        _db.Execute("INSERT INTO gp_gifts (day, from_account, from_name, to_account, to_avatar, gp) VALUES (?, ?, ?, ?, ?, ?);", day, av.AccountId, av.Name, theirs, who.Id, gp);
        long id = Convert.ToInt64(_db.Query("SELECT MAX(id) AS id FROM gp_gifts;").Single()["id"]);
        return new($"{who.Name} 님에게 {gp:N0} GP를 보냈습니다.\n남은 GP : {from.NewGp:N0}", id, who.Id, gp, from.NewGp, to.NewGp);
    });

    internal void GiftTold(long id) => _db.Execute("UPDATE gp_gifts SET told = 1 WHERE id = ?;", id);

    /// <summary>아바타가 받고 아직 알리지 않은 선물을 돌려주고 알린 것으로 적는다.</summary>
    internal List<(string From, long Gp)> TakeUntoldGifts(long avatarId) => _db.Transaction(() =>
    {
        var gifts = _db.Query("SELECT from_name, gp FROM gp_gifts WHERE to_avatar = ? AND told = 0 ORDER BY id;", avatarId).ConvertAll(r => ((string)r["from_name"]!, Convert.ToInt64(r["gp"])));
        if (gifts.Count > 0) _db.Execute("UPDATE gp_gifts SET told = 1 WHERE to_avatar = ? AND told = 0;", avatarId);
        return gifts;
    });
}
