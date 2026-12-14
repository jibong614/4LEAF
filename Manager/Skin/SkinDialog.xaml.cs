using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FourLeafManager.Skin;

/// <summary>묻거나 메시지를 입력받는 창. 모양은 테마를 따른다(4Leaf 테마는 게임의 알림 창).</summary>
public partial class SkinDialog : Window
{
    private MessageBoxResult _result = MessageBoxResult.Cancel;

    private SkinDialog(Window owner, string text, MessageBoxButton buttons, bool input)
    {
        InitializeComponent();
        Owner = owner;
        (Head.Pic, Head.Text) = input ? ("m_info", "메시지 보내기") : ("m_ques", "확인");
        Body.Text = text;
        bool yesNo = buttons == MessageBoxButton.YesNoCancel;
        YesButton.Visibility = NoButton.Visibility = yesNo ? Visibility.Visible : Visibility.Collapsed;
        OkButton.Visibility = yesNo ? Visibility.Collapsed : Visibility.Visible;
        Input.Visibility = input ? Visibility.Visible : Visibility.Collapsed;
        var first = yesNo ? YesButton : OkButton;
        first.IsDefault = !input; // 여러 줄 입력에서는 Enter 가 줄바꿈이다
        SourceInitialized += (_, _) => PixelScaling.Apply(this, VisualTreeHelper.GetDpi(this));
        DpiChanged += (_, e) => PixelScaling.Apply(this, e.NewDpi);
        Loaded += (_, _) => { if (input) Input.Focus(); else first.Focus(); };
    }

    public static MessageBoxResult Ask(Window owner, string text, MessageBoxButton buttons)
    {
        var d = new SkinDialog(owner, text, buttons, input: false);
        d.ShowDialog();
        return d._result;
    }

    /// <summary>입력한 글. 그만두면 null.</summary>
    public static string? AskText(Window owner, string text)
    {
        var d = new SkinDialog(owner, text, MessageBoxButton.OKCancel, input: true);
        d.ShowDialog();
        return d._result == MessageBoxResult.OK ? d.Input.Text.Trim() : null;
    }

    private void Answer(object sender, RoutedEventArgs e)
    {
        if (sender == OkButton && Input.IsVisible && Input.Text.Trim().Length == 0) { Input.Focus(); return; }
        _result = sender == YesButton ? MessageBoxResult.Yes : sender == NoButton ? MessageBoxResult.No
            : sender == OkButton ? MessageBoxResult.OK : MessageBoxResult.Cancel;
        Close();
    }

    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
