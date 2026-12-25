using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>여러 아바타에게 GP·FP 를 한꺼번에 주는 창. 받을 아바타 수를 서버에 물어 확인받은 뒤에 준다.</summary>
public partial class GiftWindow : Window
{
    private readonly Func<AdminRequest, Task<AdminResponse>> _send;
    private bool _busy;

    /// <summary>지급했거나 지급했을 수 있어 계정 목록을 다시 읽어야 하는지.</summary>
    internal bool Changed { get; private set; }

    internal GiftWindow(Window owner, Func<AdminRequest, Task<AdminResponse>> send)
    {
        InitializeComponent();
        TitleBar.Match(this);
        Owner = owner;
        _send = send;
        Loaded += (_, _) => { GpBox.Focus(); GpBox.SelectAll(); };
    }

    private static bool Number(string text, out int value)
        => int.TryParse(text.Trim(), NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);

    private void UpdateButton()
    {
        if (GiveButton is null || GpBox is null || FpBox is null) return; // 화면을 만드는 중
        GiveButton.IsEnabled = !_busy && Number(GpBox.Text, out int gp) && Number(FpBox.Text, out int fp) && (gp > 0 || fp > 0);
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e) => UpdateButton();

    private void Show(string text, bool error)
    {
        Status.Text = text;
        Status.SetResourceReference(TextBlock.ForegroundProperty, error ? "ErrorInk" : "Ink");
    }

    private async void Give_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !Number(GpBox.Text, out int gp) || !Number(FpBox.Text, out int fp)) return;
        var target = (ComboBoxItem)TargetBox.SelectedItem;
        var request = new AdminRequest("giveAll") { Kind = (string)target.Tag, Gp = gp, Fp = fp, Text = GiftNote.Text };
        _busy = true;
        UpdateButton();
        bool sent = false;
        try
        {
            var count = await _send(request with { Preview = true });
            if (!count.Ok || count.Count is not { } n) { Show(count.Message ?? "이 서버는 전체 지급을 할 수 없습니다.", error: true); return; }
            if (n == 0) { Show("받을 아바타가 없습니다.", error: true); return; }
            if (SkinDialog.Ask(this, $"{target.Content} {n:N0}개에 지급할까요?\n\n아바타마다 GP {gp:N0}, FP {fp:N0}\n\n한꺼번에 되돌리는 기능은 없습니다.", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            sent = true;
            var res = await _send(request);
            Changed |= res.Ok;
            Show(res.Message ?? "", error: !res.Ok);
            if (res.Ok) GpBox.Text = FpBox.Text = "0"; // 한 번 더 눌러 두 번 주지 않게
        }
        catch (Exception ex)
        {
            Changed |= sent;
            Show(sent ? "서버의 답을 받지 못했습니다. 이미 지급했을 수 있으니 아바타의 기록을 확인한 뒤 다시 하세요." : "서버와 통신하지 못했습니다. " + ex.Message, error: true);
        }
        finally
        {
            _busy = false;
            UpdateButton();
        }
    }
}
