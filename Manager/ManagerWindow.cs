using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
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
    private Action? _balloonClick;
    private ReportAlert _reportAlert = new(), _phoneReports = new();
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
    private Button GiveAllButton => Part<Button>();
    private Button CouponButton => Part<Button>();
    private Button AchievementButton => Part<Button>();
    private Button ExchangeButton => Part<Button>();
    private Button SaleButton => Part<Button>();
    private Button QuizButton => Part<Button>();
    private Button TournamentButton => Part<Button>();
    private Button GuildButton => Part<Button>();
    private Button RewardEventButton => Part<Button>();
    private FrameworkElement StopPlanForm => Part<FrameworkElement>();
    private FrameworkElement StopPlanActive => Part<FrameworkElement>();
    private ComboBox StopPlanMinutes => Part<ComboBox>();
    private ComboBox StopPlanAction => Part<ComboBox>();
    private TextBox StopPlanReason => Part<TextBox>();
    private Button StopPlanButton => Part<Button>();
    private TextBlock StopPlanText => Part<TextBlock>();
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
    private Button PlanNoticeButton => Part<Button>();
    private FrameworkElement PageNews => Part<FrameworkElement>();
    private FrameworkElement PageUsers => Part<FrameworkElement>();
    private Button UserNoticeButton => Part<Button>();
    private Button UserKickButton => Part<Button>();
    private Button UserBlockButton => Part<Button>();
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
    private DataGrid DiceRankGrid => Part<DataGrid>();
    private ComboBox DiceRankPeriod => Part<ComboBox>();
    private TextBlock DiceRankStatus => Part<TextBlock>();
    private Button DiceRankRefresh => Part<Button>();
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
    private ComboBox SuspendDays => Part<ComboBox>();
    private TextBox SuspendReason => Part<TextBox>();
    private Button UnsuspendButton => Part<Button>();
    private ComboBox MuteMinutes => Part<ComboBox>();
    private Button UnmuteButton => Part<Button>();
    private Button WatchAccountButton => Part<Button>();
    private TextBlock AccountsOff => Part<TextBlock>();
    private DataGrid AccountGrid => Part<DataGrid>();
    private FrameworkElement PageLog => Part<FrameworkElement>();
    private CheckBox LogPacketsBox => Part<CheckBox>();
    private CheckBox LogFollowBox => Part<CheckBox>();
    private TextBox LogSearch => Part<TextBox>();
    private ListBox LogList => Part<ListBox>();
    private FrameworkElement PageMonitor => Part<FrameworkElement>();
    private TabControl MonitorTabs => Part<TabControl>();
    private DataGrid DaysGrid => Part<DataGrid>();
    private ComboBox DaysBox => Part<ComboBox>();
    private TextBlock DaysStatus => Part<TextBlock>();
    private List<AdminDay>? _days;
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
    private TextBox BlockedWords => Part<TextBox>();
    private ListBoxItem NavHome => Part<ListBoxItem>();
    private ListBoxItem NavUsers => Part<ListBoxItem>();
    private ListBoxItem NavRooms => Part<ListBoxItem>();
    private ListBoxItem NavDice => Part<ListBoxItem>();
    private ListBoxItem NavAccounts => Part<ListBoxItem>();
    private ListBoxItem NavNews => Part<ListBoxItem>();
    private ListBoxItem NavMonitor => Part<ListBoxItem>();
    private ListBoxItem NavRecords => Part<ListBoxItem>();
    private ListBoxItem NavLog => Part<ListBoxItem>();
    private ListBoxItem NavGame => Part<ListBoxItem>();
    private ListBoxItem NavServer => Part<ListBoxItem>();
    private TabItem WatchTab => Part<TabItem>();
    private TabItem WordsTab => Part<TabItem>();
    private TabItem BindTab => Part<TabItem>();
    private TabItem BackupTab => Part<TabItem>();
    private TabItem AppTab => Part<TabItem>();
    private TabItem ReportTab => Part<TabItem>();
    private DataGrid ReportGrid => Part<DataGrid>();
    private CheckBox ReportHandledBox => Part<CheckBox>();
    private Button ReportAccountButton => Part<Button>();
    private Button ReportHandleButton => Part<Button>();
    private DataGrid ActionGrid => Part<DataGrid>();
    private ComboBox ActionGroup => Part<ComboBox>();
    private TextBox ActionSearch => Part<TextBox>();
    private TextBlock ActionStatus => Part<TextBlock>();
    private Button ActionAccountButton => Part<Button>();
    private TextBox WordTry => Part<TextBox>();
    private TextBlock WordTryResult => Part<TextBlock>();
    private readonly ObservableCollection<AdminTraffic> _monitorTraffic = [];
    private readonly ObservableCollection<AdminDiceRank> _diceRanks = [];
    private readonly ObservableCollection<AdminAction> _actions = [];
    private readonly ObservableCollection<AdminReport> _reports = []; // 화면에 보이는 것
    private List<AdminReport> _allReports = [];                       // 처리한 신고까지 받은 것 모두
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
    private FrameworkElement BuildSection => Part<FrameworkElement>();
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
    private StackPanel SetStreakRules => Part<StackPanel>();
    private StackPanel SetGuildRules => Part<StackPanel>();
    private StackPanel SetDicePrizeRules => Part<StackPanel>();
    private StackPanel SetGiftRules => Part<StackPanel>();
    private StackPanel SetMissionRules => Part<StackPanel>();
    private StackPanel SetWeeklyRules => Part<StackPanel>();
    private StackPanel SetLadderRules => Part<StackPanel>();
    private StackPanel SetQuizRules => Part<StackPanel>();
    private StackPanel SetLevelRules => Part<StackPanel>();
    private StackPanel SetSpeechRules => Part<StackPanel>();
    private StackPanel SetSeminarRules => Part<StackPanel>();
    private StackPanel SetShopRules => Part<StackPanel>();
    private readonly List<(ServerTuning.NumericField Field, TextBox Input)> _tuningInputs = [];
    private TextBox DiceWinFp => Part<TextBox>();
    private CheckBox SetLogPackets => Part<CheckBox>();
    private TextBox SetLogKeep => Part<TextBox>();
    private TextBox SetBackupKeep => Part<TextBox>();
    private TextBox SetBackupDir => Part<TextBox>();
    private DataGrid BackupGrid => Part<DataGrid>();
    private Button BackupNowButton => Part<Button>();
    private Button BackupRestoreButton => Part<Button>();
    private TextBlock BackupStatus => Part<TextBlock>();
    private bool _backupBusy;
    private ComboBox SetTheme => Part<ComboBox>();
    private CheckBox SetAutoStart => Part<CheckBox>();
    private CheckBox SetRecover => Part<CheckBox>();
    private CheckBox SetNotifyReports => Part<CheckBox>();
    private CheckBox SetPhoneReports => Part<CheckBox>();
    private CheckBox SetPhoneCrashes => Part<CheckBox>();
    private PasswordBox SetPhoneAddress => Part<PasswordBox>();
    private Button PhoneTestButton => Part<Button>();
    private Button PhoneForgetButton => Part<Button>();
    private TextBlock PhoneStatus => Part<TextBlock>();
    private CheckBox SetSeoulWeather => Part<CheckBox>();
    private Button WeatherNowButton => Part<Button>();
    private TextBlock WeatherStatus => Part<TextBlock>();
    private RadioButton CloseMinimize => Part<RadioButton>();
    private RadioButton CloseTray => Part<RadioButton>();

    private protected ManagerWindow(ServerController server, ManagerSettings prefs)
    {
        _server = server;
        _prefs = prefs;
        _server.RecoverCrashes = prefs.RecoverServer;
    }

    /// <summary>화면(XAML)을 읽은 뒤 파생 창이 한 번 부른다.</summary>
    protected void Setup()
    {
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/clover.ico"));

        UserGrid.ItemsSource = _users;
        ChatGrid.ItemsSource = _chatRooms;
        DiceGrid.ItemsSource = _diceRooms;
        DiceRankGrid.ItemsSource = _diceRanks;
        DiceRankGrid.IsVisibleChanged += async (_, _) => { if (DiceRankGrid.IsVisible) await LoadDiceRanksAsync(); };
        HallGrid.ItemsSource = _halls;
        AccountGrid.ItemsSource = _accounts;
        LogList.ItemsSource = _log;
        MonitorTrafficGrid.ItemsSource = _monitorTraffic;
        ReportGrid.ItemsSource = _reports;
        ActionGrid.ItemsSource = _actions;
        CollectionViewSource.GetDefaultView(_actions).Filter = ActionFilter;
        ActionGroup.Items.Add("전체");
        foreach (var (_, label) in AdminAction.Groups) ActionGroup.Items.Add(label);
        ActionGroup.SelectedIndex = 0;
        ActionGrid.IsVisibleChanged += async (_, _) => { if (ActionGrid.IsVisible) await LoadActionsAsync(); };
        MonitorTerms.Text = string.Join(Environment.NewLine, ServerConfig.NormalizeModerationTerms(_server.Settings.ModerationTerms));
        BlockedWords.Text = string.Join(Environment.NewLine, ServerConfig.NormalizeModerationTerms(_server.Settings.BlockedWords));
        WordTry_TextChanged(this, null!);
        CollectionViewSource.GetDefaultView(_accounts).Filter = AccountFilter;
        CollectionViewSource.GetDefaultView(_log).Filter = LogFilter;

        BackupGrid.IsVisibleChanged += (_, _) => { if (BackupGrid.IsVisible) ShowBackups(); };
        SetupTray();
        if (_server.Packaged) BuildSection.Visibility = Visibility.Collapsed;
        _server.Changed += ShowState;
        _server.LogReceived += AppendLog;
        _server.PlannedRestart += ShowPlannedRestart;
        _server.Crashed += ShowCrash;
        _timer.Tick += async (_, _) =>
        {
            await _server.PollAsync();
            if (PageMonitor.IsVisible && WindowState != WindowState.Minimized && !_monitorUnsupported && Environment.TickCount64 - _monitorLastTick >= 5000)
                await RefreshMonitoringAsync(includeGp: false);
            await AutoWeatherAsync();
        };
        NavHome.IsSelected = true;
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

        (_reportAlert, _phoneReports) = (old._reportAlert, old._phoneReports);
        foreach (var line in old._log) _log.Add(line);
        LogPacketsBox.IsChecked = old.LogPacketsBox.IsChecked;
        LogFollowBox.IsChecked = old.LogFollowBox.IsChecked;
        LogSearch.Text = old.LogSearch.Text;
        CollectionViewSource.GetDefaultView(_log).Refresh();
        NoticeText.Text = old.NoticeText.Text;
        StopPlanMinutes.SelectedIndex = old.StopPlanMinutes.SelectedIndex;
        StopPlanAction.SelectedIndex = old.StopPlanAction.SelectedIndex;
        StopPlanReason.Text = old.StopPlanReason.Text;
        AccountSearch.Text = old.AccountSearch.Text;
        MonitorTabs.SelectedIndex = old.MonitorTabs.SelectedIndex;
        DaysBox.SelectedIndex = old.DaysBox.SelectedIndex;
        MonitorPacketLimit.Text = old.MonitorPacketLimit.Text;
        MonitorTrafficLimit.Text = old.MonitorTrafficLimit.Text;
        MonitorGpLimit.Text = old.MonitorGpLimit.Text;
        MonitorGpActivityOnly.IsChecked = old.MonitorGpActivityOnly.IsChecked;
        MonitorTerms.Text = old.MonitorTerms.Text;
        ReportHandledBox.IsChecked = old.ReportHandledBox.IsChecked;
        ActionGroup.SelectedIndex = old.ActionGroup.SelectedIndex;
        ActionSearch.Text = old.ActionSearch.Text;
        BlockedWords.Text = old.BlockedWords.Text;
        WordTry.Text = old.WordTry.Text;
        SettingsTabs.SelectedIndex = old.SettingsTabs.SelectedIndex;
        DiceTabs.SelectedIndex = old.DiceTabs.SelectedIndex;
        DiceRankPeriod.SelectedIndex = old.DiceRankPeriod.SelectedIndex;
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
        _server.PlannedRestart -= ShowPlannedRestart;
        _server.Crashed -= ShowCrash;
        Close();
    }

    // ───────────────────────── 서버 시작·중지 ─────────────────────────

    private async Task<bool> StartServerAsync()
    {
        HideBanner();
        if (_server.State == ServerState.Stopped && !FindGame()) return false;
        try { await _server.StartAsync(); return true; }
        catch (Exception ex) { ShowBanner("서버를 시작하지 못했습니다. " + ex.Message, error: true); return false; }
    }

    /// <summary>게임 폴더를 모르면 묻는다. 품목표(DBInfo.pak)가 없으면 상점과 카드가 비기 때문이다. 고르지 않으면 false.</summary>
    private bool FindGame()
    {
        static bool Has(string dir) => File.Exists(Path.Combine(dir, "DBInfo.pak"));
        if (Has(_server.ClientDir)) return true;
        string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "4LEAF"); // 설치 프로그램의 기본 폴더
        string? game = Has(installed) ? installed : null;
        if (game is null)
        {
            if (!Ask("게임 폴더를 찾지 못했습니다.\n서버는 게임 폴더의 DBInfo.pak에서 옷과 카드 목록을 읽습니다. 지금 게임 폴더를 고를까요?")) return false;
            var dlg = new OpenFolderDialog { Title = "4LEAF 게임 폴더 고르기" };
            if (dlg.ShowDialog(this) != true) return false;
            if (!Has(game = dlg.FolderName)) { ShowBanner("이 폴더에 DBInfo.pak 이 없습니다: " + game, error: true); return false; }
        }
        try { _server.SaveSettings(_server.Settings with { ClientDir = game }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowBanner("설정을 저장하지 못했습니다. " + ex.Message, error: true); return false; }
        LoadSettingsPage();
        ReloadDiceMapNames();
        return true;
    }

    private async Task<bool> StopServerAsync(bool confirm = true)
    {
        if (_server.RecoveryPending)
        {
            _server.CancelRecovery();
            ShowBanner("서버를 다시 시작하지 않고 꺼진 채로 둡니다.");
            return true;
        }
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

    protected async void StopPlan_Click(object sender, RoutedEventArgs e)
    {
        int minutes = int.Parse((string)((ComboBoxItem)StopPlanMinutes.SelectedItem).Tag);
        if (!await RunAsync(new("planStop") { Minutes = minutes, Restart = StopPlanAction.SelectedIndex == 0, Text = StopPlanReason.Text })) return;
        StopPlanReason.Clear();
    }

    protected async void StopPlanCancel_Click(object sender, RoutedEventArgs e) => await RunAsync(new("cancelStop"));

    private void ShowPlannedRestart(string? error)
    {
        if (error is null) ShowBanner("예고한 점검 시각이 되어 서버를 다시 시작했습니다.");
        else ShowBanner("점검 뒤 서버를 다시 시작하지 못했습니다. " + error, error: true);
    }

    private void ShowCrash(CrashNotice crash)
    {
        string head = $"{crash.At:HH:mm}에 서버가 갑자기 꺼";
        (string text, bool error) = crash.Step switch
        {
            CrashStep.Waiting => (head + "졌습니다. 곧 다시 시작합니다.", true),
            CrashStep.Recovered => (head + "져 다시 시작했습니다.", false),
            CrashStep.GaveUp => (head + "졌습니다. 자주 꺼져서 자동으로 다시 시작하기를 멈췄습니다. 서버 로그를 확인한 뒤 [서버 시작]을 누르세요.", true),
            _ => (head + "졌습니다. [서버 시작]을 누르면 다시 켜집니다.", true),
        };
        ShowBanner(text + "\n" + crash.Cause, error);
        // 다른 일을 하고 있어도 알 수 있게 한다. 기다리는 동안은 결과가 곧 나오므로 띄우지 않는다
        if (crash.Step != CrashStep.Waiting) Balloon(text, error ? Forms.ToolTipIcon.Error : Forms.ToolTipIcon.Warning);
        if (_prefs.PhoneCrashes && PhoneAlert.CrashText(crash) is { } told) _ = TellPhoneAsync(told);
    }

    // ── 휴대폰 알림 ──

    /// <summary>저장한 주소로 보낸다. 실패는 로그에만 남긴다.</summary>
    private async Task TellPhoneAsync(string text)
    {
        if (PhoneAlert.Open(_prefs.PhoneAddress) is not { } address) return;
        try { await PhoneAlert.SendAsync(address, text); }
        catch (Exception ex) { _server.Note(ex is IOException ? ex.Message : "휴대폰 알림을 보내지 못했습니다."); }
    }

    private void ShowPhoneStatus()
    {
        string? address = PhoneAlert.Open(_prefs.PhoneAddress);
        PhoneForgetButton.IsEnabled = address is not null;
        PhoneStatus.Text = address is not null ? $"저장한 {PhoneAlert.KindOf(address)} 주소로 보냅니다. 바꾸려면 새 주소를 적으세요."
            : _prefs.PhoneAddress is not null ? "저장한 주소를 이 PC에서 읽을 수 없습니다. 다시 적으세요." : "아직 저장한 주소가 없습니다.";
    }

    protected async void PhoneTest_Click(object sender, RoutedEventArgs e)
    {
        string address = SetPhoneAddress.Password.Trim() is { Length: > 0 } typed ? typed : PhoneAlert.Open(_prefs.PhoneAddress) ?? "";
        if (PhoneAlert.Problem(address) is { } problem) { PhoneStatus.Text = problem; return; }
        PhoneTestButton.IsEnabled = false;
        try
        {
            await PhoneAlert.SendAsync(address, "시험 알림입니다.");
            PhoneStatus.Text = "시험 알림을 보냈습니다. 휴대폰을 확인하세요.";
        }
        catch (Exception ex) { PhoneStatus.Text = ex is IOException ? ex.Message : "휴대폰 알림을 보내지 못했습니다."; }
        finally { PhoneTestButton.IsEnabled = true; }
    }

    protected void PhoneForget_Click(object sender, RoutedEventArgs e)
    {
        (_prefs.PhoneAddress, _prefs.PhoneReports, _prefs.PhoneCrashes) = (null, false, false);
        try { _prefs.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowBanner("설정을 저장하지 못했습니다. " + ex.Message, error: true); return; }
        SetPhoneReports.IsChecked = SetPhoneCrashes.IsChecked = false;
        SetPhoneAddress.Clear();
        ShowPhoneStatus();
    }

    protected async void Game_Click(object sender, RoutedEventArgs e)
    {
        if (_server.State == ServerState.Stopped && !await StartServerAsync()) return;
        if (!File.Exists(_server.GameExe)) { ShowBanner("4Leaf.exe 를 찾지 못했습니다: " + _server.GameExe, error: true); return; }
        try { Process.Start(new ProcessStartInfo(_server.GameExe) { WorkingDirectory = Path.GetDirectoryName(_server.GameExe), UseShellExecute = true })?.Dispose(); }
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
    private protected const string ErrorColor = "#C62828";
    private protected abstract void ShowServerState(ServerState state, AdminSnapshot? snap, string text, string detail, string color);

    /// <summary>현황 화면의 지역별 접속자와 서버 정보.</summary>
    private protected abstract void ShowOverview(AdminSnapshot? snap);

    private protected abstract void ShowBanner(string text, bool error = false);
    private protected abstract void HideBanner();

    /// <summary>확인을 받는 창.</summary>
    private protected abstract MessageBoxResult ShowQuestion(string text, MessageBoxButton buttons);

    /// <summary>보낼 메시지를 입력받는다. 그만두면 null.</summary>
    private protected abstract string? AskMessage(string target);

    /// <summary>아바타 이름과 삭제 창을 연다. 바꾼 것이 있으면 true.</summary>
    private protected abstract bool EditAvatar(string account, long avatarId, string name, Func<AdminRequest, Task<AdminResponse>> send);

    /// <summary>아바타의 GP·FP 기록 창을 연다.</summary>
    private protected abstract void ShowPointLog(string account, long avatarId, Func<AdminRequest, Task<AdminResponse>> send);

    /// <summary>GP·FP 전체 지급 창을 연다. 계정 목록을 다시 읽어야 하면 true.</summary>
    private protected abstract void ShowBlocks(string address, Func<AdminRequest, Task<AdminResponse>> send);
    private protected abstract void ShowPlannedNotices(Func<AdminRequest, Task<AdminResponse>> send);
    private protected abstract void ShowRewardEvents(Func<AdminRequest, Task<AdminResponse>> send);
    private protected abstract void ShowGuilds(Func<AdminRequest, Task<AdminResponse>> send);
    private protected abstract void ShowCoupons(Func<AdminRequest, Task<AdminResponse>> send);
    private protected abstract void ShowAchievements(Func<AdminRequest, Task<AdminResponse>> send);
    private protected abstract void ShowFpGoods(List<ShopProduct> goods, Func<AdminRequest, Task<AdminResponse>> send);
    private protected abstract void ShowSales(Func<AdminRequest, Task<AdminResponse>> send);
    private protected abstract void ShowQuizzes(Func<AdminRequest, Task<AdminResponse>> send);
    private protected abstract void ShowTournaments(Func<AdminRequest, Task<AdminResponse>> send);
    private protected abstract bool GiveAll(Func<AdminRequest, Task<AdminResponse>> send);

    /// <summary>아바타의 가방 창을 연다.</summary>
    private protected abstract void ShowBag(string account, long avatarId, List<ShopProduct> goods, Func<AdminRequest, Task<AdminResponse>> send);

    private void ShowState()
    {
        var state = _server.State;
        var snap = _server.Snapshot;
        bool running = state == ServerState.Running && snap is not null;

        (string text, string color) = state switch
        {
            ServerState.Running when snap?.StopAt is { } at => ($"서버 실행 중 · {at.ToLocalTime():HH:mm} {(snap.StopRestarts ? "다시 시작" : "중지")} 예고", "#F9A825"),
            ServerState.Running => ("서버 실행 중", "#2E7D32"),
            ServerState.Starting => ("서버를 시작하는 중...", "#F9A825"),
            ServerState.Building => ("서버를 빌드하는 중... (처음에는 1분쯤 걸립니다)", "#F9A825"),
            ServerState.Stopping => ("서버를 중지하는 중...", "#F9A825"),
            ServerState.Restoring => ("DB 백업을 처리하는 중...", "#F9A825"),
            ServerState.External => ("관리할 수 없는 서버가 실행 중", ErrorColor),
            _ when _server.RecoveryPending => ("서버가 갑자기 꺼짐", ErrorColor),
            _ => ("서버 꺼짐", "#9AA5A0"),
        };
        string detail = running ? $"{snap!.Bind}:{snap.Port} · 켜진 지 {DurationConverter.Text(DateTimeOffset.Now - snap.StartedAt)} · 접속 {snap.Sessions.Count}명"
            : state == ServerState.External ? $"다른 프로그램(Docker 서버 등)이 {_server.ConfiguredPort} 포트를 쓰고 있습니다."
            : _server.RecoveryPending ? "곧 다시 시작합니다. 꺼진 채로 두려면 [중지]를 누르세요."
            : state == ServerState.Stopped ? "[서버 시작] 을 누르면 켜집니다." : "";
        ShowServerState(state, running ? snap : null, text, detail, color);

        StartButton.IsEnabled = state is ServerState.Stopped or ServerState.External;
        StopButton.IsEnabled = running || _server.RecoveryPending;
        RestartButton.IsEnabled = running;
        GameButton.IsEnabled = !_server.Busy;
        StopPlanButton.IsEnabled = GiveAllButton.IsEnabled = CouponButton.IsEnabled = AchievementButton.IsEnabled = ExchangeButton.IsEnabled = SaleButton.IsEnabled = QuizButton.IsEnabled = TournamentButton.IsEnabled = GuildButton.IsEnabled = RewardEventButton.IsEnabled = UserBlockButton.IsEnabled = running;
        StopPlanForm.Visibility = snap?.StopAt is null ? Visibility.Visible : Visibility.Collapsed;
        StopPlanActive.Visibility = snap?.StopAt is null ? Visibility.Collapsed : Visibility.Visible;
        if (snap?.StopAt is { } stopAt)
            StopPlanText.Text = $"{stopAt.ToLocalTime():HH:mm}에 서버를 {(snap.StopRestarts ? "다시 시작합니다" : "중지합니다")}. {(stopAt - DateTimeOffset.Now is { TotalSeconds: > 0 } left ? DurationConverter.Text(left) + " 남음" : "곧 꺼집니다.")}";
        NoticeButton.IsEnabled = PlanNoticeButton.IsEnabled = AccountRefreshButton.IsEnabled = running;
        MonitorRefreshButton.IsEnabled = running && !_monitorLoading;
        DiceRankRefresh.IsEnabled = running;
        WeatherNowButton.IsEnabled = running && !_weatherBusy;
        BackupNowButton.IsEnabled = !_backupBusy && state is ServerState.Running or ServerState.Stopped;
        BuildButton.IsEnabled = state is ServerState.Stopped or ServerState.External;
        AccountsOff.Visibility = running ? Visibility.Collapsed : Visibility.Visible;

        _trayStart.Enabled = StartButton.IsEnabled;
        _trayStop.Enabled = StopButton.IsEnabled;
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
                _allReports = [];
                _actions.Clear();
                ActionStatus.Text = "";
                ShowReports();
                _diceRanks.Clear();
                DiceRankStatus.Text = "서버가 실행되면 볼 수 있습니다.";
                MonitorChatGrid.ItemsSource = MonitorGameGrid.ItemsSource = MonitorGpGrid.ItemsSource = null;
                MonitorStatus.Text = "서버가 실행되면 운영 기록을 조회할 수 있습니다.";
                MonitorGpStatus.Text = "";
                _days = null;
                ShowDays();
            }
            else if (PageAccounts.IsVisible) _ = LoadAccountsAsync();
            else if (PageMonitor.IsVisible) _ = RefreshMonitoringAsync(includeGp: true);
            else if (DiceRankGrid.IsVisible) _ = LoadDiceRanksAsync();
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
        string open = s is { OpenReports: > 0 } ? $" {s.OpenReports:N0}" : "";
        NavMonitor.Content = NavMonitor.Tag + (open.Length > 0 ? " · 신고" + open : "");
        ReportTab.Header = "신고" + open;
        bool looking = IsActive && PageMonitor.IsVisible && ReportTab.IsSelected;
        if (s is not null && _reportAlert.Next(s, quiet: !_prefs.NotifyReports || looking, DateTimeOffset.Now) is { } news)
            Balloon(news, Forms.ToolTipIcon.Info, OpenReportList);
        if (s is not null && _phoneReports.Next(s, quiet: !_prefs.PhoneReports || looking, DateTimeOffset.Now) is not null) _ = TellPhoneAsync(PhoneAlert.ReportText(s));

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
        BackupRestoreButton.IsEnabled = BackupNowButton.IsEnabled && BackupGrid.SelectedItem is not null;
    }

    protected void Selection_Changed(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    protected void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        (ListBoxItem Menu, UIElement Page)[] pages = [(NavHome, PageHome), (NavUsers, PageUsers), (NavRooms, PageRooms), (NavDice, PageDiceSettings), (NavAccounts, PageAccounts), (NavNews, PageNews),
            (NavMonitor, PageMonitor), (NavRecords, PageMonitor), (NavLog, PageLog), (NavGame, PageSettings), (NavServer, PageSettings)];
        if (pages.FirstOrDefault(p => p.Menu.IsSelected).Page is not { } shown) return;
        foreach (var page in pages) page.Page.Visibility = page.Page == shown ? Visibility.Visible : Visibility.Collapsed;
        if (shown == PageMonitor) ShowTabs(MonitorTabs, NavMonitor.IsSelected, ReportTab, WatchTab, WordsTab);
        if (shown == PageSettings) ShowTabs(SettingsTabs, NavServer.IsSelected, BindTab, BackupTab, AppTab);
        if (PageAccounts.Visibility == Visibility.Visible) _ = LoadAccountsAsync();
        if (PageLog.Visibility == Visibility.Visible) ScrollLog();
        if (PageMonitor.Visibility == Visibility.Visible) _ = RefreshMonitoringAsync(includeGp: true);
    }

    /// <summary>
    /// 한 화면을 메뉴 둘이 나눠 쓴다: some 이면 고른 탭만, 아니면 나머지 탭만 보인다.
    /// 고른 탭이 보이지 않게 되면 그 메뉴에서 마지막에 보던 탭으로 간다.
    /// </summary>
    private void ShowTabs(TabControl tabs, bool some, params TabItem[] group)
    {
        var all = tabs.Items.OfType<TabItem>().ToList();
        var now = tabs.SelectedItem as TabItem; // 아직 한 번도 보이지 않은 화면이면 null
        if (now is null || group.Contains(now) != some)
        {
            if (now is not null) _lastTabs[(tabs, !some)] = now;
            tabs.SelectedItem = _lastTabs.GetValueOrDefault((tabs, some)) ?? all.First(t => group.Contains(t) == some);
        }
        foreach (var tab in all) tab.Visibility = group.Contains(tab) == some ? Visibility.Visible : Visibility.Collapsed;
    }

    private readonly Dictionary<(TabControl, bool), TabItem> _lastTabs = [];

    protected async void MonitorRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (ActionGrid.IsVisible) _ = LoadActionsAsync();
        await RefreshMonitoringAsync(includeGp: true);
    }

    protected void Days_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized) ShowDays();
    }

    /// <summary>받아 둔 90일 가운데 고른 기간만 보인다.</summary>
    private void ShowDays()
    {
        int span = int.Parse((string)((ComboBoxItem)DaysBox.SelectedItem).Tag);
        string from = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(9)).AddDays(1 - span).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var rows = _days?.Where(d => string.CompareOrdinal(d.Day, from) >= 0).Select(d => new DayRow(d)).ToList();
        DaysGrid.ItemsSource = rows;
        var counted = rows?.Where(r => r.Visitors is not null).ToList();
        DaysStatus.Text = counted is not { Count: > 0 } ? ""
            : $"하루 평균 방문 {counted.Average(r => r.Visitors!.Value):N1} · 가장 많은 동시 접속 {counted.Max(r => r.Peak):N0} · 새 계정 {rows!.Sum(r => r.NewAccounts):N0}";
    }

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
                MonitorStatus.Text = _monitorUnsupported ? "이 화면을 사용하려면 업데이트된 서버로 다시 시작하세요."
                    : response.Message ?? "운영 기록을 조회하지 못했습니다.";
                return;
            }
            _monitorUnsupported = false;
            GridSync.Sync(MonitorTrafficGrid, _monitorTraffic, data.Traffic, row => row.Sid);
            _allReports = data.Reports ?? [];
            ShowReports();
            if (MonitorChatGrid.ItemsSource is not List<AdminWatchEvent> chat || !chat.SequenceEqual(data.Chat))
                MonitorChatGrid.ItemsSource = data.Chat;
            if (MonitorGameGrid.ItemsSource is not List<AdminWatchEvent> game || !game.SequenceEqual(data.Game))
                MonitorGameGrid.ItemsSource = data.Game;
            if (data.Gp is { } rows)
            {
                MonitorGpGrid.ItemsSource = rows;
                MonitorGpStatus.Text = $"{data.GpDate} 한국 시간 · {rows.Count:N0}개 계정";
                _days = data.Days;
                ShowDays();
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
        => await SaveWordsAsync(MonitorTerms, "감시 단어", (settings, words) => settings with { ModerationTerms = words });

    protected async void SaveBlockedWords_Click(object sender, RoutedEventArgs e)
        => await SaveWordsAsync(BlockedWords, "금칙어", (settings, words) => settings with { BlockedWords = words });

    /// <summary>한 줄에 하나씩 적은 목록을 저장하고, 서버가 켜져 있으면 바로 적용한다.</summary>
    private async Task SaveWordsAsync(TextBox box, string name, Func<ServerSettings, List<string>?, ServerSettings> put)
    {
        string[] lines = WordLines(box);
        if (lines.FirstOrDefault(word => word.Length is < 2 or > 32 || word.Any(char.IsControl)) is { } wrong)
        {
            ShowBanner($"{name}는 줄마다 2~32자로 입력하세요. 맞지 않는 줄: {(wrong.Length > 20 ? wrong[..20] + "…" : wrong)}", error: true);
            return;
        }
        var terms = ServerConfig.NormalizeModerationTerms(lines);
        if (terms.Length > ServerConfig.ModerationTermLimit)
        {
            ShowBanner($"중복을 제외한 {name}가 {terms.Length:N0}개입니다. 최대 {ServerConfig.ModerationTermLimit:N0}개까지 저장할 수 있습니다.", error: true);
            return;
        }
        var next = put(_server.Settings, terms.Length == 0 ? null : terms.ToList());
        try { _server.SaveSettings(next); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowBanner($"{name}를 저장하지 못했습니다. " + ex.Message, error: true);
            return;
        }
        box.Text = string.Join(Environment.NewLine, terms);
        if (_server.State == ServerState.Running)
            await RunAsync(new("applySettings") { Settings = next }, res => next.BlockedWords is { Count: > 0 } && res.Count is null
                ? "저장했지만 켜져 있는 서버가 이전 버전이라 금칙어를 쓰지 못합니다. 서버를 다시 시작하세요." : null);
        else ShowBanner($"{name}를 저장했습니다. 서버를 시작하면 적용됩니다.");
    }

    private static string[] WordLines(TextBox box)
        => box.Text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>적어 둔 목록(저장하기 전 포함)으로 이 글이 막히는지 보여 준다.</summary>
    protected void WordTry_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        if (WordTry.Text.Trim().Length == 0) { WordTryResult.Text = "글을 적으면 왼쪽 목록으로 막히는지 보여 줍니다."; return; }
        var hit = new WordFilter(ServerConfig.NormalizeModerationTerms(WordLines(BlockedWords))).Find(WordTry.Text);
        WordTryResult.Text = hit is { } found ? $"막습니다. 걸린 말: {found.Term}" : "막지 않습니다.";
    }

    // ───────────────────────── 조치 기록 ─────────────────────────

    private async Task LoadActionsAsync()
    {
        if (_retired || _server.State != ServerState.Running) return;
        int group = ActionGroup.SelectedIndex;
        try
        {
            var res = await _server.SendAsync(new("actions") { Kind = group > 0 ? AdminAction.Groups[group - 1].Group : null });
            if (_retired || _server.State != ServerState.Running || ActionGroup.SelectedIndex != group) return;
            GridSync.Sync(ActionGrid, _actions, res.Actions ?? [], a => a.Id);
            ShowActionCount(res.Actions is null ? "서버를 다시 시작하면 볼 수 있습니다." : null);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException) { ActionStatus.Text = "조치 기록을 읽지 못했습니다."; }
    }

    private void ShowActionCount(string? problem = null)
        => ActionStatus.Text = problem ?? (_actions.Count == 0 ? "아직 기록이 없습니다." : $"{(_actions.Count >= 1000 ? "최근 " : "")}{CollectionViewSource.GetDefaultView(_actions).Cast<object>().Count():N0}건");

    private bool ActionFilter(object item)
    {
        string find = ActionSearch.Text.Trim();
        return find.Length == 0 || item is AdminAction a && $"{a.Time.ToLocalTime():yyyy-MM-dd HH:mm} {a.Label} {a.Account} {a.Line} {a.By}".Contains(find, StringComparison.OrdinalIgnoreCase);
    }

    protected void ActionSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        CollectionViewSource.GetDefaultView(_actions).Refresh();
        ShowActionCount();
    }

    protected async void ActionGroup_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized && ActionGrid.IsVisible) await LoadActionsAsync();
    }

    protected void ActionGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => ActionAccountButton.IsEnabled = ActionGrid.SelectedItem is AdminAction { Account.Length: > 0 };

    protected async void ActionAccount_Click(object sender, RoutedEventArgs e)
    {
        if (ActionGrid.SelectedItem is AdminAction { Account.Length: > 0 } action) await OpenAccountAsync(action.Account);
    }

    // ───────────────────────── 신고 ─────────────────────────

    /// <summary>신고 목록을 연다. 신고 알림을 눌렀을 때 부른다.</summary>
    private void OpenReportList()
    {
        ReportTab.IsSelected = true;
        if (NavMonitor.IsSelected) _ = RefreshMonitoringAsync(includeGp: false);
        else NavMonitor.IsSelected = true; // 화면이 바뀌면서 목록을 읽는다
    }

    private void ShowReports()
    {
        bool all = ReportHandledBox.IsChecked == true;
        GridSync.Sync(ReportGrid, _reports, _allReports.Where(r => all || r.HandledAt is null).ToList(), r => r.Id);
        ShowReportButtons();
    }

    private void ShowReportButtons()
    {
        var picked = ReportGrid.SelectedItem as AdminReport;
        ReportAccountButton.IsEnabled = ReportHandleButton.IsEnabled = picked is not null;
        ReportHandleButton.Content = picked?.HandledAt is null ? "처리함으로 표시" : "다시 열기";
    }

    protected void ReportGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowReportButtons();
    protected void ReportHandled_Changed(object sender, RoutedEventArgs e) => ShowReports();

    protected async void ReportAccount_Click(object sender, RoutedEventArgs e)
    {
        if (ReportGrid.SelectedItem is AdminReport report) await OpenAccountAsync(report.Target);
    }

    protected async void ReportHandle_Click(object sender, RoutedEventArgs e)
    {
        if (ReportGrid.SelectedItem is not AdminReport report) return;
        ReportHandleButton.IsEnabled = false;
        await RunAsync(new(report.HandledAt is null ? "closeReport" : "reopenReport") { ReportId = report.Id });
        await RefreshMonitoringAsync(includeGp: false);
        ShowReportButtons();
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
    /// <summary>problem: 성공한 응답에서도 알려야 할 것이 있으면 그 문장을 돌려준다.</summary>
    private async Task<bool> RunAsync(AdminRequest request, Func<AdminResponse, string?>? problem = null)
    {
        try
        {
            var res = await _server.SendAsync(request);
            string? wrong = res.Ok ? problem?.Invoke(res) : null;
            ShowBanner(wrong ?? res.Message ?? (res.Ok ? "완료했습니다." : "실패했습니다."), error: !res.Ok || wrong is not null);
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

    protected void PlanNotice_Click(object sender, RoutedEventArgs e) => ShowPlannedNotices(r => _server.SendAsync(r));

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

    /// <summary>차단 창을 연다. 접속자를 골랐으면 그 주소를 채운다(서버 PC 에서 접속한 사람은 차단할 수 없으므로 비워 둔다).</summary>
    protected void UserBlock_Click(object sender, RoutedEventArgs e)
    {
        string address = UserGrid.SelectedItem is AdminSession s && IPEndPoint.TryParse(s.Remote, out var end) && !IPAddress.IsLoopback(end.Address)
            ? (end.Address.IsIPv4MappedToIPv6 ? end.Address.MapToIPv4() : end.Address).ToString() : "";
        ShowBlocks(address, r => _server.SendAsync(r));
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

    protected async void DiceRankRefresh_Click(object sender, RoutedEventArgs e) => await LoadDiceRanksAsync();
    protected async void DiceRankPeriod_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized && DiceRankGrid.IsVisible) await LoadDiceRanksAsync();
    }

    private async Task LoadDiceRanksAsync()
    {
        if (_retired || _server.State != ServerState.Running) return;
        int period = DiceRankPeriod.SelectedIndex;
        try
        {
            var res = await _server.SendAsync(new("diceRanks") { ThisMonth = period == 1, LastMonth = period == 2 });
            if (_retired || _server.State != ServerState.Running || DiceRankPeriod.SelectedIndex != period) return;
            var rows = res.DiceRanks ?? [];
            DiceRankGrid.Columns[^1].Visibility = period == 2 ? Visibility.Visible : Visibility.Collapsed; // 보상
            GridSync.Sync(DiceRankGrid, _diceRanks, rows, r => r.AvatarId);
            DiceRankStatus.Text = res.DiceRanks is null ? "서버를 다시 시작하면 볼 수 있습니다."
                : rows.Count == 0 ? "아직 전적이 없습니다." : $"아바타 {rows.Count:N0}개";
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException) { DiceRankStatus.Text = "전적을 읽지 못했습니다."; }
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

    protected void RewardEvents_Click(object sender, RoutedEventArgs e) => ShowRewardEvents(r => _server.SendAsync(r));
    protected void Guilds_Click(object sender, RoutedEventArgs e) => ShowGuilds(r => _server.SendAsync(r));
    protected void Coupons_Click(object sender, RoutedEventArgs e) => ShowCoupons(r => _server.SendAsync(r));
    protected void Achievements_Click(object sender, RoutedEventArgs e) => ShowAchievements(r => _server.SendAsync(r));
    protected void FpGoods_Click(object sender, RoutedEventArgs e) => ShowFpGoods(ShopProducts.Load(_server.ClientDir, null, ServerTuning.Defaults), r => _server.SendAsync(r));
    protected void Sales_Click(object sender, RoutedEventArgs e) => ShowSales(r => _server.SendAsync(r));
    protected void Quizzes_Click(object sender, RoutedEventArgs e) => ShowQuizzes(r => _server.SendAsync(r));
    protected void Tournaments_Click(object sender, RoutedEventArgs e) => ShowTournaments(r => _server.SendAsync(r));

    protected async void GiveAll_Click(object sender, RoutedEventArgs e)
    {
        if (!GiveAll(r => _server.SendAsync(r))) return;
        if (AccountGrid.SelectedItem is AccountRow row) await ReloadAccountsAsync(row);
        else await LoadAccountsAsync();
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

    protected void MonitorChatGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => WatchAccountButton.IsEnabled = MonitorChatGrid.SelectedItem is AdminWatchEvent;

    /// <summary>감시 목록에서 고른 채팅을 쓴 계정을 계정 화면에서 고른다.</summary>
    protected async void WatchAccount_Click(object sender, RoutedEventArgs e)
    {
        if (MonitorChatGrid.SelectedItem is AdminWatchEvent watch) await OpenAccountAsync(watch.Account);
    }

    private async Task OpenAccountAsync(string account)
    {
        AccountSearch.Clear();
        NavAccounts.IsSelected = true;
        await LoadAccountsAsync();
        if (_accounts.FirstOrDefault(r => string.Equals(r.Account.Id, account, StringComparison.OrdinalIgnoreCase)) is not { } row)
        {
            ShowBanner($"'{account}' 계정을 찾지 못했습니다.", error: true);
            return;
        }
        AccountGrid.SelectedItem = row;
        AccountGrid.ScrollIntoView(row);
    }

    private void RefreshAccountPanel()
    {
        var row = AccountGrid.SelectedItem as AccountRow;
        AccountPanel.IsEnabled = row is not null;
        AccountTitle.Text = row is null
            ? "계정을 고르세요"
            : $"{row.Account.Id}" + (string.IsNullOrEmpty(row.Account.RealName) ? "" : $" ({row.Account.RealName})") + $" · 아바타 {row.Account.Avatars.Count}/3"
              + (row.Account.AttendanceStreak > 0 ? $" · 연속 출석 {row.Account.AttendanceStreak:N0}일" : "")
              + (row.SuspensionText is { Length: > 0 } suspension ? $" · {suspension}" : "")
              + (row.MuteText is { Length: > 0 } mute ? $" · {mute}" : "");
        AccountTitle.ToolTip = row is null ? null : AccountTitle.Text;
        UnsuspendButton.IsEnabled = row?.Account.SuspendedUntil is not null;
        UnmuteButton.IsEnabled = row?.Account.MutedUntil is not null;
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
        SuspendReason.Clear();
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
        if (await RunAsync(req)) await ReloadAccountsAsync(row, savedSlot: idx);
    }

    /// <summary>누른 버튼이 있는 줄의 계정과 아바타.</summary>
    private (string Account, long AvatarId)? AvatarOf(object sender)
        => AccountGrid.SelectedItem is AccountRow row && sender is FrameworkElement { Tag: string tag } && int.TryParse(tag, out int idx)
           && idx >= 0 && idx < row.Account.Avatars.Count ? (row.Account.Id, row.Account.Avatars[idx].Id) : null;

    protected void AvatarLog_Click(object sender, RoutedEventArgs e)
    {
        if (AvatarOf(sender) is { } av) ShowPointLog(av.Account, av.AvatarId, r => _server.SendAsync(r));
    }

    protected async void AvatarEdit_Click(object sender, RoutedEventArgs e)
    {
        if (AvatarOf(sender) is not { } av || AccountGrid.SelectedItem is not AccountRow row) return;
        string name = row.Account.Avatars.First(a => a.Id == av.AvatarId).Name;
        if (EditAvatar(av.Account, av.AvatarId, name, r => _server.SendAsync(r))) await ReloadAccountsAsync(row);
    }

    protected void AvatarBag_Click(object sender, RoutedEventArgs e)
    {
        if (AvatarOf(sender) is not { } av) return;
        // 상점에서 파는 상품만 넣을 수 있다(가격만 저장된 알 수 없는 상품은 뺀다)
        var goods = ShopProducts.Load(_server.ClientDir, null, ServerTuning.Defaults);
        ShowBag(av.Account, av.AvatarId, goods, r => _server.SendAsync(r));
    }

    /// <summary>목록을 다시 읽되, 저장하지 않은 다른 칸의 입력과 새 비밀번호는 남긴다.</summary>
    private async Task ReloadAccountsAsync(AccountRow row, int savedSlot = -1)
    {
        var slots = AvatarSlots();
        var kept = new List<(int Slot, long AvatarId, TextBox Box, string Text)>();
        for (int i = 0; i < Math.Min(slots.Length, row.Account.Avatars.Count); i++)
        {
            if (i == savedSlot) continue;
            var other = row.Account.Avatars[i];
            foreach (var (box, saved) in new[] { (slots[i].Level, other.Level.ToString()), (slots[i].Gp, other.Gp.ToString()), (slots[i].Fp, other.Fp.ToString()) })
                if (box.Text != saved) kept.Add((i, other.Id, box, box.Text));
        }
        string password = EditPassword.Password, reason = SuspendReason.Text;
        bool sameAccount = AccountGrid.SelectedItem is AccountRow before && before.Account.Id == row.Account.Id;
        await LoadAccountsAsync();
        if (!sameAccount || AccountGrid.SelectedItem is not AccountRow now || now.Account.Id != row.Account.Id) return;
        foreach (var (slot, avatarId, box, text) in kept)
            if (slot < now.Account.Avatars.Count && now.Account.Avatars[slot].Id == avatarId) box.Text = text;
        EditPassword.Password = password;
        SuspendReason.Text = reason;
    }

    protected async void Suspend_Click(object sender, RoutedEventArgs e)
    {
        if (AccountGrid.SelectedItem is not AccountRow row) return;
        var period = (ComboBoxItem)SuspendDays.SelectedItem;
        string id = row.Account.Id, reason = SuspendReason.Text.Trim();
        if (!Ask($"'{id}' 계정의 이용을 정지할까요? ({period.Content})\n\n기간이 끝나거나 해제할 때까지 로그인할 수 없습니다."
                 + (row.Account.Online ? " 지금 접속 중이면 바로 끊깁니다." : ""))) return;
        if (!await RunAsync(new("suspend") { Account = id, Days = int.TryParse((string)period.Tag, out int days) ? days : null, Text = reason })) return;
        SuspendReason.Clear();
        await ReloadAccountsAsync(row);
    }

    protected async void Unsuspend_Click(object sender, RoutedEventArgs e)
    {
        if (AccountGrid.SelectedItem is not AccountRow row) return;
        if (await RunAsync(new("unsuspend") { Account = row.Account.Id })) await ReloadAccountsAsync(row);
    }

    protected async void Mute_Click(object sender, RoutedEventArgs e)
    {
        if (AccountGrid.SelectedItem is not AccountRow row) return;
        var period = (ComboBoxItem)MuteMinutes.SelectedItem;
        if (await RunAsync(new("mute") { Account = row.Account.Id, Minutes = int.TryParse((string)period.Tag, out int minutes) ? minutes : null })) await ReloadAccountsAsync(row);
    }

    protected async void Unmute_Click(object sender, RoutedEventArgs e)
    {
        if (AccountGrid.SelectedItem is not AccountRow row) return;
        if (await RunAsync(new("unmute") { Account = row.Account.Id })) await ReloadAccountsAsync(row);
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

    private bool LogFilter(object o)
        => o is AdminLogLine l && (LogPacketsBox.IsChecked == true || !LogFiles.IsPacketLine(l.Text))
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
                ["Streak"] = SetStreakRules,
                ["Guild"] = SetGuildRules,
                ["Mission"] = SetMissionRules,
                ["Weekly"] = SetWeeklyRules,
                ["Ladder"] = SetLadderRules,
                ["Quiz"] = SetQuizRules,
                ["Gift"] = SetGiftRules,
                ["DicePrize"] = SetDicePrizeRules,
                ["Level"] = SetLevelRules,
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
        SetLogKeep.Text = (s.LogKeep ?? LogFiles.DefaultKeep).ToString();
        SetBackupKeep.Text = (s.BackupKeep ?? BackupFiles.DefaultKeep).ToString();
        SetBackupDir.Text = BackupFolder;
        ShowBackups();

        SetTheme.Items.Clear();
        foreach (var (theme, name) in ThemeNames) SetTheme.Items.Add(new ComboBoxItem { Content = name, Tag = theme });
        SetTheme.SelectedIndex = Array.FindIndex(ThemeNames, t => t.Theme == _prefs.Theme);
        SetAutoStart.IsChecked = _prefs.AutoStartServer;
        SetRecover.IsChecked = _prefs.RecoverServer;
        SetNotifyReports.IsChecked = _prefs.NotifyReports;
        SetPhoneReports.IsChecked = _prefs.PhoneReports;
        SetPhoneCrashes.IsChecked = _prefs.PhoneCrashes;
        SetPhoneAddress.Clear(); // 저장한 주소는 다시 보여 주지 않는다
        ShowPhoneStatus();
        SetSeoulWeather.IsChecked = _prefs.SeoulWeather;
        ShowWeatherStatus();
        (_prefs.CloseToTray ? CloseTray : CloseMinimize).IsChecked = true;
    }

    private void LoadDiceSettingsPage()
    {
        var settings = _server.Settings;
        (SetDiceNoticeFirst.Text, SetDiceNoticeSecond.Text) = ServerConfig.DiceNoticeLines(settings.DiceNotice ?? ServerConfig.DefaultDiceNotice);
        DiceBotTarget.Text = (settings.D1BotTargetCost ?? ServerConfig.DefaultD1BotTargetCost).ToString();
        DiceBotDifficulty.SelectedIndex = Math.Clamp(settings.D1BotDifficulty ?? ServerConfig.D1BotAuto, 0, ServerConfig.D1BotAuto);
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
        var rows = DiceMapRewards.Load(_server.ClientDir, _server.Settings.D1MapBonuses);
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
        if (!TryNumber(SetLogKeep, 0, LogFiles.MaxKeep, out int logKeep))
            return InvalidSetting(SetLogKeep, $"로그 파일 보관 일수는 0~{LogFiles.MaxKeep} 사이로 입력하세요.");
        if (!TryNumber(SetBackupKeep, 0, BackupFiles.MaxKeep, out int backupKeep))
            return InvalidSetting(SetBackupKeep, $"남겨 둘 자동 백업 수는 0~{BackupFiles.MaxKeep} 사이로 입력하세요.");
        string backupDir = SetBackupDir.Text.Trim();
        if (backupDir.Length > 0 && !Path.IsPathFullyQualified(backupDir))
            return InvalidSetting(SetBackupDir, "백업 폴더는 전체 경로로 입력하세요.");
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
        string phone = SetPhoneAddress.Password.Trim();
        if (phone.Length > 0 && PhoneAlert.Problem(phone) is { } badPhone) return InvalidSetting(SetPhoneAddress, badPhone);
        if (phone.Length == 0 && (SetPhoneReports.IsChecked == true || SetPhoneCrashes.IsChecked == true) && PhoneAlert.Open(_prefs.PhoneAddress) is null)
            return InvalidSetting(SetPhoneAddress, "휴대폰 알림을 받을 주소를 적으세요.");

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
            LogKeep = logKeep == LogFiles.DefaultKeep ? null : logKeep,
            BackupKeep = backupKeep == BackupFiles.DefaultKeep ? null : backupKeep,
            // 화면을 연 뒤 DB 파일을 바꿨으면 예전 DB 옆의 기본 폴더가 적혀 있을 수 있다
            BackupDir = backupDir == BackupFiles.Folder(null, DbFile) ? null : OrNull(backupDir, BackupFiles.Folder(null, db.Length > 0 ? db : DefaultDb)),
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
            _prefs.RecoverServer = _server.RecoverCrashes = SetRecover.IsChecked == true;
            _prefs.NotifyReports = SetNotifyReports.IsChecked == true;
            if (phone.Length > 0) _prefs.PhoneAddress = PhoneAlert.Seal(phone);
            _prefs.PhoneReports = SetPhoneReports.IsChecked == true;
            _prefs.PhoneCrashes = SetPhoneCrashes.IsChecked == true;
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
            (tab == BindTab || tab == BackupTab || tab == AppTab ? NavServer : NavGame).IsSelected = true;
            break;
        }
        ShowBanner(message, error: true);
        input.Dispatcher.BeginInvoke(() => { input.Focus(); input.BringIntoView(); }, DispatcherPriority.Loaded);
        return false;
    }

    // ───────────────────────── DB 백업 ─────────────────────────

    /// <summary>지금 쓰는 DB. 설정을 바꿨어도 다시 시작하기 전에는 켜져 있는 서버의 것이다.</summary>
    private string DbFile => _server.Snapshot?.DbPath ?? _server.Settings.DbPath ?? DefaultDb;
    private string BackupFolder => BackupFiles.Folder(_server.Settings.BackupDir, DbFile);

    private void ShowBackups()
    {
        string? picked = (BackupGrid.SelectedItem as BackupFile)?.Path;
        List<BackupFile> list;
        string? error = _server.Snapshot?.BackupError is { } failed ? "마지막 자동 백업에 실패했습니다. " + failed : null;
        try { list = BackupFiles.List(BackupFolder, DbFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { list = []; error = "백업 폴더를 읽지 못했습니다. " + ex.Message; }
        BackupGrid.ItemsSource = list;
        BackupGrid.SelectedItem = list.Find(b => b.Path == picked);
        BackupStatus.Text = error ?? (list.Count == 0 ? "아직 백업이 없습니다." : $"백업 {list.Count}개");
        BackupStatus.SetResourceReference(TextBlock.ForegroundProperty, error is null ? "HintInk" : "ErrorInk");
        UpdateButtons();
    }

    /// <summary>백업 작업을 하나만 돌리고 결과를 알림 줄과 목록에 보여 준다.</summary>
    private async Task BackupWorkAsync(Func<Task<string>> work, string failure)
    {
        if (_backupBusy) return;
        _backupBusy = true;
        HideBanner();
        ShowState();
        try { ShowBanner(await work()); }
        catch (Exception ex) { ShowBanner(failure + " " + ex.Message, error: true); }
        finally
        {
            _backupBusy = false;
            ShowState();
            ShowBackups();
        }
    }

    protected async void BackupNow_Click(object sender, RoutedEventArgs e) => await BackupWorkAsync(async () =>
    {
        if (_server.State != ServerState.Running) await _server.RunBackupAsync(null);
        else if (await _server.SendAsync(new("backup")) is { Ok: false } res) throw new InvalidOperationException(res.Message);
        return "백업을 만들었습니다.";
    }, "백업하지 못했습니다.");

    protected async void BackupRestore_Click(object sender, RoutedEventArgs e)
    {
        if (BackupGrid.SelectedItem is not BackupFile pick) return;
        bool running = _server.State == ServerState.Running;
        int online = _server.Snapshot?.Sessions.Count ?? 0;
        if (!Ask($"DB 를 {pick.TimeText} 백업으로 되돌릴까요?\n\n그 뒤에 만든 계정과 바뀐 비밀번호, 포인트, 아이템은 사라집니다. 지금 DB 는 '되돌리기 전' 백업으로 남습니다."
                 + (running ? $"\n\n서버를 껐다가 다시 켭니다.{(online > 0 ? $" 접속 중인 {online}명의 연결이 끊깁니다." : "")}" : ""))) return;
        await BackupWorkAsync(async () =>
        {
            if (running) await _server.StopAsync();
            try { await _server.RunBackupAsync(pick.Path); }
            catch (Exception ex) when (running)
            {
                // 되돌리지 못했으면 DB 는 그대로이므로 켜져 있던 서버를 다시 켠다
                try { await _server.StartAsync(); }
                catch (Exception start) { throw new InvalidOperationException($"{ex.Message}\n서버도 다시 켜지 못했습니다. {start.Message}"); }
                throw;
            }
            if (!running) return $"{pick.TimeText} 백업으로 되돌렸습니다.";
            try { await _server.StartAsync(); }
            catch (Exception ex) { throw new InvalidOperationException("DB 는 되돌렸지만 서버를 다시 켜지 못했습니다. " + ex.Message); }
            return $"{pick.TimeText} 백업으로 되돌리고 서버를 다시 켰습니다.";
        }, "되돌리기를 마치지 못했습니다.");
    }

    protected void BackupFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(BackupFolder, "백업");
    protected void LogFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(LogFiles.Folder(DbFile), "로그");

    private void OpenFolder(string folder, string name)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { ShowBanner($"{name} 폴더를 열지 못했습니다. {ex.Message}", error: true); }
    }

    protected void BrowseBackup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "백업을 저장할 폴더 고르기" };
        if (Directory.Exists(SetBackupDir.Text)) dlg.InitialDirectory = SetBackupDir.Text;
        if (dlg.ShowDialog(this) == true) SetBackupDir.Text = dlg.FolderName;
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
        _tray.BalloonTipClicked += (_, _) => { ShowFromTray(); _balloonClick?.Invoke(); };
        _tray.Visible = true;
    }

    /// <summary>Windows 알림을 띄운다. 누르면 창을 열고 onClick 을 부른다.</summary>
    private void Balloon(string text, Forms.ToolTipIcon icon, Action? onClick = null)
    {
        _balloonClick = onClick;
        _tray.ShowBalloonTip(10000, AppTitle, text, icon);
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
        Balloon("프로그램은 계속 실행 중입니다. 완전히 끝내려면 [프로그램 종료] 를 누르세요.", Forms.ToolTipIcon.Info);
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
