using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// A compact, theme-matched opacity slider. It paints itself so the settings
    /// card does not inherit the classic Windows trackbar chrome.
    /// </summary>
    internal sealed class OpacitySlider : Control
    {
        private int minimum = 40;
        private int maximum = 100;
        private int value = 90;
        private bool dragging;

        internal event EventHandler ValueChanged;

        internal OpacitySlider()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            TabStop = true;
            Height = 22;
        }

        internal int Minimum
        {
            get { return minimum; }
            set
            {
                minimum = value;
                Value = this.value;
            }
        }

        internal int Maximum
        {
            get { return maximum; }
            set
            {
                maximum = Math.Max(minimum + 1, value);
                Value = this.value;
            }
        }

        internal int Value
        {
            get { return value; }
            set
            {
                int next = Math.Max(minimum, Math.Min(maximum, value));
                if (next == this.value)
                {
                    return;
                }
                this.value = next;
                Invalidate();
                EventHandler handler = ValueChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            float scale = UiScale.For(this);
            int left = Math.Max(4, (int)Math.Round(9f * scale));
            int right = Math.Max(left + 1, Width - left);
            int center = Height / 2;
            int trackHeight = Math.Max(2, (int)Math.Round(4f * scale));
            int top = center - trackHeight / 2;
            float ratio = maximum == minimum
                ? 0F
                : (value - minimum) / (float)(maximum - minimum);

            using (var track = new SolidBrush(UiTheme.IsLight
                ? Color.FromArgb(214, 222, 232)
                : Color.FromArgb(40, 51, 63)))
            {
                graphics.FillRectangle(track, left, top, right - left, trackHeight);
            }

            int fillWidth = (int)Math.Round((right - left) * ratio);
            if (fillWidth > 0)
            {
                Color accent = UiTheme.IsLight
                    ? (Focused ? Color.FromArgb(225, 146, 28) : Color.FromArgb(214, 136, 22))
                    : (Focused ? Color.FromArgb(247, 183, 89) : Color.FromArgb(240, 166, 58));
                using (var fill = new SolidBrush(accent))
                {
                    graphics.FillRectangle(fill, left, top, fillWidth, trackHeight);
                }
            }

            int thumbX = left + fillWidth;
            int radius = Math.Max(3, (int)Math.Round(5f * scale));
            int diameter = radius * 2;
            using (var thumb = new SolidBrush(UiTheme.IsLight
                ? Color.FromArgb(255, 255, 255)
                : Color.FromArgb(235, 239, 244)))
            using (var rim = new Pen(UiTheme.IsLight
                ? Color.FromArgb(214, 136, 22)
                : Color.FromArgb(240, 166, 58), Math.Max(1.5f, 2f * scale)))
            {
                graphics.FillEllipse(thumb, thumbX - radius, center - radius, diameter, diameter);
                graphics.DrawEllipse(rim, thumbX - radius, center - radius, diameter, diameter);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                dragging = true;
                Capture = true;
                Focus();
                SetFromX(e.X);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging)
            {
                SetFromX(e.X);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging)
            {
                dragging = false;
                Capture = false;
                SetFromX(e.X);
            }
            base.OnMouseUp(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down)
            {
                Value -= 5;
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up)
            {
                Value += 5;
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Home)
            {
                Value = minimum;
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.End)
            {
                Value = maximum;
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        private void SetFromX(int x)
        {
            int left = Math.Max(4, (int)Math.Round(9f * UiScale.For(this)));
            int right = Math.Max(left + 1, Width - left);
            float ratio = (x - left) / (float)(right - left);
            ratio = Math.Max(0F, Math.Min(1F, ratio));
            Value = minimum + (int)Math.Round((maximum - minimum) * ratio);
        }
    }
}
