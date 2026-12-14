using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Windows.Media.Imaging;

namespace FourLeafManager.Skin;

/// <summary>
/// 4Leaf 클라이언트의 .pak 에서 화면 그림을 읽어 관리 프로그램의 부품으로 자른다.
/// 게임 그림은 저장소에 넣지 않으므로 켤 때마다 사용자의 게임 폴더에서 읽는다.
/// 부품 이름은 SkinStyles.xaml·SkinWindow.xaml 에서 {StaticResource 이름} 으로 쓴다.
/// </summary>
internal static class SkinAssets
{
    /// <summary>폴더에서 부품을 모두 만든다. 파일이 없거나 판이 달라 하나라도 만들지 못하면 null.</summary>
    public static Dictionary<string, BitmapSource>? TryLoad(string clientDir, out string? error)
    {
        try { error = null; return new Cutter(clientDir).Cut().ToDictionary(p => p.Key, p => p.Value.ToBitmap()); }
        catch (Exception ex) { error = ex.Message; return null; }
    }

    private sealed class Cutter(string dir)
    {
        private readonly Dictionary<string, Dictionary<string, byte[]>> _paks = [];
        private readonly Dictionary<(string, string), PixelMap> _images = [];
        private readonly Dictionary<string, PixelMap> _out = [];

        private static bool Green(uint c) => PixelMap.G(c) > 235 && PixelMap.R(c) < 30 && PixelMap.B(c) < 30;
        private static bool Yellow(uint c) => PixelMap.R(c) > 240 && PixelMap.G(c) > 240 && PixelMap.B(c) < 30;

        /// <summary>.pak 목차: 0xFF 로 뒤집은 [u32 개수] + 개수 × [이름 20][u32 시작][u32 끝]. 자료는 목차 바로 뒤부터이고 뒤집혀 있지 않다.</summary>
        private Dictionary<string, byte[]> Pak(string name)
        {
            if (_paks.TryGetValue(name, out var files)) return files;
            byte[] d = File.ReadAllBytes(Path.Combine(dir, name + ".pak"));
            uint count = ~BinaryPrimitives.ReadUInt32LittleEndian(d);
            int data = checked(4 + (int)count * 28);
            files = new(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < count; i++)
            {
                var e = d.AsSpan(4 + i * 28, 28).ToArray();
                for (int k = 0; k < e.Length; k++) e[k] ^= 0xFF;
                string n = Encoding.Latin1.GetString(e, 0, 20).Split('\0')[0];
                int start = BinaryPrimitives.ReadInt32LittleEndian(e.AsSpan(20)), end = BinaryPrimitives.ReadInt32LittleEndian(e.AsSpan(24));
                files[n] = d[(data + start)..Math.Min(d.Length, data + end)];
            }
            return _paks[name] = files;
        }

        private PixelMap Raw(string pak, string name)
        {
            if (_images.TryGetValue((pak, name), out var m)) return m;
            if (!Pak(pak).TryGetValue(name + ".gif", out var gif)) throw new FileNotFoundException($"{pak}.pak 에 {name}.gif 가 없습니다.");
            return _images[(pak, name)] = PixelMap.FromGif(gif);
        }

        private PixelMap Cell(string pak, string name, int x, int y, int w, int h) => Raw(pak, name).Crop(x, y, x + w, y + h);
        private PixelMap KeyedCell(string pak, string name, int x, int y, int w, int h) => Cell(pak, name, x, y, w, h).Key(Green);

        /// <summary>가로로 늘어선 상태별 그림(보통·올림·누름·못 씀)을 이름_0.._3 으로 자른다.</summary>
        private void States(string key, string pak, string name, int y, int w, int h, bool keyed = false, int x = 0)
        {
            for (int s = 0; s < 4; s++)
            {
                var c = Cell(pak, name, x + s * w, y, w, h);
                _out[$"{key}_{s}"] = keyed ? c.Key(Green) : c;
            }
        }

        public Dictionary<string, PixelMap> Cut()
        {
            Window();
            Frames();
            Controls();
            Lettering();
            Pictures();
            return _out;
        }

        private void Window()
        {
            _out["window"] = Raw("MainFrame", "Border").Key(Green);
            // 제목 막대: 왼쪽은 로고, 오른쪽은 반복할 수 있는 무늬(165 ~ 677열)
            _out["logo"] = Cell("MainFrame", "Title", 0, 0, 165, 54);
            _out["header"] = Cell("MainFrame", "Title", 165, 0, 512, 54);
            _out["band"] = Cell("MainFrame", "Agent", 0, 54, 400, 18);
            _out["wall"] = Raw("MainFrame", "wallpaper");
            string[] icons = ["world", "bag", "memo", "face", "satchel", "gear"];
            for (int i = 0; i < icons.Length; i++) States("tb_" + icons[i], "MainFrame", "ToolBarBtn", i * 30, 30, 30);
            States("tb_key", "ChatRoom", "RingBtn", 52, 26, 24, keyed: true);
            string[] buttons = ["min", "max", "rest", "close"];
            for (int i = 0; i < buttons.Length; i++) States("wb_" + buttons[i], "MainFrame", "BorderBtn", i * 15, 17, 15);
        }

