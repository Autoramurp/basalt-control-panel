using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Compact modal dialog displaying a crisp pixel-aligned QR code for one-tap
    /// LAN pairing (e.g. kaelo mobile app) with live API port & companion port.
    /// </summary>
    internal sealed class LanQrDialog : ScaledForm
    {
        private readonly string connectUri;
        private readonly Label statusLabel;

        internal LanQrDialog(string connectUri, string apiHost, string modelName,
            int presencePort, int discoveryPort)
        {
            this.connectUri = connectUri ?? "";
            QrCodeMatrix matrix = QrCodeEncoder.Encode(this.connectUri);

            Text = UiLanguage.T("扫码连接", "Scan to connect");
            ClientSize = new Size(348, 404);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = B3Fonts.TextPx(12f, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(22, 16);
            title.Size = new Size(304, 28);
            title.Font = new Font("Microsoft YaHei UI", 13.5F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = DashboardPalette.Ink;
            title.BackColor = Color.Transparent;
            title.TextAlign = ContentAlignment.MiddleCenter;
            title.Text = UiLanguage.T("扫码连接", "Scan to connect");
            Controls.Add(title);

            var qrCanvas = new QrCanvasControl(matrix);
            qrCanvas.Location = new Point(56, 54);
            qrCanvas.Size = new Size(236, 236);
            Controls.Add(qrCanvas);

            var infoCard = new CardPanel();
            infoCard.Location = new Point(22, 302);
            infoCard.Size = new Size(304, 48);
            infoCard.BackColor = DashboardPalette.CardBack;
            infoCard.B3Style = true;
            infoCard.Radius = 9;
            Controls.Add(infoCard);

            bool hasModel = !string.IsNullOrWhiteSpace(modelName);
            var hostLine = new Label();
            hostLine.AutoSize = false;
            hostLine.AutoEllipsis = true;
            hostLine.Location = new Point(12, hasModel ? 6 : 15);
            hostLine.Size = new Size(280, 18);
            hostLine.Font = new Font("Consolas", 8.2F, FontStyle.Bold, GraphicsUnit.Point);
            hostLine.ForeColor = DashboardPalette.Ink;
            hostLine.BackColor = Color.Transparent;
            hostLine.TextAlign = ContentAlignment.MiddleCenter;
            hostLine.Text = string.IsNullOrWhiteSpace(apiHost) ? "—" : apiHost;
            infoCard.Controls.Add(hostLine);

            if (hasModel)
            {
                var metaLine = new Label();
                metaLine.AutoSize = false;
                metaLine.AutoEllipsis = true;
                metaLine.Location = new Point(12, 25);
                metaLine.Size = new Size(280, 16);
                metaLine.Font = new Font("Consolas", 7.4F, FontStyle.Regular, GraphicsUnit.Point);
                metaLine.ForeColor = DashboardPalette.Muted;
                metaLine.BackColor = Color.Transparent;
                metaLine.TextAlign = ContentAlignment.MiddleCenter;
                metaLine.Text = modelName.Trim();
                infoCard.Controls.Add(metaLine);
            }

            statusLabel = new Label();
            statusLabel.AutoSize = false;
            statusLabel.AutoEllipsis = true;
            statusLabel.Location = new Point(22, 362);
            statusLabel.Size = new Size(106, 28);
            statusLabel.Font = new Font("Microsoft YaHei UI", 7.6F, FontStyle.Regular, GraphicsUnit.Point);
            statusLabel.ForeColor = DashboardPalette.Green;
            statusLabel.BackColor = Color.Transparent;
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(statusLabel);

            var copyUri = new FlatButton();
            copyUri.Text = UiLanguage.T("复制链接", "Copy link");
            copyUri.Location = new Point(136, 362);
            copyUri.Size = new Size(104, 28);
            copyUri.B3Variant = B3ButtonVariant.Secondary;
            copyUri.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
            copyUri.Cursor = Cursors.Hand;
            copyUri.Click += delegate { CopyConnectUri(); };
            Controls.Add(copyUri);

            var closeBtn = new FlatButton();
            closeBtn.Text = UiLanguage.T("关闭", "Close");
            closeBtn.Location = new Point(248, 362);
            closeBtn.Size = new Size(78, 28);
            closeBtn.B3Variant = B3ButtonVariant.Primary;
            closeBtn.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Bold, GraphicsUnit.Point);
            closeBtn.Cursor = Cursors.Hand;
            closeBtn.Click += delegate
            {
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(closeBtn);

            AcceptButton = closeBtn;
            CancelButton = closeBtn;
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    Close();
                }
            };
        }

        private void CopyConnectUri()
        {
            if (string.IsNullOrWhiteSpace(connectUri)) return;
            try
            {
                Clipboard.SetText(connectUri);
                statusLabel.ForeColor = DashboardPalette.Green;
                statusLabel.Text = UiLanguage.T("接入链接已复制，可直接发给手机端 kaelo 导入",
                    "Connect link copied for kaelo import");
            }
            catch (Exception ex)
            {
                statusLabel.ForeColor = DashboardPalette.Red;
                statusLabel.Text = ex.Message;
            }
        }

        private sealed class QrCanvasControl : Control
        {
            private readonly QrCodeMatrix matrix;

            internal QrCanvasControl(QrCodeMatrix matrix)
            {
                this.matrix = matrix;
                SetStyle(ControlStyles.UserPaint |
                         ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.ResizeRedraw |
                         ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                float s = UiScale.For(this);
                RectangleF bgRect = new RectangleF(0.5f, 0.5f, Math.Max(1f, Width - 1f), Math.Max(1f, Height - 1f));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath path = CardPanel.RoundRectF(bgRect, 10f * s))
                using (var bg = new SolidBrush(Color.White))
                using (var pen = new Pen(UiTheme.IsLight ? DashboardPalette.Stroke : Color.FromArgb(65, 255, 255, 255), Math.Max(1f, s)))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(pen, path);
                }

                if (matrix == null || matrix.Size <= 0) return;

                // Keep a standard 4-module quiet zone around the QR code and snap every
                // module to exact integer device pixels so phone cameras scan instantly.
                int quiet = 4;
                int totalModules = matrix.Size + quiet * 2;
                int innerMargin = Math.Max(3, (int)Math.Round(4f * s));
                int avail = Math.Max(totalModules, Math.Min(Width, Height) - innerMargin * 2);
                int cellPx = Math.Max(1, avail / totalModules);
                int drawDim = totalModules * cellPx;
                int ox = (Width - drawDim) / 2 + quiet * cellPx;
                int oy = (Height - drawDim) / 2 + quiet * cellPx;

                g.SmoothingMode = SmoothingMode.None;
                g.PixelOffsetMode = PixelOffsetMode.None;
                using (var dark = new SolidBrush(Color.FromArgb(16, 20, 26)))
                {
                    for (int r = 0; r < matrix.Size; r++)
                    {
                        for (int c = 0; c < matrix.Size; c++)
                        {
                            if (matrix.Get(r, c))
                            {
                                g.FillRectangle(dark, ox + c * cellPx, oy + r * cellPx, cellPx, cellPx);
                            }
                        }
                    }
                }
            }
        }
    }
}
