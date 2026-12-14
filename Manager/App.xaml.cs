using System.Windows;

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

        var window = new MainWindow();
        MainWindow = window;
        SessionEnding += (_, _) => window.AllowClose(); // Windows 종료·로그아웃은 막지 않는다
        ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(window.ShowFromTray), null, Timeout.Infinite, false);
        window.Show();
    }
}
