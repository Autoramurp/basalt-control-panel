using System;
using System.Drawing;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// One-tap LAN pairing consent dialog. Shows the requesting kaelo device, remote IP and
    /// the 6-digit verification code also shown on the phone. The API key is only released
    /// to the pairing session after the user confirms here.
    /// </summary>
    internal sealed class LanPairDialog : ScaledForm
    {
        internal LanPairDialog(LanPairRequest request, string modelName)
        {
            string app = string.IsNullOrWhiteSpace(request != null ? request.App : null)
                ? "kaelo"
                : request.App.Trim();
            string device = request != null && !string.IsNullOrWhiteSpace(request.DisplayName)
                ? request.DisplayName.Trim()
                : app;
            string model = request != null && !string.IsNullOrWhiteSpace(request.DeviceModel)
                ? request.DeviceModel.Trim()
                : "";
            string ip = request != null ? (request.RemoteIp ?? "").Trim() : "";
            string code = FormatCode(request != null ? request.VerifyCode : "");

            Text = UiLanguage.T("Kaelo 请求连接", "kaelo connection request");
            ClientSize = new Size(408, 258);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = B3Fonts.TextPx(12.5f, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(22, 14);
            title.Size = new Size(364, 30);
            title.Font = new Font("Microsoft YaHei UI", 14.5F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = DashboardPalette.Ink;
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("Kaelo 请求连接", "kaelo connection request");
            Controls.Add(title);

            var subtitle = new Label();
            subtitle.AutoSize = false;
            subtitle.AutoEllipsis = true;
            subtitle.Location = new Point(22, 45);
            subtitle.Size = new Size(364, 18);
            subtitle.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular, GraphicsUnit.Point);
            subtitle.ForeColor = DashboardPalette.Muted;
            subtitle.BackColor = Color.Transparent;
            subtitle.Text = BuildDeviceLine(app, device, model, ip);
            Controls.Add(subtitle);

            var codeCard = new CardPanel();
            codeCard.Location = new Point(22, 72);
            codeCard.Size = new Size(364, 72);
            codeCard.BackColor = DashboardPalette.CardBack;
            codeCard.B3Style = true;
            codeCard.Radius = 9;
            Controls.Add(codeCard);

            var codeCaption = new Label();
            codeCaption.AutoSize = false;
            codeCaption.Location = new Point(16, 10);
            codeCaption.Size = new Size(180, 16);
            codeCaption.Font = new Font("Microsoft YaHei UI", 7.4F, FontStyle.Regular, GraphicsUnit.Point);
            codeCaption.ForeColor = DashboardPalette.Muted;
            codeCaption.BackColor = Color.Transparent;
            codeCaption.Text = UiLanguage.T("配对验证码", "Pairing code");
            codeCard.Controls.Add(codeCaption);

            var codeValue = new Label();
            codeValue.AutoSize = false;
            codeValue.Location = new Point(16, 26);
            codeValue.Size = new Size(210, 36);
            codeValue.Font = new Font("Consolas", 19F, FontStyle.Bold, GraphicsUnit.Point);
            codeValue.ForeColor = DashboardPalette.Accent;
            codeValue.BackColor = Color.Transparent;
            codeValue.TextAlign = ContentAlignment.MiddleLeft;
            codeValue.Text = code;
            codeCard.Controls.Add(codeValue);

            var codeHint = new Label();
            codeHint.AutoSize = false;
            codeHint.Location = new Point(220, 32);
            codeHint.Size = new Size(130, 20);
            codeHint.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            codeHint.ForeColor = DashboardPalette.Muted;
            codeHint.BackColor = Color.Transparent;
            codeHint.TextAlign = ContentAlignment.MiddleRight;
            codeHint.Text = UiLanguage.T("请在 Kaelo 上核对", "Matches on kaelo");
            codeCard.Controls.Add(codeHint);

            var body = new Label();
            body.AutoSize = false;
            body.Location = new Point(22, 154);
            body.Size = new Size(364, 36);
            body.Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular, GraphicsUnit.Point);
            body.ForeColor = Color.FromArgb(166, 178, 191);
            body.BackColor = Color.Transparent;
            body.Text = string.IsNullOrWhiteSpace(modelName)
                ? UiLanguage.T("允许后将发送局域网密钥。模型启动后可在客户端刷新模型列表。", "Shares the LAN key. Refresh the model list after the model starts.")
                : UiLanguage.T(
                "允许后自动下发当前 API Key 并导入模型，无需手动输入。",
                "Allow access and kaelo receives the live API key automatically.");
            Controls.Add(body);

            var deny = CloseChoiceForm.MakeActionButton(UiLanguage.T("拒绝", "Deny"),
                22, 204, 174, 40, false);
            deny.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(deny);

            var allow = CloseChoiceForm.MakeActionButton(UiLanguage.T("允许连接", "Allow"),
                212, 204, 174, 40, true);
            allow.Click += delegate
            {
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(allow);

            AcceptButton = allow;
            CancelButton = deny;
            ActiveControl = allow;
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
            };
        }

        private static string BuildDeviceLine(string app, string device, string model, string ip)
        {
            string head = app;
            if (!string.IsNullOrWhiteSpace(model) &&
                !string.Equals(model, device, StringComparison.OrdinalIgnoreCase))
            {
                head = app + " · " + model;
            }
            else if (!string.IsNullOrWhiteSpace(device) &&
                !string.Equals(device, app, StringComparison.OrdinalIgnoreCase))
            {
                head = app + " · " + device;
            }
            if (!string.IsNullOrWhiteSpace(ip)) head += " · " + ip;
            return head;
        }

        private static string FormatCode(string raw)
        {
            string clean = (raw ?? "").Trim();
            if (clean.Length == 6) return clean.Substring(0, 3) + " " + clean.Substring(3);
            return clean.Length > 0 ? clean : "—";
        }
    }
}