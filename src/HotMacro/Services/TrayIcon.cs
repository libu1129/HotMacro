using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace HotMacro.Services
{
    /// <summary>알림 영역 아이콘. 매크로가 돌면 초록 점이 붙는다.</summary>
    public sealed class TrayIcon : IDisposable
    {
        private readonly NotifyIcon _icon;
        private readonly Icon _idle;
        private readonly Icon _running;
        private readonly ToolStripMenuItem _stopAll;

        public TrayIcon(Icon appIcon, Action show, Action stopAll, Action exit)
        {
            _idle = new Icon(appIcon, SystemInformation.SmallIconSize);
            _running = MakeRunningIcon(_idle);

            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem("HotMacro 열기", null, (s, e) => show()) { Font = new Font(menu.Font, FontStyle.Bold) });
            _stopAll = new ToolStripMenuItem("모두 멈춤", null, (s, e) => stopAll()) { Enabled = false };
            menu.Items.Add(_stopAll);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("끝내기", null, (s, e) => exit()));

            _icon = new NotifyIcon
            {
                Icon = _idle,
                Text = "HotMacro",
                ContextMenuStrip = menu,
                Visible = true,
            };
            _icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) show(); };
        }

        public void SetState(int runningCount, string tooltip)
        {
            _icon.Icon = runningCount > 0 ? _running : _idle;
            _stopAll.Enabled = runningCount > 0;
            string t = string.IsNullOrEmpty(tooltip) ? "HotMacro" : tooltip;
            _icon.Text = t.Length > 63 ? HotMacro.Model.TextCut.Head(t, 62) + "…" : t; // 알림 영역 글은 63자까지
        }

        private static Icon MakeRunningIcon(Icon baseIcon)
        {
            using (var bmp = baseIcon.ToBitmap())
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int d = Math.Max(6, bmp.Width / 2);
                var r = new Rectangle(bmp.Width - d, bmp.Height - d, d - 1, d - 1);
                using (var fill = new SolidBrush(Color.FromArgb(22, 163, 74)))
                using (var edge = new Pen(Color.White, Math.Max(1f, bmp.Width / 16f)))
                {
                    g.FillEllipse(fill, r);
                    g.DrawEllipse(edge, r);
                }
                IntPtr h = bmp.GetHicon();
                try
                {
                    using (var tmp = Icon.FromHandle(h)) return (Icon)tmp.Clone();
                }
                finally
                {
                    DestroyIcon(h);
                }
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
            _idle.Dispose();
            _running.Dispose();
        }
    }
}
