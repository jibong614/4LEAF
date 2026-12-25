using System.Windows;
using System.Windows.Controls;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>아바타의 이름을 바꾸거나 아바타를 지우는 창. 접속 중인 계정은 서버가 거절한다.</summary>
public partial class AvatarWindow : Window
{
    private readonly Func<AdminRequest, Task<AdminResponse>> _send;
    private readonly string _account;
    private readonly long _avatarId;
    private string _name;
    private bool _busy;

    /// <summary>바꾼 것이 있어 계정 목록을 다시 읽어야 하는지.</summary>
    internal bool Changed { get; private set; }

    internal AvatarWindow(Window owner, string account, long avatarId, string name, Func<AdminRequest, Task<AdminResponse>> send)
    {
        InitializeComponent();
        TitleBar.Match(this);
        Owner = owner;
        (_account, _avatarId, _name, _send) = (account, avatarId, name, send);
        ShowName();
        Loaded += (_, _) => { NewName.Focus(); NewName.SelectAll(); };
    }

    private void ShowName()
    {
        Title = $"{_name} ({_account})";
        NewName.Text = _name;
        UpdateButtons();
    }

    private async Task<bool> RunAsync(AdminRequest request)
    {
        if (_busy) return false;
        _busy = true;
        UpdateButtons();
        try
        {
            var res = await _send(request with { Account = _account, AvatarId = _avatarId });
            Show(res.Message ?? "", error: !res.Ok);
            Changed |= res.Ok;
            return res.Ok;
        }
        catch (Exception ex)
        {
            Show("서버와 통신하지 못했습니다. " + ex.Message, error: true);
            return false;
        }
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
        RenameButton.IsEnabled = !_busy && NewName.Text.Trim() is { Length: > 0 } name && name != _name;
        DeleteButton.IsEnabled = !_busy;
    }

    private void NewName_TextChanged(object sender, TextChangedEventArgs e) => UpdateButtons();

    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        string name = NewName.Text.Trim();
        if (!await RunAsync(new("renameAvatar") { Text = name })) return;
        _name = name;
        ShowName();
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (SkinDialog.Ask(this, $"아바타 '{_name}' 을(를) 지울까요?\n\n가방, GP·FP, 기록도 함께 지워지며 되돌릴 수 없습니다.", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        if (await RunAsync(new("deleteAvatar"))) Close();
    }
}
