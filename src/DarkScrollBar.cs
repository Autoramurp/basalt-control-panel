using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// A slim scrollbar painted in the same dark palette as the console.
    /// Native WinForms scrollbars stay light even on dark forms, which made the
    /// model library and the run log look broken against the rest of the window.
    /// Both vertical and horizontal orientations use the same thumb maths.
    /// </summary>
    internal sealed class DarkScrollBar : Control
    {
        private readonly bool horizontal;
        private int maximum;
        private int viewport = 1;
        private int value;
        private bool dragging;
        private bool hover;
        private int dragStart;
        private int dragStartValue;

        internal bool LineMode;
        internal event EventHandler ValueChanged;

        internal DarkScrollBar()
            : this(false)
        {
        }

        internal DarkScrollBar(bool horizontal)
        {
            this.horizontal = horizontal;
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

        private int ScalePx(int value)
        {
            return Math.Max(1, (int)Math.Round(value * Math.Max(1f, UiScale.For(this))));
        }

        private int TrackLength
        {
            get { return Math.Max(0, (horizontal ? Width : Height) - ScalePx(2) * 2); }
        }

        private int ThumbLength
        {
            get
            {
                int track = TrackLength;
                if (track <= 0) return 0;
                float ratio = Math.Min(1f, viewport / (float)Math.Max(1, viewport + maximum));
                return Math.Min(track, Math.Max(Math.Min(ScalePx(24), track), (int)Math.Round(track * ratio)));
            }
        }

        private Rectangle ThumbBounds
        {
            get
            {
                int track = TrackLength;
                int thumb = ThumbLength;
                int pad = ScalePx(2);
                int span = Math.Max(0, track - thumb);
                int offset = maximum <= 0 ? 0 : (int)Math.Round(span * value / (float)maximum);
                if (horizontal)
                {
                    return new Rectangle(pad + offset, pad, thumb, Math.Max(1, Height - pad * 2));
                }
                return new Rectangle(pad, pad + offset, Math.Max(1, Width - pad * 2), thumb);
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
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            int pad = ScalePx(2);
            int radius = ScalePx(3);
            Rectangle trackRect = horizontal
                ? new Rectangle(pad, pad, TrackLength, Math.Max(1, Height - pad * 2))
                : new Rectangle(pad, pad, Math.Max(1, Width - pad * 2), TrackLength);
            using (var trackPath = RoundedRect(trackRect, radius))
            using (var trackBrush = new SolidBrush(UiTheme.IsLight
                ? Color.FromArgb(232, 237, 244)
                : Color.FromArgb(23, 30, 38)))
            {
                e.Graphics.FillPath(trackBrush, trackPath);
            }

            var thumbRect = ThumbBounds;
            if (thumbRect.Width <= 0 || thumbRect.Height <= 0)
            {
                return;
            }

            Color thumbColor = dragging
                ? (UiTheme.IsLight ? Color.FromArgb(217, 138, 22) : Color.FromArgb(226, 158, 52))
                : hover
                    ? (UiTheme.IsLight ? Color.FromArgb(164, 142, 108) : Color.FromArgb(110, 91, 58))
                    : (UiTheme.IsLight ? Color.FromArgb(182, 192, 205) : Color.FromArgb(58, 72, 86));
            using (var thumbPath = RoundedRect(thumbRect, radius))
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
            int position = horizontal ? e.X : e.Y;
            if (thumb.Contains(e.Location))
            {
                dragging = true;
                hover = true;
                dragStart = position;
                dragStartValue = value;
                Capture = true;
                Invalidate();
                return;
            }

            int page = LineMode ? Math.Max(1, viewport - 1) : Math.Max(24, viewport);
            int start = horizontal ? thumb.Left : thumb.Top;
            Value = position < start ? value - page : value + page;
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

            int track = TrackLength;
            int thumb = ThumbLength;
            int span = Math.Max(1, track - thumb);
            int position = horizontal ? e.X : e.Y;
            int delta = position - dragStart;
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
            int distance = LineMode
                ? (lines > 0 ? Math.Max(1, lines) : Math.Max(1, viewport - 1))
                : (lines > 0 ? Math.Max(24, lines * 24) : Math.Max(24, viewport));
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
