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
        private bool trackHover;
        private bool hover;
        private float trackHoverT;
        private float hoverT;
        private float dragT;
        private float scrollGlowT;
        private int dragStart;
        private int dragStartValue;
        private int wheelDeltaRemainder;

        internal bool LineMode;
        internal event EventHandler ValueChanged;

        internal DarkScrollBar()
            : this(false)
        {
        }

        internal DarkScrollBar(bool horizontal)
        {
            this.horizontal = horizontal;
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        internal int Value
        {
            get { return value; }
            set
            {
                int prev = this.value;
                StopWheelSmooth();
                SetValue(value, true);
                if (this.value != prev) PulseScrollGlow();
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

        private void AnimateTrackHover(bool active)
        {
            UiMotion.Animate(this, "scroll-track-hover", trackHoverT, active ? 1f : 0f,
                active ? UiMotion.HoverInMs : UiMotion.HoverOutMs, delegate(float amount)
                {
                    trackHoverT = amount;
                    Invalidate();
                });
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

        private void PulseScrollGlow()
        {
            if (!Visible || !IsHandleCreated || dragging || hover || trackHover) return;
            if (!UiMotion.Enabled) return;
            scrollGlowT = 1f;
            Invalidate();
            UiMotion.Animate(this, "scroll-glow", 1f, 0f, 420, delegate(float amount)
            {
                scrollGlowT = amount;
                Invalidate();
            });
        }

        private float ScaleFactor()
        {
            return Math.Max(1f, UiScale.For(this));
        }

        private int ScalePx(int value)
        {
            return Math.Max(1, (int)Math.Round(value * ScaleFactor()));
        }

        private int TrackLength
        {
            get { return Math.Max(0, (horizontal ? Width : Height) - ScalePx(3) * 2); }
        }

        private int ThumbLength
        {
            get
            {
                int track = TrackLength;
                if (track <= 0) return 0;
                float ratio = Math.Min(1f, viewport / (float)Math.Max(1, viewport + maximum));
                return Math.Min(track, Math.Max(Math.Min(ScalePx(28), track), (int)Math.Round(track * ratio)));
            }
        }

        private RectangleF ThumbBoundsF
        {
            get
            {
                int track = TrackLength;
                int thumb = ThumbLength;
                int pad = ScalePx(3);
                int span = Math.Max(0, track - thumb);
                float pos = Math.Max(0f, Math.Min(maximum, smoothValue));
                float offset = maximum <= 0 ? 0f : span * pos / maximum;
                if (horizontal)
                {
                    return new RectangleF(pad + offset, 0f, thumb, Math.Max(1, Height));
                }
                return new RectangleF(0f, pad + offset, Math.Max(1, Width), thumb);
            }
        }

        private Rectangle ThumbBounds
        {
            get { return Rectangle.Round(ThumbBoundsF); }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Control parent = Parent;
            if (BackColor.A == 0 && parent != null)
            {
                GraphicsState state = e.Graphics.Save();
                try
                {
                    e.Graphics.TranslateTransform(-Left, -Top);
                    Rectangle clip = e.ClipRectangle;
                    Rectangle client = new Rectangle(0, 0, Width, Height);
                    if (clip.Width <= 0 || clip.Height <= 0) clip = client;
                    clip.Intersect(client);
                    clip.Offset(Left, Top);
                    using (var pe = new PaintEventArgs(e.Graphics, clip))
                    {
                        InvokePaintBackground(parent, pe);
                        InvokePaint(parent, pe);
                    }
                }
                finally
                {
                    e.Graphics.Restore(state);
                }
                return;
            }
            base.OnPaintBackground(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            if (BackColor.A != 0)
            {
                using (var background = new SolidBrush(UiTheme.Surface(BackColor)))
                {
                    e.Graphics.FillRectangle(background, ClientRectangle);
                }
            }

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float s = ScaleFactor();
            int pad = ScalePx(3);
            float crossDim = horizontal ? Height : Width;
            float maxThick = Math.Max(2f * s, crossDim - 2f * s);
            float idleThick = Math.Min(maxThick, 3.2f * s);
            float activeThick = Math.Min(maxThick, 5.4f * s);
            float interactT = Math.Max(Math.Max(trackHoverT, hoverT), dragT);

            // Track fades in softly only on hover/drag — completely clean at rest.
            if (interactT > 0.01f)
            {
                float trackThick = Math.Min(crossDim - 1f * s, activeThick + 1.4f * s);
                float trackOffset = (crossDim - trackThick) * 0.5f;
                RectangleF trackRect = horizontal
                    ? new RectangleF(pad, trackOffset, TrackLength, trackThick)
                    : new RectangleF(trackOffset, pad, trackThick, TrackLength);
                if (trackRect.Width > 0.5f && trackRect.Height > 0.5f)
                {
                    float trackR = Math.Min(trackRect.Width, trackRect.Height) * 0.5f;
                    Color baseTrack = DashboardPalette.ScrollTrackHover;
                    Color trackCol = Color.FromArgb(
                        Math.Max(1, (int)Math.Round(baseTrack.A * interactT)),
                        baseTrack.R, baseTrack.G, baseTrack.B);
                    using (var trackPath = CardPanel.RoundRectF(trackRect, trackR))
                    using (var trackBrush = new SolidBrush(trackCol))
                    {
                        e.Graphics.FillPath(trackBrush, trackPath);
                    }
                }
            }

            RectangleF thumbHit = ThumbBoundsF;
            if (thumbHit.Width <= 0 || thumbHit.Height <= 0)
            {
                return;
            }

            float thumbThick = idleThick + (activeThick - idleThick) * interactT;
            float thumbOffset = (crossDim - thumbThick) * 0.5f;
            RectangleF thumbRect = horizontal
                ? new RectangleF(thumbHit.X, thumbOffset, thumbHit.Width, thumbThick)
                : new RectangleF(thumbOffset, thumbHit.Y, thumbThick, thumbHit.Height);
            float thumbR = Math.Min(thumbRect.Width, thumbRect.Height) * 0.5f;

            float toneT = Math.Max(Math.Max(hoverT, trackHoverT * 0.55f), scrollGlowT * 0.55f);
            Color thumbColor = UiMotion.Blend(DashboardPalette.ScrollThumbIdle, DashboardPalette.ScrollThumbHover, toneT);
            thumbColor = UiMotion.Blend(thumbColor, DashboardPalette.ScrollThumbDrag, dragT);

            using (var thumbPath = CardPanel.RoundRectF(thumbRect, thumbR))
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
                trackHover = true;
                hover = true;
                dragStart = position;
                dragStartValue = value;
                Capture = true;
                AnimateTrackHover(true);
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
                if (!trackHover)
                {
                    trackHover = true;
                    AnimateTrackHover(true);
                }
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
                bool insideControl = ClientRectangle.Contains(e.Location);
                if (trackHover != insideControl)
                {
                    trackHover = insideControl;
                    AnimateTrackHover(trackHover);
                }
                bool stillOver = insideControl && ThumbBounds.Contains(e.Location);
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
            if (!trackHover)
            {
                trackHover = true;
                AnimateTrackHover(true);
            }
            bool overThumb = ThumbBounds.Contains(PointToClient(Cursor.Position));
            if (overThumb != hover)
            {
                hover = overThumb;
                AnimateHover(hover);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!dragging)
            {
                if (trackHover)
                {
                    trackHover = false;
                    AnimateTrackHover(false);
                }
                if (hover)
                {
                    hover = false;
                    AnimateHover(false);
                }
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
            if ((wheelDeltaRemainder > 0 && e.Delta < 0) || (wheelDeltaRemainder < 0 && e.Delta > 0))
            {
                wheelDeltaRemainder = 0;
            }
            wheelDeltaRemainder += e.Delta;
            int detents = wheelDeltaRemainder / 120;
            if (detents == 0 && Math.Abs(e.Delta) >= 120)
            {
                detents = Math.Sign(e.Delta);
                wheelDeltaRemainder = 0;
            }
            else if (detents != 0)
            {
                wheelDeltaRemainder -= detents * 120;
            }
            else if (!LineMode)
            {
                // Smooth sub-detent touchpad scrolling in pixel mode.
                float fractional = (e.Delta / 120f) * distance;
                wheelDeltaRemainder = 0;
                float baseT = wheelAnimating ? wheelTarget : value;
                SmoothScrollTo(baseT - fractional);
                var handledFrac = e as HandledMouseEventArgs;
                if (handledFrac != null) handledFrac.Handled = true;
                return;
            }
            if (detents != 0)
            {
                float baseTarget = wheelAnimating ? wheelTarget : value;
                SmoothScrollTo(baseTarget - detents * distance);
            }

            var handled = e as HandledMouseEventArgs;
            if (handled != null)
            {
                handled.Handled = true;
            }
        }

        private void SmoothScrollTo(float target)
        {
            wheelTarget = Math.Max(0f, Math.Min(maximum, target));
            PulseScrollGlow();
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
