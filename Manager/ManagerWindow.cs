using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FourLeafServer;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace FourLeafManager;

/// <summary>
/// 관리 프로그램의 기능(서버 시작·중지, 상태 읽기, 관리 명령, 설정). 화면은 <see cref="Skin.SkinWindow"/> 가 그린다.
/// 화면의 XAML 은 아래 이름표의 x:Name 을 모두 갖고 있어야 한다.
/// </summary>
public abstract class ManagerWindow : Window
{
    protected const string AppTitle = "4LEAF 서버 관리";
    private const int MaxLogLines = 6000;

    private readonly ServerController _server;
    private readonly ManagerSettings _prefs;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Forms.NotifyIcon _tray = new();
    private readonly ObservableCollection<AdminSession> _users = [];
    private readonly ObservableCollection<AdminChatRoom> _chatRooms = [];
    private readonly ObservableCollection<AdminDiceRoom> _diceRooms = [];
    private readonly ObservableCollection<AdminHall> _halls = [];
    private readonly ObservableCollection<AccountRow> _accounts = [];
    private readonly ObservableCollection<AdminLogLine> _log = [];
    private Forms.ToolStripMenuItem _trayStart = null!, _trayStop = null!;
    private bool _allowClose, _tookOver, _retired;
    private bool _weatherBusy;
    private long _weatherRetryAt;
    private string? _weatherNow;
    private ServerState? _shownState;

    private T Part<T>([CallerMemberName] string name = "") where T : class
        => FindName(name) as T ?? throw new InvalidOperationException($"화면에 {name} 이 없습니다.");

    // 화면의 이름표
    private ListBox Nav => Part<ListBox>();
    private Button StartButton => Part<Button>();
    private Button StopButton => Part<Button>();
    private Button RestartButton => Part<Button>();
    private Button GameButton => Part<Button>();
    private FrameworkElement PageHome => Part<FrameworkElement>();
    private TextBlock TileUsers => Part<TextBlock>();
    private TextBlock TileUsersSub => Part<TextBlock>();
    private TextBlock TileChat => Part<TextBlock>();
    private TextBlock TileChatSub => Part<TextBlock>();
    private TextBlock TileDice => Part<TextBlock>();
    private TextBlock TileDiceSub => Part<TextBlock>();
    private TextBlock TileAccounts => Part<TextBlock>();
    private TextBlock TileAccountsSub => Part<TextBlock>();
    private TextBox NoticeText => Part<TextBox>();
    private Button NoticeButton => Part<Button>();
    private FrameworkElement PageUsers => Part<FrameworkElement>();
    private Button UserNoticeButton => Part<Button>();
    private Button UserKickButton => Part<Button>();
    private DataGrid UserGrid => Part<DataGrid>();
    private FrameworkElement PageRooms => Part<FrameworkElement>();
    private TabItem ChatTab => Part<TabItem>();
    private TextBox ChatRoomTitle => Part<TextBox>();
    private Button ChatRenameButton => Part<Button>();
    private Button ChatPasswordButton => Part<Button>();
    private Button ChatNoticeButton => Part<Button>();
    private DataGrid ChatGrid => Part<DataGrid>();
    private TabItem DiceTab => Part<TabItem>();
    private Button DiceNoticeButton => Part<Button>();
    private DataGrid DiceGrid => Part<DataGrid>();
    private DataGrid HallGrid => Part<DataGrid>();
    private FrameworkElement PageAccounts => Part<FrameworkElement>();
    private TextBox AccountSearch => Part<TextBox>();
    private Button AccountRefreshButton => Part<Button>();
    private FrameworkElement AccountPanel => Part<FrameworkElement>();
    private TextBlock AccountTitle => Part<TextBlock>();
    private FrameworkElement AvatarEdit1 => Part<FrameworkElement>();
    private FrameworkElement AvatarEdit2 => Part<FrameworkElement>();
    private FrameworkElement AvatarEdit3 => Part<FrameworkElement>();
    private TextBlock AvatarName1 => Part<TextBlock>();
    private TextBlock AvatarName2 => Part<TextBlock>();
    private TextBlock AvatarName3 => Part<TextBlock>();
    private TextBox EditLevel1 => Part<TextBox>();
    private TextBox EditLevel2 => Part<TextBox>();
    private TextBox EditLevel3 => Part<TextBox>();
    private TextBox EditGp1 => Part<TextBox>();
    private TextBox EditGp2 => Part<TextBox>();
    private TextBox EditGp3 => Part<TextBox>();
    private TextBox EditFp1 => Part<TextBox>();
    private TextBox EditFp2 => Part<TextBox>();
    private TextBox EditFp3 => Part<TextBox>();
    private PasswordBox EditPassword => Part<PasswordBox>();
    private TextBlock AccountsOff => Part<TextBlock>();
    private DataGrid AccountGrid => Part<DataGrid>();
    private FrameworkElement PageLog => Part<FrameworkElement>();
    private CheckBox LogPacketsBox => Part<CheckBox>();
    private CheckBox LogFollowBox => Part<CheckBox>();
    private TextBox LogSearch => Part<TextBox>();
    private ListBox LogList => Part<ListBox>();
    private FrameworkElement PageMonitor => Part<FrameworkElement>();
    private TabControl MonitorTabs => Part<TabControl>();
    private TextBlock MonitorStatus => Part<TextBlock>();
    private TextBlock MonitorGpStatus => Part<TextBlock>();
    private Button MonitorRefreshButton => Part<Button>();
    private DataGrid MonitorTrafficGrid => Part<DataGrid>();
    private DataGrid MonitorChatGrid => Part<DataGrid>();
    private DataGrid MonitorGameGrid => Part<DataGrid>();
    private DataGrid MonitorGpGrid => Part<DataGrid>();
    private TextBox MonitorPacketLimit => Part<TextBox>();
    private TextBox MonitorTrafficLimit => Part<TextBox>();
    private TextBox MonitorGpLimit => Part<TextBox>();
    private CheckBox MonitorGpActivityOnly => Part<CheckBox>();
    private TextBox MonitorTerms => Part<TextBox>();
    private readonly ObservableCollection<AdminTraffic> _monitorTraffic = [];
    private bool _monitorLoading, _monitorUnsupported;
    private long _monitorLastTick;
    private FrameworkElement PageSettings => Part<FrameworkElement>();
    private FrameworkElement PageDiceSettings => Part<FrameworkElement>();
    private TabControl SettingsTabs => Part<TabControl>();
    private TabControl DiceTabs => Part<TabControl>();
    private TextBox DiceBotTarget => Part<TextBox>();
    private ComboBox DiceBotDifficulty => Part<ComboBox>();
    private CheckBox DiceBotChat => Part<CheckBox>();
    private CheckBox DiceBotItems => Part<CheckBox>();
    private DataGrid DiceMapBonuses => Part<DataGrid>();
    private IEnumerable<DiceMapReward> DiceMapRows => DiceMapBonuses.Items.Cast<DiceMapReward>();
    private Button BuildButton => Part<Button>();
    private ComboBox SetBind => Part<ComboBox>();
    private TextBox SetPort => Part<TextBox>();
    private TextBox SetChannelCount => Part<TextBox>();
    private TextBox SetChannelLimit => Part<TextBox>();
    private TextBox SetRegionLimit => Part<TextBox>();
    private TextBox SetRegionLimits => Part<TextBox>();
    private TextBox SetDb => Part<TextBox>();
    private TextBox SetClient => Part<TextBox>();
    private TextBox SetNews => Part<TextBox>();
    private TextBox SetMapNotice => Part<TextBox>();
    private TextBox SetRegistrationNotice => Part<TextBox>();
    private TextBox SetDiceNoticeFirst => Part<TextBox>();
    private TextBox SetDiceNoticeSecond => Part<TextBox>();
    private TextBox SetOperators => Part<TextBox>();
    private TextBox SetGp => Part<TextBox>();
    private TextBox SetFp => Part<TextBox>();
    private TextBox SetAttendanceFp => Part<TextBox>();
    private DataGrid ShopPriceGrid => Part<DataGrid>();
    private TextBox ShopPriceSearch => Part<TextBox>();
    private CheckBox ShopPriceCustomOnly => Part<CheckBox>();
    private TextBlock ShopPriceStatus => Part<TextBlock>();
    private List<ShopProduct> _shopProducts = [];
    private StackPanel SetSessionRules => Part<StackPanel>();
    private StackPanel SetSpeechRules => Part<StackPanel>();
    private StackPanel SetSeminarRules => Part<StackPanel>();
    private StackPanel SetShopRules => Part<StackPanel>();
    private readonly List<(ServerTuning.NumericField Field, TextBox Input)> _tuningInputs = [];
    private TextBox DiceWinFp => Part<TextBox>();
    private CheckBox SetLogPackets => Part<CheckBox>();
    private ComboBox SetTheme => Part<ComboBox>();
    private CheckBox SetAutoStart => Part<CheckBox>();
    private CheckBox SetSeoulWeather => Part<CheckBox>();
    private Button WeatherNowButton => Part<Button>();
    private TextBlock WeatherStatus => Part<TextBlock>();
    private RadioButton CloseMinimize => Part<RadioButton>();
    private RadioButton CloseTray => Part<RadioButton>();

