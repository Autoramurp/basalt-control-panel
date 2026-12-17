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
    /// Both vertical and horizontal orientations use the same thumb maths, with
    /// Apple-style smooth momentum wheel scrolling and fluid hover/drag feedback.
    /// </summary>
    internal sealed class DarkScrollBar : Control
    {
        private readonly bool horizontal;
        private int maximum;
        private int viewport = 1;
        private int value;
        private float smoothValue;
        private float wheelTarget;
        private bool wheelAnimating;
        private bool dragging;
        private bool hover;
        private float hoverT;
        private float dragT;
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
            set
            {
                StopWheelSmooth();
                SetValue(value, true);
            }
        }

        internal int Maximum
        {
            get { return maximum; }
        }

        internal void Configure(int maximumValue, int viewportValue, int currentValue)
        {
            StopWheelSmooth();
            maximum = Math.Max(0, maximumValue);
            viewport = Math.Max(1, viewportValue);
            value = Math.Max(0, Math.Min(maximum, currentValue));
            smoothValue = value;
            wheelTarget = value;
            Visible = maximum > 0;
            Invalidate();
        }

        private void SetValue(int newValue, bool raiseEvent)
        {
            int next = Math.Max(0, Math.Min(maximum, newValue));
            smoothValue = next;
            if (next == value)
            {
                Invalidate();
                return;
            }

            value = next;
            Invalidate();
            if (raiseEvent && ValueChanged != null)
            {
                ValueChanged(this, EventArgs.Empty);
            }
        }

        private void StopWheelSmooth()
        {
            if (wheelAnimating)
            {
                wheelAnimating = false;
                UiMotion.Stop(this, "scroll-wheel");
            }
        }

        private void AnimateHover(bool active)
        {
            UiMotion.Animate(this, "scroll-hover", hoverT, active ? 1f : 0f,
                active ? UiMotion.HoverInMs : UiMotion.HoverOutMs, delegate(float amount)
                {
                    hoverT = amount;
                    Invalidate();
                });
        }

        private void AnimateDrag(bool active)
        {
            UiMotion.Animate(this, "scroll-drag", dragT, active ? 1f : 0f,
                active ? 110 : 180, delegate(float amount)
                {
                    dragT = amount;
                    Invalidate();
                });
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

        private RectangleF ThumbBoundsF
        {
            get
            {
                int track = TrackLength;
                int thumb = ThumbLength;
                int pad = ScalePx(2);
                int span = Math.Max(0, track - thumb);
                float pos = Math.Max(0f, Math.Min(maximum, smoothValue));
                float offset = maximum <= 0 ? 0f : span * pos / maximum;
                if (horizontal)
                {
                    return new RectangleF(pad + offset, pad, thumb, Math.Max(1, Height - pad * 2));
                }
                return new RectangleF(pad, pad + offset, Math.Max(1, Width - pad * 2), thumb);
            }
        }

        private Rectangle ThumbBounds
        {
            get { return Rectangle.Round(ThumbBoundsF); }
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
            float radius = ScalePx(3);
            RectangleF trackRect = horizontal
                ? new RectangleF(pad, pad, TrackLength, Math.Max(1, Height - pad * 2))
                : new RectangleF(pad, pad, Math.Max(1, Width - pad * 2), TrackLength);
            using (var trackPath = CardPanel.RoundRectF(trackRect, radius))
            using (var trackBrush = new SolidBrush(UiTheme.IsLight
                ? Color.FromArgb(232, 237, 244)
                : Color.FromArgb(23, 30, 38)))
            {
                e.Graphics.FillPath(trackBrush, trackPath);
            }

            RectangleF thumbRect = ThumbBoundsF;
            if (thumbRect.Width <= 0 || thumbRect.Height <= 0)
            {
                return;
            }

            Color idleColor = UiTheme.IsLight ? Color.FromArgb(182, 192, 205) : Color.FromArgb(58, 72, 86);
            Color hoverColor = UiTheme.IsLight ? Color.FromArgb(164, 142, 108) : Color.FromArgb(110, 91, 58);
            Color dragColor = UiTheme.IsLight ? Color.FromArgb(217, 138, 22) : Color.FromArgb(226, 158, 52);
            Color thumbColor = UiMotion.Blend(idleColor, hoverColor, hoverT);
            thumbColor = UiMotion.Blend(thumbColor, dragColor, dragT);

            using (var thumbPath = CardPanel.RoundRectF(thumbRect, radius))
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

            StopWheelSmooth();
            Rectangle thumb = ThumbBounds;
            int position = horizontal ? e.X : e.Y;
            if (thumb.Contains(e.Location))
            {
                dragging = true;
                hover = true;
                dragStart = position;
                dragStartValue = value;
                Capture = true;
                AnimateHover(true);
                AnimateDrag(true);
                Invalidate();
                return;
            }

            int page = LineMode ? Math.Max(1, viewport - 1) : Math.Max(24, viewport);
            int start = horizontal ? thumb.Left : thumb.Top;
            SmoothScrollTo(position < start ? value - page : value + page);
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
                    AnimateHover(hover);
                }
                return;
            }

            int track = TrackLength;
            int thumb = ThumbLength;
            int span = Math.Max(1, track - thumb);
            int position = horizontal ? e.X : e.Y;
            int delta = position - dragStart;
            SetValue(dragStartValue + (int)Math.Round(delta * maximum / (float)span), true);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragging)
            {
                dragging = false;
                Capture = false;
                AnimateDrag(false);
                bool stillOver = ThumbBounds.Contains(e.Location);
                if (hover != stillOver)
                {
                    hover = stillOver;
                    AnimateHover(hover);
                }
                Invalidate();
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hover = true;
            AnimateHover(true);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!dragging)
            {
                hover = false;
                AnimateHover(false);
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
            float baseTarget = wheelAnimating ? wheelTarget : value;
            SmoothScrollTo(baseTarget - Math.Sign(e.Delta) * distance);

            var handled = e as HandledMouseEventArgs;
            if (handled != null)
            {
                handled.Handled = true;
            }
        }

        private void SmoothScrollTo(float target)
        {
            wheelTarget = Math.Max(0f, Math.Min(maximum, target));
            if (!UiMotion.Enabled || !Visible)
            {
                SetValue((int)Math.Round(wheelTarget), true);
                return;
            }

            wheelAnimating = true;
            float epsilon = LineMode ? 0.15f : 0.45f;
            UiMotion.Spring(this, "scroll-wheel", smoothValue, wheelTarget, 0.22f, 1.0f,
                delegate(float current)
                {
                    smoothValue = Math.Max(0f, Math.Min(maximum, current));
                    int rounded = Math.Max(0, Math.Min(maximum, (int)Math.Round(smoothValue)));
                    if (Math.Abs(smoothValue - wheelTarget) <= epsilon)
                    {
                        wheelAnimating = false;
                    }
                    if (rounded != value)
                    {
                        value = rounded;
                        if (ValueChanged != null)
                        {
                            ValueChanged(this, EventArgs.Empty);
                        }
                    }
                    Invalidate();
                }, epsilon);
        }
    }
}
