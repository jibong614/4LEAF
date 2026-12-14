using System.Windows;

namespace FourLeafManager;

/// <summary>한 사람이나 한 방에 보낼 메시지를 입력받는다.</summary>
public partial class MessageDialog : Window
{
    public MessageDialog(Window owner, string target)
    {
        InitializeComponent();
        Owner = owner;
        TargetText.Text = "받는 곳: " + target;
        Loaded += (_, _) => BodyBox.Focus();
    }

    public string Body => BodyBox.Text.Trim();

    private void Send_Click(object sender, RoutedEventArgs e)
    {
        if (Body.Length == 0) { BodyBox.Focus(); return; }
        DialogResult = true;
    }
}