    private protected ManagerWindow(ServerController server, ManagerSettings prefs)
    {
        _server = server;
        _prefs = prefs;
    }

    /// <summary>화면(XAML)을 읽은 뒤 파생 창이 한 번 부른다.</summary>
    protected void Setup()
    {
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/clover.ico"));

        UserGrid.ItemsSource = _users;
        ChatGrid.ItemsSource = _chatRooms;
        DiceGrid.ItemsSource = _diceRooms;
        HallGrid.ItemsSource = _halls;
        AccountGrid.ItemsSource = _accounts;
        LogList.ItemsSource = _log;
        MonitorTrafficGrid.ItemsSource = _monitorTraffic;
        MonitorTerms.Text = string.Join(Environment.NewLine, ServerConfig.NormalizeModerationTerms(_server.Settings.ModerationTerms));
        CollectionViewSource.GetDefaultView(_accounts).Filter = AccountFilter;
        CollectionViewSource.GetDefaultView(_log).Filter = LogFilter;

        SetupTray();
        _server.Changed += ShowState;
        _server.LogReceived += AppendLog;
        _timer.Tick += async (_, _) =>
        {
            await _server.PollAsync();
            if (PageMonitor.IsVisible && WindowState != WindowState.Minimized && !_monitorUnsupported && Environment.TickCount64 - _monitorLastTick >= 5000)
                await RefreshMonitoringAsync(includeGp: false);
            await AutoWeatherAsync();
        };
        Nav.SelectedIndex = 0;
        LoadSettingsPage();
        LoadDiceSettingsPage();
        ShowState();
        Loaded += async (_, _) => await FirstRunAsync();
    }

    private async Task FirstRunAsync()
    {
        if (!_tookOver && _server.SettingsError is { } err) ShowBanner(err, error: true);
        await _server.PollAsync();
        if (_retired) return;
        _timer.Start();
        if (!_tookOver && _prefs.AutoStartServer && _server.State == ServerState.Stopped) await StartServerAsync();
    }

    /// <summary>테마를 바꿀 때 먼저 떠 있던 창의 자리와 보던 내용을 이어받는다.</summary>
    internal virtual void TakeOver(ManagerWindow old)
    {
        _tookOver = true;
        var r = old.WindowState == WindowState.Normal ? new Rect(old.Left, old.Top, old.Width, old.Height) : old.RestoreBounds;
        WindowStartupLocation = WindowStartupLocation.Manual;
        (Left, Top, Width, Height) = (r.Left, r.Top, r.Width, r.Height);
        WindowState = old.WindowState;

        foreach (var line in old._log) _log.Add(line);
        LogPacketsBox.IsChecked = old.LogPacketsBox.IsChecked;
        LogFollowBox.IsChecked = old.LogFollowBox.IsChecked;
        LogSearch.Text = old.LogSearch.Text;
        CollectionViewSource.GetDefaultView(_log).Refresh();
        NoticeText.Text = old.NoticeText.Text;
        AccountSearch.Text = old.AccountSearch.Text;
        MonitorTabs.SelectedIndex = old.MonitorTabs.SelectedIndex;
        MonitorPacketLimit.Text = old.MonitorPacketLimit.Text;
        MonitorTrafficLimit.Text = old.MonitorTrafficLimit.Text;
        MonitorGpLimit.Text = old.MonitorGpLimit.Text;
        MonitorGpActivityOnly.IsChecked = old.MonitorGpActivityOnly.IsChecked;
        MonitorTerms.Text = old.MonitorTerms.Text;
        SettingsTabs.SelectedIndex = old.SettingsTabs.SelectedIndex;
        DiceTabs.SelectedIndex = old.DiceTabs.SelectedIndex;
        DiceBotTarget.Text = old.DiceBotTarget.Text;
        DiceBotDifficulty.SelectedIndex = old.DiceBotDifficulty.SelectedIndex;
        DiceBotChat.IsChecked = old.DiceBotChat.IsChecked;
        DiceBotItems.IsChecked = old.DiceBotItems.IsChecked;
        DiceWinFp.Text = old.DiceWinFp.Text;
        old.CommitDiceMapEdit();
        DiceMapBonuses.ItemsSource = old.DiceMapRows.Select(row => row with { }).ToList();
        SetDiceNoticeFirst.Text = old.SetDiceNoticeFirst.Text;
        SetDiceNoticeSecond.Text = old.SetDiceNoticeSecond.Text;
        Nav.SelectedIndex = old.Nav.SelectedIndex;
    }

    /// <summary>새 창에 자리를 넘기고 닫는다. 프로그램은 끝나지 않는다.</summary>
    internal void Retire()
    {
        _retired = _allowClose = true;
        _server.Changed -= ShowState;
        _server.LogReceived -= AppendLog;
        Close();
    }

    // ───────────────────────── 서버 시작·중지 ─────────────────────────

    private async Task<bool> StartServerAsync()
    {
        HideBanner();
        try { await _server.StartAsync(); return true; }
        catch (Exception ex) { ShowBanner("서버를 시작하지 못했습니다. " + ex.Message, error: true); return false; }
    }

    private async Task<bool> StopServerAsync(bool confirm = true)
    {
        int online = _server.Snapshot?.Sessions.Count ?? 0;
        if (confirm && online > 0 && !Ask($"지금 {online}명이 접속해 있습니다. 모두 접속이 끊깁니다. 계속할까요?")) return false;
        try { await _server.StopAsync(); return true; }
        catch (Exception ex) { ShowBanner("서버를 중지하지 못했습니다. " + ex.Message, error: true); return false; }
    }

    protected async void Start_Click(object sender, RoutedEventArgs e) => await StartServerAsync();
    protected async void Stop_Click(object sender, RoutedEventArgs e) => await StopServerAsync();

    protected async void Restart_Click(object sender, RoutedEventArgs e)
    {
        if (await StopServerAsync()) await StartServerAsync();
    }

