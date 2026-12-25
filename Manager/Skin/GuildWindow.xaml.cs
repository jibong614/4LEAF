using System.Windows;
using System.Windows.Controls;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>기사단과 단원을 보고, 이름과 단장을 바꾸고, 내보내거나 해산하는 창.</summary>
public partial class GuildWindow : Window
{
    private readonly Func<AdminRequest, Task<AdminResponse>> _send;
    private bool _busy;

    internal GuildWindow(Window owner, Func<AdminRequest, Task<AdminResponse>> send)
    {
        InitializeComponent();
        TitleBar.Match(this);
        Owner = owner;
        _send = send;
        Loaded += async (_, _) => await RunAsync(async () => { await LoadAsync(); Show(GuildGrid.Items.Count == 0 ? "아직 기사단이 없습니다. 이용자가 채팅 칸에 /기사단만들기 이름 을 입력해 만듭니다." : "", error: false); });
    }

    private AdminGuild? Guild => (GuildGrid.SelectedItem as GuildRow)?.Guild;
    private AdminGuildMember? Member => (MemberGrid.SelectedItem as GuildMemberRow)?.Member;

    private void UpdateButtons()
    {
        if (LeaderButton is null) return; // 화면을 만드는 중
        string name = NameBox.Text.Trim();
        RenameButton.IsEnabled = !_busy && Guild is { } g && name.Length > 0 && name != g.Name;
        DeleteButton.IsEnabled = !_busy && Guild is not null;
        RemoveButton.IsEnabled = !_busy && Member is not null;
        LeaderButton.IsEnabled = !_busy && Member is { Leader: false };
    }

    private void Name_TextChanged(object sender, TextChangedEventArgs e) => UpdateButtons();
    private void Member_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void Guild_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        MemberGrid.ItemsSource = Guild?.Members.ConvertAll(m => new GuildMemberRow(m));
        MemberArea.Header = Guild is { } g ? $"{g.Name} 단원" : "단원";
        NameBox.Text = Guild?.Name ?? "";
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

    /// <summary>다시 읽고, 보던 기사단을 그대로 고른다. 없어졌으면 첫 기사단을 고른다.</summary>
    private async Task LoadAsync()
    {
        long? keep = Guild?.Id;
        var res = await _send(new("guilds"));
        var rows = (res.Guilds ?? throw new InvalidOperationException(res.Message)).ConvertAll(g => new GuildRow(g));
        GuildGrid.ItemsSource = rows;
        GuildGrid.SelectedItem = rows.Find(r => r.Guild.Id == keep) ?? rows.FirstOrDefault();
    }

    private Task ChangeAsync(AdminRequest req, string? question = null) => RunAsync(async () =>
    {
        if (question is not null && SkinDialog.Ask(this, question, MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var res = await _send(req);
        await LoadAsync();
        Show(res.Message ?? "", error: !res.Ok);
    });

    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (Guild is { } g) await ChangeAsync(new("renameGuild") { GuildId = g.Id, Text = NameBox.Text.Trim() });
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Guild is { } g) await ChangeAsync(new("deleteGuild") { GuildId = g.Id }, $"{g.Name} 기사단을 해산할까요?\n\n단원 {g.Members.Count:N0}명이 모두 나가며 되돌릴 수 없습니다. 만들 때 쓴 GP는 돌려주지 않습니다.");
    }

    private async void Leader_Click(object sender, RoutedEventArgs e)
    {
        if (Guild is { } g && Member is { } m) await ChangeAsync(new("setGuildLeader") { GuildId = g.Id, AvatarId = m.AvatarId });
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Guild is { } g && Member is { } m)
            await ChangeAsync(new("removeGuildMember") { GuildId = g.Id, AvatarId = m.AvatarId }, $"{g.Name} 기사단에서 '{m.Name}'을(를) 내보낼까요?" + (g.Members.Count == 1 ? "\n\n마지막 단원이라 기사단도 없어집니다." : ""));
    }
}
