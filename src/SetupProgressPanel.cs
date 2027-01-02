using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Floating progress card drawn on top of the environment card. The amber
    /// ring makes it read as a floating surface rather than as part of the
    /// card underneath; the close button only hides it, installation keeps
    /// running and the compact status line can bring it back.
    /// </summary>
    internal sealed class SetupProgressPanel : CardPanel
    {
        private readonly Label titleLabel;
        private readonly Label percentLabel;
        private readonly Label statusDot;
        private readonly Label headerLabel;
        private readonly Label detailLabel;
        private readonly Label hintLabel;
        private readonly Label previousLabel;
        private readonly Label footerLabel;
        private readonly Label failureHint;
        private readonly FlatButton closeButton;
        private readonly SetupProgressBar bar;
        private readonly FlatButton retryButton;
        private readonly FlatButton dismissButton;
        private readonly FlatButton pauseButton;
        private readonly FlatButton cancelButton;
        private readonly ToolTip tip;
        private bool failed;
        private bool paused;
        private bool pausable;

        internal event EventHandler RetryRequested;
        internal event EventHandler DismissRequested;
        internal event EventHandler CloseRequested;
        internal event EventHandler PauseRequested;
        internal event EventHandler ResumeRequested;
        internal event EventHandler CancelRequested;

        internal SetupProgressPanel()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.UserPaint, true);
            B3Style = true;
            BackColor = DashboardPalette.CardBack;
            FillColor = DashboardPalette.CardBack;
            BorderColor = DashboardPalette.Line;
            Radius = 6;
            Size = new Size(520, 200);
            Visible = false;

            statusDot = MakeLabel(this, "●", 10, 7, 12, 18, 7.2F, false,
                DashboardPalette.Accent);
            statusDot.TextAlign = ContentAlignment.MiddleCenter;

            titleLabel = MakeLabel(this, UiLanguage.T("配置进度", "Setup progress"), 24, 7, 120, 18, 7.0F, false,
                DashboardPalette.Muted);

            percentLabel = MakeLabel(this, "", 330, 7, 146, 18, 7.4F, true,
                DashboardPalette.Accent);
            percentLabel.TextAlign = ContentAlignment.MiddleRight;

            closeButton = new FlatButton();
            closeButton.Location = new Point(478, 4);
            closeButton.Size = new Size(30, 30);
            closeButton.Text = "✕";
            closeButton.B3Variant = B3ButtonVariant.Ghost;
            closeButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            closeButton.Click += delegate
            {
                EventHandler handler = CloseRequested;
                if (handler != null) handler(this, EventArgs.Empty);
            };
            Controls.Add(closeButton);
            tip = B3Visuals.CreateToolTip();
            tip.SetToolTip(closeButton, UiLanguage.T("关闭进度窗口，安装会继续在后台进行", "Close this panel; setup continues in the background"));

            headerLabel = MakeLabel(this, "", 12, 24, 460, 32, 8.8F, true,
                DashboardPalette.Ink);
            headerLabel.AutoEllipsis = false;
            headerLabel.TextAlign = ContentAlignment.MiddleLeft;

            bar = new SetupProgressBar();
            bar.Location = new Point(12, 60);
            bar.Size = new Size(496, 6);
            Controls.Add(bar);

            detailLabel = MakeLabel(this, "", 12, 72, 496, 30, 7.2F, false,
                DashboardPalette.Text);
            detailLabel.AutoEllipsis = false;

            hintLabel = MakeLabel(this, "", 12, 104, 496, 24, 7.2F, false,
                DashboardPalette.Warning);
            hintLabel.AutoEllipsis = false;

            previousLabel = MakeLabel(this, "", 12, 132, 496, 18, 7.0F, false,
                DashboardPalette.Muted);
            previousLabel.AutoEllipsis = false;

            footerLabel = MakeLabel(this, UiLanguage.T("关闭窗口后任务继续在后台运行", "Setup continues in the background if closed"), 12, 164, 296, 16,
                6.8F, false, DashboardPalette.Muted);

            failureHint = MakeLabel(this, UiLanguage.T("详细记录已写入运行日志", "Details were written to the run log"), 12, 164, 168, 16,
                6.8F, false, DashboardPalette.Muted);
            failureHint.Visible = false;

            retryButton = MakeButton(UiLanguage.T("重试", "Retry"), 188, 164, 74);
            retryButton.B3Variant = B3ButtonVariant.Primary;
            retryButton.Click += delegate
            {
                EventHandler handler = RetryRequested;
                if (handler != null) handler(this, EventArgs.Empty);
            };

            dismissButton = MakeButton(UiLanguage.T("返回", "Back"), 272, 164, 60);
            dismissButton.Click += delegate
            {
                EventHandler handler = DismissRequested;
                if (handler != null) handler(this, EventArgs.Empty);
            };

            pauseButton = MakeButton(UiLanguage.T("暂停", "Pause"), 318, 164, 86);
            pauseButton.Click += delegate
            {
                if (paused)
                {
                    EventHandler resume = ResumeRequested;
                    if (resume != null) resume(this, EventArgs.Empty);
                }
                else
                {
                    EventHandler pause = PauseRequested;
                    if (pause != null) pause(this, EventArgs.Empty);
                }
            };

            cancelButton = MakeButton(UiLanguage.T("取消", "Cancel"), 412, 164, 84);
            cancelButton.B3Variant = B3ButtonVariant.Danger;
            cancelButton.Click += delegate
            {
                EventHandler handler = CancelRequested;
                if (handler != null) handler(this, EventArgs.Empty);
            };
            closeButton.BringToFront();
        }

        internal void ShowSnapshot(SetupProgressSnapshot snapshot)
        {
            if (snapshot == null) return;
            ShowContent(snapshot.Header, snapshot.Detail, snapshot.Hint,
                snapshot.Previous, snapshot.BarPercent, snapshot.Failed, snapshot.Completed,
                snapshot.Failed);
        }

        internal void ShowWait(string header, string detail)
        {
            ShowContent(header, detail, null, null, null, false, false, false);
        }

        internal void ShowContent(string header, string detail, string hint, string previous,
            int? percent, bool failed, bool completed, bool showFailureActions)
        {
            this.failed = failed;
            if (!failed && !completed)
            {
                // A fresh progress update means the operation is running again.
                paused = false;
            }
            titleLabel.Text = failed ? UiLanguage.T("配置失败", "Setup failed")
                : (completed ? UiLanguage.T("配置完成", "Setup complete")
                    : (paused ? UiLanguage.T("已暂停", "Paused") : UiLanguage.T("配置进度", "Setup progress")));
            titleLabel.ForeColor = failed
                ? DashboardPalette.Red
                : (completed ? DashboardPalette.Green
                    : (paused ? DashboardPalette.Warning : DashboardPalette.Muted));
            statusDot.ForeColor = failed
                ? DashboardPalette.Red
                : (completed ? DashboardPalette.Green
                    : (paused ? DashboardPalette.Warning : DashboardPalette.Accent));
            percentLabel.Text = percent.HasValue
                ? (failed ? UiLanguage.T("失败 · ", "Failed · ") : "") + percent.Value + "%"
                : "";
            percentLabel.ForeColor = failed
                ? DashboardPalette.Red
                : (completed ? DashboardPalette.Green : DashboardPalette.Accent);
            headerLabel.Text = TrimPercentSuffix(header);
            headerLabel.ForeColor = failed
                ? DashboardPalette.Red
                : (completed ? DashboardPalette.Green : DashboardPalette.Ink);
            detailLabel.Text = detail ?? "";
            detailLabel.Visible = !string.IsNullOrWhiteSpace(detail);
            hintLabel.Text = hint ?? "";
            hintLabel.Visible = !string.IsNullOrWhiteSpace(hint);
            previousLabel.Text = previous ?? "";
            previousLabel.Visible = !string.IsNullOrWhiteSpace(previous);
            retryButton.Visible = showFailureActions;
            dismissButton.Visible = showFailureActions;
            footerLabel.Visible = !showFailureActions;
            failureHint.Visible = showFailureActions;
            footerLabel.Text = completed
                ? UiLanguage.T("配置已完成，窗口即将关闭", "Setup complete; closing shortly")
                : (paused
                    ? UiLanguage.T("已暂停，下载进度会保留", "Paused; download progress is kept")
                    : UiLanguage.T("关闭窗口后任务继续在后台运行", "Setup continues in the background if closed"));
            pauseButton.Visible = !failed && !completed && pausable;
            cancelButton.Visible = !failed && !completed && pausable;
            pauseButton.Text = paused ? UiLanguage.T("继续", "Resume") : UiLanguage.T("暂停", "Pause");
            bar.ShowProgress(percent);
            bar.Visible = true;
            bar.FailureTint = failed;
            Visible = true;
            Invalidate();
        }

        internal void SetPausable(bool value)
        {
            pausable = value;
            pauseButton.Visible = value && !failed;
            cancelButton.Visible = value && !failed;
        }

        internal void SetPaused(bool value)
        {
            paused = value;
            pauseButton.Text = value ? UiLanguage.T("继续", "Resume") : UiLanguage.T("暂停", "Pause");
            if (value)
            {
                titleLabel.Text = UiLanguage.T("已暂停", "Paused");
                titleLabel.ForeColor = DashboardPalette.Warning;
                footerLabel.Text = UiLanguage.T("已暂停，下载进度会保留", "Paused; download progress is kept");
            }
            pauseButton.Visible = pausable && !failed;
            cancelButton.Visible = pausable && !failed;
            Invalidate();
        }

        internal void HidePanel()
        {
            Visible = false;
            retryButton.Visible = false;
            dismissButton.Visible = false;
            pauseButton.Visible = false;
            cancelButton.Visible = false;
            failureHint.Visible = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rail = new Rectangle(2, 18, 3, 26);
            Color railColor = failed ? DashboardPalette.Red : (paused ? DashboardPalette.Warning : DashboardPalette.PrimaryFill);
            using (GraphicsPath path = Rounded(rail, 1))
            using (var brush = new SolidBrush(railColor))
            {
                e.Graphics.FillPath(brush, path);
            }
        }

        private static string TrimPercentSuffix(string text)
        {
            if (string.IsNullOrEmpty(text) || !text.EndsWith("%", StringComparison.Ordinal))
            {
                return text ?? "";
            }
            int index = text.LastIndexOf("约 ", StringComparison.Ordinal);
            if (index > 0)
            {
                return text.Substring(0, index).TrimEnd();
            }
            return text;
        }

        private static Label MakeLabel(Control parent, string text, int x, int y, int width,
            int height, float size, bool bold, Color color)
        {
            var label = new Label();
            label.AutoSize = false;
            label.Location = new Point(x, y);
            label.Size = new Size(width, height);
            label.Font = new Font("Microsoft YaHei UI", size,
                bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            label.ForeColor = color;
            label.BackColor = Color.Transparent;
            label.Text = text;
            label.UseMnemonic = false;
            label.TextAlign = ContentAlignment.MiddleLeft;
            parent.Controls.Add(label);
            return label;
        }

        private FlatButton MakeButton(string text, int x, int y, int width)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(width, 30);
            button.B3Variant = B3ButtonVariant.Secondary;
            button.Visible = false;
            Controls.Add(button);
            return button;
        }

        private static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Max(2, radius * 2);
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
