using System;
using System.Drawing;
using System.Windows.Forms;

namespace FourLeafLauncher
{
    /// <summary>런처 창의 색과 글꼴. 색은 게임의 제목 막대, 단추, 로고에서 가져왔고 설치 프로그램(Installer/App.xaml)과 같다. 모서리는 모두 직각으로 둔다.</summary>
    internal static class Look
    {
        public static readonly Color Navy = Color.FromArgb(0x33, 0x41, 0x8F), Edge = Color.FromArgb(0x39, 0x4B, 0x9A), Blue = Color.FromArgb(0x4F, 0x64, 0xBE), Band = Color.FromArgb(0x67, 0x84, 0xD3);
        public static readonly Color Sky = Color.FromArgb(0x94, 0xBE, 0xFC), Pale = Color.FromArgb(0xDA, 0xE5, 0xFF), Pink = Color.FromArgb(0xE8, 0x48, 0x97);
        public static readonly Color Ink = Color.FromArgb(0x26, 0x2B, 0x40), Muted = Color.FromArgb(0x56, 0x5D, 0x78), Danger = Color.FromArgb(0xC2, 0x28, 0x6F);

        /// <summary>화면 배율. 100% 면 1 이다.</summary>
        public static float Scale = ScreenScale();

        public static int Px(float value) { return (int)Math.Round(value * Scale); }
        public static Font Font(float size, bool bold = false) { return new Font("맑은 고딕", size * Scale, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel); }

        private static float ScreenScale()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96F;
        }

        public static Button Button(string text, bool primary)
        {
            var b = new Button
            {
                Text = text, Font = Font(13, primary), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(Px(88), Px(34)), Padding = new Padding(Px(10), 0, Px(10), 0), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
                BackColor = primary ? Blue : Color.White, ForeColor = primary ? Color.White : Navy
            };
            b.FlatAppearance.BorderColor = primary ? Blue : Color.FromArgb(0x7D, 0x92, 0xE7);
            b.FlatAppearance.MouseOverBackColor = primary ? Edge : Pale;
            b.FlatAppearance.MouseDownBackColor = primary ? Navy : Sky;
            return b;
        }
    }
}