    protected async void Game_Click(object sender, RoutedEventArgs e)
    {
        if (_server.State == ServerState.Stopped && !await StartServerAsync()) return;
        if (!File.Exists(_server.GameExe)) { ShowBanner("4Leaf.exe 를 찾지 못했습니다: " + _server.GameExe, error: true); return; }
        try { Process.Start(new ProcessStartInfo(_server.GameExe) { WorkingDirectory = _server.RootDir, UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception ex) { ShowBanner("게임을 실행하지 못했습니다. " + ex.Message, error: true); }
    }

    protected async void Build_Click(object sender, RoutedEventArgs e)
    {
        HideBanner();
        try { await _server.BuildAsync(); ShowBanner("서버를 새로 빌드했습니다."); }
        catch (Exception ex) { ShowBanner(ex.Message, error: true); }
    }

    // ───────────────────────── 상태 표시 ─────────────────────────

    /// <summary>서버 상태 글자를 화면에 맞게 보여 준다. 실행 중이 아니면 snap 은 null.</summary>
    private protected abstract void ShowServerState(ServerState state, AdminSnapshot? snap, string text, string detail, string color);

    /// <summary>현황 화면의 지역별 접속자와 서버 정보.</summary>
    private protected abstract void ShowOverview(AdminSnapshot? snap);

    private protected abstract void ShowBanner(string text, bool error = false);
    private protected abstract void HideBanner();

    /// <summary>확인을 받는 창.</summary>
    private protected abstract MessageBoxResult ShowQuestion(string text, MessageBoxButton buttons);

    /// <summary>보낼 메시지를 입력받는다. 그만두면 null.</summary>
    private protected abstract string? AskMessage(string target);

    private void ShowState()
    {
        var state = _server.State;
        var snap = _server.Snapshot;
        bool running = state == ServerState.Running && snap is not null;

        (string text, string color) = state switch
        {
            ServerState.Running => ("서버 실행 중", "#2E7D32"),
            ServerState.Starting => ("서버를 시작하는 중...", "#F9A825"),
            ServerState.Building => ("서버를 빌드하는 중... (처음에는 1분쯤 걸립니다)", "#F9A825"),
            ServerState.Stopping => ("서버를 중지하는 중...", "#F9A825"),
            ServerState.External => ("관리할 수 없는 서버가 실행 중", "#C62828"),
            _ => ("서버 꺼짐", "#9AA5A0"),
        };
        string detail = running ? $"{snap!.Bind}:{snap.Port} · 켜진 지 {DurationConverter.Text(DateTimeOffset.Now - snap.StartedAt)} · 접속 {snap.Sessions.Count}명"
            : state == ServerState.External ? $"다른 프로그램(Docker 서버 등)이 {_server.ConfiguredPort} 포트를 쓰고 있습니다."
            : state == ServerState.Stopped ? "[서버 시작] 을 누르면 켜집니다." : "";
        ShowServerState(state, running ? snap : null, text, detail, color);

        StartButton.IsEnabled = state is ServerState.Stopped or ServerState.External;
        StopButton.IsEnabled = RestartButton.IsEnabled = running;
        GameButton.IsEnabled = !_server.Busy;
        NoticeButton.IsEnabled = AccountRefreshButton.IsEnabled = running;
        MonitorRefreshButton.IsEnabled = running && !_monitorLoading;
        WeatherNowButton.IsEnabled = running && !_weatherBusy;
        BuildButton.IsEnabled = state is ServerState.Stopped or ServerState.External;
        AccountsOff.Visibility = running ? Visibility.Collapsed : Visibility.Visible;

        _trayStart.Enabled = StartButton.IsEnabled;
        _trayStop.Enabled = running;
        _tray.Text = running ? $"4LEAF 서버 실행 중 · 접속 {snap!.Sessions.Count}명" : "4LEAF " + (state == ServerState.External ? "다른 서버 실행 중" : text.Split("...")[0]);

        ShowSnapshot(snap);
        if (_shownState != state)
        {
            _shownState = state;
            _monitorUnsupported = false;
            if (!running)
            {
                _accounts.Clear();
                _monitorTraffic.Clear();
                MonitorChatGrid.ItemsSource = MonitorGameGrid.ItemsSource = MonitorGpGrid.ItemsSource = null;
                MonitorStatus.Text = "서버가 실행되면 운영 기록을 조회할 수 있습니다.";
                MonitorGpStatus.Text = "";
            }
            else if (PageAccounts.IsVisible) _ = LoadAccountsAsync();
            else if (PageMonitor.IsVisible) _ = RefreshMonitoringAsync(includeGp: true);
        }
        UpdateButtons();
    }

    private void ShowSnapshot(AdminSnapshot? s)
    {
        var sessions = s?.Sessions ?? [];
        var chat = s?.ChatRooms ?? [];
        var dice = s?.DiceRooms ?? [];
        GridSync.Sync(UserGrid, _users, sessions, x => x.Sid);
        GridSync.Sync(ChatGrid, _chatRooms, chat, x => (x.Town, x.RoomId));
        GridSync.Sync(DiceGrid, _diceRooms, dice, x => (x.Town, x.RoomId));
        GridSync.Sync(HallGrid, _halls, s?.Halls ?? [], x => (x.Name, x.Title));

        int playing = sessions.Count(x => x.Avatar.Length > 0);
        TileUsers.Text = s is null ? "-" : playing.ToString("N0");
        TileUsersSub.Text = s is null ? " " : sessions.Count > playing ? $"로그인 중 {sessions.Count - playing}" : "아바타로 활동 중";
        TileChat.Text = s is null ? "-" : chat.Count(r => r.Count > 0).ToString("N0");
        TileChatSub.Text = s is null ? " " : $"전체 방 {chat.Count}";
        TileDice.Text = s is null ? "-" : dice.Count.ToString("N0");
        TileDiceSub.Text = s is null ? " " : $"게임 중 {dice.Count(r => r.Playing)}";
        TileAccounts.Text = s is null ? "-" : s.AccountCount.ToString("N0");
        TileAccountsSub.Text = s is null ? " " : $"아바타 {s.AvatarCount:N0}";

        ShowOverview(s);
        ChatTab.Header = $"채팅방 ({chat.Count})";
        DiceTab.Header = $"방 현황 ({dice.Count})";
    }

    private void UpdateButtons()
    {
        UserKickButton.IsEnabled = UserGrid.SelectedItem is not null;
        UserNoticeButton.IsEnabled = UserGrid.SelectedItem is AdminSession { Avatar.Length: > 0 };
        var room = ChatGrid.SelectedItem as AdminChatRoom;
        ChatRoomTitle.IsEnabled = ChatRenameButton.IsEnabled = room is not null;
        ChatPasswordButton.IsEnabled = room is { HasPassword: true };
        ChatNoticeButton.IsEnabled = room is { Count: > 0 };
        DiceNoticeButton.IsEnabled = DiceGrid.SelectedItem is not null;
    }

    protected void Selection_Changed(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    protected void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UIElement[] pages = [PageHome, PageUsers, PageRooms, PageDiceSettings, PageAccounts, PageMonitor, PageLog, PageSettings];
        for (int i = 0; i < pages.Length; i++) pages[i].Visibility = i == Nav.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
        if (PageAccounts.Visibility == Visibility.Visible) _ = LoadAccountsAsync();
        if (PageLog.Visibility == Visibility.Visible) ScrollLog();
        if (PageMonitor.Visibility == Visibility.Visible) _ = RefreshMonitoringAsync(includeGp: true);
    }

    protected async void MonitorRefresh_Click(object sender, RoutedEventArgs e) => await RefreshMonitoringAsync(includeGp: true);

    private async Task RefreshMonitoringAsync(bool includeGp)
    {
        if (_retired || _monitorLoading || _server.State != ServerState.Running) return;
        _monitorLastTick = Environment.TickCount64;
        if (!TryNumber(MonitorPacketLimit, 1, 10_000, out int packets) ||
            !TryNumber(MonitorTrafficLimit, 1, 10_000, out int kib))
        {
            if (includeGp) ShowBanner("접속 부하 기준은 1~10,000 사이로 입력하세요.", error: true);
            return;
        }
        int gp = 0;
        if (includeGp && !TryNumber(MonitorGpLimit, 1, int.MaxValue, out gp))
        {
            ShowBanner("GP 조회 기준은 1 이상의 정수로 입력하세요.", error: true);
            return;
        }
        int? pid = _server.Snapshot?.Pid;
        MonitorRefreshButton.IsEnabled = false;
        _monitorLoading = true;
        try
        {
            var response = await _server.SendAsync(new("monitor")
            {
                MinimumGpIncrease = includeGp ? gp : null,
                GpActivityOnly = MonitorGpActivityOnly.IsChecked == true,
                PacketRateThreshold = packets,
                TrafficRateThreshold = kib,
            });
            if (_retired || _server.State != ServerState.Running || _server.Snapshot?.Pid != pid) return;
            if (response.Monitoring is not { } data)
            {
                _monitorUnsupported = response.Message?.Contains("모르는 명령", StringComparison.Ordinal) == true;
                MonitorStatus.Text = _monitorUnsupported ? "운영 모니터링을 사용하려면 업데이트된 서버로 다시 시작하세요."
                    : response.Message ?? "운영 기록을 조회하지 못했습니다.";
                return;
            }
            _monitorUnsupported = false;
            GridSync.Sync(MonitorTrafficGrid, _monitorTraffic, data.Traffic, row => row.Sid);
            if (MonitorChatGrid.ItemsSource is not List<AdminWatchEvent> chat || !chat.SequenceEqual(data.Chat))
                MonitorChatGrid.ItemsSource = data.Chat;
            if (MonitorGameGrid.ItemsSource is not List<AdminWatchEvent> game || !game.SequenceEqual(data.Game))
                MonitorGameGrid.ItemsSource = data.Game;
            if (data.Gp is { } rows)
            {
                MonitorGpGrid.ItemsSource = rows;
                MonitorGpStatus.Text = $"{data.GpDate} 한국 시간 · {rows.Count:N0}개 계정";
            }
            else if (!MonitorGpStatus.Text.StartsWith(data.GpDate, StringComparison.Ordinal))
            {
                MonitorGpGrid.ItemsSource = null;
                MonitorGpStatus.Text = "";
            }
            MonitorStatus.Text = $"{DateTime.Now:HH:mm:ss} 기준 · 현재 접속 {data.Traffic.Count:N0} · 부하 기준 이상 {data.Traffic.Count(x => x.Elevated):N0}";
        }
        catch (Exception ex)
        {
            if (!_retired && _server.State == ServerState.Running)
                MonitorStatus.Text = "운영 기록 조회 실패. " + ex.Message;
        }
        finally
        {
            _monitorLoading = false;
            if (!_retired) MonitorRefreshButton.IsEnabled = _server.State == ServerState.Running;
        }
    }

    protected async void MonitorSaveTerms_Click(object sender, RoutedEventArgs e)
    {
        var lines = MonitorTerms.Text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Any(word => word.Length is < 2 or > 32 || word.Any(char.IsControl)))
        {
            ShowBanner("감시 단어는 줄마다 2~32자로 입력하세요.", error: true);
            return;
        }
        var terms = ServerConfig.NormalizeModerationTerms(lines);
        if (terms.Length > ServerConfig.ModerationTermLimit)
        {
            ShowBanner($"중복을 제외한 감시 단어가 {terms.Length:N0}개입니다. 최대 {ServerConfig.ModerationTermLimit:N0}개까지 저장할 수 있습니다.", error: true);
            return;
        }
        var next = _server.Settings with { ModerationTerms = terms.Length == 0 ? null : terms.ToList() };
        try { _server.SaveSettings(next); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowBanner("감시 단어를 저장하지 못했습니다. " + ex.Message, error: true);
            return;
        }
        MonitorTerms.Text = string.Join(Environment.NewLine, terms);
        if (_server.State == ServerState.Running)
            await RunAsync(new("applySettings") { Settings = next });
        else ShowBanner("감시 단어를 저장했습니다. 서버를 시작하면 적용됩니다.");
    }

    // ───────────────────────── 서울 날씨 ─────────────────────────

    /// <summary>6시와 18시(한국 시각)를 지난 뒤 아직 적용하지 않았으면 적용한다. 실패하면 10분 뒤에 다시 해 본다.</summary>
    private async Task AutoWeatherAsync()
    {
        if (_retired || _weatherBusy || !_prefs.SeoulWeather || _server.State != ServerState.Running || Environment.TickCount64 < _weatherRetryAt) return;
        if (_prefs.SeoulWeatherAt is { } at && WeatherForecast.Kst(at) >= WeatherForecast.LastSlot(WeatherForecast.Kst(DateTime.UtcNow))) return;
        await ApplySeoulWeatherAsync();
    }

    private async Task<(bool Ok, string Message)> ApplySeoulWeatherAsync()
    {
        _weatherBusy = true;
        WeatherNowButton.IsEnabled = false;
        string? error = null;
        try
        {
            var now = DateTime.UtcNow;
            var kst = WeatherForecast.Kst(now);
            var hours = await SeoulWeather.GetAsync(kst);
            var res = await _server.SendAsync(new("setWeather") { WeatherHours = hours });
            if (res.Ok)
            {
                _prefs.SeoulWeatherAt = now;
                _weatherNow = WeatherForecast.Describe(hours[kst.Hour]);
                try { _prefs.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            else error = res.Message is not { } m || m.StartsWith("모르는 명령", StringComparison.Ordinal)
                ? "켜져 있는 서버가 이 기능이 없는 이전 버전입니다. 새로 빌드한 뒤 다시 시작하세요." : m;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            error = ex.Message;
        }
        finally
        {
            _weatherBusy = false;
            WeatherNowButton.IsEnabled = _server.State == ServerState.Running;
        }
        _weatherRetryAt = error is null ? 0 : Environment.TickCount64 + 10 * 60 * 1000;
        ShowWeatherStatus(error);
        return (error is null, error ?? $"서울 날씨를 모든 마을에 적용했습니다. 지금 {_weatherNow}.");
    }

    private void ShowWeatherStatus(string? error = null)
        => WeatherStatus.Text = error is not null ? "적용하지 못했습니다. " + error
            : _prefs.SeoulWeatherAt is { } at ? $"마지막 적용 {WeatherForecast.Kst(at):MM-dd HH:mm}" + (_weatherNow is null ? "" : $" · 그때 날씨 {_weatherNow}")
            : "아직 적용하지 않았습니다.";

    protected async void WeatherNow_Click(object sender, RoutedEventArgs e)
    {
        if (_weatherBusy) return;
        var (ok, message) = await ApplySeoulWeatherAsync();
        if (!_retired) ShowBanner(message, error: !ok);
    }

    // ───────────────────────── 관리 명령 ─────────────────────────

    /// <summary>서버에 명령을 보내고 결과를 알림 줄에 보여 준다.</summary>
    private async Task<bool> RunAsync(AdminRequest request)
    {
        try
        {
            var res = await _server.SendAsync(request);
            ShowBanner(res.Message ?? (res.Ok ? "완료했습니다." : "실패했습니다."), error: !res.Ok);
            await _server.PollAsync();
            return res.Ok;
        }
        catch (Exception ex)
        {
            ShowBanner("서버와 통신하지 못했습니다. " + ex.Message, error: true);
            return false;
        }
    }

    protected async void Notice_Click(object sender, RoutedEventArgs e)
    {
        if (await RunAsync(new("notice") { Text = NoticeText.Text })) NoticeText.Clear();
    }

    private async Task SendMessageAsync(string target, AdminRequest to)
    {
        if (AskMessage(target) is { } text) await RunAsync(to with { Text = text });
    }

    protected async void UserNotice_Click(object sender, RoutedEventArgs e)
    {
        if (UserGrid.SelectedItem is AdminSession s) await SendMessageAsync($"{s.Avatar} ({s.Account})", new("notice") { Sid = s.Sid });
    }

    protected async void UserKick_Click(object sender, RoutedEventArgs e)
    {
        if (UserGrid.SelectedItem is not AdminSession s) return;
        string who = s.Account.Length > 0 ? $"{s.Avatar} ({s.Account})" : $"#{s.Sid} ({s.Remote})";
        if (Ask($"{who} 의 접속을 끊을까요?")) await RunAsync(new("kick") { Sid = s.Sid });
    }

    protected void ChatGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ChatRoomTitle.IsKeyboardFocused) ChatRoomTitle.Text = (ChatGrid.SelectedItem as AdminChatRoom)?.Title ?? "";
        UpdateButtons();
    }

    protected async void ChatRename_Click(object sender, RoutedEventArgs e)
    {
        if (ChatGrid.SelectedItem is AdminChatRoom r) await RunAsync(new("renameRoom") { Town = r.Town, RoomId = r.RoomId, Title = ChatRoomTitle.Text });
    }

    protected async void ChatPassword_Click(object sender, RoutedEventArgs e)
    {
        if (ChatGrid.SelectedItem is AdminChatRoom r && Ask($"'{r.Title}' 방의 비밀번호를 풀까요? 누구나 들어갈 수 있게 됩니다."))
            await RunAsync(new("clearRoomPassword") { Town = r.Town, RoomId = r.RoomId });
    }

    protected async void ChatNotice_Click(object sender, RoutedEventArgs e)
    {
        if (ChatGrid.SelectedItem is AdminChatRoom r) await SendMessageAsync($"'{r.Title}' 방 ({r.Count}명)", new("notice") { Town = r.Town, RoomId = r.RoomId });
    }

    protected async void DiceNotice_Click(object sender, RoutedEventArgs e)
    {
        if (DiceGrid.SelectedItem is AdminDiceRoom r) await SendMessageAsync($"'{r.Title}' 방", new("notice") { Town = r.Town, RoomId = r.RoomId });
    }

    // ───────────────────────── 계정 ─────────────────────────

    private (FrameworkElement Row, TextBlock Name, TextBox Level, TextBox Gp, TextBox Fp)[] AvatarSlots() =>
    [
        (AvatarEdit1, AvatarName1, EditLevel1, EditGp1, EditFp1),
        (AvatarEdit2, AvatarName2, EditLevel2, EditGp2, EditFp2),
        (AvatarEdit3, AvatarName3, EditLevel3, EditGp3, EditFp3),
    ];

    private async Task LoadAccountsAsync()
    {
        if (_server.State != ServerState.Running) return;
        try
        {
            var res = await _server.SendAsync(new("accounts"));
            var rows = (res.Accounts ?? []).Select(a => new AccountRow(a)).ToList();
            GridSync.Sync(AccountGrid, _accounts, rows, r => r.Account.Id);
            RefreshAccountPanel();
        }
        catch (Exception ex) { ShowBanner("계정 목록을 읽지 못했습니다. " + ex.Message, error: true); }
    }

    protected async void AccountRefresh_Click(object sender, RoutedEventArgs e) => await LoadAccountsAsync();

    private bool AccountFilter(object o)
    {
        string q = AccountSearch.Text.Trim();
        return q.Length == 0 || o is AccountRow r &&
            (r.Account.Id.Contains(q, StringComparison.OrdinalIgnoreCase)
             || r.Account.RealName.Contains(q, StringComparison.OrdinalIgnoreCase)
             || r.Account.Avatars.Any(v => v.Name.Contains(q, StringComparison.OrdinalIgnoreCase)));
    }

    protected void AccountSearch_TextChanged(object sender, TextChangedEventArgs e) => CollectionViewSource.GetDefaultView(_accounts).Refresh();

    protected void AccountGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshAccountPanel();

    private void RefreshAccountPanel()
    {
        var row = AccountGrid.SelectedItem as AccountRow;
        AccountPanel.IsEnabled = row is not null;
        AccountTitle.Text = row is null
            ? "계정을 고르세요"
            : $"{row.Account.Id}" + (string.IsNullOrEmpty(row.Account.RealName) ? "" : $" ({row.Account.RealName})") + $" · 아바타 {row.Account.Avatars.Count}/3";
        var slots = AvatarSlots();
        var avatars = row?.Account.Avatars ?? [];
        for (int i = 0; i < slots.Length; i++)
        {
            var (panel, name, level, gp, fp) = slots[i];
            if (i < avatars.Count)
            {
                var av = avatars[i];
                panel.IsEnabled = true;
                name.Text = $"{i + 1}. {av.Name}";
                name.ToolTip = av.Name;
                level.Text = av.Level.ToString();
                gp.Text = av.Gp.ToString();
                fp.Text = av.Fp.ToString();
            }
            else
            {
                panel.IsEnabled = false;
                name.Text = $"{i + 1}. (비어 있음)";
                name.ToolTip = null;
                level.Clear();
                gp.Clear();
                fp.Clear();
            }
        }
        EditPassword.Clear();
    }

    private static bool TryNumber(TextBox box, int min, int max, out int value)
        => int.TryParse(box.Text.Trim(), NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;

    protected async void AvatarSave_Click(object sender, RoutedEventArgs e)
    {
        if (AccountGrid.SelectedItem is not AccountRow row) return;
        if (sender is not FrameworkElement { Tag: string tag } || !int.TryParse(tag, out int idx)) return;
        if (idx < 0 || idx >= row.Account.Avatars.Count) return;
        var av = row.Account.Avatars[idx];
        var (_, _, editLevel, editGp, editFp) = AvatarSlots()[idx];
        if (!TryNumber(editLevel, 1, 255, out int level)) { ShowBanner("레벨은 1 ~ 255 숫자로 입력하세요.", error: true); return; }
        if (!TryNumber(editGp, 0, 2_000_000_000, out int gp)) { ShowBanner("GP 는 0 ~ 2,000,000,000 숫자로 입력하세요.", error: true); return; }
        if (!TryNumber(editFp, 0, ushort.MaxValue, out int fp)) { ShowBanner("FP 는 0 ~ 65,535 숫자로 입력하세요.", error: true); return; }
        // 바꾼 값만 보낸다: 화면을 띄워 둔 사이 게임에서 바뀐 값을 옛 값으로 덮지 않는다
        var req = new AdminRequest("setAvatar")
        {
            AvatarId = av.Id,
            Level = level == av.Level ? null : level,
            Gp = gp == av.Gp ? null : gp,
            Fp = fp == av.Fp ? null : fp,
        };
        if (req is { Level: null, Gp: null, Fp: null }) { ShowBanner("바뀐 값이 없습니다."); return; }
        if (!await RunAsync(req)) return;

        // 저장하지 않은 다른 칸의 입력과 새 비밀번호는 목록을 다시 읽은 뒤에도 남긴다
        var slots = AvatarSlots();
        var kept = new List<(int Slot, long AvatarId, TextBox Box, string Text)>();
        for (int i = 0; i < Math.Min(slots.Length, row.Account.Avatars.Count); i++)
        {
            if (i == idx) continue;
            var other = row.Account.Avatars[i];
            foreach (var (box, saved) in new[] { (slots[i].Level, other.Level.ToString()), (slots[i].Gp, other.Gp.ToString()), (slots[i].Fp, other.Fp.ToString()) })
                if (box.Text != saved) kept.Add((i, other.Id, box, box.Text));
        }
        string password = EditPassword.Password;
        bool sameAccount = AccountGrid.SelectedItem is AccountRow before && before.Account.Id == row.Account.Id;
        await LoadAccountsAsync();
        if (!sameAccount || AccountGrid.SelectedItem is not AccountRow now || now.Account.Id != row.Account.Id) return;
        foreach (var (slot, avatarId, box, text) in kept)
            if (slot < now.Account.Avatars.Count && now.Account.Avatars[slot].Id == avatarId) box.Text = text;
        EditPassword.Password = password;
    }

    protected async void Password_Click(object sender, RoutedEventArgs e)
    {
        if (AccountGrid.SelectedItem is not AccountRow row) return;
        if (EditPassword.Password.Length == 0) { EditPassword.Focus(); return; }
        if (!Ask($"'{row.Account.Id}' 의 비밀번호를 바꿀까요?")) return;
        if (await RunAsync(new("setPassword") { Account = row.Account.Id, Password = EditPassword.Password })) EditPassword.Clear();
    }

    protected async void AccountDelete_Click(object sender, RoutedEventArgs e)
    {
        if (AccountGrid.SelectedItem is not AccountRow row) return;
        string avatars = row.Account.Avatars.Count == 0 ? "" : $"\n아바타({string.Join(", ", row.Account.Avatars.Select(a => a.Name))})와 가방·카드도 함께 지워집니다.";
        if (!Ask($"'{row.Account.Id}' 계정을 지울까요?{avatars}\n되돌릴 수 없습니다.")) return;
        if (await RunAsync(new("deleteAccount") { Account = row.Account.Id })) await LoadAccountsAsync();
    }

    // ───────────────────────── 로그 ─────────────────────────

    private static bool IsPacketLine(string t) => t.StartsWith("  C->S", StringComparison.Ordinal) || t.StartsWith("  S->C", StringComparison.Ordinal);

    private bool LogFilter(object o)
        => o is AdminLogLine l && (LogPacketsBox.IsChecked == true || !IsPacketLine(l.Text))
           && (LogSearch.Text.Length == 0 || l.Text.Contains(LogSearch.Text, StringComparison.OrdinalIgnoreCase));

    private void AppendLog(IReadOnlyList<AdminLogLine> lines)
    {
        foreach (var l in lines) _log.Add(l);
        while (_log.Count > MaxLogLines) _log.RemoveAt(0);
        ScrollLog();
    }

    private void ScrollLog()
    {
        if (LogFollowBox.IsChecked == true && PageLog.IsVisible && LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[^1]);
    }

    protected void LogFilter_Changed(object sender, RoutedEventArgs e)
    {
        CollectionViewSource.GetDefaultView(_log).Refresh();
        ScrollLog();
    }

    private static string LogText(System.Collections.IEnumerable lines)
        => string.Join(Environment.NewLine, lines.Cast<AdminLogLine>().Select(l => $"{l.Time.ToLocalTime():yyyy-MM-dd HH:mm:ss} {l.Text}"));

    protected void LogList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.C || Keyboard.Modifiers != ModifierKeys.Control || LogList.SelectedItems.Count == 0) return;
        try { Clipboard.SetText(LogText(LogList.SelectedItems.Cast<AdminLogLine>().OrderBy(l => _log.IndexOf(l)))); }
        catch (System.Runtime.InteropServices.COMException) { ShowBanner("클립보드를 다른 프로그램이 쓰고 있어 복사하지 못했습니다.", error: true); }
        e.Handled = true;
    }

