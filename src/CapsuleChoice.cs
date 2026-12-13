using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Multi-state capsule selector. The orange thumb slides to the chosen
    /// segment; clicking any segment selects it.
    /// </summary>
    internal sealed class CapsuleChoice : Control
    {
        private readonly string[] labels;
        private int selectedIndex;
        private float slideT;
        private float hoverT;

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
                UiMotion.Animate(this, "capsule-slide", slideT, index, 150,
                    delegate(float value)
                    {
                        slideT = value;
                        Invalidate();
                    });
            }
            else
            {
                slideT = index;
                Invalidate();
            }
            if (SelectedIndexChanged != null)
            {
                SelectedIndexChanged(this, EventArgs.Empty);
            }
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
            SetSelected(Math.Min(labels.Length - 1, Math.Max(0,
                (int)Math.Floor((double)e.X * labels.Length / Math.Max(1, Width)))), true);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            UiMotion.Animate(this, "capsule-hover", hoverT, 1f, 120,
                delegate(float value)
                {
                    hoverT = value;
                    Invalidate();
                });
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            UiMotion.Animate(this, "capsule-hover", hoverT, 0f, 160,
                delegate(float value)
                {
                    hoverT = value;
                    Invalidate();
                });
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left)
            {
                SetSelected(Math.Max(0, selectedIndex - 1), true);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Right)
            {
                SetSelected(Math.Min(labels.Length - 1, selectedIndex + 1), true);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                SetSelected((selectedIndex + 1) % labels.Length, true);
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
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Rectangle track = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(1, Height / 2);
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
                ? Color.FromArgb(234, 239, 245)
                : Color.FromArgb(13, 18, 25);
            using (GraphicsPath path = CardPanel.RoundRect(track, radius))
            using (var fill = new SolidBrush(trackFill))
            using (var pen = new Pen(borderColor, 1f))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(pen, path);
            }

            int count = Math.Max(2, labels.Length);
            int inset = 2;
            float thumbWidth = (Width - inset * 2) / (float)count;
            int thumbLeft = inset + (int)Math.Round(slideT * thumbWidth);
            int thumbRight = inset + (int)Math.Round((slideT + 1f) * thumbWidth);
            Rectangle thumb = new Rectangle(thumbLeft, inset,
                Math.Max(4, thumbRight - thumbLeft), Height - inset * 2);
            using (GraphicsPath path = CardPanel.RoundRect(thumb, Math.Max(1, thumb.Height / 2)))
            using (var fill = new SolidBrush(Color.FromArgb(240, 166, 58)))
            {
                e.Graphics.FillPath(fill, path);
            }

            using (var font = UiScale.CreateFont(
                       "Microsoft YaHei UI", 7.8F, FontStyle.Bold, UiScale.For(this)))
            {
                TextFormatFlags flags = TextFormatFlags.HorizontalCenter |
                                        TextFormatFlags.VerticalCenter |
                                        TextFormatFlags.SingleLine |
                                        TextFormatFlags.NoPrefix;
                Color unselectedInk = UiTheme.IsLight
                    ? Color.FromArgb(74, 88, 106)
                    : Color.FromArgb(155, 170, 186);
                for (int i = 0; i < count; i++)
                {
                    int segLeft = inset + (int)Math.Round(i * thumbWidth);
                    int segRight = inset + (int)Math.Round((i + 1) * thumbWidth);
                    Rectangle area = new Rectangle(segLeft, 0, Math.Max(1, segRight - segLeft), Height);
                    Color color = i == selectedIndex
                        ? Color.FromArgb(24, 17, 8)
                        : unselectedInk;
                    TextRenderer.DrawText(e.Graphics, labels[i], font, area, color, flags);
                }
            }
        }
    }
}
