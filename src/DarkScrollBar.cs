using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// A slim scrollbar painted in the same dark palette as the console.
    /// Native WinForms scrollbars stay light even on dark forms, which made the
    /// model library look broken against the rest of the window.
    /// </summary>
    internal sealed class DarkScrollBar : Control
    {
        private int maximum;
        private int viewport = 1;
        private int value;
        private bool dragging;
        private bool hover;
        private int dragStartY;
        private int dragStartValue;

        internal event EventHandler ValueChanged;

        internal DarkScrollBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(12, 16, 22);
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        internal int Value
        {
            get { return value; }
            set { SetValue(value, true); }
        }

        internal int Maximum
        {
            get { return maximum; }
        }

        internal void Configure(int maximumValue, int viewportValue, int currentValue)
        {
            maximum = Math.Max(0, maximumValue);
            viewport = Math.Max(1, viewportValue);
            value = Math.Max(0, Math.Min(maximum, currentValue));
            Visible = maximum > 0;
            Invalidate();
        }

        private void SetValue(int newValue, bool raiseEvent)
        {
            int next = Math.Max(0, Math.Min(maximum, newValue));
            if (next == value)
            {
                return;
            }

            value = next;
            Invalidate();
            if (raiseEvent && ValueChanged != null)
            {
                ValueChanged(this, EventArgs.Empty);
            }
        }

        private int TrackHeight
        {
            get { return Math.Max(0, Height - 4); }
        }

        private int ThumbHeight
        {
            get
            {
                int track = TrackHeight;
                if (track <= 0) return 0;
                float ratio = Math.Min(1f, viewport / (float)Math.Max(1, viewport + maximum));
                return Math.Min(track, Math.Max(Math.Min(24, track), (int)Math.Round(track * ratio)));
            }
        }

        private Rectangle ThumbBounds
        {
            get
            {
                int track = TrackHeight;
                int thumb = ThumbHeight;
                int span = Math.Max(0, track - thumb);
                int top = 2 + (maximum <= 0 ? 0 : (int)Math.Round(span * value / (float)maximum));
                return new Rectangle(2, top, Math.Max(1, Width - 4), thumb);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            using (var background = new SolidBrush(BackColor))
            {
                e.Graphics.FillRectangle(background, ClientRectangle);
            }

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var trackRect = new Rectangle(2, 2, Math.Max(1, Width - 4), TrackHeight);
            using (var trackPath = RoundedRect(trackRect, 3))
            using (var trackBrush = new SolidBrush(Color.FromArgb(23, 30, 38)))
            {
                e.Graphics.FillPath(trackBrush, trackPath);
            }

            var thumbRect = ThumbBounds;
            if (thumbRect.Height <= 0)
            {
                return;
            }

            Color thumbColor = dragging
                ? Color.FromArgb(112, 130, 148)
                : hover
                    ? Color.FromArgb(88, 104, 120)
                    : Color.FromArgb(58, 72, 86);
            using (var thumbPath = RoundedRect(thumbRect, 3))
            using (var thumbBrush = new SolidBrush(thumbColor))
            {
                e.Graphics.FillPath(thumbBrush, thumbPath);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || maximum <= 0)
            {
                return;
            }

            Rectangle thumb = ThumbBounds;
            if (thumb.Contains(e.Location))
            {
                dragging = true;
                hover = true;
                dragStartY = e.Y;
                dragStartValue = value;
                Capture = true;
                Invalidate();
                return;
            }

            int page = Math.Max(24, viewport);
            Value = e.Y < thumb.Top ? value - page : value + page;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging)
            {
                bool nextHover = ThumbBounds.Contains(e.Location);
                if (nextHover != hover)
                {
                    hover = nextHover;
                    Invalidate();
                }
                return;
            }

            int track = TrackHeight;
            int thumb = ThumbHeight;
            int span = Math.Max(1, track - thumb);
            int delta = e.Y - dragStartY;
            Value = dragStartValue + (int)Math.Round(delta * maximum / (float)span);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragging)
            {
                dragging = false;
                Capture = false;
                Invalidate();
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hover = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!dragging)
            {
                hover = false;
                Invalidate();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (maximum <= 0)
            {
                return;
            }

            int lines = SystemInformation.MouseWheelScrollLines;
            int distance = lines > 0 ? Math.Max(24, lines * 24) : Math.Max(24, viewport);
            Value = value - Math.Sign(e.Delta) * distance;

            var handled = e as HandledMouseEventArgs;
            if (handled != null)
            {
                handled.Handled = true;
            }
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            var path = new GraphicsPath();
            if (diameter <= 0)
            {
                path.AddRectangle(bounds);
                return path;
            }

            var arc = new Rectangle(bounds.X, bounds.Y, diameter, diameter);
            path.AddArc(arc, 180, 90);
            arc.X = bounds.Right - diameter;
            path.AddArc(arc, 270, 90);
            arc.Y = bounds.Bottom - diameter;
            path.AddArc(arc, 0, 90);
            arc.X = bounds.X;
            path.AddArc(arc, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
