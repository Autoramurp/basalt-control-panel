using System;
using System.Drawing;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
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
                    : Address + "  ·  " + InterfaceName + (Virtual ? "（虚拟/VPN）" : "");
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

        private static bool IsLanAddress(IPAddress address)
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

    internal sealed class LanShareForm : ScaledForm
    {
        private readonly MiniToggle accessToggle;
        private readonly Label stateLabel;
        private readonly Label hostValue;
        private readonly Label pathValue;
        private readonly Label keyValue;
        private readonly Label modelValue;
        private readonly Label serviceValue;
        private readonly Label copyStatus;
        private readonly FlatButton copyHost;
        private readonly FlatButton copyPath;
        private readonly FlatButton copyKey;
        private readonly FlatButton copyModel;
        private readonly FlatButton regenerate;
        private readonly FlatButton save;
        private readonly string host;
        private readonly string modelName;
        private readonly int port;
        private readonly bool serviceRunning;
        private readonly bool actualEnabled;
        private readonly bool actualStateKnown;
        private readonly System.Collections.Generic.List<LanAddressInfo> addresses;

        public bool ShareEnabled { get; private set; }
        public string ApiKey { get; private set; }
        internal string StatusText { get { return stateLabel.Text; } }
        internal bool HostCopyEnabled { get { return copyHost.Enabled; } }
        internal bool KeyCopyEnabled { get { return copyKey.Enabled; } }

        public LanShareForm(bool enabled, string apiKey, bool serviceRunning, string model,
            int port, bool actualEnabled, bool actualStateKnown)
        {
            ShareEnabled = enabled;
            ApiKey = apiKey ?? "";
            this.port = port > 0 ? port : ServerEndpoint.Port;
            this.serviceRunning = serviceRunning;
            this.actualEnabled = actualEnabled;
            this.actualStateKnown = actualStateKnown;
            addresses = LanShareNetwork.Addresses();
            host = LanShareNetwork.Host(this.port);
            modelName = string.IsNullOrWhiteSpace(model) ? "Qwen4-35B-A3B" : model.Trim();
            if (ShareEnabled && string.IsNullOrWhiteSpace(ApiKey))
            {
                ApiKey = LanShareNetwork.NewKey();
            }

            Text = UiLanguage.T("局域网共享", "LAN sharing");
            ClientSize = new Size(520, 452);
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
            accent.BackColor = Color.FromArgb(240, 166, 58);
            Controls.Add(accent);

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(20, 10);
            title.Size = new Size(360, 32);
            title.Font = new Font("Microsoft YaHei UI", 15.5F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = Color.FromArgb(246, 248, 251);
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("局域网共享", "LAN sharing");
            Controls.Add(title);

            var subtitle = new Label();
            subtitle.AutoSize = false;
            subtitle.Location = new Point(22, 40);
            subtitle.Size = new Size(470, 18);
            subtitle.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
            subtitle.ForeColor = Color.FromArgb(136, 148, 162);
            subtitle.BackColor = Color.Transparent;
            subtitle.Text = UiLanguage.T(
                "让同一局域网内的设备使用当前 Basalt 服务",
                "Let devices on this LAN use the running Basalt service");
            Controls.Add(subtitle);

            var card = new CardPanel();
            card.Location = new Point(20, 64);
            card.Size = new Size(480, 204);
            card.BackColor = Color.FromArgb(19, 25, 33);
            card.BorderColor = Color.FromArgb(40, 51, 63);
            card.Radius = 14;
            Controls.Add(card);

            var shareTitle = new Label();
            shareTitle.AutoSize = false;
            shareTitle.Location = new Point(16, 10);
            shareTitle.Size = new Size(270, 18);
            shareTitle.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold, GraphicsUnit.Point);
            shareTitle.ForeColor = Color.FromArgb(232, 237, 243);
            shareTitle.BackColor = Color.Transparent;
            shareTitle.Text = UiLanguage.T("允许局域网设备访问", "Allow LAN devices");
            card.Controls.Add(shareTitle);

            stateLabel = new Label();
            stateLabel.AutoSize = false;
            stateLabel.Location = new Point(16, 29);
            stateLabel.Size = new Size(270, 15);
            stateLabel.Font = new Font("Microsoft YaHei UI", 7.1F, FontStyle.Regular, GraphicsUnit.Point);
            stateLabel.ForeColor = Color.FromArgb(126, 139, 153);
            stateLabel.BackColor = Color.Transparent;
            stateLabel.Text = UiLanguage.T("关闭后仅本机可以访问", "Off: only this PC can connect");
            card.Controls.Add(stateLabel);

            accessToggle = new MiniToggle(UiLanguage.T("允许访问", "Allow access"));
            accessToggle.Location = new Point(300, 4);
            accessToggle.Size = new Size(164, 24);
            accessToggle.Checked = enabled;
            accessToggle.CheckedChanged += delegate
            {
                ShareEnabled = accessToggle.Checked;
                if (ShareEnabled && string.IsNullOrWhiteSpace(ApiKey))
                {
                    ApiKey = LanShareNetwork.NewKey();
                }
                RefreshState();
            };
            card.Controls.Add(accessToggle);

            AddDivider(card, 44);

            AddRowLabel(card, UiLanguage.T("API 主机", "API host"), 52);
            hostValue = AddValueLabel(card, 96, 52, 270, 15, 7.2F);
            hostValue.Font = new Font("Consolas", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            copyHost = AddSmallButton(card, UiLanguage.T("复制", "Copy"), 380, 47, 84);
            copyHost.Click += delegate { CopyValue(host, "API 主机已复制", "API host copied"); };

            AddRowLabel(card, UiLanguage.T("API 路径", "API path"), 82);
            pathValue = AddValueLabel(card, 96, 82, 270, 15, 7.2F);
            pathValue.Font = new Font("Consolas", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            copyPath = AddSmallButton(card, UiLanguage.T("复制", "Copy"), 380, 77, 84);
            copyPath.Click += delegate { CopyValue(pathValue.Text, "API 路径已复制", "API path copied"); };

            AddRowLabel(card, "API Key", 112);
            keyValue = AddValueLabel(card, 96, 112, 240, 15, 6.4F);
            keyValue.Font = new Font("Consolas", 6.4F, FontStyle.Regular, GraphicsUnit.Point);
            copyKey = AddSmallButton(card, UiLanguage.T("复制", "Copy"), 344, 107, 54);
            copyKey.Click += delegate { CopyValue(ApiKey, "API Key 已复制", "API Key copied"); };
            regenerate = AddSmallButton(card, UiLanguage.T("换一个", "New key"), 402, 107, 62);
            regenerate.Click += delegate
            {
                ApiKey = LanShareNetwork.NewKey();
                RefreshState();
                copyStatus.ForeColor = Color.FromArgb(78, 211, 154);
                copyStatus.Text = UiLanguage.T("已生成新的 API Key，保存后生效。",
                    "New API Key generated; save to apply.");
            };

            AddRowLabel(card, UiLanguage.T("模型", "Model"), 142);
            modelValue = AddValueLabel(card, 96, 142, 270, 15, 7.2F);
            modelValue.Text = modelName;
            copyModel = AddSmallButton(card, UiLanguage.T("复制", "Copy"), 380, 137, 84);
            copyModel.Click += delegate { CopyValue(modelValue.Text, "模型名已复制", "Model name copied"); };

            AddRowLabel(card, UiLanguage.T("服务状态", "Service"), 172);
            serviceValue = AddValueLabel(card, 96, 172, 368, 15, 7.2F);
            serviceValue.Text = serviceRunning
                ? UiLanguage.T("运行中 · 保存后重启服务生效", "Running · restart on save to apply")
                : UiLanguage.T("未运行 · 启动服务后生效", "Stopped · applies when the service starts");

            var securityCard = new CardPanel();
            securityCard.Location = new Point(20, 280);
            securityCard.Size = new Size(480, 100);
            securityCard.BackColor = Color.FromArgb(22, 25, 29);
            securityCard.BorderColor = Color.FromArgb(60, 49, 34);
            securityCard.Radius = 14;
            Controls.Add(securityCard);

            var securityTitle = new Label();
            securityTitle.AutoSize = false;
            securityTitle.Location = new Point(16, 10);
            securityTitle.Size = new Size(448, 18);
            securityTitle.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Bold, GraphicsUnit.Point);
            securityTitle.ForeColor = Color.FromArgb(240, 166, 58);
            securityTitle.BackColor = Color.Transparent;
            securityTitle.Text = UiLanguage.T("网络说明", "Network note");
            securityCard.Controls.Add(securityTitle);

            var securityText = new Label();
            securityText.AutoSize = false;
            securityText.Location = new Point(16, 32);
            securityText.Size = new Size(448, 56);
            securityText.Font = new Font("Microsoft YaHei UI", 7.1F, FontStyle.Regular, GraphicsUnit.Point);
            securityText.ForeColor = Color.FromArgb(151, 162, 174);
            securityText.BackColor = Color.Transparent;
            securityText.Text = UiLanguage.T(
                "同一局域网内的设备均可访问；共享使用 HTTP，API Key 会明文传输。若被防火墙拦截，请允许 Basalt 通过。",
                "Any device on this LAN can connect. HTTP only: the API key is sent in clear text. If blocked, allow Basalt through Windows Firewall.");
            securityCard.Controls.Add(securityText);

            copyStatus = new Label();
            copyStatus.AutoSize = false;
            copyStatus.Location = new Point(20, 384);
            copyStatus.Size = new Size(480, 16);
            copyStatus.Font = new Font("Microsoft YaHei UI", 7.1F, FontStyle.Regular, GraphicsUnit.Point);
            copyStatus.ForeColor = Color.FromArgb(78, 211, 154);
            copyStatus.BackColor = Color.Transparent;
            copyStatus.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(copyStatus);

            var cancel = AddDialogButton(UiLanguage.T("取消", "Cancel"), 336, 412, 76, false);
            cancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            save = AddDialogButton(UiLanguage.T("保存", "Save"), 420, 412, 76, true);
            save.Click += delegate
            {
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
            KeyPreview = true;
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
            };

            RefreshState();
            Shown += delegate
            {
                Activate();
                BringToFront();
            };
        }

        private void RefreshState()
        {
            if (hostValue == null || pathValue == null || keyValue == null || modelValue == null ||
                copyStatus == null || copyHost == null || copyPath == null || copyKey == null ||
                copyModel == null || regenerate == null || save == null)
            {
                return;
            }
            bool actualRunning = serviceRunning && actualStateKnown;
            bool actualOn = actualRunning && actualEnabled;
            bool pendingMatchesActual = actualRunning && actualEnabled == ShareEnabled;
            if (!ShareEnabled)
            {
                stateLabel.Text = UiLanguage.T("关闭 · 仅本机可以访问",
                    "Off · only this PC can connect");
                stateLabel.ForeColor = Color.FromArgb(126, 139, 153);
            }
            else if (!serviceRunning)
            {
                stateLabel.Text = UiLanguage.T("待保存 · 启动服务后生效",
                    "Pending · applies when the service starts");
                stateLabel.ForeColor = Color.FromArgb(201, 161, 96);
            }
            else if (!actualStateKnown)
            {
                stateLabel.Text = UiLanguage.T("状态未知 · 保存后由服务确认",
                    "Unknown · the service confirms after save");
                stateLabel.ForeColor = Color.FromArgb(201, 161, 96);
            }
            else if (actualOn && pendingMatchesActual)
            {
                stateLabel.Text = UiLanguage.T("已开启 · 已确认对外监听",
                    "On · listening on the LAN");
                stateLabel.ForeColor = Color.FromArgb(78, 211, 154);
            }
            else
            {
                stateLabel.Text = UiLanguage.T("已修改 · 保存并重启后生效",
                    "Changed · save and restart to apply");
                stateLabel.ForeColor = Color.FromArgb(201, 161, 96);
            }

            string displayedHost = actualOn
                ? host
                : (string.IsNullOrWhiteSpace(host)
                    ? UiLanguage.T("未检测到局域网 IPv4 地址", "No LAN IPv4 address found")
                    : UiLanguage.T("保存并启动服务后可用", "Available after saving and starting"));
            if (actualOn && addresses.Count > 0)
            {
                displayedHost = host + "  ·  " + addresses[0].InterfaceName;
            }
            hostValue.Text = displayedHost;
            hostValue.ForeColor = actualOn
                ? Color.FromArgb(224, 230, 237)
                : (string.IsNullOrWhiteSpace(host)
                    ? Color.FromArgb(240, 151, 151)
                    : Color.FromArgb(151, 162, 174));
            pathValue.Text = LanShareNetwork.ChatPath;
            keyValue.Text = string.IsNullOrWhiteSpace(ApiKey)
                ? UiLanguage.T("开启后自动生成", "Generated when enabled")
                : ApiKey;

            copyHost.Enabled = actualOn && !string.IsNullOrWhiteSpace(host);
            copyPath.Enabled = actualOn;
            copyKey.Enabled = actualOn && !string.IsNullOrWhiteSpace(ApiKey);
            copyModel.Enabled = actualOn;
            regenerate.Enabled = ShareEnabled;
            save.Enabled = !ShareEnabled || (!string.IsNullOrWhiteSpace(host) &&
                !string.IsNullOrWhiteSpace(ApiKey));
            serviceValue.Text = !serviceRunning
                ? UiLanguage.T("未运行 · 启动服务后生效",
                    "Stopped · applies when the service starts")
                : (!actualStateKnown
                    ? UiLanguage.T("运行中 · 共享状态未知",
                        "Running · sharing state unknown")
                    : (actualEnabled == ShareEnabled
                        ? UiLanguage.T("运行中 · 已确认生效", "Running · applied and verified")
                        : UiLanguage.T("运行中 · 保存后重启生效",
                            "Running · restart on save to apply")));
            copyHost.Invalidate();
            copyPath.Invalidate();
            copyKey.Invalidate();
            copyModel.Invalidate();
            regenerate.Invalidate();
            save.Invalidate();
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
            divider.BackColor = Color.FromArgb(34, 44, 55);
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
            button.Font = new Font("Microsoft YaHei UI", 7.1F, FontStyle.Regular, GraphicsUnit.Point);
            button.NormalBack = Color.FromArgb(29, 37, 47);
            button.HoverBack = Color.FromArgb(43, 54, 67);
            button.PressedBack = Color.FromArgb(23, 30, 38);
            button.BorderColor = Color.FromArgb(46, 58, 72);
            button.ForeColor = Color.FromArgb(190, 201, 212);
            button.Cursor = Cursors.Hand;
            parent.Controls.Add(button);
            return button;
        }

        private FlatButton AddDialogButton(string text, int x, int y, int width, bool primary)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(width, 28);
            button.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
            button.NormalBack = primary
                ? Color.FromArgb(50, 50, 50)
                : Color.FromArgb(27, 34, 43);
            button.HoverBack = primary
                ? Color.FromArgb(240, 166, 58)
                : Color.FromArgb(40, 49, 61);
            button.PressedBack = primary
                ? Color.FromArgb(205, 139, 45)
                : Color.FromArgb(22, 28, 36);
            button.BorderColor = primary
                ? Color.FromArgb(240, 166, 58)
                : Color.FromArgb(44, 55, 68);
            button.ForeColor = primary
                ? Color.FromArgb(246, 248, 251)
                : Color.FromArgb(170, 181, 193);
            button.Cursor = Cursors.Hand;
            Controls.Add(button);
            return button;
        }
    }
}
