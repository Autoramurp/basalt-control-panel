using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class CloudflareConnectorDialog : ScaledForm
    {
        private readonly CloudflareTunnelManager manager;
        private readonly Label status, version, verification, path, message, source;
        private readonly bool setup;
        private readonly FlatButton copy, check, install, close;
        private CancellationTokenSource download;
        private CloudflareConnectorStatus current;

        internal CloudflareConnectorDialog(CloudflareTunnelManager manager, bool setup = false)
        {
            this.manager = manager;
            this.setup = setup;
            Text = setup ? UiLanguage.T("配置 Cloudflare 连接器", "Set up Cloudflare connector")
                : UiLanguage.T("Cloudflare 连接器管理", "Cloudflare Connector");
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(520, 338);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            BackColor = DashboardPalette.WorkspaceBack;
            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;
            Line(22, 15, 184, 32, "cloudflared", 19, true);
            status = Line(206, 15, 292, 32, "", 13, true);
            status.TextAlign = ContentAlignment.MiddleRight;
            source = Line(22, 52, 476, 24, UiLanguage.T("优先使用已通过校验的连接器。", "Checking for a verified connector."));
            Line(22, 88, 102, 24, UiLanguage.T("版本", "Version"));
            version = Line(126, 88, 372, 24, "", 13, true);
            Line(22, 118, 102, 24, UiLanguage.T("完整性校验", "Integrity"));
            verification = Line(126, 118, 372, 40, "");
            verification.TextAlign = ContentAlignment.TopLeft;
            Line(22, 164, 102, 24, UiLanguage.T("安装位置", "Location"));
            path = Line(126, 164, 372, 56, CloudflareConnectorInstaller.ManagedExecutablePath());
            path.TextAlign = ContentAlignment.TopLeft;
            path.AutoEllipsis = true;
            message = Line(22, 222, 476, 52, "");
            message.AutoEllipsis = true;
            copy = ActionAt(22, 104, UiLanguage.T("复制路径", "Copy path"));
            check = ActionAt(134, 104, UiLanguage.T("重新校验", "Verify again"));
            close = ActionAt(292, 86, UiLanguage.T("关闭", "Close"));
            install = ActionAt(386, 112, UiLanguage.T("安装", "Install"));
            install.B3Variant = B3ButtonVariant.Primary;
            install.FinishPalette();
            copy.Click += delegate
            {
                try { Clipboard.SetText(path.Text); Report(UiLanguage.T("路径已复制", "Path copied"), DashboardPalette.Green); }
                catch (Exception ex) { Report(ex.Message, DashboardPalette.Red); }
            };
            check.Click += delegate { Inspect(); };
            install.Click += delegate { Install(); };
            close.Click += delegate { Close(); };
            CancelButton = close;
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (download == null || e.CloseReason != CloseReason.UserClosing) return;
                e.Cancel = true;
                download.Cancel();
                close.Enabled = false;
            };
            Shown += delegate { if (setup) Install(); else Inspect(); };
            check.Enabled = install.Enabled = false;
        }

        private Label Line(int x, int y, int w, int h, string text, float size = 12f, bool strong = false)
        {
            var label = new Label { Text = text, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft,
                // Transparent keeps the dialog's amber glow continuous behind the text.
                BackColor = Color.Transparent,
                Font = B3Fonts.TextPx(size, strong ? FontStyle.Bold : FontStyle.Regular),
                ForeColor = strong ? DashboardPalette.Ink : DashboardPalette.Muted };
            label.SetBounds(x, y, w, h);
            Controls.Add(label);
            return label;
        }

        private FlatButton ActionAt(int x, int width, string text)
        {
            var button = new FlatButton { Text = text, B3Variant = B3ButtonVariant.Secondary,
                Font = B3Fonts.TextPx(12f, FontStyle.Bold), Cursor = Cursors.Hand };
            button.SetBounds(x, 284, width, 32);
            Controls.Add(button);
            return button;
        }

        private void Report(string text, Color color)
        {
            message.Text = text;
            message.ForeColor = color;
        }

        private void Display(CloudflareConnectorStatus info)
        {
            current = info;
            source.Text = info.SystemCopy
                ? UiLanguage.T("使用系统已安装的连接器，Basalt 不会修改系统文件。", "Using the system connector. Basalt leaves system files unchanged.")
                : UiLanguage.T("由 Basalt 单独管理，无需配置系统 PATH。", "Managed by Basalt. No system PATH changes required.");
            status.Text = !info.PlatformSupported ? UiLanguage.T("平台不支持", "Unsupported platform")
                : info.Trusted ? UiLanguage.T("已安装 · 校验通过", "Installed · Verified")
                : info.Installed ? UiLanguage.T("已安装 · 校验失败", "Installed · Invalid")
                : UiLanguage.T("未安装", "Not installed");
            status.ForeColor = info.Trusted ? DashboardPalette.Green : DashboardPalette.Warning;
            version.Text = info.Trusted ? info.Version : UiLanguage.T("目标版本 ", "Target version ") + info.Version;
            verification.Text = info.VerificationDetail;
            verification.ForeColor = info.Installed && !info.Trusted ? DashboardPalette.Red : DashboardPalette.Ink;
            path.Text = info.ExecutablePath;
            install.Text = setup ? UiLanguage.T("重试配置", "Retry setup") : info.SystemCopy
                ? UiLanguage.T("安装独立版", "Install local") : info.Installed ? UiLanguage.T("重新安装", "Reinstall") : UiLanguage.T("安装并配置", "Set up");
            install.Enabled = info.PlatformSupported && manager.CanInstallConnector && !OfflineMode.IsEnabled;
            check.Enabled = true;
            if (OfflineMode.IsEnabled) Report(UiLanguage.T("离线模式下仅支持本地校验。", "Offline mode allows local verification only."), DashboardPalette.Warning);
            else if (!manager.CanInstallConnector) Report(UiLanguage.T("请先断开隧道再安装连接器。", "Disconnect the tunnel before installing."), DashboardPalette.Warning);
            else if (info.Trusted && (manager.StatusSnapshot().LastError ?? "").Contains("HTTP 429"))
                Report(UiLanguage.T("上次连接遇到 HTTP 429 限流，请稍后重试，无需重新安装。", "Last connection rate limited (HTTP 429). Retry later. No reinstall needed."), DashboardPalette.Warning);
            else if (info.Trusted)
                Report(UiLanguage.T("本地文件已验证，连接隧道时会自动检查公网可达性。", "Local files verified. Public access is checked when you connect."), DashboardPalette.Muted);
            else Report(info.PlatformSupported ? UiLanguage.T("安装时会从官方发行页下载并校验文件。", "Installation downloads and verifies the official release.") : info.PlatformReason, DashboardPalette.Muted);
        }

        private async void Inspect()
        {
            check.Enabled = install.Enabled = false;
            status.Text = UiLanguage.T("正在校验…", "Verifying…");
            status.ForeColor = DashboardPalette.Muted;
            verification.Text = version.Text = message.Text = "";
            try
            {
                var info = await Task.Run(() => CloudflareConnectorInstaller.InspectInstalled());
                if (!IsDisposed) Display(info);
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                status.Text = UiLanguage.T("无法校验", "Verification unavailable");
                check.Enabled = true;
                Report(ex.Message, DashboardPalette.Red);
            }
        }

        private async void Install()
        {
            if ((!setup && current == null) || download != null) return;
            bool replace = !setup && current.Installed;
            if (replace && UiPrompt.Show(this,
                current.SystemCopy ? UiLanguage.T("已找到可用的系统连接器。仍要为 Basalt 安装独立副本吗？系统文件将保留。", "Install a separate Basalt copy? The system connector will remain unchanged.")
                : UiLanguage.T("重新下载官方连接器并替换现有文件？隧道配置和密钥将保留。",
                    "Download and replace the connector? Tunnel settings and keys will be preserved."),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            check.Enabled = install.Enabled = copy.Enabled = false;
            if (setup)
            {
                status.Text = UiLanguage.T("正在准备连接器…", "Preparing connector…");
                version.Text = CloudflareConnectorInstaller.PinnedVersion;
                Report(UiLanguage.T("正在检查本机文件，缺少可用连接器时将自动下载安装。", "Checking local files. A missing connector will be downloaded automatically."), DashboardPalette.Muted);
            }
            close.Text = UiLanguage.T("取消", "Cancel");
            using (var op = new CancellationTokenSource())
            {
                download = op;
                IProgress<string> progress = new Progress<string>(delegate(string text)
                {
                    if (!IsDisposed && download == op) Report(text, DashboardPalette.Ink);
                });
                try
                {
                    CloudflareConnectorStatus info = null;
                    Exception failure = null;
                    try { info = await manager.InstallConnectorAsync((pct, text) => progress.Report(text), op.Token, replace); }
                    catch (Exception ex) { failure = ex; }
                    if (IsDisposed) return;
                    if (failure == null)
                    {
                        Display(info);
                        if (op.IsCancellationRequested)
                        {
                            Report(UiLanguage.T("已停止配置，当前文件状态如上。", "Setup stopped. Current file status is shown above."), DashboardPalette.Muted);
                            return;
                        }
                        if (!replace)
                        {
                            string key, error;
                            if (!manager.EnsurePublicApiKey(out key, out error))
                            {
                                Report(error, DashboardPalette.Red);
                                return;
                            }
                            download = null;
                            DialogResult = DialogResult.OK;
                            return;
                        }
                        Report(UiLanguage.T("安装完成，文件校验通过。", "Installed and verified."), DashboardPalette.Green);
                        return;
                    }
                    info = await Task.Run(() => CloudflareConnectorInstaller.InspectInstalled());
                    if (IsDisposed) return;
                    Display(info);
                    Report(op.IsCancellationRequested ? UiLanguage.T("已取消安装。", "Installation canceled.") : failure.Message,
                        op.IsCancellationRequested ? DashboardPalette.Muted : DashboardPalette.Red);
                }
                catch (Exception ex)
                {
                    if (IsDisposed) return;
                    check.Enabled = true;
                    status.Text = UiLanguage.T("无法校验", "Verification unavailable");
                    Report(ex.Message, DashboardPalette.Red);
                }
                finally
                {
                    download = null;
                    if (!IsDisposed)
                    {
                        close.Text = UiLanguage.T("关闭", "Close");
                        close.Enabled = copy.Enabled = true;
                    }
                }
            }
        }
    }
}