        private void Frames()
        {
            _out["panel"] = KeyedCell("ChatRoom", "UserList", 0, 0, 20, 20).Joined();
            _out["inner"] = KeyedCell("ChatRoom", "UserList", 0, 21, 17, 17).Joined();
            _out["white"] = Raw("Registry", "LoginDialog").Key(Green);

            // 알림 창: 파란 윗부분(10줄) + 글자 띠가 걸치는 17줄 + 흰 아랫부분
            var msg = Raw("MainFrame", "MsgDlg").Key(Green);
            var dialog = new PixelMap(36, 53);
            dialog.Paste(msg.Crop(0, 0, 36, 10), 0, 0);
            for (int y = 0; y < 17; y++) dialog.Paste(msg.Crop(0, 12, 36, 13), 0, 10 + y);
            dialog.Paste(Raw("MainFrame", "MsgDlgTitle"), 2, 10);
            dialog.Paste(msg.Crop(0, 10, 36, 36), 0, 27);
            _out["dialog"] = dialog;

            var row = Cell("Serch", "SerchDialog", 0, 26, 296, 29).ClearCorners(30);
            _out["row"] = PixelMap.Row(row.Crop(0, 0, 6, 29), row.Crop(6, 0, 7, 29), row.Crop(290, 0, 296, 29));

            // 공지 틀. 날개는 검은 바탕 위에 그려져 있어 밝기만큼 투명하게 되돌린다
            var notice = Raw("WorldMap", "Notice").Key(Green);
            for (int y = 0; y < 19; y++)
                for (int x = 42; x < 143; x++)
                {
                    uint c = notice[x, y];
                    int v = Math.Max(PixelMap.R(c), Math.Max(PixelMap.G(c), PixelMap.B(c)));
                    notice[x, y] = v == 0 ? 0 : (uint)v << 24 | (uint)(PixelMap.R(c) * 255 / v) << 16 | (uint)(PixelMap.G(c) * 255 / v) << 8 | (uint)(PixelMap.B(c) * 255 / v);
                }
            notice = notice.Joined();
            _out["notice"] = NoticeFrame(notice, 244, 150);
            _out["notice_l"] = NoticeFrame(notice, 398, 300);
        }

        private static PixelMap NoticeFrame(PixelMap n, int w, int h)
        {
            const int Side = 30, Top = 42;
            var wide = new PixelMap(w, n.H);
            wide.Paste(n.Crop(0, 0, Side, n.H), 0, 0);
            wide.Paste(n.Crop(n.W - Side, 0, n.W, n.H), w - Side, 0);
            var mid = n.Crop(Side, 0, n.W - Side, n.H);
            int x0 = (w - mid.W) / 2;
            for (int x = Side; x < x0; x++) wide.Paste(n.Crop(Side - 2, 0, Side - 1, n.H), x, 0);
            for (int x = x0 + mid.W; x < w - Side; x++) wide.Paste(n.Crop(n.W - Side + 1, 0, n.W - Side + 2, n.H), x, 0);
            wide.Paste(mid, x0, 0);

            var o = new PixelMap(w, h);
            int bottom = n.H - Top;
            o.Paste(wide.Crop(0, 0, w, Top), 0, 0);
            for (int y = Top; y < h - bottom; y++) o.Paste(wide.Crop(0, Top - 1, w, Top), 0, y);
            o.Paste(wide.Crop(0, Top, w, n.H), 0, h - bottom);
            return o;
        }

