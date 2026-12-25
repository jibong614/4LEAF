using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>공지를 예약하고, 예약한 공지를 보고 지우는 창. 시각은 이 PC 의 시간으로 적는다.</summary>
public partial class NoticeWindow : Window
{
    private static readonly CultureInfo Korean = CultureInfo.GetCultureInfo("ko-KR");
    private readonly Func<AdminRequest, Task<AdminResponse>> _send;
    private readonly DateTime _today = DateTime.Today;
    private bool _busy;

    internal NoticeWindow(Window owner, Func<AdminRequest, Task<AdminResponse>> send)
    {
        InitializeComponent();
        TitleBar.Match(this);
        Owner = owner;
        _send = send;
        for (int i = 0; i < AdminPlannedNotice.MaxDaysAhead; i++)
            DayBox.Items.Add((i == 0 ? "오늘 " : i == 1 ? "내일 " : "") + _today.AddDays(i).ToString("MM-dd (ddd)", Korean));
        for (int i = 0; i < 7; i++) WeekdayBox.Items.Add(_today.AddDays(i).ToString("dddd", Korean)); // 오늘 요일부터
        DayBox.SelectedIndex = WeekdayBox.SelectedIndex = 0;
        TimeBox.Text = DateTime.Now.AddHours(1).ToString("HH:00", CultureInfo.InvariantCulture);
        if (DateTime.Now.Hour == 23) DayBox.SelectedIndex = WeekdayBox.SelectedIndex = 1;
        Loaded += async (_, _) => { BodyBox.Focus(); await RunAsync(async () => { await LoadAsync(); Show("", error: false); }); };
    }

    private void UpdateButtons()
    {
        if (DeleteButton is null) return; // 화면을 만드는 중
        AddButton.IsEnabled = !_busy && BodyBox.Text.Trim().Length > 0;
        DeleteButton.IsEnabled = !_busy && NoticeGrid.SelectedItem is not null;
    }

    private void Body_TextChanged(object sender, TextChangedEventArgs e) => UpdateButtons();
    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void Kind_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EveryPart is null) return;
        static Visibility If(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
        DayBox.Visibility = If(KindBox.SelectedIndex == 0);
        WeekdayBox.Visibility = If(KindBox.SelectedIndex == 2);
        TimePart.Visibility = If(KindBox.SelectedIndex != 3);
        EveryPart.Visibility = If(KindBox.SelectedIndex == 3);
    }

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
        var res = await _send(new("plannedNotices"));
        var now = DateTimeOffset.Now;
        NoticeGrid.ItemsSource = (res.PlannedNotices ?? throw new InvalidOperationException(res.Message)).ConvertAll(n => new NoticeRow(n, now));
    }

    /// <summary>고른 값으로 처음 보낼 시각과 되풀이할 간격을 정한다. 잘못 적었으면 이유를 돌려준다.</summary>
    private (DateTimeOffset At, int Every, string? Problem) Read(DateTime now)
    {
        if (KindBox.SelectedIndex == 3)
            return int.TryParse(EveryBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int every) && every is >= AdminPlannedNotice.MinEvery and <= AdminPlannedNotice.Daily
                ? (now.AddMinutes(every), every, null) : (default, 0, $"간격은 {AdminPlannedNotice.MinEvery}~{AdminPlannedNotice.Daily:N0}분으로 적으세요.");
        if (!TimeOnly.TryParseExact(TimeBox.Text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return (default, 0, "시각은 20:00 처럼 적으세요.");
        int days = KindBox.SelectedIndex switch { 0 => DayBox.SelectedIndex, 2 => WeekdayBox.SelectedIndex, _ => 0 };
        var at = _today.AddDays(days) + time.ToTimeSpan();
        if (KindBox.SelectedIndex == 0)
            return at > now ? (at, 0, null) : (default, 0, "이미 지난 시각입니다. 날짜나 시각을 바꾸세요.");
        int period = KindBox.SelectedIndex == 1 ? AdminPlannedNotice.Daily : AdminPlannedNotice.Weekly;
        while (at <= now) at = at.AddMinutes(period); // 오늘 그 시각이 지났으면 다음 차례부터
        return (at, period, null);
    }

    private async void Add_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var (at, every, problem) = Read(DateTime.Now);
        if (problem is not null) { Show(problem, error: true); return; }
        var res = await _send(new("planNotice") { At = at, Minutes = every, Text = BodyBox.Text });
        if (res.Ok)
        {
            BodyBox.Clear();
            await LoadAsync();
        }
        Show(res.Message ?? "", error: !res.Ok);
    });

    private async void Delete_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (NoticeGrid.SelectedItem is not NoticeRow row) return;
        if (SkinDialog.Ask(this, $"이 공지 예약을 지울까요?\n\n{row.NextText} · {row.EveryText}\n{row.Body}", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var res = await _send(new("deleteNotice") { NoticeId = row.Notice.Id });
        await LoadAsync();
        Show(res.Message ?? "", error: !res.Ok);
    });
}
