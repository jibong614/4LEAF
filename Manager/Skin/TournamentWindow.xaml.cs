using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>주사위 대회를 만들고 대진을 보는 창. 연결이 끊긴 경기처럼 결과가 저절로 적히지 않은 경기는 승자를 정할 수 있다.</summary>
public partial class TournamentWindow : Window
{
    private readonly Func<AdminRequest, Task<AdminResponse>> _send;
    private readonly DateTime _today = DateTime.Today;
    private bool _busy;

    internal TournamentWindow(Window owner, Func<AdminRequest, Task<AdminResponse>> send)
    {
        InitializeComponent();
        TitleBar.Match(this);
        Owner = owner;
        _send = send;
        for (int i = 0; i < AdminTournament.MaxDaysAhead; i++) StartDay.Items.Add(EventWindow.DayName(_today, i));
        StartDay.SelectedIndex = 0;
        Loaded += async (_, _) => await RunAsync(async () => { await LoadAsync(); Show("", error: false); });
    }

    private static bool Number(string text, out int value)
        => int.TryParse(text.Trim(), NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);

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

    private AdminTournament? Picked => (TournamentGrid.SelectedItem as TournamentRow)?.Tournament;

    private void UpdateButtons()
    {
        if (TournamentGrid is null) return; // 화면을 만드는 중
        AddButton.IsEnabled = !_busy && NameBox.Text.Trim().Length > 0 && StartTime.Text.Trim().Length > 0 && Number(PeopleBox.Text, out _) && Number(RoundBox.Text, out _) && Number(Gp1Box.Text, out _) && Number(Gp2Box.Text, out _);
        RefreshButton.IsEnabled = !_busy;
        DeleteButton.IsEnabled = !_busy && Picked is not null;
        DeleteButton.Content = Picked is { Active: false } ? "기록 삭제" : "대회 취소";
        WinAButton.IsEnabled = WinBButton.IsEnabled = !_busy && MatchGrid.SelectedItem is MatchRow { Playing: true };
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e) => UpdateButtons();
    private void Match_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var t = Picked;
        MatchPanel.Header = t is null ? "대진" : $"대진 - {t.Name}";
        // 지금 회전이 위로 오게 한다
        MatchGrid.ItemsSource = t?.Matches.OrderByDescending(m => m.Round).ThenBy(m => m.No).Select(m => new MatchRow(t, m)).ToList();
        PlayersText.Text = t is null ? "" : t.State == TournamentState.Running && t.RoundEndsAt is { } end ? $"이번 회전은 {end.ToLocalTime():MM-dd HH:mm}까지입니다."
            : t.Players.Count == 0 ? "참가자가 없습니다." : "참가자: " + string.Join(", ", t.Players.Select(p => p.Name));
        UpdateButtons();
    }

    private async Task LoadAsync()
    {
        long? picked = Picked?.Id;
        var res = await _send(new("tournaments"));
        var rows = (res.Tournaments ?? throw new InvalidOperationException(res.Message)).ConvertAll(t => new TournamentRow(t));
        TournamentGrid.ItemsSource = rows;
        TournamentGrid.SelectedItem = rows.Find(r => r.Tournament.Id == picked) ?? rows.FirstOrDefault();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RunAsync(async () => { await LoadAsync(); Show("", error: false); });

    private async void Add_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (!Number(PeopleBox.Text, out int people) || !Number(RoundBox.Text, out int round) || !Number(Gp1Box.Text, out int gp1) || !Number(Gp2Box.Text, out int gp2)) return;
        if (!EventWindow.Time(StartTime.Text, out var start)) { Show("시각은 20:00 처럼 적으세요.", error: true); return; }
        var res = await _send(new("addTournament") { Tournament = new(0, NameBox.Text, _today.AddDays(StartDay.SelectedIndex) + start, round, people, gp1, gp2) });
        if (res.Ok)
        {
            NameBox.Clear();
            TournamentGrid.SelectedItem = null; // 새로 만든 대회를 고르게
            await LoadAsync();
        }
        Show(res.Message ?? "", error: !res.Ok);
    });

    private async void Delete_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (TournamentGrid.SelectedItem is not TournamentRow row) return;
        string ask = row.Tournament.Active ? "이 대회를 취소할까요?\n참가자에게 알리고 상금은 주지 않습니다." : "이 대회의 기록을 지울까요?\n이미 받은 상금은 그대로 둡니다.";
        if (SkinDialog.Ask(this, $"{ask}\n\n{row.Tournament.Name}\n{row.StartText}, {row.PlayersText}, {row.StateText}", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var res = await _send(new("deleteTournament") { Tournament = row.Tournament });
        await LoadAsync();
        Show(res.Message ?? "", error: !res.Ok);
    });

    private async void WinA_Click(object sender, RoutedEventArgs e) => await WinAsync(m => m.A);
    private async void WinB_Click(object sender, RoutedEventArgs e) => await WinAsync(m => m.B!.Value);

    private Task WinAsync(Func<AdminTournamentMatch, long> who) => RunAsync(async () =>
    {
        if (MatchGrid.SelectedItem is not MatchRow { Playing: true } row) return;
        long winner = who(row.Match);
        if (SkinDialog.Ask(this, $"{row.RoundText} {row.A} : {row.B}\n\n{row.Tournament.NameOf(winner)} 님이 이긴 것으로 정할까요? 되돌릴 수 없습니다.", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var res = await _send(new("setMatchWinner") { MatchId = row.Match.Id, PlayerId = winner });
        await LoadAsync();
        Show(res.Message ?? "", error: !res.Ok);
    });
}
