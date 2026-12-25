using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>아바타의 GP·FP 변화와 운영자가 바꾼 내용을 최근 것부터 보여 주는 창.</summary>
public partial class PointLogWindow : Window
{
    private readonly Func<AdminRequest, Task<AdminResponse>> _send;
    private readonly string _account;
    private readonly long _avatarId;
    private readonly ObservableCollection<AdminPointEntry> _entries = [];
    private int _request;

    internal PointLogWindow(Window owner, string account, long avatarId, Func<AdminRequest, Task<AdminResponse>> send)
    {
        InitializeComponent();
        TitleBar.Match(this);
        Owner = owner;
        (_account, _avatarId, _send) = (account, avatarId, send);
        LogGrid.ItemsSource = _entries;
        Loaded += async (_, _) => await LoadAsync(more: false);
    }

    private async Task LoadAsync(bool more)
    {
        int request = ++_request; // 종류를 빨리 바꾸면 먼저 보낸 요청의 답은 버린다
        MoreButton.IsEnabled = false;
        try
        {
            var res = await _send(new("pointLog")
            {
                AvatarId = _avatarId,
                Kind = (KindBox.SelectedItem as ComboBoxItem)?.Tag as string,
                BeforeId = more && _entries.Count > 0 ? _entries[^1].Id : null,
            });
            if (request != _request) return;
            if (res.PointLog is not { } log) { Show(res.Message ?? "기록을 읽지 못했습니다.", error: true); return; }
            Title = $"{log.Avatar} ({_account}) 의 GP·FP 기록";
            LogTitle.Text = $"{log.Avatar} 의 기록 · 지금 {log.Gp:N0} GP, {log.Fp:N0} FP" + (log.Level is { } level ? $" · {level}" : "");
            if (!more) _entries.Clear();
            foreach (var e in log.Entries) _entries.Add(e);
            MoreButton.IsEnabled = log.More;
            Show(_entries.Count == 0 ? "기록이 없습니다." : $"{_entries.Count:N0}건 표시" + (log.More ? " · 더 오래된 기록이 있습니다." : " · 처음 기록까지 모두 표시했습니다."), error: false);
        }
        catch (Exception ex)
        {
            if (request != _request) return;
            MoreButton.IsEnabled = more; // 다시 시도할 수 있게
            Show("서버와 통신하지 못했습니다. " + ex.Message, error: true);
        }
    }

    private void Show(string text, bool error)
    {
        Status.Text = text;
        Status.SetResourceReference(TextBlock.ForegroundProperty, error ? "ErrorInk" : "Ink");
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync(more: false);
    private async void More_Click(object sender, RoutedEventArgs e) => await LoadAsync(more: true);
    private async void Kind_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) await LoadAsync(more: false); }
}
