using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>관리 프로그램의 화면. 4Leaf 테마와 Simple 테마가 함께 쓴다.</summary>
public partial class SkinWindow : ManagerWindow
{
    private readonly ObservableCollection<TownItem> _towns;
    private bool _bannerError;

    internal SkinWindow(ServerController server, ManagerSettings prefs) : base(server, prefs)
    {
        InitializeComponent();
        _towns = new(Towns.All.Select(t => new TownItem(t, Picture(t.Code))));
        TownList.ItemsSource = _towns;
        Setup();
        CollectionViewSource.GetDefaultView(ChatGrid.ItemsSource).Filter = o => TownList.SelectedItem is not TownItem t
            || o is AdminChatRoom r && r.Town.Equals(t.Town.Code, StringComparison.OrdinalIgnoreCase);
        Nav.SelectionChanged += (_, _) => ShowCaption();
        UserGrid.SelectionChanged += (_, _) =>
        {
            bool none = UserGrid.SelectedItem is null;
            UserNone.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
            UserFigure.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        };
        ChatGrid.SelectionChanged += (_, _) => ShowRoomTexts();
        StateChanged += (_, _) => ShowMaximized();
        ShowCaption();
        ShowRoomTexts();
    }

    /// <summary>테마의 그림. Simple 테마에는 그림이 없어 null 이다.</summary>
    private ImageSource? Picture(string name) => TryFindResource(name) as ImageSource;
    private void ShowCaption() => Caption.Text = $"{AppTitle} - [{(Nav.SelectedItem as ListBoxItem)?.Content}]";

    // ───────────────────────── 상태 표시 ─────────────────────────

    private protected override void ShowServerState(ServerState state, AdminSnapshot? snap, string text, string detail, string color)
    {
        bool on = snap is not null;
        bool busy = state is ServerState.Starting or ServerState.Building or ServerState.Stopping;
        StateBadge.ImageSource = Picture(on ? "on" : busy ? "ready" : "closed");
        StateFigure.Source = Picture(on || busy ? "girl" : "boy");
        AutomationProperties.SetName(StateFigure, text);
        StateText.Text = text;
        StateDetail.Text = detail;
        StateGlyph.SetResourceReference(ForegroundProperty, on ? "StateOn" : busy ? "StateBusy" : state == ServerState.External ? "ErrorInk" : "StateOff");
        SideAddress.Text = snap is null ? "-" : $"{snap.Bind}:{snap.Port}";
        SideUptime.Text = snap is null ? "-" : DurationConverter.Text(DateTimeOffset.Now - snap.StartedAt);
        SideUsers.Text = snap is null ? "-" : $"{snap.Sessions.Count} 명";
        SideState.Text = on || state == ServerState.Stopped ? "누르면 게임을 실행합니다" : text.Split(" (")[0];
        InfoHead.Pic = on || busy ? "m_info" : "m_warn";
        OffText.Text = on ? "" : detail.Length > 0 ? $"{text}\n{detail}" : text;
        OffText.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
    }

