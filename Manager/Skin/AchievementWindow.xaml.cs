using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>종류 고르기의 한 줄.</summary>
public sealed record AchievementKindItem(AchievementKind Kind, string Label, string Unit)
{
    public override string ToString() => Label; // 화면 낭독기가 읽는 이름
}

/// <summary>도전 과제 목록을 보고 더하고 고치고 지우는 창. 줄을 고르면 아래 칸에서 그것을 고친다.</summary>
public partial class AchievementWindow : Window
{
    private readonly Func<AdminRequest, Task<AdminResponse>> _send;
    private bool _busy;

    internal AchievementWindow(Window owner, Func<AdminRequest, Task<AdminResponse>> send)
    {
        InitializeComponent();
        TitleBar.Match(this);
        Owner = owner;
        _send = send;
        KindBox.ItemsSource = AdminAchievement.Kinds.Select(k => new AchievementKindItem(k.Kind, k.Label, k.Unit)).ToList();
        KindBox.SelectedIndex = 0;
        Loaded += async (_, _) => await RunAsync(async () => { await LoadAsync(); Show("", error: false); });
    }

    private AdminAchievement? Picked => (AchievementGrid.SelectedItem as AchievementRow)?.Goal;

    private static bool Number(string text, out int value)
        => int.TryParse(text.Trim(), NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);

    private void UpdateButtons()
    {
        if (AchievementGrid is null) return; // 화면을 만드는 중
        bool picked = Picked is not null;
        FormPanel.Header = picked ? "고른 도전 과제" : "새 도전 과제";
        SaveButton.Content = picked ? "저장" : "추가";
        KindBox.IsEnabled = !picked; // 이룬 기록의 뜻이 달라지므로 종류는 바꾸지 않는다
        SaveButton.IsEnabled = !_busy && Number(TargetBox.Text, out int target) && target > 0 && Number(GpBox.Text, out _) && Number(FpBox.Text, out _);
        DeleteButton.IsEnabled = NewButton.IsEnabled = !_busy && picked;
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e) => UpdateButtons();
    private void Kind_SelectionChanged(object sender, SelectionChangedEventArgs e) => UnitText.Text = (KindBox.SelectedItem as AchievementKindItem)?.Unit ?? "";
    private void New_Click(object sender, RoutedEventArgs e) => AchievementGrid.SelectedItem = null;

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var goal = Picked;
        if (goal is not null) KindBox.SelectedItem = KindBox.Items.Cast<AchievementKindItem>().First(k => k.Kind == goal.Kind);
        TargetBox.Text = goal is null ? "" : $"{goal.Target:N0}";
        NameBox.Text = goal?.Name ?? "";
        GpBox.Text = $"{goal?.Gp ?? 0:N0}";
        FpBox.Text = $"{goal?.Fp ?? 0:N0}";
        OnBox.IsChecked = goal?.On ?? true;
        Show("", error: false); // 앞의 결과가 새로 고른 줄의 것처럼 보이지 않게
        UpdateButtons();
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
        var res = await _send(new("achievements"));
        AchievementGrid.ItemsSource = (res.Achievements ?? throw new InvalidOperationException(res.Message)).ConvertAll(a => new AchievementRow(a));
        AchievementGrid.SelectedItem = null;
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (KindBox.SelectedItem is not AchievementKindItem kind || !Number(TargetBox.Text, out int target) || !Number(GpBox.Text, out int gp) || !Number(FpBox.Text, out int fp)) return;
        var res = await _send(new("saveAchievement") { Achievement = new(Picked?.Id ?? 0, kind.Kind, target, NameBox.Text, gp, fp, OnBox.IsChecked == true) });
        if (res.Ok) await LoadAsync(); // 거절되면 쓴 것을 그대로 두고 고치게 한다
        Show(res.Message ?? "", error: !res.Ok);
    });

    private async void Delete_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (AchievementGrid.SelectedItem is not AchievementRow row) return;
        if (SkinDialog.Ask(this, $"이 도전 과제를 지울까요?\n\n{row.Goal.Name}\n{row.Goal.GoalText} · 이룬 사람 {row.DoneText}\n\n이미 받은 GP와 FP는 그대로 둡니다. 누가 이뤘는지는 지워지므로 같은 목표로 다시 만들면 받았던 사람도 또 받습니다. 잠시 쉬려면 지우지 말고 [사용]을 끄세요.",
            MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var res = await _send(new("deleteAchievement") { Achievement = row.Goal });
        await LoadAsync();
        Show(res.Message ?? "", error: !res.Ok);
    });
}
