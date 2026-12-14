using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FourLeafManager.Skin;

/// <summary>
/// 그림을 아홉 조각으로 나눠 귀퉁이는 그대로, 변과 가운데만 늘려 그리는 틀. 내용은 Slice + Padding 만큼 안쪽에 놓인다.
/// 그림(Source)이 없는 테마에서는 같은 크기의 네모(Fill, Stroke)를 그린다.
/// </summary>
public sealed class Frame9 : Decorator
{
    private static readonly Dictionary<(ImageSource, Thickness), ImageSource?[]> Cache = [];

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(BitmapSource), typeof(Frame9),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SliceProperty = DependencyProperty.Register(nameof(Slice), typeof(Thickness), typeof(Frame9),
        new FrameworkPropertyMetadata(default(Thickness), FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PaddingProperty = DependencyProperty.Register(nameof(Padding), typeof(Thickness), typeof(Frame9),
        new FrameworkPropertyMetadata(default(Thickness), FrameworkPropertyMetadataOptions.AffectsMeasure));

    public BitmapSource? Source { get => (BitmapSource?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public Thickness Slice { get => (Thickness)GetValue(SliceProperty); set => SetValue(SliceProperty, value); }
    public Thickness Padding { get => (Thickness)GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(Frame9),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(Frame9),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush? Stroke { get => (Brush?)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }

    private Thickness Inset => new(Slice.Left + Padding.Left, Slice.Top + Padding.Top, Slice.Right + Padding.Right, Slice.Bottom + Padding.Bottom);

    protected override Size MeasureOverride(Size available)
    {
        var i = Inset;
        double w = Math.Max(0, i.Left + i.Right), h = Math.Max(0, i.Top + i.Bottom);
        if (Child is null) return new(w, h);
        Child.Measure(new(Math.Max(0, available.Width - w), Math.Max(0, available.Height - h)));
        return new(Child.DesiredSize.Width + w, Child.DesiredSize.Height + h);
    }

    protected override Size ArrangeOverride(Size size)
    {
        var i = Inset;
        Child?.Arrange(new(i.Left, i.Top, Math.Max(0, size.Width - i.Left - i.Right), Math.Max(0, size.Height - i.Top - i.Bottom)));
        return size;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Source is not { } src) { DrawBox(dc); return; }
        var s = Slice;
        double[] sx = [0, s.Left, src.PixelWidth - s.Right, src.PixelWidth], sy = [0, s.Top, src.PixelHeight - s.Bottom, src.PixelHeight];
        double[] dx = [0, s.Left, Math.Max(s.Left, ActualWidth - s.Right), ActualWidth], dy = [0, s.Top, Math.Max(s.Top, ActualHeight - s.Bottom), ActualHeight];
        if (!Cache.TryGetValue((src, s), out var parts))
        {
            parts = new ImageSource?[9];
            for (int j = 0; j < 3; j++)
                for (int i = 0; i < 3; i++)
                {
                    var r = new Int32Rect((int)sx[i], (int)sy[j], (int)(sx[i + 1] - sx[i]), (int)(sy[j + 1] - sy[j]));
                    if (r.Width <= 0 || r.Height <= 0) continue;
                    // 조각을 따로 복사해 둔다: 늘릴 때 옆 조각의 색이 번지지 않는다
                    var piece = new WriteableBitmap(new CroppedBitmap(src, r));
                    piece.Freeze();
                    parts[j * 3 + i] = piece;
                }
            Cache[(src, s)] = parts;
        }
        for (int j = 0; j < 3; j++)
            for (int i = 0; i < 3; i++)
                if (parts[j * 3 + i] is { } p && dx[i + 1] > dx[i] && dy[j + 1] > dy[j])
                    dc.DrawImage(p, new(dx[i], dy[j], dx[i + 1] - dx[i], dy[j + 1] - dy[j]));
    }

    private void DrawBox(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (Fill is not null) dc.DrawRectangle(Fill, null, new(0, 0, w, h));
        if (Stroke is null || w < 2 || h < 2) return;
        // 화면 배율이 얼마든 또렷하게 화면 점 하나 굵기로 그린다
        var dpi = VisualTreeHelper.GetDpi(this);
        double x = 1 / dpi.DpiScaleX, y = 1 / dpi.DpiScaleY;
        foreach (var r in new Rect[] { new(0, 0, w, y), new(0, h - y, w, y), new(0, y, x, h - 2 * y), new(w - x, y, x, h - 2 * y) }) dc.DrawRectangle(Stroke, null, r);
    }
}

/// <summary>
/// 테마에 이름이 Pic 인 그림이 있으면 그 그림을, 없으면 아이콘 글꼴의 글자(Glyph)나 글(Text)을 보여 준다.
/// 4Leaf 테마의 이름표는 글자까지 그림이라서 두 테마가 같은 자리에 같은 내용을 보이려면 둘 다 적어 둔다.
/// </summary>
public sealed class Art : Decorator
{
    private static DependencyProperty Make(string name) => DependencyProperty.Register(name, typeof(string), typeof(Art), new PropertyMetadata("", (d, _) => ((Art)d).Build()));

    public static readonly DependencyProperty PicProperty = Make(nameof(Pic));
    public static readonly DependencyProperty TextProperty = Make(nameof(Text));
    public static readonly DependencyProperty GlyphProperty = Make(nameof(Glyph));

    public string Pic { get => (string)GetValue(PicProperty); set => SetValue(PicProperty, value); }
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

    private void Build()
    {
        FrameworkElement child = Application.Current.TryFindResource(Pic) is ImageSource image ? new Image { Source = image, Stretch = Stretch.None }
            : Glyph.Length > 0 ? new TextBlock { Text = Glyph, Style = Application.Current.TryFindResource("Glyph") as Style }
            : new TextBlock { Text = Text };
        child.HorizontalAlignment = Glyph.Length > 0 ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        child.VerticalAlignment = VerticalAlignment.Center;
        if (Text.Length > 0) AutomationProperties.SetName(child, Text);
        Child = child;
    }

    public override string ToString() => Text; // 표 머리글로 쓰일 때 화면 낭독기가 읽는 이름
}

/// <summary>그림 단추와 메뉴가 쓰는 상태별 그림. Glyph 는 그림이 없는 테마에서 대신 쓰는 아이콘 글자.</summary>
public static class Img
{
    private static DependencyProperty Make(string name) => DependencyProperty.RegisterAttached(name, typeof(ImageSource), typeof(Img), new PropertyMetadata(null));

    public static readonly DependencyProperty GlyphProperty = DependencyProperty.RegisterAttached("Glyph", typeof(string), typeof(Img), new PropertyMetadata(""));
    public static string GetGlyph(DependencyObject o) => (string)o.GetValue(GlyphProperty);
    public static void SetGlyph(DependencyObject o, string v) => o.SetValue(GlyphProperty, v);

    public static readonly DependencyProperty NormalProperty = Make("Normal");
    public static readonly DependencyProperty HoverProperty = Make("Hover");
    public static readonly DependencyProperty DownProperty = Make("Down");
    public static readonly DependencyProperty OffProperty = Make("Off");

    public static ImageSource? GetNormal(DependencyObject o) => (ImageSource?)o.GetValue(NormalProperty);
    public static void SetNormal(DependencyObject o, ImageSource? v) => o.SetValue(NormalProperty, v);
    public static ImageSource? GetHover(DependencyObject o) => (ImageSource?)o.GetValue(HoverProperty);
    public static void SetHover(DependencyObject o, ImageSource? v) => o.SetValue(HoverProperty, v);
    public static ImageSource? GetDown(DependencyObject o) => (ImageSource?)o.GetValue(DownProperty);
    public static void SetDown(DependencyObject o, ImageSource? v) => o.SetValue(DownProperty, v);
    public static ImageSource? GetOff(DependencyObject o) => (ImageSource?)o.GetValue(OffProperty);
    public static void SetOff(DependencyObject o, ImageSource? v) => o.SetValue(OffProperty, v);
}

/// <summary>숫자를 게임의 보라색 숫자 그림으로 그린다. 숫자가 아닌 글자(쉼표, -)는 건너뛴다.</summary>
public sealed class Digits : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(Digits),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    private IEnumerable<BitmapSource> Images => (Text ?? "").Where(char.IsAsciiDigit).Select(c => (BitmapSource)FindResource("n" + c));

    protected override Size MeasureOverride(Size available)
    {
        var all = Images.ToList();
        return all.Count == 0 ? default : new(all.Sum(i => i.PixelWidth + 1) - 1, all.Max(i => i.PixelHeight));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double x = 0;
        foreach (var i in Images) { dc.DrawImage(i, new(x, 0, i.PixelWidth, i.PixelHeight)); x += i.PixelWidth + 1; }
    }
}

/// <summary>서버가 보낸 위치의 마을 번호를 마을 이름으로 바꿔 보여 준다.</summary>
public sealed class PlaceConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c) => Towns.Rename(value as string ?? "");
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>아바타의 캐릭터 번호를 캐릭터 선택 화면의 그림으로 바꾼다.</summary>
public sealed class CharacterConverter : IValueConverter
{
    public object? Convert(object? value, Type t, object? p, CultureInfo c) => value is int id ? Application.Current.TryFindResource($"char_{id:x2}") : null;
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>그림 위에 놓는 검은 테두리의 흰 글자(월드맵 인원 표시와 같은 모양). 가운데 정렬.</summary>
public sealed class MapLabel : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(MapLabel),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    private FormattedText Make(Brush brush)
        => new(Text ?? "", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new((FontFamily)GetValue(TextBlock.FontFamilyProperty), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            (double)GetValue(TextBlock.FontSizeProperty), brush, null, TextFormattingMode.Display, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override Size MeasureOverride(Size available) { var t = Make(Brushes.White); return new(Math.Ceiling(t.Width) + 2, Math.Ceiling(t.Height) + 2); }

    protected override void OnRender(DrawingContext dc)
    {
        var edge = Make(Brushes.Black);
        double x = Math.Round((ActualWidth - edge.Width) / 2);
        foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) }) dc.DrawText(edge, new(x + dx, 1 + dy));
        dc.DrawText(Make(Brushes.White), new(x, 1));
    }
}
