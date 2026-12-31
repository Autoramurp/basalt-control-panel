using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Second tab of the "Network sharing" hosted page: Cloudflare Tunnel
    /// (Temporary URL / Custom domain) configuration, status, verification,
    /// credential management, and redacted diagnostics.
    /// Holds no process or network ownership; subscribes to CloudflareTunnelManager
    /// owned by ControlForm so tab switches and tray minimization never interrupt tunnels.
    /// </summary>
    internal sealed class CloudflareTunnelPage : UserControl
    {
        private readonly CloudflareTunnelManager manager;
        private readonly Func<bool> serviceAvailableProvider;
        private readonly Func<bool> serviceStandbyProvider;

        private readonly Label subtitleLabel;
        private readonly Label stateIndicatorLabel;

        private readonly Panel scrollHost;
        private readonly CardPanel configCard;
        private readonly B3InlineRadioRow providerRadio;
        private bool IsFunnel { get { return selectedMode == PublicTunnelMode.Funnel; } }
        private readonly Label modeLabel;
        private readonly B3InlineRadioRow modeRadio;
        private readonly Label quickNoticeLabel;

        private readonly Label domainLabel;
        private readonly SetupInput domainInput;
        private readonly Label domainReadOnlyLabel;
        private readonly Label domainErrorLabel;

        private readonly Label originLabel;
        private readonly Label originValueLabel;
        private readonly FlatButton copyOriginButton;

        private readonly Label tokenLabel;
        private readonly SetupInput tokenInput;
        private readonly ChoiceCheck rememberTokenCheck;
        private readonly FlatButton clearTokenButton;
        private readonly Label tokenStateLabel;
        private readonly FlatButton changeTokenButton;
        private readonly Label tokenErrorLabel;

        private readonly CardPanel endpointCard;
        private readonly Label apiUrlLabel;
        private readonly Label apiUrlValueLabel;
        private readonly FlatButton copyApiUrlButton;

        private readonly Label apiKeyLabel;
        private readonly Label apiKeyValueLabel;
        private readonly FlatButton toggleKeyButton;
        private readonly FlatButton copyKeyButton;
        private readonly FlatButton resetKeyButton;

        private readonly Label kaeloLabel;
        private readonly FlatButton pairKaelo;
        private readonly Label[] phones = new Label[8];
        private readonly FlatButton[] revoke = new FlatButton[8];
        private int phoneCount;
        private readonly Label modelLabel;
        private readonly Label modelValueLabel;

        private readonly Label alertLabel;

        private readonly FlatButton diagnosticsButton;
        private readonly FlatButton connectorButton;
        private readonly Label feedbackLabel;
        private readonly FlatButton replaceAddressButton;
        private readonly FlatButton actionButton;
        private readonly ToolTip tip;

        private PublicTunnelMode selectedMode = PublicTunnelMode.Quick;
        private string currentModelName = "";
        private bool apiKeyRevealed;
        private bool setupCompleted;
        private bool connectorFound;
        private string fullApiUrlForCopy = "";
        private string fullOriginUrlForCopy = "";
        private bool syncingUi;
        private int lastLayoutWidth;
        private int lastLayoutHeight;
        private float lastScale = 1f;
        private bool subscribed;

        internal PublicTunnelMode SelectedMode { get { return selectedMode; } }
        internal string ActionButtonText { get { return actionButton.Text; } }
        internal bool ActionButtonEnabled { get { return actionButton.Enabled; } }
        internal bool CopyApiUrlEnabled { get { return copyApiUrlButton.Enabled; } }
        internal string ApiUrlDisplayText { get { return apiUrlValueLabel.Text; } }
        internal string StateDisplayText { get { return stateIndicatorLabel.Text; } }
        internal string DomainInputText
        {
            get { return domainInput.Text; }
            set { domainInput.Text = value ?? ""; }
        }
        internal string TokenInputText
        {
            get { return tokenInput.Text; }
            set { tokenInput.Text = value ?? ""; }
        }
        internal bool RememberTokenChecked
        {
            get { return rememberTokenCheck.Checked; }
            set { rememberTokenCheck.Checked = value; }
        }
        internal bool DomainRowVisible { get { return domainLabel.Visible; } }
        internal bool OriginRowVisible { get { return originLabel.Visible; } }
        internal bool TokenRowVisible { get { return tokenLabel.Visible; } }
        internal bool QuickNoticeVisible { get { return quickNoticeLabel.Visible; } }

        internal CloudflareTunnelPage(
            CloudflareTunnelManager manager,
            Func<bool> serviceAvailableProvider,
            Func<bool> serviceStandbyProvider,
            string initialModelName)
        {
            if (manager == null) throw new ArgumentNullException("manager");
            this.manager = manager;
            this.serviceAvailableProvider = serviceAvailableProvider ?? (() => false);
            this.serviceStandbyProvider = serviceStandbyProvider ?? (() => false);
            currentModelName = string.IsNullOrWhiteSpace(initialModelName) ? "" : initialModelName.Trim();

            SetStyle(ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.UserPaint, true);
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            DoubleBuffered = true;

            tip = new ToolTip();
            B3Visuals.ApplyHoverDelay(tip);

            subtitleLabel = CreateLabel(12.2f, FontStyle.Regular, DashboardPalette.Muted);
            Controls.Add(subtitleLabel);

            stateIndicatorLabel = CreateLabel(12.2f, FontStyle.Bold, DashboardPalette.Muted);
            stateIndicatorLabel.TextAlign = ContentAlignment.MiddleRight;
            Controls.Add(stateIndicatorLabel);

            scrollHost = new TransparentScrollPanel();
            scrollHost.AutoScroll = true;
            Controls.Add(scrollHost);

            // Card 1: Connection configuration
            configCard = new CardPanel();
            configCard.BackColor = DashboardPalette.CardBack;
            configCard.B3Style = true;
            configCard.Radius = 9;
            scrollHost.Controls.Add(configCard);

            providerRadio = new B3InlineRadioRow("Cloudflare", "Tailscale Funnel");
            Controls.Add(providerRadio);
            modeLabel = CreateRowLabel();
            configCard.Controls.Add(modeLabel);

            modeRadio = new B3InlineRadioRow(
                UiLanguage.T("临时地址", "Temporary URL"),
                UiLanguage.T("自有域名", "Custom domain"));
            EventHandler selectionChanged = delegate
            {
                if (syncingUi) return;
                setupCompleted = false;
                selectedMode = providerRadio.SelectedIndex == 1 ? PublicTunnelMode.Funnel : modeRadio.SelectedIndex == 1
                    ? PublicTunnelMode.CustomDomain
                    : PublicTunnelMode.Quick;
                ClearInlineFieldErrors();
                manager.SaveModeAndDomain(selectedMode, domainInput.Text);
                RefreshFromManager();
                Relayout();
            };
            providerRadio.SelectedIndexChanged += selectionChanged;
            modeRadio.SelectedIndexChanged += selectionChanged;
            configCard.Controls.Add(modeRadio);

            quickNoticeLabel = CreateLabel(11.5f, FontStyle.Regular, DashboardPalette.Muted);
            quickNoticeLabel.AutoEllipsis = false;
            configCard.Controls.Add(quickNoticeLabel);

            domainLabel = CreateRowLabel();
            configCard.Controls.Add(domainLabel);

            domainInput = new SetupInput();
            domainInput.MaxLength = 253;
            domainInput.TextChanged += delegate
            {
                if (syncingUi) return;
                domainErrorLabel.Text = "";
                domainErrorLabel.Visible = false;
                UpdateEndpointDisplay(manager.StatusSnapshot(), manager.SettingsSnapshot());
                Relayout();
            };
            configCard.Controls.Add(domainInput);

            domainReadOnlyLabel = CreateMonoValueLabel();
            domainReadOnlyLabel.Visible = false;
            configCard.Controls.Add(domainReadOnlyLabel);

            domainErrorLabel = CreateLabel(11f, FontStyle.Regular, DashboardPalette.Red);
            domainErrorLabel.Visible = false;
            configCard.Controls.Add(domainErrorLabel);

            originLabel = CreateRowLabel();
            configCard.Controls.Add(originLabel);

            originValueLabel = CreateMonoValueLabel();
            configCard.Controls.Add(originValueLabel);

            copyOriginButton = CreateSmallButton();
            copyOriginButton.Click += delegate
            {
                CopyToClipboard(fullOriginUrlForCopy, "本机回源地址已复制", "Local origin URL copied");
            };
            configCard.Controls.Add(copyOriginButton);

            tokenLabel = CreateRowLabel();
            configCard.Controls.Add(tokenLabel);

            tokenInput = new SetupInput();
            tokenInput.MaxLength = 4096;
            tokenInput.UseSystemPasswordChar = true;
            tokenInput.TextChanged += delegate
            {
                if (syncingUi) return;
                tokenErrorLabel.Text = "";
                tokenErrorLabel.Visible = false;
                Relayout();
            };
            configCard.Controls.Add(tokenInput);

            rememberTokenCheck = new ChoiceCheck(UiLanguage.T("记住凭据", "Remember"));
            rememberTokenCheck.BackColor = Color.Transparent;
            rememberTokenCheck.Checked = false;
            configCard.Controls.Add(rememberTokenCheck);

            clearTokenButton = CreateSmallButton();
            clearTokenButton.Click += delegate
            {
                manager.ClearRememberedToken();
                tokenInput.ClearText();
                rememberTokenCheck.Checked = false;
                ShowFeedback(UiLanguage.T("已清除记住的隧道凭据", "Saved tunnel token cleared"), DashboardPalette.Muted);
                RefreshFromManager();
                Relayout();
            };
            configCard.Controls.Add(clearTokenButton);

            tokenStateLabel = CreateLabel(12f, FontStyle.Regular, DashboardPalette.Text);
            tokenStateLabel.Visible = false;
            configCard.Controls.Add(tokenStateLabel);

            changeTokenButton = CreateSmallButton();
            changeTokenButton.Visible = false;
            changeTokenButton.Click += delegate
            {
                ShowFeedback(UiLanguage.T("更换配置前请先断开隧道", "Disconnect the tunnel before changing configuration"),
                    DashboardPalette.Warning);
            };
            configCard.Controls.Add(changeTokenButton);

            tokenErrorLabel = CreateLabel(11f, FontStyle.Regular, DashboardPalette.Red);
            tokenErrorLabel.Visible = false;
            configCard.Controls.Add(tokenErrorLabel);

            // Card 2: Public API endpoint & credentials
            endpointCard = new CardPanel();
            endpointCard.BackColor = DashboardPalette.CardBack;
            endpointCard.B3Style = true;
            endpointCard.Radius = 9;
            scrollHost.Controls.Add(endpointCard);

            apiUrlLabel = CreateRowLabel();
            endpointCard.Controls.Add(apiUrlLabel);

            apiUrlValueLabel = CreateMonoValueLabel();
            endpointCard.Controls.Add(apiUrlValueLabel);

            copyApiUrlButton = CreateSmallButton();
            copyApiUrlButton.Click += delegate
            {
                CopyToClipboard(fullApiUrlForCopy, "API 地址已复制", "API URL copied");
            };
            endpointCard.Controls.Add(copyApiUrlButton);

            apiKeyLabel = CreateRowLabel();
            endpointCard.Controls.Add(apiKeyLabel);

            apiKeyValueLabel = CreateMonoValueLabel();
            endpointCard.Controls.Add(apiKeyValueLabel);

            toggleKeyButton = CreateSmallButton();
            toggleKeyButton.Click += delegate
            {
                apiKeyRevealed = !apiKeyRevealed;
                UpdateEndpointDisplay(manager.StatusSnapshot(), manager.SettingsSnapshot());
            };
            endpointCard.Controls.Add(toggleKeyButton);

            copyKeyButton = CreateSmallButton();
            copyKeyButton.Click += delegate
            {
                PublicShareSettingsSnapshot cfg = manager.SettingsSnapshot();
                if (!cfg.ApiKeyDecryptFailed && !string.IsNullOrWhiteSpace(cfg.PublicApiKey))
                {
                    CopyToClipboard(cfg.PublicApiKey, "公网 API Key 已复制", "Public API key copied");
                }
            };
            endpointCard.Controls.Add(copyKeyButton);

            resetKeyButton = CreateSmallButton();
            resetKeyButton.Click += delegate { OnResetPublicKeyClicked(); };
            endpointCard.Controls.Add(resetKeyButton);

            modelLabel = CreateRowLabel();
            endpointCard.Controls.Add(modelLabel);

            modelValueLabel = CreateLabel(12f, FontStyle.Regular, DashboardPalette.Text);
            modelValueLabel.AutoEllipsis = true;
            endpointCard.Controls.Add(modelValueLabel);
            kaeloLabel = CreateRowLabel();
            endpointCard.Controls.Add(kaeloLabel);
            pairKaelo = CreateSmallButton();
            pairKaelo.Click += delegate
            {
                string uri = manager.InviteKaelo();
                if (uri == null) { RefreshFromManager(); return; }
                try
                {
                    using (var dlg = new KaeloTunnelDialog(manager, uri))
                        if (dlg.ShowDialog(UiPrompt.TopOwner(this)) == DialogResult.OK)
                            ShowFeedback(UiLanguage.T("已授权 Kaelo", "Kaelo approved"), DashboardPalette.Green);
                }
                finally { manager.Kaelo.Cancel(); RefreshFromManager(); Relayout(); }
            };
            endpointCard.Controls.Add(pairKaelo);
            for (int i = 0; i < phones.Length; i++)
            {
                phones[i] = CreateRowLabel();
                phones[i].AutoEllipsis = true;
                endpointCard.Controls.Add(phones[i]);
                revoke[i] = CreateSmallButton();
                revoke[i].Click += RevokeKaelo;
                endpointCard.Controls.Add(revoke[i]);
            }

            alertLabel = CreateLabel(11.5f, FontStyle.Regular, DashboardPalette.Red);
            alertLabel.Visible = false;
            scrollHost.Controls.Add(alertLabel);

            // Pinned footer bar
            diagnosticsButton = CreateFooterButton(false);
            diagnosticsButton.Click += delegate { ShowDiagnosticsDialog(); };
            Controls.Add(diagnosticsButton);
            connectorButton = CreateFooterButton(false);
            connectorButton.Click += delegate
            {
                if (!IsFunnel) { OpenConnector(false); return; }
                string link = manager.FunnelApprovalUrl;
                if (link.Length == 0) link = "https://tailscale.com/docs/features/tailscale-funnel";
                OpenFunnelLink(link);
            };
            Controls.Add(connectorButton);

            feedbackLabel = CreateLabel(11.5f, FontStyle.Regular, DashboardPalette.Muted);
            feedbackLabel.AutoEllipsis = true;
            Controls.Add(feedbackLabel);

            replaceAddressButton = CreateFooterButton(false);
            replaceAddressButton.Click += async delegate { await manager.ReplaceQuickAddressAsync(); };
            Controls.Add(replaceAddressButton);
            actionButton = CreateFooterButton(true);
            actionButton.Click += delegate { OnPrimaryActionClicked(); };
            Controls.Add(actionButton);

            // Load initial saved settings without triggering network or auto-connect.
            PublicShareSettingsSnapshot initialCfg = manager.SettingsSnapshot();
            syncingUi = true;
            try
            {
                selectedMode = initialCfg.Mode;
                providerRadio.SetSelected(IsFunnel ? 1 : 0, false);
                modeRadio.SetSelected(selectedMode == PublicTunnelMode.CustomDomain ? 1 : 0, false);
                domainInput.Text = initialCfg.CustomDomain ?? "";
                rememberTokenCheck.Checked = initialCfg.RememberTunnelToken;
            }
            finally
            {
                syncingUi = false;
            }

            connectorFound = CloudflareConnectorInstaller.HasCandidate();
            ApplyLanguageText();
            SubscribeManager();
            RefreshFromManager();
        }

        internal void SetModeForTests(PublicTunnelMode mode)
        {
            providerRadio.SetSelected(mode == PublicTunnelMode.Funnel ? 1 : 0, true);
            modeRadio.SetSelected(mode == PublicTunnelMode.CustomDomain ? 1 : 0, true);
        }

        internal void SyncExternalContext(bool serviceRunningOrStandby, bool isStandby, string modelName)
        {
            if (IsDisposed) return;
            string nextModel = !serviceRunningOrStandby || string.IsNullOrWhiteSpace(modelName) ? "" : modelName.Trim();
            if (!string.Equals(currentModelName, nextModel, StringComparison.Ordinal))
            {
                currentModelName = nextModel;
            }
            manager.UpdateModelStandby(isStandby);
            RefreshFromManager();
            Relayout();
        }

        internal void ApplyLanguage()
        {
            if (IsDisposed) return;
            ApplyLanguageText();
            RefreshFromManager();
            Relayout();
        }

        internal void ApplyB3Theme()
        {
            if (IsDisposed) return;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            configCard.BackColor = DashboardPalette.CardBack;
            endpointCard.BackColor = DashboardPalette.CardBack;

            Label[] rowLabels = { modeLabel, domainLabel, originLabel, tokenLabel, apiUrlLabel, apiKeyLabel, modelLabel };
            for (int i = 0; i < rowLabels.Length; i++) rowLabels[i].ForeColor = DashboardPalette.Muted;

            subtitleLabel.ForeColor = DashboardPalette.Muted;
            quickNoticeLabel.ForeColor = DashboardPalette.Muted;
            domainReadOnlyLabel.ForeColor = DashboardPalette.Ink;
            originValueLabel.ForeColor = DashboardPalette.Text;
            tokenStateLabel.ForeColor = DashboardPalette.Text;
            modelValueLabel.ForeColor = DashboardPalette.Text;
            kaeloLabel.ForeColor = DashboardPalette.Muted;
            pairKaelo.FinishPalette();
            foreach (var b in revoke) b.FinishPalette();
            domainErrorLabel.ForeColor = DashboardPalette.Red;
            tokenErrorLabel.ForeColor = DashboardPalette.Red;

            domainInput.ApplyB3Theme();
            tokenInput.ApplyB3Theme();
            rememberTokenCheck.ForeColor = DashboardPalette.Text;
            rememberTokenCheck.Invalidate();
            providerRadio.Invalidate();
            modeRadio.Invalidate();

            FlatButton[] buttons =
            {
                copyOriginButton, clearTokenButton, changeTokenButton,
                copyApiUrlButton, toggleKeyButton, copyKeyButton, resetKeyButton,
                diagnosticsButton, connectorButton, replaceAddressButton, actionButton
            };
            for (int i = 0; i < buttons.Length; i++)
            {
                buttons[i].FinishPalette();
                buttons[i].Invalidate();
            }

            RefreshFromManager();
            UiTheme.ApplyNativeScrollbarTheme(scrollHost);
            Invalidate(true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            B3Backdrop.PaintSurface(e.Graphics, this, DashboardPalette.WorkspaceBack);
        }

        private void SubscribeManager()
        {
            if (subscribed) return;
            subscribed = true;
            manager.StateChanged += OnManagerStateChanged;
        }

        private void OnManagerStateChanged(CloudflareTunnelStatusSnapshot snapshot)
        {
            if (IsDisposed) return;
            Action apply = delegate
            {
                if (IsDisposed) return;
                RefreshFromManager();
                Relayout();
            };
            if (IsHandleCreated && InvokeRequired)
            {
                try { BeginInvoke(apply); } catch { }
            }
            else if (!InvokeRequired)
            {
                apply();
            }
        }

        private void ApplyLanguageText()
        {
            subtitleLabel.Text = UiLanguage.T("服务商", "Provider");
            modeLabel.Text = UiLanguage.T("地址类型", "URL mode");
            modeRadio.SetLabels(
                UiLanguage.T("临时地址", "Temporary URL"),
                UiLanguage.T("自有域名", "Custom domain"));
            quickNoticeLabel.Text = UiLanguage.T(
                "临时地址不支持流式输出，请在客户端关闭流式输出",
                "Temporary URLs do not support streaming. Disable streaming in your client.");
            domainLabel.Text = UiLanguage.T("域名", "Domain");
            domainInput.SetPlaceholder("ai.example.com");
            originLabel.Text = UiLanguage.T("本机回源地址", "Local origin");
            copyOriginButton.Text = UiLanguage.T("复制", "Copy");
            tokenLabel.Text = UiLanguage.T("隧道凭据", "Tunnel token");
            rememberTokenCheck.Text = UiLanguage.T("记住凭据", "Remember");
            clearTokenButton.Text = UiLanguage.T("清除", "Clear");
            changeTokenButton.Text = UiLanguage.T("更换", "Change");
            apiUrlLabel.Text = UiLanguage.T("API 地址", "API URL");
            copyApiUrlButton.Text = UiLanguage.T("复制", "Copy");
            apiKeyLabel.Text = UiLanguage.T("公网 API Key", "Public API Key");
            copyKeyButton.Text = UiLanguage.T("复制", "Copy");
            resetKeyButton.Text = UiLanguage.T("重置", "Reset");
            modelLabel.Text = UiLanguage.T("当前模型", "Current model");
            diagnosticsButton.Text = UiLanguage.T("连接诊断", "Diagnostics");
            replaceAddressButton.Text = UiLanguage.T("更换地址", "New URL");
            connectorButton.Text = UiLanguage.T("连接器管理", "Connector");
        }

        private void RefreshFromManager()
        {
            if (IsDisposed) return;
            CloudflareTunnelStatusSnapshot st = manager.StatusSnapshot();
            PublicShareSettingsSnapshot cfg = manager.SettingsSnapshot();
            CloudflarePlatformSupport platform = CloudflareConnectorInstaller.CheckPlatformSupport();
            bool serviceAvailable = SafeCheck(serviceAvailableProvider);
            bool isTransitioning = manager.IsTransitioning;
            bool isConnected = st.State == CloudflareTunnelState.Connected;
            bool isLocked = isConnected || isTransitioning;
            bool needsSetup = !IsFunnel && !isLocked && (!connectorFound || string.IsNullOrWhiteSpace(cfg.PublicApiKey));

            // Keep mode in sync while active; otherwise reflect user's local selection.
            if (isLocked && selectedMode != st.ActiveMode)
            {
                syncingUi = true;
                try
                {
                    selectedMode = st.ActiveMode;
                    providerRadio.SetSelected(IsFunnel ? 1 : 0, false);
                    modeRadio.SetSelected(selectedMode == PublicTunnelMode.CustomDomain ? 1 : 0, false);
                }
                finally { syncingUi = false; }
            }

            // Status indicator (top right)
            string stateText = CloudflareTunnelManager.StateLabel(st.State, st.ModelStandby);
            replaceAddressButton.Visible = st.BackgroundChecking;
            if (st.State == CloudflareTunnelState.Verifying && st.ActiveMode == PublicTunnelMode.Quick)
                stateText = st.BackgroundChecking ? UiLanguage.T("公网暂不可用", "Access pending")
                    : UiLanguage.T("隧道已连接", "Tunnel connected");
            if (st.PausedForRestart)
            {
                stateText = UiLanguage.T("重启暂停中", "Paused for restart");
            }
            string dot = isConnected ? "● " : (isTransitioning ? "● " : (st.State == CloudflareTunnelState.Failed ? "● " : "○ "));
            stateIndicatorLabel.Text = dot + stateText;
            stateIndicatorLabel.ForeColor = isConnected
                ? DashboardPalette.Green
                : (isTransitioning
                    ? DashboardPalette.Warning
                    : (st.State == CloudflareTunnelState.Failed ? DashboardPalette.Red : DashboardPalette.Muted));

            bool isCustom = selectedMode == PublicTunnelMode.CustomDomain;
            providerRadio.Enabled = !isLocked;
            modeLabel.Visible = modeRadio.Visible = !IsFunnel;
            modeRadio.Enabled = !isLocked && platform.Supported;
            bool installed = IsFunnel && System.IO.File.Exists(CloudflareTunnelManager.FunnelPath);
            connectorButton.Text = !IsFunnel ? UiLanguage.T("连接器管理", "Connector") :
                manager.FunnelApprovalUrl.Length > 0 ? UiLanguage.T("授权 Funnel", "Authorize") :
                UiLanguage.T("使用说明", "Guide");
            quickNoticeLabel.Text = IsFunnel
                ? UiLanguage.T("仅在本机安装并登录 Tailscale，按提示授权 Funnel。其他设备可通过 API 地址和公网 API Key 访问，无需安装 Tailscale。",
                    "Install Tailscale on this PC, sign in and authorize Funnel. Other devices only need the API URL and public API key.")
                : UiLanguage.T("临时地址不支持流式输出，请在客户端关闭流式输出",
                    "Temporary URLs do not support streaming. Disable streaming in your client.");

            quickNoticeLabel.Visible = !isCustom;

            // Custom domain fields
            domainLabel.Visible = isCustom;
            domainInput.Visible = isCustom && !isConnected;
            domainInput.Enabled = !isLocked && platform.Supported;
            domainReadOnlyLabel.Visible = isCustom && isConnected;
            domainReadOnlyLabel.Text = !string.IsNullOrWhiteSpace(st.PublicHost)
                ? st.PublicHost
                : (domainInput.Text ?? "").Trim();

            fullOriginUrlForCopy = "http://127.0.0.1:" + cfg.CustomOriginPort.ToString(CultureInfo.InvariantCulture);
            originLabel.Visible = isCustom;
            originValueLabel.Visible = isCustom;
            originValueLabel.Text = fullOriginUrlForCopy;
            copyOriginButton.Visible = isCustom;
            copyOriginButton.Enabled = isCustom;

            tokenLabel.Visible = isCustom;
            if (isConnected)
            {
                // Clear plaintext from input once connected; only show credential status.
                if (tokenInput.Text.Length > 0)
                {
                    syncingUi = true;
                    try { tokenInput.ClearText(); }
                    finally { syncingUi = false; }
                }
                tokenInput.Visible = false;
                rememberTokenCheck.Visible = false;
                clearTokenButton.Visible = false;
                tokenStateLabel.Visible = isCustom;
                tokenStateLabel.Text = cfg.RememberTunnelToken && cfg.HasSavedTunnelToken
                    ? UiLanguage.T("已加密记住 · 本次连接有效", "Saved encrypted · active")
                    : UiLanguage.T("本次连接有效", "Active for this session");
                changeTokenButton.Visible = isCustom;
                changeTokenButton.Enabled = false;
                tip.SetToolTip(changeTokenButton, UiLanguage.T("更换配置前请先断开隧道", "Disconnect before changing"));
            }
            else
            {
                tokenInput.Visible = isCustom;
                tokenInput.Enabled = !isLocked && platform.Supported;
                tokenInput.SetPlaceholder(cfg.HasSavedTunnelToken
                    ? UiLanguage.T("已保存凭据（留空沿用或输入新 Token）", "Token saved (leave blank to reuse)")
                    : UiLanguage.T("粘贴 Cloudflare Tunnel Token", "Paste Cloudflare Tunnel Token"));
                rememberTokenCheck.Visible = isCustom;
                rememberTokenCheck.Enabled = !isLocked && platform.Supported;
                clearTokenButton.Visible = isCustom && (cfg.HasSavedTunnelToken || cfg.TokenDecryptFailed);
                clearTokenButton.Enabled = !isLocked;
                tokenStateLabel.Visible = false;
                changeTokenButton.Visible = false;
            }

            if (cfg.TokenDecryptFailed && isCustom && string.IsNullOrEmpty(tokenErrorLabel.Text))
            {
                tokenErrorLabel.Text = cfg.TokenWarning;
                tokenErrorLabel.Visible = true;
            }
            else if (!isCustom)
            {
                domainErrorLabel.Visible = false;
                tokenErrorLabel.Visible = false;
            }

            UpdateEndpointDisplay(st, cfg);

            // Inline alert banner text (concise, actionable, no heavy decoration)
            string alert = "";
            Color alertColor = DashboardPalette.Red;
            if (!IsFunnel && !platform.Supported)
            {
                alert = platform.Reason;
                alertColor = DashboardPalette.Warning;
            }
            else if (OfflineMode.IsEnabled)
            {
                alert = UiLanguage.T(
                    "已开启离线模式，公网隧道已禁用。关闭离线模式后可连接。",
                    "Offline mode is enabled; Public tunnels are unavailable until offline mode is turned off.");
                alertColor = DashboardPalette.Warning;
            }
            else if (cfg.ApiKeyDecryptFailed)
            {
                alert = cfg.ApiKeyWarning;
                alertColor = DashboardPalette.Red;
            }
            else if (needsSetup)
            {
                alert = UiLanguage.T("自动检查本机连接器，缺少时从官方下载安装，并配置公网 API Key。此步骤不会开放公网访问。",
                    "Check for a local connector, install the official release if needed and set up the API key. Public access stays off.");
                alertColor = DashboardPalette.Muted;
            }
            else if (setupCompleted && !isLocked)
            {
                alert = isCustom ? UiLanguage.T("连接器和密钥已就绪。请确认域名和 Tunnel Token，再连接隧道。", "Connector and key ready. Check the domain and Tunnel Token before connecting.")
                    : UiLanguage.T("连接器和密钥已就绪。点击「连接隧道」申请临时地址。", "Connector and key ready. Connect to request a temporary address.");
                alertColor = DashboardPalette.Green;
            }
            else if (st.State == CloudflareTunnelState.Failed && !string.IsNullOrWhiteSpace(st.LastError))
            {
                alert = st.LastError;
                alertColor = DashboardPalette.Red;
            }
            else if (isTransitioning && !string.IsNullOrWhiteSpace(st.StageDetail))
            {
                alert = st.StageDetail;
                alertColor = DashboardPalette.Warning;
            }
            else if (isConnected && st.UrlRebuiltNotice && !isCustom)
            {
                alert = UiLanguage.T(
                    "临时地址已重建并变更，请在客户端重新复制当前 API 地址。",
                    "Temporary URL changed after reconnect; copy the updated API URL into your client.");
                alertColor = DashboardPalette.Warning;
            }
            else if (isConnected && st.ModelStandby)
            {
                alert = UiLanguage.T(
                    "模型当前处于休眠待命，合法公网请求会自动唤醒；若加载较慢导致超时，请先在本机唤醒模型后重试。",
                    "Model is on standby. Valid public requests wake it automatically; if cold load times out, wake the model on this PC and retry.");
                alertColor = DashboardPalette.Muted;
            }
            else if (!serviceAvailable && !isTransitioning)
            {
                alert = isConnected
                    ? UiLanguage.T("隧道已连接。可先在客户端填写 API 地址和公网 API Key，启动模型后即可调用。", "Tunnel connected. Configure your client with the API URL and public API key. Start the model to send requests.")
                    : UiLanguage.T("可先连接隧道并配置客户端，启动模型后即可调用 API。", "Connect the tunnel and configure your client now. Start the model to use the API.");
                alertColor = DashboardPalette.Muted;
            }

            alertLabel.Visible = alert.Length > 0;
            alertLabel.Text = alert;
            alertLabel.ForeColor = alertColor;

            // Single primary action button (bottom right)
            if (st.State == CloudflareTunnelState.Disconnecting)
            {
                actionButton.B3Variant = B3ButtonVariant.Secondary;
                actionButton.Text = UiLanguage.T("正在断开…", "Disconnecting…");
                actionButton.Enabled = false;
            }
            else if (isConnected || st.BackgroundChecking)
            {
                actionButton.B3Variant = B3ButtonVariant.Secondary;
                actionButton.Text = UiLanguage.T("断开隧道", "Disconnect");
                actionButton.Enabled = true;
            }
            else if (isTransitioning)
            {
                actionButton.B3Variant = B3ButtonVariant.Secondary;
                actionButton.Text = UiLanguage.T("取消连接", "Cancel");
                actionButton.Enabled = true;
            }
            else
            {
                actionButton.B3Variant = B3ButtonVariant.Primary;
                actionButton.Text = IsFunnel && !installed ? UiLanguage.T("下载 Tailscale", "Get Tailscale") : needsSetup ? UiLanguage.T("一键安装配置", "Auto setup") : UiLanguage.T("连接隧道", "Connect tunnel");
                actionButton.Enabled = (IsFunnel || platform.Supported) && !OfflineMode.IsEnabled &&
                    !cfg.ApiKeyDecryptFailed;
            }
            actionButton.FinishPalette();
            actionButton.Invalidate();
        }

        private void UpdateEndpointDisplay(CloudflareTunnelStatusSnapshot st, PublicShareSettingsSnapshot cfg)
        {
            bool isConnected = st.State == CloudflareTunnelState.Connected;
            bool isCustom = selectedMode == PublicTunnelMode.CustomDomain;

            if (!isCustom)
            {
                if (isConnected && !string.IsNullOrWhiteSpace(st.PublicApiUrl))
                {
                    fullApiUrlForCopy = st.PublicApiUrl;
                    apiUrlValueLabel.Text = MiddleEllipsis(st.PublicApiUrl, 48);
                    apiUrlValueLabel.ForeColor = DashboardPalette.Ink;
                    copyApiUrlButton.Enabled = true;
                    tip.SetToolTip(apiUrlValueLabel, st.PublicApiUrl);
                }
                else
                {
                    fullApiUrlForCopy = "";
                    bool pending = st.Registered && st.State == CloudflareTunnelState.Verifying &&
                        st.ActiveMode == PublicTunnelMode.Quick && !string.IsNullOrEmpty(st.PublicHost);
                    string preview = pending ? "https://" + st.PublicHost + "/v1" : "";
                    apiUrlValueLabel.Text = pending ? MiddleEllipsis(preview, 48) : UiLanguage.T("连接后生成", "Generated on connect");
                    apiUrlValueLabel.ForeColor = pending ? DashboardPalette.Warning : DashboardPalette.Muted;
                    copyApiUrlButton.Enabled = false;
                    tip.SetToolTip(apiUrlValueLabel, pending ? preview + Environment.NewLine +
                        UiLanguage.T("验证通过后可复制 API 地址，也可用 Kaelo 扫码配对。", "Once verified, copy the API URL or pair with Kaelo.") : "");
                }
            }
            else
            {
                string rawDomain = isConnected && !string.IsNullOrWhiteSpace(st.PublicHost)
                    ? st.PublicHost
                    : (domainInput.Text ?? "").Trim();
                string normalizedDomain;
                string ignored;
                bool validDomain = PublicShareCredentials.ValidateCustomDomain(rawDomain, out normalizedDomain, out ignored);
                if (validDomain)
                {
                    string url = "https://" + normalizedDomain + "/v1";
                    fullApiUrlForCopy = url;
                    string shown = MiddleEllipsis(url, 44);
                    apiUrlValueLabel.Text = isConnected
                        ? shown
                        : shown + UiLanguage.T("  · 离线", "  · Offline");
                    apiUrlValueLabel.ForeColor = isConnected ? DashboardPalette.Ink : DashboardPalette.Muted;
                    copyApiUrlButton.Enabled = true;
                    tip.SetToolTip(apiUrlValueLabel, url);
                }
                else
                {
                    fullApiUrlForCopy = "";
                    apiUrlValueLabel.Text = UiLanguage.T("填写域名后显示", "Enter domain above");
                    apiUrlValueLabel.ForeColor = DashboardPalette.Muted;
                    copyApiUrlButton.Enabled = false;
                    tip.SetToolTip(apiUrlValueLabel, "");
                }
            }

            if (cfg.ApiKeyDecryptFailed)
            {
                apiKeyValueLabel.Text = UiLanguage.T("密钥解密失败，请重置", "Decrypt failed; reset required");
                apiKeyValueLabel.ForeColor = DashboardPalette.Red;
                toggleKeyButton.Enabled = false;
                copyKeyButton.Enabled = false;
                tip.SetToolTip(apiKeyValueLabel, "");
            }
            else if (string.IsNullOrWhiteSpace(cfg.PublicApiKey))
            {
                apiKeyValueLabel.Text = UiLanguage.T("配置时自动生成", "Generated during setup");
                apiKeyValueLabel.ForeColor = DashboardPalette.Muted;
                toggleKeyButton.Enabled = false;
                copyKeyButton.Enabled = false;
                tip.SetToolTip(apiKeyValueLabel, "");
            }
            else
            {
                apiKeyValueLabel.Text = apiKeyRevealed
                    ? MiddleEllipsis(cfg.PublicApiKey, 36)
                    : "••••••••••••••••••••";
                apiKeyValueLabel.ForeColor = DashboardPalette.Ink;
                toggleKeyButton.Enabled = true;
                copyKeyButton.Enabled = true;
                tip.SetToolTip(apiKeyValueLabel, apiKeyRevealed ? cfg.PublicApiKey : "");
            }
            toggleKeyButton.Text = apiKeyRevealed
                ? UiLanguage.T("隐藏", "Hide")
                : UiLanguage.T("显示", "Show");

            string modelDisplay = string.IsNullOrWhiteSpace(currentModelName)
                ? UiLanguage.T("未加载模型", "No model loaded")
                : currentModelName;
            modelValueLabel.Text = modelDisplay;
            modelValueLabel.ForeColor = string.IsNullOrWhiteSpace(currentModelName)
                ? DashboardPalette.Muted
                : DashboardPalette.Text;
            tip.SetToolTip(modelValueLabel, currentModelName);
            bool ready = manager.CanPairKaelo();
            var rows = manager.Kaelo.Rows(ready);
            phoneCount = rows.Count;
            kaeloLabel.Text = "Kaelo" + (phoneCount == 0 ? "" : " · " + phoneCount);
            pairKaelo.Text = UiLanguage.T("扫码连接", "Pair via QR");
            pairKaelo.Enabled = ready && phoneCount < phones.Length;
            tip.SetToolTip(pairKaelo, !ready ? UiLanguage.T("隧道验证成功后可扫码", "Verify the tunnel first") :
                phoneCount >= phones.Length ? UiLanguage.T("已达 8 台，请先撤销一台", "Revoke a device first (limit 8)") :
                UiLanguage.T("使用 Kaelo 扫码并在电脑确认", "Scan in Kaelo and confirm here"));
            for (int i = 0; i < phones.Length; i++)
            {
                phones[i].Visible = revoke[i].Visible = i < phoneCount;
                if (i >= phoneCount) continue;
                phones[i].Text = rows[i].Value;
                phones[i].ForeColor = DashboardPalette.Text;
                tip.SetToolTip(phones[i], rows[i].Value + " · " + rows[i].Key);
                revoke[i].Tag = rows[i].Key;
                revoke[i].Text = UiLanguage.T("撤销", "Revoke");
                revoke[i].AccessibleName = revoke[i].Text + " " + rows[i].Value;
            }
        }

        private void RevokeKaelo(object sender, EventArgs e)
        {
            string id = (string)((Control)sender).Tag;
            if (UiPrompt.Show(UiPrompt.TopOwner(this),
                UiLanguage.T("撤销此 Kaelo 设备的隧道访问权限并中断其当前请求？", "Revoke tunnel access and interrupt this device's requests?"),
                "Kaelo · " + id.Substring(0, 8), MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (!manager.Kaelo.Revoke(id))
                ShowFeedback(UiLanguage.T("撤销失败，请检查配置目录", "Could not save revocation"), DashboardPalette.Red);
            RefreshFromManager();
            Relayout();
        }

        private void OpenFunnelLink(string link)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link) { UseShellExecute = true }); }
            catch { ShowFeedback(UiLanguage.T("无法打开浏览器", "Cannot open browser"), DashboardPalette.Red); }
        }

        private void OpenConnector(bool setup)
        {
            using (var dialog = new CloudflareConnectorDialog(manager, setup))
                setupCompleted = dialog.ShowDialog(UiPrompt.TopOwner(this)) == DialogResult.OK;
            if (IsDisposed) return;
            connectorFound = CloudflareConnectorInstaller.HasCandidate();
            RefreshFromManager();
            Relayout();
            if (setupCompleted && actionButton.Enabled) actionButton.Focus();
        }

        private async void OnPrimaryActionClicked()
        {
            if (IsDisposed) return;
            CloudflareTunnelStatusSnapshot st = manager.StatusSnapshot();
            if (st.State == CloudflareTunnelState.Connected || manager.IsTransitioning)
            {
                await manager.DisconnectAsync("user_action", true);
                return;
            }

            if (!IsFunnel && (!connectorFound || string.IsNullOrWhiteSpace(manager.SettingsSnapshot().PublicApiKey)))
            {
                OpenConnector(true);
                return;
            }
            setupCompleted = false;
            ClearInlineFieldErrors();

            PublicShareSettingsSnapshot cfg = manager.SettingsSnapshot();
            bool isCustom = selectedMode == PublicTunnelMode.CustomDomain;
            string normalizedDomain = "";
            string tokenToUse = "";

            if (isCustom)
            {
                string domainErr;
                if (!PublicShareCredentials.ValidateCustomDomain(domainInput.Text, out normalizedDomain, out domainErr))
                {
                    domainErrorLabel.Text = domainErr;
                    domainErrorLabel.Visible = true;
                    Relayout();
                    domainInput.Focus();
                    return;
                }
                string enteredToken = (tokenInput.Text ?? "").Trim();
                if (enteredToken.Length == 0 && cfg.HasSavedTunnelToken && !cfg.TokenDecryptFailed)
                {
                    enteredToken = cfg.SavedTunnelToken;
                }
                string tokenErr;
                if (!PublicShareCredentials.ValidateTunnelToken(enteredToken, out tokenToUse, out tokenErr))
                {
                    tokenErrorLabel.Text = tokenErr;
                    tokenErrorLabel.Visible = true;
                    Relayout();
                    tokenInput.Focus();
                    return;
                }
            }

            // First-time consent (or when trusted connector needs download):
            // Clearly disclose public exposure scope, third-party relay through Cloudflare,
            // and official component source + install path. Never claim E2EE.
            CloudflareConnectorStatus conn = IsFunnel ? null : CloudflareConnectorInstaller.InspectInstalled();
            if (IsFunnel)
            {
                if (!System.IO.File.Exists(CloudflareTunnelManager.FunnelPath))
                {
                    OpenFunnelLink("https://tailscale.com/download/windows");
                    return;
                }
                if (UiPrompt.Show(UiPrompt.TopOwner(this),
                    UiLanguage.T("将通过 Tailscale Funnel 在公网开放本机模型 API。请仅向可信设备提供密钥。停止模型不会关闭隧道，请在此断开连接。",
                        "Tailscale Funnel will publish the model API to the internet. Only share keys with trusted devices. Stopping the model leaves the tunnel open. Disconnect here to close it."),
                    UiLanguage.T("确认连接 Tailscale Funnel", "Connect Tailscale Funnel"),
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                    UiLanguage.T("确认连接", "Connect"), UiLanguage.T("取消", "Cancel")) != DialogResult.OK) return;
            }
            else if (!cfg.ConsentAcknowledged || !conn.Trusted)
            {
                string body = UiLanguage.T(
                    "停止模型不会断开隧道。持有公网地址和密钥的人可在模型启动后使用它。请求与回复将经过 Cloudflare。请仅向可信设备提供密钥。",
                    "Stopping the model keeps the tunnel open. Anyone with the URL and key can use the model when it runs. Requests and replies pass through Cloudflare. Share the key only with trusted devices.");
                if (!conn.Trusted)
                {
                    body += "\n\n" + UiLanguage.T(
                        "首次连接将按需下载并校验官方 cloudflared " + conn.Version + "（" + conn.License + "）：\n" +
                        "来源：" + conn.ReleaseUrl + "\n" +
                        "安装位置：" + conn.ExecutablePath,
                        "First connection will download and SHA-256 verify official cloudflared " + conn.Version + " (" + conn.License + "):\n" +
                        "Source: " + conn.ReleaseUrl + "\n" +
                        "Install path: " + conn.ExecutablePath);
                }
                DialogResult answer = UiPrompt.Show(
                    UiPrompt.TopOwner(this),
                    body,
                    UiLanguage.T("确认连接 Cloudflare 隧道", "Confirm Cloudflare Tunnel"),
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2,
                    UiLanguage.T("确认连接", "Confirm connect"),
                    UiLanguage.T("取消", "Cancel"));
                if (answer != DialogResult.OK)
                {
                    return;
                }
                manager.MarkConsentAcknowledged();
            }

            var req = new CloudflareConnectRequest
            {
                Mode = selectedMode,
                CustomDomain = normalizedDomain,
                CustomOriginPort = cfg.CustomOriginPort,
                TunnelToken = tokenToUse,
                RememberToken = isCustom && rememberTokenCheck.Checked
            };

            await manager.ConnectAsync(req);
        }

        private void OnResetPublicKeyClicked()
        {
            PublicShareSettingsSnapshot cfg = manager.SettingsSnapshot();
            bool hasExisting = !string.IsNullOrWhiteSpace(cfg.PublicApiKey) || cfg.ApiKeyDecryptFailed;
            if (hasExisting)
            {
                string msg = UiLanguage.T(
                    "重置公网 API Key 后，旧密钥会立即失效，已配对的 Kaelo 设备将全部解除授权。\n\n此操作不会修改局域网 API Key。确认重置吗？",
                    "Resetting the public API key immediately invalidates the old key and revokes all paired Kaelo devices.\n\nYour LAN API key is not affected. Continue?");
                if (UiPrompt.Show(UiPrompt.TopOwner(this), msg,
                        UiLanguage.T("重置公网 API Key", "Reset public API key"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                    != DialogResult.Yes)
                {
                    return;
                }
            }
            string newKey;
            string error;
            if (manager.RotatePublicApiKey(out newKey, out error))
            {
                ShowFeedback(UiLanguage.T("公网 API Key 已重置，旧密钥已失效",
                    "Public API key reset; old key invalidated"), DashboardPalette.Green);
            }
            else
            {
                ShowFeedback(error, DashboardPalette.Red);
            }
            RefreshFromManager();
            Relayout();
        }

        private void ShowDiagnosticsDialog()
        {
            var report = manager.BuildDiagnosticsLines();
            using (var dlg = new NoticeDialog(
                540,
                340,
                UiLanguage.T("公网隧道连接诊断", "Public Tunnel Diagnostics"),
                UiLanguage.T("组件信息与已脱敏连接日志", "Connector status and redacted logs"),
                null,
                null,
                null,
                report))
            {
                dlg.Text = UiLanguage.T("Basalt · 连接诊断", "Basalt · Diagnostics");
                dlg.ShowDialog(UiPrompt.TopOwner(this));
            }
        }

        private void CopyToClipboard(string value, string zhMsg, string enMsg)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            try
            {
                Clipboard.SetText(value);
                ShowFeedback(UiLanguage.T(zhMsg, enMsg), DashboardPalette.Green);
            }
            catch (Exception ex)
            {
                ShowFeedback(ex.Message, DashboardPalette.Red);
            }
        }

        private void ShowFeedback(string text, Color color)
        {
            feedbackLabel.ForeColor = color;
            feedbackLabel.Text = text ?? "";
        }

        private void ClearInlineFieldErrors()
        {
            domainErrorLabel.Text = "";
            domainErrorLabel.Visible = false;
            tokenErrorLabel.Text = "";
            tokenErrorLabel.Visible = false;
        }

        internal void LayoutForHost(int width, int height, float scale)
        {
            if (IsDisposed || width < 40 || height < 40) return;
            lastLayoutWidth = width;
            lastLayoutHeight = height;
            lastScale = scale <= 0.01f ? 1f : scale;
            ApplyFontsForScale(lastScale);
            Relayout();
        }

        private void ApplyFontsForScale(float s)
        {
            Font labelFont = B3Fonts.ScaledTextPx(12f, FontStyle.Regular, s);
            Font boldFont = B3Fonts.ScaledTextPx(12f, FontStyle.Bold, s);
            Font smallFont = B3Fonts.ScaledTextPx(11.2f, FontStyle.Regular, s);
            Font monoFont = B3Fonts.ScaledNumericPx(11.8f, FontStyle.Regular, s);
            Font btnFont = B3Fonts.ScaledTextPx(11.5f, FontStyle.Regular, s);
            Font footerBtnFont = B3Fonts.ScaledTextPx(12.2f, FontStyle.Bold, s);

            SetFontSafe(subtitleLabel, smallFont);
            SetFontSafe(stateIndicatorLabel, boldFont);
            SetFontSafe(modeLabel, labelFont);
            SetFontSafe(quickNoticeLabel, smallFont);
            SetFontSafe(domainLabel, labelFont);
            SetFontSafe(domainInput, monoFont);
            SetFontSafe(domainReadOnlyLabel, monoFont);
            SetFontSafe(domainErrorLabel, smallFont);
            SetFontSafe(originLabel, labelFont);
            SetFontSafe(originValueLabel, monoFont);
            SetFontSafe(tokenLabel, labelFont);
            SetFontSafe(tokenInput, monoFont);
            SetFontSafe(rememberTokenCheck, smallFont);
            SetFontSafe(tokenStateLabel, labelFont);
            SetFontSafe(tokenErrorLabel, smallFont);
            SetFontSafe(apiUrlLabel, labelFont);
            SetFontSafe(apiUrlValueLabel, monoFont);
            SetFontSafe(apiKeyLabel, labelFont);
            SetFontSafe(apiKeyValueLabel, monoFont);
            SetFontSafe(kaeloLabel, labelFont);
            SetFontSafe(pairKaelo, btnFont);
            foreach (var l in phones) SetFontSafe(l, smallFont);
            foreach (var b in revoke) SetFontSafe(b, btnFont);
            SetFontSafe(modelLabel, labelFont);
            SetFontSafe(modelValueLabel, labelFont);
            SetFontSafe(alertLabel, smallFont);
            SetFontSafe(feedbackLabel, smallFont);

            SetFontSafe(copyOriginButton, btnFont);
            SetFontSafe(clearTokenButton, btnFont);
            SetFontSafe(changeTokenButton, btnFont);
            SetFontSafe(copyApiUrlButton, btnFont);
            SetFontSafe(toggleKeyButton, btnFont);
            SetFontSafe(copyKeyButton, btnFont);
            SetFontSafe(resetKeyButton, btnFont);
            SetFontSafe(diagnosticsButton, btnFont);
            SetFontSafe(connectorButton, btnFont);
            SetFontSafe(replaceAddressButton, btnFont);
            SetFontSafe(actionButton, footerBtnFont);
        }

        private static void SetFontSafe(Control c, Font next)
        {
            if (c == null || c.IsDisposed || next == null) return;
            Font prev = c.Font;
            if (prev != null && prev.Equals(next)) return;
            c.Font = next;
        }

        private void Relayout()
        {
            if (IsDisposed || lastLayoutWidth < 40 || lastLayoutHeight < 40) return;
            float s = lastScale;
            int w = lastLayoutWidth;
            int h = lastLayoutHeight;

            SuspendLayout();
            try
            {
                int headerH = Px(26, s);
                int statusW = Px(UiLanguage.English ? 152 : 140, s);
                subtitleLabel.Visible = w - statusW >= Px(335, s);
                subtitleLabel.SetBounds(Px(2, s), 0, Px(66, s), headerH);
                int providerX = subtitleLabel.Visible ? Px(72, s) : Px(2, s);
                providerRadio.SetBounds(providerX, 0, Math.Max(1, w - statusW - providerX), headerH);
                stateIndicatorLabel.SetBounds(w - statusW, 0, statusW, headerH);

                int footerH = Px(32, s);
                int footerBottomPad = Px(4, s);
                int footerGap = Px(10, s);
                int footerY = Math.Max(headerH + Px(40, s), h - footerH - footerBottomPad);
                int scrollTop = headerH + Px(6, s);
                int scrollH = Math.Max(Px(80, s), footerY - scrollTop - footerGap);
                scrollHost.SetBounds(0, scrollTop, w, scrollH);

                // Reserve scrollbar gutter only when content overflows vertically.
                int innerW = w - Px(2, s);
                int totalContentH = LayoutCardsInsideScroll(innerW, s);
                if (totalContentH > scrollH)
                {
                    int sbW = SystemInformation.VerticalScrollBarWidth + Px(2, s);
                    innerW = Math.Max(Px(240, s), w - sbW - Px(2, s));
                    totalContentH = LayoutCardsInsideScroll(innerW, s);
                    scrollHost.AutoScrollMinSize = new Size(0, totalContentH + Px(4, s));
                }
                else
                {
                    scrollHost.AutoScrollMinSize = Size.Empty;
                }

                // Footer bar: Diagnostics left, feedback middle, primary Connect/Disconnect right
                int diagW = Px(UiLanguage.English ? 96 : 86, s);
                int actW = Px(UiLanguage.English || IsFunnel ? 124 : 104, s);
                diagnosticsButton.SetBounds(Px(1, s), footerY, diagW, footerH);
                actionButton.SetBounds(w - actW - Px(1, s), footerY, actW, footerH);
                connectorButton.SetBounds(diagnosticsButton.Right + Px(8, s), footerY, Px(98, s), footerH);
                int fbX = connectorButton.Right + Px(12, s);
                int replaceW = Px(88, s);
                replaceAddressButton.SetBounds(actionButton.Left - Px(8, s) - replaceW, footerY, replaceW, footerH);
                int fbRight = replaceAddressButton.Visible ? replaceAddressButton.Left : actionButton.Left;
                int fbW = Math.Max(0, fbRight - fbX - Px(12, s));
                feedbackLabel.SetBounds(fbX, footerY, fbW, footerH);
            }
            finally
            {
                ResumeLayout(true);
            }
        }

        private int LayoutCardsInsideScroll(int cardW, float s)
        {
            bool narrow = cardW < Px(440, s);
            int padX = Px(16, s);
            int labelW = Px(UiLanguage.English ? 96 : 92, s);
            int valueX = padX + labelW + Px(8, s);
            int rightEdge = cardW - padX;
            int btnH = Px(25, s);
            int rowH = Px(28, s);
            int btnGap = Px(6, s);
            int smallBtnW = Px(UiLanguage.English ? 58 : 54, s);

            int y = Px(12, s);
            configCard.SuspendLayout();
            try
            {

                modeLabel.SetBounds(padX, y, labelW, rowH);
                modeRadio.SetBounds(valueX, y, Math.Max(Px(160, s), rightEdge - valueX), rowH);
                if (!IsFunnel) y += rowH + Px(6, s);

                bool isCustom = selectedMode == PublicTunnelMode.CustomDomain;
                if (!isCustom)
                {
                    int noticeH = MeasureWrappedHeight(quickNoticeLabel.Text, quickNoticeLabel.Font, Math.Max(Px(120, s), cardW - padX * 2), Px(20, s));
                    quickNoticeLabel.SetBounds(padX, y, Math.Max(Px(120, s), cardW - padX * 2), noticeH);
                    y += noticeH + Px(10, s);
                }
                else
                {
                    // Row 2: Domain
                    domainLabel.SetBounds(padX, y, labelW, rowH);
                    int fieldW = Math.Max(Px(120, s), rightEdge - valueX);
                    if (domainInput.Visible)
                    {
                        domainInput.SetBounds(valueX, y, fieldW, rowH);
                        domainInput.RefreshLayout();
                    }
                    if (domainReadOnlyLabel.Visible)
                    {
                        domainReadOnlyLabel.SetBounds(valueX, y, fieldW, rowH);
                    }
                    y += rowH + Px(3, s);
                    if (domainErrorLabel.Visible)
                    {
                        int eh = MeasureWrappedHeight(domainErrorLabel.Text, domainErrorLabel.Font, fieldW, Px(18, s));
                        domainErrorLabel.SetBounds(valueX, y, fieldW, eh);
                        y += eh + Px(3, s);
                    }
                    y += Px(3, s);

                    // Row 3: Local origin
                    originLabel.SetBounds(padX, y, labelW, rowH);
                    if (narrow)
                    {
                        originValueLabel.SetBounds(valueX, y, fieldW, rowH);
                        y += rowH + Px(2, s);
                        copyOriginButton.SetBounds(rightEdge - smallBtnW, y, smallBtnW, btnH);
                        y += btnH + Px(6, s);
                    }
                    else
                    {
                        copyOriginButton.SetBounds(rightEdge - smallBtnW, y + (rowH - btnH) / 2, smallBtnW, btnH);
                        originValueLabel.SetBounds(valueX, y, Math.Max(Px(80, s), copyOriginButton.Left - valueX - btnGap), rowH);
                        y += rowH + Px(6, s);
                    }

                    // Row 4: Tunnel token
                    tokenLabel.SetBounds(padX, y, labelW, rowH);
                    if (tokenStateLabel.Visible)
                    {
                        int chW = Px(UiLanguage.English ? 68 : 54, s);
                        changeTokenButton.SetBounds(rightEdge - chW, y + (rowH - btnH) / 2, chW, btnH);
                        tokenStateLabel.SetBounds(valueX, y, Math.Max(Px(80, s), changeTokenButton.Left - valueX - btnGap), rowH);
                        y += rowH + Px(10, s);
                    }
                    else
                    {
                        Size remSz = TextRenderer.MeasureText(rememberTokenCheck.Text ?? "", rememberTokenCheck.Font,
                            new Size(400, btnH), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                        int remW = Math.Max(Px(UiLanguage.English ? 96 : 88, s), remSz.Width + Px(28, s));
                        int clrW = clearTokenButton.Visible ? smallBtnW : 0;
                        int tailW = remW + (clrW > 0 ? clrW + btnGap : 0);
                        if (narrow || rightEdge - valueX - tailW < Px(130, s))
                        {
                            tokenInput.SetBounds(valueX, y, fieldW, rowH);
                            tokenInput.RefreshLayout();
                            y += rowH + Px(4, s);
                            rememberTokenCheck.SetBounds(valueX, y, remW, btnH);
                            if (clearTokenButton.Visible)
                            {
                                clearTokenButton.SetBounds(rightEdge - smallBtnW, y, smallBtnW, btnH);
                            }
                            y += btnH + Px(4, s);
                        }
                        else
                        {
                            int nextRight = rightEdge;
                            if (clearTokenButton.Visible)
                            {
                                clearTokenButton.SetBounds(nextRight - smallBtnW, y + (rowH - btnH) / 2, smallBtnW, btnH);
                                nextRight = clearTokenButton.Left - btnGap;
                            }
                            rememberTokenCheck.SetBounds(nextRight - remW, y + (rowH - btnH) / 2, remW, btnH);
                            tokenInput.SetBounds(valueX, y, Math.Max(Px(90, s), rememberTokenCheck.Left - valueX - btnGap), rowH);
                            tokenInput.RefreshLayout();
                            y += rowH + Px(4, s);
                        }

                        if (tokenErrorLabel.Visible)
                        {
                            int eh = MeasureWrappedHeight(tokenErrorLabel.Text, tokenErrorLabel.Font, fieldW, Px(18, s));
                            tokenErrorLabel.SetBounds(valueX, y, fieldW, eh);
                            y += eh + Px(4, s);
                        }
                        y += Px(6, s);
                    }
                }
                configCard.SetBounds(Px(1, s), 0, cardW, y);
            }
            finally
            {
                configCard.ResumeLayout(true);
            }

            // Card 2: Public API endpoint & credentials
            int card2Top = configCard.Bottom + Px(10, s);
            int y2 = Px(12, s);
            endpointCard.SuspendLayout();
            try
            {
                int fieldW = Math.Max(Px(120, s), rightEdge - valueX);

                // Row 1: API URL
                apiUrlLabel.SetBounds(padX, y2, labelW, rowH);
                if (narrow)
                {
                    apiUrlValueLabel.SetBounds(valueX, y2, fieldW, rowH);
                    y2 += rowH + Px(2, s);
                    copyApiUrlButton.SetBounds(rightEdge - smallBtnW, y2, smallBtnW, btnH);
                    y2 += btnH + Px(8, s);
                }
                else
                {
                    copyApiUrlButton.SetBounds(rightEdge - smallBtnW, y2 + (rowH - btnH) / 2, smallBtnW, btnH);
                    apiUrlValueLabel.SetBounds(valueX, y2, Math.Max(Px(80, s), copyApiUrlButton.Left - valueX - btnGap), rowH);
                    y2 += rowH + Px(8, s);
                }

                // Row 2: Public API Key + Show / Copy / Reset
                apiKeyLabel.SetBounds(padX, y2, labelW, rowH);
                int threeBtnsW = smallBtnW * 3 + btnGap * 2;
                if (narrow || rightEdge - valueX - threeBtnsW < Px(120, s))
                {
                    apiKeyValueLabel.SetBounds(valueX, y2, fieldW, rowH);
                    y2 += rowH + Px(2, s);
                    int rx = rightEdge - smallBtnW;
                    resetKeyButton.SetBounds(rx, y2, smallBtnW, btnH);
                    rx -= smallBtnW + btnGap;
                    copyKeyButton.SetBounds(rx, y2, smallBtnW, btnH);
                    rx -= smallBtnW + btnGap;
                    toggleKeyButton.SetBounds(rx, y2, smallBtnW, btnH);
                    y2 += btnH + Px(8, s);
                }
                else
                {
                    int by = y2 + (rowH - btnH) / 2;
                    int rx = rightEdge - smallBtnW;
                    resetKeyButton.SetBounds(rx, by, smallBtnW, btnH);
                    rx -= smallBtnW + btnGap;
                    copyKeyButton.SetBounds(rx, by, smallBtnW, btnH);
                    rx -= smallBtnW + btnGap;
                    toggleKeyButton.SetBounds(rx, by, smallBtnW, btnH);
                    apiKeyValueLabel.SetBounds(valueX, y2, Math.Max(Px(80, s), toggleKeyButton.Left - valueX - btnGap), rowH);
                    y2 += rowH + Px(8, s);
                }

                // Row 3: Current model
                modelLabel.SetBounds(padX, y2, labelW, rowH);
                modelValueLabel.SetBounds(valueX, y2, fieldW, rowH);
                y2 += rowH + Px(12, s);

                kaeloLabel.SetBounds(padX, y2, labelW, rowH);
                pairKaelo.SetBounds(rightEdge - Px(106, s), y2, Px(106, s), btnH);
                int revokeW = UiLanguage.English ? Px(72, s) : smallBtnW;
                bool single = phoneCount == 1 && !narrow && pairKaelo.Left - valueX - revokeW >= Px(145, s);
                if (!single) y2 += rowH + Px(6, s);
                for (int i = 0; i < phoneCount; i++)
                {
                    int left = narrow ? padX : valueX;
                    int edge = single ? pairKaelo.Left - btnGap : rightEdge;
                    revoke[i].SetBounds(edge - revokeW, y2, revokeW, btnH);
                    phones[i].SetBounds(left, y2, Math.Max(1, revoke[i].Left - left - btnGap), rowH);
                    y2 += rowH + Px(6, s);
                }
                endpointCard.SetBounds(Px(1, s), card2Top, cardW, y2);
            }
            finally
            {
                endpointCard.ResumeLayout(true);
            }

            int bottom = endpointCard.Bottom;
            if (alertLabel.Visible)
            {
                int alertTop = bottom + Px(10, s);
                int alertW = Math.Max(Px(120, s), cardW - Px(6, s));
                int alertH = MeasureWrappedHeight(alertLabel.Text, alertLabel.Font, alertW, Px(20, s));
                alertLabel.SetBounds(Px(4, s), alertTop, alertW, alertH);
                bottom = alertLabel.Bottom + Px(4, s);
            }
            return bottom;
        }

        private static int MeasureWrappedHeight(string text, Font font, int width, int minH)
        {
            if (string.IsNullOrEmpty(text) || font == null) return minH;
            Size sz = TextRenderer.MeasureText(text, font, new Size(Math.Max(40, width), 2000),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
            return Math.Max(minH, sz.Height + 4);
        }

        private static int Px(int logical, float scale)
        {
            return (int)Math.Round(logical * scale);
        }

        private static bool SafeCheck(Func<bool> fn)
        {
            try { return fn != null && fn(); }
            catch { return false; }
        }

        internal static string MiddleEllipsis(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text) || maxChars < 12 || text.Length <= maxChars)
                return text ?? "";
            int head = (maxChars - 1) * 58 / 100;
            int tail = maxChars - 1 - head;
            return text.Substring(0, head) + "…" + text.Substring(text.Length - tail);
        }

        private static Label CreateLabel(float pxSize, FontStyle style, Color fore)
        {
            var l = new Label();
            l.AutoSize = false;
            l.Font = B3Fonts.TextPx(pxSize, style);
            l.ForeColor = fore;
            l.BackColor = Color.Transparent;
            l.TextAlign = ContentAlignment.MiddleLeft;
            return l;
        }

        private static Label CreateRowLabel()
        {
            return CreateLabel(12f, FontStyle.Regular, DashboardPalette.Muted);
        }

        private static Label CreateMonoValueLabel()
        {
            var l = new Label();
            l.AutoSize = false;
            l.AutoEllipsis = true;
            l.Font = B3Fonts.NumericPx(11.8f, FontStyle.Regular);
            l.ForeColor = DashboardPalette.Ink;
            l.BackColor = Color.Transparent;
            l.TextAlign = ContentAlignment.MiddleLeft;
            return l;
        }

        private static FlatButton CreateSmallButton()
        {
            var b = new FlatButton();
            b.B3Variant = B3ButtonVariant.Secondary;
            b.Font = B3Fonts.TextPx(11.5f, FontStyle.Regular);
            b.Cursor = Cursors.Hand;
            return b;
        }

        private static FlatButton CreateFooterButton(bool primary)
        {
            var b = new FlatButton();
            b.B3Variant = primary ? B3ButtonVariant.Primary : B3ButtonVariant.Secondary;
            b.Font = B3Fonts.TextPx(12.2f, primary ? FontStyle.Bold : FontStyle.Regular);
            b.Cursor = Cursors.Hand;
            return b;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (subscribed)
                {
                    subscribed = false;
                    manager.StateChanged -= OnManagerStateChanged;
                }
                if (tip != null) tip.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class TransparentScrollPanel : Panel
        {
            internal TransparentScrollPanel()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.ResizeRedraw |
                         ControlStyles.UserPaint, true);
                BackColor = Color.Transparent;
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                B3Backdrop.PaintSurface(e.Graphics, this, DashboardPalette.WorkspaceBack);
            }
        }

        /// <summary>
        /// Native B3 inline radio-button row (avoids stacking two identical segmented pickers).
        /// </summary>
        private sealed class B3InlineRadioRow : Control
        {
            private string[] labels;
            private int selectedIndex;
            private int hoverIndex = -1;

            internal event EventHandler SelectedIndexChanged;

            internal int SelectedIndex
            {
                get { return selectedIndex; }
                set { SetSelected(value, true); }
            }

            internal B3InlineRadioRow(params string[] options)
            {
                labels = options != null && options.Length > 0 ? (string[])options.Clone() : new[] { "" };
                SetStyle(ControlStyles.UserPaint |
                         ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.ResizeRedraw |
                         ControlStyles.Selectable |
                         ControlStyles.SupportsTransparentBackColor, true);
                TabStop = true;
                AccessibleRole = AccessibleRole.RadioButton;
                BackColor = Color.Transparent;
                Cursor = Cursors.Hand;
            }

            internal void SetLabels(params string[] options)
            {
                if (options == null || options.Length == 0) return;
                labels = (string[])options.Clone();
                if (selectedIndex >= labels.Length) selectedIndex = labels.Length - 1;
                Invalidate();
            }

            internal void SetSelected(int index, bool raiseEvent)
            {
                int next = Math.Max(0, Math.Min(labels.Length - 1, index));
                if (selectedIndex == next) return;
                selectedIndex = next;
                AccessibleName = labels[selectedIndex];
                Invalidate();
                if (raiseEvent && SelectedIndexChanged != null)
                {
                    SelectedIndexChanged(this, EventArgs.Empty);
                }
            }

            private Rectangle[] ComputeOptionRects(float s)
            {
                var rects = new Rectangle[labels.Length];
                Font f = B3Fonts.ScaledTextPx(12f, FontStyle.Regular, s);
                try
                {
                    int x = 0;
                    int circleW = (int)Math.Round(15f * s);
                    int textGap = (int)Math.Round(6f * s);
                    int itemGap = (int)Math.Round(22f * s);
                    for (int i = 0; i < labels.Length; i++)
                    {
                        Size sz = TextRenderer.MeasureText(labels[i] ?? "", f,
                            new Size(1000, Height), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                        int w = circleW + textGap + sz.Width + (int)Math.Round(6f * s);
                        rects[i] = new Rectangle(x, 0, w, Height);
                        x += w + itemGap;
                    }
                }
                finally { f.Dispose(); }
                return rects;
            }

            private int HitIndex(Point pt)
            {
                Rectangle[] rects = ComputeOptionRects(UiScale.For(this));
                for (int i = 0; i < rects.Length; i++)
                {
                    if (rects[i].Contains(pt)) return i;
                }
                return -1;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                int idx = Enabled ? HitIndex(e.Location) : -1;
                if (idx != hoverIndex) { hoverIndex = idx; Invalidate(); }
                base.OnMouseMove(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                if (hoverIndex != -1) { hoverIndex = -1; Invalidate(); }
                base.OnMouseLeave(e);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && Enabled)
                {
                    if (CanFocus) Focus();
                    int idx = HitIndex(e.Location);
                    if (idx >= 0) SetSelected(idx, true);
                }
                base.OnMouseDown(e);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                if (!Enabled) return;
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

            protected override void OnEnabledChanged(EventArgs e)
            {
                Cursor = Enabled ? Cursors.Hand : Cursors.Default;
                if (!Enabled) hoverIndex = -1;
                Invalidate();
                base.OnEnabledChanged(e);
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                base.OnPaintBackground(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                float s = UiScale.For(this);
                Rectangle[] rects = ComputeOptionRects(s);
                float d = Math.Max(12f, 14f * s);
                float cy = Height / 2f;
                Font normalF = B3Fonts.ScaledTextPx(12f, FontStyle.Regular, s);
                Font boldF = B3Fonts.ScaledTextPx(12f, FontStyle.Bold, s);
                try
                {
                    for (int i = 0; i < labels.Length; i++)
                    {
                        bool sel = i == selectedIndex;
                        bool hov = Enabled && i == hoverIndex;
                        Rectangle r = rects[i];
                        float cx = r.X + 1f;
                        RectangleF ring = new RectangleF(cx, cy - d / 2f, d, d);

                        Color ringCol = !Enabled
                            ? DashboardPalette.DisabledBorder
                            : (sel ? DashboardPalette.PrimaryFill : (hov ? DashboardPalette.Accent : DashboardPalette.Stroke));
                        using (var pen = new Pen(ringCol, Math.Max(1.3f, 1.5f * s)))
                        {
                            g.DrawEllipse(pen, ring);
                        }
                        if (sel)
                        {
                            float innerD = d * 0.48f;
                            RectangleF dot = new RectangleF(
                                ring.X + (d - innerD) / 2f,
                                ring.Y + (d - innerD) / 2f,
                                innerD, innerD);
                            Color dotCol = Enabled ? DashboardPalette.PrimaryFill : DashboardPalette.DisabledFore;
                            using (var br = new SolidBrush(dotCol))
                            {
                                g.FillEllipse(br, dot);
                            }
                        }

                        Color fg = !Enabled
                            ? DashboardPalette.DisabledFore
                            : (sel ? DashboardPalette.Ink : (hov ? DashboardPalette.Ink : DashboardPalette.Text));
                        int tx = (int)Math.Round(ring.Right + 6f * s);
                        Rectangle tr = new Rectangle(tx, 0, Math.Max(10, r.Right - tx), Height);
                        TextRenderer.DrawText(g, labels[i] ?? "", sel ? boldF : normalF, tr, fg,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    }
                }
                finally
                {
                    normalF.Dispose();
                    boldF.Dispose();
                }
            }
        }
    }
}
