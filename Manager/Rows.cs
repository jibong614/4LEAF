using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using FourLeafServer;

namespace FourLeafManager;

/// <summary>계정 화면의 한 줄(계정당 한 줄, 아바타 최대 3개 요약 표시).</summary>
public sealed record AccountRow(AdminAccount Account)
{
    public string AvatarsText => Account.Avatars.Count == 0
        ? "(없음)"
        : string.Join(", ", Account.Avatars.Select(a => a.Name));
    public string StateText => Account.SuspendedUntil is not null ? "이용 정지"
        : string.Join(", ", new[] { Account.Online ? "접속 중" : "", Account.MutedUntil is not null ? "대화 금지" : "" }.Where(t => t.Length > 0));
    public string MuteText => Account.MutedUntil is not { } until ? ""
        : until == AdminAccount.Forever ? "무기한 대화 금지" : $"{until.ToLocalTime():yyyy-MM-dd HH:mm}까지 대화 금지";
    public string SuspensionText => Account.SuspendedUntil is not { } until ? ""
        : (until == AdminAccount.Forever ? "무기한 이용 정지" : $"{until.ToLocalTime():yyyy-MM-dd HH:mm}까지 이용 정지")
          + (string.IsNullOrEmpty(Account.SuspendReason) ? "" : $" ({Account.SuspendReason})");
    public string AvatarCount => $"{Account.Avatars.Count}/3";
}

/// <summary>차단한 접속 주소 한 줄.</summary>
public sealed record BlockRow(AdminBlock Block)
{
    public string Address => Block.Address;
    public string UntilText => Block.Until == AdminAccount.Forever ? "무기한" : $"{Block.Until.ToLocalTime():yyyy-MM-dd HH:mm}";
    public override string ToString() => $"{Address} {UntilText}"; // 화면 낭독기가 읽는 이름
}

public sealed record NoticeRow(AdminPlannedNotice Notice, DateTimeOffset Now)
{
    public string NextText => Notice.State(Now) switch
    {
        PlannedNoticeState.Sent => "보냄",
        PlannedNoticeState.Missed => "못 보냄 (서버 꺼짐)",
        _ => $"{Notice.At.ToLocalTime():yyyy-MM-dd HH:mm}",
    };
    public string EveryText => Notice.EveryMinutes switch
    {
        0 => "한 번", AdminPlannedNotice.Daily => "매일", AdminPlannedNotice.Weekly => "매주", var m when m % 60 == 0 => $"{m / 60}시간마다", var m => $"{m}분마다",
    };
    public string LastText => Notice.LastAt is { } at ? $"{at.ToLocalTime():MM-dd HH:mm} · {Notice.LastCount:N0}명" : "–";
    public string Body => Notice.Text.Replace('\n', ' ');
    public override string ToString() => $"{NextText} {EveryText} {Body}"; // 화면 낭독기가 읽는 이름
}

public sealed record EventRow(AdminRewardEvent Event, DateTimeOffset Now)
{
    public RewardEventState State => Event.State(Now);
    public string StartText => $"{Event.StartAt.ToLocalTime():MM-dd HH:mm}";
    public string EndText => AdminRewardEvent.EndLabel(Event.EndAt.ToLocalTime(), "MM-dd");
    public string StateText => State switch { RewardEventState.Waiting => "예약", RewardEventState.Running => "진행 중", _ => "끝남" };
    public override string ToString() => $"{Event.Name} {StartText} {EndText} {StateText}"; // 화면 낭독기가 읽는 이름
}

public sealed record CouponRow(AdminCoupon Coupon, DateTimeOffset Now)
{
    public string GiftText => string.Join(", ", new[] { Coupon.Gp > 0 ? $"{Coupon.Gp:N0} GP" : "", Coupon.Fp > 0 ? $"{Coupon.Fp:N0} FP" : "" }.Where(x => x.Length > 0));
    public string UsedText => Coupon.MaxUses > 0 ? $"{Coupon.Used:N0} / {Coupon.MaxUses:N0}명" : $"{Coupon.Used:N0}명";
    /// <summary>쓸 수 있는 마지막 날(한국 날짜).</summary>
    public string UntilText => Coupon.ExpiresAt is { } end ? $"{end.ToOffset(TimeSpan.FromHours(9)).AddSeconds(-1):yyyy-MM-dd}" : "없음";
    public string StateText => Coupon.State(Now) switch { CouponState.Expired => "기한 지남", CouponState.UsedUp => "모두 나감", _ => "사용 가능" };
    public override string ToString() => $"{Coupon.Code} {GiftText} {StateText}"; // 화면 낭독기가 읽는 이름
}

