using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>상점 고르기의 한 줄. Shop 이 비어 있으면 모든 상점이다.</summary>
internal sealed record SaleShop(string Shop, string Label)
{
    public override string ToString() => Label; // 화면 낭독기가 읽는 이름
}

/// <summary>상점 할인을 정하고, 정한 할인을 보고 지우는 창. 시각은 이 PC 의 시간으로 적는다.</summary>
public partial class SaleWindow : Window
{
    private readonly Func<AdminRequest, Task<AdminResponse>> _send;
    private readonly DateTime _today = DateTime.Today;
    private bool _busy;

    internal SaleWindow(Window owner, Func<AdminRequest, Task<AdminResponse>> send)
    {
        InitializeComponent();
        TitleBar.Match(this);
        Owner = owner;
        _send = send;
        ShopBox.ItemsSource = new[] { new SaleShop("", "모든 상점") }.Concat(Enum.GetValues<ShopKind>().Where(k => ShopRules.NameOf(k).Length > 0).Select(k => new SaleShop(k.ToString(), ShopRules.NameOf(k)))).ToList();
        ShopBox.SelectedIndex = 0;
        StartDay.Items.Add("지금");
        EndDay.Items.Add("계속");
        for (int i = 0; i < AdminRewardEvent.MaxDaysAhead; i++)
        {
            StartDay.Items.Add(EventWindow.DayName(_today, i));
            EndDay.Items.Add(EventWindow.DayName(_today, i));
        }
        StartDay.SelectedIndex = EndDay.SelectedIndex = 0;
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

    /// <summary>고른 요일. 일요일이 1, 월요일이 2 … 토요일이 64 이다. 화면은 월요일부터 늘어놓는다.</summary>
    private int Days => DayPanel.Children.OfType<CheckBox>().Select((box, i) => box.IsChecked == true ? 1 << (i + 1) % 7 : 0).Sum();

    private void UpdateButtons()
    {
        if (SaleGrid is null) return; // 화면을 만드는 중
        AddButton.IsEnabled = !_busy && Number(PercentBox.Text, out int percent) && percent > 0 && Days > 0;
        DeleteButton.IsEnabled = !_busy && SaleGrid.SelectedItem is not null;
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e) => UpdateButtons();
    private void Day_Changed(object sender, RoutedEventArgs e) => UpdateButtons();
    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void Span_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        StartTime.Visibility = StartDay.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
        EndTime.Visibility = EndLabel.Visibility = EndDay.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task LoadAsync()
    {
        var res = await _send(new("sales"));
        var now = DateTimeOffset.Now;
        SaleGrid.ItemsSource = (res.Sales ?? throw new InvalidOperationException(res.Message)).ConvertAll(s => new SaleRow(s, now));
    }

    private async void Add_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (ShopBox.SelectedItem is not SaleShop shop || !Number(PercentBox.Text, out int percent)) return;
        TimeSpan start = default, end = default;
        if (StartDay.SelectedIndex > 0 && !EventWindow.Time(StartTime.Text, out start) || EndDay.SelectedIndex > 0 && !EventWindow.Time(EndTime.Text, out end)) { Show("시각은 20:00 처럼 적으세요.", error: true); return; }
        var res = await _send(new("addSale")
        {
            Sale = new(0, shop.Shop, percent, Days, StartDay.SelectedIndex > 0 ? _today.AddDays(StartDay.SelectedIndex - 1) + start : null, EndDay.SelectedIndex > 0 ? _today.AddDays(EndDay.SelectedIndex - 1) + end : null),
        });
        if (res.Ok) await LoadAsync();
        Show(res.Message ?? "", error: !res.Ok);
    });

    private async void Delete_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (SaleGrid.SelectedItem is not SaleRow row) return;
        if (SkinDialog.Ask(this, $"이 할인을 지울까요?\n\n{row.ShopName} {row.PercentText}\n{row.Sale.WhenText}", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var res = await _send(new("deleteSale") { Sale = row.Sale });
        await LoadAsync();
        Show(res.Message ?? "", error: !res.Ok);
    });
}