    protected void LogClear_Click(object sender, RoutedEventArgs e) => _log.Clear();

    protected void LogSave_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { FileName = $"4leaf-server-{DateTime.Now:yyyyMMdd-HHmmss}.log", Filter = "로그 (*.log)|*.log|모든 파일|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        try { File.WriteAllText(dlg.FileName, LogText(LogList.Items), new UTF8Encoding(true)); ShowBanner("저장했습니다: " + dlg.FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowBanner("저장하지 못했습니다. " + ex.Message, error: true); }
    }

    // ───────────────────────── 설정 ─────────────────────────

    private string DefaultDb => Path.Combine(_server.ServerDir, "4leaf.db");
    private static string Lines(string s) => s.Replace("\r\n", "\n").Replace("\n\r", "\n").Replace("\n", "\r\n");

    private static readonly (Theme Theme, string Name)[] ThemeNames =
        [(Theme.SimpleDark, "어둡게"), (Theme.SimpleLight, "밝게")];

    private void LoadTuningFields(ServerTuning tuning)
    {
        if (_tuningInputs.Count == 0)
        {
            var groups = new Dictionary<string, StackPanel>
            {
                ["Session"] = SetSessionRules,
                ["Speech"] = SetSpeechRules,
                ["Seminar"] = SetSeminarRules,
                ["Shop"] = SetShopRules,
            };
            foreach (var field in ServerTuning.Fields)
            {
                var group = groups[field.Group];
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var input = new TextBox
                {
                    Width = 78,
                    Margin = new Thickness(8, 0, 0, 0),
                    ToolTip = $"입력 범위 {field.Min:N0}~{field.Max:N0} · 기본값 {field.Read(ServerTuning.Defaults):N0}",
                };
                System.Windows.Automation.AutomationProperties.SetName(input, field.Label);
                DockPanel.SetDock(input, Dock.Right);
                var label = new TextBlock { Text = field.Label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
                label.SetResourceReference(StyleProperty, "Label");
                row.Children.Add(input);
                row.Children.Add(label);
                group.Children.Add(row);
                _tuningInputs.Add((field, input));
            }
        }

        foreach (var (field, input) in _tuningInputs)
            input.Text = field.Read(tuning).ToString(CultureInfo.InvariantCulture);
    }

    // ── 상품별 가격 ──

    private void LoadShopProducts()
    {
        CommitShopPriceEdit();
        var s = _server.Settings;
        uint? selected = (ShopPriceGrid.SelectedItem as ShopProduct)?.Key;
        _shopProducts = ShopProducts.Load(s.ClientDir ?? _server.RootDir, s.ShopPrices, (s.Tuning ?? ServerTuning.Defaults).Normalized());
        ShopPriceGrid.ItemsSource = _shopProducts;
        ShopPriceGrid.SelectedItem = _shopProducts.Find(p => p.Key == selected);
        FilterShopProducts();
    }

    private void CommitShopPriceEdit()
    {
        ShopPriceGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        ShopPriceGrid.CommitEdit(DataGridEditingUnit.Row, true);
    }

    private void FilterShopProducts()
    {
        CommitShopPriceEdit(); // 편집 중에는 목록을 거를 수 없다
        string text = ShopPriceSearch.Text.Trim();
        bool customOnly = ShopPriceCustomOnly.IsChecked == true;
        var view = CollectionViewSource.GetDefaultView(_shopProducts);
        view.Filter = o => o is ShopProduct p && (!customOnly || p.IsCustom) && (text.Length == 0 || p.Matches(text));
        ShopPriceStatus.Text = _shopProducts.Any(p => p.DefaultGp is not null)
            ? $"{view.Cast<object>().Count():N0}개 표시 · 전체 {_shopProducts.Count:N0}개 · 가격을 바꾼 상품 {_shopProducts.Count(p => p.IsCustom):N0}개"
            : "게임 폴더에서 DBInfo.pak을 읽지 못해 상품 목록을 표시할 수 없습니다. 저장된 가격은 그대로 유지됩니다.";
    }

    protected void ShopPriceSearch_TextChanged(object sender, TextChangedEventArgs e) => FilterShopProducts();
    protected void ShopPriceCustomOnly_Changed(object sender, RoutedEventArgs e) => FilterShopProducts();

    protected void ShopPriceClear_Click(object sender, RoutedEventArgs e)
    {
        CommitShopPriceEdit();
        var selected = ShopPriceGrid.SelectedItems.OfType<ShopProduct>().ToList();
        if (selected.Count == 0) { ShowBanner("기본 GP로 되돌릴 상품을 표에서 고르세요.", error: true); return; }
        foreach (var product in selected) product.PriceText = "";
        FilterShopProducts();
        ShowBanner($"상품 {selected.Count:N0}개의 적용 GP를 비웠습니다. 설정을 저장하면 기본 GP로 팝니다.");
    }

    private void LoadSettingsPage()
    {
        var s = _server.Settings;
        string bind = s.Bind ?? "127.0.0.1";
        SetBind.Items.Clear();
        SetBind.Items.Add(new ComboBoxItem { Content = "이 PC 에서만 (127.0.0.1)", Tag = "127.0.0.1" });
        SetBind.Items.Add(new ComboBoxItem { Content = "다른 PC 에서도 (0.0.0.0, 방화벽 허용 필요)", Tag = "0.0.0.0" });
        if (bind is not ("127.0.0.1" or "0.0.0.0")) SetBind.Items.Add(new ComboBoxItem { Content = bind, Tag = bind });
        SetBind.SelectedItem = SetBind.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == bind);
        SetPort.Text = (s.Port ?? ServerSettings.DefaultPort).ToString();
        SetChannelCount.Text = (s.ChannelCount ?? ServerSettings.DefaultChannelCount).ToString();
        SetChannelLimit.Text = (s.ChannelLimit ?? 0).ToString();
        SetRegionLimit.Text = (s.RegionLimit ?? 0).ToString();
        SetRegionLimits.Text = string.Join(Environment.NewLine, (s.RegionLimits ?? []).OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}"));
        SetDb.Text = s.DbPath ?? DefaultDb;
        SetClient.Text = s.ClientDir ?? _server.RootDir;
        SetNews.Text = Lines(s.News ?? ServerConfig.DefaultNews);
        SetMapNotice.Text = Lines(s.MapNotice ?? ServerConfig.DefaultMapNotice);
        SetRegistrationNotice.Text = Lines(s.RegistrationNotice ?? ServerConfig.DefaultRegistrationNotice);
        SetOperators.Text = string.Join(", ", s.Operators ?? []);
        SetGp.Text = (s.StartGp ?? ServerSettings.DefaultStartGp).ToString();
        SetFp.Text = (s.StartFp ?? ServerSettings.DefaultStartFp).ToString();
        SetAttendanceFp.Text = (s.AttendanceFp ?? ServerSettings.DefaultAttendanceFp).ToString();
        LoadTuningFields((s.Tuning ?? ServerTuning.Defaults).Normalized());
        LoadShopProducts();
        SetLogPackets.IsChecked = s.LogPackets ?? true;

        SetTheme.Items.Clear();
        foreach (var (theme, name) in ThemeNames) SetTheme.Items.Add(new ComboBoxItem { Content = name, Tag = theme });
        SetTheme.SelectedIndex = Array.FindIndex(ThemeNames, t => t.Theme == _prefs.Theme);
        SetAutoStart.IsChecked = _prefs.AutoStartServer;
        SetSeoulWeather.IsChecked = _prefs.SeoulWeather;
        ShowWeatherStatus();
        (_prefs.CloseToTray ? CloseTray : CloseMinimize).IsChecked = true;
    }

