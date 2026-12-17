using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Multi-state capsule selector. The orange thumb glides with Apple-style
    /// spring physics to the chosen segment; clicking any segment selects it.
    /// </summary>
    internal sealed class CapsuleChoice : Control
    {
        private readonly string[] labels;
        private int selectedIndex;
        private float slideT;
        private float hoverT;
        private float pressT;

        public event EventHandler SelectedIndexChanged;

        public int SelectedIndex
        {
            get { return selectedIndex; }
            set { SetSelected(value, true); }
        }

        public CapsuleChoice(string first, string second)
            : this(new[] { first, second })
        {
        }

        public CapsuleChoice(params string[] options)
        {
            if (options == null || options.Length < 2)
            {
                options = new[] { "", "" };
            }
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.Selectable |
                     ControlStyles.ResizeRedraw, true);
            labels = (string[])options.Clone();
            BackColor = Color.Transparent;
            Size = new Size(146, 28);
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.RadioButton;
        }

        public void SetLabels(params string[] options)
        {
            if (options == null) return;
            for (int i = 0; i < labels.Length && i < options.Length; i++)
            {
                labels[i] = options[i] ?? "";
            }
            Invalidate();
        }

        public void SetSelected(int index, bool animate)
        {
            index = Math.Max(0, Math.Min(labels.Length - 1, index));
            if (selectedIndex == index)
            {
                return;
            }
            selectedIndex = index;
            Invalidate();
            if (animate)
            {
                UiMotion.Spring(this, "capsule-slide", slideT, index, 0.20f, 1.0f,
                    delegate(float value)
                    {
                        slideT = value;
                        Invalidate();
                    });
            }
            else
            {
                UiMotion.Stop(this, "capsule-slide");
                slideT = index;
                Invalidate();
            }
            if (SelectedIndexChanged != null)
            {
                SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        private void AnimatePress(bool down)
        {
            UiMotion.Animate(this, "capsule-press", pressT, down ? 1f : 0f,
                down ? UiMotion.PressDownMs : UiMotion.PressUpMs,
                delegate(float value)
                {
                    pressT = UiMotion.Clamp01(value);
                    Invalidate();
                });
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left)
            {
                return;
            }
            if (CanFocus)
            {
                Focus();
            }
            AnimatePress(true);
            SetSelected(Math.Min(labels.Length - 1, Math.Max(0,
                (int)Math.Floor((double)e.X * labels.Length / Math.Max(1, Width)))), true);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                AnimatePress(false);
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            UiMotion.Animate(this, "capsule-hover", hoverT, 1f, UiMotion.HoverInMs,
                delegate(float value)
                {
                    hoverT = value;
                    Invalidate();
                });
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            UiMotion.Animate(this, "capsule-hover", hoverT, 0f, UiMotion.HoverOutMs,
                delegate(float value)
                {
                    hoverT = value;
                    Invalidate();
                });
            AnimatePress(false);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left)
            {
                SetSelected(Math.Max(0, selectedIndex - 1), false);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Right)
            {
                SetSelected(Math.Min(labels.Length - 1, selectedIndex + 1), false);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                SetSelected((selectedIndex + 1) % labels.Length, false);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            float scale = UiScale.For(this);
            RectangleF track = new RectangleF(0.5f, 0.5f, Math.Max(1f, Width - 1f), Math.Max(1f, Height - 1f));
            float radius = Math.Max(1f, track.Height / 2f);
            Color baseBorder = UiTheme.IsLight
                ? Color.FromArgb(196, 206, 219)
                : Color.FromArgb(42, 55, 70);
            Color hoverBorder = UiTheme.IsLight
                ? Color.FromArgb(164, 178, 196)
                : Color.FromArgb(63, 81, 101);
            Color borderColor = UiMotion.Blend(baseBorder, hoverBorder, hoverT);
            if (Focused)
            {
                borderColor = UiMotion.Blend(borderColor,
                    Color.FromArgb(240, 166, 58), 0.55f);
            }

            Color trackFill = UiTheme.IsLight
                ? Color.FromArgb(216, 224, 232)
                : Color.FromArgb(13, 18, 25);
            using (GraphicsPath path = CardPanel.RoundRectF(track, radius))
            using (var fill = new SolidBrush(trackFill))
            using (var pen = new Pen(borderColor, 1f))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(pen, path);
            }

            int count = Math.Max(2, labels.Length);
            float inset = Math.Max(2f, 2f * scale);
            float pressInset = 0.7f * scale * pressT;
            float thumbWidth = (Width - inset * 2f) / count;
            float clampedSlide = Math.Max(-0.08f, Math.Min(count - 1f + 0.08f, slideT));
            float thumbLeft = inset + clampedSlide * thumbWidth + pressInset;
            float thumbRight = inset + (clampedSlide + 1f) * thumbWidth - pressInset;
            float minLeft = inset * 0.5f;
            float maxRight = Width - inset * 0.5f;
            thumbLeft = Math.Max(minLeft, thumbLeft);
            thumbRight = Math.Min(maxRight, thumbRight);
            RectangleF thumb = new RectangleF(
                thumbLeft,
                inset + pressInset * 0.6f,
                Math.Max(4f, thumbRight - thumbLeft),
                Math.Max(4f, Height - (inset + pressInset * 0.6f) * 2f));
            Color pillTop = UiMotion.Blend(UiTheme.IsLight ? Color.FromArgb(247, 249, 251) : Color.FromArgb(55, 67, 82), UiTheme.IsLight ? Color.FromArgb(244, 247, 250) : Color.FromArgb(41, 52, 65), pressT);
            Color pillBottom = UiMotion.Blend(UiTheme.IsLight ? Color.FromArgb(235, 240, 245) : Color.FromArgb(46, 57, 71), UiTheme.IsLight ? Color.FromArgb(230, 235, 240) : Color.FromArgb(35, 45, 57), pressT);
            using (GraphicsPath path = CardPanel.RoundRectF(thumb, Math.Max(1f, thumb.Height / 2f)))
            using (var fill = new LinearGradientBrush(thumb, pillTop, pillBottom, 90f))
            {
                e.Graphics.FillPath(fill, path);
            }

            using (var font = UiScale.CreateFont(
                       "Microsoft YaHei UI", 8.5F, FontStyle.Bold, scale))
            {
                TextFormatFlags flags = TextFormatFlags.HorizontalCenter |
                                        TextFormatFlags.VerticalCenter |
                                        TextFormatFlags.SingleLine |
                                        TextFormatFlags.NoPrefix;
                Color unselectedInk = UiTheme.IsLight
                    ? Color.FromArgb(74, 88, 106)
                    : Color.FromArgb(155, 170, 186);
                Color selectedInk = UiTheme.IsLight ? Color.FromArgb(36, 58, 80) : Color.FromArgb(255, 208, 137);
                for (int i = 0; i < count; i++)
                {
                    int segLeft = (int)Math.Round(inset + i * thumbWidth);
                    int segRight = (int)Math.Round(inset + (i + 1) * thumbWidth);
                    Rectangle area = new Rectangle(segLeft, 0, Math.Max(1, segRight - segLeft), Height);
                    float proximity = UiMotion.Clamp01(1f - Math.Abs(slideT - i));
                    Color color = UiMotion.Blend(unselectedInk, selectedInk, proximity);
                    TextRenderer.DrawText(e.Graphics, labels[i], font, area, color, flags);
                }
            }
        }
    }
}
