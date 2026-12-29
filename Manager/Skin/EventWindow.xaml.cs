using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>보상 이벤트를 정하고, 정한 이벤트를 보고 끝내거나 지우는 창. 시각은 이 PC 의 시간으로 적는다.</summary>
public partial class EventWindow : Window
{
    private readonly Func<AdminRequest, Task<AdminResponse>> _send;
    private readonly DateTime _today = DateTime.Today;
    private bool _busy;

    internal EventWindow(Window owner, Func<AdminRequest, Task<AdminResponse>> send)
    {
        InitializeComponent();
        TitleBar.Match(this);
        Owner = owner;
        _send = send;
        StartDay.Items.Add("지금");
        for (int i = 0; i < AdminRewardEvent.MaxDaysAhead; i++)
        {
            string day = DayName(_today, i);
            StartDay.Items.Add(day);
            EndDay.Items.Add(day);
        }
        StartDay.SelectedIndex = EndDay.SelectedIndex = 0;
        foreach (var box in new[] { ExpBox, GpBox, FpBox })
        {
            box.Items.Add("그대로");
            for (int n = 2; n <= AdminRewardEvent.MaxTimes; n++) box.Items.Add($"{n}배");
            box.SelectedIndex = 0;
        }
        Loaded += async (_, _) => { NameBox.Focus(); await RunAsync(async () => { await LoadAsync(); Show("", error: false); }); };
    }

    /// <summary>날짜 고르기의 한 줄. 예: 오늘 12-29 (화)</summary>
    internal static string DayName(DateTime today, int days)
        => (days == 0 ? "오늘 " : days == 1 ? "내일 " : "") + today.AddDays(days).ToString("MM-dd (ddd)", CultureInfo.GetCultureInfo("ko-KR"));

    private void UpdateButtons()
    {
        if (DeleteButton is null) return; // 화면을 만드는 중
        AddButton.IsEnabled = !_busy && NameBox.Text.Trim().Length > 0 && (ExpBox.SelectedIndex > 0 || GpBox.SelectedIndex > 0 || FpBox.SelectedIndex > 0);
        DeleteButton.IsEnabled = !_busy && EventGrid.SelectedItem is not null;
        DeleteButton.Content = EventGrid.SelectedItem is EventRow row && row.State == RewardEventState.Running ? "지금 끝내기" : "삭제";
    }

    private void Name_TextChanged(object sender, TextChangedEventArgs e) => UpdateButtons();
    private void Times_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();
    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();
    private void StartDay_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => StartTime.Visibility = StartDay.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void Show(string text, bool error)
    {
        Status.Text = text;
        Status.SetResourceReference(TextBlock.ForegroundProperty, error ? "ErrorInk" : "Ink");
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        try { await work(); }
        catch (Exception ex) { Show("서버와 통신하지 못했습니다. " + ex.Message, error: true); }
        finally
        {
            _busy = false;
            UpdateButtons();
        }
    }

    private async Task LoadAsync()
    {
        var res = await _send(new("rewardEvents"));
        var now = DateTimeOffset.Now;
        EventGrid.ItemsSource = (res.RewardEvents ?? throw new InvalidOperationException(res.Message)).ConvertAll(e => new EventRow(e, now));
    }

    /// <summary>"20:00" 같은 시각을 읽는다. 24:00 은 그날 밤 12시다.</summary>
    internal static bool Time(string text, out TimeSpan time)
    {
        time = TimeSpan.FromDays(1);
        if (text.Trim() == "24:00") return true;
        bool ok = TimeOnly.TryParseExact(text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t);
        time = t.ToTimeSpan();
        return ok;
    }

    private async void Add_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        bool later = StartDay.SelectedIndex > 0;
        var start = TimeSpan.Zero;
        if (!Time(EndTime.Text, out var end) || later && !Time(StartTime.Text, out start)) { Show("시각은 20:00 처럼 적으세요.", error: true); return; }
        var res = await _send(new("addRewardEvent")
        {
            Text = NameBox.Text, At = later ? _today.AddDays(StartDay.SelectedIndex - 1) + start : null, EndAt = _today.AddDays(EndDay.SelectedIndex) + end,
            ExpTimes = ExpBox.SelectedIndex + 1, GpTimes = GpBox.SelectedIndex + 1, FpTimes = FpBox.SelectedIndex + 1,
        });
        if (res.Ok)
        {
            NameBox.Clear();
            await LoadAsync();
        }
        Show(res.Message ?? "", error: !res.Ok);
    });

    private async void Delete_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (EventGrid.SelectedItem is not EventRow row) return;
        string ask = row.State switch
        {
            RewardEventState.Running => "이 이벤트를 지금 끝낼까요?\n접속자에게 끝났다고 알립니다.",
            RewardEventState.Ended => "이 이벤트를 목록에서 지울까요?\n이벤트 때부터 계속 접속해 있는 사람은 늘어난 접속 GP를 받지 못합니다.",
            _ => "이 이벤트를 지울까요?",
        };
        if (SkinDialog.Ask(this, $"{ask}\n\n{row.Event.Name}\n{row.StartText} ~ {row.EndText}\n{row.Event.TimesText}", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var res = await _send(new("deleteRewardEvent") { EventId = row.Event.Id });
        await LoadAsync();
        Show(res.Message ?? "", error: !res.Ok);
    });
}