    private void LoadDiceSettingsPage()
    {
        var settings = _server.Settings;
        (SetDiceNoticeFirst.Text, SetDiceNoticeSecond.Text) = ServerConfig.DiceNoticeLines(settings.DiceNotice ?? ServerConfig.DefaultDiceNotice);
        DiceBotTarget.Text = (settings.D1BotTargetCost ?? ServerConfig.DefaultD1BotTargetCost).ToString();
        DiceBotDifficulty.SelectedIndex = Math.Clamp(settings.D1BotDifficulty ?? 2, 0, ServerConfig.D1BotAuto);
        DiceBotChat.IsChecked = settings.D1BotChat ?? true;
        DiceBotItems.IsChecked = settings.D1BotItems ?? false;
        DiceWinFp.Text = (settings.D1WinFp ?? ServerSettings.DefaultD1WinFp).ToString();
        DiceMapBonuses.ItemsSource = DiceMapRewards.Load(settings.ClientDir ?? _server.RootDir, settings.D1MapBonuses);
    }

    /// <summary>게임 폴더가 바뀌면 맵 이름과 크기를 다시 읽는다. 입력해 둔 적용 GP 는 그대로 둔다.</summary>
    private void ReloadDiceMapNames()
    {
        CommitDiceMapEdit();
        var typed = DiceMapRows.ToDictionary(row => row.Id, row => row.BonusText);
        var rows = DiceMapRewards.Load(_server.Settings.ClientDir ?? _server.RootDir, _server.Settings.D1MapBonuses);
        foreach (var row in rows)
            if (typed.TryGetValue(row.Id, out var text)) row.BonusText = text;
        DiceMapBonuses.ItemsSource = rows;
    }

