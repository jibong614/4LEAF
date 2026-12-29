using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace FourLeafLauncher
{
    /// <summary>
    /// 런처의 하나뿐인 창. 위쪽은 게임의 제목 막대와 로고이고, 아래에 지금 하는 일과 단계를 보여 준다. 할 일이 금방 끝나면 나타나지 않는다.
    /// 물어볼 일과 오류, 확인 결과도 따로 창을 띄우지 않고 여기에 보여 준다.
    /// </summary>
    internal sealed class ProgressForm : Form
    {
        private const int WindowWidth = 500, BandHeight = 54, Pad = 25;
        private static readonly string[] Steps = { "업데이트 확인", "게임 파일 패치", "게임 시작" };

        private readonly Label _heading = new Label(), _status = new Label();
        private readonly FlowLayoutPanel _buttons = new FlowLayoutPanel();
        private readonly System.Windows.Forms.Timer _delay = new System.Windows.Forms.Timer { Interval = 700 };
        private readonly System.Windows.Forms.Timer _motion = new System.Windows.Forms.Timer { Interval = 30 };
        private readonly ManualResetEvent _answered = new ManualResetEvent(false);
        private readonly GameArt _art = GameArt.Load(System.IO.Path.GetDirectoryName(Application.ExecutablePath));
        private Action _onAnswer;
        private List<string> _results = new List<string>();
        private bool _allowShow, _busy = true, _warning, _yes, _done;
        private int _step, _frame;

        private ProgressForm()
        {
            Text = "4LEAF 런처";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            AutoScaleMode = AutoScaleMode.None; // 배율은 Look.Px 로 직접 맞춘다
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            DoubleBuffered = true;

            _heading.Font = Look.Font(18, true);
            _heading.ForeColor = Look.Navy;
            _heading.Text = "게임을 준비하고 있습니다";
            _status.Font = Look.Font(13);
            _status.ForeColor = Look.Muted;
            _status.UseMnemonic = _heading.UseMnemonic = false;
            _buttons.FlowDirection = FlowDirection.RightToLeft;
            _buttons.WrapContents = false;
            _buttons.Visible = false;
            Controls.AddRange(new Control[] { _heading, _status, _buttons });
            foreach (Control c in new Control[] { this, _heading, _status }) c.MouseDown += Drag;
            _delay.Tick += (s, e) => ShowNow();
            _motion.Tick += (s, e) => { _frame++; Invalidate(BarBounds); };
            Arrange();
        }

        // ───────────── 배치와 그리기 ─────────────

        private static int ContentLeft { get { return Look.Px(Pad); } }
        private static int ContentSize { get { return Look.Px(WindowWidth - Pad * 2); } }
        private Rectangle BarBounds { get { return new Rectangle(ContentLeft, Look.Px(BandHeight + 82), ContentSize, Look.Px(6)); } }

        private void Arrange()
        {
            int y = Look.Px(BandHeight + 18);
            _heading.SetBounds(TextLeft(_heading), y, ContentSize, TextHeight(_heading));
            y = _heading.Bottom + Look.Px(4);
            // 진행 중에는 글이 바뀌어도 막대가 움직이지 않게 한 줄만 쓴다
            _status.AutoEllipsis = _busy;
            _status.SetBounds(TextLeft(_status), y, ContentSize, _busy ? Look.Px(22) : _status.Text.Length == 0 ? 0 : TextHeight(_status));
            int height = Look.Px(236);
            if (!_busy)
            {
                y = _status.Bottom;
                foreach (var row in ResultRows(y)) y = row.Item2.Bottom;
                _buttons.SetBounds(ContentLeft, 0, ContentSize, Look.Px(38));
                height = Math.Max(height, y + Look.Px(22 + 38 + 22));
                _buttons.Top = height - Look.Px(22 + 38);
            }
            int oldHeight = ClientSize.Height;
            ClientSize = new Size(Look.Px(WindowWidth), height);
            if (Visible && height != oldHeight) CenterToScreen();
            Invalidate();
        }

        /// <summary>Label 은 글 앞을 조금 띄우므로 그만큼 당겨 막대, 표시와 왼쪽을 맞춘다.</summary>
        private static int TextLeft(Label label) { return ContentLeft - (int)Math.Round(label.Font.Height * 0.21); }

        private static int TextHeight(Label label)
        {
            return TextRenderer.MeasureText(label.Text, label.Font, new Size(ContentSize, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Look.Px(2);
        }

        /// <summary>확인 결과의 줄과 자리. "[확인]"과 "[문제]"는 글 대신 표시로 그린다.</summary>
        private IEnumerable<Tuple<string, Rectangle>> ResultRows(int y)
        {
            using (var font = Look.Font(13))
                foreach (string line in _results)
                {
                    y += Look.Px(8);
                    int width = ContentSize - Look.Px(22);
                    int height = TextRenderer.MeasureText(Plain(line), font, new Size(width, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                    yield return Tuple.Create(line, new Rectangle(ContentLeft + Look.Px(22), y, width, height));
                    y += height;
                }
        }

        private static bool Marked(string line) { return line.StartsWith("[", StringComparison.Ordinal) && line.IndexOf("] ", StringComparison.Ordinal) == 3; }
        private static string Plain(string line) { return Marked(line) ? line.Substring(5) : line; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            DrawBand(g, new Rectangle(0, 0, ClientSize.Width, Look.Px(BandHeight)));
            if (_busy) { DrawBar(g); DrawSteps(g); }
            else DrawResults(g);
            using (var pen = new Pen(Look.Edge)) g.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        private void DrawBand(Graphics g, Rectangle band)
        {
            using (var brush = new SolidBrush(Look.Band)) g.FillRectangle(brush, band);
            if (_art == null)
            {
                using (var font = Look.Font(24, true))
                    TextRenderer.DrawText(g, "4LEAF", font, new Rectangle(ContentLeft, 0, band.Width, band.Height), Color.White, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            else
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                g.DrawImage(_art.Band, band, 0, 0, WindowWidth, BandHeight, GraphicsUnit.Pixel);
                g.DrawImage(_art.Logo, new Rectangle(Look.Px(16), Look.Px(2), Look.Px(_art.Logo.Width), Look.Px(_art.Logo.Height)));
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Default;
            }
        }

        /// <summary>끝나는 때를 알 수 없는 일이라 토막이 왼쪽에서 오른쪽으로 지나간다.</summary>
        private void DrawBar(Graphics g)
        {
            var bar = BarBounds;
            using (var brush = new SolidBrush(Look.Pale)) g.FillRectangle(brush, bar);
            int length = bar.Width * 2 / 5;
            float at = _frame % 60 / 60F;
            var part = Rectangle.Intersect(bar, new Rectangle(bar.Left - length + (int)((bar.Width + length) * at), bar.Top, length, bar.Height));
            using (var brush = new SolidBrush(Look.Band)) g.FillRectangle(brush, part);
        }

        private void DrawSteps(Graphics g)
        {
            using (var normal = Look.Font(12))
            using (var bold = Look.Font(12, true))
                for (int i = 0; i < Steps.Length; i++)
                {
                    int y = Look.Px(BandHeight + 100 + i * 22), box = Look.Px(9);
                    bool now = i == _step, past = i < _step;
                    var mark = new Rectangle(ContentLeft, y + Look.Px(5), box, box);
                    if (now || past) using (var brush = new SolidBrush(now ? Look.Pink : Look.Sky)) g.FillRectangle(brush, mark);
                    else using (var pen = new Pen(Color.FromArgb(0xA2, 0xAE, 0xE2))) g.DrawRectangle(pen, mark.X, mark.Y, mark.Width - 1, mark.Height - 1);
                    TextRenderer.DrawText(g, Steps[i], now ? bold : normal, new Point(ContentLeft + Look.Px(18), y), now ? Look.Navy : Look.Muted, TextFormatFlags.NoPadding);
                }
        }

        private void DrawResults(Graphics g)
        {
            using (var normal = Look.Font(13))
            using (var bold = Look.Font(13, true))
                foreach (var row in ResultRows(_status.Bottom))
                {
                    bool good = row.Item1.StartsWith("[확인]", StringComparison.Ordinal);
                    if (Marked(row.Item1))
                        TextRenderer.DrawText(g, good ? "✓" : "!", bold, new Point(ContentLeft + Look.Px(good ? 0 : 4), row.Item2.Top), good ? Look.Blue : Look.Danger, TextFormatFlags.NoPadding);
                    TextRenderer.DrawText(g, Plain(row.Item1), normal, row.Item2, Marked(row.Item1) && !good ? Look.Danger : Look.Ink, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                }
        }

        // ───────────── 창 ─────────────

        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ClassStyle |= 0x20000; return p; } // CS_DROPSHADOW. 테두리 없는 창에도 그림자를 준다
        }

        protected override void SetVisibleCore(bool value)
        {
            if (!_allowShow) { value = false; if (!IsHandleCreated) CreateHandle(); }
            base.SetVisibleCore(value);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _delay.Dispose();
                _motion.Dispose();
                if (_art != null) { _art.Logo.Dispose(); _art.Band.Dispose(); _art.Panel.Dispose(); }
            }
            base.Dispose(disposing);
        }

        /// <summary>파일을 바꾸는 도중에는 닫지 못하게 한다. 물어보는 중에 닫으면 아니요로 본다.</summary>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !_done)
            {
                e.Cancel = true;
                if (!_busy) Answer(false);
            }
            base.OnFormClosing(e);
        }

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);

        private void Drag(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // WM_NCLBUTTONDOWN, HTCAPTION
        }

        private void ShowNow()
        {
            _delay.Stop();
            _motion.Enabled = _busy;
            _allowShow = true;
            Visible = true;
        }

        private void Answer(bool yes)
        {
            _yes = yes;
            _busy = true;
            _answered.Set();
            if (_onAnswer != null) _onAnswer();
        }

        /// <summary>진행 대신 알릴 글과 단추를 보여 준다. no 가 없으면 단추는 하나다.</summary>
        private void Present(string heading, string text, IEnumerable<string> results, string yes, string no)
        {
            _busy = false;
            _answered.Reset();
            _heading.Text = heading;
            _heading.ForeColor = _warning ? Look.Danger : Look.Navy;
            _status.Text = text;
            _results = results.ToList();
            _buttons.Controls.Clear();
            var ok = Look.Button(yes, true);
            ok.Click += (s, e) => Answer(true);
            ok.Margin = new Padding(0);
            _buttons.Controls.Add(ok);
            AcceptButton = CancelButton = ok;
            if (no != null)
            {
                var cancel = Look.Button(no, false);
                cancel.Click += (s, e) => Answer(false);
                cancel.Margin = new Padding(0, 0, Look.Px(8), 0);
                _buttons.Controls.Add(cancel);
                CancelButton = cancel;
            }
            _buttons.Visible = true;
            Arrange();
            ShowNow();
            Activate();
            ok.Select();
        }

        // ───────────── 부르는 쪽 ─────────────

        /// <summary>일을 따로 돌리고 끝날 때까지 창을 돌본다. 일의 반환값이 종료 코드다.</summary>
        public static int Run(Func<ProgressForm, int> work)
        {
            int code = 1;
            using (var form = new ProgressForm())
            {
                form.CreateHandle();
                form._delay.Start();
                var thread = new Thread(() =>
                {
                    try { code = work(form); }
                    catch (Exception ex)
                    {
                        Program.Log("실패: " + ex);
                        form.AskOnWorker("문제가 생겼습니다", ex.Message, "닫기", null);
                    }
                    form.BeginInvoke(new Action(() => { form._done = true; Application.ExitThread(); }));
                }) { IsBackground = true };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                Application.Run();
            }
            return code;
        }

        /// <summary>할 일 없이 결과나 오류만 보여 준다. 줄이 "[확인]", "[문제]"로 시작하면 표시를 붙인다.</summary>
        public static void Report(string heading, string text, IEnumerable<string> results, bool warning)
        {
            using (var form = new ProgressForm())
            {
                form.CreateHandle();
                form._warning = warning;
                form.Present(heading, text, results, "닫기", null);
                form._onAnswer = Application.ExitThread;
                Application.Run();
                form._done = true;
            }
        }

        /// <summary>지금 하는 일. step 은 0 업데이트 확인, 1 게임 파일 패치, 2 게임 시작이다.</summary>
        public void Status(string text, int step)
        {
            BeginInvoke(new Action(() =>
            {
                if (!_busy) return;
                _status.Text = text;
                if (_step != step) { _step = step; Invalidate(); }
            }));
        }

        public void HideWindow() { Invoke(new Action(() => { _delay.Stop(); _motion.Stop(); _allowShow = false; Visible = false; })); }

        public bool Ask(string heading, string text, string yes, string no) { return AskOnWorker(heading, text, yes, no); }

        /// <summary>창에 물어보고 답할 때까지 일하는 쪽을 멈춘다. 답하면 진행 화면으로 돌아간다.</summary>
        private bool AskOnWorker(string heading, string text, string yes, string no)
        {
            Invoke(new Action(() => { _warning = true; Present(heading, text, new string[0], yes, no); }));
            _answered.WaitOne();
            Invoke(new Action(() =>
            {
                _warning = false;
                _heading.ForeColor = Look.Navy;
                _heading.Text = "게임을 준비하고 있습니다";
                _status.Text = "";
                _buttons.Visible = false;
                _motion.Start();
                Arrange();
            }));
            return _yes;
        }
    }
}
