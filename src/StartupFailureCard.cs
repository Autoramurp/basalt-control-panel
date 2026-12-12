using System;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// A compact, dismissible card that floats above the main window when a
    /// start fails: one line of cause, up to three concrete suggestions, and a
    /// shortcut to the run log. It replaces the modal "check the log" box.
    /// </summary>
    internal sealed class StartupFailureCard : Panel
    {
        private const int CardWidth = 404;
        private readonly Label titleLabel;
        private readonly Label closeLabel;
        private readonly Label causeLabel;
        private readonly Label adviceLabel;
        private readonly LinkLabel logLink;
        private readonly Label recordedLabel;
        private readonly ToolTip tip = new ToolTip();
        private readonly Font causeFont = new Font("Microsoft YaHei UI", 8.6F,
            FontStyle.Regular, GraphicsUnit.Point);
        private readonly Font adviceFont = new Font("Microsoft YaHei UI", 8.2F,
            FontStyle.Regular, GraphicsUnit.Point);
        private Control host;
        private int bottomLimit = 428;

        internal event EventHandler LogRequested;
        internal event EventHandler Dismissed;

        internal StartupFailureCard()
        {
            DoubleBuffered = true;
            BackColor = Color.FromArgb(20, 26, 34);
            Visible = false;
            Width = CardWidth;

            titleLabel = new Label();
            titleLabel.AutoSize = false;
            titleLabel.AutoEllipsis = true;
            titleLabel.BackColor = Color.Transparent;
            titleLabel.ForeColor = Color.FromArgb(244, 168, 120);
            titleLabel.Font = new Font("Microsoft YaHei UI", 9.2F, FontStyle.Bold,
                GraphicsUnit.Point);
            titleLabel.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(titleLabel);

            closeLabel = new Label();
            closeLabel.AutoSize = false;
            closeLabel.BackColor = Color.Transparent;
            closeLabel.ForeColor = Color.FromArgb(146, 158, 172);
            closeLabel.Font = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Regular,
                GraphicsUnit.Point);
            closeLabel.TextAlign = ContentAlignment.MiddleCenter;
            closeLabel.Text = "×";
            closeLabel.Cursor = Cursors.Hand;
            closeLabel.Click += delegate
            {
                Hide();
                EventHandler handler = Dismissed;
                if (handler != null) handler(this, EventArgs.Empty);
            };
            Controls.Add(closeLabel);

            causeLabel = new Label();
            causeLabel.AutoSize = false;
            causeLabel.BackColor = Color.Transparent;
            causeLabel.ForeColor = Color.FromArgb(235, 239, 244);
            causeLabel.Font = causeFont;
            causeLabel.TextAlign = ContentAlignment.TopLeft;
            Controls.Add(causeLabel);

            adviceLabel = new Label();
            adviceLabel.AutoSize = false;
            adviceLabel.BackColor = Color.Transparent;
            adviceLabel.ForeColor = Color.FromArgb(160, 172, 186);
            adviceLabel.Font = adviceFont;
            adviceLabel.TextAlign = ContentAlignment.TopLeft;
            Controls.Add(adviceLabel);

            logLink = new LinkLabel();
            logLink.AutoSize = false;
            logLink.BackColor = Color.Transparent;
            logLink.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Regular,
                GraphicsUnit.Point);
            logLink.LinkColor = Color.FromArgb(240, 166, 58);
            logLink.ActiveLinkColor = Color.FromArgb(247, 183, 89);
            logLink.VisitedLinkColor = Color.FromArgb(240, 166, 58);
            logLink.LinkBehavior = LinkBehavior.HoverUnderline;
            logLink.TextAlign = ContentAlignment.MiddleLeft;
            logLink.Text = "查看日志";
            logLink.Cursor = Cursors.Hand;
            logLink.LinkClicked += delegate
            {
                EventHandler handler = LogRequested;
                if (handler != null) handler(this, EventArgs.Empty);
            };
            Controls.Add(logLink);

            recordedLabel = new Label();
            recordedLabel.AutoSize = false;
            recordedLabel.BackColor = Color.Transparent;
            recordedLabel.ForeColor = Color.FromArgb(104, 117, 132);
            recordedLabel.Font = new Font("Microsoft YaHei UI", 7.6F, FontStyle.Regular,
                GraphicsUnit.Point);
            recordedLabel.TextAlign = ContentAlignment.MiddleRight;
            recordedLabel.Text = "已记录到运行日志";
            Controls.Add(recordedLabel);
        }

        internal void Bind(StartupFailure failure)
        {
            string title = "启动失败";
            if (failure != null && !string.IsNullOrWhiteSpace(failure.Model))
            {
                title += " · " + failure.Model;
            }
            if (failure != null && !string.IsNullOrWhiteSpace(failure.Context))
            {
                title += " · " + failure.Context;
            }
            titleLabel.Text = title;
            causeLabel.Text = failure == null ? "" : failure.Cause;
            var advice = new StringBuilder();
            if (failure != null)
            {
                for (int i = 0; i < failure.Advice.Count && i < 3; i++)
                {
                    if (advice.Length > 0) advice.AppendLine();
                    advice.Append("• ").Append(failure.Advice[i]);
                }
            }
            adviceLabel.Text = advice.ToString();
            tip.SetToolTip(titleLabel, titleLabel.Text);
            tip.SetToolTip(causeLabel, causeLabel.Text);
            tip.SetToolTip(adviceLabel, adviceLabel.Text);
            LayoutCard();
        }

        internal void PlaceOn(Control owner, int anchorBottom)
        {
            if (owner == null) return;
            if (!ReferenceEquals(host, owner))
            {
                if (host != null) host.Resize -= OnHostResize;
                host = owner;
                host.Resize += OnHostResize;
            }
            bottomLimit = anchorBottom;
            Reposition();
        }

        private void OnHostResize(object sender, EventArgs e)
        {
            if (Visible) Reposition();
        }

        private void Reposition()
        {
            if (host == null) return;
            Left = Math.Max(12, host.ClientSize.Width - Width - 16);
            Top = Math.Max(96, bottomLimit - Height);
        }

        private void LayoutCard()
        {
            const int pad = 12;
            int inner = CardWidth - pad * 2;
            int causeHeight = Measure(causeLabel.Text, causeFont, inner);
            causeHeight = Math.Max(18, Math.Min(causeHeight, 56));
            int adviceHeight = Measure(adviceLabel.Text, adviceFont, inner);
            adviceHeight = Math.Max(16, Math.Min(adviceHeight, 64));
            int height = pad + 18 + 4 + causeHeight + 6 + adviceHeight + 6 + 18 + 8;
            Height = height;

            titleLabel.SetBounds(pad, pad, CardWidth - pad * 2 - 22, 18);
            closeLabel.SetBounds(CardWidth - pad - 16, pad - 2, 16, 18);
            causeLabel.SetBounds(pad, pad + 18 + 4, inner, causeHeight);
            adviceLabel.SetBounds(pad, pad + 18 + 4 + causeHeight + 6, inner, adviceHeight);
            int footerTop = height - 8 - 16;
            logLink.SetBounds(pad, footerTop, 72, 16);
            recordedLabel.SetBounds(CardWidth - pad - 120, footerTop, 120, 16);
            Reposition();
        }

        private static int Measure(string text, Font font, int width)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            Size size = TextRenderer.MeasureText(text, font, new Size(width, 2000),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl |
                TextFormatFlags.NoPadding);
            return size.Height + 2;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var border = new Pen(Color.FromArgb(58, 70, 84)))
            {
                e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            }
            using (var accent = new SolidBrush(Color.FromArgb(238, 120, 112)))
            {
                e.Graphics.FillRectangle(accent, 0, 0, 3, Height);
            }
            using (var edge = new Pen(Color.FromArgb(44, 54, 66)))
            {
                e.Graphics.DrawLine(edge, 12, Height - 7, Width - 12, Height - 7);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (host != null) host.Resize -= OnHostResize;
                tip.Dispose();
                causeFont.Dispose();
                adviceFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
