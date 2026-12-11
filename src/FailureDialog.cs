using System;
using System.Drawing;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Shares the dark window chrome and DPI handling with the main forms.
    /// </summary>
    internal sealed class FailureDialog : ScaledForm
    {
        private readonly string operationId;
        private readonly string launcherLogPath;

        internal FailureDialog(InstallFailure failure, string stepText, string operationId,
            string launcherLogPath)
        {
            this.operationId = operationId;
            this.launcherLogPath = launcherLogPath;

            Text = "Basalt 控制台 · 配置失败";
            ClientSize = new Size(520, 210);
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

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
            }

            var accent = new Panel();
            accent.Dock = DockStyle.Top;
            accent.Height = 3;
            accent.BackColor = Color.FromArgb(224, 132, 132);
            Controls.Add(accent);

            AddLabel(this, "配置失败", 22, 7, 340, 29, 16F, true,
                Color.FromArgb(246, 248, 251));
            AddLabel(this, stepText ?? "", 22, 38, 476, 18, 8F, false,
                Color.FromArgb(201, 161, 96));

            AddLabel(this, failure.PopupText, 22, 62, 476, 34, 9.6F, false,
                Color.FromArgb(242, 226, 226));

            string remedy = failure.RemedyText;
            int nextY = 102;
            if (!string.IsNullOrWhiteSpace(remedy))
            {
                AddLabel(this, remedy, 22, nextY, 476, 30, 8F, false,
                    Color.FromArgb(178, 191, 204));
                nextY += 34;
            }

            if (IsNetworkFailure(failure))
            {
                AddLabel(this, "网络不稳定时，可开启网络加速器后重试。",
                    22, nextY, 476, 18, 8F, false, Color.FromArgb(226, 180, 108));
                nextY += 22;
            }

            AddLabel(this,
                "详细域名、HTTP 状态和原始输出都记录在运行日志里。",
                22, nextY, 476, 16, 7.2F, false, Color.FromArgb(126, 139, 153));

            int buttonY = nextY + 20;
            var openButton = MakeButton("查看日志", 278, buttonY, 126, 30, true);
            openButton.Click += delegate
            {
                LogTableForm.Show(this, operationId, launcherLogPath);
            };
            Controls.Add(openButton);

            var closeButton = MakeButton("关闭", 414, buttonY, 82, 30, false);
            closeButton.Click += delegate
            {
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(closeButton);
            ClientSize = new Size(520, buttonY + 42);
        }

        private static bool IsNetworkFailure(InstallFailure failure)
        {
            switch (failure.Kind)
            {
                case InstallFailureKind.DownloadTimeout:
                case InstallFailureKind.NameResolution:
                case InstallFailureKind.ProxyAuth:
                case InstallFailureKind.Certificate:
                case InstallFailureKind.HttpForbidden:
                case InstallFailureKind.HttpRateLimited:
                case InstallFailureKind.HttpServerError:
                case InstallFailureKind.DownloadInterrupted:
                case InstallFailureKind.HashMismatch:
                    return true;
                default:
                    return false;
            }
        }

        internal static void Show(IWin32Window owner, InstallFailure failure, string stepText,
            string operationId, string launcherLogPath)
        {
            if (failure == null) return;
            using (var dialog = new FailureDialog(failure, stepText, operationId, launcherLogPath))
            {
                dialog.ShowDialog(owner);
            }
        }

        private static Label AddLabel(Control parent, string text, int x, int y, int width,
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
            label.TextAlign = ContentAlignment.TopLeft;
            parent.Controls.Add(label);
            return label;
        }

        private static FlatButton MakeButton(string text, int x, int y, int width, int height,
            bool accent)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(width, height);
            button.Font = new Font("Microsoft YaHei UI", 8.2F,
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
            return button;
        }
    }
}
