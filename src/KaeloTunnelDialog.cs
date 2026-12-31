using System;
using System.Drawing;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class KaeloTunnelDialog : ScaledForm
    {
        private readonly Timer clock = new Timer { Interval = 300 };
        private readonly CloudflareTunnelManager manager;
        private readonly Control qr;
        private readonly Label heading, hint, digits, time;
        private readonly FlatButton allow, cancel;
        private string displayed;

        internal KaeloTunnelDialog(CloudflareTunnelManager manager, string uri)
        {
            this.manager = manager;
            Text = UiLanguage.T("Kaelo 扫码连接", "Pair Kaelo");
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(368, 410);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            ControlBox = true;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            BackColor = DashboardPalette.WorkspaceBack;
            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;
            heading = Line(12, 32, 17, true);
            hint = Line(296, 42, 12, false);
            digits = Line(116, 72, 32, true);
            digits.Visible = false;
            qr = new LanQrDialog.QrCanvasControl(QrCodeEncoder.Encode(uri));
            qr.SetBounds(62, 48, 244, 244);
            Controls.Add(qr);
            time = Line(352, 32, 12, false);
            time.SetBounds(16, 356, 110, 32);
            cancel = ButtonAt(132, false);
            cancel.Click += delegate { Close(); };
            CancelButton = cancel;
            allow = ButtonAt(246, true);
            allow.Text = UiLanguage.T("允许连接", "Allow");
            allow.Visible = false;
            allow.Click += delegate
            {
                if (displayed == null || !manager.CanPairKaelo()) { Close(); return; }
                if (manager.Kaelo.Approve(displayed))
                {
                    DialogResult = DialogResult.OK;
                    Close();
                    return;
                }
                hint.Text = UiLanguage.T("授权已过期或无法保存，请重新扫码。", "Expired or unable to save. Scan again.");
                allow.Enabled = false;
                clock.Stop();
                manager.Kaelo.Cancel();
            };
            clock.Tick += delegate { RefreshPair(); };
            Shown += delegate { clock.Start(); RefreshPair(); };
            FormClosing += delegate { clock.Stop(); manager.Kaelo.Cancel(); };
        }

        private void RefreshPair()
        {
            string code;
            int seconds = manager.Kaelo.Remaining(out code);
            if (seconds == 0 || !manager.CanPairKaelo()) { Close(); return; }
            displayed = code;
            time.Text = seconds + UiLanguage.T(" 秒后失效", " s left");
            bool waiting = code == null;
            qr.Visible = waiting;
            digits.Visible = allow.Visible = !waiting;
            digits.Text = code ?? "";
            heading.Text = waiting ? UiLanguage.T("用 Kaelo 扫码", "Scan with Kaelo")
                : UiLanguage.T("核对手机验证码", "Check the code on your phone");
            hint.Text = waiting ? UiLanguage.T("请使用支持隧道配对的 Kaelo 扫描此码。\n仅限一台设备，请勿分享。",
                "Use a tunnel-compatible Kaelo app.\nSingle device only. Do not share this code.")
                : UiLanguage.T("仅在手机显示相同验证码时允许连接。\n这台手机将能通过公网使用本机模型。",
                "Allow only if both codes match.\nThis phone will have Internet access to your model.");
            cancel.Text = waiting ? UiLanguage.T("取消", "Cancel") : UiLanguage.T("拒绝", "Deny");
            cancel.Left = waiting ? allow.Left : allow.Left - (int)Math.Round(114 * EffectiveScale);
        }

        private Label Line(int y, int height, float size, bool strong)
        {
            var label = new Label { TextAlign = ContentAlignment.MiddleCenter,
                // Transparent keeps the dialog's amber glow continuous behind the text.
                BackColor = Color.Transparent,
                Font = B3Fonts.TextPx(size, strong ? FontStyle.Bold : FontStyle.Regular),
                ForeColor = strong ? DashboardPalette.Ink : DashboardPalette.Muted };
            label.SetBounds(12, y, 344, height);
            Controls.Add(label);
            return label;
        }

        private FlatButton ButtonAt(int x, bool primary)
        {
            var button = new FlatButton { B3Variant = primary ? B3ButtonVariant.Primary : B3ButtonVariant.Secondary,
                Font = B3Fonts.TextPx(12f, FontStyle.Bold), Cursor = Cursors.Hand };
            button.SetBounds(x, 356, 104, 32);
            Controls.Add(button);
            return button;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) clock.Dispose();
            base.Dispose(disposing);
        }
    }
}