public sealed record AchievementRow(AdminAchievement Goal)
{
    public string GiftText => string.Join(", ", new[] { Goal.Gp > 0 ? $"{Goal.Gp:N0} GP" : "", Goal.Fp > 0 ? $"{Goal.Fp:N0} FP" : "" }.Where(x => x.Length > 0)) is { Length: > 0 } gift ? gift : "없음";
    public string DoneText => $"{Goal.Done:N0}명";
    public string StateText => Goal.On ? "사용" : "쉼";
    public long SortKey => (long)Goal.Kind * 1_000_000 + Goal.Target;
    public override string ToString() => $"{Goal.Name} {Goal.GoalText} {GiftText} {StateText}"; // 화면 낭독기가 읽는 이름
}

public sealed record FpGoodsRow(AdminFpGoods Goods)
{
    public string FpText => $"{Goods.Fp:N0} FP";
    public string DailyText => Goods.Daily > 0 ? $"{Goods.Daily}번" : "제한 없음";
    public string TradedText => $"{Goods.Traded:N0}번";
    public string StateText => Goods.On ? "사용" : "쉼";
    public override string ToString() => $"{Goods.Name} {FpText} {StateText}"; // 화면 낭독기가 읽는 이름
}

public sealed record SaleRow(AdminShopSale Sale, DateTimeOffset Now)
{
    public string ShopName => Sale.Shop.Length == 0 ? "모든 상점" : Enum.TryParse<ShopKind>(Sale.Shop, out var kind) ? ShopRules.NameOf(kind) : Sale.Shop;
    public string PercentText => $"{Sale.Percent}%";
    public string StateText => Sale.Ended(Now) ? "끝남" : Sale.Applies(Now) ? "할인 중" : "쉼";
    public override string ToString() => $"{ShopName} {PercentText} {Sale.WhenText} {StateText}"; // 화면 낭독기가 읽는 이름
}

public sealed record QuizRow(AdminQuiz Quiz, DateTimeOffset Now)
{
    public string LastText => Quiz.LastAt is { } at ? $"{at.ToLocalTime():MM-dd HH:mm}" : "–";
    public string StateText => !Quiz.On ? "쉼" : Quiz.Ready(Now) ? "대기" : "7일 쉬는 중";
    public override string ToString() => $"{Quiz.Question} {Quiz.Answers} {StateText}"; // 화면 낭독기가 읽는 이름
}

public sealed record TournamentRow(AdminTournament Tournament)
{
    public string StartText => $"{Tournament.StartAt.ToLocalTime():MM-dd HH:mm}";
    public string PlayersText => $"{Tournament.Players.Count} / {Tournament.MaxPlayers}명";
    public string PrizeText => Tournament is { Gp1: 0, Gp2: 0 } ? "없음" : $"{Tournament.Gp1:N0} / {Tournament.Gp2:N0} GP";
    public string StateText => Tournament.State switch
    {
        TournamentState.Open => "신청 받는 중", TournamentState.Cancelled => "취소", TournamentState.Done => "우승 " + Tournament.Players.Find(p => p.Place == 1)?.Name,
        _ => $"{Tournament.RoundName(Tournament.Round)} 진행 중",
    };
    public override string ToString() => $"{Tournament.Name} {StartText} {StateText}"; // 화면 낭독기가 읽는 이름
}

public sealed record MatchRow(AdminTournament Tournament, AdminTournamentMatch Match)
{
    public string RoundText => Tournament.RoundName(Match.Round);
    public string A => Tournament.NameOf(Match.A);
    public string B => Match.B is null ? "(상대 없음)" : Tournament.NameOf(Match.B);
    public string WinnerText => Match.Winner is { } w ? Tournament.NameOf(w) : "–";
    /// <summary>운영자가 승자를 정할 수 있는 경기.</summary>
    public bool Playing => Tournament.State == TournamentState.Running && Match.Round == Tournament.Round && Match is { B: not null, Winner: null };
    public override string ToString() => $"{RoundText} {A} {B} {WinnerText}"; // 화면 낭독기가 읽는 이름
}

