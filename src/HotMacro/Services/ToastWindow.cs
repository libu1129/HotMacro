using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using HotMacro.Native;

namespace HotMacro.Services
{
    /// <summary>
    /// 커서 옆에 잠깐 뜨는 작은 알림(시작·멈춤·기록). 클릭은 그대로 아래로 지나가고, 포커스를 빼앗지 않는다.
    /// 좌표는 물리 픽셀(이 프로그램은 모니터별 DPI 인식)로 다룬다.
    /// </summary>
    public sealed class ToastWindow : Form
    {
        private static ToastWindow _shared;
        private readonly Timer _hideTimer = new Timer();
        private string _text = "";
        private Color _accent = Color.FromArgb(37, 99, 235);

        private ToastWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Color.FromArgb(31, 41, 55);
            Opacity = 0.94;
            Font = new Font("Malgun Gothic", 9.75f, FontStyle.Bold);
            DoubleBuffered = true;
            _hideTimer.Tick += (s, e) => { _hideTimer.Stop(); Hide(); };
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE
                            | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_LAYERED;
                return cp;
            }
        }

        /// <summary>커서 옆에 글을 잠깐 띄운다. 화면 스레드에서 부른다.</summary>
        public static void ShowNearCursor(string text, bool good = true, int ms = 1400)
        {
            if (_shared == null || _shared.IsDisposed) _shared = new ToastWindow();
            _shared.Present(text, good ? Color.FromArgb(34, 197, 94) : Color.FromArgb(248, 113, 113), Cursor.Position, ms);
        }

        /// <summary>정한 화면 자리 옆에 계속 띄운다(좌표 고르기 안내용). ms=0이면 HideShared까지.</summary>
        public static void ShowAt(string text, Point near, int ms = 0)
        {
            if (_shared == null || _shared.IsDisposed) _shared = new ToastWindow();
            _shared.Present(text, Color.FromArgb(96, 165, 250), near, ms);
        }

        public static void HideShared()
        {
            if (_shared != null && !_shared.IsDisposed) _shared.Hide();
        }

        public static void DisposeShared()
        {
            if (_shared != null && !_shared.IsDisposed) _shared.Dispose();
            _shared = null;
        }

        private void Present(string text, Color accent, Point near, int ms)
        {
            _text = text ?? "";
            _accent = accent;
            Size textSize = TextRenderer.MeasureText(_text, Font, new Size(520, 400), TextFormatFlags.WordBreak);
            var size = new Size(textSize.Width + 30, Math.Max(32, textSize.Height + 14));

            // 커서 오른쪽 아래, 화면 밖으로 나가면 안쪽으로.
            Rectangle area = Screen.FromPoint(near).WorkingArea;
            int x = near.X + 18, y = near.Y + 22;
            if (x + size.Width > area.Right) x = near.X - size.Width - 12;
            if (y + size.Height > area.Bottom) y = near.Y - size.Height - 12;
            x = Math.Max(area.Left, x);
            y = Math.Max(area.Top, y);
            Bounds = new Rectangle(x, y, size.Width, size.Height);
            Region?.Dispose();
            Region = RoundRegion(size, 8);

            Invalidate();
            if (!Visible) Show();
            _hideTimer.Stop();
            if (ms > 0)
            {
                _hideTimer.Interval = ms;
                _hideTimer.Start();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var bar = new SolidBrush(_accent)) g.FillRectangle(bar, 0, 0, 5, Height);
            var r = new Rectangle(16, 0, Width - 22, Height);
            TextRenderer.DrawText(g, _text, Font, r, Color.White,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.WordBreak);
        }

        private static Region RoundRegion(Size s, int radius)
        {
            using (var path = new GraphicsPath())
            {
                int d = radius * 2;
                path.AddArc(0, 0, d, d, 180, 90);
                path.AddArc(s.Width - d, 0, d, d, 270, 90);
                path.AddArc(s.Width - d, s.Height - d, d, d, 0, 90);
                path.AddArc(0, s.Height - d, d, d, 90, 90);
                path.CloseFigure();
                return new Region(path);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hideTimer.Dispose();
                Font.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
