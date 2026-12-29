using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>아이템 고르기의 한 줄.</summary>
internal sealed record ExchangeItem(uint Key, string Label, ShopProduct Product)
{
    public override string ToString() => Label; // 화면 낭독기가 읽는 이름
}

/// <summary>FP 교환소의 상품을 보고 더하고 고치고 지우는 창. 줄을 고르면 아래 칸에서 그것을 고친다.</summary>
public partial class ExchangeWindow : Window
{
    private readonly Func<AdminRequest, Task<AdminResponse>> _send;
    private bool _busy;

    internal ExchangeWindow(Window owner, List<ShopProduct> goods, Func<AdminRequest, Task<AdminResponse>> send)
    {
        InitializeComponent();
        TitleBar.Match(this);
        Owner = owner;
        _send = send;
        var items = goods.ConvertAll(g => new ExchangeItem(g.Key, $"{g.Name} ({string.Join(' ', new[] { g.Gender, g.Kind }.Where(x => x.Length > 0))})", g));
        ItemBox.ItemsSource = items;
        CollectionViewSource.GetDefaultView(items).Filter = o => Search.Text.Trim() is var q && (q.Length == 0 || ((ExchangeItem)o).Product.Matches(q));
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

    private AdminFpGoods? Picked => (GoodsGrid.SelectedItem as FpGoodsRow)?.Goods;
    private bool ItemKind => KindBox.SelectedIndex == 1;

    private void UpdateButtons()
    {
        if (GoodsGrid is null) return; // 화면을 만드는 중
        bool picked = Picked is not null;
        FormPanel.Header = picked ? "고른 상품" : "새 상품";
        SaveButton.Content = picked ? "저장" : "추가";
        SaveButton.IsEnabled = !_busy && (ItemKind ? ItemBox.SelectedItem is not null : Number(GpBox.Text, out int gp) && gp > 0) && Number(FpBox.Text, out int fp) && fp > 0 && Number(DailyBox.Text, out _);
        DeleteButton.IsEnabled = NewButton.IsEnabled = !_busy && picked;
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e) => UpdateButtons();
    private void Item_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();
    private void New_Click(object sender, RoutedEventArgs e) => GoodsGrid.SelectedItem = null;

    private void Kind_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ItemPanel is null) return; // 화면을 만드는 중
        GpBox.Visibility = ItemKind ? Visibility.Collapsed : Visibility.Visible;
        ItemPanel.Visibility = ItemKind ? Visibility.Visible : Visibility.Collapsed;
        if (ItemKind && ItemBox.Items.Count == 0 && Search.Text.Length == 0) Show("게임 폴더에서 DBInfo.pak을 읽지 못해 아이템을 고를 수 없습니다.", error: true);
        UpdateButtons();
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        CollectionViewSource.GetDefaultView(ItemBox.ItemsSource).Refresh();
        if (ItemBox.SelectedItem is null || !ItemBox.Items.Contains(ItemBox.SelectedItem)) ItemBox.SelectedIndex = Search.Text.Trim().Length > 0 && ItemBox.Items.Count > 0 ? 0 : -1;
        UpdateButtons();
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var goods = Picked;
        Search.Text = "";
        KindBox.SelectedIndex = goods is { ItemKey: not 0 } ? 1 : 0;
        GpBox.Text = goods is { Gp: > 0 } ? $"{goods.Gp:N0}" : "";
        ItemBox.SelectedItem = goods is null ? null : ItemBox.Items.Cast<ExchangeItem>().FirstOrDefault(i => i.Key == goods.ItemKey);
        FpBox.Text = goods is null ? "" : $"{goods.Fp:N0}";
        DailyBox.Text = $"{goods?.Daily ?? 1}";
        OnBox.IsChecked = goods?.On ?? true;
        Show("", error: false); // 앞의 결과가 새로 고른 줄의 것처럼 보이지 않게
        UpdateButtons();
    }

    private async Task LoadAsync()
    {
        var res = await _send(new("fpGoods"));
        GoodsGrid.ItemsSource = (res.FpGoods ?? throw new InvalidOperationException(res.Message)).ConvertAll(g => new FpGoodsRow(g));
        GoodsGrid.SelectedItem = null;
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        int gp = 0;
        var item = ItemKind ? ItemBox.SelectedItem as ExchangeItem : null;
        if (ItemKind ? item is null : !Number(GpBox.Text, out gp)) return;
        if (!Number(FpBox.Text, out int fp) || !Number(DailyBox.Text, out int daily)) return;
        var res = await _send(new("saveFpGoods") { FpGoods = new(Picked?.Id ?? 0, gp, item?.Key ?? 0, fp, daily, OnBox.IsChecked == true) });
        if (res.Ok) await LoadAsync(); // 거절되면 쓴 것을 그대로 두고 고치게 한다
        Show(res.Message ?? "", error: !res.Ok);
    });

    private async void Delete_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (GoodsGrid.SelectedItem is not FpGoodsRow row) return;
        if (SkinDialog.Ask(this, $"이 상품을 지울까요?\n\n{row.Goods.Name}, {row.FpText}\n\n이미 바꾼 사람의 GP와 아이템은 그대로 둡니다. 잠시 쉬려면 지우지 말고 [사용]을 끄세요.", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var res = await _send(new("deleteFpGoods") { FpGoods = row.Goods });
        await LoadAsync();
        Show(res.Message ?? "", error: !res.Ok);
    });
}
