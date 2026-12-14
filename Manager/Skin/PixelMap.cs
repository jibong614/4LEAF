using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FourLeafManager.Skin;

/// <summary>32비트 그림 조각. 4Leaf 원본 그림을 자르고 바탕색을 빼고 이어 붙이는 데 쓴다.</summary>
internal sealed class PixelMap(int w, int h)
{
    public readonly int W = w, H = h;
    private readonly uint[] _p = new uint[w * h]; // AARRGGBB

    public uint this[int x, int y] { get => _p[y * W + x]; set => _p[y * W + x] = value; }

    public static int R(uint c) => (int)(c >> 16 & 255);
    public static int G(uint c) => (int)(c >> 8 & 255);
    public static int B(uint c) => (int)(c & 255);

    /// <summary>GIF 첫 장면을 읽는다. 투명 표시는 무시하고 원래 색을 그대로 둔다(바탕색은 <see cref="Key"/> 로 뺀다).</summary>
    public static PixelMap FromGif(byte[] gif)
    {
        var frame = new GifBitmapDecoder(new MemoryStream(gif), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        if (frame.Format != PixelFormats.Indexed8 || frame.Palette is not { } pal) throw new InvalidDataException("색표 GIF 가 아닙니다.");
        var colors = new uint[256];
        bool globalTable = (gif[10] & 0x80) != 0;
        for (int i = 0; i < pal.Colors.Count; i++)
        {
            var c = pal.Colors[i];
            // 투명으로 표시된 색은 디코더가 색을 지울 수 있어 파일의 색표에서 다시 읽는다
            colors[i] = c.A == 0 && globalTable ? Rgb(gif[13 + i * 3], gif[14 + i * 3], gif[15 + i * 3]) : Rgb(c.R, c.G, c.B);
        }
        var m = new PixelMap(frame.PixelWidth, frame.PixelHeight);
        var idx = new byte[m.W * m.H];
        frame.CopyPixels(idx, m.W, 0);
        for (int i = 0; i < idx.Length; i++) m._p[i] = colors[idx[i]];
        return m;
    }

    private static uint Rgb(int r, int g, int b) => 0xFF000000 | (uint)(r << 16 | g << 8 | b);

    public PixelMap Crop(int x0, int y0, int x1, int y1)
    {
        if (x0 < 0 || y0 < 0 || x1 > W || y1 > H) throw new InvalidDataException($"그림 크기가 다릅니다({W}x{H}).");
        var o = new PixelMap(x1 - x0, y1 - y0);
        for (int y = y0; y < y1; y++) Array.Copy(_p, y * W + x0, o._p, (y - y0) * o.W, o.W);
        return o;
    }

    /// <summary>조건에 맞는 색을 투명하게 한다.</summary>
    public PixelMap Key(Func<uint, bool> isBack)
    {
        var o = new PixelMap(W, H);
        for (int i = 0; i < _p.Length; i++) o._p[i] = isBack(_p[i]) ? 0 : _p[i];
        return o;
    }

    public void Paste(PixelMap s, int x0, int y0)
    {
        for (int y = 0; y < s.H; y++) Array.Copy(s._p, y * s.W, _p, (y0 + y) * W + x0, s.W);
    }

    public static PixelMap Row(params PixelMap[] parts)
    {
        var o = new PixelMap(parts.Sum(p => p.W), parts.Max(p => p.H));
        int x = 0;
        foreach (var p in parts) { o.Paste(p, x, 0); x += p.W; }
        return o;
    }

    /// <summary>원본에서 틀 조각을 나누는 투명한 행·열을 없애 붙인다.</summary>
    public PixelMap Joined()
    {
        var xs = Enumerable.Range(0, W).Where(x => Enumerable.Range(0, H).Any(y => this[x, y] >> 24 != 0)).ToArray();
        var ys = Enumerable.Range(0, H).Where(y => Enumerable.Range(0, W).Any(x => this[x, y] >> 24 != 0)).ToArray();
        var o = new PixelMap(xs.Length, ys.Length);
        for (int j = 0; j < ys.Length; j++) for (int i = 0; i < xs.Length; i++) o[i, j] = this[xs[i], ys[j]];
        return o;
    }

    /// <summary>바탕색(왼쪽 위 점)만 있는 가장자리를 잘라 낸다.</summary>
    public PixelMap Tight(int pad = 1, int tolerance = 10)
    {
        uint back = this[0, 0];
        int x0 = W, y0 = H, x1 = -1, y1 = -1;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                uint c = this[x, y];
                if (Math.Max(Math.Abs(R(c) - R(back)), Math.Max(Math.Abs(G(c) - G(back)), Math.Abs(B(c) - B(back)))) <= tolerance) continue;
                x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
            }
        if (x1 < 0) throw new InvalidDataException("빈 그림입니다.");
        return Crop(Math.Max(0, x0 - pad), Math.Max(0, y0 - pad), Math.Min(W, x1 + 1 + pad), Math.Min(H, y1 + 1 + pad));
    }

    /// <summary>둥근 모서리 바깥에 남은 바탕색을 네 귀퉁이에서부터 투명하게 한다.</summary>
    public PixelMap ClearCorners(int tolerance)
    {
        var o = Crop(0, 0, W, H);
        foreach (var (sx, sy) in new[] { (0, 0), (W - 1, 0), (0, H - 1), (W - 1, H - 1) })
        {
            if (o[sx, sy] == 0) continue;
            uint seed = this[sx, sy];
            var todo = new Stack<(int X, int Y)>([(sx, sy)]);
            while (todo.TryPop(out var p))
            {
                if (p.X < 0 || p.Y < 0 || p.X >= W || p.Y >= H || o[p.X, p.Y] == 0) continue;
                uint c = o[p.X, p.Y];
                if (Math.Abs(R(c) - R(seed)) + Math.Abs(G(c) - G(seed)) + Math.Abs(B(c) - B(seed)) > tolerance) continue;
                o[p.X, p.Y] = 0;
                todo.Push((p.X + 1, p.Y)); todo.Push((p.X - 1, p.Y)); todo.Push((p.X, p.Y + 1)); todo.Push((p.X, p.Y - 1));
            }
        }
        return o;
    }

    /// <summary>가로와 세로를 바꾼다(세로 스크롤 막대 그림으로 가로 막대를 만든다).</summary>
    public PixelMap Transposed()
    {
        var o = new PixelMap(H, W);
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) o[y, x] = this[x, y];
        return o;
    }

    public BitmapSource ToBitmap()
    {
        var b = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, _p, W * 4);
        b.Freeze();
        return b;
    }
}