    private void CommitDiceMapEdit()
    {
        DiceMapBonuses.CommitEdit(DataGridEditingUnit.Cell, true);
        DiceMapBonuses.CommitEdit(DataGridEditingUnit.Row, true);
    }

    protected void DiceUseDefaultGp_Click(object sender, RoutedEventArgs e)
    {
        CommitDiceMapEdit();
        DiceMapBonuses.ItemsSource = DiceMapRows
            .Where(row => ServerConfig.DefaultD1MapBonuses.ContainsKey(row.Id))
            .Select(row => row with { BonusText = row.DefaultGp.ToString(CultureInfo.InvariantCulture) })
            .ToList();
        ShowBanner("맵별 GP를 기본값으로 채웠습니다. 주사위 설정을 저장하면 다음 경기부터 적용됩니다.");
    }

    protected void DiceUseRecommendedGp_Click(object sender, RoutedEventArgs e)
    {
        CommitDiceMapEdit();
        int count = 0;
        foreach (var row in DiceMapRows)
        {
            if (row.RecommendedGp is not int gp) continue;
            row.BonusText = gp.ToString(CultureInfo.InvariantCulture);
            count++;
        }
        DiceMapBonuses.Items.Refresh();
        if (count == 0)
            ShowBanner("게임 폴더에서 맵 크기를 읽지 못했습니다. GP를 직접 입력할 수 있습니다.", error: true);
        else
            ShowBanner($"{count}개 맵의 추천 GP를 입력했습니다. 주사위 설정을 저장하면 다음 경기부터 적용됩니다.");
    }

