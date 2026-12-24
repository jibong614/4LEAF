using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace FourLeafLauncher
{
    /// <summary>작은 진행 창. 할 일이 금방 끝나면 나타나지 않는다.</summary>
    internal sealed class ProgressForm : Form
    {
        private readonly Label _status = new Label();
        private readonly System.Windows.Forms.Timer _delay = new System.Windows.Forms.Timer { Interval = 700 };
        private bool _allowShow;

        private ProgressForm()
        {
            Text = "4LEAF 런처";
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(400, 92);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ControlBox = false; // 파일을 바꾸는 도중에 닫지 못하게 한다
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("맑은 고딕", 9F);
            BackColor = Color.White;
            _status.SetBounds(20, 18, 360, 22);
            _status.AutoEllipsis = true;
            var bar = new ProgressBar { Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30 };
            bar.SetBounds(20, 48, 360, 14);
            Controls.Add(_status);
            Controls.Add(bar);
            _delay.Tick += (s, e) => { _delay.Stop(); _allowShow = true; Visible = true; };
        }

        protected override void SetVisibleCore(bool value)
        {
            if (!_allowShow) { value = false; if (!IsHandleCreated) CreateHandle(); }
            base.SetVisibleCore(value);
        }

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
                        form.Invoke(new Action(() => form.Message(ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Error)));
                    }
                    form.BeginInvoke(new Action(Application.ExitThread));
                }) { IsBackground = true };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                Application.Run();
            }
            return code;
        }

        public void Status(string text) { BeginInvoke(new Action(() => _status.Text = text)); }
        public void HideWindow() { Invoke(new Action(() => { _delay.Stop(); _allowShow = false; Visible = false; })); }
        public bool Ask(string text) { return (bool)Invoke(new Func<bool>(() => Message(text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)); }

        private DialogResult Message(string text, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            _delay.Stop();
            return Visible ? MessageBox.Show(this, text, Text, buttons, icon) : MessageBox.Show(text, Text, buttons, icon);
        }
    }
}
