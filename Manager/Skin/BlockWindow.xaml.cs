using System.Windows;
using System.Windows.Controls;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>접속 주소를 차단하고, 차단한 주소를 보고 푸는 창. 끊길 사람을 서버에 물어 확인받은 뒤에 차단한다.</summary>
public partial class BlockWindow : Window
{
    private readonly Func<AdminRequest, Task<AdminResponse>> _send;
    private bool _busy;

    /// <summary>address: 미리 채울 주소. 없으면 빈 문자열.</summary>
    internal BlockWindow(Window owner, string address, Func<AdminRequest, Task<AdminResponse>> send)
    {
        InitializeComponent();
        TitleBar.Match(this);
        Owner = owner;
        _send = send;
        AddressBox.Text = address;
        Loaded += async (_, _) => { AddressBox.Focus(); await RunAsync(async () => { await LoadAsync(); Show("", error: false); }); };
    }

    private void UpdateButtons()
    {
        if (UnblockButton is null) return; // 화면을 만드는 중
        BlockButton.IsEnabled = !_busy && AddressBox.Text.Trim().Length > 0;
        UnblockButton.IsEnabled = !_busy && BlockGrid.SelectedItem is not null;
    }

    private void Address_TextChanged(object sender, TextChangedEventArgs e) => UpdateButtons();
    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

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
        var res = await _send(new("blocks"));
        BlockGrid.ItemsSource = (res.Blocks ?? throw new InvalidOperationException(res.Message)).ConvertAll(b => new BlockRow(b));
    }

    private async void Block_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var period = (ComboBoxItem)DaysBox.SelectedItem;
        var request = new AdminRequest("blockAddress")
        {
            Address = AddressBox.Text.Trim(), Text = NoteBox.Text, Days = int.TryParse((string)period.Tag, out int days) ? days : null,
        };
        var online = await _send(request with { Preview = true });
        if (!online.Ok) { Show(online.Message ?? "", error: true); return; }
        if (SkinDialog.Ask(this, $"{request.Address} 에서 오는 접속을 차단할까요? ({period.Content})\n\n"
                + (online.Count > 0 ? $"지금 접속 중인 {online.Count}명이 바로 끊깁니다: {online.Message}" : "지금 이 주소로 접속 중인 사람은 없습니다."),
                MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var res = await _send(request);
        if (res.Ok)
        {
            AddressBox.Clear();
            NoteBox.Clear();
            await LoadAsync();
        }
        Show(res.Message ?? "", error: !res.Ok);
    });

    private async void Unblock_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (BlockGrid.SelectedItem is not BlockRow row) return;
        var res = await _send(new("unblockAddress") { Address = row.Address });
        await LoadAsync();
        Show(res.Message ?? "", error: !res.Ok);
    });
}
