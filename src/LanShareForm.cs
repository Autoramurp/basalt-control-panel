using System;
using System.Drawing;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class LanAddressInfo
    {
        internal string Address;
        internal string InterfaceName;
        internal bool Virtual;
        internal string Label
        {
            get
            {
                return string.IsNullOrWhiteSpace(InterfaceName)
                    ? Address
                    : Address + "  ·  " + InterfaceName + (Virtual ? UiLanguage.T("（虚拟/VPN）", " (Virtual/VPN)") : "");
            }
        }
    }

    internal static class LanShareNetwork
    {
        internal static int Port
        {
            get { return ServerEndpoint.Port; }
        }
        internal const string ChatPath = "/chat/completions";

        internal static System.Collections.Generic.List<LanAddressInfo> Addresses()
        {
            var result = new System.Collections.Generic.List<LanAddressInfo>();
            var seen = new System.Collections.Generic.HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var socket = new Socket(AddressFamily.InterNetwork,
                           SocketType.Dgram, ProtocolType.Udp))
                {
                    socket.Connect("10.255.255.255", 1);
                    var endPoint = socket.LocalEndPoint as IPEndPoint;
                    if (endPoint != null && IsLanAddress(endPoint.Address))
                    {
                        result.Add(new LanAddressInfo
                        {
                            Address = endPoint.Address.ToString(),
                            InterfaceName = AdapterNameFor(endPoint.Address),
                            Virtual = IsVirtualAdapter(endPoint.Address)
                        });
                        seen.Add(endPoint.Address.ToString());
                    }
                }
            }
            catch
            {
            }

            try
            {
                foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (adapter.OperationalStatus != OperationalStatus.Up ||
                        adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }
                    bool virtualAdapter =
                        adapter.NetworkInterfaceType == NetworkInterfaceType.Tunnel ||
                        adapter.NetworkInterfaceType == NetworkInterfaceType.Ppp ||
                        adapter.GetIPProperties().GatewayAddresses.Count == 0;
                    foreach (UnicastIPAddressInformation item in
                             adapter.GetIPProperties().UnicastAddresses)
                    {
                        if (!IsLanAddress(item.Address)) continue;
                        string address = item.Address.ToString();
                        if (!seen.Add(address)) continue;
                        result.Add(new LanAddressInfo
                        {
                            Address = address,
                            InterfaceName = adapter.Name,
                            Virtual = virtualAdapter
                        });
                    }
                }
            }
            catch
            {
            }

            // Prefer physical LAN addresses, then VPN/virtual adapters.
            result.Sort((left, right) =>
            {
                int byVirtual = left.Virtual.CompareTo(right.Virtual);
                return byVirtual != 0
                    ? byVirtual
                    : string.Compare(left.InterfaceName, right.InterfaceName,
                        StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }

        private static string AdapterNameFor(IPAddress address)
        {
            try
            {
                foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    foreach (UnicastIPAddressInformation item in
                             adapter.GetIPProperties().UnicastAddresses)
                    {
                        if (item.Address.Equals(address)) return adapter.Name;
                    }
                }
            }
            catch
            {
            }
            return "";
        }

        private static bool IsVirtualAdapter(IPAddress address)
        {
            try
            {
                foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    foreach (UnicastIPAddressInformation item in
                             adapter.GetIPProperties().UnicastAddresses)
                    {
                        if (!item.Address.Equals(address)) continue;
                        return adapter.NetworkInterfaceType == NetworkInterfaceType.Tunnel ||
                            adapter.NetworkInterfaceType == NetworkInterfaceType.Ppp ||
                            adapter.GetIPProperties().GatewayAddresses.Count == 0;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        internal static string PrimaryIPv4()
        {
            var addresses = Addresses();
            return addresses.Count == 0 ? null : addresses[0].Address;
        }

        internal static string Host()
        {
            return Host(Port);
        }

        internal static string Host(int port)
        {
            string address = PrimaryIPv4();
            return string.IsNullOrWhiteSpace(address)
                ? null
                : "http://" + address + ":" + port;
        }

        internal static string BaseUrl()
        {
            return BaseUrl(Port);
        }

        internal static string BaseUrl(int port)
        {
            string host = Host(port);
            return string.IsNullOrWhiteSpace(host) ? null : host + "/v1";
        }

        internal static string NewKey()
        {
            byte[] bytes = new byte[24];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create())
            {
                random.GetBytes(bytes);
            }
            return Convert.ToBase64String(bytes)
                .Replace("+", "-")
                .Replace("/", "_")
                .TrimEnd('=');
        }

        internal const int MinKeyLength = 5;
        internal const int MaxKeyLength = 128;

        /// <summary>
        /// Returns null for a usable custom key, otherwise a short reason code
        /// that the dialog can localize. Keep the accepted alphabet narrow so a
        /// key can be pasted into headers, JSON and shell configs unchanged.
        /// </summary>
        internal static string KeyProblem(string key)
        {
            string value = (key ?? "").Trim();
            if (value.Length == 0) return "empty";
            if (value.Length < MinKeyLength) return "short";
            if (value.Length > MaxKeyLength) return "long";
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool allowed = (c >= 'a' && c <= 'z') ||
                    (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') ||
                    c == '-' || c == '_' || c == '.';
                if (!allowed) return "chars";
            }
            return null;
        }

        /// <summary>
        /// Agent defaults to "local" when LAN sharing is off. The reminder is
        /// useful when sharing is being opened with a non-local key, when an
        /// active non-local key changes, or when sharing is closed while the
        /// old key was non-local. Closing a local-only share stays silent.
        /// </summary>
        internal static bool ShouldPromptCredential(string pendingKey, string initialKey,
            bool shareEnabled, bool shareChanged)
        {
            string pending = (pendingKey ?? "").Trim();
            string initial = (initialKey ?? "").Trim();
            bool keyChanged = !string.Equals(pending, initial, StringComparison.Ordinal);
            bool pendingNonLocal = !string.Equals(pending, "local", StringComparison.Ordinal);
            bool initialNonLocal = !string.Equals(initial, "local", StringComparison.Ordinal);
            bool closing = shareChanged && !shareEnabled;
            bool opening = shareChanged && shareEnabled;
            bool activeKeyChanged = keyChanged && shareEnabled;
            return (opening && pendingNonLocal) ||
                (closing && initialNonLocal) ||
                (activeKeyChanged && pendingNonLocal);
        }

        internal static System.Func<int, System.Collections.Generic.List<string>> ActivePeersOverride;
        internal static System.Func<System.Collections.Generic.List<LanPeerInfo>> CompanionPeersOverride;

        /// <summary>
        /// Returns distinct non-loopback remote peer IPs currently connected to
        /// the listening service port. Safe and fast (~0.5ms, no admin rights).
        /// </summary>
        internal static System.Collections.Generic.List<string> ActiveRemotePeers(int listenPort)
        {
            if (ActivePeersOverride != null)
            {
                var mocked = ActivePeersOverride(listenPort);
                return mocked ?? new System.Collections.Generic.List<string>();
            }
            var result = new System.Collections.Generic.List<string>();
            var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var props = IPGlobalProperties.GetIPGlobalProperties();
                foreach (TcpConnectionInformation conn in props.GetActiveTcpConnections())
                {
                    if (conn.LocalEndPoint == null || conn.RemoteEndPoint == null) continue;
                    if (conn.LocalEndPoint.Port != listenPort) continue;
                    if (conn.State != TcpState.Established && conn.State != TcpState.CloseWait) continue;
                    IPAddress remote = conn.RemoteEndPoint.Address;
                    if (remote == null || IPAddress.IsLoopback(remote) ||
                        IPAddress.Any.Equals(remote) || IPAddress.IPv6Any.Equals(remote))
                    {
                        continue;
                    }
                    if (remote.IsIPv4MappedToIPv6)
                    {
                        remote = remote.MapToIPv4();
                        if (IPAddress.IsLoopback(remote)) continue;
                    }
                    string ip = remote.ToString();
                    if (seen.Add(ip)) result.Add(ip);
                }
            }
            catch
            {
            }
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        internal static bool IsLanAddress(IPAddress address)
        {
            if (address == null || address.AddressFamily != AddressFamily.InterNetwork)
            {
                return false;
            }
            byte[] bytes = address.GetAddressBytes();
            if (bytes[0] == 10) return true;
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
            if (bytes[0] == 192 && bytes[1] == 168) return true;
            return false;
        }
    }

    internal sealed class LanShareForm : B3PageControl
    {
        private readonly MiniToggle accessToggle;
        private readonly Label hostValue;
        private readonly Label pathValue;
        private readonly SetupInput keyInput;
        private readonly Label modelValue;
        private readonly Label serviceValue;
        private readonly Label copyStatus;
        private readonly FlatButton copyHost;
        private readonly FlatButton copyPath;
        private readonly FlatButton copyKey;
        private readonly FlatButton copyModel;
        private readonly FlatButton regenerate;
        private readonly FlatButton save;
        private readonly CardPanel topologyCard;
        private readonly LanTopologyVisual topologyVisual;
        private readonly Label topologyBadge;
        private readonly Label adaptersLabel;
        private readonly ToolTip topologyTip;
        private readonly Timer peerPollTimer;
        private readonly System.Collections.Generic.Dictionary<string, DateTime> recentPeers =
            new System.Collections.Generic.Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private string lastPeerTip = "";
        private readonly CardPanel snippetCard;
        private readonly Label snippetTitle;
        private readonly FlatButton qrConnect;
        private readonly string appliedKey;
        private readonly FlatButton copySnippet;
        private readonly SnippetCodeBox snippetCode;
        private readonly Label webEntryLabel;
        private readonly Func<LanCompanionService> companionProvider;
        private string host;
        private string modelName;
        private int port;
        private bool serviceRunning;
        private bool actualEnabled;
        private bool actualStateKnown;
        private readonly System.Collections.Generic.List<LanAddressInfo> addresses;

        private bool keyErrorShown;

        private Label title;
        private CardPanel card;
        private FlatButton cancel;
        private bool layingOut;
        private bool hasWorkspaceLayout;
        private int lastAutoScrollHeight = -1;
        private int lastWorkspaceWidth;
        private int lastWorkspaceHeight;

        // Hosted-mode Network Sharing tabs (LAN / Public Tunnel).
        // Remains null in standalone compact LAN dialog mode.
        private B3SegmentedPicker shareTabPicker;
        private CloudflareTunnelPage tunnelPage;
        private CloudflareTunnelManager tunnelManager;
        private Action<int> onShareTabChanged;
        private int activeShareTabIndex;

        public bool ShareEnabled { get; private set; }
        public string ApiKey { get; private set; }
        internal string StatusText { get { return serviceValue.Text; } }
        internal bool HostCopyEnabled { get { return copyHost.Enabled; } }
        internal bool KeyCopyEnabled { get { return copyKey.Enabled; } }
        internal string KeyText { get { return keyInput.Text; } }
        internal bool KeyValid { get { return LanShareNetwork.KeyProblem(ApiKey) == null; } }
        internal bool SaveEnabled { get { return save.Enabled; } }
        internal int ActiveShareTabIndex { get { return activeShareTabIndex; } }
        internal CloudflareTunnelPage TunnelPageControl { get { return tunnelPage; } }
        internal B3SegmentedPicker ShareTabPickerControl { get { return shareTabPicker; } }

        public LanShareForm(bool enabled, string apiKey, bool serviceRunning, string model,
            int port, bool actualEnabled, bool actualStateKnown)
            : this(enabled, apiKey, serviceRunning, model, port, actualEnabled, actualStateKnown, null)
        {
        }

        internal LanShareForm(bool enabled, string apiKey, bool serviceRunning, string model,
            int port, bool actualEnabled, bool actualStateKnown,
            Func<LanCompanionService> companionProvider)
        {
            this.companionProvider = companionProvider;
            ShareEnabled = enabled;
            ApiKey = apiKey ?? "";
            appliedKey = ApiKey.Trim();
            this.port = port > 0 ? port : ServerEndpoint.Port;
            this.serviceRunning = serviceRunning;
            this.actualEnabled = actualEnabled;
            this.actualStateKnown = actualStateKnown;
            addresses = LanShareNetwork.Addresses();
            host = LanShareNetwork.Host(this.port);
            modelName = serviceRunning ? (model ?? "").Trim() : "";
            if (ShareEnabled && string.IsNullOrWhiteSpace(ApiKey))
            {
                ApiKey = LanShareNetwork.NewKey();
            }

            Text = UiLanguage.T("局域网共享", "LAN sharing");
            ClientSize = new Size(520, 324);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            AutoScroll = true;

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            title = new Label();
            title.AutoSize = false;
            title.Location = new Point(20, 10);
            title.Size = new Size(202, 32);
            title.Font = new Font("Microsoft YaHei UI", 15.5F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = DashboardPalette.Ink;
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("局域网共享", "LAN sharing");
            Controls.Add(title);

            card = new CardPanel();
            card.Location = new Point(20, 50);
            card.Size = new Size(480, 196);
            card.BackColor = DashboardPalette.CardBack;
            card.B3Style = true;
            card.Radius = 9;
            Controls.Add(card);

            var shareTitle = new Label();
            shareTitle.AutoSize = false;
            shareTitle.Location = new Point(16, 12);
            shareTitle.Size = new Size(270, 18);
            shareTitle.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold, GraphicsUnit.Point);
            shareTitle.ForeColor = Color.FromArgb(232, 237, 243);
            shareTitle.BackColor = Color.Transparent;
            shareTitle.Text = UiLanguage.T("允许局域网设备访问", "Allow LAN devices");
            card.Controls.Add(shareTitle);

            accessToggle = new MiniToggle(UiLanguage.T("允许访问", "Allow access"));
            accessToggle.Location = new Point(300, 6);
            accessToggle.Size = new Size(164, 24);
            accessToggle.AlignContentRight = true;
            accessToggle.Checked = enabled;
            accessToggle.CheckedChanged += delegate
            {
                ShareEnabled = accessToggle.Checked;
                if (ShareEnabled && string.IsNullOrWhiteSpace(ApiKey))
                {
                    ApiKey = LanShareNetwork.NewKey();
                    if (keyInput != null) keyInput.Text = ApiKey;
                }
                RefreshState();
            };
            card.Controls.Add(accessToggle);

            AddDivider(card, 42);

            AddRowLabel(card, UiLanguage.T("API 主机", "API host"), 52);
            hostValue = AddValueLabel(card, 96, 52, 270, 15, 7.2F);
            hostValue.Font = new Font("Consolas", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            copyHost = AddSmallButton(card, UiLanguage.T("复制", "Copy"), 380, 47, 84);
            copyHost.Click += delegate { CopyValue(host, "API 主机已复制", "API host copied"); };

            AddRowLabel(card, UiLanguage.T("API 路径", "API path"), 80);
            pathValue = AddValueLabel(card, 96, 80, 270, 15, 7.2F);
            pathValue.Font = new Font("Consolas", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            copyPath = AddSmallButton(card, UiLanguage.T("复制", "Copy"), 380, 75, 84);
            copyPath.Click += delegate { CopyValue(pathValue.Text, "API 路径已复制", "API path copied"); };

            AddRowLabel(card, "API Key", 108);
            keyInput = new SetupInput();
            keyInput.Location = new Point(96, 99);
            keyInput.Size = new Size(240, 30);
            keyInput.Font = new Font("Consolas", 7.4F, FontStyle.Regular, GraphicsUnit.Point);
            keyInput.MaxLength = LanShareNetwork.MaxKeyLength;
            keyInput.Text = ApiKey;
            ApiKey = (keyInput.Text ?? "").Trim();
            keyInput.TextChanged += delegate
            {
                ApiKey = (keyInput.Text ?? "").Trim();
                RefreshState();
            };
            card.Controls.Add(keyInput);

            copyKey = AddSmallButton(card, UiLanguage.T("复制", "Copy"), 344, 103, 54);
            copyKey.Click += delegate { CopyValue(ApiKey, "API Key 已复制", "API Key copied"); };
            regenerate = AddSmallButton(card, UiLanguage.T("随机生成", "Random"), 402, 103, 62);
            regenerate.Click += delegate
            {
                SetApiKey(LanShareNetwork.NewKey(),
                    "已生成新的 API Key，保存后生效。",
                    "New API Key generated; save to apply.");
            };

            AddRowLabel(card, UiLanguage.T("模型", "Model"), 141);
            modelValue = AddValueLabel(card, 96, 141, 270, 15, 7.2F);
            modelValue.Text = modelName;
            copyModel = AddSmallButton(card, UiLanguage.T("复制", "Copy"), 380, 136, 84);
            copyModel.Click += delegate { CopyValue(modelValue.Text, "模型名已复制", "Model name copied"); };

            AddRowLabel(card, UiLanguage.T("服务状态", "Service"), 169);
            serviceValue = AddValueLabel(card, 96, 169, 368, 15, 7.2F);
            serviceValue.Text = serviceRunning
                ? UiLanguage.T("运行中", "Running")
                : UiLanguage.T("未运行", "Stopped");

            // Hosted-page companion cards: live LAN topology & ready-to-copy client snippet.
            // Hidden in standalone compact dialog mode so dialog height and layout checks stay intact.
            topologyCard = new CardPanel();
            topologyCard.BackColor = DashboardPalette.CardBack;
            topologyCard.B3Style = true;
            topologyCard.Radius = 9;
            topologyCard.Visible = false;
            Controls.Add(topologyCard);

            var topologyHeading = new Label();
            topologyHeading.AutoSize = false;
            topologyHeading.Name = "topologyHeading";
            topologyHeading.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Bold, GraphicsUnit.Point);
            topologyHeading.ForeColor = Color.FromArgb(232, 237, 243);
            topologyHeading.BackColor = Color.Transparent;
            topologyHeading.Text = UiLanguage.T("访问拓扑", "Access topology");
            topologyCard.Controls.Add(topologyHeading);

            topologyBadge = new Label();
            topologyBadge.AutoSize = false;
            topologyBadge.Font = new Font("Microsoft YaHei UI", 7.4F, FontStyle.Bold, GraphicsUnit.Point);
            topologyBadge.ForeColor = Color.FromArgb(119, 132, 147);
            topologyBadge.BackColor = Color.Transparent;
            topologyBadge.TextAlign = ContentAlignment.MiddleRight;
            topologyCard.Controls.Add(topologyBadge);

            topologyVisual = new LanTopologyVisual();
            topologyCard.Controls.Add(topologyVisual);

            topologyTip = new ToolTip();
            B3Visuals.ApplyHoverDelay(topologyTip);
            peerPollTimer = new Timer();
            peerPollTimer.Interval = 1500;
            peerPollTimer.Tick += delegate { PollLivePeers(); };

            adaptersLabel = new Label();
            adaptersLabel.AutoSize = false;
            adaptersLabel.AutoEllipsis = true;
            adaptersLabel.Font = new Font("Consolas", 7.4F, FontStyle.Regular, GraphicsUnit.Point);
            adaptersLabel.ForeColor = Color.FromArgb(119, 132, 147);
            adaptersLabel.BackColor = Color.Transparent;
            adaptersLabel.TextAlign = ContentAlignment.MiddleLeft;
            topologyCard.Controls.Add(adaptersLabel);

            snippetCard = new CardPanel();
            snippetCard.BackColor = DashboardPalette.CardBack;
            snippetCard.B3Style = true;
            snippetCard.Radius = 9;
            snippetCard.Visible = false;
            Controls.Add(snippetCard);

            snippetTitle = new Label();
            snippetTitle.AutoSize = false;
            snippetTitle.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Bold, GraphicsUnit.Point);
            snippetTitle.ForeColor = Color.FromArgb(232, 237, 243);
            snippetTitle.BackColor = Color.Transparent;
            snippetTitle.Text = UiLanguage.T("快速测试", "Quick test");
            snippetCard.Controls.Add(snippetTitle);

            qrConnect = AddSmallButton(this, UiLanguage.T("Kaelo 扫码", "Kaelo QR"), 402, 12, 96);
            qrConnect.Click += delegate { ShowQrConnectDialog(); };

            copySnippet = AddSmallButton(snippetCard, UiLanguage.T("复制命令", "Copy curl"), 0, 0, 76);
            copySnippet.Click += delegate
            {
                CopyValue(BuildCurlSnippet(false), "测试命令已复制", "Test command copied");
            };

            snippetCode = new SnippetCodeBox();
            snippetCode.Font = new Font("Consolas", 7.4F, FontStyle.Regular, GraphicsUnit.Point);
            snippetCard.Controls.Add(snippetCode);

            webEntryLabel = new Label();
            webEntryLabel.AutoSize = false;
            webEntryLabel.AutoEllipsis = true;
            webEntryLabel.Font = new Font("Consolas", 7.3F, FontStyle.Regular, GraphicsUnit.Point);
            webEntryLabel.ForeColor = Color.FromArgb(119, 132, 147);
            webEntryLabel.BackColor = Color.Transparent;
            webEntryLabel.TextAlign = ContentAlignment.MiddleLeft;
            snippetCard.Controls.Add(webEntryLabel);

            copyStatus = new Label();
            copyStatus.AutoSize = false;
            copyStatus.AutoEllipsis = true;
            copyStatus.Location = new Point(20, 256);
            copyStatus.Size = new Size(480, 16);
            copyStatus.Font = new Font("Microsoft YaHei UI", 7.1F, FontStyle.Regular, GraphicsUnit.Point);
            copyStatus.ForeColor = Color.FromArgb(78, 211, 154);
            copyStatus.BackColor = Color.Transparent;
            copyStatus.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(copyStatus);

            cancel = AddDialogButton(UiLanguage.T("取消", "Cancel"), 336, 282, 76, false);
            cancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            save = AddDialogButton(UiLanguage.T("保存", "Save"), 420, 282, 76, true);
            save.Click += delegate
            {
                if (ShareEnabled)
                {
                    string problem = LanShareNetwork.KeyProblem(ApiKey);
                    if (problem != null)
                    {
                        copyStatus.ForeColor = Color.FromArgb(240, 151, 151);
                        copyStatus.Text = KeyProblemText(problem);
                        keyInput.Focus();
                        return;
                    }
                }
                if (ShareEnabled && string.IsNullOrWhiteSpace(host))
                {
                    copyStatus.ForeColor = Color.FromArgb(240, 151, 151);
                    copyStatus.Text = UiLanguage.T("未检测到局域网 IPv4 地址，暂时无法开启。",
                        "No LAN IPv4 address found; sharing cannot be enabled.");
                    return;
                }
                DialogResult = DialogResult.OK;
                Close();
            };
            AcceptButton = save;
            CancelButton = cancel;

            WorkspaceLayout = delegate(int width, int height)
            {
                ApplyWorkspaceLayout(width, height);
            };

            RefreshState();
            Shown += delegate
            {
                Activate();
                BringToFront();
                SyncLiveTimers();
            };
        }

        private static int ScaledPx(int value, float scale)
        {
            return (int)Math.Round(value * scale);
        }

        private void SetAutoScrollMinHeight(int pixelHeight)
        {
            if (pixelHeight < 0) pixelHeight = 0;
            if (pixelHeight <= ClientSize.Height) pixelHeight = 0;
            if (pixelHeight == lastAutoScrollHeight) return;
            lastAutoScrollHeight = pixelHeight;
            AutoScrollMinSize = pixelHeight > 0 ? new Size(0, pixelHeight) : Size.Empty;
        }

        internal void AttachTunnelManager(
            CloudflareTunnelManager manager,
            Func<bool> serviceAvailableProvider,
            Func<bool> serviceStandbyProvider,
            int initialTabIndex,
            Action<int> onTabChanged)
        {
            if (manager == null || tunnelPage != null) return;
            tunnelManager = manager;
            onShareTabChanged = onTabChanged;
            activeShareTabIndex = initialTabIndex == 1 ? 1 : 0;

            shareTabPicker = new B3SegmentedPicker(
                UiLanguage.T("局域网", "LAN"),
                UiLanguage.T("公网隧道", "Public Tunnel"));
            shareTabPicker.Name = "shareTabPicker";
            shareTabPicker.TabIndex = 0;
            shareTabPicker.SetSelected(activeShareTabIndex, false);
            shareTabPicker.SelectedIndexChanged += delegate
            {
                SelectShareTab(shareTabPicker.SelectedIndex, true);
            };
            shareTabPicker.Visible = false;
            Controls.Add(shareTabPicker);

            tunnelPage = new CloudflareTunnelPage(
                manager, serviceAvailableProvider, serviceStandbyProvider, modelName);
            tunnelPage.Name = "cloudflareTunnelPage";
            tunnelPage.Visible = false;
            Controls.Add(tunnelPage);

            ApplyTabVisibility();
            if (hasWorkspaceLayout && lastWorkspaceWidth > 0 && lastWorkspaceHeight > 0)
            {
                ApplyWorkspaceLayout(lastWorkspaceWidth, lastWorkspaceHeight);
            }
        }

        internal void SelectShareTab(int index, bool notifyOwner = true)
        {
            if (shareTabPicker == null || tunnelPage == null) return;
            int next = index == 1 ? 1 : 0;
            if (activeShareTabIndex == next && shareTabPicker.SelectedIndex == next) return;
            activeShareTabIndex = next;
            if (shareTabPicker.SelectedIndex != next)
            {
                shareTabPicker.SetSelected(next, false);
            }
            UiPaint.Batch(this, delegate
            {
                ApplyTabVisibility();
                if (hasWorkspaceLayout && lastWorkspaceWidth > 0 && lastWorkspaceHeight > 0)
                {
                    ApplyWorkspaceLayout(lastWorkspaceWidth, lastWorkspaceHeight);
                }
            });
            if (notifyOwner && onShareTabChanged != null)
            {
                try { onShareTabChanged(activeShareTabIndex); } catch { }
            }
        }

        private void ApplyTabVisibility()
        {
            if (shareTabPicker == null || tunnelPage == null) return;
            bool showTabs = IsHostedInWindow;
            shareTabPicker.Visible = showTabs;
            bool lanVisible = !showTabs || activeShareTabIndex == 0;
            bool tunnelVisible = showTabs && activeShareTabIndex == 1;

            card.Visible = lanVisible;
            qrConnect.Visible = lanVisible;
            copyStatus.Visible = lanVisible;
            cancel.Visible = lanVisible;
            save.Visible = lanVisible;
            if (!lanVisible)
            {
                topologyCard.Visible = false;
                snippetCard.Visible = false;
            }
            tunnelPage.Visible = tunnelVisible;
            AcceptButton = lanVisible ? save : null;
            CancelButton = lanVisible ? cancel : null;
            SyncLiveTimers();
        }

        internal void ApplyLanguage()
        {
            if (IsDisposed) return;
            if (shareTabPicker != null)
            {
                shareTabPicker.SetLabels(
                    UiLanguage.T("局域网", "LAN"),
                    UiLanguage.T("公网隧道", "Public Tunnel"));
            }
            if (tunnelPage != null && !tunnelPage.IsDisposed)
            {
                tunnelPage.ApplyLanguage();
            }
            if (hasWorkspaceLayout && lastWorkspaceWidth > 0 && lastWorkspaceHeight > 0)
            {
                ApplyWorkspaceLayout(lastWorkspaceWidth, lastWorkspaceHeight);
            }
        }

        private void LayoutLanWorkspace(int width, int height, int w, int contentTop)
        {
            int availH = Math.Max(220, height - contentTop);
            int gap = availH >= 520 ? 12 : (availH >= 460 ? 6 : 2);
            int cardHeight = 198 + gap * 5;
            PlaceInPage(card, 1, contentTop, w, cardHeight);
            foreach (Control child in card.Controls)
            {
                Rectangle r = OriginalBounds(child);
                int x = r.X, cw = r.Width;
                if (child is FlatButton || child == accessToggle) x += w - 480;
                else if (x == 96 || r.Width >= 260) cw += w - 480;
                int row = r.Y < 45 ? 0 : r.Y < 75 ? 1 : r.Y < 98 ? 2 :
                          r.Y < 135 ? 3 : r.Y < 165 ? 4 : 5;
                PlaceInPage(child, x, r.Y + row * gap, cw, r.Height);
            }

            int minFooter = contentTop + cardHeight + 18;
            int footer = Math.Max(minFooter, height - 36);
            int companionTop = contentTop + cardHeight + (availH >= 420 ? 16 : 12);
            int companionH = footer - companionTop - 12;
            bool showCompanions = companionH >= 130 && w >= 480;
            topologyCard.Visible = showCompanions;
            snippetCard.Visible = showCompanions;
            if (showCompanions)
            {
                int colGap = 14;
                int leftW = Math.Max(220, (int)Math.Round((w - colGap) * 0.44));
                int rightW = Math.Max(240, w - colGap - leftW);
                PlaceInPage(topologyCard, 1, companionTop, leftW, companionH);
                PlaceInPage(snippetCard, 1 + leftW + colGap, companionTop, rightW, companionH);

                int padX = 16;
                int badgeW = 128;
                foreach (Control c in topologyCard.Controls)
                {
                    if (c.Name == "topologyHeading")
                        PlaceInPage(c, padX, 12, Math.Max(70, leftW - padX * 2 - badgeW - 4), 20);
                }
                PlaceInPage(topologyBadge, leftW - padX - badgeW, 12, badgeW, 20);
                int footH = 20;
                int visualTop = 38;
                int visualH = Math.Max(56, companionH - visualTop - footH - 12);
                PlaceInPage(topologyVisual, padX, visualTop, leftW - padX * 2, visualH);
                PlaceInPage(adaptersLabel, padX, companionH - footH - 10, leftW - padX * 2, footH);

                int copyBtnW = UiLanguage.English ? 80 : 72;
                PlaceInPage(snippetTitle, padX, 12, Math.Max(48, rightW - padX * 2 - copyBtnW - 8), 22);
                PlaceInPage(copySnippet, rightW - padX - copyBtnW, 10, copyBtnW, 24);
                int codeTop = 42;
                int codeH = Math.Max(58, companionH - codeTop - footH - 14);
                PlaceInPage(snippetCode, padX, codeTop, rightW - padX * 2, codeH);
                PlaceInPage(webEntryLabel, padX, companionH - footH - 10, rightW - padX * 2, footH);
            }

            PlaceInPage(qrConnect, 1, footer, 96, 32);
            PlaceInPage(copyStatus, 110, footer, Math.Max(40, width - 310), 32);
            PlaceInPage(cancel, width - 185, footer, 86, 32);
            PlaceInPage(save, width - 91, footer, 90, 32);
        }

        private void ApplyWorkspaceLayout(int width, int height)
        {
            if (layingOut || width < 40 || height < 40) return;
            layingOut = true;
            try
            {
                hasWorkspaceLayout = true;
                lastWorkspaceWidth = width;
                lastWorkspaceHeight = height;
                float scale = EffectiveScale;
                if (scale <= 0.01f) scale = 1f;
                int w = Math.Max(120, width - 2);
                title.Visible = false;

                bool showTabs = IsHostedInWindow && shareTabPicker != null && tunnelPage != null;
                int contentTop = 0;
                if (showTabs)
                {
                    int idealTabW = (int)Math.Ceiling(shareTabPicker.MeasureIdealWidth(scale) / scale);
                    int tabW = Math.Min(w, Math.Max(228, idealTabW + 12));
                    shareTabPicker.Visible = true;
                    PlaceInPage(shareTabPicker, 1, 0, tabW, 32);
                    contentTop = 42;
                }

                if (showTabs && activeShareTabIndex == 1)
                {
                    card.Visible = false;
                    topologyCard.Visible = false;
                    snippetCard.Visible = false;
                    qrConnect.Visible = false;
                    copyStatus.Visible = false;
                    cancel.Visible = false;
                    save.Visible = false;
                    tunnelPage.Visible = true;
                    int topPx = ScaledPx(contentTop, scale);
                    int tpW = Math.Max(120, ClientSize.Width);
                    int tpH = Math.Max(120, ClientSize.Height - topPx);
                    tunnelPage.SetBounds(0, topPx, tpW, tpH);
                    tunnelPage.LayoutForHost(tpW, tpH, scale);
                    SetAutoScrollMinHeight(0);
                }
                else
                {
                    if (tunnelPage != null) tunnelPage.Visible = false;
                    card.Visible = true;
                    qrConnect.Visible = true;
                    copyStatus.Visible = true;
                    cancel.Visible = true;
                    save.Visible = true;
                    LayoutLanWorkspace(width, height, w, contentTop);
                    SetAutoScrollMinHeight(ScaledPx(304 + contentTop, scale));
                }
                SyncLiveTimers();
            }
            finally
            {
                layingOut = false;
            }
        }

        internal void SyncServiceStatus(bool running, bool actualOn, bool known)
        {
            SyncServiceStatus(running, actualOn, known, port, modelName);
        }

        internal void SyncServiceStatus(bool running, bool actualOn, bool known, int livePort, string liveModel, bool isStandby = false, string idleAddress = null)
        {
            if (IsDisposed) return;
            if (tunnelPage != null && !tunnelPage.IsDisposed)
            {
                tunnelPage.SyncExternalContext(running, isStandby, liveModel);
            }
            int nextPort = livePort > 0 ? livePort : port;
            string nextModel = running ? (liveModel ?? "").Trim() : "";
            string boundHost = !string.IsNullOrEmpty(idleAddress) ? "http://" + idleAddress + ":" + nextPort : null;
            bool unchanged = serviceRunning == running &&
                actualEnabled == actualOn &&
                actualStateKnown == known &&
                port == nextPort && (boundHost == null || host == boundHost) &&
                string.Equals(modelName, nextModel, StringComparison.Ordinal);
            if (unchanged)
            {
                SyncLiveTimers();
                return;
            }
            serviceRunning = running;
            actualEnabled = actualOn;
            actualStateKnown = known;
            if (port != nextPort || boundHost != null)
            {
                port = nextPort;
                host = boundHost ?? LanShareNetwork.Host(port);
            }
            if (!string.Equals(modelName, nextModel, StringComparison.Ordinal))
            {
                modelName = nextModel;
                if (modelValue != null) modelValue.Text = modelName;
            }
            if (!IsLanCurrentlyActive)
            {
                recentPeers.Clear();
            }
            RefreshState();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (IsHostedInWindow)
            {
                UpdateLanScroll();
            }
        }

        protected override void OnUiScaleApplied()
        {
            base.OnUiScaleApplied();
            UpdateLanScroll();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            SyncLiveTimers();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (peerPollTimer != null)
                {
                    peerPollTimer.Stop();
                    peerPollTimer.Dispose();
                }
                if (topologyTip != null)
                {
                    topologyTip.Dispose();
                }
            }
            base.Dispose(disposing);
        }

        private bool IsLanCurrentlyActive
        {
            get { return actualStateKnown && actualEnabled && !string.IsNullOrWhiteSpace(host); }
        }

        private void SyncLiveTimers()
        {
            if (peerPollTimer == null || topologyVisual == null) return;
            bool lanTabShown = shareTabPicker == null || !IsHostedInWindow || activeShareTabIndex == 0;
            bool shouldPoll = IsHostedInWindow && Visible && lanTabShown &&
                topologyCard != null && topologyCard.Visible && IsLanCurrentlyActive;
            if (shouldPoll)
            {
                PollLivePeers();
                if (!peerPollTimer.Enabled) peerPollTimer.Start();
            }
            else
            {
                if (peerPollTimer.Enabled) peerPollTimer.Stop();
            }
            topologyVisual.SyncAnimation();
        }

        private void PollLivePeers()
        {
            if (IsDisposed || topologyVisual == null || !IsLanCurrentlyActive) return;
            DateTime now = DateTime.UtcNow;
            var activeNow = LanShareNetwork.ActiveRemotePeers(port);
            for (int i = 0; i < activeNow.Count; i++)
            {
                recentPeers[activeNow[i]] = now;
            }
            var expired = new System.Collections.Generic.List<string>();
            foreach (var kv in recentPeers)
            {
                if ((now - kv.Value).TotalSeconds > 25.0) expired.Add(kv.Key);
            }
            for (int i = 0; i < expired.Count; i++) recentPeers.Remove(expired[i]);

            var tcpIps = new System.Collections.Generic.List<string>(recentPeers.Keys);
            System.Collections.Generic.List<LanPeerInfo> presencePeers = null;
            if (LanShareNetwork.CompanionPeersOverride != null)
            {
                presencePeers = LanShareNetwork.CompanionPeersOverride();
            }
            else if (companionProvider != null)
            {
                LanCompanionService companion = companionProvider();
                if (companion != null) presencePeers = companion.ActivePeers();
            }

            var merged = LanCompanionService.MergePeers(tcpIps, presencePeers);
            topologyVisual.SetPeers(merged);

            if (topologyBadge != null)
            {
                topologyBadge.Text = FormatTopologyBadge(merged);
            }
            if (topologyTip != null)
            {
                string tip = FormatTopologyTooltip(merged);
                if (!string.Equals(tip, lastPeerTip, StringComparison.Ordinal))
                {
                    lastPeerTip = tip;
                    topologyTip.SetToolTip(topologyVisual, tip);
                }
            }
        }

        private static string FormatTopologyBadge(System.Collections.Generic.IList<LanPeerInfo> peers)
        {
            if (peers == null || peers.Count == 0)
            {
                return UiLanguage.T("● 局域网已开放", "● LAN active");
            }
            if (peers.Count == 1 && peers[0].Identified && !string.IsNullOrWhiteSpace(peers[0].DisplayName))
            {
                string name = peers[0].DisplayName;
                if (peers[0].IsGenerating)
                {
                    return UiLanguage.T("● " + name + " 对话中", "● " + name + " active");
                }
                return UiLanguage.T("● 已连接 " + name, "● " + name + " online");
            }
            return UiLanguage.T("● 已连接 " + peers.Count + " 台设备", "● " + peers.Count + " connected");
        }

        private static string FormatTopologyTooltip(System.Collections.Generic.IList<LanPeerInfo> peers)
        {
            if (peers == null || peers.Count == 0)
            {
                return UiLanguage.T("局域网服务运行中，等待客户端连接",
                    "LAN service active. Waiting for clients.");
            }
            var lines = new System.Collections.Generic.List<string>();
            lines.Add(UiLanguage.T("当前已连接设备：", "Connected devices:"));
            for (int i = 0; i < peers.Count; i++)
            {
                LanPeerInfo p = peers[i];
                if (p == null) continue;
                if (p.Identified)
                {
                    string kind = DeviceTypeLabel(p.DeviceType);
                    string detail = !string.IsNullOrWhiteSpace(p.DeviceModel)
                        ? kind + " · " + p.DeviceModel
                        : kind;
                    string state = p.IsGenerating
                        ? UiLanguage.T("对话中", "Generating")
                        : UiLanguage.T("已连接", "Connected");
                    string ipPart = string.IsNullOrWhiteSpace(p.Ip) ? "" : " — " + p.Ip;
                    lines.Add(p.DisplayName + "（" + detail + "）" + ipPart + " · " + state);
                }
                else
                {
                    lines.Add(p.Ip + " · " + UiLanguage.T("已连接", "Connected"));
                }
            }
            return string.Join("\n", lines.ToArray());
        }

        private static string DeviceTypeLabel(LanDeviceType deviceType)
        {
            if (deviceType == LanDeviceType.Phone) return UiLanguage.T("手机", "Phone");
            if (deviceType == LanDeviceType.Tablet) return UiLanguage.T("平板", "Tablet");
            if (deviceType == LanDeviceType.Desktop) return UiLanguage.T("电脑", "PC");
            return UiLanguage.T("设备", "Device");
        }

        private void ShowQrConnectDialog()
        {
            if (!IsLanCurrentlyActive || !ShareEnabled || ApiKey != appliedKey || LanShareNetwork.KeyProblem(ApiKey) != null) return;
            LanCompanionService companion = companionProvider != null ? companionProvider() : null;
            int presencePort = companion != null ? companion.PresencePort : 0;
            int discoveryPort = companion != null ? companion.DiscoveryPort : 0;
            string hostName = "";
            try { hostName = Environment.MachineName; } catch { }
            string uri = LanCompanionService.BuildConnectUri(
                host, ApiKey, modelName, presencePort, discoveryPort, hostName);
            using (var dlg = new LanQrDialog(uri, host, modelName, presencePort, discoveryPort))
            {
                dlg.ShowDialog(UiPrompt.TopOwner(this));
            }
        }

        private void UpdateLanScroll()
        {
            if (IsDisposed) return;
            float scale = EffectiveScale;
            if (scale <= 0.01f) scale = 1f;
            if (hasWorkspaceLayout) return; // workspace layout owns AutoScrollMinSize
            if (!IsHostedInWindow)
            {
                return;
            }
            int needed = (int)Math.Ceiling(304 * scale);
            SetAutoScrollMinHeight(needed > ClientSize.Height ? needed : 0);
        }

        private void RefreshState()
        {
            if (hostValue == null || pathValue == null || keyInput == null ||
                modelValue == null || copyStatus == null || copyHost == null || copyPath == null ||
                copyKey == null || copyModel == null || regenerate == null || save == null)
            {
                return;
            }
            bool actualOn = actualStateKnown && actualEnabled;

            string displayedHost = string.IsNullOrWhiteSpace(host)
                ? UiLanguage.T("未检测到局域网 IPv4 地址", "No LAN IPv4 address found")
                : (actualOn && addresses.Count > 0
                    ? host + "  ·  " + addresses[0].InterfaceName
                    : host);
            hostValue.Text = displayedHost;
            hostValue.ForeColor = actualOn
                ? DashboardPalette.Ink
                : (string.IsNullOrWhiteSpace(host)
                    ? DashboardPalette.Red
                    : DashboardPalette.Muted);
            pathValue.Text = LanShareNetwork.ChatPath;

            string keyProblem = LanShareNetwork.KeyProblem(ApiKey);
            bool keyReady = keyProblem == null;
            bool keyUsable = keyReady || keyProblem == "empty";
            if (!keyReady && keyProblem != "empty")
            {
                keyErrorShown = true;
                copyStatus.ForeColor = Color.FromArgb(240, 151, 151);
                copyStatus.Text = KeyProblemText(keyProblem);
            }
            else if (keyErrorShown)
            {
                keyErrorShown = false;
                copyStatus.Text = "";
            }

            copyHost.Enabled = actualOn && !string.IsNullOrWhiteSpace(host);
            copyPath.Enabled = actualOn;
            copyKey.Enabled = actualOn && keyReady && ApiKey == appliedKey;
            bool hasModel = serviceRunning && !string.IsNullOrWhiteSpace(modelName);
            modelValue.Text = hasModel ? modelName : UiLanguage.T("等待服务报告模型", "Waiting for model ID");
            copyModel.Enabled = actualOn && hasModel;
            regenerate.Enabled = ShareEnabled;
            save.Enabled = keyUsable && (!ShareEnabled ||
                (!string.IsNullOrWhiteSpace(host) && keyReady));
            bool restartPending = serviceRunning && actualStateKnown &&
                (actualEnabled != ShareEnabled || (actualOn && ApiKey != appliedKey));
            serviceValue.Text = !serviceRunning
                ? (actualOn ? UiLanguage.T("共享已开启 · 模型未启动", "LAN on · model stopped") : UiLanguage.T("未运行", "Stopped"))
                : (!actualStateKnown
                    ? UiLanguage.T("运行中", "Running")
                    : (restartPending
                        ? UiLanguage.T("运行中 · 重启后生效", "Running · restart to apply")
                        : UiLanguage.T("运行中 · 已生效", "Running · applied")));
            serviceValue.ForeColor = restartPending
                ? DashboardPalette.Warning
                : Color.FromArgb(224, 230, 237);
            UpdateCompanionCards(actualOn, restartPending, keyReady);
            if (string.IsNullOrEmpty(copyStatus.Text) || copyStatus.ForeColor == DashboardPalette.Muted)
            {
                copyStatus.ForeColor = DashboardPalette.Muted;
                copyStatus.Text = qrConnect.Enabled
                    ? UiLanguage.T("请用同一局域网内的 Kaelo 扫码", "Scan with Kaelo on the same LAN")
                    : !ShareEnabled ? UiLanguage.T("开启共享后可扫码", "Enable sharing to scan")
                    : !serviceRunning ? UiLanguage.T("保存并开启共享后可扫码", "Save sharing settings to scan")
                    : UiLanguage.T("共享设置生效后可扫码", "Apply settings to scan");
            }
            copyHost.Invalidate();
            copyPath.Invalidate();
            copyKey.Invalidate();
            copyModel.Invalidate();
            regenerate.Invalidate();
            save.Invalidate();
        }

        private void UpdateCompanionCards(bool actualOn, bool restartPending, bool keyReady)
        {
            if (topologyVisual == null || topologyBadge == null || adaptersLabel == null ||
                snippetCode == null || copySnippet == null || webEntryLabel == null)
            {
                return;
            }
            bool lanActive = actualOn && !string.IsNullOrWhiteSpace(host);
            bool lanPending = ShareEnabled && !lanActive;
            topologyVisual.SetState(port, lanActive, lanPending, keyReady && !string.IsNullOrWhiteSpace(ApiKey));

            if (lanActive)
            {
                topologyBadge.Text = FormatTopologyBadge(topologyVisual.PeersSnapshot());
                topologyBadge.ForeColor = Color.FromArgb(78, 211, 154);
            }
            else if (lanPending)
            {
                topologyBadge.Text = restartPending
                    ? UiLanguage.T("● 保存并重启生效", "● Restart to apply")
                    : UiLanguage.T("● 待生效", "● Pending");
                topologyBadge.ForeColor = Color.FromArgb(240, 179, 90);
            }
            else
            {
                topologyBadge.Text = UiLanguage.T("○ 仅本机访问", "○ Local only");
                topologyBadge.ForeColor = Color.FromArgb(119, 132, 147);
            }
            SyncLiveTimers();

            if (addresses.Count == 0)
            {
                adaptersLabel.Text = UiLanguage.T("未检测到可用局域网 IPv4", "No LAN IPv4 detected");
            }
            else
            {
                adaptersLabel.Text = addresses[0].Label;
            }

            snippetCode.SetContent(
                BuildCurlLines(true, false),
                BuildCurlLines(true, true),
                lanActive,
                lanPending);
            if (qrConnect != null)
            {
                qrConnect.Enabled = lanActive && ShareEnabled && keyReady && ApiKey == appliedKey;
                qrConnect.Invalidate();
            }
            copySnippet.Enabled = lanActive && ShareEnabled && keyReady && ApiKey == appliedKey;
            copySnippet.Invalidate();

            string webHost = string.IsNullOrWhiteSpace(host)
                ? "http://127.0.0.1:" + port + "/"
                : host + "/";
            webEntryLabel.Text = lanActive && !serviceRunning
                ? UiLanguage.T("可先配置客户端，启动模型后即可调用 API。", "Configure clients now. Start the model to use the API.")
                : lanActive
                ? UiLanguage.T("Web UI  " + webHost + "  (本机免密)", "Web UI  " + webHost + "  (local auto-auth)")
                : "Web UI  " + webHost;
        }

        private string BuildCurlSnippet(bool maskedDisplay)
        {
            string baseHost = string.IsNullOrWhiteSpace(host)
                ? "http://127.0.0.1:" + port
                : host;
            string shownKey = string.IsNullOrWhiteSpace(ApiKey) ? "<API_KEY>" : ApiKey;
            if (maskedDisplay && shownKey.Length > 18 && !shownKey.StartsWith("<", StringComparison.Ordinal))
            {
                shownKey = shownKey.Substring(0, 8) + "…" + shownKey.Substring(shownKey.Length - 6);
            }
            if (string.IsNullOrWhiteSpace(modelName))
                return string.Join("\n", BuildCurlLines(maskedDisplay, false));
            return "curl " + baseHost + "/v1" + LanShareNetwork.ChatPath + " \\\n" +
                   "  -H \"Authorization: Bearer " + shownKey + "\" \\\n" +
                   "  -H \"Content-Type: application/json\" \\\n" +
                   "  -d '{\"model\":\"" + modelName + "\",\"messages\":[{\"role\":\"user\",\"content\":\"Hi\"}]}'";
        }

        private string[] BuildCurlLines(bool maskedDisplay, bool compact)
        {
            string baseHost = string.IsNullOrWhiteSpace(host)
                ? "http://127.0.0.1:" + port
                : host;
            string shownKey = string.IsNullOrWhiteSpace(ApiKey) ? "<API_KEY>" : ApiKey;
            if (maskedDisplay && shownKey.Length > 18 && !shownKey.StartsWith("<", StringComparison.Ordinal))
            {
                shownKey = shownKey.Substring(0, 8) + "…" + shownKey.Substring(shownKey.Length - 6);
            }
            if (string.IsNullOrWhiteSpace(modelName))
                return new[] { "curl " + baseHost + "/v1/models \\", "  -H \"Authorization: Bearer " + shownKey + "\"" };
            if (compact)
            {
                return new[]
                {
                    "curl " + baseHost + "/v1" + LanShareNetwork.ChatPath + " \\",
                    "  -H \"Authorization: Bearer " + shownKey + "\" \\",
                    "  -H \"Content-Type: application/json\" \\",
                    "  -d '{\"model\":\"" + modelName + "\",\"messages\":[...]}'"
                };
            }
            return new[]
            {
                "curl " + baseHost + "/v1" + LanShareNetwork.ChatPath + " \\",
                "  -H \"Authorization: Bearer " + shownKey + "\" \\",
                "  -H \"Content-Type: application/json\" \\",
                "  -d '{",
                "    \"model\": \"" + modelName + "\",",
                "    \"messages\": [{\"role\": \"user\", \"content\": \"Hi\"}]",
                "  }'"
            };
        }

        private void SetApiKey(string value, string chinese, string english)
        {
            ApiKey = (value ?? "").Trim();
            if (!string.Equals(keyInput.Text, ApiKey, StringComparison.Ordinal))
            {
                keyInput.Text = ApiKey;
            }
            RefreshState();
            copyStatus.ForeColor = Color.FromArgb(78, 211, 154);
            copyStatus.Text = UiLanguage.T(chinese, english);
        }

        private string KeyProblemText(string problem)
        {
            if (problem == "short")
            {
                return UiLanguage.T("至少 5 位；仅字母、数字和 - _ .",
                    "At least 5 characters: letters, digits, - _ . only");
            }
            if (problem == "long")
            {
                return UiLanguage.T("最多 128 位", "At most 128 characters");
            }
            if (problem == "chars")
            {
                return UiLanguage.T("只能使用字母、数字和 - _ .",
                    "Use letters, digits, - _ . only");
            }
            return UiLanguage.T("留空将自动生成", "Leave empty to auto-generate");
        }

        private void CopyValue(string text, string chinese, string english)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }
            try
            {
                Clipboard.SetText(text);
                copyStatus.ForeColor = Color.FromArgb(78, 211, 154);
                copyStatus.Text = UiLanguage.T(chinese, english);
            }
            catch (Exception ex)
            {
                copyStatus.ForeColor = Color.FromArgb(240, 151, 151);
                copyStatus.Text = ex.Message;
            }
        }

        private static void AddDivider(Control parent, int y)
        {
            var divider = new Panel();
            divider.Location = new Point(16, y);
            divider.Size = new Size(448, 1);
            divider.BackColor = DashboardPalette.InnerLine;
            parent.Controls.Add(divider);
        }

        private static void AddRowLabel(Control parent, string text, int y)
        {
            var label = new Label();
            label.AutoSize = false;
            label.Location = new Point(16, y);
            label.Size = new Size(72, 15);
            label.Font = new Font("Microsoft YaHei UI", 7.1F, FontStyle.Regular, GraphicsUnit.Point);
            label.ForeColor = Color.FromArgb(119, 132, 147);
            label.BackColor = Color.Transparent;
            label.Text = text;
            parent.Controls.Add(label);
        }

        private static Label AddValueLabel(Control parent, int x, int y, int width, int height, float size)
        {
            var label = new Label();
            label.AutoSize = false;
            label.AutoEllipsis = true;
            label.Location = new Point(x, y);
            label.Size = new Size(width, height);
            label.Font = new Font("Microsoft YaHei UI", size, FontStyle.Regular, GraphicsUnit.Point);
            label.ForeColor = Color.FromArgb(224, 230, 237);
            label.BackColor = Color.Transparent;
            parent.Controls.Add(label);
            return label;
        }

        private static FlatButton AddSmallButton(Control parent, string text, int x, int y, int width)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(width, 24);
            button.B3Variant = B3ButtonVariant.Secondary;
            button.Font = new Font("Microsoft YaHei UI", 7.1F, FontStyle.Regular, GraphicsUnit.Point);
            button.Cursor = Cursors.Hand;
            parent.Controls.Add(button);
            // Buttons sit above the row labels: a transparent label repaints the card
            // background inside its bounds and would crop the button edge.
            button.BringToFront();
            return button;
        }

        private FlatButton AddDialogButton(string text, int x, int y, int width, bool primary)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(width, 28);
            button.B3Variant = primary ? B3ButtonVariant.Primary : B3ButtonVariant.Secondary;
            button.Font = new Font("Microsoft YaHei UI", 8F,
                primary ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            button.Cursor = Cursors.Hand;
            Controls.Add(button);
            return button;
        }

        /// <summary>
        /// Live vector LAN access topology visual (Host PC -> Auth/Flow Links -> LAN Devices).
        /// Fans out into multiple device nodes with "... +N" overflow condensation and
        /// bidirectional packet-exchange animation while running.
        /// </summary>
        private sealed class LanTopologyVisual : Control
        {
            private int port = 8081;
            private bool active;
            private bool pending;
            private bool hasKey;
            private readonly System.Collections.Generic.List<LanPeerInfo> peers =
                new System.Collections.Generic.List<LanPeerInfo>();
            private readonly Timer animTimer;
            private float flowPhase;

            internal int PeerCount { get { return peers.Count; } }

            internal System.Collections.Generic.List<LanPeerInfo> PeersSnapshot()
            {
                var copy = new System.Collections.Generic.List<LanPeerInfo>(peers.Count);
                for (int i = 0; i < peers.Count; i++) copy.Add(peers[i].Clone());
                return copy;
            }

            internal LanTopologyVisual()
            {
                SetStyle(ControlStyles.UserPaint |
                         ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.ResizeRedraw |
                         ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;

                animTimer = new Timer();
                animTimer.Interval = 33;
                animTimer.Tick += delegate
                {
                    if (!active || !Visible || IsDisposed || !UiMotion.Enabled)
                    {
                        animTimer.Stop();
                        return;
                    }
                    flowPhase += 0.015f;
                    if (flowPhase >= 1f) flowPhase -= 1f;
                    Invalidate();
                };
            }

            internal void SetState(int listenPort, bool lanActive, bool lanPending, bool keyReady)
            {
                bool changed = port != listenPort || active != lanActive || pending != lanPending || hasKey != keyReady;
                port = listenPort;
                active = lanActive;
                pending = lanPending;
                hasKey = keyReady;
                if (!active && peers.Count > 0)
                {
                    peers.Clear();
                    changed = true;
                }
                SyncAnimation();
                if (changed) Invalidate();
            }

            internal void SetPeers(System.Collections.Generic.IList<LanPeerInfo> nextPeers)
            {
                bool same = nextPeers != null && nextPeers.Count == peers.Count;
                if (same)
                {
                    for (int i = 0; i < peers.Count; i++)
                    {
                        LanPeerInfo a = peers[i];
                        LanPeerInfo b = nextPeers[i];
                        if (b == null ||
                            a.Identified != b.Identified ||
                            a.DeviceType != b.DeviceType ||
                            !string.Equals(a.Ip, b.Ip, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(a.DisplayName, b.DisplayName, StringComparison.Ordinal) ||
                            !string.Equals(a.DeviceModel, b.DeviceModel, StringComparison.Ordinal) ||
                            !string.Equals(a.Status, b.Status, StringComparison.OrdinalIgnoreCase))
                        {
                            same = false;
                            break;
                        }
                    }
                }
                if (same) return;
                peers.Clear();
                if (nextPeers != null)
                {
                    for (int i = 0; i < nextPeers.Count; i++)
                    {
                        if (nextPeers[i] != null) peers.Add(nextPeers[i].Clone());
                    }
                }
                Invalidate();
            }

            internal void SetAnimationPhaseForPreview(float phase)
            {
                flowPhase = phase - (float)Math.Floor(phase);
                Invalidate();
            }

            internal void SyncAnimation()
            {
                bool shouldRun = active && Visible && IsHandleCreated && !IsDisposed && UiMotion.Enabled;
                if (shouldRun)
                {
                    if (!animTimer.Enabled) animTimer.Start();
                }
                else
                {
                    if (animTimer.Enabled) animTimer.Stop();
                }
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                SyncAnimation();
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                SyncAnimation();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && animTimer != null)
                {
                    animTimer.Stop();
                    animTimer.Dispose();
                }
                base.Dispose(disposing);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                float s = UiScale.For(this);
                int w = Width;
                int h = Height;
                if (w < 80 || h < 36) return;

                Color nodeFill = DashboardPalette.Mix(DashboardPalette.WorkspaceBack, DashboardPalette.CardBack, 0.25f);
                Color linkColor = active
                    ? DashboardPalette.Green
                    : (pending ? DashboardPalette.Accent : DashboardPalette.Stroke);
                Color nodeEdge = active ? DashboardPalette.SelectionEdge : DashboardPalette.Stroke;

                bool showCaption = false;
                int captionH = 0;
                int diagramH = h;
                int nodeW = Math.Max((int)Math.Round(78f * s), Math.Min((int)Math.Round(106f * s), w / 3 + (int)Math.Round(4f * s)));
                int nodeH = Math.Max((int)Math.Round(50f * s), Math.Min((int)Math.Round(72f * s), diagramH - (int)Math.Round(6f * s)));
                int cy = diagramH / 2;
                int nodeY = cy - nodeH / 2;
                RectangleF leftNode = new RectangleF(2f * s, nodeY, nodeW, nodeH);

                if (active && peers.Count >= 2)
                {
                    DrawMultiPeerTopology(g, s, leftNode, nodeFill, nodeEdge, w, diagramH);
                }
                else
                {
                    RectangleF rightNode = new RectangleF(w - nodeW - 2f * s, nodeY, nodeW, nodeH);
                    float x1 = leftNode.Right + 6f * s;
                    float x2 = rightNode.Left - 6f * s;
                    if (x2 > x1 + 10f * s)
                    {
                        if (active)
                        {
                            // Clean dual bidirectional data-transfer rails (no center pill obstructing flow)
                            float laneGap = Math.Max(4.5f * s, Math.Min(7f * s, nodeH * 0.12f));
                            float yOut = cy - laneGap;
                            float yIn = cy + laneGap;
                            Color outCol = DashboardPalette.Green;
                            Color inCol = UiTheme.IsLight
                                ? Color.FromArgb(204, 128, 24)
                                : DashboardPalette.PrimaryFill;

                            using (var outLine = new Pen(Color.FromArgb(105, outCol), Math.Max(1.2f, 1.4f * s)))
                            using (var inLine = new Pen(Color.FromArgb(95, inCol), Math.Max(1.2f, 1.4f * s)))
                            {
                                g.DrawLine(outLine, x1, yOut, x2, yOut);
                                g.DrawLine(inLine, x1, yIn, x2, yIn);
                            }

                            // Subtle directional arrow tips on each channel
                            DrawArrowTip(g, s, x2, yOut, true, outCol);
                            DrawArrowTip(g, s, x1, yIn, false, inCol);

                            // Continuous staggered comet packets gliding left->right (response) & right->left (request)
                            float dx = x2 - x1;
                            PointF o0 = new PointF(x1, yOut);
                            PointF o1 = new PointF(x1 + dx * 0.33f, yOut);
                            PointF o2 = new PointF(x1 + dx * 0.67f, yOut);
                            PointF o3 = new PointF(x2, yOut);
                            DrawDataStreak(g, s, o0, o1, o2, o3, flowPhase, outCol);
                            DrawDataStreak(g, s, o0, o1, o2, o3, (flowPhase + 0.5f) % 1f, outCol);

                            PointF i0 = new PointF(x2, yIn);
                            PointF i1 = new PointF(x2 - dx * 0.33f, yIn);
                            PointF i2 = new PointF(x2 - dx * 0.67f, yIn);
                            PointF i3 = new PointF(x1, yIn);
                            DrawDataStreak(g, s, i0, i1, i2, i3, (flowPhase + 0.25f) % 1f, inCol);
                            DrawDataStreak(g, s, i0, i1, i2, i3, (flowPhase + 0.75f) % 1f, inCol);

                            DrawAnchorDot(g, s, x1, yOut, outCol, true);
                            DrawAnchorDot(g, s, x2, yIn, inCol, false);
                        }
                        else
                        {
                            // Clean static dashed connection line when stopped/pending/local-only
                            using (var pen = new Pen(linkColor, Math.Max(1.4f, 1.6f * s)))
                            {
                                pen.DashStyle = System.Drawing.Drawing2D.DashStyle.Dash;
                                g.DrawLine(pen, x1, cy, x2, cy);
                            }
                            DrawAnchorDot(g, s, x1, cy, linkColor, false);
                            DrawAnchorDot(g, s, x2, cy, linkColor, false);
                        }
                    }

                    // Host PC node & single right peer node
                    DrawNode(g, s, leftNode, nodeFill, nodeEdge, true, LanDeviceType.Desktop,
                        UiLanguage.T("本机服务", "This PC"), ":" + port, false);
                    if (active && peers.Count == 1)
                    {
                        LanPeerInfo peer = peers[0];
                        Color peerEdge = peer.IsGenerating ? DashboardPalette.Accent : DashboardPalette.Green;
                        string peerTitle = string.IsNullOrWhiteSpace(peer.DisplayName) ? peer.Ip : peer.DisplayName;
                        string peerSub = FormatSinglePeerSubtitle(peer);
                        DrawNode(g, s, rightNode, nodeFill, peerEdge, false, peer.DeviceType,
                            peerTitle, peerSub, peer.IsGenerating);
                    }
                    else
                    {
                        string peerSub = active
                            ? UiLanguage.T("等待连接", "Ready")
                            : (pending ? UiLanguage.T("待生效", "Pending") : UiLanguage.T("已隔离", "Blocked"));
                        DrawNode(g, s, rightNode, nodeFill,
                            active ? DashboardPalette.Green : (pending ? DashboardPalette.SelectionEdge : DashboardPalette.Stroke),
                            false, LanDeviceType.Unknown,
                            UiLanguage.T("局域网设备", "LAN devices"),
                            peerSub, false);
                    }
                }

                if (showCaption)
                {
                    string caption = active
                        ? (peers.Count > 0
                            ? UiLanguage.T("实时交互中  ·  OpenAI 兼容 API  ·  Bearer 鉴权", "Live traffic  ·  OpenAI-compatible API  ·  Bearer auth")
                            : UiLanguage.T("OpenAI 兼容 API  ·  使用地址和 API Key 连接", "OpenAI-compatible API  ·  Connect with URL and API key"))
                        : (pending
                            ? UiLanguage.T("已开启共享  ·  保存后应用共享设置", "Sharing enabled  ·  save to apply")
                            : UiLanguage.T("回环监听  ·  仅本机 127.0.0.1 可访问", "Loopback only  ·  127.0.0.1 local access"));
                    Font cf = B3Fonts.ScaledTextPx(10.5f, FontStyle.Regular, s);
                    try
                    {
                        Rectangle capRect = new Rectangle(0, diagramH + (int)Math.Round(2f * s), w, captionH - (int)Math.Round(2f * s));
                        TextRenderer.DrawText(g, caption, cf, capRect, DashboardPalette.Muted,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    }
                    finally { cf.Dispose(); }
                }
            }

            private void DrawMultiPeerTopology(Graphics g, float s, RectangleF leftNode,
                Color nodeFill, Color nodeEdge, int w, int diagramH)
            {
                int rightW = Math.Max((int)Math.Round(96f * s), Math.Min((int)Math.Round(124f * s), w / 2 - (int)Math.Round(14f * s)));
                float rightX = w - rightW - 2f * s;
                float pillH = Math.Max(20f * s, Math.Min(25f * s, (diagramH - 10f * s) / 2.3f));
                float pillGap = Math.Max(4f * s, 6f * s);
                int maxSlots = Math.Max(2, Math.Min(3, (int)Math.Floor((diagramH + pillGap - 4f * s) / (pillH + pillGap))));

                bool hasOverflow = peers.Count > maxSlots;
                int visibleSlots = hasOverflow ? maxSlots : peers.Count;
                int directCount = hasOverflow ? (maxSlots - 1) : peers.Count;
                int overflowCount = hasOverflow ? (peers.Count - directCount) : 0;

                float totalH = visibleSlots * pillH + (visibleSlots - 1) * pillGap;
                float startY = Math.Max(2f * s, (diagramH - totalH) * 0.5f);

                float x1 = leftNode.Right + 5f * s;
                float cy = leftNode.Y + leftNode.Height * 0.5f;
                float x2 = rightX - 5f * s;
                float dx = Math.Max(12f * s, x2 - x1);

                // Draw Bezier branches + bidirectional live data pulses first
                for (int i = 0; i < visibleSlots; i++)
                {
                    float py = startY + i * (pillH + pillGap) + pillH * 0.5f;
                    bool isOverflowSlot = hasOverflow && i == visibleSlots - 1;
                    PointF p0 = new PointF(x1, cy);
                    PointF p1 = new PointF(x1 + dx * 0.45f, cy);
                    PointF p2 = new PointF(x2 - dx * 0.45f, py);
                    PointF p3 = new PointF(x2, py);

                    Color branchColor = isOverflowSlot ? DashboardPalette.Accent : DashboardPalette.Green;
                    using (var pen = new Pen(Color.FromArgb(145, branchColor), Math.Max(1.3f, 1.5f * s)))
                    {
                        if (isOverflowSlot) pen.DashStyle = System.Drawing.Drawing2D.DashStyle.Dot;
                        g.DrawBezier(pen, p0, p1, p2, p3);
                    }

                    float offset = i * 0.27f;
                    float fwdT = (flowPhase + offset) % 1f;
                    float bwdT = (flowPhase + 0.5f + offset) % 1f;
                    Color inCol = UiTheme.IsLight
                        ? Color.FromArgb(204, 128, 24)
                        : DashboardPalette.PrimaryFill;
                    DrawDataStreak(g, s, p0, p1, p2, p3, fwdT, DashboardPalette.Green);
                    DrawDataStreak(g, s, p3, p2, p1, p0, bwdT, inCol);
                    DrawAnchorDot(g, s, x2, py, branchColor, false);
                }
                DrawAnchorDot(g, s, x1, cy, DashboardPalette.Green, true);

                // Draw host node on left
                DrawNode(g, s, leftNode, nodeFill, nodeEdge, true, LanDeviceType.Desktop,
                    UiLanguage.T("本机服务", "This PC"), ":" + port, false);

                // Draw stacked device pills + optional "... +N" overflow pill on right
                Font ipFont = B3Fonts.ScaledNumericPx(10f, FontStyle.Regular, s);
                Font nameFont = B3Fonts.ScaledTextPx(10.5f, FontStyle.Bold, s);
                Font ovFont = B3Fonts.ScaledTextPx(10.5f, FontStyle.Bold, s);
                try
                {
                    for (int i = 0; i < visibleSlots; i++)
                    {
                        float py = startY + i * (pillH + pillGap);
                        RectangleF pr = new RectangleF(rightX, py, rightW, pillH);
                        bool isOverflowSlot = hasOverflow && i == visibleSlots - 1;
                        LanPeerInfo peer = isOverflowSlot ? null : peers[i];
                        bool busyPeer = peer != null && peer.IsGenerating;

                        Color fill = isOverflowSlot ? DashboardPalette.SelectionBack : nodeFill;
                        Color edge = isOverflowSlot
                            ? DashboardPalette.SelectionEdge
                            : (busyPeer ? DashboardPalette.Accent : DashboardPalette.Green);
                        using (var path = CardPanel.RoundRectF(pr, 6f * s))
                        using (var br = new SolidBrush(fill))
                        using (var pen = new Pen(edge, Math.Max(1f, s)))
                        {
                            g.FillPath(br, path);
                            g.DrawPath(pen, path);
                        }

                        if (isOverflowSlot)
                        {
                            string ovText = UiLanguage.T("… +" + overflowCount + " 台", "… +" + overflowCount);
                            TextRenderer.DrawText(g, ovText, ovFont, Rectangle.Round(pr), DashboardPalette.Accent,
                                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                        }
                        else
                        {
                            Color iconCol = busyPeer ? DashboardPalette.Accent : DashboardPalette.Green;
                            int tx;
                            if (peer.DeviceType == LanDeviceType.Phone)
                            {
                                float pw = 6.4f * s;
                                float ph = 10.6f * s;
                                float px = pr.X + 7f * s;
                                float pTop = pr.Y + (pr.Height - ph) * 0.5f;
                                DrawPhoneGlyph(g, s, px, pTop, pw, ph, iconCol);
                                tx = (int)Math.Round(px + pw + 5f * s);
                            }
                            else if (peer.DeviceType == LanDeviceType.Tablet || peer.DeviceType == LanDeviceType.Desktop)
                            {
                                float sw = 9.2f * s;
                                float sh = 7.2f * s;
                                float sx = pr.X + 6.5f * s;
                                float sTop = pr.Y + (pr.Height - sh) * 0.5f;
                                using (var pen = new Pen(iconCol, Math.Max(1.1f, 1.15f * s)))
                                {
                                    g.DrawRectangle(pen, sx, sTop, sw, sh);
                                }
                                tx = (int)Math.Round(sx + sw + 5f * s);
                            }
                            else
                            {
                                float dotD = 5f * s;
                                float dotX = pr.X + 7f * s;
                                float dotY = pr.Y + (pr.Height - dotD) * 0.5f;
                                using (var db = new SolidBrush(iconCol))
                                {
                                    g.FillEllipse(db, dotX, dotY, dotD, dotD);
                                }
                                tx = (int)Math.Round(dotX + dotD + 5f * s);
                            }
                            Rectangle tr = new Rectangle(tx, (int)Math.Round(pr.Y),
                                Math.Max(12, (int)Math.Round(pr.Right - tx - 5f * s)), (int)Math.Round(pr.Height));
                            string labelText = string.IsNullOrWhiteSpace(peer.DisplayName) ? peer.Ip : peer.DisplayName;
                            TextRenderer.DrawText(g, labelText, peer.Identified ? nameFont : ipFont, tr, DashboardPalette.Ink,
                                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                        }
                    }
                }
                finally
                {
                    ipFont.Dispose();
                    nameFont.Dispose();
                    ovFont.Dispose();
                }
            }

            private static PointF EvalBezier(PointF p0, PointF p1, PointF p2, PointF p3, float t)
            {
                float u = 1f - t;
                float tt = t * t;
                float uu = u * u;
                float uuu = uu * u;
                float ttt = tt * t;
                float x = uuu * p0.X + 3f * uu * t * p1.X + 3f * u * tt * p2.X + ttt * p3.X;
                float y = uuu * p0.Y + 3f * uu * t * p1.Y + 3f * u * tt * p2.Y + ttt * p3.Y;
                return new PointF(x, y);
            }

            private static void DrawArrowTip(Graphics g, float s, float x, float y, bool pointRight, Color color)
            {
                float dir = pointRight ? -1f : 1f;
                float len = 4.2f * s;
                float halfH = 2.6f * s;
                using (var pen = new Pen(Color.FromArgb(180, color), Math.Max(1.2f, 1.3f * s)))
                {
                    pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    g.DrawLine(pen, x + dir * len, y - halfH, x, y);
                    g.DrawLine(pen, x + dir * len, y + halfH, x, y);
                }
            }

            private static void DrawDataStreak(Graphics g, float s, PointF p0, PointF p1, PointF p2, PointF p3,
                float t, Color color)
            {
                // Elongated comet-like data packet gliding smoothly along the Bezier/line path
                float edgeFade = Math.Min(1f, Math.Min(t * 6f, (1f - t) * 6f));
                if (edgeFade <= 0.02f) return;

                int segments = 6;
                float tailSpan = 0.22f;
                for (int i = segments; i >= 1; i--)
                {
                    float ta = t - (tailSpan * i / segments);
                    float tb = t - (tailSpan * (i - 1) / segments);
                    if (tb <= 0.01f || ta >= 0.99f) continue;
                    ta = Math.Max(0.01f, Math.Min(0.99f, ta));
                    tb = Math.Max(0.01f, Math.Min(0.99f, tb));
                    PointF a = EvalBezier(p0, p1, p2, p3, ta);
                    PointF b = EvalBezier(p0, p1, p2, p3, tb);
                    float frac = 1f - (float)i / (segments + 1);
                    int alpha = Math.Max(10, Math.Min(255, (int)Math.Round(230f * edgeFade * frac * frac)));
                    float width = (1.6f + 1.8f * frac) * s;
                    using (var pen = new Pen(Color.FromArgb(alpha, color), Math.Max(1.2f, width)))
                    {
                        pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                        pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                        g.DrawLine(pen, a, b);
                    }
                }

                // Bright packet head + subtle soft halo
                PointF head = EvalBezier(p0, p1, p2, p3, t);
                float haloR = 4.4f * s;
                int haloA = Math.Max(8, Math.Min(120, (int)Math.Round(72f * edgeFade)));
                using (var hb = new SolidBrush(Color.FromArgb(haloA, color)))
                {
                    g.FillEllipse(hb, head.X - haloR, head.Y - haloR, haloR * 2f, haloR * 2f);
                }
                float headR = 2.4f * s;
                int headA = Math.Max(20, Math.Min(255, (int)Math.Round(250f * edgeFade)));
                using (var br = new SolidBrush(Color.FromArgb(headA, color)))
                {
                    g.FillEllipse(br, head.X - headR, head.Y - headR, headR * 2f, headR * 2f);
                }
            }

            private void DrawAnchorDot(Graphics g, float s, float x, float y, Color color, bool pulseHalo)
            {
                if (pulseHalo)
                {
                    float haloWave = 0.5f + 0.5f * (float)Math.Sin(flowPhase * Math.PI * 2.0);
                    float hr = (4.2f + 1.8f * haloWave) * s;
                    int ha = (int)Math.Round(34 + 34 * (1f - haloWave));
                    using (var hb = new SolidBrush(Color.FromArgb(ha, color)))
                    {
                        g.FillEllipse(hb, x - hr, y - hr, hr * 2f, hr * 2f);
                    }
                }
                float dotR = 2.5f * s;
                using (var dotBrush = new SolidBrush(color))
                {
                    g.FillEllipse(dotBrush, x - dotR, y - dotR, dotR * 2f, dotR * 2f);
                }
            }

            private static string FormatSinglePeerSubtitle(LanPeerInfo peer)
            {
                if (peer == null) return UiLanguage.T("已连接", "Connected");
                if (peer.DeviceType == LanDeviceType.Phone)
                {
                    return peer.IsGenerating
                        ? UiLanguage.T("手机 · 对话中", "Phone · active")
                        : UiLanguage.T("手机 · 已连接", "Phone · online");
                }
                if (peer.DeviceType == LanDeviceType.Tablet)
                {
                    return peer.IsGenerating
                        ? UiLanguage.T("平板 · 对话中", "Tablet · active")
                        : UiLanguage.T("平板 · 已连接", "Tablet · online");
                }
                if (peer.DeviceType == LanDeviceType.Desktop)
                {
                    return peer.IsGenerating
                        ? UiLanguage.T("电脑 · 对话中", "PC · active")
                        : UiLanguage.T("电脑 · 已连接", "PC · online");
                }
                return peer.IsGenerating
                    ? UiLanguage.T("对话中", "Active")
                    : UiLanguage.T("已连接", "Connected");
            }

            private static void DrawPhoneGlyph(Graphics g, float s, float x, float y, float w, float h, Color color)
            {
                RectangleF body = new RectangleF(x, y, w, h);
                using (var path = CardPanel.RoundRectF(body, Math.Max(1.6f, 2.0f * s)))
                using (var pen = new Pen(color, Math.Max(1.1f, 1.25f * s)))
                {
                    g.DrawPath(pen, path);
                    // Top speaker pill
                    float spkW = Math.Max(2f * s, w * 0.34f);
                    float spkY = y + Math.Max(1.8f * s, h * 0.16f);
                    g.DrawLine(pen, x + (w - spkW) * 0.5f, spkY, x + (w + spkW) * 0.5f, spkY);
                    // Bottom home indicator
                    float barW = Math.Max(2.2f * s, w * 0.40f);
                    float barY = y + h - Math.Max(2.0f * s, h * 0.16f);
                    g.DrawLine(pen, x + (w - barW) * 0.5f, barY, x + (w + barW) * 0.5f, barY);
                }
            }

            private void DrawNode(Graphics g, float s, RectangleF rect, Color fill, Color edge,
                bool hostIcon, LanDeviceType deviceType, string title, string sub, bool busyAccent)
            {
                using (var path = CardPanel.RoundRectF(rect, 7f * s))
                using (var br = new SolidBrush(fill))
                using (var pen = new Pen(edge, Math.Max(1f, s)))
                {
                    g.FillPath(br, path);
                    g.DrawPath(pen, path);
                }

                // Vertically center icon + 2 text lines inside the node box
                bool isPhone = !hostIcon && deviceType == LanDeviceType.Phone;
                float icW = isPhone ? 10.5f * s : 16f * s;
                float icH = isPhone ? 15.5f * s : 11f * s;
                float gapAfterIcon = isPhone ? 4f * s : 6f * s;
                float contentH = icH + gapAfterIcon + 16f * s + 14f * s;
                float icX = rect.X + (rect.Width - icW) * 0.5f;
                float icY = rect.Y + Math.Max(5f * s, (rect.Height - contentH) * 0.5f);
                Color icCol = hostIcon
                    ? DashboardPalette.Accent
                    : (busyAccent
                        ? DashboardPalette.Accent
                        : (active ? DashboardPalette.Green : (pending ? DashboardPalette.Accent : DashboardPalette.Muted)));

                if (isPhone)
                {
                    DrawPhoneGlyph(g, s, icX, icY, icW, icH, icCol);
                }
                else
                {
                    using (var pen = new Pen(icCol, Math.Max(1.2f, 1.3f * s)))
                    {
                        if (hostIcon || deviceType == LanDeviceType.Desktop)
                        {
                            g.DrawRectangle(pen, icX, icY, icW, icH);
                            g.DrawLine(pen, icX + icW * 0.25f, icY + icH + 3f * s, icX + icW * 0.75f, icY + icH + 3f * s);
                        }
                        else if (deviceType == LanDeviceType.Tablet)
                        {
                            using (var tp = CardPanel.RoundRectF(new RectangleF(icX + 1f * s, icY, icW - 2f * s, icH + 1f * s), 2f * s))
                            {
                                g.DrawPath(pen, tp);
                            }
                            float dotY = icY + icH - 1.2f * s;
                            g.DrawLine(pen, icX + icW * 0.42f, dotY, icX + icW * 0.58f, dotY);
                        }
                        else
                        {
                            g.DrawRectangle(pen, icX, icY, icW * 0.65f, icH);
                            g.DrawRectangle(pen, icX + icW * 0.52f, icY + 2f * s, icW * 0.48f, icH - 1f * s);
                        }
                    }
                }

                Font tf = B3Fonts.ScaledTextPx(11f, FontStyle.Bold, s);
                Font sf = B3Fonts.ScaledNumericPx(10f, FontStyle.Regular, s);
                try
                {
                    int ty = (int)Math.Round(icY + icH + gapAfterIcon);
                    TextRenderer.DrawText(g, title, tf,
                        new Rectangle((int)rect.X + 2, ty, (int)rect.Width - 4, (int)Math.Round(16f * s)),
                        DashboardPalette.Ink,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    Color subColor = busyAccent ? DashboardPalette.Accent : DashboardPalette.Muted;
                    TextRenderer.DrawText(g, sub, sf,
                        new Rectangle((int)rect.X + 2, ty + (int)Math.Round(15f * s), (int)rect.Width - 4, (int)Math.Round(14f * s)),
                        subColor,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }
                finally
                {
                    tf.Dispose();
                    sf.Dispose();
                }
            }
        }

        /// <summary>
        /// Owner-drawn inset code block so the rounded surface paints underneath
        /// crisp multi-line monospace text in both Light and Dark themes.
        /// </summary>
        private sealed class SnippetCodeBox : Control
        {
            private string[] fullLines = new string[0];
            private string[] compactLines = new string[0];
            private bool active;
            private bool pending;

            internal SnippetCodeBox()
            {
                SetStyle(ControlStyles.UserPaint |
                         ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.ResizeRedraw |
                         ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
            }

            internal void SetContent(string[] full, string[] compact, bool isActive, bool isPending)
            {
                fullLines = full ?? new string[0];
                compactLines = compact ?? fullLines;
                active = isActive;
                pending = isPending;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                float s = UiScale.For(this);
                Color fillCol = DashboardPalette.Mix(DashboardPalette.WorkspaceBack, DashboardPalette.CardBack, 0.30f);
                RectangleF rect = new RectangleF(0.5f, 0.5f, Math.Max(1f, Width - 1f), Math.Max(1f, Height - 1f));
                using (var path = CardPanel.RoundRectF(rect, 6f * s))
                using (var fill = new SolidBrush(fillCol))
                using (var pen = new Pen(DashboardPalette.InnerLine, Math.Max(1f, s)))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(pen, path);
                }

                // Subtle left status rail inside the inset code box
                if (active || pending)
                {
                    Color railCol = active ? DashboardPalette.Green : DashboardPalette.Accent;
                    RectangleF rail = new RectangleF(2.5f * s, 8f * s, Math.Max(2f, 2.2f * s), Math.Max(8f, Height - 16f * s));
                    using (var rp = CardPanel.RoundRectF(rail, rail.Width * 0.5f))
                    using (var rb = new SolidBrush(railCol))
                    {
                        g.FillPath(rb, rp);
                    }
                }

                int padL = Math.Max(10, (int)Math.Round(((active || pending) ? 13f : 11f) * s));
                int padR = Math.Max(8, (int)Math.Round(10f * s));
                bool tightBox = Height < (int)Math.Round(84f * s);
                int padY = Math.Max(4, (int)Math.Round((tightBox ? 5f : 9f) * s));
                int availH = Math.Max(16, Height - padY * 2);
                int availW = Math.Max(20, Width - padL - padR);

                int lineH = Math.Max(13, (int)Math.Ceiling(Font.GetHeight(g) * (tightBox ? 1.12f : 1.26f)));
                string[] lines = (fullLines.Length * lineH <= availH + 2) ? fullLines : compactLines;
                if (lines.Length == 0) return;

                int totalTextH = lines.Length * lineH;
                int y = padY + Math.Max(0, (availH - totalTextH) / 2);

                Color baseInk = active ? DashboardPalette.Text : DashboardPalette.Muted;
                Color keywordInk = active
                    ? DashboardPalette.Accent
                    : (pending ? DashboardPalette.Text : DashboardPalette.Mix(DashboardPalette.Text, DashboardPalette.Muted, 0.45f));

                TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                                        TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                                        TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

                for (int i = 0; i < lines.Length; i++)
                {
                    if (y + lineH > Height - 3) break;
                    string line = lines[i] ?? "";
                    Rectangle rowRect = new Rectangle(padL, y, availW, lineH);

                    int prefixLen = 0;
                    if (line.StartsWith("curl ", StringComparison.Ordinal)) prefixLen = 4;
                    else if (line.StartsWith("  -H ", StringComparison.Ordinal) ||
                             line.StartsWith("  -d ", StringComparison.Ordinal)) prefixLen = 4;

                    if (prefixLen > 0)
                    {
                        string prefix = line.Substring(0, prefixLen);
                        string rest = line.Substring(prefixLen);
                        Size pSz = TextRenderer.MeasureText(g, prefix, Font, new Size(availW, lineH), flags);
                        TextRenderer.DrawText(g, prefix, Font,
                            new Rectangle(padL, y, pSz.Width, lineH), keywordInk, flags);
                        TextRenderer.DrawText(g, rest, Font,
                            new Rectangle(padL + pSz.Width, y, Math.Max(10, availW - pSz.Width), lineH),
                            baseInk, flags);
                    }
                    else
                    {
                        TextRenderer.DrawText(g, line, Font, rowRect, baseInk, flags);
                    }
                    y += lineH;
                }
            }
        }
    }
}
