using System.Windows;
using FourLeafManager.Skin;

namespace FourLeafManager;

public partial class App : Application
{
    private const string InstanceName = @"Local\FourLeafManager";
    private Mutex? _single;
    private EventWaitHandle? _show;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 하나만 실행한다. 두 번째로 켜면 이미 떠 있는 창을 앞으로 부르고 끝낸다
        _single = new Mutex(true, InstanceName, out bool first);
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Show");
        if (!first) { _show.Set(); Shutdown(); return; }

        DispatcherUnhandledException += (_, ex) =>
        {
            MessageBox.Show("예상하지 못한 오류가 났습니다. 프로그램은 계속 실행됩니다.\n\n" + ex.Exception.Message, "4LEAF 서버 관리", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };

        var window = OpenWindow();
        MainWindow = window;
        SessionEnding += (_, _) => window.AllowClose(); // Windows 종료·로그아웃은 막지 않는다
        ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(window.ShowFromTray), null, Timeout.Infinite, false);
        window.Show();
    }

    /// <summary>게임 폴더에서 4Leaf 그림을 읽을 수 있으면 4Leaf 화면을, 아니면 기본 화면을 연다.</summary>
    private ManagerWindow OpenWindow()
    {
        var server = new ServerController();
        string? error = null;
        foreach (string dir in new[] { server.Settings.ClientDir, server.RootDir }.OfType<string>().Distinct())
        {
            if (SkinAssets.TryLoad(dir, out error) is not { } images) continue;
            foreach (var (name, image) in images) Resources[name] = image;
            return new SkinWindow(server);
        }
        var plain = new PlainWindow(server);
        server.Note("게임 폴더에서 4Leaf 그림을 읽지 못해 기본 화면으로 열었습니다. [설정] 의 클라이언트 폴더를 맞추고 다시 켜면 4Leaf 화면으로 열립니다. (" + error + ")");
        return plain;
    }
}
