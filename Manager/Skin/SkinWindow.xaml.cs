using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>관리 프로그램의 화면과 탐색 상태.</summary>
public partial class SkinWindow : ManagerWindow
{
    private readonly ObservableCollection<TownItem> _towns;
    private bool _bannerError;

    internal SkinWindow(ServerController server, ManagerSettings prefs) : base(server, prefs)
    {
        InitializeComponent();
        TitleBar.Match(this);
        _towns = new(Towns.All.Select(t => new TownItem(t)));
        TownList.ItemsSource = _towns;
        Setup();
        CollectionViewSource.GetDefaultView(ChatGrid.ItemsSource).Filter = o => TownList.SelectedItem is not TownItem t
            || o is AdminChatRoom r && r.Town.Equals(t.Town.Code, StringComparison.OrdinalIgnoreCase);
        Nav.SelectionChanged += (_, _) => ShowCaption();
        UserGrid.SelectionChanged += (_, _) =>
        {
            bool none = UserGrid.SelectedItem is null;
            UserNone.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
            UserDetails.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        };
        ChatGrid.SelectionChanged += (_, _) => ShowRoomTexts();
        ShowCaption();
        ShowRoomTexts();
    }

    /// <summary>메뉴 글자에 신고 수처럼 바뀌는 것이 붙는 화면은 Tag 에 제목을 따로 둔다.</summary>
    private void ShowCaption() => Caption.Text = Nav.SelectedItem is ListBoxItem item ? (item.Tag ?? item.Content)?.ToString() ?? "" : "";

    private static readonly string[] RegionNames = ["켈티카의 거리", "레코르다블", "북 하이아칸", "남 하이아칸", "주사위의 잔영", "상공"];

    private protected override void ShowServerState(ServerState state, AdminSnapshot? snap, string text, string detail, string color)
    {
        bool on = snap is not null;
        bool busy = state is ServerState.Starting or ServerState.Building or ServerState.Stopping or ServerState.Restoring;
        StateText.Text = text;
        StateText.ToolTip = detail;
        StateGlyph.SetResourceReference(ForegroundProperty, on ? "StateOn" : busy ? "StateBusy" : state == ServerState.External || color == ErrorColor ? "ErrorInk" : "StateOff");
        SideAddress.Text = snap is null ? "" : $"{snap.Bind}:{snap.Port}";
        OffText.Text = on ? "" : detail.Length > 0 ? $"{text}\n{detail}" : text;
        OffText.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
    }

    private protected override void ShowOverview(AdminSnapshot? s)
    {
        var sessions = s?.Sessions ?? [];
        var counts = new int[RegionNames.Length];
        foreach (var session in sessions)
        {
            int region = Towns.RegionOf(session.Place);
            if (region >= 0) counts[region]++;
        }
        var rows = RegionNames.Select((name, i) => new KeyValuePair<string, string>(name, s is null ? "-" : $"{counts[i]}명")).ToArray();
        // 바뀐 때만 넣는다: 2초마다 다시 넣으면 고른 줄이 풀린다
        if (RegionGrid.ItemsSource is not KeyValuePair<string, string>[] shown || !shown.SequenceEqual(rows)) RegionGrid.ItemsSource = rows;
        foreach (var t in _towns) t.Count = s is null ? null : sessions.Count(x => x.Place.Contains(t.Town.Code, StringComparison.OrdinalIgnoreCase));
        UserCount.Text = s is null ? "-" : $"{sessions.Count} 명";
        InfoRows.ItemsSource = s is null ? null : new KeyValuePair<string, string>[]
        {
            new("시작", $"{s.StartedAt.ToLocalTime():MM-dd HH:mm}"),
            new("가동 시간", DurationConverter.Text(DateTimeOffset.Now - s.StartedAt)),
            new("지금까지 접속", $"{s.TotalConnections:N0}회"),
            new("받은 패킷", $"{s.PacketsIn:N0}"),
            new("보낸 패킷", $"{s.PacketsOut:N0}"),
            new("메모리", $"{s.MemoryBytes / 1048576.0:N0} MB"),
            new("DB", System.IO.Path.GetFileName(s.DbPath)),
        };
    }

    private void ShowRoomTexts()
    {
        var r = ChatGrid.SelectedItem as AdminChatRoom;
        ChatPasswordText.Text = r is null ? "" : r.HasPassword ? "비밀번호가 걸려 있습니다." : "비밀번호가 없습니다.";
        ChatNoticeText.Text = r is null ? "방을 고르세요." : r.Count == 0 ? "방에 사람이 없습니다." : $"방에 있는 {r.Count}명에게 메시지를 보냅니다.";
    }

