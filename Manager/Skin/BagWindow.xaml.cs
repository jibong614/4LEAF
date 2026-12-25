using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>아바타의 가방을 보고 물건을 넣고 빼는 창. 접속 중인 계정은 보기만 한다.</summary>
public partial class BagWindow : Window
{
    private readonly Func<AdminRequest, Task<AdminResponse>> _send;
    private readonly string _account;
    private readonly long _avatarId;
    private AdminBag? _bag;
    private bool _busy;

    internal BagWindow(Window owner, string account, long avatarId, List<ShopProduct> goods, Func<AdminRequest, Task<AdminResponse>> send)
    {
        InitializeComponent();
        TitleBar.Match(this);
        Owner = owner;
        (_account, _avatarId, _send) = (account, avatarId, send);
        GoodsGrid.ItemsSource = goods;
        CollectionViewSource.GetDefaultView(goods).Filter = o => Search.Text.Trim() is var q && (q.Length == 0 || o is ShopProduct p && p.Matches(q));
        BagTitle.Text = "가방";
        Loaded += async (_, _) => await RunAsync("bag", goods.Count > 0 ? "" : "게임 폴더에서 DBInfo.pak을 읽지 못해 넣을 상품을 표시할 수 없습니다.");
    }

    private async Task RunAsync(string cmd, string done = "", uint? key = null, long? item = null)
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        try
        {
            var res = await _send(new(cmd) { Account = _account, AvatarId = _avatarId, ItemKey = key, ItemId = item });
            if (res.Bag is { } bag)
            {
                _bag = bag;
                Title = $"{bag.Avatar} ({_account}) 의 가방";
                BagTitle.Text = $"{bag.Avatar} ({bag.Gender}) 의 가방 {bag.Items.Count}/{bag.Slots}칸";
                BagGrid.ItemsSource = bag.Items;
            }
            string text = res.Message ?? done;
            if (res.Ok && _bag is { Online: true }) text = "접속 중인 계정이라 보기만 할 수 있습니다. 접속을 끊은 뒤 새로 고침을 누르세요.";
            Show(text, error: !res.Ok);
        }
        catch (Exception ex) { Show("서버와 통신하지 못했습니다. " + ex.Message, error: true); }
        finally
        {
            _busy = false;
            UpdateButtons();
        }
    }

    private void Show(string text, bool error)
    {
        Status.Text = text;
        Status.SetResourceReference(TextBlock.ForegroundProperty, error ? "ErrorInk" : "Ink");
    }

    private void UpdateButtons()
    {
        bool can = !_busy && _bag is { Online: false };
        TakeButton.IsEnabled = can && BagGrid.SelectedItem is AdminBagItem;
        GiveButton.IsEnabled = can && GoodsGrid.SelectedItem is ShopProduct;
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();
    private void Search_TextChanged(object sender, TextChangedEventArgs e) => CollectionViewSource.GetDefaultView(GoodsGrid.ItemsSource).Refresh();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RunAsync("bag");

    private async void Give_Click(object sender, RoutedEventArgs e)
    {
        if (GoodsGrid.SelectedItem is ShopProduct p) await RunAsync("giveItem", key: p.Key);
    }

    private async void Take_Click(object sender, RoutedEventArgs e)
    {
        if (BagGrid.SelectedItem is not AdminBagItem item) return;
        if (SkinDialog.Ask(this, $"가방에서 '{item.Name}' 을(를) 뺄까요?\n\nGP 는 돌려주지 않습니다. 필요하면 같은 상품을 다시 넣을 수 있습니다.", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        await RunAsync("takeItem", item: item.Id);
    }
}
