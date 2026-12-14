using System.Windows;
using System.Windows.Media;
using FourLeafServer;

namespace FourLeafManager;

/// <summary>기본 화면. 4Leaf 클라이언트 그림을 읽을 수 없을 때 쓴다.</summary>
public partial class PlainWindow : ManagerWindow
{
    internal PlainWindow(ServerController server) : base(server)
    {
        InitializeComponent();
        Setup();
    }

    private protected override void ShowServerState(ServerState state, AdminSnapshot? snap, string text, string detail, string color)
    {
        StateText.Text = text;
        StateDetail.Text = detail;
        StateDot.Fill = (Brush)new BrushConverter().ConvertFromString(color)!;
    }

    private protected override void ShowOverview(AdminSnapshot? s)
    {
        var sessions = s?.Sessions ?? [];
        Places.ItemsSource = sessions.GroupBy(x => x.Place.Split(" · ")[0]).Select(g => new PlaceRow(g.Key, g.Count())).OrderByDescending(p => p.Count).ToList();
        PlacesEmpty.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        InfoText.Text = s is null ? "서버가 꺼져 있습니다."
            : $"시작: {s.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}\n지금까지 접속: {s.TotalConnections:N0}회\n패킷: 받음 {s.PacketsIn:N0} · 보냄 {s.PacketsOut:N0}\n"
              + $"메모리: {s.MemoryBytes / 1048576.0:N0} MB\nDB: {s.DbPath}";
    }

    private protected override string ExitQuestion
        => "서버도 함께 중지할까요?\n\n예: 서버를 끄고 종료\n아니요: 서버는 켜 둔 채 관리 프로그램만 종료 (다시 켜면 이어서 관리할 수 있습니다)";

    private protected override MessageBoxResult ShowQuestion(string text, MessageBoxButton buttons)
        => MessageBox.Show(this, text, AppTitle, buttons, MessageBoxImage.Question);

    private protected override string? AskMessage(string target)
    {
        var dlg = new MessageDialog(this, target);
        return dlg.ShowDialog() == true ? dlg.Body : null;
    }

    private protected override void ShowBanner(string text, bool error = false)
    {
        BannerText.Text = text;
        BannerText.Foreground = (Brush)FindResource(error ? "Danger" : "GreenDark");
        Banner.Background = error ? new SolidColorBrush(Color.FromRgb(0xFD, 0xEC, 0xEA)) : (Brush)FindResource("GreenSoft");
        Banner.Visibility = Visibility.Visible;
    }

    private protected override void HideBanner() => Banner.Visibility = Visibility.Collapsed;
}
