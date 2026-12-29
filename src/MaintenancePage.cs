using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// B3-IV Settings > About &amp; maintenance subpage. Versions, update checks,
    /// logs and engine verification live here instead of on the overview footer
    /// or sidebar shortcuts. Entering this page never marks Settings dirty.
    /// </summary>
    internal sealed class MaintenancePage : B3PageControl, IB3ThemedForm
    {
        private readonly Label headerTitle;
        private readonly CardPanel versionCard;
        private readonly Label consoleCaption;
        private readonly Label consoleValue;
        private readonly Label engineCaption;
        private readonly Label engineValue;
        private readonly Label channelCaption;
        private readonly Label channelValue;
        private readonly Label statusLabel;
        private readonly FlatButton checkConsoleButton;
        private readonly FlatButton checkEngineButton;
        private readonly FlatButton logButton;
        private readonly CardPanel recoveryCard;
        private readonly Label recoveryTitle;
        private readonly Label recoveryDetail;
        private readonly FlatButton recoveryZipButton;
        private readonly FlatButton recoveryDownloadButton;
        private readonly FlatButton recoveryCancelButton;
        private bool busy;

        internal Func<string> ConsoleVersionProvider;
        internal Func<string> EngineVersionProvider;
        internal Func<string> ChannelProvider;
        internal Func<Task<string>> CheckConsoleUpdate;
        internal Func<Task<string>> CheckEngineUpdate;
        internal Action OpenLogs;
        internal Func<bool> RecoveryAvailableProvider;
        internal Func<string> RecoveryReasonProvider;
        internal Func<Task<string>> RecoverFromZip;
        internal Func<Task<string>> RecoverFromDownload;
        internal Action CancelRecovery;

        public MaintenancePage()
        {
            Text = UiLanguage.T("关于与维护", "About & maintenance");
            ClientSize = new Size(860, 520);
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = B3Fonts.TextPx(12.5f, FontStyle.Regular);
            DoubleBuffered = true;

            headerTitle = new Label();
            headerTitle.Name = "maintenanceHeaderTitle";
            headerTitle.AutoSize = false;
            headerTitle.Font = B3Fonts.TextPx(17f, FontStyle.Bold);
            headerTitle.ForeColor = DashboardPalette.Ink;
            headerTitle.BackColor = Color.Transparent;
            headerTitle.TextAlign = ContentAlignment.MiddleLeft;
            headerTitle.UseMnemonic = false;
            headerTitle.Text = UiLanguage.T("关于与维护", "About & maintenance");
            Controls.Add(headerTitle);

            versionCard = new CardPanel();
            versionCard.Name = "maintenanceVersionCard";
            versionCard.B3Style = true;
            versionCard.Radius = 6;
            versionCard.BackColor = Color.Transparent;
            Controls.Add(versionCard);

            consoleCaption = MakeCaption("consoleCaption", UiLanguage.T("控制台版本", "Console version"));
            consoleValue = MakeValue("consoleVersionValue");
            engineCaption = MakeCaption("engineCaption", UiLanguage.T("引擎版本", "Engine version"));
            engineValue = MakeValue("engineVersionValue");
            channelCaption = MakeCaption("channelCaption", UiLanguage.T("引擎渠道", "Engine channel"));
            channelValue = MakeValue("engineChannelValue");
            versionCard.Controls.Add(consoleCaption);
            versionCard.Controls.Add(consoleValue);
            versionCard.Controls.Add(engineCaption);
            versionCard.Controls.Add(engineValue);
            versionCard.Controls.Add(channelCaption);
            versionCard.Controls.Add(channelValue);

            checkConsoleButton = MakeButton("maintenanceCheckConsoleButton",
                UiLanguage.T("检查控制台更新", "Check console updates"), B3ButtonVariant.Primary);
            checkConsoleButton.Click += async delegate { await RunActionAsync(checkConsoleButton, CheckConsoleUpdate); };
            versionCard.Controls.Add(checkConsoleButton);

            checkEngineButton = MakeButton("maintenanceCheckEngineButton",
                UiLanguage.T("检查引擎更新", "Check engine updates"), B3ButtonVariant.Secondary);
            checkEngineButton.Click += async delegate { await RunActionAsync(checkEngineButton, CheckEngineUpdate); };
            versionCard.Controls.Add(checkEngineButton);

            logButton = MakeButton("maintenanceLogButton",
                UiLanguage.T("查看运行日志", "View run logs"), B3ButtonVariant.Secondary);
            logButton.Click += delegate { if (OpenLogs != null) OpenLogs(); };
            versionCard.Controls.Add(logButton);

            statusLabel = new Label();
            statusLabel.Name = "maintenanceStatusLabel";
            statusLabel.AutoSize = false;
            statusLabel.Font = B3Fonts.TextPx(11.5f, FontStyle.Regular);
            statusLabel.ForeColor = DashboardPalette.Muted;
            statusLabel.BackColor = Color.Transparent;
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            statusLabel.UseMnemonic = false;
            statusLabel.Text = UiLanguage.T(
                "检查更新只查询版本与来源；安装或恢复仍需明确确认。",
                "Update checks only query versions and provenance; install or recovery still requires confirmation.");
            Controls.Add(statusLabel);

            recoveryCard = new CardPanel();
            recoveryCard.Name = "maintenanceRecoveryCard";
            recoveryCard.B3Style = true;
            recoveryCard.Radius = 6;
            recoveryCard.BackColor = Color.Transparent;
            recoveryCard.Visible = false;
            Controls.Add(recoveryCard);

            recoveryTitle = new Label();
            recoveryTitle.Name = "maintenanceRecoveryTitle";
            recoveryTitle.AutoSize = false;
            recoveryTitle.Font = B3Fonts.TextPx(13.5f, FontStyle.Bold);
            recoveryTitle.ForeColor = DashboardPalette.Ink;
            recoveryTitle.BackColor = Color.Transparent;
            recoveryTitle.TextAlign = ContentAlignment.MiddleLeft;
            recoveryTitle.UseMnemonic = false;
            recoveryTitle.Text = UiLanguage.T("需要核对此版本的原始文件", "Verify the original files for this version");
            recoveryCard.Controls.Add(recoveryTitle);

            recoveryDetail = new Label();
            recoveryDetail.Name = "maintenanceRecoveryDetail";
            recoveryDetail.AutoSize = false;
            recoveryDetail.Font = B3Fonts.TextPx(11.5f, FontStyle.Regular);
            recoveryDetail.ForeColor = DashboardPalette.Muted;
            recoveryDetail.BackColor = Color.Transparent;
            recoveryDetail.TextAlign = ContentAlignment.TopLeft;
            recoveryDetail.UseMnemonic = false;
            recoveryDetail.Text = UiLanguage.T(
                "本地使用不受影响。请选择已有的原版官方 ZIP，或下载同版官方包做只读核对；不会安装或替换引擎。",
                "Local use is unaffected. Choose an existing official ZIP or download the matching official package for a read-only check; nothing is installed or replaced.");
            recoveryCard.Controls.Add(recoveryDetail);

            recoveryZipButton = MakeButton("maintenanceRecoveryZipButton",
                UiLanguage.T("选择已有原版 ZIP", "Choose existing official ZIP"), B3ButtonVariant.Primary);
            recoveryZipButton.Click += async delegate { await RunRecoveryAsync(recoveryZipButton, RecoverFromZip); };
            recoveryCard.Controls.Add(recoveryZipButton);

            recoveryDownloadButton = MakeButton("maintenanceRecoveryDownloadButton",
                UiLanguage.T("下载同版包核对", "Download matching package to verify"), B3ButtonVariant.Secondary);
            recoveryDownloadButton.Click += async delegate { await RunRecoveryAsync(recoveryDownloadButton, RecoverFromDownload); };
            recoveryCard.Controls.Add(recoveryDownloadButton);

            recoveryCancelButton = MakeButton("maintenanceRecoveryCancelButton",
                UiLanguage.T("取消核对", "Cancel verification"), B3ButtonVariant.Secondary);
            recoveryCancelButton.Enabled = false;
            recoveryCancelButton.Click += delegate { if (busy && CancelRecovery != null) CancelRecovery(); };
            recoveryCard.Controls.Add(recoveryCancelButton);

            AutoScroll = true;
            LayoutRows();
            Shown += delegate { RefreshData(); };
            Activated += delegate { RefreshData(); };
        }

        private Label MakeCaption(string name, string text)
        {
            var label = new Label();
            label.Name = name;
            label.AutoSize = false;
            label.Font = B3Fonts.TextPx(12f, FontStyle.Regular);
            label.ForeColor = DashboardPalette.Muted;
            label.BackColor = Color.Transparent;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.UseMnemonic = false;
            label.Text = text;
            return label;
        }

        private Label MakeValue(string name)
        {
            var label = new Label();
            label.Name = name;
            label.AutoSize = false;
            label.Font = B3Fonts.TextPx(12.5f, FontStyle.Bold);
            label.ForeColor = DashboardPalette.Ink;
            label.BackColor = Color.Transparent;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.UseMnemonic = false;
            label.Text = "—";
            return label;
        }

        private static FlatButton MakeButton(string name, string text, B3ButtonVariant variant)
        {
            var button = new FlatButton();
            button.Name = name;
            button.Text = text;
            button.AccessibleName = text;
            button.B3Variant = variant;
            button.BackColor = Color.Transparent;
            button.Cursor = Cursors.Hand;
            return button;
        }

        internal Func<bool> ConsoleUpdateReady;
        internal Task CheckConsoleAsync()
        {
            return RunActionAsync(checkConsoleButton, CheckConsoleUpdate);
        }

        internal void RefreshData()
        {
            if (IsDisposed) return;
            bool offline = OfflineMode.IsEnabled;
            bool ready = ConsoleUpdateReady != null && ConsoleUpdateReady();
            checkConsoleButton.Text = offline
                ? UiLanguage.T("离线模式（已暂停）", "Offline (paused)")
                : (ready ? UiLanguage.T("更新控制台", "Update console")
                    : UiLanguage.T("检查控制台更新", "Check console updates"));
            checkEngineButton.Text = offline
                ? UiLanguage.T("离线模式（已暂停）", "Offline (paused)")
                : UiLanguage.T("检查引擎更新", "Check engine updates");
            checkConsoleButton.Enabled = !busy && !offline;
            checkEngineButton.Enabled = !busy && !offline;
            string consoleText = ConsoleVersionProvider != null ? ConsoleVersionProvider() : "";
            string engineText = EngineVersionProvider != null ? EngineVersionProvider() : "";
            string channelText = ChannelProvider != null ? ChannelProvider() : "";
            if (consoleValue != null)
                consoleValue.Text = string.IsNullOrWhiteSpace(consoleText) ? "—" : consoleText;
            if (engineValue != null)
                engineValue.Text = string.IsNullOrWhiteSpace(engineText) ? "—" : engineText;
            if (channelValue != null)
                channelValue.Text = string.IsNullOrWhiteSpace(channelText) ? "—" : channelText;
            if (offline && statusLabel != null && !busy)
            {
                statusLabel.ForeColor = DashboardPalette.Warning;
                statusLabel.Text = UiLanguage.T(
                    "已开启离线模式：不主动访问外网，可继续使用本机服务、本地日志与离线部署包。",
                    "Offline mode is enabled: no outbound requests are made. Local service, logs, and offline bundles remain available.");
            }
            RefreshRecovery();
        }

        private void RefreshRecovery()
        {
            if (recoveryCard == null || IsDisposed) return;
            bool available = false;
            try { available = !busy && RecoveryAvailableProvider != null && RecoveryAvailableProvider(); }
            catch { available = false; }
            recoveryCard.Visible = available;
            if (available)
            {
                string reason = "";
                try { if (RecoveryReasonProvider != null) reason = RecoveryReasonProvider() ?? ""; }
                catch { reason = ""; }
                recoveryDetail.Text = string.IsNullOrWhiteSpace(reason)
                    ? UiLanguage.T(
                        "需要核对此版本的原始文件。本地使用不受影响。请选择已有的原版官方 ZIP，或下载同版官方包做只读核对；不会安装或替换引擎。",
                        "Verify the original files for this version. Local use is unaffected. Choose an existing official ZIP or download the matching official package for a read-only check; nothing is installed or replaced.")
                    : reason + "\n\n" + UiLanguage.T(
                        "只读核对，不会安装、替换引擎或修改模型与配置。",
                        "Read-only check: nothing is installed, replaced, or changed.");
            }
            LayoutRows();
        }

        internal void SetRecoveryStatus(string text, Color color)
        {
            if (IsDisposed || statusLabel == null) return;
            statusLabel.ForeColor = color;
            statusLabel.Text = text ?? "";
            LayoutRows();
        }

        private async Task RunRecoveryAsync(FlatButton source, Func<Task<string>> action)
        {
            if (busy || action == null) return;
            busy = true;
            SetButtonsEnabled(false);
            if (recoveryCancelButton != null) recoveryCancelButton.Enabled = CancelRecovery != null;
            statusLabel.ForeColor = DashboardPalette.Warning;
            statusLabel.Text = UiLanguage.T("正在核对本机版本…", "Verifying local version…");
            LayoutRows();
            string result = "";
            bool failed = false;
            try
            {
                result = await action();
            }
            catch (Exception ex)
            {
                failed = true;
                result = UiLanguage.T("核对失败：", "Verification failed: ") + ex.Message;
            }
            finally
            {
                busy = false;
                if (!IsDisposed)
                {
                    SetButtonsEnabled(true);
                    RefreshData();
                    statusLabel.ForeColor = failed ? DashboardPalette.Red : DashboardPalette.Muted;
                    statusLabel.Text = string.IsNullOrWhiteSpace(result)
                        ? UiLanguage.T("核对完成。", "Verification complete.") : result;
                    LayoutRows();
                    Invalidate(true);
                }
            }
        }

        private async Task RunActionAsync(FlatButton source, Func<Task<string>> action)
        {
            if (busy || action == null) return;
            busy = true;
            SetButtonsEnabled(false);
            statusLabel.ForeColor = DashboardPalette.Warning;
            statusLabel.Text = UiLanguage.T("正在核对版本与来源…", "Checking version and provenance…");
            try
            {
                string result = await action();
                statusLabel.ForeColor = DashboardPalette.Muted;
                statusLabel.Text = string.IsNullOrWhiteSpace(result) ? UiLanguage.T("检查完成。", "Check complete.") : result;
            }
            catch (Exception ex)
            {
                statusLabel.ForeColor = DashboardPalette.Red;
                statusLabel.Text = UiLanguage.T("检查失败：", "Check failed: ") + ex.Message;
            }
            finally
            {
                busy = false;
                if (!IsDisposed)
                {
                    SetButtonsEnabled(true);
                    RefreshData();
                    LayoutRows();

                    Invalidate(true);
                }
            }
        }

        private void SetButtonsEnabled(bool enabled)
        {
            if (checkConsoleButton != null) checkConsoleButton.Enabled = enabled;
            if (checkEngineButton != null) checkEngineButton.Enabled = enabled;
            if (logButton != null) logButton.Enabled = enabled;
            if (recoveryZipButton != null) recoveryZipButton.Enabled = enabled;
            recoveryDownloadButton.Enabled = enabled && !OfflineMode.IsEnabled;
            if (recoveryCancelButton != null) recoveryCancelButton.Enabled = false;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            RefreshData();
            LayoutRows();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutRows();
        }

        protected override void OnUiScaleApplied()
        {
            base.OnUiScaleApplied();
            LayoutRows();
        }

        public void ApplyB3Theme()
        {
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            if (headerTitle != null) headerTitle.ForeColor = DashboardPalette.Ink;
            if (recoveryTitle != null) recoveryTitle.ForeColor = DashboardPalette.Ink;
            if (recoveryDetail != null) recoveryDetail.ForeColor = DashboardPalette.Muted;
            if (statusLabel != null) statusLabel.ForeColor = DashboardPalette.Muted;
            RefreshData();
            Invalidate(true);
        }

        private int L(float logical)
        {
            float scale = EffectiveScale > 0.05f ? EffectiveScale : 1f;
            return (int)Math.Round(logical * scale);
        }

        private void SetScrollHeight(int contentBottom)
        {
            int needed = contentBottom > ClientSize.Height ? contentBottom : 0;
            Size target = needed > 0 ? new Size(0, needed) : Size.Empty;
            if (AutoScrollMinSize != target) AutoScrollMinSize = target;
        }

        private void LayoutRows()
        {
            if (headerTitle == null || versionCard == null || statusLabel == null) return;
            int width = Math.Max(L(320), ClientSize.Width);
            int pad = IsHostedInWindow ? L(1) : L(20);
            int cardW = Math.Max(L(280), width - pad * 2);
            
            SuspendLayout();
            versionCard.SuspendLayout();
            try
            {
                headerTitle.SetBounds(pad, L(4), cardW, L(36));
                headerTitle.Visible = !IsHostedInWindow;
                int cardY = IsHostedInWindow ? L(2) : L(46);
                int innerPad = L(18);
                int step = L(50);
                int btnH = L(32);
                int btnW = Math.Min(L(198), cardW / 3);
                int btnX = cardW - btnW - innerPad;
                int captionW = L(120);
                int valueX = innerPad + captionW + L(8);
                int valueW = Math.Max(L(72), btnX - valueX - L(12));
                versionCard.SetBounds(pad, cardY, cardW, step * 3 + L(16));
                Control[] actions = { checkConsoleButton, checkEngineButton, logButton };
                Control[] captions = { consoleCaption, engineCaption, channelCaption };
                Control[] values = { consoleValue, engineValue, channelValue };
                for (int i = 0; i < actions.Length; i++)
                {
                    int y = L(8) + i * step;
                    captions[i].SetBounds(innerPad, y, captionW, step);
                    values[i].SetBounds(valueX, y, valueW, step);
                    actions[i].SetBounds(btnX, y + (step - btnH) / 2, btnW, btnH);
                }
                string statusText = statusLabel.Text ?? "";
                Size measured = UiText.Measure(statusText, statusLabel.Font,
                    new Size(Math.Max(L(80), cardW), int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix);
                int statusH = Math.Max(L(34), Math.Min(L(240), measured.Height + L(4)));
                statusLabel.SetBounds(pad, versionCard.Bottom + L(10), cardW, statusH);
                int recoveryTop = statusLabel.Bottom + L(10);
                if (recoveryCard.Visible)
                {
                    int recoveryH = L(202);
                    recoveryCard.SetBounds(pad, recoveryTop, cardW, recoveryH);
                    int rp = L(16);
                    int rW = Math.Max(L(200), cardW - rp * 2);
                    recoveryTitle.SetBounds(rp, L(10), rW, L(26));
                    recoveryDetail.SetBounds(rp, L(38), rW, L(78));
                    int rBtnY = L(122);
                    int rGap = L(8);
                    int cancelW = L(84);
                    int rBtnW = Math.Max(L(118), (rW - rGap * 2 - cancelW) / 2);
                    recoveryZipButton.SetBounds(rp, rBtnY, rBtnW, btnH);
                    recoveryDownloadButton.SetBounds(rp + rBtnW + rGap, rBtnY,
                        Math.Max(L(118), rW - rBtnW - cancelW - rGap * 2), btnH);
                    recoveryCancelButton.SetBounds(rp + rW - cancelW, rBtnY, cancelW, btnH);
                    recoveryCancelButton.Visible = true;
                    SetScrollHeight(recoveryCard.Bottom + L(18));
                }
                else
                {
                    SetScrollHeight(statusLabel.Bottom + L(16));
                }
            }
            finally
            {
                versionCard.ResumeLayout(false);
                ResumeLayout(false);
            }
            // ScrollableControl keeps its old virtual extent after child bounds change;
            // force a layout so a narrow page does not show a phantom horizontal scrollbar.
            PerformLayout();
        }
    }
}