    private void Town_SelectionChanged(object sender, SelectionChangedEventArgs e) => CollectionViewSource.GetDefaultView(ChatGrid.ItemsSource)?.Refresh();

    /// <summary>고른 마을을 한 번 더 누르면 고르기를 푼다(모든 마을 보기).</summary>
    private void Town_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject d || ItemsControl.ContainerFromElement(TownList, d) is not ListBoxItem { IsSelected: true }) return;
        TownList.SelectedItem = null;
        e.Handled = true;
    }

    // ───────────────────────── 알림과 질문 ─────────────────────────

    private protected override string ExitQuestion
        => "서버가 실행 중입니다. 서버도 함께 끌까요?\n\n예: 서버를 끄고 종료\n아니요: 서버는 켜 두고 관리 프로그램만 종료";

    private protected override MessageBoxResult ShowQuestion(string text, MessageBoxButton buttons) => SkinDialog.Ask(this, text, buttons);
    private protected override void ShowBag(string account, long avatarId, List<ShopProduct> goods, Func<AdminRequest, Task<AdminResponse>> send)
        => new BagWindow(this, account, avatarId, goods, send).ShowDialog();
    private protected override void ShowPointLog(string account, long avatarId, Func<AdminRequest, Task<AdminResponse>> send)
        => new PointLogWindow(this, account, avatarId, send).ShowDialog();
    private protected override bool EditAvatar(string account, long avatarId, string name, Func<AdminRequest, Task<AdminResponse>> send)
    {
        var window = new AvatarWindow(this, account, avatarId, name, send);
        window.ShowDialog();
        return window.Changed;
    }
    private protected override void ShowBlocks(string address, Func<AdminRequest, Task<AdminResponse>> send)
        => new BlockWindow(this, address, send).ShowDialog();
    private protected override void ShowPlannedNotices(Func<AdminRequest, Task<AdminResponse>> send) => new NoticeWindow(this, send).ShowDialog();
    private protected override void ShowRewardEvents(Func<AdminRequest, Task<AdminResponse>> send) => new EventWindow(this, send).ShowDialog();
    private protected override void ShowGuilds(Func<AdminRequest, Task<AdminResponse>> send) => new GuildWindow(this, send).ShowDialog();
    private protected override void ShowCoupons(Func<AdminRequest, Task<AdminResponse>> send) => new CouponWindow(this, send).ShowDialog();
    private protected override void ShowAchievements(Func<AdminRequest, Task<AdminResponse>> send) => new AchievementWindow(this, send).ShowDialog();
    private protected override void ShowFpGoods(List<ShopProduct> goods, Func<AdminRequest, Task<AdminResponse>> send) => new ExchangeWindow(this, goods, send).ShowDialog();
    private protected override void ShowSales(Func<AdminRequest, Task<AdminResponse>> send) => new SaleWindow(this, send).ShowDialog();
    private protected override void ShowQuizzes(Func<AdminRequest, Task<AdminResponse>> send) => new QuizWindow(this, send).ShowDialog();
    private protected override void ShowTournaments(Func<AdminRequest, Task<AdminResponse>> send) => new TournamentWindow(this, send).ShowDialog();
    private protected override bool GiveAll(Func<AdminRequest, Task<AdminResponse>> send)
    {
        var window = new GiftWindow(this, send);
        window.ShowDialog();
        return window.Changed;
    }
    private protected override string? AskMessage(string target) => SkinDialog.AskText(this, "받는 곳: " + target);

    private protected override void ShowBanner(string text, bool error = false)
    {
        BannerText.Text = text;
        _bannerError = error;
        BannerText.SetResourceReference(TextBlock.ForegroundProperty, error ? "ErrorInk" : "Ink");
        Banner.Visibility = Visibility.Visible;
    }

    internal override void TakeOver(ManagerWindow old)
    {
        base.TakeOver(old);
        if (old is SkinWindow { Banner.IsVisible: true } w) ShowBanner(w.BannerText.Text, w._bannerError);
    }

    private protected override void HideBanner() => Banner.Visibility = Visibility.Collapsed;
}

/// <summary>채팅방의 마을 필터 항목.</summary>
internal sealed class TownItem(Town town) : INotifyPropertyChanged
{
    private int? _count;
    public Town Town => town;
    public string CountText => _count is { } c ? $"({c}명)" : "";
    public int? Count
    {
        get => _count;
        set { if (_count == value) return; _count = value; PropertyChanged?.Invoke(this, new(nameof(CountText))); }
    }
    public override string ToString() => $"{town.Name} {CountText}"; // 화면 낭독기가 읽는 이름
    public event PropertyChangedEventHandler? PropertyChanged;
}