public sealed record GuildRow(AdminGuild Guild)
{
    public string LeaderName => Guild.Members.Find(m => m.Leader)?.Name ?? "";
    public string CountText => $"{Guild.Members.Count:N0}명";
    public int Online => Guild.Members.Count(m => m.Online);
    public string OnlineText => $"{Online:N0}명";
    public string ThisMonthText => Text(Guild.ThisMonth);
    public string LastMonthText => Text(Guild.LastMonth);
    public int ThisMonthOrder => Guild.ThisMonth?.Rank ?? int.MaxValue; // 전적이 없으면 맨 뒤
    public int LastMonthOrder => Guild.LastMonth?.Rank ?? int.MaxValue;
    private static string Text(GuildScore? s) => s is null ? "" : $"{s.Rank}위 {s.Wins:N0}승 {s.Losses:N0}패";
    public override string ToString() => $"{Guild.Name} {LeaderName} {CountText}"; // 화면 낭독기가 읽는 이름
}

/// <summary>record 로 만들지 않는다. 다시 읽은 줄이 앞의 줄과 같은 값이면 접근성 기능이 없어진 줄로 여겨 화면 낭독기가 읽지 못한다.</summary>
public sealed class GuildMemberRow(AdminGuildMember member)
{
    public AdminGuildMember Member => member;
    public string Role => member.Leader ? "단장" : "단원";
    public string OnlineText => member.Online ? "접속 중" : "";
    public override string ToString() => $"{member.Name} {Role}"; // 화면 낭독기가 읽는 이름
}

public sealed record PlaceRow(string Place, int Count);

public sealed class LocalTimeConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c)
        => value is DateTimeOffset d ? d.ToLocalTime().ToString(p as string ?? "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>초(숫자) 또는 시작 시각(지금까지 지난 시간)을 "1시간 5분"처럼 보여 준다.</summary>
public sealed class DurationConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value switch
    {
        DateTimeOffset d => Text(DateTimeOffset.Now - d),
        long s => Text(TimeSpan.FromSeconds(s)),
        _ => "",
    };

    public static string Text(TimeSpan v)
        => v.TotalSeconds < 60 ? $"{Math.Max(0, (int)v.TotalSeconds)}초"
         : v.TotalHours < 1 ? $"{v.Minutes}분 {v.Seconds}초"
         : v.TotalDays < 1 ? $"{v.Hours}시간 {v.Minutes}분"
         : $"{(int)v.TotalDays}일 {v.Hours}시간";

    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>true 면 매개변수 글자(기본 "예"), false 면 빈칸.</summary>
public sealed class YesConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value is true ? p as string ?? "예" : "";
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>이용 통계 표의 한 줄.</summary>
public sealed class DayRow(AdminDay day)
{
    public string Day => day.Day;
    public string Label => DateTime.ParseExact(day.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("yyyy-MM-dd (ddd)", CultureInfo.GetCultureInfo("ko-KR"));
    public int? Visitors => day.Visitors;
    public int? Logins => day.Logins;
    public int? Peak => day.Peak;
    public string PeakText => day.Peak is not { } peak ? "–" : day.PeakAt is { } at ? $"{peak:N0} ({at.ToOffset(TimeSpan.FromHours(9)):HH:mm})" : $"{peak:N0}";
    public int NewAccounts => day.NewAccounts;
    public long EarnedGp => day.EarnedGp;
    public long ShopGp => day.ShopGp;
}

internal static class GridSync
{
    /// <summary>목록을 새 내용으로 맞춘다. 바뀐 줄만 갈아 끼우고 고른 줄과 정렬을 유지한다.</summary>
    public static void Sync<T>(DataGrid grid, ObservableCollection<T> rows, IReadOnlyList<T> next, Func<T, object> key) where T : notnull
    {
        object? selected = grid.SelectedItem is T sel ? key(sel) : null;
        bool changed = false;
        for (int i = 0; i < next.Count; i++)
        {
            if (i >= rows.Count) { rows.Add(next[i]); changed = true; }
            else if (!EqualityComparer<T>.Default.Equals(rows[i], next[i])) { rows[i] = next[i]; changed = true; }
        }
        while (rows.Count > next.Count) { rows.RemoveAt(rows.Count - 1); changed = true; }
        if (changed && selected is not null)
            grid.SelectedItem = rows.FirstOrDefault(r => key(r).Equals(selected));
    }
}
