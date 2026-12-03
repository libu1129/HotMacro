using System;
using System.Drawing;
using System.Windows.Forms;

namespace HotMacro.Services
{
    /// <summary>
    /// 화면 전체(모든 모니터)를 살짝 어둡게 덮고, 사용자가 누른 자리의 물리 좌표를 받는다. Esc로 그만둔다.
    /// </summary>
    public sealed class PointPicker : Form
    {
        /// <summary>고른 물리 좌표.</summary>
        public Point Picked { get; private set; }

        private PointPicker()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            KeyPreview = true;
            BackColor = Color.Black;
            Opacity = 0.18;
            Cursor = Cursors.Cross;
            Bounds = SystemInformation.VirtualScreen;
        }

        /// <summary>좌표를 고른다. 고르면 true.</summary>
        public static bool TryPick(out int x, out int y)
        {
            using (var f = new PointPicker())
            {
                ToastWindow.ShowAt(Hint(Cursor.Position), Cursor.Position);
                var result = f.ShowDialog();
                ToastWindow.HideShared();
                var p = f.Picked;
                x = p.X;
                y = p.Y;
                return result == DialogResult.OK;
            }
        }

        private static string Hint(Point p) => $"X {p.X}, Y {p.Y}\n누르면 이 자리로 정합니다 · Esc 그만두기";

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            Focus();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var p = Cursor.Position;
            ToastWindow.ShowAt(Hint(p), p);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                Picked = Cursor.Position;
                DialogResult = DialogResult.OK;
            }
            else
            {
                DialogResult = DialogResult.Cancel;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel;
        }
    }
}
