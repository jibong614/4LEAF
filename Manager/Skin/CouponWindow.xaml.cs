using System.Globalization;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>쿠폰을 만들고, 만든 쿠폰을 보고 지우는 창.</summary>
public partial class CouponWindow : Window
{
    private const string CodeLetters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // 헷갈리는 I, O, 0, 1 은 뺀다
    private readonly Func<AdminRequest, Task<AdminResponse>> _send;
    private bool _busy;

    internal CouponWindow(Window owner, Func<AdminRequest, Task<AdminResponse>> send)
    {
        InitializeComponent();
        TitleBar.Match(this);
        Owner = owner;
        _send = send;
        Loaded += async (_, _) => { CodeBox.Focus(); await RunAsync(async () => { await LoadAsync(); Show("", error: false); }); };
    }

    private static bool Number(string text, out int value)
        => int.TryParse(text.Trim(), NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);

    /// <summary>비워 두면 제한이 없다(null).</summary>
    private static bool Limit(string text, out int? value)
    {
        value = null;
        if (text.Trim().Length == 0) return true;
        if (!Number(text, out int n) || n < 1) return false;
        value = n;
        return true;
    }

    private void UpdateButtons()
    {
        if (DeleteButton is null) return; // 화면을 만드는 중
        AddButton.IsEnabled = !_busy && CodeBox.Text.Trim().Length > 0 && Number(GpBox.Text, out int gp) && Number(FpBox.Text, out int fp) && (gp > 0 || fp > 0)
            && Limit(PeopleBox.Text, out _) && Limit(DaysBox.Text, out _);
        DeleteButton.IsEnabled = !_busy && CouponGrid.SelectedItem is not null;
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e) => UpdateButtons();
    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();
    private void Random_Click(object sender, RoutedEventArgs e) => CodeBox.Text = RandomNumberGenerator.GetString(CodeLetters, 10);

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

    private async Task LoadAsync()
    {
        var res = await _send(new("coupons"));
        var now = DateTimeOffset.Now;
        CouponGrid.ItemsSource = (res.Coupons ?? throw new InvalidOperationException(res.Message)).ConvertAll(c => new CouponRow(c, now));
    }

    private async void Add_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (!Number(GpBox.Text, out int gp) || !Number(FpBox.Text, out int fp) || !Limit(PeopleBox.Text, out int? people) || !Limit(DaysBox.Text, out int? days)) return;
        var res = await _send(new("addCoupon") { Text = CodeBox.Text, Gp = gp, Fp = fp, MaxUses = people, Days = days });
        if (res.Ok)
        {
            CodeBox.Clear();
            await LoadAsync();
        }
        Show(res.Message ?? "", error: !res.Ok);
    });

    private async void Delete_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (CouponGrid.SelectedItem is not CouponRow row) return;
        if (SkinDialog.Ask(this, $"이 쿠폰을 지울까요?\n\n{row.Coupon.Code}\n{row.GiftText} · 받은 사람 {row.UsedText}\n\n이미 받은 GP와 FP는 그대로 둡니다. 누가 받았는지는 지워지므로 같은 번호로 다시 만들면 받았던 사람도 또 받을 수 있습니다.",
            MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var res = await _send(new("deleteCoupon") { Text = row.Coupon.Code });
        await LoadAsync();
        Show(res.Message ?? "", error: !res.Ok);
    });
}
