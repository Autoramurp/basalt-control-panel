using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// A compact, theme-matched opacity slider. It paints itself so the settings
    /// card does not inherit the classic Windows trackbar chrome, with smooth
    /// Apple-style thumb feedback and spring-interpolated step changes.
    /// </summary>
    internal sealed class OpacitySlider : Control
    {
        private int minimum = 40;
        private int maximum = 100;
        private int value = 90;
        private float visualValue = 90f;
        private float hoverT;
        private float pressT;
        private bool dragging;

        internal event EventHandler ValueChanged;

        internal bool UseB3Blue = true;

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
                SetValue(this.value, false);
            }
        }

        internal int Maximum
        {
            get { return maximum; }
            set
            {
                maximum = Math.Max(minimum + 1, value);
                SetValue(this.value, false);
            }
        }

        internal int Value
        {
            get { return value; }
            // Programmatic values restore the thumb immediately. Only pointer
            // clicks explicitly request a spring in SetFromX.
            set { SetValue(value, false); }
        }

        private void SetValue(int target, bool animate)
        {
            int next = Math.Max(minimum, Math.Min(maximum, target));
            if (next == this.value)
            {
                if (!animate)
                {
                    UiMotion.Stop(this, "slider-value");
                    visualValue = next;
                    Invalidate();
                }
                return;
            }
            this.value = next;
            if (animate && Visible && UiMotion.Enabled)
            {
                UiMotion.Spring(this, "slider-value", visualValue, next, 0.20f, 1.0f,
                    delegate(float current)
                    {
                        visualValue = current;
                        Invalidate();
                    }, 0.05f);
            }
            else
            {
                UiMotion.Stop(this, "slider-value");
                visualValue = next;
                Invalidate();
            }
            EventHandler handler = ValueChanged;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float scale = UiScale.For(this);
            float left = Math.Max(4f, 9f * scale);
            float right = Math.Max(left + 1f, Width - left);
            float center = Height / 2f;
            float trackHeight = Math.Max(2f, 4f * scale);
            float top = center - trackHeight / 2f;
            float clampedVisual = Math.Max(minimum, Math.Min(maximum, visualValue));
            float ratio = maximum == minimum
                ? 0F
                : (clampedVisual - minimum) / (maximum - minimum);

            RectangleF trackRect = new RectangleF(left, top, right - left, trackHeight);
            using (var trackPath = CardPanel.RoundRectF(trackRect, trackHeight / 2f))
            using (var track = new SolidBrush(UseB3Blue
                ? (Enabled ? DashboardPalette.Track : DashboardPalette.DisabledTrack)
                : (UiTheme.IsLight ? Color.FromArgb(214, 222, 232) : Color.FromArgb(40, 51, 63))))
            {
                graphics.FillPath(track, trackPath);
                if (UseB3Blue && UiTheme.IsLight && Enabled)
                {
                    using (var trackBorder = new Pen(DashboardPalette.Stroke, 1f))
                    {
                        graphics.DrawPath(trackBorder, trackPath);
                    }
                }
            }

            float fillWidth = (right - left) * ratio;
            if (fillWidth > 0.5f)
            {
                Color accent = UseB3Blue
                    ? (Enabled ? DashboardPalette.PrimaryFill : DashboardPalette.DisabledAccent)
                    : (Focused ? DashboardPalette.PrimaryHoverBack : DashboardPalette.PrimaryFill);
                RectangleF fillRect = new RectangleF(left, top, fillWidth, trackHeight);
                using (var fillPath = CardPanel.RoundRectF(fillRect, trackHeight / 2f))
                using (var fill = new SolidBrush(accent))
                {
                    graphics.FillPath(fill, fillPath);
                }
            }

            float thumbX = left + fillWidth;
            float baseRadius = UseB3Blue ? Math.Max(4f, 6.5f * scale) : Math.Max(3f, 5f * scale);
            float radius = baseRadius * (1f + 0.08f * hoverT + 0.10f * pressT);
            float haloStrength = Enabled ? Math.Max(hoverT * 0.45f, pressT) : 0f;
            if (haloStrength > 0.01f)
            {
                float haloRadius = radius + (3.2f * scale) * haloStrength;
                int haloAlpha = (int)Math.Round((UiTheme.IsLight ? 44 : 58) * haloStrength);
                Color haloBase = DashboardPalette.PrimaryFill;
                using (var halo = new SolidBrush(Color.FromArgb(haloAlpha, haloBase)))
                {
                    graphics.FillEllipse(halo, thumbX - haloRadius, center - haloRadius,
                        haloRadius * 2f, haloRadius * 2f);
                }
            }

            float diameter = radius * 2f;
            if (UseB3Blue)
            {
                Color b3Thumb = Enabled ? DashboardPalette.PrimaryFill : DashboardPalette.DisabledAccent;
                using (var thumb = new SolidBrush(b3Thumb))
                    graphics.FillEllipse(thumb, thumbX - radius, center - radius, diameter, diameter);
            }
            else
            {
                using (var thumb = new SolidBrush(UiTheme.IsLight
                    ? Color.FromArgb(255, 255, 255)
                    : Color.FromArgb(235, 239, 244)))
                using (var rim = new Pen(DashboardPalette.Mix(DashboardPalette.Stroke, DashboardPalette.Ink, 0.40f), Math.Max(1.5f, 2f * scale)))
                {
                    graphics.FillEllipse(thumb, thumbX - radius, center - radius, diameter, diameter);
                    graphics.DrawEllipse(rim, thumbX - radius, center - radius, diameter, diameter);
                }
            }
            B3Focus.Paint(graphics, Focused, ShowFocusCues,
                new RectangleF(0f, 0f, Width, Height), 5f * scale, scale);
        }

        private void AnimatePress(bool down)
        {
            UiMotion.Animate(this, "slider-press", pressT, down ? 1f : 0f,
                down ? UiMotion.PressDownMs : UiMotion.PressUpMs,
                delegate(float amount)
                {
                    pressT = UiMotion.Clamp01(amount);
                    Invalidate();
                });
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            UiMotion.Animate(this, "slider-hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float amount)
            {
                hoverT = amount;
                Invalidate();
            });
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!dragging)
            {
                UiMotion.Animate(this, "slider-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float amount)
                {
                    hoverT = amount;
                    Invalidate();
                });
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                dragging = true;
                Capture = true;
                Focus();
                AnimatePress(true);
                SetFromX(e.X, true);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging)
            {
                SetFromX(e.X, false);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging)
            {
                dragging = false;
                Capture = false;
                AnimatePress(false);
                if (!ClientRectangle.Contains(e.Location))
                {
                    UiMotion.Animate(this, "slider-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float amount)
                    {
                        hoverT = amount;
                        Invalidate();
                    });
                }
                SetFromX(e.X, false);
            }
            base.OnMouseUp(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            bool animate = UiMotion.Enabled;
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down)
            {
                SetValue(value - 5, animate);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up)
            {
                SetValue(value + 5, animate);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Home)
            {
                SetValue(minimum, animate);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.End)
            {
                SetValue(maximum, animate);
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        private void SetFromX(int x, bool animate)
        {
            int left = Math.Max(4, (int)Math.Round(9f * UiScale.For(this)));
            int right = Math.Max(left + 1, Width - left);
            float ratio = (x - left) / (float)(right - left);
            ratio = Math.Max(0F, Math.Min(1F, ratio));
            SetValue(minimum + (int)Math.Round((maximum - minimum) * ratio), animate);
        }
    }
}
