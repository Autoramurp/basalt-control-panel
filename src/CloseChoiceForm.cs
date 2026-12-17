using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class CloseChoiceForm : ScaledForm
    {
        private CloseWindowChoice choice = CloseWindowChoice.Cancel;
        private bool remember;

        internal bool RememberChoice { get { return remember; } }

        internal static CloseWindowChoice ShowChoice(IWin32Window owner, out bool remember)
        {
            using (var form = new CloseChoiceForm())
            {
                form.ShowDialog(owner);
                remember = form.remember;
                return form.choice;
            }
        }

        private CloseChoiceForm()
        {
            Text = UiLanguage.T("关闭 Basalt 控制台", "Close Basalt Console");
            ClientSize = new Size(384, 176);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(12, 16, 22);
            ForeColor = Color.FromArgb(235, 239, 244);
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
            }

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(20, 10);
            title.Size = new Size(344, 26);
            title.Font = new Font("Microsoft YaHei UI", 14.5F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = Color.FromArgb(246, 248, 251);
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("要保留托盘图标吗？", "Keep the tray icon?");
            Controls.Add(title);

            var body = new Label();
            body.AutoSize = false;
            body.Location = new Point(22, 40);
            body.Size = new Size(342, 36);
            body.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            body.ForeColor = Color.FromArgb(166, 178, 191);
            body.BackColor = Color.Transparent;
            body.Text = UiLanguage.T(
                "关闭控制台后，模型仍会留在内存中。",
                "Closing the console keeps the model loaded.");
            Controls.Add(body);

            var tray = MakeActionButton(UiLanguage.T("最小化到托盘", "Minimize to tray"),
                22, 84, 168, 40, true);
            tray.Click += delegate
            {
                choice = CloseWindowChoice.Tray;
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(tray);

            var exit = MakeActionButton(UiLanguage.T("关闭控制台", "Close console"),
                202, 84, 168, 40, false);
            exit.Click += delegate
            {
                choice = CloseWindowChoice.Exit;
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(exit);

            var rememberCheck = new ChoiceCheck(UiLanguage.T(
                "记住我的选择",
                "Remember my choice"));
            rememberCheck.Location = new Point(22, 136);
            rememberCheck.Size = new Size(254, 24);
            rememberCheck.Checked = false;
            rememberCheck.CheckedChanged += delegate { remember = rememberCheck.Checked; };
            Controls.Add(rememberCheck);

            var cancel = new FlatButton();
            cancel.Text = UiLanguage.T("取消", "Cancel");
            cancel.Location = new Point(298, 135);
            cancel.Size = new Size(64, 26);
            cancel.Font = new Font("Microsoft YaHei UI", 7.6F,
                FontStyle.Regular, GraphicsUnit.Point);
            cancel.NormalBack = Color.FromArgb(15, 21, 29);
            cancel.HoverBack = Color.FromArgb(29, 38, 48);
            cancel.PressedBack = Color.FromArgb(12, 17, 23);
            cancel.BorderColor = Color.Transparent;
            cancel.ForeColor = Color.FromArgb(126, 139, 153);
            cancel.BackColor = Color.Transparent;
            cancel.Cursor = Cursors.Hand;
            cancel.Click += delegate
            {
                choice = CloseWindowChoice.Cancel;
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(cancel);
            AcceptButton = tray;
            CancelButton = cancel;

            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    choice = CloseWindowChoice.Cancel;
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
            };
        }

        internal static FlatButton MakeActionButton(string text, int x, int y, int w, int h,
            bool accent)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(w, h);
            button.Font = new Font("Microsoft YaHei UI", 8.4F,
                accent ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            if (accent)
            {
                button.NormalBack = Color.FromArgb(240, 166, 58);
                button.HoverBack = Color.FromArgb(247, 183, 89);
                button.PressedBack = Color.FromArgb(219, 148, 46);
                button.BorderColor = Color.Transparent;
                button.ForeColor = Color.FromArgb(27, 20, 9);
            }
            else
            {
                button.NormalBack = Color.FromArgb(29, 37, 46);
                button.HoverBack = Color.FromArgb(42, 53, 65);
                button.PressedBack = Color.FromArgb(23, 30, 38);
                button.BorderColor = Color.FromArgb(44, 55, 68);
                button.ForeColor = Color.FromArgb(190, 200, 211);
            }
            button.BackColor = Color.Transparent;
            button.Cursor = Cursors.Hand;
            return button;
        }
    }

    // A compact dark checkbox used by the close prompt. WinForms' stock
    // CheckBox paints a light system glyph that clashes with the console, so
    // the square, tick and hover state are drawn by hand.
    internal sealed class ChoiceCheck : Control
    {
        private bool isChecked;
        private float checkT;
        private float hoverT;

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return isChecked; }
            set { SetChecked(value, true); }
        }

        private void SetChecked(bool value, bool animate)
        {
            if (isChecked == value)
            {
                return;
            }
            isChecked = value;
            if (animate)
            {
                UiMotion.Spring(this, "check", checkT, value ? 1f : 0f, 0.20f, 1.0f,
                    delegate(float progress)
                    {
                        checkT = UiMotion.Clamp01(progress);
                        Invalidate();
                    });
            }
            else
            {
                UiMotion.Stop(this, "check");
                checkT = value ? 1f : 0f;
                Invalidate();
            }
            if (CheckedChanged != null)
            {
                CheckedChanged(this, EventArgs.Empty);
            }
        }

        public ChoiceCheck(string text)
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.Selectable |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Text = text;
            AccessibleRole = AccessibleRole.CheckButton;
            Font = new Font("Microsoft YaHei UI", 7.8F,
                FontStyle.Regular, GraphicsUnit.Point);
            Size = new Size(254, 24);
            TabStop = true;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                if (CanFocus) Focus();
                SetChecked(!isChecked, true);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                SetChecked(!isChecked, false);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            UiMotion.Animate(this, "check-hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            UiMotion.Animate(this, "check-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            int box = S(15);
            int top = (Height - box) / 2;
            var rect = new Rectangle(S(1), top, box, box);
            Color idleBorder = UiMotion.Blend(
                UiTheme.Border(Color.FromArgb(56, 70, 86)),
                UiTheme.Border(Color.FromArgb(88, 104, 122)), hoverT);
            Color border = UiMotion.Blend(idleBorder, Color.FromArgb(240, 166, 58), checkT);
            Color fill = UiMotion.Blend(
                UiTheme.Surface(Color.FromArgb(15, 21, 29)),
                Color.FromArgb(240, 166, 58), checkT);
            using (GraphicsPath path = CardPanel.RoundRect(rect, S(4)))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(border, Math.Max(1f, S(1))))
            {
                graphics.FillPath(brush, path);
                graphics.DrawPath(pen, path);
            }

            if (checkT > 0.02f)
            {
                PointF p0 = new PointF(rect.Left + box * 0.25f, rect.Top + box * 0.52f);
                PointF p1 = new PointF(rect.Left + box * 0.44f, rect.Top + box * 0.70f);
                PointF p2 = new PointF(rect.Left + box * 0.77f, rect.Top + box * 0.29f);
                float alphaT = UiMotion.Clamp01(checkT * 1.35f);
                using (var pen = new Pen(Color.FromArgb((int)Math.Round(255 * alphaT), 27, 20, 9),
                           Math.Max(1.4f, S(1.7f))))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    if (checkT <= 0.42f)
                    {
                        float seg = checkT / 0.42f;
                        PointF mid = new PointF(p0.X + (p1.X - p0.X) * seg, p0.Y + (p1.Y - p0.Y) * seg);
                        graphics.DrawLine(pen, p0, mid);
                    }
                    else
                    {
                        float seg = UiMotion.Clamp01((checkT - 0.42f) / 0.58f);
                        PointF end = new PointF(p1.X + (p2.X - p1.X) * seg, p1.Y + (p2.Y - p1.Y) * seg);
                        graphics.DrawLines(pen, new[] { p0, p1, end });
                    }
                }
            }

            int textX = rect.Right + S(8);
            Color textColor = UiMotion.Blend(
                UiTheme.Ink(Color.FromArgb(146, 158, 172)),
                UiTheme.Ink(Color.FromArgb(206, 216, 228)), Math.Max(hoverT, checkT * 0.6f));
            TextRenderer.DrawText(graphics, Text, Font,
                new Rectangle(textX, 0, Math.Max(0, Width - textX - S(2)), Height), textColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        private int S(float value)
        {
            return (int)Math.Round(value * UiScale.For(this));
        }
    }
}