    protected async void DiceSettingsSave_Click(object sender, RoutedEventArgs e)
    {
        if (!TryNumber(DiceBotTarget, 1, 2000, out int target))
        {
            ShowBanner("봇 목표 소환 수치는 1~2000으로 입력하세요.", error: true);
            return;
        }
        if (!TryNumber(DiceWinFp, 0, ushort.MaxValue, out int winFp))
        {
            ShowBanner("승리 보상은 0~65,535 FP로 입력하세요.", error: true);
            return;
        }
        CommitDiceMapEdit();
        var bonuses = new Dictionary<uint, int>();
        foreach (var row in DiceMapRows)
        {
            if (!int.TryParse(row.BonusText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bonus) || bonus is < 0 or > ServerConfig.MaxD1MapBonus)
            {
                ShowBanner($"{row.Name}의 적용 GP는 0~100,000 사이로 입력하세요.", error: true);
                DiceMapBonuses.SelectedItem = row;
                DiceMapBonuses.ScrollIntoView(row);
                return;
            }
            bonuses[row.Id] = bonus;
        }
        bool usesDefaults = bonuses.Count == ServerConfig.DefaultD1MapBonuses.Count &&
            bonuses.All(pair => ServerConfig.DefaultD1MapBonuses.TryGetValue(pair.Key, out int value) && pair.Value == value);

        var next = _server.Settings with
        {
            D1BotTargetCost = target, D1MapBonuses = usesDefaults ? null : bonuses, D1WinFp = winFp,
            D1BotDifficulty = DiceBotDifficulty.SelectedIndex, D1BotChat = DiceBotChat.IsChecked == true,
            D1BotItems = DiceBotItems.IsChecked == true,
            DiceNotice = SaveDiceNoticeText(_server.Settings.DiceNotice),
        };
        try { _server.SaveSettings(next); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowBanner("저장하지 못했습니다. " + ex.Message, error: true);
            return;
        }
        LoadDiceSettingsPage();
        if (_server.State == ServerState.Running)
            await RunAsync(new("applySettings") { Settings = next });
        else ShowBanner("주사위 설정을 저장했습니다.");
    }

    protected void SettingsReload_Click(object sender, RoutedEventArgs e) { LoadSettingsPage(); HideBanner(); }
    protected void DiceSettingsReload_Click(object sender, RoutedEventArgs e) { LoadDiceSettingsPage(); HideBanner(); }

    private string? SaveDiceNoticeText(string? previous)
    {
        string first = SetDiceNoticeFirst.Text.Trim();
        string second = SetDiceNoticeSecond.Text.Trim();
        if ((first, second) == ServerConfig.DiceNoticeLines(previous ?? ServerConfig.DefaultDiceNotice)) return previous;
        string notice = first.Length == 0 ? second : second.Length == 0 ? first : first + "\n" + second;
        return notice.Length == 0 || notice == ServerConfig.DefaultDiceNotice ? null : notice;
    }

    protected async void SettingsSave_Click(object sender, RoutedEventArgs e)
    {
        if (await SaveSettingsAsync()) await ShowThemeAsync();
    }

    /// <summary>고른 테마가 보이는 테마와 다르면 화면을 바꾼다.</summary>
    private async Task ShowThemeAsync()
    {
        var app = (App)Application.Current;
        while (_server.Busy) await Task.Delay(200); // 시작·중지의 결과는 이 창이 받아 알려 준다
        if (_retired || _prefs.Theme == app.Theme) return;
        app.ChangeTheme(_prefs.Theme);
    }

    /// <summary>설정 화면의 값을 저장하고 서버에 적용한다. 값이 잘못됐거나 저장하지 못하면 false.</summary>
    private async Task<bool> SaveSettingsAsync()
    {
        if (!TryNumber(SetPort, 1, 65535, out int port))
            return InvalidSetting(SetPort, "포트는 1~65,535 사이로 입력하세요.");
        if (!TryNumber(SetChannelCount, 1, 20, out int channelCount))
            return InvalidSetting(SetChannelCount, "채널 수는 1~20 사이로 입력하세요.");
        if (!TryNumber(SetChannelLimit, 0, 1000, out int channelLimit))
            return InvalidSetting(SetChannelLimit, "채널당 정원은 0~1,000명 사이로 입력하세요.");
        if (!TryNumber(SetRegionLimit, 0, 1000, out int regionLimit))
            return InvalidSetting(SetRegionLimit, "지역당 정원은 0~1,000명 사이로 입력하세요.");
        var limits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in SetRegionLimits.Text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = line.Split('=', StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || !ServerConfig.KnownAgents.TryGetValue(pair[0], out var canonical) ||
                canonical == "WorldMap" || !int.TryParse(pair[1], out int max) ||
                max is < 0 or > 1000 || !limits.TryAdd(canonical, max))
            {
                return InvalidSetting(SetRegionLimits, $"지역 정원을 확인하세요. {line} (예시 MainStreet=100, 지역마다 한 줄, 0~1000명)");
            }
        }
        if (!TryNumber(SetGp, 0, 2_000_000_000, out int gp))
            return InvalidSetting(SetGp, "시작 GP는 0~2,000,000,000 사이로 입력하세요.");
        if (!TryNumber(SetFp, 0, ushort.MaxValue, out int fp))
            return InvalidSetting(SetFp, "시작 FP는 0~65,535 사이로 입력하세요.");
        if (!TryNumber(SetAttendanceFp, 0, ushort.MaxValue, out int attendanceFp))
            return InvalidSetting(SetAttendanceFp, "출석 보상은 0~65,535 FP로 입력하세요.");
        var tuning = ServerTuning.Defaults;
        foreach (var (field, input) in _tuningInputs)
        {
            if (!TryNumber(input, field.Min, field.Max, out int value))
            {
                return InvalidSetting(input, $"{field.Label} 값은 {field.Min:N0}~{field.Max:N0} 사이로 입력하세요.");
            }
            tuning = field.Write(tuning, value);
        }
        if (tuning.SeminarBonusMinMembers > tuning.SeminarCapacity)
        {
            var input = _tuningInputs.First(x => x.Item1.Write(ServerTuning.Defaults, 7).SeminarBonusMinMembers == 7).Item2;
            return InvalidSetting(input, "보너스 최소 참가 인원은 세미나 정원 상한보다 클 수 없습니다.");
        }
        var prices = new Dictionary<uint, int>();
        CommitShopPriceEdit();
        foreach (var product in _shopProducts)
        {
            if (!product.TryPrice(out int? custom))
            {
                ShopPriceSearch.Text = ""; // 찾기로 가려진 줄이어도 보이게 한다
                ShopPriceCustomOnly.IsChecked = false;
                ShopPriceGrid.SelectedItem = product;
                ShopPriceGrid.ScrollIntoView(product);
                return InvalidSetting(ShopPriceGrid, $"'{product.Name}'의 적용 GP는 1~{ShopProducts.MaxPrice:N0} 사이로 입력하세요. 비우면 기본 GP로 팝니다.");
            }
            if (custom is int price) prices[product.Key] = price;
        }
        string client = SetClient.Text.Trim(), db = SetDb.Text.Trim();
        if (client.Length > 0 && !client.Equals(_server.RootDir, StringComparison.OrdinalIgnoreCase) &&
            !File.Exists(Path.Combine(client, "DBInfo.pak")))
            return InvalidSetting(SetClient, $"클라이언트 폴더에 DBInfo.pak 이 없습니다. {client}");
        if (db.Length > 0 && !Path.IsPathFullyQualified(db))
            return InvalidSetting(SetDb, "DB 파일은 전체 경로로 입력하세요.");

