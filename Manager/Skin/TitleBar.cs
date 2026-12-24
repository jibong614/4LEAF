using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace FourLeafManager.Skin;

/// <summary>Windows 제목 표시줄을 화면 색에 맞춘다. 색 지정은 Windows 11 부터 되고, 그 전에는 원래 모양으로 남는다.</summary>
internal static class TitleBar
{
    private const int UseDarkMode = 20, CaptionColor = 35, TextColor = 36;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    public static void Match(Window window) => window.SourceInitialized += (_, _) =>
    {
        nint handle = new WindowInteropHelper(window).Handle;
        Set(handle, UseDarkMode, ((App)Application.Current).Theme == Theme.SimpleLight ? 0 : 1);
        if (window.TryFindResource("Side") is SolidColorBrush back) Set(handle, CaptionColor, Rgb(back.Color));
        if (window.TryFindResource("Ink") is SolidColorBrush ink) Set(handle, TextColor, Rgb(ink.Color));
    };

    private static void Set(nint handle, int attribute, int value) => _ = DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
    private static int Rgb(Color c) => c.R | c.G << 8 | c.B << 16;
}
