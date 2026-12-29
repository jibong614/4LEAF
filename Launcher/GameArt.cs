using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace FourLeafLauncher
{
    /// <summary>
    /// 사용자의 게임 폴더에 있는 MainFrame.pak 에서 읽은 로고와 파란 무늬. 설치 프로그램도 이 파일을 함께 쓴다.
    /// 게임 그림은 저장소와 배포 파일에 넣지 않으므로 창을 열 때마다 읽고, 읽지 못하면 색과 글자로 대신한다.
    /// </summary>
    internal sealed class GameArt
    {
        /// <summary>바탕이 투명한 로고(161×51), 제목 막대 무늬(512×54), 넓은 무늬(318×119).</summary>
        public Bitmap Logo, Band, Panel;

        /// <summary>그림이 하나라도 없거나 판이 다르면 null.</summary>
        public static GameArt Load(string gameDir)
        {
            try
            {
                byte[] pak = File.ReadAllBytes(Path.Combine(gameDir, "MainFrame.pak"));
                return new GameArt { Logo = Logotype(pak), Band = Cut(pak, "Title.gif", 165, 0, 512, 54), Panel = Cut(pak, "Pannel.gif", 2, 3, 318, 119) };
            }
            catch (Exception ex)
            {
                // 그림이 없다고 패치나 게임을 막으면 안 된다. 잘못된 그림에 GDI+ 는 ArgumentException, OutOfMemoryException 도 낸다
                if (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is OutOfMemoryException || ex is OverflowException
                    || ex is System.Runtime.InteropServices.ExternalException) return null;
                throw;
            }
        }

        /// <summary>목차: 0xFF 로 뒤집은 [u32 개수] + 개수 × [이름 20][u32 시작][u32 끝]. 자료는 목차 바로 뒤부터다.</summary>
        private static Bitmap Cut(byte[] pak, string name, int x, int y, int w, int h)
        {
            uint count = pak.Length < 4 ? 0 : ~BitConverter.ToUInt32(pak, 0);
            if (count > (pak.Length - 4) / 28) throw new InvalidDataException("MainFrame.pak 의 목차가 올바르지 않다");
            int data = 4 + (int)count * 28;
            for (int i = 0; i < count; i++)
            {
                var entry = new byte[28];
                for (int k = 0; k < 28; k++) entry[k] = (byte)~pak[4 + i * 28 + k];
                if (!Encoding.ASCII.GetString(entry, 0, 20).Split('\0')[0].Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                long start = data + (long)BitConverter.ToUInt32(entry, 20), end = Math.Min(pak.Length, data + (long)BitConverter.ToUInt32(entry, 24));
                if (end <= start) break;
                using (var stream = new MemoryStream(pak, (int)start, (int)(end - start)))
                using (var whole = new Bitmap(stream))
                {
                    if (x + w > whole.Width || y + h > whole.Height) break;
                    var part = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(part)) g.DrawImage(whole, new Rectangle(0, 0, w, h), x, y, w, h, GraphicsUnit.Pixel);
                    return part;
                }
            }
            throw new InvalidDataException("MainFrame.pak 에 쓸 수 있는 " + name + " 이 없다");
        }

        private static Bitmap Logotype(byte[] pak)
        {
            var logo = Cut(pak, "SnapLogo.gif", 0, 0, 161, 51);
            for (int y = 0; y < logo.Height; y++)
                for (int x = 0; x < logo.Width; x++)
                {
                    var c = logo.GetPixel(x, y);
                    bool green = c.G > 235 && c.R < 30 && c.B < 30;
                    if (green || (y >= 41 && x >= 64)) logo.SetPixel(x, y, Color.Transparent); // 글자 아래의 흰 칸은 게임이 날짜를 쓰는 자리다
                }
            return logo;
        }
    }
}
