using System.Windows;
using FourLeafManager.Skin;

namespace FourLeafManager;

public partial class App : Application
{
    private const string InstanceName = @"Local\FourLeafManager";
    private readonly ServerController _server = new();
    private readonly ManagerSettings _prefs = ManagerSettings.Load();
    private Mutex? _single;
    private EventWaitHandle? _show;

    /// <summary>지금 화면에 보이는 색상 모드.</summary>
    internal Theme Theme { get; private set; }

    private ManagerWindow Window => (ManagerWindow)MainWindow;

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

        LoadTheme(_prefs.Theme);
        MainWindow = new SkinWindow(_server, _prefs);
        SessionEnding += (_, _) => Window.AllowClose(); // Windows 종료·로그아웃은 막지 않는다
        ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(() => Window.ShowFromTray()), null, Timeout.Infinite, false);
        MainWindow.Show();
    }

    /// <summary>
    /// 테마를 바꾼다. 모양은 창을 만들 때 정해지므로 같은 자리에 새 창을 열고 보던 내용을 넘긴다.
    /// 게임 그림을 읽지 못하면 아무것도 바꾸지 않고 이유를 돌려준다.
    /// </summary>
    internal void ChangeTheme(Theme theme)
    {
        LoadTheme(theme);
        var old = Window;
        var next = new SkinWindow(_server, _prefs);
        next.TakeOver(old);
        MainWindow = next;
        next.Show();
        old.Retire();
    }

    private void LoadTheme(Theme theme)
    {
        var all = Resources.MergedDictionaries;
        all.Clear();
        all.Add(Dictionary(theme == Theme.SimpleLight ? "SimpleLight" : "SimpleDark"));
        all.Add(Dictionary("SimpleStyles"));
        Theme = theme == Theme.SimpleLight ? Theme.SimpleLight : Theme.SimpleDark;

        static ResourceDictionary Dictionary(string name) => new() { Source = new Uri($"/4LEAF-Manager;component/Skin/{name}.xaml", UriKind.Relative) };
    }
}