    private protected override void ShowOverview(AdminSnapshot? s)
    {
        var sessions = s?.Sessions ?? [];
        MapLabel[] regions = [Region0, Region1, Region2, Region3, Region4, Region5];
        var rows = new KeyValuePair<string, string>[regions.Length];
        for (int i = 0; i < regions.Length; i++)
        {
            int n = sessions.Count(x => Towns.RegionOf(x.Place) == i);
            regions[i].Text = s is null ? "" : $"({n}명)";
            rows[i] = new(AutomationProperties.GetName(regions[i]), s is null ? "-" : $"{n} 명");
        }
        // 바뀐 때만 넣는다: 2초마다 다시 넣으면 고른 줄이 풀린다
        if (RegionGrid.ItemsSource is not KeyValuePair<string, string>[] shown || !shown.SequenceEqual(rows)) RegionGrid.ItemsSource = rows;
        foreach (var t in _towns) t.Count = s is null ? null : sessions.Count(x => x.Place.Contains(t.Town.Code, StringComparison.OrdinalIgnoreCase));
        UserCount.Text = s is null ? "-" : $"{sessions.Count} 명";
        InfoRows.ItemsSource = s is null ? null : new KeyValuePair<string, string>[]
        {
            new("시작", $"{s.StartedAt.ToLocalTime():MM-dd HH:mm}"),
            new("지금까지 접속", $"{s.TotalConnections:N0}회"),
            new("받은 패킷", $"{s.PacketsIn:N0}"),
            new("보낸 패킷", $"{s.PacketsOut:N0}"),
            new("메모리", $"{s.MemoryBytes / 1048576.0:N0} MB"),
            new("DB", System.IO.Path.GetFileName(s.DbPath)),
        };
        // 칸이 좁아 짧은 글로 바꾼다
        if (s is null) TileUsersSub.Text = TileChatSub.Text = TileDiceSub.Text = TileAccountsSub.Text = "서버 꺼짐";
        else
        {
            if (sessions.All(x => x.Avatar.Length > 0)) TileUsersSub.Text = "활동 중";
            TileChatSub.Text = $"전체 방 {s.ChatRooms.Count:N0}";
        }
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
        => "서버가 실행 중입니다. 서버도 함께 끌까요?\n\n" + (Picture("b_yes_0") is null ? "예: 서버를 끄고 종료\n아니요: 서버는" : "Yes: 서버를 끄고 종료\nNo: 서버는") + " 켜 두고 관리 프로그램만 종료";

    private protected override MessageBoxResult ShowQuestion(string text, MessageBoxButton buttons) => SkinDialog.Ask(this, text, buttons);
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

    // ───────────────────────── 창 ─────────────────────────

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ShowMaximized()
    {
        bool max = WindowState == WindowState.Maximized;
        Img.SetGlyph(MaxButton, max ? "\uE923" : "\uE922");
        Img.SetNormal(MaxButton, Picture(max ? "wb_rest_0" : "wb_max_0"));
        Img.SetHover(MaxButton, Picture(max ? "wb_rest_1" : "wb_max_1"));
        Img.SetDown(MaxButton, Picture(max ? "wb_rest_1" : "wb_max_1"));
        string name = max ? "이전 크기로" : "최대화";
        MaxButton.ToolTip = name;
        AutomationProperties.SetName(MaxButton, name);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        PixelScaling.Apply(this, VisualTreeHelper.GetDpi(this));
        ((HwndSource)PresentationSource.FromVisual(this)).AddHook(WndProc);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        PixelScaling.Apply(this, newDpi);
    }

    /// <summary>테두리 없는 창은 최대화하면 작업 표시줄까지 덮으므로 작업 영역 크기로 맞춘다.</summary>
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x24;
        if (msg != WM_GETMINMAXINFO) return IntPtr.Zero;
        var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref mi)) return IntPtr.Zero;
        var info = Marshal.PtrToStructure<MinMaxInfo>(l);
        info.MaxPosition = new() { X = mi.Work.Left - mi.Monitor.Left, Y = mi.Work.Top - mi.Monitor.Top };
        info.MaxSize = new() { X = mi.Work.Right - mi.Work.Left, Y = mi.Work.Bottom - mi.Work.Top };
        var dpi = VisualTreeHelper.GetDpi(this);
        info.MinTrackSize = new()
        {
            X = Math.Min(info.MaxSize.X, (int)(MinWidth * dpi.DpiScaleX)),
            Y = Math.Min(info.MaxSize.Y, (int)(MinHeight * dpi.DpiScaleY)),
        };
        Marshal.StructureToPtr(info, l, false);
        handled = true;
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Pt { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rc { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MinMaxInfo { public Pt Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rc Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}

/// <summary>화면 배율이 정수배면 점을 그대로 키우고, 아니면(125% 등) 부드럽게 키운다.</summary>
internal static class PixelScaling
{
    public static void Apply(Window w, DpiScale dpi)
        => RenderOptions.SetBitmapScalingMode(w, dpi.DpiScaleX % 1 == 0 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
}

/// <summary>마을 간판 한 칸.</summary>
internal sealed class TownItem(Town town, ImageSource? image) : INotifyPropertyChanged
{
    private int? _count;
    public Town Town => town;
    public ImageSource? Image => image;
    public string CountText => _count is { } c ? $"({c}명)" : "";
    public int? Count
    {
        get => _count;
        set { if (_count == value) return; _count = value; PropertyChanged?.Invoke(this, new(nameof(CountText))); }
    }
    public override string ToString() => $"{town.Name} {CountText}"; // 화면 낭독기가 읽는 이름
    public event PropertyChangedEventHandler? PropertyChanged;
}