        private void Controls()
        {
            // 빈 단추: 로그인 창 단추에서 글자가 있는 열을 뺀다
            for (int s = 0; s < 4; s++)
            {
                var c = Cell("Registry", "LoginDialogBtn", s * 45, 0, 45, 21);
                _out["btn_" + s] = PixelMap.Row(c.Crop(0, 0, 10, 21), c.Crop(10, 0, 11, 21), c.Crop(35, 0, 45, 21)).ClearCorners(34);
            }
            string[] answers = ["ok", "cancel", "yes", "no"];
            for (int i = 0; i < answers.Length; i++) States("b_" + answers[i], "MainFrame", "MsgDlgBtn", i * 24, 62, 24);
            States("b_memo", "Serch", "SerchDialog", 120, 59, 24);
            States("b_exit", "ChatRoom", "ExitBtn", 25, 66, 25, keyed: true);
            States("start", "Dice/Gif", "D1BtnStart", 0, 190, 36);
            _out["notch"] = KeyedCell("ChatRoom", "ExitBtn", 0, 0, 107, 25);
            _out["bullet"] = Cell("Registry", "infoedit", 9, 13, 12, 12);
            _out["chk0"] = Cell("Registry", "checkbutton2", 0, 0, 20, 18);
            _out["chk1"] = Cell("Registry", "checkbutton2", 20, 0, 20, 18);
            _out["combo"] = KeyedCell("ChatRoom", "Combo", 0, 20, 17, 15);
            _out["sb_thumb"] = KeyedCell("ChatRoom", "ScrollBar", 0, 19, 12, 19);
            _out["sb_track"] = KeyedCell("ChatRoom", "ScrollBar", 17, 19, 5, 17);
            _out["sb_arrow"] = KeyedCell("ChatRoom", "ScrollBar", 27, 21, 11, 18);
            foreach (var n in new[] { "sb_thumb", "sb_track", "sb_arrow" }) _out[n + "_h"] = _out[n].Transposed();
            string[] air = ["on", "ready", "", "closed"];
            for (int i = 0; i < air.Length; i++) if (air[i] != "") _out[air[i]] = Cell("SeminarHall", "Btn2", i * 108 + 2, 1, 104, 33);
        }

        private void Lettering()
        {
            void L(string key, string pak, string name, int x0, int y0, int x1, int y1) => _out[key] = Raw(pak, name).Crop(x0, y0, x1, y1).Tight();
            L("l_users", "ChatRoom", "UserList", 24, 0, 82, 16);      // 참여자목록
            L("l_id", "Office", "userinfoedit", 22, 8, 68, 28);       // 아이디
            L("l_name", "Registry", "AvatarDialog3", 17, 11, 50, 27); // 이름
            L("l_gp", "Registry", "AvatarDialog3", 132, 93, 162, 108);
            L("l_fp", "Registry", "AvatarDialog3", 22, 93, 51, 108);
            L("l_lev", "Registry", "AvatarDialog3", 18, 65, 52, 83);
            L("l_place", "Serch", "SerchDialog", 6, 84, 64, 103);     // 현재위치
            L("l_time", "Office", "modifyedit", 24, 383, 88, 403);    // 사용시간
            L("l_count", "Office", "modifyedit", 24, 436, 82, 456);   // 접속횟수
            L("l_title", "ChatMap", "IInfo", 8, 5, 42, 27);           // 제목
            L("l_host", "ChatMap", "IInfo", 8, 29, 42, 51);           // 방장
            L("l_num", "ChatMap", "IInfo", 206, 29, 240, 51);         // 인원
            L("l_member", "ChatMap", "IMember", 8, 48, 60, 74);       // 참여자
            L("l_pw", "ChatMap", "CEdit", 174, 30, 228, 52);          // 패스워드
            L("l_addr", "Registry", "infoedit", 24, 185, 58, 206);    // 주소
            _out["d_set"] = Raw("Setup", "Dialog2");                  // 설정
            _out["d_ava"] = Raw("Office", "avatarinfodeco");          // 아바타정보
            _out["d_search"] = Raw("ChatMap", "SDeco");               // Room Searching
            _out["d_master"] = KeyedCell("ChatRoom", "OwnerDialog", 0, 0, 121, 20);
            string[] heads = ["info", "warn", "ques", "err"];
            for (int i = 0; i < heads.Length; i++) _out["m_" + heads[i]] = Cell("MainFrame", "MsgDlgIcon", 0, i * 26, 136, 26);
        }

        private void Pictures()
        {
            _out["town"] = Raw("Registry", "LoginDialog1");
            _out["map"] = Cell("WorldMap", "WorldMapBack", 0, 0, 796, 525);
            _out["girl"] = Raw("Office", "sch_girl").Key(Green);
            _out["boy"] = Raw("Office", "sch_boy").Key(Green);
            _out["f_girl"] = Raw("Office", "office_girl1").Key(Green);
            _out["f_boy"] = Raw("Office", "office_boy1").Key(Green);
            _out["dice"] = Cell("Dice/Dialog", "CEdit", 224, 101, 44, 46);
            _out["house"] = Cell("ChatMap", "CExtSmall", 54, 102, 52, 51).ClearCorners(12);
            for (int d = 0; d < 10; d++)
                _out["n" + d] = Cell("SeminarRoom", "RoomIcon", 204 + d * 51 + 2, 2, 49, 50).Key(Yellow).Tight(pad: 0);
            // 캐릭터 선택 그림. 이름의 16진수가 아바타의 CharId 와 같다(0x80 = 여성)
            for (int i = 0; i < 7; i++)
                foreach (int sex in new[] { 0, 0x80 })
                    _out[$"char_{sex + i:x2}"] = Raw("Registry", $"SAva{sex + i:X2}").Key(Green);
            foreach (var t in Towns.All) _out[t.Code] = Cell("ChatTown", t.Sheet, 142, t.Row * 74, 142, 74);
        }
    }
}