        // 기본값과 같은 항목은 비워 둔다: 나중에 기본값이 바뀌거나 폴더를 옮겨도 따라간다
        static string? OrNull(string v, string def) => v.Length == 0 || v == def ? null : v;
        var old = _server.Settings;
        var next = old with
        {
            Bind = OrNull((string)((ComboBoxItem)SetBind.SelectedItem).Tag, "127.0.0.1"),
            Port = port == ServerSettings.DefaultPort ? null : port,
            ChannelCount = channelCount, ChannelLimit = channelLimit, RegionLimit = regionLimit,
            RegionLimits = limits.Count > 0 ? limits : null,
            DbPath = OrNull(db, DefaultDb),
            ClientDir = OrNull(client, _server.RootDir),
            News = OrNull(SetNews.Text.Trim(), Lines(ServerConfig.DefaultNews)),
            MapNotice = OrNull(SetMapNotice.Text.Trim(), Lines(ServerConfig.DefaultMapNotice)),
            RegistrationNotice = OrNull(SetRegistrationNotice.Text.Trim(), Lines(ServerConfig.DefaultRegistrationNotice)),
            AttendanceFp = attendanceFp,
            Tuning = tuning == ServerTuning.Defaults ? null : tuning,
            ShopPrices = prices.Count == 0 ? null : prices,
            Operators = SetOperators.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            StartGp = gp == ServerSettings.DefaultStartGp ? null : gp,
            StartFp = fp == ServerSettings.DefaultStartFp ? null : fp,
            LogPackets = SetLogPackets.IsChecked == true ? null : false,
        };
        try
        {
            _server.SaveSettings(next);
            _prefs.Theme = (Theme)((ComboBoxItem)SetTheme.SelectedItem).Tag;
            _prefs.AutoStartServer = SetAutoStart.IsChecked == true;
            _prefs.SeoulWeather = SetSeoulWeather.IsChecked == true;
            _prefs.CloseToTray = CloseTray.IsChecked == true;
            _prefs.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowBanner("설정을 저장하지 못했습니다. " + ex.Message, error: true);
            return false;
        }
        LoadSettingsPage();
        if (old.ClientDir != next.ClientDir) ReloadDiceMapNames();

        if (_server.State != ServerState.Running) { ShowBanner("설정을 저장했습니다."); return true; }
        if (!await RunAsync(new("applySettings") { Settings = next })) return true;
        bool needRestart = (old.Bind, old.Port, old.DbPath, old.ClientDir) != (next.Bind, next.Port, next.DbPath, next.ClientDir) ||
            (old.ChannelCount ?? ServerSettings.DefaultChannelCount) != channelCount ||
            (old.ChannelLimit ?? 0) != channelLimit || (old.RegionLimit ?? 0) != regionLimit ||
            (old.RegionLimits?.Count ?? 0) != limits.Count ||
            (old.RegionLimits?.Any(p => !limits.TryGetValue(p.Key, out int n) || n != p.Value) ?? false);
        if (!needRestart) { ShowBanner("설정을 저장하고 실행 중인 서버에 적용했습니다."); return true; }
        if (Ask("접속 설정을 적용하려면 서버를 다시 시작해야 합니다. 지금 다시 시작할까요?"))
        {
            if (await StopServerAsync() && await StartServerAsync()) ShowBanner("설정을 저장하고 서버를 다시 시작했습니다.");
        }
        else ShowBanner("설정을 저장했습니다. 변경한 접속 설정은 서버를 다시 시작하면 적용됩니다.");
        return true;
    }

    private bool InvalidSetting(FrameworkElement input, string message)
    {
        for (DependencyObject? node = input; node is not null; node = LogicalTreeHelper.GetParent(node))
        {
            if (node is not TabItem tab) continue;
            SettingsTabs.SelectedItem = tab;
            break;
        }
        ShowBanner(message, error: true);
        input.Dispatcher.BeginInvoke(() => { input.Focus(); input.BringIntoView(); }, DispatcherPriority.Loaded);
        return false;
    }

    protected void BrowseDb_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Title = "DB 파일 고르기(없는 이름이면 새로 만듭니다)", Filter = "SQLite DB (*.db)|*.db|모든 파일|*.*", OverwritePrompt = false };
        if (Path.GetDirectoryName(SetDb.Text) is { } d && Directory.Exists(d)) dlg.InitialDirectory = d;
        if (dlg.ShowDialog(this) == true) SetDb.Text = dlg.FileName;
    }

    protected void BrowseClient_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "DBInfo.pak 이 있는 클라이언트 폴더 고르기" };
        if (Directory.Exists(SetClient.Text)) dlg.InitialDirectory = SetClient.Text;
        if (dlg.ShowDialog(this) == true) SetClient.Text = dlg.FolderName;
    }

    // ───────────────────────── 창 닫기·알림 영역 ─────────────────────────

    private void SetupTray()
    {
        using (var ico = Application.GetResourceStream(new Uri("pack://application:,,,/clover.ico")).Stream)
            _tray.Icon = new System.Drawing.Icon(ico, Forms.SystemInformation.SmallIconSize);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("창 열기", null, (_, _) => ShowFromTray());
        menu.Items.Add(new Forms.ToolStripSeparator());
        _trayStart = new Forms.ToolStripMenuItem("서버 시작", null, async (_, _) => { if (!await StartServerAsync()) ShowFromTray(); });
        _trayStop = new Forms.ToolStripMenuItem("서버 중지", null, async (_, _) => await StopServerAsync());
        menu.Items.Add(_trayStart);
        menu.Items.Add(_trayStop);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("프로그램 종료", null, async (_, _) => await ExitAsync());
        _tray.ContextMenuStrip = menu;
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowFromTray(); };
        _tray.Visible = true;
    }

    internal void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    internal void AllowClose() => _allowClose = true;

    /// <summary>X 는 끄지 않고 작업 표시줄로 내린다(설정에 따라 알림 영역으로 숨긴다).</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_allowClose) return;
        e.Cancel = true;
        if (_prefs.CloseToTray) Hide();
        else WindowState = WindowState.Minimized;
        if (_prefs.CloseHintShown) return;
        _tray.ShowBalloonTip(5000, AppTitle, "프로그램은 계속 실행 중입니다. 완전히 끝내려면 [프로그램 종료] 를 누르세요.", Forms.ToolTipIcon.Info);
        _prefs.CloseHintShown = true;
        try { _prefs.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _timer.Stop();
        _tray.Visible = false;
        _tray.Dispose();
        if (!_retired) Application.Current.Shutdown();
    }

    protected async void Exit_Click(object sender, RoutedEventArgs e) => await ExitAsync();

    private protected abstract string ExitQuestion { get; }

    private async Task ExitAsync()
    {
        if (_server.Busy) { ShowFromTray(); ShowBanner("서버 작업이 끝난 뒤 종료해 주세요.", error: true); return; }
        if (_server.State == ServerState.Running)
        {
            ShowFromTray();
            var answer = ShowQuestion(ExitQuestion, MessageBoxButton.YesNoCancel);
            if (answer == MessageBoxResult.Cancel) return;
            if (answer == MessageBoxResult.Yes && !await StopServerAsync(confirm: false)) return;
        }
        _allowClose = true;
        Close();
    }

    // ───────────────────────── 알림 줄 ─────────────────────────

    private bool Ask(string text)
    {
        ShowFromTray();
        return ShowQuestion(text, MessageBoxButton.OKCancel) == MessageBoxResult.OK;
    }

    protected void BannerClose_Click(object sender, RoutedEventArgs e) => HideBanner();
}
