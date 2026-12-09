using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("Basalt Control Panel")]
[assembly: AssemblyDescription("Start, stop, switch context, unload and monitor Basalt Qwen4-35B-A3B")]
[assembly: AssemblyProduct("Basalt")]
[assembly: AssemblyCompany("Local")]
[assembly: AssemblyVersion("3.1.6.0")]
[assembly: AssemblyFileVersion("3.1.6.0")]

namespace BasaltLauncher
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            TryEnablePerMonitorDpi();
            try
            {
                // Windows 10/11 .NET 4.8 usually defaults to system TLS, but
                // some managed/older images still start at TLS 1.0. GitHub,
                // Hugging Face and PyPI all require TLS 1.2+.
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch
            {
            }

            bool created;
            using (var mutex = new Mutex(true, "BasaltControlPanel_SingleInstance_v3", out created))
            {
                if (!created)
                {
                    BringExistingToFront();
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new ControlForm());
            }
        }

        private static void TryEnablePerMonitorDpi()
        {
            try
            {
                SetProcessDpiAwarenessContext(new IntPtr(-4)); // PER_MONITOR_AWARE_V2
            }
            catch
            {
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        internal static void OpenBrowser()
        {
            try
            {
                var psi = new ProcessStartInfo("http://127.0.0.1:8081/");
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch
            {
            }
        }

        private static void BringExistingToFront()
        {
            IntPtr hwnd = FindWindow(null, "Basalt 控制台");
            if (hwnd == IntPtr.Zero)
            {
                hwnd = FindWindow(null, "Basalt 512K 控制台");
            }
            if (hwnd != IntPtr.Zero)
            {
                ShowWindow(hwnd, 9);
                SetForegroundWindow(hwnd);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
    }

    internal sealed class ControlForm : ScaledForm
    {
        private readonly List<ContextOption> Contexts = BuildContextOptions();

        private static List<ContextOption> BuildContextOptions()
        {
            var list = new List<ContextOption>();
            for (int i = 0; i < SetupWizardForm.ContextLabels.Length; i++)
            {
                list.Add(new ContextOption(
                    SetupWizardForm.ContextLabels[i],
                    SetupWizardForm.ContextConfigs[i],
                    SetupWizardForm.ContextTokens[i]));
            }
            return list;
        }

        private string root;
        private readonly string launcherDir;
        private readonly string prefsPath;
        private readonly string pathsPath;
        private readonly Label detailLabel;
        private readonly StartupProgressBar startupProgress;
        private readonly PhaseReadout phaseReadout;
        private readonly StatusDot statusDot;
        private readonly Label titleLabel;
        private readonly Panel headerDivider;
        private readonly CardPanel mainCard;
        private readonly Panel mainCardDivider;
        private readonly Label addressLabel;
        private readonly MetricTile vramMetric;
        private readonly MetricTile ramMetric;
        private readonly MetricTile expertMetric;
        private readonly MetricTile backgroundMetric;
        private readonly MetricTile cpuMetric;
        private readonly MetricTile gpuMetric;
        private readonly MetricTile gpuPowerMetric;
        private readonly MetricTile gpuTempMetric;
        private readonly MiniToggle openWebToggle;
        private readonly FlatButton lanShareButton;
        private readonly Label footerLabel;
        private readonly Label modelSubtitle;
        private readonly FlatButton startButton;
        private readonly FlatButton stopButton;
        private readonly FlatButton agentButton;
        private readonly FlatButton openButton;
        private readonly FlatButton launcherUpdateButton;
        private readonly FlatButton updateButton;
        private readonly Label launcherUpdateNotice;
        private readonly FlatButton autoStopButton;
        private readonly FlatButton setupButton;
        private readonly ContextChip contextChip;
        private readonly FlatButton modelButton;
        private ContextSelectorPopup contextPopup;
        private readonly System.Windows.Forms.Timer pollTimer;
        private string localBasaltVersion;
        private string latestReleaseTag;
        private LauncherReleaseInfo pendingLauncherUpdate;
        private bool updateCheckRunning;
        private bool updateInProgress;
        private bool launcherUpdateCheckRunning;
        private bool launcherUpdateInProgress;
        private bool launcherUpdateButtonActive;

        private bool refreshing;
        private bool busy;
        private bool running;
        private bool loaded;
        private bool requestBusy;
        private bool idleMetricsInitialized;
        private int selectedContext = SetupWizardForm.DefaultContextIndex;
        private string modelId = "Qwen4-35B-A3B";
        private string modelDisplayName = "Qwen4-35B-A3B-NVFP4";
        private string selectedModelPath;
        private bool openWebOnStart;
        private bool lanShareEnabled;
        private string lanApiKey;
        private string lanKeyFilePath;
        private bool lanDialogOpening;
        private string selectedModelAlias;
        private int autoStopMinutes;
        private DateTime lastServiceActivityUtc;
        private Process serverProcess;
        private ServerState lastState;
        private AgentConfigForm agentDialog;
        private bool agentDialogOpening;
        private ModelPickerForm modelPicker;
        private bool modelPickerOpening;
        private bool setupOpen;
        private bool mainLayoutReady;

        public ControlForm()
        {
            launcherDir = LauncherStorage.LauncherDirectory;
            prefsPath = LauncherStorage.PrefsWritePath;
            pathsPath = LauncherStorage.PathsWritePath;
            root = ResolveBasaltRoot();
            LoadPreferences();
            LoadAutoStopPreference();
            Text = "Basalt 控制台";
            ClientSize = new Size(760, 496);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = true;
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

            var logoBox = new PictureBox();
            logoBox.Location = new Point(28, 15);
            logoBox.Size = new Size(60, 60);
            logoBox.SizeMode = PictureBoxSizeMode.Zoom;
            logoBox.BackColor = Color.Transparent;
            Controls.Add(logoBox);

            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (var stream = asm.GetManifestResourceStream("BasaltLauncher.icon.png"))
                {
                    if (stream != null)
                    {
                        logoBox.Image = Image.FromStream(stream);
                    }
                }
            }
            catch
            {
            }

            titleLabel = new Label();
            titleLabel.AutoSize = false;
            titleLabel.Location = new Point(104, 8);
            titleLabel.Size = new Size(470, 38);
            titleLabel.Font = new Font("Microsoft YaHei UI", 18.5F, FontStyle.Bold, GraphicsUnit.Point);
            titleLabel.ForeColor = Color.FromArgb(246, 248, 251);
            titleLabel.BackColor = Color.Transparent;
            titleLabel.Text = "Basalt 控制台";
            Controls.Add(titleLabel);

            modelSubtitle = new Label();
            modelSubtitle.AutoSize = false;
            modelSubtitle.Location = new Point(104, 46);
            modelSubtitle.Size = new Size(470, 20);
            modelSubtitle.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular, GraphicsUnit.Point);
            modelSubtitle.ForeColor = Color.FromArgb(136, 148, 162);
            modelSubtitle.BackColor = Color.Transparent;
            modelSubtitle.Text = "Qwen4-35B-A3B   ·   NVFP4   ·   本地推理";
            if (!string.IsNullOrWhiteSpace(selectedModelPath))
            {
                modelSubtitle.Text = modelDisplayName + "   ·   " +
                    UiLanguage.T("本地推理", "Local inference");
            }
            Controls.Add(modelSubtitle);

            launcherUpdateNotice = new Label();
            launcherUpdateNotice.AutoSize = false;
            launcherUpdateNotice.AutoEllipsis = true;
            launcherUpdateNotice.Location = new Point(104, 67);
            launcherUpdateNotice.Size = new Size(470, 16);
            launcherUpdateNotice.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Regular, GraphicsUnit.Point);
            launcherUpdateNotice.ForeColor = Color.FromArgb(240, 166, 58);
            launcherUpdateNotice.BackColor = Color.Transparent;
            launcherUpdateNotice.TextAlign = ContentAlignment.MiddleLeft;
            launcherUpdateNotice.Cursor = Cursors.Hand;
            launcherUpdateNotice.Visible = false;
            launcherUpdateNotice.Click += async delegate { await PromptAndStartLauncherUpdateAsync(); };
            Controls.Add(launcherUpdateNotice);

            headerDivider = new Panel();
            headerDivider.Location = new Point(28, 87);
            headerDivider.Size = new Size(704, 1);
            headerDivider.BackColor = Color.FromArgb(36, 45, 56);
            Controls.Add(headerDivider);

            contextChip = new ContextChip();
            contextChip.Location = new Point(596, 10);
            contextChip.Size = new Size(136, 42);
            contextChip.Text = Contexts[selectedContext].Label;
            contextChip.Cursor = Cursors.Hand;
            contextChip.Click += delegate { ShowContextMenu(); };
            Controls.Add(contextChip);



            modelButton = new FlatButton();
            modelButton.Location = new Point(596, 57);
            modelButton.Size = new Size(136, 21);
            modelButton.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
            modelButton.NormalBack = Color.FromArgb(12, 16, 22);
            modelButton.HoverBack = Color.FromArgb(23, 30, 38);
            modelButton.PressedBack = Color.FromArgb(17, 23, 30);
            modelButton.BorderColor = Color.Transparent;
            modelButton.ForeColor = Color.FromArgb(201, 161, 96);
            modelButton.Text = "切换模型   ›";
            modelButton.Cursor = Cursors.Hand;
            modelButton.Click += delegate { ShowModelSwitchMenu(modelButton); };
            Controls.Add(modelButton);

            mainCard = new CardPanel();
            mainCard.Location = new Point(28, 94);
            mainCard.Size = new Size(704, 272);
            mainCard.BackColor = Color.FromArgb(19, 25, 33);
            mainCard.BorderColor = Color.FromArgb(40, 51, 63);
            mainCard.Radius = 16;
            Controls.Add(mainCard);

            statusDot = new StatusDot();
            statusDot.Location = new Point(21, 27);
            statusDot.Size = new Size(20, 20);
            statusDot.DotColor = Color.FromArgb(142, 154, 168);
            mainCard.Controls.Add(statusDot);

            phaseReadout = new PhaseReadout();
            phaseReadout.Location = new Point(48, 7);
            phaseReadout.Size = new Size(664, 54);
            mainCard.Controls.Add(phaseReadout);

            detailLabel = new Label();
            detailLabel.AutoSize = false;
            detailLabel.AutoEllipsis = true;
            detailLabel.Location = new Point(48, 65);
            detailLabel.Size = new Size(664, 16);
            detailLabel.Font = new Font("Microsoft YaHei UI", 7.5F, FontStyle.Regular, GraphicsUnit.Point);
            detailLabel.ForeColor = Color.FromArgb(118, 131, 146);
            detailLabel.BackColor = Color.Transparent;
            detailLabel.Text = "正在读取 8081 状态…";
            mainCard.Controls.Add(detailLabel);

            startupProgress = new StartupProgressBar();
            startupProgress.Location = new Point(48, 82);
            startupProgress.Size = new Size(664, 3);
            startupProgress.Visible = false;
            mainCard.Controls.Add(startupProgress);

            mainCardDivider = new Panel();
            mainCardDivider.Location = new Point(24, 87);
            mainCardDivider.Size = new Size(656, 1);
            mainCardDivider.BackColor = Color.FromArgb(34, 44, 55);
            mainCard.Controls.Add(mainCardDivider);

            cpuMetric = new MetricTile("CPU 占用", "CPU");
            cpuMetric.ShowRatio = false;
            cpuMetric.ShowSparkline = true;
            cpuMetric.SparkMax = 100;
            cpuMetric.Location = new Point(24, 92);
            cpuMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(cpuMetric);

            ramMetric = new MetricTile("内存", "RAM");
            ramMetric.Location = new Point(191, 92);
            ramMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(ramMetric);

            gpuTempMetric = new MetricTile("GPU 温度", "GPU TEMP");
            gpuTempMetric.ShowRatio = false;
            gpuTempMetric.ShowSparkline = true;
            gpuTempMetric.SparkMax = 100;
            gpuTempMetric.Location = new Point(358, 92);
            gpuTempMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(gpuTempMetric);

            backgroundMetric = new MetricTile("上下文占用", "CONTEXT USED");
            backgroundMetric.Location = new Point(525, 92);
            backgroundMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(backgroundMetric);

            gpuMetric = new MetricTile("GPU 占用", "GPU");
            gpuMetric.ShowRatio = false;
            gpuMetric.ShowSparkline = true;
            gpuMetric.SparkMax = 100;
            gpuMetric.Location = new Point(24, 172);
            gpuMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(gpuMetric);

            vramMetric = new MetricTile("显存", "VRAM");
            vramMetric.Location = new Point(191, 172);
            vramMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(vramMetric);

            gpuPowerMetric = new MetricTile("GPU 功耗", "GPU POWER");
            gpuPowerMetric.ShowRatio = false;
            gpuPowerMetric.ShowSparkline = true;
            gpuPowerMetric.SparkMax = 300;
            gpuPowerMetric.Location = new Point(358, 172);
            gpuPowerMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(gpuPowerMetric);

            expertMetric = new MetricTile("专家", "EXPERTS");
            expertMetric.Location = new Point(525, 172);
            expertMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(expertMetric);

            addressLabel = new Label();
            addressLabel.AutoSize = false;
            addressLabel.Location = new Point(24, 252);
            addressLabel.Size = new Size(440, 16);
            addressLabel.Font = new Font("Microsoft YaHei UI", 7.4F, FontStyle.Regular, GraphicsUnit.Point);
            addressLabel.ForeColor = Color.FromArgb(91, 103, 117);
            addressLabel.BackColor = Color.Transparent;
            addressLabel.Text = UiLanguage.T(
                "http://127.0.0.1:8081/v1    ·    关闭窗口不会释放模型",
                "http://127.0.0.1:8081/v1    ·    Closing the window keeps the model loaded");
            mainCard.Controls.Add(addressLabel);

            openWebToggle = new MiniToggle("启动时打开 Web UI");
            openWebToggle.Location = new Point(480, 240);
            openWebToggle.Size = new Size(200, 24);
            openWebToggle.Checked = openWebOnStart;
            openWebToggle.CheckedChanged += delegate
            {
                openWebOnStart = openWebToggle.Checked;
                SavePreferences();
            };
            mainCard.Controls.Add(openWebToggle);

            lanShareButton = new FlatButton();
            lanShareButton.Location = new Point(356, 240);
            lanShareButton.Size = new Size(104, 24);
            lanShareButton.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            lanShareButton.NormalBack = Color.FromArgb(25, 33, 42);
            lanShareButton.HoverBack = Color.FromArgb(35, 45, 57);
            lanShareButton.PressedBack = Color.FromArgb(20, 27, 35);
            lanShareButton.BorderColor = Color.FromArgb(45, 57, 71);
            lanShareButton.ForeColor = Color.FromArgb(166, 178, 191);
            lanShareButton.Cursor = Cursors.Hand;
            lanShareButton.Click += async delegate { await ShowLanShareDialogAsync(); };
            mainCard.Controls.Add(lanShareButton);
            UpdateLanShareButton();

            startButton = MakeButton(UiLanguage.T("启动服务", "Start service"), 28, 388, 168, Color.FromArgb(240, 166, 58), Color.FromArgb(27, 20, 9));
            startButton.BorderColor = Color.Transparent;
            startButton.Icon = FlatIcon.Play;
            startButton.Click += async delegate { await StartServiceAsync(); };
            Controls.Add(startButton);

            stopButton = MakeButton("停止服务", 206, 388, 168, Color.FromArgb(47, 33, 37), Color.FromArgb(240, 151, 151));
            stopButton.BorderColor = Color.FromArgb(84, 53, 60);
            stopButton.Icon = FlatIcon.Stop;
            stopButton.Click += async delegate { await StopServiceAsync(); };
            Controls.Add(stopButton);

            agentButton = MakeButton("Agent 配置", 384, 388, 168, Color.FromArgb(33, 41, 51), Color.FromArgb(229, 235, 241));
            agentButton.BorderColor = Color.FromArgb(46, 58, 71);
            agentButton.Icon = FlatIcon.Sliders;
            agentButton.Click += async delegate { await ShowAgentConfigAsync(); };
            Controls.Add(agentButton);

            openButton = MakeButton("打开 Web UI", 562, 388, 168, Color.FromArgb(33, 41, 51), Color.FromArgb(229, 235, 241));
            openButton.BorderColor = Color.FromArgb(46, 58, 71);
            openButton.Icon = FlatIcon.Globe;
            openButton.Click += delegate { Program.OpenBrowser(); };
            Controls.Add(openButton);

            launcherUpdateButton = MakeButton(LauncherUpdateLabel(), 28, 444, 160, Color.FromArgb(15, 21, 29), Color.FromArgb(146, 158, 172));
            launcherUpdateButton.BorderColor = Color.Transparent;
            launcherUpdateButton.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            launcherUpdateButton.Height = 26;
            launcherUpdateButton.Click += async delegate { await OnLauncherUpdateButtonClickAsync(); };
            Controls.Add(launcherUpdateButton);

            updateButton = MakeButton(UiLanguage.T("Basalt 检查更新", "Basalt: check updates"), 196, 444, 160, Color.FromArgb(15, 21, 29), Color.FromArgb(146, 158, 172));
            updateButton.BorderColor = Color.Transparent;
            updateButton.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            updateButton.Height = 26;
            updateButton.Click += async delegate { await OnUpdateButtonClickAsync(); };
            Controls.Add(updateButton);

            autoStopButton = MakeButton("自动停止服务", 364, 444, 112, Color.FromArgb(15, 21, 29), Color.FromArgb(146, 158, 172));
            autoStopButton.BorderColor = Color.Transparent;
            autoStopButton.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Regular, GraphicsUnit.Point);
            autoStopButton.Height = 26;
            autoStopButton.Click += delegate { ShowAutoStopDialog(); };
            Controls.Add(autoStopButton);
            UpdateAutoStopButton();

            footerLabel = new Label();
            footerLabel.AutoSize = false;
            footerLabel.AutoEllipsis = true;
            footerLabel.Location = new Point(484, 444);
            footerLabel.Size = new Size(130, 26);
            footerLabel.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Regular, GraphicsUnit.Point);
            footerLabel.ForeColor = Color.FromArgb(88, 101, 116);
            footerLabel.BackColor = Color.FromArgb(15, 21, 29);
            footerLabel.TextAlign = ContentAlignment.MiddleRight;
            footerLabel.Text = "";
            Controls.Add(footerLabel);

            setupButton = MakeButton("配置向导", 622, 444, 110, Color.FromArgb(15, 21, 29), Color.FromArgb(201, 161, 96));
            setupButton.BorderColor = Color.Transparent;
            setupButton.Font = new Font("Microsoft YaHei UI", 7.5F, FontStyle.Regular, GraphicsUnit.Point);
            setupButton.Height = 26;
            setupButton.Icon = FlatIcon.Sliders;
            setupButton.Click += async delegate { await ShowSetupWizardAsync(); };
            Controls.Add(setupButton);

            pollTimer = new System.Windows.Forms.Timer();
            pollTimer.Interval = 2000;
            pollTimer.Tick += async delegate
            {
                if (!busy && !refreshing)
                {
                    await RefreshAsync(false);
                    await CheckAutoStopAsync();
                }
            };
            pollTimer.Start();
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                // Do not dispose the form while an async start/stop or update
                // is still using its controls and child process handle.
                if (updateInProgress || busy || setupOpen) e.Cancel = true;
            };

            SyncButtonBackgrounds(this);
            UpdateContextSelection();
            ApplyLanguage();
            SetInitializingState();
            Shown += async delegate
            {
                if (NeedsSetup())
                {
                    await ShowSetupWizardAsync();
                }
                await RefreshAsync(true);
                await CheckForUpdatesAsync();
                await CheckLauncherUpdateAsync(false);
            };
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            mainLayoutReady = true;
            ApplyResponsiveLayout();
            // The size the window opens at is the user's minimum size. It can
            // grow freely, but cannot be dragged smaller than this snapshot.
            MinimumSize = Size;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (mainLayoutReady && IsHandleCreated)
            {
                ApplyResponsiveLayout();
            }
        }

        private int Px(float value)
        {
            return (int)Math.Round(value * EffectiveScale);
        }

        private void ApplyResponsiveLayout()
        {
            if (mainCard == null || titleLabel == null || headerDivider == null ||
                WindowState == FormWindowState.Minimized)
            {
                return;
            }

            int clientWidth = ClientSize.Width;
            int extraWidth = Math.Max(0, clientWidth - Px(760));
            int extraHeight = Math.Max(0, ClientSize.Height - Px(496));
            int left = Px(28);
            int contentWidth = clientWidth - left - Px(28);

            // Header: the context chip stays pinned to the right while the
            // title column absorbs the extra width.
            int contextX = clientWidth - Px(28) - Px(136);
            contextChip.SetBounds(contextX, Px(10), Px(136), Px(42));
            modelButton.SetBounds(contextX, Px(57), Px(136), Px(21));
            int titleWidth = Math.Max(Px(180), contextX - Px(104) - Px(16));
            titleLabel.SetBounds(Px(104), Px(8), titleWidth, Px(38));
            modelSubtitle.SetBounds(Px(104), Px(46), titleWidth, Px(20));
            launcherUpdateNotice.SetBounds(Px(104), Px(67), titleWidth, Px(16));
            headerDivider.SetBounds(left, Px(87), contentWidth, Px(1));

            // Main card grows in both directions. The extra height is given
            // to the two metric rows so the card does not become an empty box.
            int cardWidth = contentWidth;
            int cardHeight = Px(272) + extraHeight;
            mainCard.SetBounds(left, Px(94), cardWidth, cardHeight);
            int innerLeft = Px(24);
            int innerWidth = cardWidth - Px(48);
            mainCardDivider.SetBounds(innerLeft, Px(87), innerWidth, Px(1));

            statusDot.SetBounds(Px(21), Px(27), Px(20), Px(20));
            int readoutWidth = Math.Max(Px(200), cardWidth - Px(56));
            phaseReadout.SetBounds(Px(48), Px(7), readoutWidth, Px(54));
            detailLabel.SetBounds(Px(48), Px(65), readoutWidth, Px(16));
            startupProgress.SetBounds(Px(48), Px(82), readoutWidth, Px(3));

            int metricGap = Px(12);
            int metricWidth = Math.Max(Px(80), (innerWidth - metricGap * 3) / 4);
            int metricHeight = Px(68) + extraHeight / 2;
            int rowOne = Px(92);
            int rowTwo = rowOne + metricHeight + Px(8);
            SetMetricBounds(cpuMetric, innerLeft, rowOne, metricWidth, metricHeight);
            SetMetricBounds(ramMetric, innerLeft + metricWidth + metricGap, rowOne, metricWidth, metricHeight);
            SetMetricBounds(gpuTempMetric, innerLeft + (metricWidth + metricGap) * 2, rowOne, metricWidth, metricHeight);
            SetMetricBounds(backgroundMetric, innerLeft + (metricWidth + metricGap) * 3, rowOne, metricWidth, metricHeight);
            SetMetricBounds(gpuMetric, innerLeft, rowTwo, metricWidth, metricHeight);
            SetMetricBounds(vramMetric, innerLeft + metricWidth + metricGap, rowTwo, metricWidth, metricHeight);
            SetMetricBounds(gpuPowerMetric, innerLeft + (metricWidth + metricGap) * 2, rowTwo, metricWidth, metricHeight);
            SetMetricBounds(expertMetric, innerLeft + (metricWidth + metricGap) * 3, rowTwo, metricWidth, metricHeight);

            addressLabel.SetBounds(innerLeft, cardHeight - Px(18),
                Math.Max(Px(140), cardWidth - Px(24) - Px(200) - Px(10) - Px(104) - Px(8) - innerLeft),
                Px(15));
            lanShareButton.SetBounds(
                cardWidth - Px(24) - Px(200) - Px(10) - Px(104),
                cardHeight - Px(28), Px(104), Px(22));
            openWebToggle.SetBounds(cardWidth - Px(24) - Px(200), cardHeight - Px(28), Px(200), Px(22));

            // Action row and footer stay anchored to the bottom edge.
            int actionY = Px(388) + extraHeight;
            int actionGap = Px(10);
            int actionWidth = Math.Max(Px(100), (contentWidth - actionGap * 3) / 4);
            startButton.SetBounds(left, actionY, actionWidth, Px(38));
            stopButton.SetBounds(left + actionWidth + actionGap, actionY, actionWidth, Px(38));
            agentButton.SetBounds(left + (actionWidth + actionGap) * 2, actionY, actionWidth, Px(38));
            openButton.SetBounds(left + (actionWidth + actionGap) * 3, actionY, actionWidth, Px(38));

            int footerY = Px(444) + extraHeight;
            launcherUpdateButton.SetBounds(left, footerY, Px(160), Px(26));
            updateButton.SetBounds(Px(196), footerY, Px(160), Px(26));
            autoStopButton.SetBounds(Px(364), footerY, Px(112), Px(26));
            int setupX = clientWidth - Px(28) - Px(110);
            setupButton.SetBounds(setupX, footerY, Px(110), Px(26));
            footerLabel.SetBounds(Px(484), footerY,
                Math.Max(Px(20), setupX - Px(8) - Px(484)), Px(26));
        }

        private static void SetMetricBounds(Control control, int x, int y, int width, int height)
        {
            if (control != null)
            {
                control.SetBounds(x, y, width, height);
            }
        }

        private void UpdateLanShareButton()
        {
            if (lanShareButton == null)
            {
                return;
            }
            lanShareButton.Text = lanShareEnabled
                ? UiLanguage.T("局域网共享 · 开", "LAN share · on")
                : UiLanguage.T("局域网共享", "LAN share");
            lanShareButton.ForeColor = lanShareEnabled
                ? Color.FromArgb(240, 166, 58)
                : Color.FromArgb(166, 178, 191);
            lanShareButton.Invalidate();
        }

        private bool NeedsSetup()
        {
            if (!IsBasaltRoot(root))
            {
                return true;
            }
            try
            {
                if (!File.Exists(RuntimeEnvironment.Python(root)) || !Directory.Exists(Path.Combine(root, "serve")) ||
                    !File.Exists(Path.Combine(root, Contexts[selectedContext].Config)))
                {
                    return true;
                }
                return !SetupWizardForm.HasUsableModel(root);
            }
            catch
            {
                return true;
            }
        }

        private async Task ShowSetupWizardAsync()
        {
            if (busy || setupOpen)
            {
                return;
            }

            setupOpen = true;
            setupButton.Enabled = false;
            try
            {
                using (var wizard = new SetupWizardForm(root, selectedContext, selectedModelPath))
                {
                    if (wizard.ShowDialog(this) != DialogResult.OK)
                    {
                        return;
                    }

                    string newRoot = wizard.SelectedRoot;
                    if (string.IsNullOrWhiteSpace(newRoot))
                    {
                        return;
                    }
                    newRoot = Path.GetFullPath(newRoot);

                    bool change = !string.Equals(Path.GetFullPath(root), newRoot, StringComparison.OrdinalIgnoreCase) ||
                        selectedContext != wizard.SelectedContextIndex ||
                        !string.Equals(selectedModelPath, wizard.SelectedModelPath, StringComparison.OrdinalIgnoreCase);
                    bool restart = running && (change || wizard.TuningChanged);
                    if (restart)
                    {
                        if (MessageBox.Show(this, "应用新配置需要重启正在运行的服务，继续吗？", Text,
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                        bool stopped = await StopServerInternalAsync();
                        if (!stopped)
                        {
                            MessageBox.Show(this,
                                "无法停止当前 8081 服务，配置没有切换。请先点“停止服务”再试。",
                                "配置向导", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                        running = false;
                        loaded = false;
                    }

                    bool sameRoot = string.Equals(
                        Path.GetFullPath(root).TrimEnd('\\'), newRoot.TrimEnd('\\'),
                        StringComparison.OrdinalIgnoreCase);
                    SaveLauncherRoot(pathsPath, newRoot);
                    root = newRoot;
                    localBasaltVersion = null;
                    latestReleaseTag = null;
                    selectedContext = wizard.SelectedContextIndex;
                    if (selectedContext < 0 || selectedContext >= Contexts.Count)
                    {
                        selectedContext = SetupWizardForm.DefaultContextIndex;
                    }

                    if (!string.IsNullOrWhiteSpace(wizard.SelectedModelPath))
                    {
                        selectedModelPath = wizard.SelectedModelPath;
                        selectedModelAlias = wizard.SelectedModelAlias;
                    }
                    else if (sameRoot)
                    {
                        // Saving only the runtime folder must not erase a model
                        // that is still present and selected on this root.
                        EnsureModelFallback();
                    }
                    else
                    {
                        selectedModelPath = null;
                        selectedModelAlias = null;
                    }

                    if (!string.IsNullOrWhiteSpace(selectedModelPath))
                    {
                        modelDisplayName = Path.GetFileNameWithoutExtension(selectedModelPath);
                        modelId = string.IsNullOrWhiteSpace(selectedModelAlias)
                            ? modelDisplayName
                            : selectedModelAlias;
                        modelSubtitle.Text = modelDisplayName + "  ·  " +
                            UiLanguage.T("本地推理", "Local inference");
                    }
                    else
                    {
                        modelDisplayName = UiLanguage.T("未选择模型", "No model selected");
                        modelId = modelDisplayName;
                        modelSubtitle.Text = UiLanguage.T(
                            "把 .basalt 放进 models 文件夹",
                            "Put a .basalt file in the models folder");
                    }
                    LoadAutoStopPreference();
                    if (!SavePreferences()) throw new IOException("无法保存控制台配置，请检查目录写入权限。");

                    UpdateContextSelection();
                    SetStopped();
                    if (wizard.GeneratedConfigCount > 0)
                    {
                        footerLabel.Text = "配置完成 · 已生成 " + wizard.GeneratedConfigCount + " 个配置文件";
                        footerLabel.ForeColor = Color.FromArgb(78, 211, 154);
                    }
                    else if (!wizard.HasModel)
                    {
                        footerLabel.Text = "已保存目录 · 请把模型放进 models 后再次打开向导";
                        footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                    }
                    else
                    {
                        footerLabel.Text = UiLanguage.T("配置完成 · 可以启动服务",
                            "Setup complete · ready to start");
                        footerLabel.ForeColor = Color.FromArgb(78, 211, 154);
                    }

                    if (restart && wizard.HasModel)
                    {
                        await StartServiceAsync();
                    }
                }
            }
            catch (Exception ex) { SetError(ex.Message); }
            finally
            {
                LoadAutoStopPreference();
                setupOpen = false;
                setupButton.Enabled = true;
            }
            try
            {
                await RefreshAsync(false);
            }
            catch
            {
            }
            if (!IsBasaltRoot(root))
            {
                footerLabel.Text = "默认目录 " + root + " · 点“配置向导”";
                footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
            }
            ApplyLanguage();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Rectangle rect = ClientRectangle;
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return;
            }

            using (var backdrop = new LinearGradientBrush(rect,
                       Color.FromArgb(11, 15, 21), Color.FromArgb(16, 22, 30), 90f))
            {
                e.Graphics.FillRectangle(backdrop, rect);
            }

            using (var glowPath = new GraphicsPath())
            {
                glowPath.AddEllipse(-210, -260, 760, 560);
                using (var glow = new PathGradientBrush(glowPath))
                {
                    glow.CenterColor = Color.FromArgb(30, 240, 166, 58);
                    glow.SurroundColors = new[] { Color.Transparent };
                    e.Graphics.FillPath(glow, glowPath);
                }
            }
        }

        private static void SyncButtonBackgrounds(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                var button = child as FlatButton;
                if (button != null && button.Parent != null)
                {
                    button.BackColor = button.Parent.BackColor;
                }
                SyncButtonBackgrounds(child);
            }
        }

        private static Label MakeMetric(Control parent, int x, int y, int width)
        {
            var label = new Label();
            label.AutoSize = false;
            label.Location = new Point(x, y);
            label.Size = new Size(width, 21);
            label.Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular, GraphicsUnit.Point);
            label.ForeColor = Color.FromArgb(166, 177, 190);
            label.BackColor = Color.Transparent;
            label.Text = "—";
            parent.Controls.Add(label);
            return label;
        }

        private static FlatButton MakeButton(string text, int x, int y, int width, Color back, Color fore)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(width, 40);
            button.NormalBack = back;
            button.HoverBack = ControlPaint.Light(back, 0.16f);
            button.PressedBack = ControlPaint.Dark(back, 0.10f);
            button.BorderColor = Color.FromArgb(45, 56, 69);
            button.BackColor = back;
            button.ForeColor = fore;
            button.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold, GraphicsUnit.Point);
            button.Cursor = Cursors.Hand;
            return button;
        }

        private void UpdateContextSelection()
        {
            if (contextChip != null)
            {
                contextChip.Text = Contexts[selectedContext].Label;
                contextChip.Invalidate();
            }
        }

        private void ShowContextMenu()
        {
            if (busy || contextChip == null)
            {
                return;
            }

            if (contextPopup != null && !contextPopup.IsDisposed && contextPopup.Visible)
            {
                ContextSelectorPopup openPopup = contextPopup;
                contextPopup = null;
                openPopup.Close();
                return;
            }

            var items = new List<ContextSelectorItem>();
            for (int i = 0; i < Contexts.Count; i++)
            {
                items.Add(new ContextSelectorItem(i, Contexts[i].Label, Contexts[i].Tokens));
            }
            if (items.Count == 0)
            {
                return;
            }

            float scale = UiScale.For(contextChip);

            var popup = new ContextSelectorPopup(
                items, Contexts[selectedContext].Label, Contexts[selectedContext].Tokens, scale,
                contextChip);
            popup.ContextChosen += async delegate(int index)
            {
                await OnContextClickedAsync(index);
            };
            popup.FormClosed += delegate { contextPopup = null; };
            contextPopup = popup;

            int gap = (int)Math.Round(8 * scale);
            Rectangle working = Screen.FromControl(contextChip).WorkingArea;
            Point point = contextChip.PointToScreen(new Point(contextChip.Width, contextChip.Height));
            point.X -= popup.Width;
            point.Y += gap;

            if (point.X < working.Left + gap)
            {
                point.X = working.Left + gap;
            }
            if (point.X + popup.Width > working.Right - gap)
            {
                point.X = working.Right - popup.Width - gap;
            }
            if (point.Y + popup.Height > working.Bottom - gap)
            {
                Point above = contextChip.PointToScreen(new Point(contextChip.Width, 0));
                point.Y = above.Y - popup.Height - gap;
            }

            popup.Location = point;
            popup.Show(this);
        }

        private int ContextIndexFor(long tokens)
        {
            for (int i = 0; i < Contexts.Count; i++)
            {
                if (Contexts[i].Tokens == tokens)
                {
                    return i;
                }
            }
            int best = 0;
            long bestDiff = Math.Abs(tokens - Contexts[0].Tokens);
            for (int i = 1; i < Contexts.Count; i++)
            {
                long diff = Math.Abs(tokens - Contexts[i].Tokens);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    best = i;
                }
            }
            return best;
        }

        private static string ReasoningLevelsForModel(string model)
        {
            if (!string.IsNullOrWhiteSpace(model) &&
                model.IndexOf("Qwen4", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "off / low / high / max";
            }
            return "none / low / medium / high / max";
        }

        private async Task RefreshAsync(bool initial, bool force = false, bool restoreUi = false)
        {
            if (busy && !force)
            {
                return;
            }
            if (refreshing)
            {
                return;
            }
            refreshing = true;
            bool wasRunning = running;
            try
            {
                bool portOpen = await Task.Run(() => PortOpen());
                if (busy && !force)
                {
                    return;
                }
                if (!portOpen)
                {
                    running = false;
                    loaded = false;
                    requestBusy = false;
                    lastState = null;
                    if (wasRunning || !idleMetricsInitialized || restoreUi || !startButton.Enabled)
                    {
                        SetStopped();
                    }
                    idleMetricsInitialized = true;
                    await UpdateLocalMetricsAsync();
                    return;
                }

                ServerState state = await Task.Run(() => FetchState());
                if (busy && !force)
                {
                    return;
                }
                if (state == null)
                {
                    running = false;
                    loaded = false;
                    requestBusy = false;
                    lastState = null;
                    SetError("8081 已被其他程序占用，或 Basalt 没有正常响应。");
                    return;
                }

                running = true;
                idleMetricsInitialized = false;
                if (!wasRunning) lastServiceActivityUtc = DateTime.UtcNow;
                modelId = state.ModelId;
                lastState = state;
                loaded = state.Status == "loaded" && !state.Asleep;
                requestBusy = state.LiveState == "reading" || state.LiveState == "generating";
                if (requestBusy || state.Status == "loading")
                {
                    lastServiceActivityUtc = DateTime.UtcNow;
                }

                if (!busy && state.Context > 0)
                {
                    int detected = ContextIndexFor(state.Context);
                    if (detected != selectedContext)
                    {
                        selectedContext = detected;
                        UpdateContextSelection();
                    }
                }

                if (state.Status == "loading")
                {
                    SetStatus(UiLanguage.T("模型加载中…", "Loading model…"),
                        Color.FromArgb(240, 166, 58),
                        UiLanguage.T("正在加载 ", "Loading ") + modelId +
                        UiLanguage.T("，首次通常需要 6–10 秒。", ", first load usually takes 6–10 s."),
                        state);
                }
                else if (!loaded)
                {
                    SetStatus(UiLanguage.T("模型已卸载", "Model unloaded"),
                        Color.FromArgb(240, 166, 58),
                        UiLanguage.T("下次请求会自动加载模型。",
                            "It will load automatically on the next request."), state);
                }
                else if (requestBusy)
                {
                    SetStatus(UiLanguage.T("运行中 · 正在生成", "Running · generating"),
                        Color.FromArgb(78, 211, 154), "", state);
                }
                else
                {
                    SetStatus(UiLanguage.T("运行中 · 空闲", "Running · idle"),
                        Color.FromArgb(78, 211, 154), "", state);
                }

                startButton.Enabled = false;
                startButton.Text = UiLanguage.T("服务已启动", "Service running");
                startButton.Icon = FlatIcon.Check;
                stopButton.Enabled = true;
                openButton.Enabled = true;
                agentButton.Enabled = true;
                setupButton.Enabled = true;
                SetContextButtonsEnabled(!busy);
                UpdateContextSelection();
            }
            finally
            {
                refreshing = false;
            }
        }

        private async Task UpdateLocalMetricsAsync()
        {
            ServerState sample = await Task.Run(delegate
            {
                var local = new ServerState();
                local.CpuPercent = ReadLocalCpuPercent();
                ReadLocalGpuMetrics(local);
                return local;
            });
            UpdateSparkMetric(cpuMetric, sample.CpuPercent, FormatPercent(sample.CpuPercent), 100);
            UpdateSparkMetric(gpuMetric, sample.GpuPercent, FormatPercent(sample.GpuPercent), 100);
            UpdateSparkMetric(gpuPowerMetric, sample.GpuPower, FormatPower(sample.GpuPower),
                sample.GpuPowerLimit);
            UpdateSparkMetric(gpuTempMetric, sample.GpuTemp, FormatTemp(sample.GpuTemp), 100);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeFileTime
        {
            public uint Low;
            public uint High;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(
            out NativeFileTime idleTime,
            out NativeFileTime kernelTime,
            out NativeFileTime userTime);

        private static ulong lastCpuIdle;
        private static ulong lastCpuKernel;
        private static ulong lastCpuUser;
        private static bool cpuSampleReady;

        private static double ReadLocalCpuPercent()
        {
            NativeFileTime idle;
            NativeFileTime kernel;
            NativeFileTime user;
            if (!GetSystemTimes(out idle, out kernel, out user))
            {
                return -1;
            }

            ulong idleTicks = ToUInt64(idle);
            ulong kernelTicks = ToUInt64(kernel);
            ulong userTicks = ToUInt64(user);
            if (!cpuSampleReady)
            {
                lastCpuIdle = idleTicks;
                lastCpuKernel = kernelTicks;
                lastCpuUser = userTicks;
                cpuSampleReady = true;
                return -1;
            }

            ulong idleDelta = idleTicks >= lastCpuIdle ? idleTicks - lastCpuIdle : 0;
            ulong kernelDelta = kernelTicks >= lastCpuKernel ? kernelTicks - lastCpuKernel : 0;
            ulong userDelta = userTicks >= lastCpuUser ? userTicks - lastCpuUser : 0;
            lastCpuIdle = idleTicks;
            lastCpuKernel = kernelTicks;
            lastCpuUser = userTicks;

            ulong total = kernelDelta + userDelta;
            if (total == 0)
            {
                return -1;
            }
            ulong busy = total > idleDelta ? total - idleDelta : 0;
            return Math.Max(0, Math.Min(100, busy * 100.0 / total));
        }

        private static ulong ToUInt64(NativeFileTime value)
        {
            return ((ulong)value.High << 32) | value.Low;
        }

        private static void ReadLocalGpuMetrics(ServerState state)
        {
            try
            {
                var psi = new ProcessStartInfo(
                    "nvidia-smi",
                    "--query-gpu=utilization.gpu,power.draw,temperature.gpu,power.limit " +
                    "--format=csv,noheader,nounits")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using (Process process = Process.Start(psi))
                {
                    if (process == null)
                    {
                        return;
                    }
                    if (!process.WaitForExit(2500))
                    {
                        try
                        {
                            process.Kill();
                        }
                        catch
                        {
                        }
                        return;
                    }

                    string output = process.StandardOutput.ReadToEnd();
                    string[] lines = output.Split(new[] { '\r', '\n' },
                        StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length == 0)
                    {
                        return;
                    }
                    string[] parts = lines[0].Split(',');
                    if (parts.Length < 4)
                    {
                        return;
                    }

                    double value;
                    if (double.TryParse(parts[0].Trim(), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out value))
                    {
                        state.GpuPercent = value;
                    }
                    if (double.TryParse(parts[1].Trim(), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out value))
                    {
                        state.GpuPower = value;
                    }
                    if (double.TryParse(parts[2].Trim(), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out value))
                    {
                        state.GpuTemp = value;
                    }
                    if (double.TryParse(parts[3].Trim(), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out value) && value > 0)
                    {
                        state.GpuPowerLimit = value;
                    }
                }
            }
            catch
            {
            }
        }

        private void SetStatus(string text, Color color, string detail, ServerState state)
        {
            HideStartupProgress();
            statusDot.DotColor = color;
            Color activeGold = Color.FromArgb(246, 183, 89);
            Color decodeColor = loaded ? activeGold : Color.FromArgb(125, 138, 153);
            Color prefillColor = loaded ? activeGold : Color.FromArgb(125, 138, 153);
            phaseReadout.SetReadout(
                loaded ? FormatRate(state.TokS) : "—",
                loaded && state.PrefillAvailable ? FormatRate(state.PrefillTokS) : "—",
                loaded ? activeGold : color, decodeColor, prefillColor);
            detailLabel.Text = text;
            detailLabel.ForeColor = Color.FromArgb(118, 131, 146);
            if (!string.IsNullOrEmpty(detail) &&
                (text.IndexOf("加载", StringComparison.Ordinal) >= 0 ||
                 text.IndexOf("卸载", StringComparison.Ordinal) >= 0 ||
                 text.IndexOf("Loading", StringComparison.Ordinal) >= 0 ||
                 text.IndexOf("unloaded", StringComparison.Ordinal) >= 0))
            {
                detailLabel.Text = text + " · " + detail;
            }
            if (text.IndexOf("运行中", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("Running", StringComparison.Ordinal) >= 0)
            {
                detailLabel.Text += UiLanguage.T("  ·  端口 8081", "  ·  Port 8081");
            }

            vramMetric.Value = state.VramTotal > 0
                ? FormatGiB(state.VramUsed) + " / " + FormatGiB(state.VramTotal) + "G"
                : "—";
            vramMetric.Ratio = state.VramTotal > 0 ? state.VramUsed / state.VramTotal : 0;
            ramMetric.Value = state.RamTotal > 0
                ? FormatGiB(state.RamUsed) + " / " + FormatGiB(state.RamTotal) + "G"
                : "—";
            ramMetric.Ratio = state.RamTotal > 0 ? state.RamUsed / state.RamTotal : 0;
            expertMetric.Value = loaded
                ? FormatCompact(state.ExpertSlots) + " / " + FormatCompact(state.ExpertTotal)
                : "—";
            expertMetric.Ratio = loaded && state.ExpertTotal > 0
                ? (double)state.ExpertSlots / state.ExpertTotal
                : 0;
            long contextMax = state.Context > 0 ? state.Context : Contexts[selectedContext].Tokens;
            long contextUsed = loaded ? Math.Max(0, state.ContextUsed) : 0;
            double contextRatio = contextMax > 0 ? (double)contextUsed / contextMax : 0;
            backgroundMetric.Value = loaded
                ? FormatCompact(contextUsed) + " · " + Math.Round(contextRatio * 100) + "%"
                : "—";
            backgroundMetric.Ratio = loaded ? contextRatio : 0;
            UpdateSparkMetric(cpuMetric, state.CpuPercent, FormatPercent(state.CpuPercent), 100);
            UpdateSparkMetric(gpuMetric, state.GpuPercent, FormatPercent(state.GpuPercent), 100);
            UpdateSparkMetric(gpuPowerMetric, state.GpuPower, FormatPower(state.GpuPower),
                state.GpuPowerLimit);
            UpdateSparkMetric(gpuTempMetric, state.GpuTemp, FormatTemp(state.GpuTemp), 100);
            footerLabel.Text = "";
        }

        private void SetInitializingState()
        {
            HideStartupProgress();
            statusDot.DotColor = Color.FromArgb(86, 98, 112);
            phaseReadout.SetReadout("—", "—",
                Color.FromArgb(142, 154, 168),
                Color.FromArgb(125, 138, 153),
                Color.FromArgb(125, 138, 153));
            detailLabel.Text = UiLanguage.T(
                "正在检查 Basalt 服务状态…",
                "Checking Basalt service…");
            detailLabel.ForeColor = Color.FromArgb(118, 131, 146);
            ClearMetrics();
            footerLabel.Text = UiLanguage.T(
                "正在读取运行状态，请稍候…",
                "Reading runtime status, please wait…");
            startButton.Enabled = false;
            stopButton.Enabled = false;
            agentButton.Enabled = false;
            openButton.Enabled = false;
            setupButton.Enabled = false;
            SetContextButtonsEnabled(false);
            UpdateContextSelection();
        }

        private void SetStopped()
        {
            HideStartupProgress();
            statusDot.DotColor = Color.FromArgb(86, 98, 112);
            phaseReadout.SetReadout("—", "—",
                Color.FromArgb(142, 154, 168),
                Color.FromArgb(125, 138, 153),
                Color.FromArgb(125, 138, 153));
            detailLabel.Text = UiLanguage.T(
                "已停止 · 8081 未监听。",
                "Stopped · 8081 is not listening.");
            detailLabel.ForeColor = Color.FromArgb(118, 131, 146);
            ClearMetrics();
            startButton.Enabled = true;
            startButton.Text = UiLanguage.T("启动服务", "Start service");
            startButton.Icon = FlatIcon.Play;
            stopButton.Enabled = false;
            agentButton.Enabled = true;
            setupButton.Enabled = true;
            openButton.Enabled = false;
            SetContextButtonsEnabled(true);
            UpdateContextSelection();
        }

        private void SetError(string message)
        {
            HideStartupProgress();
            statusDot.DotColor = Color.FromArgb(240, 106, 106);
            phaseReadout.SetReadout("—", "—",
                Color.FromArgb(240, 106, 106),
                Color.FromArgb(125, 138, 153),
                Color.FromArgb(125, 138, 153));
            detailLabel.Text = message;
            ClearMetrics();
            detailLabel.ForeColor = Color.FromArgb(219, 132, 132);
            startButton.Enabled = true;
            startButton.Text = UiLanguage.T("启动服务", "Start service");
            startButton.Icon = FlatIcon.Play;
            stopButton.Enabled = false;
            agentButton.Enabled = true;
            setupButton.Enabled = true;
            openButton.Enabled = false;
            SetContextButtonsEnabled(true);
        }

        private void ShowActionError(string message)
        {
            SetError(message);
            try
            {
                MessageBox.Show(this, message, UiLanguage.T(
                    "Basalt 启动检查", "Basalt startup check"),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch
            {
            }
        }

        private void SetBusy(string text)
        {
            HideStartupProgress();
            statusDot.DotColor = Color.FromArgb(240, 166, 58);
            phaseReadout.SetReadout("—", "—",
                Color.FromArgb(240, 166, 58),
                Color.FromArgb(125, 138, 153),
                Color.FromArgb(125, 138, 153));
            ClearMetrics();
            detailLabel.Text = text + " · 请稍候，正在与 8081 通信。";
            detailLabel.ForeColor = Color.FromArgb(118, 131, 146);
            startButton.Enabled = false;
            stopButton.Enabled = false;
            agentButton.Enabled = false;
            setupButton.Enabled = false;
            openButton.Enabled = false;
            SetContextButtonsEnabled(false);
        }

        private void ClearMetrics()
        {
            vramMetric.Value = "—";
            vramMetric.Ratio = 0;
            ramMetric.Value = "—";
            ramMetric.Ratio = 0;
            expertMetric.Value = "—";
            expertMetric.Ratio = 0;
            backgroundMetric.Value = "—";
            backgroundMetric.Ratio = 0;
            cpuMetric.Value = "—";
            cpuMetric.Ratio = 0;
            cpuMetric.ClearHistory();
            gpuMetric.Value = "—";
            gpuMetric.Ratio = 0;
            gpuMetric.ClearHistory();
            gpuPowerMetric.Value = "—";
            gpuPowerMetric.Ratio = 0;
            gpuPowerMetric.ClearHistory();
            gpuTempMetric.Value = "—";
            gpuTempMetric.Ratio = 0;
            gpuTempMetric.ClearHistory();
            phaseReadout.ClearValues();
            detailLabel.ForeColor = Color.FromArgb(118, 131, 146);
        }

        private void ShowStartupProgress(double percent, string text)
        {
            if (startupProgress == null)
            {
                return;
            }
            int rounded = (int)Math.Round(Math.Max(0, Math.Min(100, percent)));
            startupProgress.Value = rounded;
            startupProgress.Visible = true;
            detailLabel.Text = text + " · " + rounded + "%";
            detailLabel.ForeColor = Color.FromArgb(201, 161, 96);
        }

        private void HideStartupProgress()
        {
            if (startupProgress == null)
            {
                return;
            }
            startupProgress.Visible = false;
            startupProgress.Value = 0;
        }

        private void SetContextButtonsEnabled(bool enabled)
        {
            if (contextChip != null)
            {
                contextChip.Enabled = enabled;
            }
            if (modelButton != null)
            {
                modelButton.Enabled = enabled;
            }
        }

        private async Task StartServiceAsync()
        {
            if (busy || running)
            {
                return;
            }

            if (!File.Exists(Path.Combine(root, "bin", "basalt.exe")))
            {
                SetError("运行环境不完整。请点右下角“配置向导”，选择目录并生成配置。");
                return;
            }
            if (!Directory.Exists(Path.Combine(root, "serve")))
            {
                SetError("缺少 serve 服务目录，请重新解压官方 ZIP 或点“配置向导”修复。");
                return;
            }
            string python = RuntimeEnvironment.Python(root);
            if (string.IsNullOrWhiteSpace(python) || !File.Exists(python))
            {
                SetError("缺少 Python 环境。请打开“配置向导”，点“安装 Python 环境”。");
                return;
            }
            if (string.IsNullOrWhiteSpace(selectedModelPath) ||
                !BasaltModelValidator.IsUsable(selectedModelPath))
            {
                EnsureModelFallback();
            }
            if (string.IsNullOrWhiteSpace(selectedModelPath) ||
                !BasaltModelValidator.IsUsable(selectedModelPath))
            {
                SetError("没有可用模型。请把 .basalt 放进 models 文件夹，再打开配置向导。");
                return;
            }

            string configPath = Path.Combine(root, Contexts[selectedContext].Config);
            string configError;
            try
            {
                // Make the on-disk presets match the selected model and each
                // context slot before starting; valid user tuning is kept when
                // the model and expected context already match.
                SetupWizardForm.EnsureConfigs(root, selectedModelPath,
                    string.IsNullOrWhiteSpace(selectedModelAlias)
                        ? Path.GetFileNameWithoutExtension(selectedModelPath)
                        : selectedModelAlias);
            }
            catch (Exception ex)
            {
                SetError("配置文件修复失败：" + ex.Message);
                return;
            }
            if (!LauncherConfig.IsUsableConfig(configPath, out configError))
            {
                SetError("配置文件不可用：" + configError);
                return;
            }

            busy = true;
            try
            {
                SetBusy("正在启动 " + Contexts[selectedContext].Label);
                startButton.Text = UiLanguage.T("启动中…", "Starting…");
                bool ok = await StartServerInternalAsync();
                if (!ok)
                {
                    SetError("启动失败，请在“配置向导”里点“打开日志”查看原因。");
                }
                else if (openWebOnStart)
                {
                    Program.OpenBrowser();
                }
            }
            catch (Exception ex)
            {
                ShowActionError("启动失败：" + ex.Message);
            }
            finally
            {
                busy = false;
                SetContextButtonsEnabled(true);
            }
        }

        private bool CheckGpuReady(out string message)
        {
            message = null;
            string engine = Path.Combine(root, "bin", "basalt.exe");
            if (!File.Exists(engine))
            {
                message = "缺少 bin\\basalt.exe，请先通过配置向导安装或修复 Basalt 运行时。";
                return false;
            }

            try
            {
                var psi = new ProcessStartInfo(engine, "--gpu-plan")
                {
                    WorkingDirectory = root,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                RuntimeEnvironment.SetLibraryPath(psi, RuntimeEnvironment.Python(root));
                using (var process = Process.Start(psi))
                {
                    if (process == null)
                    {
                        message = "无法启动引擎 GPU 检测，请检查 bin\\basalt.exe 是否完整。";
                        return false;
                    }
                    if (!process.WaitForExit(15000))
                    {
                        try { process.Kill(); } catch { }
                        message = "GPU 检测超时。请确认显卡驱动正常，且没有其他程序占满显卡。";
                        return false;
                    }

                    string output = process.StandardOutput.ReadToEnd();
                    string error = process.StandardError.ReadToEnd();
                    string detail = (output + " " + error).Trim();
                    if (detail.Length > 500) detail = detail.Substring(0, 500) + "…";
                    bool failed = process.ExitCode != 0;
                    string gpuError = "";
                    int visible = 1;
                    if (!failed)
                    {
                        try
                        {
                            int start = output.IndexOf('{');
                            int end = output.LastIndexOf('}');
                            if (start >= 0 && end > start)
                            {
                                var json = new JavaScriptSerializer();
                                var doc = json.Deserialize<Dictionary<string, object>>(
                                    output.Substring(start, end - start + 1));
                                gpuError = Convert.ToString(doc.ContainsKey("error") ? doc["error"] : "");
                                object count;
                                if (doc.TryGetValue("visible_count", out count))
                                    visible = Convert.ToInt32(count);
                            }
                            else
                            {
                                failed = true;
                            }
                        }
                        catch
                        {
                            failed = true;
                        }
                    }
                    if (!failed && string.IsNullOrWhiteSpace(gpuError) && visible > 0)
                    {
                        return true;
                    }

                    string hint = "NVIDIA 显卡驱动/GPU 不可用";
                    string all = (gpuError + " " + detail).ToLowerInvariant();
                    if (all.Contains("cudart") || all.Contains("cublas") ||
                        all.Contains("cuda") && all.Contains("dll"))
                    {
                        hint = "CUDA 运行库缺失或无法加载";
                    }
                    message = "GPU 检测失败：" + hint + "。\n\n" +
                        "请先安装/更新 NVIDIA 显卡驱动，并在命令行确认 `nvidia-smi` 能识别显卡。" +
                        "如果提示缺少 cudart/cublas，请打开配置向导点“安装 Python 环境”，" +
                        "managed 环境会自动安装 CUDA 运行库；不需要单独安装 CUDA Toolkit。\n\n" +
                        "引擎输出：" + (string.IsNullOrWhiteSpace(detail) ? "（无）" : detail);
                    return false;
                }
            }
            catch (Exception ex)
            {
                message = "GPU 检测失败：" + ex.Message +
                    "\n\n请确认已安装 NVIDIA 显卡驱动；Python 和 CUDA 运行库由配置向导安装。";
                return false;
            }
        }

        private async Task<bool> StartServerInternalAsync()
        {
            try
            {
                ShowStartupProgress(6, "正在检查运行环境");
                var gpu = await Task.Run(delegate
                {
                    string message;
                    bool ready = CheckGpuReady(out message);
                    return Tuple.Create(ready, message);
                });
                if (!gpu.Item1)
                {
                    throw new InvalidOperationException(gpu.Item2);
                }
                ShowStartupProgress(20, "显卡检查完成，正在启动引擎");
                lastServiceActivityUtc = DateTime.UtcNow;
                StartServer();
                ShowStartupProgress(30, "正在等待服务响应");
                var startupClock = Stopwatch.StartNew();
                ServerState state = null;
                long nextPollMs = 0;
                while (startupClock.Elapsed.TotalSeconds < 300)
                {
                    await Task.Delay(200);
                    if (serverProcess != null && serverProcess.HasExited)
                    {
                        DeleteLanKeyFile();
                        return false;
                    }

                    double elapsed = startupClock.Elapsed.TotalSeconds;
                    if (startupClock.ElapsedMilliseconds >= nextPollMs)
                    {
                        state = await Task.Run(() => FetchState());
                        nextPollMs += 1000;
                        if (state != null && (state.Status == "loaded" || state.Status == "unloaded" || state.Asleep))
                        {
                            DeleteLanKeyFile();
                            ShowStartupProgress(100, "服务已就绪");
                            await Task.Delay(200);
                            await RefreshAsync(false, true);
                            return true;
                        }
                    }

                    double percent = 30 + 62 * (1 - Math.Exp(-elapsed / 15.0));
                    string stage = elapsed < 2.0
                        ? "正在等待服务响应"
                        : (state != null && state.Status == "loading" ? "模型加载中" : "正在加载模型");
                    ShowStartupProgress(Math.Min(92, percent), stage);
                }
                KillServerProcess();
                return false;
            }
            catch
            {
                KillServerProcess();
                throw;
            }
        }

        private void KillServerProcess()
        {
            try
            {
                if (serverProcess == null || serverProcess.HasExited) return;
                var psi = new ProcessStartInfo(
                    Path.Combine(Environment.SystemDirectory, "taskkill.exe"),
                    "/F /T /PID " + serverProcess.Id)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var stop = Process.Start(psi)) stop.WaitForExit(5000);
            }
            catch
            {
            }
            finally
            {
                DeleteLanKeyFile();
            }
        }

        private void DeleteLanKeyFile()
        {
            string path = lanKeyFilePath;
            lanKeyFilePath = null;
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }

        private async Task CheckAutoStopAsync()
        {
            if (autoStopMinutes <= 0 || !running || busy || refreshing || requestBusy)
            {
                return;
            }
            if (lastServiceActivityUtc == default(DateTime))
            {
                lastServiceActivityUtc = DateTime.UtcNow;
                return;
            }
            if ((DateTime.UtcNow - lastServiceActivityUtc).TotalMinutes < autoStopMinutes)
            {
                return;
            }
            await StopServiceAsync();
            if (!running)
            {
                footerLabel.Text = UiLanguage.T("已按设置自动停止服务",
                    "Service stopped automatically");
                footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
            }
        }

        private async Task StopServiceAsync()
        {
            if (busy || !running)
            {
                return;
            }

            if (requestBusy)
            {
                var answer = MessageBox.Show(this,
                    "当前有请求正在生成。停止服务会中断它，继续吗？",
                    "Basalt 控制台", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes)
                {
                    return;
                }
            }

            busy = true;
            try
            {
                SetBusy("正在停止服务");
                bool stopped = await StopServerInternalAsync();
                if (!stopped)
                {
                    SetError("停止失败：8081 仍在监听。");
                    return;
                }
                running = false;
                loaded = false;
                requestBusy = false;
                SetStopped();
            }
            finally
            {
                busy = false;
                SetContextButtonsEnabled(true);
            }
        }

        private async Task<bool> StopServerInternalAsync()
        {
            // The key is already in the running server's memory (it is read
            // before the listener binds), so the temporary file is no longer
            // needed on any stop path.
            DeleteLanKeyFile();
            if (!PortOpen())
            {
                DeleteLanKeyFile();
                return true;
            }

            int pid = FindPidByPort();
            if (pid == 0)
            {
                return false;
            }

            try
            {
                using (var listener = Process.GetProcessById(pid))
                {
                    // Keep the process handle open while validating and stopping it.
                    IntPtr handle = listener.Handle;
                    if (!ServiceIdentity.Matches(listener, root)) return false;
                    var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/F /T /PID " + pid);
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    using (var stop = Process.Start(psi))
                    {
                        if (!await Task.Run(() => stop.WaitForExit(5000))) return false;
                        // taskkill can report a non-zero exit code when the
                        // process exits between the port lookup and the kill;
                        // trust the actual listening state in that case.
                        if (stop.ExitCode != 0)
                        {
                            bool closed = !PortOpen();
                            if (closed) DeleteLanKeyFile();
                            return closed;
                        }
                    }
                }
            }
            catch
            {
                bool closed = !PortOpen();
                if (closed) DeleteLanKeyFile();
                return closed;
            }

            for (int i = 0; i < 30; i++)
            {
                await Task.Delay(200);
                if (!PortOpen())
                {
                    DeleteLanKeyFile();
                    return true;
                }
            }
            return false;
        }

        private async Task OnContextClickedAsync(int index)
        {
            if (busy || index < 0 || index >= Contexts.Count)
            {
                return;
            }
            if (index == selectedContext)
            {
                UpdateContextSelection();
                return;
            }
            if (!EnsureContextConfig(index))
            {
                UpdateContextSelection();
                return;
            }

            if (!running)
            {
                selectedContext = index;
                SavePreferences();
                SetStopped();
                return;
            }

            string from = Contexts[selectedContext].Label;
            string to = Contexts[index].Label;
            var answer = MessageBox.Show(this,
                "切换上下文需要停止并重启 Basalt 服务。\n" +
                "当前正在生成的请求会被中断。\n\n" +
                from + "  →  " + to + "，继续吗？",
                "切换上下文", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes)
            {
                UpdateContextSelection();
                return;
            }

            busy = true;
            try
            {
                SetBusy("正在切换到 " + to);
                bool stopped = await StopServerInternalAsync();
                if (!stopped)
                {
                    SetError("切换失败：旧服务没有完全停止。");
                    return;
                }

                selectedContext = index;
                SavePreferences();
                UpdateContextSelection();
                phaseReadout.SetReadout("—", "—",
                    Color.FromArgb(240, 166, 58),
                    Color.FromArgb(125, 138, 153),
                    Color.FromArgb(125, 138, 153));
                detailLabel.Text = "已停止旧服务，正在用新上下文配置加载模型。";

                bool started = await StartServerInternalAsync();
                if (!started)
                {
                    SetError("切换到 " + to + " 失败，请在“配置向导”里点“打开日志”查看原因。");
                }
            }
            catch (Exception ex)
            {
                ShowActionError("切换失败：" + ex.Message);
            }
            finally
            {
                busy = false;
                SetContextButtonsEnabled(true);
            }
        }

        private bool EnsureContextConfig(int index)
        {
            string path = Path.Combine(root, Contexts[index].Config);
            string error;
            if (LauncherConfig.IsUsableConfig(path, out error))
            {
                return true;
            }
            if (string.IsNullOrWhiteSpace(selectedModelPath) ||
                !BasaltModelValidator.IsUsable(selectedModelPath))
            {
                EnsureModelFallback();
            }
            if (string.IsNullOrWhiteSpace(selectedModelPath) ||
                !BasaltModelValidator.IsUsable(selectedModelPath))
            {
                SetError("没有可用模型，无法生成上下文配置。");
                return false;
            }
            try
            {
                SetupWizardForm.EnsureConfigs(root, selectedModelPath,
                    string.IsNullOrWhiteSpace(selectedModelAlias)
                        ? Path.GetFileNameWithoutExtension(selectedModelPath)
                        : selectedModelAlias);
            }
            catch (Exception ex)
            {
                SetError("上下文配置修复失败：" + ex.Message);
                return false;
            }
            if (!LauncherConfig.IsUsableConfig(path, out error))
            {
                SetError("上下文配置不可用：" + error);
                return false;
            }
            return true;
        }

        private string GetCurrentModelPath()
        {
            if (!string.IsNullOrWhiteSpace(selectedModelPath))
            {
                return selectedModelPath;
            }
            try
            {
                string configPath = Path.Combine(root, Contexts[selectedContext].Config);
                if (File.Exists(configPath))
                {
                    string text = File.ReadAllText(configPath);
                    Match match = Regex.Match(text, "\"model\"\\s*:\\s*\"([^\"]+)\"");
                    if (match.Success)
                    {
                        string path = match.Groups[1].Value.Replace('/', '\\');
                        return Path.GetFullPath(Path.Combine(root, path));
                    }
                }
            }
            catch
            {
            }
            try
            {
                string folder = Path.Combine(root, "models");
                if (Directory.Exists(folder))
                {
                    string[] files = Directory.GetFiles(folder, "*.basalt");
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    foreach (string file in files)
                    {
                        if (BasaltModelValidator.IsUsable(file)) return Path.GetFullPath(file);
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private async Task SwitchModelAsync(string path, string alias)
        {
            if (busy || string.IsNullOrWhiteSpace(path))
            {
                return;
            }
            if (!BasaltModelValidator.IsUsable(path))
            {
                SetError("模型文件不可用，无法切换。");
                return;
            }
            if (string.IsNullOrWhiteSpace(alias))
            {
                alias = Path.GetFileNameWithoutExtension(path);
            }
            try
            {
                // Rebuild the disk presets for the new architecture before
                // touching a running service; a failed generation leaves the
                // current service untouched.
                SetupWizardForm.EnsureConfigs(root, path, alias);
            }
            catch (Exception ex)
            {
                SetError("切换模型失败：无法生成新模型配置：" + ex.Message);
                return;
            }

            if (running)
            {
                var answer = MessageBox.Show(this,
                    "切换模型会停止并重启 Basalt 服务。\n当前正在生成的请求会被中断。\n\n" +
                    modelId + "  →  " + alias + "，继续吗？",
                    "切换模型", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes)
                {
                    return;
                }
            }

            busy = true;
            bool wasRunning = running;
            try
            {
                SetBusy("正在切换到 " + alias);
                if (running)
                {
                    bool stopped = await StopServerInternalAsync();
                    if (!stopped)
                    {
                        SetError("切换模型失败：旧服务没有完全停止。");
                        return;
                    }
                }

                selectedModelPath = path;
                selectedModelAlias = alias;
                modelDisplayName = Path.GetFileNameWithoutExtension(path);
                modelId = alias;
                modelSubtitle.Text = modelDisplayName + "  ·  " +
                    UiLanguage.T("本地推理", "Local inference");
                SavePreferences();
                if (!wasRunning)
                {
                    running = false;
                    SetStopped();
                    footerLabel.Text = UiLanguage.T("已切换模型 · 点“启动服务”后生效",
                        "Model switched · start the service to apply");
                    footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                    return;
                }
                running = false;

                bool started = await StartServerInternalAsync();
                if (!started)
                {
                    SetError("切换模型失败，请在“配置向导”里点“打开日志”查看原因。");
                    return;
                }
            }
            catch (Exception ex)
            {
                ShowActionError("切换模型失败：" + ex.Message);
            }
            finally
            {
                busy = false;
                SetContextButtonsEnabled(true);
            }
        }

        private async void ShowModelSwitchMenu(Control anchor)
        {
            if (busy || modelPickerOpening)
            {
                if (modelPicker != null && !modelPicker.IsDisposed)
                {
                    modelPicker.Activate();
                }
                return;
            }

            modelPickerOpening = true;
            try
            {
                await Task.Yield();
                if (modelPicker != null && !modelPicker.IsDisposed)
                {
                    modelPicker.Activate();
                    return;
                }

                using (var picker = new ModelPickerForm(GetCurrentModelPath(), modelId, Path.Combine(root, "models")))
                {
                    modelPicker = picker;
                    try
                    {
                        if (picker.ShowDialog(this) != DialogResult.OK ||
                            string.IsNullOrWhiteSpace(picker.SelectedModelPath))
                        {
                            return;
                        }

                        string path = picker.SelectedModelPath;
                        string alias = Path.GetFileNameWithoutExtension(path);
                        await SwitchModelAsync(path, alias);
                    }
                    finally
                    {
                        modelPicker = null;
                    }
                }
            }
            finally
            {
                modelPickerOpening = false;
            }
        }

        private async Task OnUpdateButtonClickAsync()
        {
            if (updateCheckRunning || updateInProgress || busy || setupOpen ||
                launcherUpdateCheckRunning || launcherUpdateInProgress)
            {
                return;
            }
            if (!string.IsNullOrWhiteSpace(latestReleaseTag) &&
                (string.IsNullOrWhiteSpace(localBasaltVersion) ||
                 BasaltUpdateChecker.CompareVersions(latestReleaseTag, localBasaltVersion) > 0))
            {
                await RunOnlineUpdateAsync(latestReleaseTag);
                return;
            }
            await CheckForUpdatesAsync();
        }

        private async Task OnLauncherUpdateButtonClickAsync()
        {
            if (launcherUpdateCheckRunning || launcherUpdateInProgress ||
                updateInProgress || busy || setupOpen)
            {
                return;
            }
            if (pendingLauncherUpdate != null)
            {
                await PromptAndStartLauncherUpdateAsync();
                return;
            }

            launcherUpdateButton.Enabled = false;
            launcherUpdateButton.Text = UiLanguage.T("检查中…", "Checking…");
            launcherUpdateButton.Invalidate();
            try
            {
                bool found = await CheckLauncherUpdateAsync(true);
                if (found)
                {
                    await PromptAndStartLauncherUpdateAsync();
                }
            }
            finally
            {
                if (!IsDisposed)
                {
                    launcherUpdateButton.Enabled = true;
                    if (!launcherUpdateButtonActive && !launcherUpdateInProgress)
                    {
                        launcherUpdateButton.Text = LauncherUpdateLabel();
                        launcherUpdateButton.ForeColor = Color.FromArgb(146, 158, 172);
                        launcherUpdateButton.BorderColor = Color.Transparent;
                        launcherUpdateButton.Invalidate();
                    }
                }
            }
        }

        /// <summary>
        /// Checks the launcher's own public release feed. A newer launcher is
        /// offered as a browser download; it is never installed silently.
        /// Returns true when a newer release was found.
        /// </summary>
        private async Task<bool> CheckLauncherUpdateAsync(bool manual)
        {
            if (launcherUpdateCheckRunning)
            {
                return false;
            }

            launcherUpdateCheckRunning = true;
            try
            {
                LauncherReleaseInfo release = await Task.Run(
                    () => LauncherUpdateChecker.FetchLatestRelease());
                int comparison = BasaltUpdateChecker.CompareVersions(
                    release.Tag, LauncherUpdateChecker.CurrentVersion);
                if (comparison > 0)
                {
                    ShowLauncherUpdateAvailable(release);
                    if (manual)
                    {
                        footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                        footerLabel.Text = UiLanguage.T(
                            "发现控制台新版本 " + release.Tag,
                            "Control panel update " + release.Tag + " available");
                    }
                    return true;
                }

                ClearLauncherUpdateAvailable();
                if (manual)
                {
                    footerLabel.ForeColor = Color.FromArgb(88, 101, 116);
                    footerLabel.Text = UiLanguage.T(
                        "控制台已是最新版本 " + LauncherUpdateChecker.CurrentVersion,
                        "Control panel is up to date (" + LauncherUpdateChecker.CurrentVersion + ")");
                }
                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("launcher update check failed: " + ex.Message);
                if (manual)
                {
                    footerLabel.ForeColor = Color.FromArgb(214, 150, 120);
                    footerLabel.Text = UiLanguage.T(
                        "控制台更新检查失败，请稍后再试",
                        "Control panel update check failed; try again later");
                }
                return false;
            }
            finally
            {
                launcherUpdateCheckRunning = false;
            }
        }

        private void OpenReleasePage(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Debug.WriteLine("open release page failed: " + ex.Message);
                MessageBox.Show(this, "无法打开下载页面，请手动访问：\n" + url,
                    "Basalt 控制台 · 检查更新", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void ShowLauncherUpdateAvailable(LauncherReleaseInfo release)
        {
            if (release == null || string.IsNullOrWhiteSpace(release.Tag))
            {
                return;
            }
            pendingLauncherUpdate = release;
            launcherUpdateButtonActive = true;
            if (launcherUpdateNotice != null)
            {
                launcherUpdateNotice.Text = UiLanguage.T(
                    "发现新版本 " + release.Tag + " · 点此更新",
                    "Update " + release.Tag + " available · click to update");
                launcherUpdateNotice.Visible = true;
            }
            if (launcherUpdateButton != null)
            {
                launcherUpdateButton.Text = UiLanguage.T(
                    "控制台 v" + LauncherUpdateChecker.CurrentVersion + " → " + release.Tag,
                    "Console v" + LauncherUpdateChecker.CurrentVersion + " → " + release.Tag);
                launcherUpdateButton.ForeColor = Color.FromArgb(246, 183, 89);
                launcherUpdateButton.BorderColor = Color.FromArgb(92, 68, 35);
                launcherUpdateButton.Invalidate();
            }
        }

        private void ClearLauncherUpdateAvailable()
        {
            pendingLauncherUpdate = null;
            if (launcherUpdateNotice != null)
            {
                launcherUpdateNotice.Visible = false;
            }
            if (launcherUpdateButton != null && launcherUpdateButtonActive && !launcherUpdateInProgress)
            {
                launcherUpdateButtonActive = false;
                launcherUpdateButton.Text = LauncherUpdateLabel();
                launcherUpdateButton.ForeColor = Color.FromArgb(146, 158, 172);
                launcherUpdateButton.BorderColor = Color.Transparent;
                launcherUpdateButton.Invalidate();
            }
        }

        private async Task PromptAndStartLauncherUpdateAsync()
        {
            LauncherReleaseInfo release = pendingLauncherUpdate;
            if (release == null || launcherUpdateInProgress || busy || setupOpen || updateCheckRunning)
            {
                return;
            }

            DialogResult answer = MessageBox.Show(this,
                "发现 Basalt 控制台新版本 " + release.Tag + "。\n" +
                "当前版本 " + LauncherUpdateChecker.CurrentVersion + "。\n\n" +
                "是否现在下载并更新？更新会关闭当前控制台。",
                "Basalt 控制台 · 软件更新",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
            {
                return;
            }
            await RunLauncherUpdateAsync(release);
        }

        private async Task RunLauncherUpdateAsync(LauncherReleaseInfo release)
        {
            if (release == null || launcherUpdateInProgress || updateInProgress || busy || setupOpen)
            {
                return;
            }

            launcherUpdateInProgress = true;
            bool previousBusy = busy;
            busy = true;
            LauncherPreparedUpdate prepared = null;
            bool exitAfterStart = false;
            try
            {
                bool installedCopy = IsInstalledLauncherCopy();
                SetUpdateBusy(
                    UiLanguage.T("正在更新控制台", "Updating control panel"),
                    UiLanguage.T("正在下载 " + release.Tag + " 更新包…",
                        "Downloading " + release.Tag + "…"));

                Action<int, long, long> progress = delegate(int percent, long received, long total)
                {
                    if (IsDisposed)
                    {
                        return;
                    }
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            if (!launcherUpdateInProgress)
                            {
                                return;
                            }
                            launcherUpdateButton.Text = percent >= 0
                                ? UiLanguage.T("下载 " + percent + "%", "Download " + percent + "%")
                                : UiLanguage.T("下载中…", "Downloading…");
                            footerLabel.Text = UiLanguage.T(
                                "正在下载控制台 " + release.Tag + " 更新包…",
                                "Downloading control panel " + release.Tag + "…");
                            footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                        }));
                    }
                    catch
                    {
                    }
                };

                Action<string> status = delegate(string message)
                {
                    if (IsDisposed || string.IsNullOrWhiteSpace(message))
                    {
                        return;
                    }
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            if (launcherUpdateInProgress)
                            {
                                detailLabel.Text = message;
                            }
                        }));
                    }
                    catch
                    {
                    }
                };

                prepared = await Task.Run(
                    () => LauncherUpdater.Prepare(release, installedCopy, progress, status));

                if (prepared.IsInstaller)
                {
                    SetUpdateBusy(
                        UiLanguage.T("正在安装控制台", "Installing control panel"),
                        UiLanguage.T("即将关闭控制台并运行安装程序…",
                            "Closing and starting the installer…"));
                    launcherUpdateButton.Text = UiLanguage.T("安装 " + release.Tag + "…",
                        "Installing " + release.Tag + "…");
                    LauncherUpdater.StartInstaller(prepared);
                }
                else
                {
                    SetUpdateBusy(
                        UiLanguage.T("正在替换控制台", "Replacing control panel"),
                        UiLanguage.T("下载完成，正在重启…", "Downloaded; restarting…"));
                    launcherUpdateButton.Text = UiLanguage.T("重启中…", "Restarting…");
                    LauncherUpdater.StartPortableSwap(prepared, Application.ExecutablePath);
                }
                exitAfterStart = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("launcher update failed: " + ex.Message);
                if (prepared != null)
                {
                    prepared.Cleanup();
                }
                string reason = DescribeUpdateError(ex);
                if (string.IsNullOrWhiteSpace(reason) || reason == "无法读取 GitHub 更新信息")
                {
                    reason = ex.Message;
                }
                launcherUpdateButton.Text = UiLanguage.T("更新失败 · 重试", "Update failed · Retry");
                launcherUpdateButton.ForeColor = Color.FromArgb(224, 158, 126);
                launcherUpdateButton.BorderColor = Color.FromArgb(92, 58, 46);
                footerLabel.ForeColor = Color.FromArgb(214, 150, 120);
                footerLabel.Text = UiLanguage.English
                    ? "Control panel update failed: " + reason
                    : "控制台更新失败：" + reason;
            }
            finally
            {
                launcherUpdateInProgress = false;
                busy = previousBusy;
                if (!exitAfterStart && !IsDisposed)
                {
                    launcherUpdateButton.Enabled = true;
                    launcherUpdateButton.Invalidate();
                    updateButton.Enabled = true;
                    updateButton.Invalidate();
                }
            }

            if (exitAfterStart)
            {
                Application.Exit();
            }
            else if (!IsDisposed)
            {
                try
                {
                    await RefreshAsync(false);
                }
                catch
                {
                }
            }
        }

        private static bool IsInstalledLauncherCopy()
        {
            try
            {
                string exe = Path.GetFullPath(Application.ExecutablePath);
                string installedRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs",
                    "BasaltControlPanel");
                installedRoot = installedRoot.TrimEnd(Path.DirectorySeparatorChar) +
                    Path.DirectorySeparatorChar;
                return exe.StartsWith(installedRoot, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private async Task CheckForUpdatesAsync()
        {
            if (updateCheckRunning || updateInProgress || busy || setupOpen)
            {
                return;
            }

            updateCheckRunning = true;
            updateButton.Enabled = false;
            updateButton.Text = UiLanguage.T("Basalt 检查中…", "Basalt: checking…");
            updateButton.Invalidate();
            try
            {
                string local = localBasaltVersion;
                if (string.IsNullOrWhiteSpace(local))
                {
                    local = await Task.Run(() => BasaltUpdateChecker.ReadLocalVersion(root));
                    localBasaltVersion = local;
                }

                BasaltReleaseInfo release = await Task.Run(
                    () => BasaltUpdateChecker.FetchLatestRelease());
                latestReleaseTag = release.Tag;

                if (string.IsNullOrWhiteSpace(local))
                {
                    updateButton.Text = "Basalt " + release.Tag + UiLanguage.T(" · 在线安装", " · Install");
                    updateButton.ForeColor = Color.FromArgb(246, 183, 89);
                    updateButton.BorderColor = Color.FromArgb(92, 68, 35);
                }
                else
                {
                    int comparison = BasaltUpdateChecker.CompareVersions(release.Tag, local);
                    if (comparison > 0)
                    {
                        updateButton.Text = "Basalt " + release.Tag + UiLanguage.T(" 可更新", " update available");
                        updateButton.ForeColor = Color.FromArgb(246, 183, 89);
                        updateButton.BorderColor = Color.FromArgb(92, 68, 35);
                    }
                    else if (comparison < 0)
                    {
                        updateButton.Text = "Basalt " + local + (UiLanguage.English
                            ? " · Local is newer"
                            : " · 本地较新");
                        updateButton.ForeColor = Color.FromArgb(146, 158, 172);
                        updateButton.BorderColor = Color.Transparent;
                    }
                    else
                    {
                        updateButton.Text = "Basalt " + local + (UiLanguage.English
                            ? " · Up to date"
                            : " · 已是最新");
                        updateButton.ForeColor = Color.FromArgb(146, 158, 172);
                        updateButton.BorderColor = Color.Transparent;
                    }
                }

                footerLabel.ForeColor = Color.FromArgb(88, 101, 116);
                footerLabel.Text = "";
            }
            catch (Exception ex)
            {
                Debug.WriteLine("update check failed: " + ex.Message);
                string reason = DescribeUpdateError(ex);
                updateButton.Text = UiLanguage.T("Basalt 更新失败 · 重试",
                    "Basalt update failed · Retry");
                updateButton.ForeColor = Color.FromArgb(224, 158, 126);
                updateButton.BorderColor = Color.FromArgb(92, 58, 46);
                footerLabel.ForeColor = Color.FromArgb(214, 150, 120);
                footerLabel.Text = UiLanguage.English
                    ? "Update check failed: " + reason + ". Click Check updates to retry."
                    : "更新检查失败：" + reason + "，点“Basalt 更新”重试";
            }
            finally
            {
                updateButton.Enabled = true;
                updateButton.Invalidate();
                updateCheckRunning = false;
            }
        }

        private async Task RunOnlineUpdateAsync(string tag)
        {
            if (updateInProgress || string.IsNullOrWhiteSpace(tag))
            {
                return;
            }

            DialogResult confirm = MessageBox.Show(this,
                "将从官方 Release 下载并安装 " + tag + "。\n\n" +
                "只替换 bin、serve 等运行时文件，不会改动 models、模型文件或已有配置；" +
                "更新包会校验 SHA-256。\n\n继续吗？",
                "Basalt 控制台 · 在线更新",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes)
            {
                return;
            }

            updateInProgress = true;
            busy = true;
            bool wasRunning = running;
            if (!wasRunning && PortOpen())
            {
                int pid = FindPidByPort();
                if (pid != 0)
                {
                    try
                    {
                        using (var listener = Process.GetProcessById(pid))
                        {
                            wasRunning = ServiceIdentity.Matches(listener, root);
                        }
                    }
                    catch
                    {
                    }
                }
            }
            BasaltPreparedUpdate prepared = null;
            string finalFooter = null;
            Color finalFooterColor = Color.Empty;
            try
            {
                SetUpdateBusy("正在在线更新", "正在获取官方 " + tag + " 更新包…");
                updateButton.Text = "Basalt 准备更新…";

                Action<int, long, long> progress = delegate(int percent, long received, long total)
                {
                    if (IsDisposed)
                    {
                        return;
                    }
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            UpdateDownloadProgress(tag, percent, received, total);
                        }));
                    }
                    catch
                    {
                    }
                };

                prepared = await Task.Run(
                    () => BasaltUpdater.Prepare(tag, progress, root, message => BeginInvoke(new Action(() => detailLabel.Text = message))));

                if (wasRunning)
                {
                    DialogResult answer = MessageBox.Show(
                        this,
                        "在线更新需要停止当前 Basalt 服务，更新完成后会自动重启。继续吗？",
                        "Basalt 控制台 · 在线更新",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question);
                    if (answer != DialogResult.Yes)
                    {
                        updateButton.Text = "Basalt " + tag + " 可更新";
                        updateButton.ForeColor = Color.FromArgb(246, 183, 89);
                        updateButton.BorderColor = Color.FromArgb(92, 68, 35);
                        SetUpdateBusy("已取消更新", "更新包已校验通过，服务没有改动。");
                        return;
                    }

                    SetUpdateBusy("正在停止旧服务", "更新完成后会自动重启 " +
                        Contexts[selectedContext].Label + "。");
                    bool stopped = await StopServerInternalAsync();
                    if (!stopped)
                    {
                        throw new InvalidOperationException(
                            "无法停止 8081 上的旧服务，更新已取消");
                    }
                    running = false;
                    loaded = false;
                    requestBusy = false;
                    SetStopped();
                }

                SetUpdateBusy("正在安装更新", "正在替换 " + tag + " 引擎文件…");
                updateButton.Text = "Basalt 安装 " + tag + "…";
                await Task.Run(() => BasaltUpdater.Install(
                    prepared,
                    root,
                    delegate(string message)
                    {
                        if (IsDisposed)
                        {
                            return;
                        }
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                if (updateInProgress)
                                {
                                    detailLabel.Text = message;
                                }
                            }));
                        }
                        catch
                        {
                        }
                    }));

                localBasaltVersion = BasaltUpdateChecker.ReadLocalVersion(root) ?? tag;
                latestReleaseTag = tag;
                updateButton.Text = "Basalt " + tag + " · 已更新";
                updateButton.ForeColor = Color.FromArgb(78, 211, 154);
                updateButton.BorderColor = Color.FromArgb(42, 92, 74);

                if (wasRunning)
                {
                    SetUpdateBusy("正在重启服务", "更新完成，正在重新加载 " +
                        Contexts[selectedContext].Label + "…");
                    bool restarted = await StartServerInternalAsync();
                    if (restarted)
                    {
                        finalFooter = "已在线更新到 " + tag + "，服务已自动重启";
                        finalFooterColor = Color.FromArgb(78, 211, 154);
                    }
                    else
                    {
                        finalFooter = "已更新到 " + tag + "，但服务启动失败，请点“启动服务”";
                        finalFooterColor = Color.FromArgb(240, 166, 58);
                    }
                }
                else
                {
                    finalFooter = "已在线更新到 " + tag + "；当前服务未启动";
                    finalFooterColor = Color.FromArgb(78, 211, 154);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("online update failed: " + ex.Message);
                string reason = DescribeUpdateError(ex);
                if (string.IsNullOrWhiteSpace(reason) ||
                    reason == "无法读取 GitHub 更新信息")
                {
                    reason = ex.Message;
                }
                updateButton.Text = "Basalt 更新失败 · 重试";
                updateButton.ForeColor = Color.FromArgb(224, 158, 126);
                updateButton.BorderColor = Color.FromArgb(92, 58, 46);
                finalFooter = "在线更新失败：" + reason + "";
                finalFooterColor = Color.FromArgb(214, 150, 120);
            }
            finally
            {
                if (prepared != null)
                {
                    prepared.Cleanup();
                }
                updateInProgress = false;
                busy = false;
                updateButton.Enabled = true;
                launcherUpdateButton.Enabled = true;
            }

            try
            {
                await RefreshAsync(false, true, true);
            }
            catch
            {
            }
            if (!string.IsNullOrWhiteSpace(finalFooter))
            {
                footerLabel.ForeColor = finalFooterColor;
                footerLabel.Text = finalFooter;
            }
            updateButton.Enabled = true;
            launcherUpdateButton.Enabled = true;
            updateButton.Invalidate();
        }

        private void SetUpdateBusy(string status, string detail)
        {
            statusDot.DotColor = Color.FromArgb(240, 166, 58);
            phaseReadout.SetReadout("—", "—",
                Color.FromArgb(240, 166, 58),
                Color.FromArgb(125, 138, 153),
                Color.FromArgb(125, 138, 153));
            detailLabel.Text = status + " · " + detail;
            detailLabel.ForeColor = Color.FromArgb(118, 131, 146);
            startButton.Enabled = false;
            stopButton.Enabled = false;
            agentButton.Enabled = false;
            setupButton.Enabled = false;
            openButton.Enabled = false;
            updateButton.Enabled = false;
            launcherUpdateButton.Enabled = false;
            SetContextButtonsEnabled(false);
        }

        private void UpdateDownloadProgress(string tag, int percent, long received, long total)
        {
            if (!updateInProgress)
            {
                return;
            }
            if (percent >= 0)
            {
                updateButton.Text = "Basalt 下载 " + percent + "%";
                detailLabel.Text = "更新包 " +
                    (received / 1048576.0).ToString("0.0") + " / " +
                    (total <= 0 ? "?" : (total / 1048576.0).ToString("0.0")) + " MB";
            }
            else
            {
                updateButton.Text = "Basalt 下载中…";
                detailLabel.Text = "已下载 " + (received / 1048576.0).ToString("0.0") + " MB";
            }
            footerLabel.Text = "正在下载 " + tag + " 更新包…";
            footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
        }

        private static void OpenExternalUrl(string url)
        {
            try
            {
                var psi = new ProcessStartInfo(url);
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch
            {
            }
        }

        private static string DescribeUpdateError(Exception exception)
        {
            Exception current = exception;
            while (current != null)
            {
                var web = current as WebException;
                if (web != null)
                {
                    var response = web.Response as HttpWebResponse;
                    if (response != null && response.StatusCode == HttpStatusCode.Forbidden)
                    {
                        return "GitHub API 请求受限（403，匿名限流）";
                    }
                    if (web.Status == WebExceptionStatus.Timeout)
                    {
                        return "连接 GitHub 超时";
                    }
                    if (web.Status == WebExceptionStatus.NameResolutionFailure ||
                        web.Status == WebExceptionStatus.ConnectFailure ||
                        web.Status == WebExceptionStatus.ProxyNameResolutionFailure)
                    {
                        return "网络不可达";
                    }
                    return "无法连接 GitHub";
                }
                current = current.InnerException;
            }
            return "无法读取 GitHub 更新信息";
        }

        private async Task ShowAgentConfigAsync()
        {
            if (busy || agentDialogOpening)
            {
                return;
            }
            if (agentDialog != null && !agentDialog.IsDisposed)
            {
                agentDialog.Activate();
                return;
            }

            agentDialogOpening = true;
            try
            {
                await Task.Yield();
                ServerState live = null;
                if (running)
                {
                    live = await Task.Run(() => FetchState());
                    if (live != null)
                    {
                        lastState = live;
                        selectedContext = ContextIndexFor(live.Context);
                        UpdateContextSelection();
                    }
                }

                string apiKey = lanShareEnabled ? EnsureLanApiKey() : "local";

                using (var dialog = new AgentConfigForm(
                    "http://127.0.0.1:8081/v1",
                    apiKey,
                    string.IsNullOrWhiteSpace(modelId) ? "Qwen4-35B-A3B" : modelId))
                {
                    agentDialog = dialog;
                    try
                    {
                        dialog.ShowDialog(this);
                    }
                    finally
                    {
                        agentDialog = null;
                    }
                }
            }
            finally
            {
                agentDialogOpening = false;
            }
        }

        private async Task ShowLanShareDialogAsync()
        {
            if (busy || lanDialogOpening)
            {
                return;
            }

            lanDialogOpening = true;
            try
            {
                string key = lanShareEnabled ? EnsureLanApiKey() : (lanApiKey ?? "");
                using (var dialog = new LanShareForm(lanShareEnabled, key, running, modelId))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                    {
                        return;
                    }

                    bool keyChanged = dialog.ShareEnabled &&
                        !string.IsNullOrWhiteSpace(dialog.ApiKey) &&
                        !string.Equals(dialog.ApiKey, lanApiKey, StringComparison.Ordinal);
                    bool changed = dialog.ShareEnabled != lanShareEnabled || keyChanged;
                    if (!changed)
                    {
                        return;
                    }

                    bool wasRunning = running;
                    if (wasRunning)
                    {
                        string action = dialog.ShareEnabled ? "开启" : "关闭";
                        var answer = MessageBox.Show(this,
                            "应用局域网共享设置需要重启 Basalt 服务。\n" +
                            "当前正在生成的请求会被中断。\n\n" +
                            "现在" + action + "局域网共享并重启吗？",
                            "局域网共享", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                        if (answer != DialogResult.Yes)
                        {
                            return;
                        }
                    }

                    bool previousEnabled = lanShareEnabled;
                    string previousKey = lanApiKey;
                    lanShareEnabled = dialog.ShareEnabled;
                    if (!string.IsNullOrWhiteSpace(dialog.ApiKey))
                    {
                        lanApiKey = dialog.ApiKey.Trim();
                    }
                    if (!SavePreferences())
                    {
                        lanShareEnabled = previousEnabled;
                        lanApiKey = previousKey;
                        UpdateLanShareButton();
                        if (running)
                        {
                            footerLabel.Text = "无法保存局域网共享设置，请检查控制台目录写入权限。";
                            footerLabel.ForeColor = Color.FromArgb(240, 106, 106);
                        }
                        else
                        {
                            SetError("无法保存局域网共享设置，请检查控制台目录写入权限。");
                        }
                        return;
                    }
                    UpdateLanShareButton();

                    if (wasRunning)
                    {
                        await RestartForLanShareAsync();
                    }
                    else
                    {
                        footerLabel.Text = lanShareEnabled
                            ? UiLanguage.T("局域网共享已保存 · 启动服务后生效",
                                "LAN sharing saved · start the service to apply")
                            : UiLanguage.T("局域网共享已关闭", "LAN sharing is off");
                        footerLabel.ForeColor = lanShareEnabled
                            ? Color.FromArgb(201, 161, 96)
                            : Color.FromArgb(88, 101, 116);
                    }
                }
            }
            catch (Exception ex)
            {
                ShowActionError("局域网共享设置失败：" + ex.Message);
            }
            finally
            {
                lanDialogOpening = false;
            }
        }

        private async Task RestartForLanShareAsync()
        {
            busy = true;
            try
            {
                SetBusy("正在应用局域网共享设置");
                running = false;
                loaded = false;
                requestBusy = false;
                bool stopped = await StopServerInternalAsync();
                if (!stopped)
                {
                    running = PortOpen();
                    loaded = false;
                    SetError("停止服务失败，局域网共享设置未能应用。");
                    if (running)
                    {
                        // The old service is still alive: keep Stop available
                        // instead of leaving the UI in a false "stopped" state.
                        startButton.Enabled = false;
                        stopButton.Enabled = true;
                        openButton.Enabled = true;
                        detailLabel.Text = "停止服务失败，旧服务仍在运行；请重试停止。";
                    }
                    return;
                }
                bool started = await StartServerInternalAsync();
                if (!started)
                {
                    SetError("重启服务失败，请在“配置向导”里点“打开日志”查看原因。");
                    return;
                }
                footerLabel.Text = lanShareEnabled
                    ? UiLanguage.T("局域网共享已开启 · 其他设备可用共享地址访问",
                        "LAN sharing is on · other devices can use the shared address")
                    : UiLanguage.T("局域网共享已关闭", "LAN sharing is off");
                footerLabel.ForeColor = lanShareEnabled
                    ? Color.FromArgb(78, 211, 154)
                    : Color.FromArgb(88, 101, 116);
            }
            catch (Exception ex)
            {
                ShowActionError("应用局域网共享设置失败：" + ex.Message);
            }
            finally
            {
                busy = false;
                SetContextButtonsEnabled(true);
                UpdateLanShareButton();
            }
        }

        private string EnsureLanApiKey()
        {
            if (string.IsNullOrWhiteSpace(lanApiKey))
            {
                lanApiKey = LanShareNetwork.NewKey();
                // Keep the generated key across restarts even if the user
                // starts the service without reopening the sharing dialog.
                SavePreferences();
            }
            return lanApiKey;
        }

        private static void RotateLog(string path)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length < 10L * 1024L * 1024L) return;
                string old = path + ".1";
                if (File.Exists(old)) File.Delete(old);
                File.Move(path, old);
            }
            catch
            {
            }
        }

        private void StartServer()
        {
            if (PortOpen()) throw new InvalidOperationException("8081 已被占用，请先关闭正在监听的服务。");
            string python = RuntimeEnvironment.Python(root);
            if (!File.Exists(python)) throw new InvalidOperationException("缺少 Python 环境，请在配置向导中选择在线修复。");
            string config = LauncherConfig.ForLaunch(root, Contexts[selectedContext].Config, selectedModelPath, selectedModelAlias, lanShareEnabled);
            RotateLog(Path.Combine(root, "launcher_run.log"));
            DeleteLanKeyFile();
            string arguments = "/d /v:off /s /c \"\"%BASALT_CONSOLE_PYTHON%\" -B -m serve.server --engine-bin \"%BASALT_CONSOLE_ENGINE%\" --config \"%BASALT_CONSOLE_CONFIG%\"";
            if (lanShareEnabled)
            {
                lanKeyFilePath = Path.Combine(Path.GetTempPath(),
                    "basalt-console-key-" + Guid.NewGuid().ToString("N") + ".txt");
                File.WriteAllText(lanKeyFilePath, EnsureLanApiKey() + Environment.NewLine,
                    new UTF8Encoding(false));
                arguments += " --api-key-file \"%BASALT_CONSOLE_API_KEY_FILE%\"";
            }
            arguments += " >>\"launcher_run.log\" 2>&1\"";
            // Redirect through cmd so the server can keep its log open after the GUI exits.
            // Only validated paths are passed through environment variables, never model text or shell fragments.
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), arguments);
            psi.EnvironmentVariables["BASALT_CONSOLE_PYTHON"] = python;
            psi.EnvironmentVariables["BASALT_CONSOLE_ENGINE"] = Path.Combine(root, "bin", "basalt.exe");
            psi.EnvironmentVariables["BASALT_CONSOLE_CONFIG"] = config;
            if (!string.IsNullOrWhiteSpace(lanKeyFilePath))
            {
                psi.EnvironmentVariables["BASALT_CONSOLE_API_KEY_FILE"] = lanKeyFilePath;
            }
            RuntimeEnvironment.SetLibraryPath(psi, python);
            psi.WorkingDirectory = root;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            if (serverProcess != null) serverProcess.Dispose();
            serverProcess = Process.Start(psi);
        }

        private static bool PortOpen()
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var ar = client.BeginConnect("127.0.0.1", 8081, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(700))
                    {
                        return false;
                    }
                    client.EndConnect(ar);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static int FindPidByPort()
        {
            try
            {
                var psi = new ProcessStartInfo("netstat.exe", "-ano");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                using (var process = Process.Start(psi))
                {
                    string text = process.StandardOutput.ReadToEnd();
                    process.WaitForExit(3000);
                    foreach (string raw in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (raw.IndexOf("LISTENING", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            continue;
                        }
                        string[] parts = raw.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length < 5 || !parts[1].EndsWith(":8081", StringComparison.Ordinal))
                        {
                            continue;
                        }
                        int pid;
                        if (int.TryParse(parts[parts.Length - 1], out pid))
                        {
                            return pid;
                        }
                    }
                }
            }
            catch
            {
            }
            return 0;
        }

        private ServerState FetchState()
        {
            try
            {
                var models = ReadJson("http://127.0.0.1:8081/v1/models",
                    lanShareEnabled ? lanApiKey : null);
                if (models == null)
                {
                    LogDebug("models null");
                    return null;
                }
                var data = AsList(Get(models, "data"));
                if (data == null || data.Count == 0)
                {
                    LogDebug("data null");
                    return null;
                }
                var first = data[0] as Dictionary<string, object>;
                if (first == null)
                {
                    LogDebug("first null");
                    return null;
                }

                var metrics = ReadJson("http://127.0.0.1:8081/metrics",
                    lanShareEnabled ? lanApiKey : null);
                if (metrics == null)
                {
                    LogDebug("metrics null");
                    return null;
                }

                var state = new ServerState();
                state.ModelId = Str(first, "id");
                state.Status = Str(Get(first, "status"), "value");
                state.Asleep = Bool(first, "asleep");
                state.Context = Long(Get(first, "meta"), "n_ctx");
                state.LiveState = Str(Get(metrics, "live"), "state");
                state.TokS = Double(Get(metrics, "live"), "tok_s");
                // The engine keeps its last prefill mean after decode starts, so a
                // live value is valid only while reading. Otherwise mirror the web
                // UI: newest request's newly read tokens / prompt time.
                double livePrefill = Double(Get(metrics, "live"), "prefill_tok_s_mean");
                state.PrefillTokS = string.Equals(state.LiveState, "reading", StringComparison.OrdinalIgnoreCase) &&
                    livePrefill > 0
                    ? livePrefill
                    : LastPrefillRate(metrics);
                state.PrefillAvailable = state.PrefillTokS > 0;
                state.ExpertSlots = Long(Get(metrics, "engine"), "expert_slots");
                state.ExpertTotal = Long(Get(metrics, "engine"), "expert_total");

                IList slots = ReadJsonList("http://127.0.0.1:8081/slots",
                    lanShareEnabled ? lanApiKey : null);
                if (slots != null)
                {
                    foreach (object item in slots)
                    {
                        long used = Long(item, "ctx_used");
                        if (used > state.ContextUsed)
                        {
                            state.ContextUsed = used;
                        }
                    }
                }

                object hardware = Get(metrics, "hardware");
                state.CpuPercent = Get(hardware, "cpu") != null
                    ? Double(hardware, "cpu")
                    : -1;
                var gpus = AsList(Get(hardware, "gpus"));
                if (gpus != null)
                {
                    bool firstGpu = true;
                    foreach (object item in gpus)
                    {
                        state.VramUsed += Double(item, "mem_used");
                        state.VramTotal += Double(item, "mem_total");
                        if (firstGpu)
                        {
                            if (Get(item, "util") != null) state.GpuPercent = Double(item, "util");
                            if (Get(item, "temp") != null) state.GpuTemp = Double(item, "temp");
                            if (Get(item, "power") != null) state.GpuPower = Double(item, "power");
                            if (Get(item, "power_limit") != null)
                            {
                                state.GpuPowerLimit = Double(item, "power_limit");
                            }
                            firstGpu = false;
                        }
                    }
                }
                state.RamUsed = Double(hardware, "ram_used");
                state.RamTotal = Double(hardware, "ram_total");
                return state;
            }
            catch (Exception ex)
            {
                LogDebug("fetch " + ex);
                return null;
            }
        }

        private static double LastPrefillRate(object metrics)
        {
            IList requests = AsList(Get(metrics, "requests"));
            if (requests == null)
            {
                return 0;
            }
            foreach (object item in requests)
            {
                long prompt = Long(item, "prompt_tokens");
                long reused = Long(item, "reused");
                long read = prompt - reused;
                double promptMs = Double(item, "prompt_ms");
                if (read >= 512 && promptMs > 0)
                {
                    return read / (promptMs / 1000.0);
                }
            }
            return 0;
        }

        private static Dictionary<string, object> ReadJson(string url, string apiKey = null)
        {
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Timeout = 2500;
                request.ReadWriteTimeout = 2500;
                request.Proxy = null;
                request.KeepAlive = false;
                if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    request.Headers["Authorization"] = "Bearer " + apiKey.Trim();
                }
                using (var response = request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    var json = new JavaScriptSerializer();
                    return json.Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
                }
            }
            catch (Exception ex)
            {
                LogDebug("read " + url + " " + ex.Message);
                return null;
            }
        }

        private static IList ReadJsonList(string url, string apiKey = null)
        {
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Timeout = 2500;
                request.ReadWriteTimeout = 2500;
                request.Proxy = null;
                request.KeepAlive = false;
                if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    request.Headers["Authorization"] = "Bearer " + apiKey.Trim();
                }
                using (var response = request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    var json = new JavaScriptSerializer();
                    return json.Deserialize<object>(reader.ReadToEnd()) as IList;
                }
            }
            catch (Exception ex)
            {
                LogDebug("read " + url + " " + ex.Message);
                return null;
            }
        }

        private static void LogDebug(string message)
        {
            try
            {
                File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "control_error.log"),
                    DateTime.Now.ToString("s") + " " + message + Environment.NewLine);
            }
            catch
            {
            }
        }

        private static PostResult PostJson(string path, string body)
        {
            var result = new PostResult();
            try
            {
                var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:8081" + path);
                request.Method = "POST";
                request.ContentType = "application/json";
                request.Timeout = 10000;
                request.ReadWriteTimeout = 10000;
                request.Proxy = null;
                request.KeepAlive = false;
                byte[] bytes = Encoding.UTF8.GetBytes(body);
                request.ContentLength = bytes.Length;
                using (var stream = request.GetRequestStream())
                {
                    stream.Write(bytes, 0, bytes.Length);
                }
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    result.Status = (int)response.StatusCode;
                    result.Body = reader.ReadToEnd();
                }
            }
            catch (WebException ex)
            {
                var response = ex.Response as HttpWebResponse;
                if (response != null)
                {
                    result.Status = (int)response.StatusCode;
                    using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    {
                        result.Body = reader.ReadToEnd();
                    }
                }
                else
                {
                    result.Status = 0;
                    result.Body = ex.Message;
                }
            }
            catch (Exception ex)
            {
                result.Status = 0;
                result.Body = ex.Message;
            }
            return result;
        }

        private static object Get(object root, params string[] path)
        {
            object current = root;
            foreach (string key in path)
            {
                var dict = current as Dictionary<string, object>;
                if (dict == null || !dict.ContainsKey(key))
                {
                    return null;
                }
                current = dict[key];
            }
            return current;
        }

        private static IList AsList(object value)
        {
            return value as IList;
        }

        private static string Str(object root, string key)
        {
            object value = Get(root, key);
            return value == null ? "" : Convert.ToString(value);
        }

        private static bool Bool(object root, string key)
        {
            object value = Get(root, key);
            if (value == null)
            {
                return false;
            }
            bool parsed;
            return bool.TryParse(Convert.ToString(value), out parsed) && parsed;
        }

        private static long Long(object root, string key)
        {
            object value = Get(root, key);
            if (value == null)
            {
                return 0;
            }
            long parsed;
            return long.TryParse(Convert.ToString(value), out parsed) ? parsed : 0;
        }

        private static double Double(object root, string key)
        {
            object value = Get(root, key);
            if (value == null)
            {
                return 0;
            }
            double parsed;
            return double.TryParse(Convert.ToString(value), out parsed) ? parsed : 0;
        }

        private static string FormatInt(long value)
        {
            return value <= 0 ? "—" : value.ToString("N0");
        }

        private static string FormatGiB(double bytes)
        {
            return bytes <= 0 ? "—" : (bytes / 1024d / 1024d / 1024d).ToString("F1");
        }

        private static string FormatRate(double value)
        {
            return value > 0 ? value.ToString("F0") + " tok/s" : "0 tok/s";
        }

        private static string FormatPercent(double value)
        {
            return value >= 0 ? Math.Round(value).ToString("F0") + "%" : "—";
        }

        private static string FormatPower(double value)
        {
            return value >= 0 ? value.ToString("F0") + " W" : "—";
        }

        private static string FormatTemp(double value)
        {
            return value >= 0 ? Math.Round(value).ToString("F0") + "°C" : "—";
        }

        private static void UpdateSparkMetric(MetricTile tile, double value, string text, double max)
        {
            tile.SparkMax = max > 0 ? max : 100;
            if (value < 0 || double.IsNaN(value) || double.IsInfinity(value))
            {
                tile.Value = "—";
                tile.Ratio = 0;
                return;
            }
            tile.Value = text;
            tile.Ratio = value / tile.SparkMax;
            tile.PushHistory(value);
        }

        private static string FormatCompact(long value)
        {
            if (value <= 0)
            {
                return "0";
            }
            if (value >= 1000000)
            {
                return (value / 1000000d).ToString("0.#") + "M";
            }
            if (value >= 1000)
            {
                return (value / 1000d).ToString("0.#") + "K";
            }
            return value.ToString("N0");
        }

        private static string EscapeJson(string value)
        {
            return (value ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static bool IsBasaltRoot(string path)
        {
            try
            {
                return !string.IsNullOrWhiteSpace(path) &&
                    File.Exists(Path.Combine(Path.GetFullPath(path), "bin", "basalt.exe"));
            }
            catch
            {
                return false;
            }
        }

        private static string ReadLauncherRoot(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = (raw ?? "").Trim();
                    if (line.StartsWith("basalt_root=", StringComparison.OrdinalIgnoreCase))
                    {
                        return line.Substring("basalt_root=".Length).Trim();
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static void SaveLauncherRoot(string path, string root)
        {
            try
            {
                LauncherConfig.Write(path, "basalt_root=" + root + Environment.NewLine);
            }
            catch (Exception ex) { throw new IOException("无法保存运行目录：" + path, ex); }
        }

        private string ResolveBasaltRoot()
        {
            // 1. 启动器就在 Basalt 根目录里：优先当前目录。
            if (IsBasaltRoot(launcherDir))
            {
                return launcherDir;
            }

            // 2. 读取上次手动选择的 Basalt 目录。
            string configured = ReadLauncherRoot(LauncherStorage.PathsReadPath);
            try
            {
                if (!string.IsNullOrWhiteSpace(configured) && !Path.IsPathRooted(configured))
                {
                    configured = Path.Combine(launcherDir, configured);
                }
            }
            catch
            {
            }
            if (IsBasaltRoot(configured))
            {
                return Path.GetFullPath(configured);
            }

            // 3. 启动器与 Basalt 目录并排时，自动识别。
            try
            {
                string parent = Directory.GetParent(launcherDir) == null
                    ? null
                    : Directory.GetParent(launcherDir).FullName;
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    foreach (string name in new[] { "Basalt", "basalt" })
                    {
                        string sibling = Path.Combine(parent, name);
                        if (IsBasaltRoot(sibling))
                        {
                            try { SaveLauncherRoot(pathsPath, sibling); } catch { }
                            return Path.GetFullPath(sibling);
                        }
                    }
                }
            }
            catch
            {
            }

            // 4. 没有手动设置时使用默认目录；交给配置向导。
            return DefaultBasaltRoot();
        }

        private static string DefaultBasaltRoot()
        {
            try
            {
                var drive = new DriveInfo("D");
                if (drive.IsReady && drive.DriveType == DriveType.Fixed)
                {
                    return @"D:\Basalt";
                }
            }
            catch
            {
            }

            // 没有可写的 D 盘时退回到用户本地应用数据目录，避免默认路径不可用。
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Basalt");
        }

        private void LoadPreferences()
        {
            openWebOnStart = false;
            lanShareEnabled = false;
            lanApiKey = null;
            UiLanguage.English = false;
            string savedModel = null;
            string savedModelAlias = null;
            try
            {
                string path = LauncherStorage.PrefsReadPath;
                if (!File.Exists(path))
                {
                    EnsureModelFallback();
                    return;
                }
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = (raw ?? "").Trim();
                    if (line.StartsWith("open_web_on_start=", StringComparison.OrdinalIgnoreCase))
                    {
                        string value = line.Substring("open_web_on_start=".Length).Trim();
                        openWebOnStart = value == "1" ||
                            value.Equals("true", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (line.StartsWith("lan_share=", StringComparison.OrdinalIgnoreCase))
                    {
                        string value = line.Substring("lan_share=".Length).Trim();
                        lanShareEnabled = value == "1" ||
                            value.Equals("true", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (line.StartsWith("lan_api_key=", StringComparison.OrdinalIgnoreCase))
                    {
                        lanApiKey = line.Substring("lan_api_key=".Length).Trim();
                    }
                    else if (line.StartsWith("language=", StringComparison.OrdinalIgnoreCase))
                    {
                        string value = line.Substring("language=".Length).Trim();
                        UiLanguage.English = value.Equals("en", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (line.StartsWith("selected_context=", StringComparison.OrdinalIgnoreCase))
                    {
                        string value = line.Substring("selected_context=".Length).Trim();
                        int context;
                        if (int.TryParse(value, out context) &&
                            context >= 0 && context < Contexts.Count)
                        {
                            selectedContext = context;
                        }
                    }
                    else if (line.StartsWith("selected_model=", StringComparison.OrdinalIgnoreCase))
                    {
                        savedModel = line.Substring("selected_model=".Length).Trim();
                    }
                    else if (line.StartsWith("selected_model_alias=", StringComparison.OrdinalIgnoreCase))
                    {
                        savedModelAlias = line.Substring("selected_model_alias=".Length).Trim();
                    }
                }

                if (!string.IsNullOrWhiteSpace(savedModel))
                {
                    string candidate = savedModel;
                    if (!Path.IsPathRooted(candidate))
                    {
                        candidate = candidate.IndexOf('\\') >= 0 || candidate.IndexOf('/') >= 0
                            ? Path.Combine(root, candidate)
                            : Path.Combine(root, "models", candidate);
                    }
                    if (BasaltModelValidator.IsUsable(candidate))
                    {
                        selectedModelPath = Path.GetFullPath(candidate);
                        selectedModelAlias = savedModelAlias;
                        modelDisplayName = Path.GetFileNameWithoutExtension(selectedModelPath);
                        modelId = string.IsNullOrWhiteSpace(selectedModelAlias)
                            ? modelDisplayName
                            : selectedModelAlias;
                    }
                }
            }
            catch
            {
            }
            EnsureModelFallback();
        }

        private void EnsureModelFallback()
        {
            if (!string.IsNullOrWhiteSpace(selectedModelPath) &&
                BasaltModelValidator.IsUsable(selectedModelPath))
            {
                return;
            }

            selectedModelPath = null;
            selectedModelAlias = null;
            try
            {
                string folder = Path.Combine(root, "models");
                if (!Directory.Exists(folder))
                {
                    return;
                }
                string[] files = Directory.GetFiles(folder, "*.basalt");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (string file in files)
                {
                    if (!BasaltModelValidator.IsUsable(file)) continue;
                    selectedModelPath = Path.GetFullPath(file);
                    modelDisplayName = Path.GetFileNameWithoutExtension(selectedModelPath);
                    selectedModelAlias = modelDisplayName;
                    modelId = modelDisplayName;
                    return;
                }
            }
            catch
            {
            }
        }

        private string GetModelPreferenceValue()
        {
            if (string.IsNullOrWhiteSpace(selectedModelPath))
            {
                return "";
            }
            try
            {
                string full = Path.GetFullPath(selectedModelPath);
                string modelsRoot = Path.GetFullPath(Path.Combine(root, "models"));
                if (full.StartsWith(modelsRoot + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return Path.Combine("models", full.Substring(modelsRoot.Length + 1));
                }
                return full;
            }
            catch
            {
                return selectedModelPath;
            }
        }

        private void LoadAutoStopPreference()
        {
            autoStopMinutes = EngineTuning.LoadAutoStopMinutes();
            UpdateAutoStopButton();
        }

        private void UpdateAutoStopButton()
        {
            if (autoStopButton == null)
            {
                return;
            }
            autoStopButton.Text = autoStopMinutes <= 0
                ? UiLanguage.T("自动停止服务 关", "Auto-stop service off")
                : UiLanguage.T("自动停止服务 " + autoStopMinutes + "分",
                    "Auto-stop service " + autoStopMinutes + "m");
        }

        private static string LauncherUpdateLabel()
        {
            return UiLanguage.T(
                "控制台 v" + LauncherUpdateChecker.CurrentVersion,
                "Console v" + LauncherUpdateChecker.CurrentVersion);
        }

        private void ShowAutoStopDialog()
        {
            using (var dialog = new AutoStopForm(autoStopMinutes))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
            }
            LoadAutoStopPreference();
            footerLabel.ForeColor = Color.FromArgb(88, 101, 116);
            footerLabel.Text = autoStopMinutes <= 0
                ? UiLanguage.T("已关闭自动停止服务", "Auto-stop service disabled")
                : UiLanguage.T("已设置空闲 " + autoStopMinutes + " 分钟后停止服务",
                    "Stop after " + autoStopMinutes + " idle minutes");
        }

        private bool SavePreferences()
        {
            try
            {
                string kvResidentMode = LauncherStorage.ReadValue(
                    LauncherStorage.PrefsReadPath, "kv_resident_mode");
                LauncherConfig.Write(prefsPath,
                    "open_web_on_start=" + (openWebOnStart ? "1" : "0") + Environment.NewLine +
                    "lan_share=" + (lanShareEnabled ? "1" : "0") + Environment.NewLine +
                    "lan_api_key=" + (lanApiKey ?? "") + Environment.NewLine +
                    "language=" + (UiLanguage.English ? "en" : "zh") + Environment.NewLine +
                    "selected_context=" + selectedContext + Environment.NewLine +
                    "selected_model=" + GetModelPreferenceValue() + Environment.NewLine +
                    "selected_model_alias=" + (selectedModelAlias ?? "") + Environment.NewLine +
                    "auto_stop_minutes=" + autoStopMinutes + Environment.NewLine +
                    (string.IsNullOrWhiteSpace(kvResidentMode)
                        ? ""
                        : "kv_resident_mode=" + kvResidentMode + Environment.NewLine));
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void ApplyLanguage()
        {
            UiLanguage.Apply(this);
            UpdateAutoStopButton();
            UpdateLanShareButton();
            if (launcherUpdateButton != null && !launcherUpdateButtonActive &&
                !launcherUpdateInProgress && !launcherUpdateCheckRunning)
            {
                launcherUpdateButton.Text = LauncherUpdateLabel();
            }
            if (phaseReadout != null)
            {
                phaseReadout.Invalidate();
            }
            if (contextChip != null)
            {
                contextChip.Invalidate();
            }
            Invalidate(true);
        }

        private void OpenLog()
        {
            try
            {
                string log = Path.Combine(root, "launcher_run.log");
                if (File.Exists(log))
                {
                    Process.Start(new ProcessStartInfo(log) { UseShellExecute = true });
                }
                else
                {
                    MessageBox.Show(this, "还没有生成日志文件。", "Basalt 控制台",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Basalt 控制台",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private sealed class ContextOption
        {
            public readonly string Label;
            public readonly string Config;
            public readonly long Tokens;

            public ContextOption(string label, string config, long tokens)
            {
                Label = label;
                Config = config;
                Tokens = tokens;
            }
        }

        private sealed class ServerState
        {
            public string ModelId = "Qwen4-35B-A3B";
            public string Status = "";
            public string LiveState = "";
            public bool Asleep;
            public long Context;
            public long ExpertSlots;
            public long ExpertTotal;
            public long ContextUsed;
            public double VramUsed;
            public double VramTotal;
            public double RamUsed;
            public double RamTotal;
            public double TokS;
            public double PrefillTokS;
            public bool PrefillAvailable;
            public double CpuPercent = -1;
            public double GpuPercent = -1;
            public double GpuTemp = -1;
            public double GpuPower = -1;
            public double GpuPowerLimit = 300;
        }

        private sealed class PostResult
        {
            public int Status;
            public string Body = "";
        }
    }

    internal sealed class DarkMenuColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground
        {
            get { return Color.FromArgb(21, 27, 35); }
        }
        public override Color ImageMarginGradientBegin
        {
            get { return Color.FromArgb(21, 27, 35); }
        }
        public override Color ImageMarginGradientMiddle
        {
            get { return Color.FromArgb(21, 27, 35); }
        }
        public override Color ImageMarginGradientEnd
        {
            get { return Color.FromArgb(21, 27, 35); }
        }
        public override Color MenuBorder
        {
            get { return Color.FromArgb(45, 56, 69); }
        }
        public override Color MenuItemBorder
        {
            get { return Color.FromArgb(45, 56, 69); }
        }
        public override Color MenuItemSelected
        {
            get { return Color.FromArgb(39, 47, 58); }
        }
        public override Color MenuItemSelectedGradientBegin
        {
            get { return Color.FromArgb(39, 47, 58); }
        }
        public override Color MenuItemSelectedGradientEnd
        {
            get { return Color.FromArgb(39, 47, 58); }
        }
        public override Color SeparatorDark
        {
            get { return Color.FromArgb(45, 56, 69); }
        }
        public override Color SeparatorLight
        {
            get { return Color.FromArgb(45, 56, 69); }
        }
    }

    internal sealed class ContextSelectorItem
    {
        public readonly int Index;
        public readonly string Label;
        public readonly long Tokens;

        public ContextSelectorItem(int index, string label, long tokens)
        {
            Index = index;
            Label = label;
            Tokens = tokens;
        }
    }

    internal sealed class ContextSelectorPopup : Form
    {
        public event Action<int> ContextChosen;

        private readonly List<ContextSelectorItem> items;
        private readonly string currentLabel;
        private readonly long currentTokens;
        private readonly Control anchorControl;
        private readonly float scale;
        private readonly Font titleFont;
        private readonly Font subFont;
        private readonly Font itemFont;
        private readonly Font tokenFont;
        private readonly Font footFont;
        private int hoverIndex = -1;
        private bool readyToClose;

        private const int BaseWidth = 144;
        private const int BaseHeader = 6;
        private const int BaseRow = 46;
        private const int BaseFooter = 6;

        public ContextSelectorPopup(IList<ContextSelectorItem> options, string current, long tokens, float dpiScale, Control anchor)
        {
            items = new List<ContextSelectorItem>(options);
            currentLabel = current;
            currentTokens = tokens;
            anchorControl = anchor;
            scale = dpiScale;

            Text = "上下文长度";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(13, 18, 24);
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw, true);

            titleFont = UiScale.CreateFont("Microsoft YaHei UI", 8.6F, FontStyle.Bold, scale);
            subFont = UiScale.CreateFont("Microsoft YaHei UI", 6.9F, FontStyle.Regular, scale);
            itemFont = UiScale.CreateFont("Microsoft YaHei UI", 9.6F, FontStyle.Bold, scale);
            tokenFont = UiScale.CreateFont("Microsoft YaHei UI", 6.8F, FontStyle.Regular, scale);
            footFont = UiScale.CreateFont("Microsoft YaHei UI", 6.6F, FontStyle.Regular, scale);

            ClientSize = new Size(
                S(BaseWidth),
                S(BaseHeader + BaseRow * Math.Max(1, items.Count) + BaseFooter));
            UpdateRegion();

            Shown += delegate
            {
                readyToClose = true;
                Activate();
            };
            UiMotion.FadeInPopup(this);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000;
                return cp;
            }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (readyToClose && !IsCursorOverAnchor())
            {
                Close();
            }
        }

        private bool IsCursorOverAnchor()
        {
            if (anchorControl == null || anchorControl.IsDisposed)
            {
                return false;
            }
            try
            {
                return anchorControl.RectangleToScreen(anchorControl.ClientRectangle)
                    .Contains(Cursor.Position);
            }
            catch
            {
                return false;
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateRegion();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int next = HitTest(e.Location);
            if (next != hoverIndex)
            {
                hoverIndex = next;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverIndex != -1)
            {
                hoverIndex = -1;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left)
            {
                return;
            }
            int index = HitTest(e.Location);
            if (index < 0)
            {
                return;
            }

            int contextIndex = items[index].Index;
            Close();
            Action<int> handler = ContextChosen;
            if (handler != null)
            {
                handler(contextIndex);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            e.Graphics.Clear(BackColor);

            Rectangle bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = CardPanel.RoundRect(bounds, S(14)))
            using (var fill = new LinearGradientBrush(bounds,
                       Color.FromArgb(27, 34, 43), Color.FromArgb(13, 18, 25), 90f))
            using (var border = new Pen(Color.FromArgb(58, 71, 86), Math.Max(1f, scale * 0.8f)))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(border, path);
            }

            using (var topLight = new Pen(Color.FromArgb(42, 53, 66), Math.Max(1f, scale * 0.7f)))
            {
                e.Graphics.DrawLine(topLight, S(18), S(1), Width - S(18), S(1));
            }

            int rowTop = S(BaseHeader);
            for (int i = 0; i < items.Count; i++)
            {
                Rectangle row = new Rectangle(
                    S(5), rowTop + S(BaseRow * i), Width - S(10), S(BaseRow));
                bool hover = i == hoverIndex;

                if (hover)
                {
                    using (GraphicsPath rowPath = CardPanel.RoundRect(row, S(9)))
                    using (var rowFill = new LinearGradientBrush(row,
                               Color.FromArgb(48, 39, 25), Color.FromArgb(35, 30, 22), 0f))
                    {
                        e.Graphics.FillPath(rowFill, rowPath);
                    }
                    using (var accent = new SolidBrush(Color.FromArgb(240, 166, 58)))
                    {
                        e.Graphics.FillRectangle(accent, row.X + S(1), row.Y + S(11),
                            S(2), row.Height - S(22));
                    }
                }

                int dotX = row.X + S(11);
                int dotY = row.Top + row.Height / 2;
                using (var dot = new SolidBrush(hover
                           ? Color.FromArgb(240, 166, 58)
                           : Color.FromArgb(78, 92, 108)))
                {
                    e.Graphics.FillEllipse(dot, dotX, dotY - S(2), S(4), S(4));
                }

                TextRenderer.DrawText(e.Graphics, items[i].Label, itemFont,
                    new Rectangle(row.X + S(21), row.Y, row.Width - S(48), row.Height),
                    hover ? Color.FromArgb(255, 242, 218) : Color.FromArgb(226, 233, 241),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                if (hover)
                {
                    int cx = row.Right - S(15);
                    int cy = row.Top + row.Height / 2;
                    using (var arrow = new Pen(Color.FromArgb(240, 166, 58), Math.Max(1f, scale)))
                    {
                        e.Graphics.DrawLine(arrow, cx - S(3), cy - S(3), cx, cy);
                        e.Graphics.DrawLine(arrow, cx, cy, cx - S(3), cy + S(3));
                    }
                }

                if (i < items.Count - 1)
                {
                    using (var sep = new Pen(Color.FromArgb(31, 40, 51), Math.Max(1f, scale * 0.7f)))
                    {
                        e.Graphics.DrawLine(sep, row.X + S(14), row.Bottom - S(1),
                            row.Right - S(14), row.Bottom - S(1));
                    }
                }
            }
        }

        private int HitTest(Point point)
        {
            int top = S(BaseHeader);
            for (int i = 0; i < items.Count; i++)
            {
                Rectangle row = new Rectangle(S(5), top + S(BaseRow * i), Width - S(10), S(BaseRow));
                if (row.Contains(point))
                {
                    return i;
                }
            }
            return -1;
        }

        private void UpdateRegion()
        {
            if (Width <= 0 || Height <= 0)
            {
                return;
            }
            using (GraphicsPath path = CardPanel.RoundRect(new Rectangle(0, 0, Width, Height), S(12)))
            {
                Region old = Region;
                Region = new Region(path);
                if (old != null)
                {
                    old.Dispose();
                }
            }
        }

        private int S(int value)
        {
            return (int)Math.Round(value * scale);
        }

        private static string FormatTokens(long value)
        {
            return value.ToString("N0");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                titleFont.Dispose();
                subFont.Dispose();
                itemFont.Dispose();
                tokenFont.Dispose();
                footFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class AgentConfigForm : ScaledForm
    {
        private readonly Label copyStatus;
        private readonly string currentModel;
        private readonly string apiKey;
        private readonly Dictionary<AgentPresetKind, Label> presetStates =
            new Dictionary<AgentPresetKind, Label>();

        public AgentConfigForm(string baseUrl, string apiKey, string model)
        {
            currentModel = model;
            this.apiKey = string.IsNullOrWhiteSpace(apiKey) ? "local" : apiKey.Trim();
            Text = "Agent 配置";
            ClientSize = new Size(480, 360);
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
            title.Size = new Size(330, 32);
            title.Font = new Font("Microsoft YaHei UI", 15.5F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = Color.FromArgb(246, 248, 251);
            title.BackColor = Color.Transparent;
            title.Text = "Agent 配置";
            Controls.Add(title);

            var subtitle = new Label();
            subtitle.AutoSize = false;
            subtitle.Location = new Point(22, 40);
            subtitle.Size = new Size(430, 18);
            subtitle.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
            subtitle.ForeColor = Color.FromArgb(136, 148, 162);
            subtitle.BackColor = Color.Transparent;
            subtitle.Text = "OpenAI Compatible   ·   本机 Basalt 服务";
            Controls.Add(subtitle);

            var card = new CardPanel();
            card.Location = new Point(20, 60);
            card.Size = new Size(440, 116);
            card.BackColor = Color.FromArgb(19, 25, 33);
            card.BorderColor = Color.FromArgb(40, 51, 63);
            card.Radius = 14;
            Controls.Add(card);

            AddField(card, "接口地址", baseUrl, 6, true);
            AddField(card, "API Key", apiKey, 42, true);
            AddField(card, "当前模型", model, 78, true);

            var presetTitle = new Label();
            presetTitle.AutoSize = false;
            presetTitle.Location = new Point(20, 180);
            presetTitle.Size = new Size(220, 18);
            presetTitle.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold, GraphicsUnit.Point);
            presetTitle.ForeColor = Color.FromArgb(230, 235, 241);
            presetTitle.BackColor = Color.Transparent;
            presetTitle.Text = "一键接入";
            Controls.Add(presetTitle);

            AddPresetCard(AgentPresetKind.DeepSeekHarness, "DeepSeek Harness", 20, 212);
            AddPresetCard(AgentPresetKind.WorkBuddy, "WorkBuddy", 248, 212);

            var note = new Label();
            note.AutoSize = false;
            note.Location = new Point(20, 296);
            note.Size = new Size(440, 16);
            note.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            note.ForeColor = Color.FromArgb(106, 118, 132);
            note.BackColor = Color.Transparent;
            note.Text = "API Key 填 local 即可；一键配置会先备份，取消接入会移除 Basalt 配置。";
            Controls.Add(note);

            var close = new Button();
            close.Text = "关闭";
            close.Location = new Point(384, 318);
            close.Size = new Size(76, 28);
            close.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
            close.FlatStyle = FlatStyle.Flat;
            close.FlatAppearance.BorderSize = 1;
            close.FlatAppearance.BorderColor = Color.FromArgb(44, 55, 68);
            close.FlatAppearance.MouseOverBackColor = Color.FromArgb(40, 49, 61);
            close.FlatAppearance.MouseDownBackColor = Color.FromArgb(22, 28, 36);
            close.BackColor = Color.FromArgb(27, 34, 43);
            close.ForeColor = Color.FromArgb(170, 181, 193);
            close.UseVisualStyleBackColor = false;
            close.TabStop = false;
            close.Cursor = Cursors.Hand;
            close.DialogResult = DialogResult.Cancel;
            close.SizeChanged += delegate
            {
                int radius = Math.Max(4, (int)Math.Round(8 * UiScale.For(close)));
                close.Region = new Region(CardPanel.RoundRect(
                    new Rectangle(0, 0, close.Width, close.Height), radius));
            };
            close.MouseEnter += delegate
            {
                if (!ContainsFocus)
                {
                    Activate();
                    close.Focus();
                }
            };
            Controls.Add(close);
            CancelButton = close;
            KeyPreview = true;

            copyStatus = new Label();
            copyStatus.AutoSize = false;
            copyStatus.Location = new Point(20, 338);
            copyStatus.Size = new Size(440, 16);
            copyStatus.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            copyStatus.ForeColor = Color.FromArgb(78, 211, 154);
            copyStatus.BackColor = Color.Transparent;
            copyStatus.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(copyStatus);

            Shown += delegate
            {
                RefreshPresetStates();
                Activate();
                BringToFront();
                BeginInvoke(new Action(delegate
                {
                    Activate();
                    BringToFront();
                }));
            };

            SyncButtonBackgrounds(this);
        }

        private void AddPresetCard(AgentPresetKind kind, string titleText, int x, int width)
        {
            var card = new CardPanel();
            card.Location = new Point(x, 202);
            card.Size = new Size(width, 88);
            card.BackColor = Color.FromArgb(18, 24, 32);
            card.BorderColor = Color.FromArgb(40, 51, 63);
            card.Radius = 12;
            Controls.Add(card);

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(12, 9);
            title.Size = new Size(width - 24, 16);
            title.Font = new Font("Microsoft YaHei UI", 8.1F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = Color.FromArgb(232, 237, 243);
            title.BackColor = Color.Transparent;
            title.Text = titleText;
            title.AutoEllipsis = true;
            card.Controls.Add(title);

            var state = new Label();
            state.AutoSize = false;
            state.Location = new Point(12, 27);
            state.Size = new Size(width - 24, 14);
            state.Font = new Font("Microsoft YaHei UI", 6.9F, FontStyle.Regular, GraphicsUnit.Point);
            state.ForeColor = Color.FromArgb(126, 139, 153);
            state.BackColor = Color.Transparent;
            state.Text = "检测中";
            state.AutoEllipsis = true;
            card.Controls.Add(state);
            presetStates[kind] = state;

            var configure = new FlatButton();
            configure.Text = "一键配置";
            configure.Location = new Point(10, 55);
            configure.Size = new Size((width - 28) / 2, 25);
            configure.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            configure.NormalBack = Color.FromArgb(43, 35, 22);
            configure.HoverBack = Color.FromArgb(57, 45, 27);
            configure.PressedBack = Color.FromArgb(33, 27, 17);
            configure.BorderColor = Color.FromArgb(86, 66, 36);
            configure.ForeColor = Color.FromArgb(240, 166, 58);
            configure.BackColor = Color.Transparent;
            configure.Cursor = Cursors.Hand;
            configure.Click += delegate
            {
                RunPreset(kind, state);
            };
            card.Controls.Add(configure);

            var undo = new FlatButton();
            undo.Text = "取消接入";
            undo.Location = new Point(configure.Right + 8, 55);
            undo.Size = new Size((width - 28) / 2, 25);
            undo.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            undo.NormalBack = Color.FromArgb(30, 39, 50);
            undo.HoverBack = Color.FromArgb(44, 56, 69);
            undo.PressedBack = Color.FromArgb(23, 30, 38);
            undo.BorderColor = Color.FromArgb(44, 55, 68);
            undo.ForeColor = Color.FromArgb(190, 201, 212);
            undo.BackColor = Color.Transparent;
            undo.Cursor = Cursors.Hand;
            undo.Click += delegate
            {
                UndoPreset(kind, state);
            };
            card.Controls.Add(undo);
        }

        private void RefreshPresetStates()
        {
            foreach (var pair in presetStates)
            {
                var info = AgentPresets.Inspect(pair.Key);
                pair.Value.Text = info.State;
                pair.Value.ForeColor = info.Ready
                    ? Color.FromArgb(78, 211, 154)
                    : Color.FromArgb(240, 166, 58);
            }
        }

        private void RunPreset(AgentPresetKind kind, Label state)
        {
            string name = AgentPresets.DisplayName(kind);
            var info = AgentPresets.Inspect(kind);
            if (!info.Installed)
            {
                copyStatus.ForeColor = Color.FromArgb(240, 166, 58);
                copyStatus.Text = "未检测到 " + name + "，请先安装软件后再试。";
                return;
            }

            copyStatus.ForeColor = Color.FromArgb(136, 148, 162);
            copyStatus.Text = "正在配置 " + name + "…";
            Application.DoEvents();

            var outcome = AgentPresets.Configure(kind,
                "http://127.0.0.1:8081/v1", apiKey,
                GetPresetModelName());

            if (outcome.Applied && !AgentPresets.IsBasaltServiceReachable())
            {
                copyStatus.ForeColor = Color.FromArgb(240, 166, 58);
                copyStatus.Text = name + " 配置已写入；Basalt 服务未启动，请先启动服务再测试连接。";
            }
            else
            {
                copyStatus.ForeColor = outcome.Applied
                    ? Color.FromArgb(78, 211, 154)
                    : Color.FromArgb(240, 166, 58);
                copyStatus.Text = outcome.Message;
            }

            if (outcome.Applied)
            {
                state.Text = "已配置";
                state.ForeColor = Color.FromArgb(78, 211, 154);
            }
        }

        private void UndoPreset(AgentPresetKind kind, Label state)
        {
            string name = AgentPresets.DisplayName(kind);
            var info = AgentPresets.Inspect(kind);
            if (!info.HasBasalt)
            {
                copyStatus.ForeColor = Color.FromArgb(240, 166, 58);
                copyStatus.Text = "当前没有可取消的 " + name + " Basalt 配置。";
                return;
            }

            copyStatus.ForeColor = Color.FromArgb(136, 148, 162);
            copyStatus.Text = "正在取消 " + name + " 接入…";
            Application.DoEvents();

            var outcome = AgentPresets.Undo(kind);
            copyStatus.ForeColor = outcome.Applied
                ? Color.FromArgb(78, 211, 154)
                : Color.FromArgb(240, 166, 58);
            copyStatus.Text = outcome.Message;
            RefreshPresetStates();
            if (outcome.Applied)
            {
                state.Text = "未配置";
                state.ForeColor = Color.FromArgb(240, 166, 58);
            }
        }

        private string GetPresetModelName()
        {
            return currentModel;
        }

        private void AddField(Control card, string label, string value, int y, bool canCopy)
        {
            var key = new Label();
            key.AutoSize = false;
            key.Location = new Point(14, y);
            key.Size = new Size(70, 26);
            key.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Bold, GraphicsUnit.Point);
            key.ForeColor = Color.FromArgb(136, 148, 162);
            key.BackColor = Color.Transparent;
            key.Text = label;
            key.TextAlign = ContentAlignment.MiddleLeft;
            card.Controls.Add(key);

            var val = new Label();
            val.AutoSize = false;
            val.Location = new Point(84, y);
            val.Size = new Size(canCopy ? 270 : 330, 26);
            val.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular, GraphicsUnit.Point);
            val.ForeColor = Color.FromArgb(232, 237, 243);
            val.BackColor = Color.Transparent;
            val.Text = value;
            val.TextAlign = ContentAlignment.MiddleLeft;
            val.AutoEllipsis = true;
            card.Controls.Add(val);

            if (!canCopy)
            {
                return;
            }

            var copy = new FlatButton();
            copy.Text = "复制";
            copy.Location = new Point(370, y - 1);
            copy.Size = new Size(54, 26);
            copy.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            copy.NormalBack = Color.FromArgb(29, 37, 46);
            copy.HoverBack = Color.FromArgb(42, 53, 65);
            copy.PressedBack = Color.FromArgb(23, 30, 38);
            copy.BorderColor = Color.FromArgb(44, 55, 68);
            copy.ForeColor = Color.FromArgb(170, 181, 193);
            copy.BackColor = Color.Transparent;
            copy.Cursor = Cursors.Hand;
            copy.Click += delegate
            {
                try
                {
                    Clipboard.SetText(value ?? "");
                    copyStatus.Text = "已复制：" + label;
                }
                catch
                {
                    copyStatus.Text = "复制失败";
                }
            };
            card.Controls.Add(copy);

            if (y < 160)
            {
                var line = new Panel();
                line.Location = new Point(14, y + 26);
                line.Size = new Size(412, 1);
                line.BackColor = Color.FromArgb(33, 42, 53);
                card.Controls.Add(line);
            }
        }

        private static void SyncButtonBackgrounds(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                var button = child as FlatButton;
                if (button != null && button.Parent != null)
                {
                    button.BackColor = button.Parent.BackColor;
                }
                SyncButtonBackgrounds(child);
            }
        }

    }

    internal enum FlatIcon
    {
        None,
        Play,
        Stop,
        Sliders,
        Globe,
        Document,
        Folder,
        Check,
        Copy,
        Close
    }

    internal sealed class StatusDot : Control
    {
        private Color dotColor = Color.FromArgb(142, 154, 168);
        private Color shownColor = Color.FromArgb(142, 154, 168);

        public Color DotColor
        {
            get { return dotColor; }
            set
            {
                if (dotColor == value)
                {
                    return;
                }
                dotColor = value;
                Color from = shownColor;
                Color to = value;
                UiMotion.Animate(this, "status-dot", 0f, 1f, 320, delegate(float progress)
                {
                    shownColor = UiMotion.Blend(from, to, progress);
                    Invalidate();
                });
            }
        }

        public StatusDot()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = Width / 2f;
            float cy = Height / 2f;
            float unit = Math.Min(Width, Height);

            using (var halo = new SolidBrush(Color.FromArgb(Enabled ? 34 : 14, shownColor)))
            {
                e.Graphics.FillEllipse(halo, cx - unit * 0.48f, cy - unit * 0.48f, unit * 0.96f, unit * 0.96f);
            }
            using (var ring = new SolidBrush(Color.FromArgb(Enabled ? 78 : 24, shownColor)))
            {
                e.Graphics.FillEllipse(ring, cx - unit * 0.30f, cy - unit * 0.30f, unit * 0.60f, unit * 0.60f);
            }
            using (var core = new SolidBrush(Enabled ? shownColor : Color.FromArgb(84, 95, 108)))
            {
                e.Graphics.FillEllipse(core, cx - unit * 0.16f, cy - unit * 0.16f, unit * 0.32f, unit * 0.32f);
            }
        }
    }

    internal sealed class StartupProgressBar : Control
    {
        private int value;
        private float displayValue;

        public StartupProgressBar()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
        }

        public int Value
        {
            get { return value; }
            set
            {
                int next = Math.Max(0, Math.Min(100, value));
                if (next == this.value)
                {
                    return;
                }
                this.value = next;
                UiMotion.Animate(this, "startup-progress", displayValue, next, 220,
                    delegate(float progress)
                    {
                        displayValue = progress;
                        Invalidate();
                    });
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int width = Math.Max(0, Width);
            int height = Math.Max(1, Height);
            using (var track = new SolidBrush(Color.FromArgb(38, 49, 61)))
            {
                e.Graphics.FillRectangle(track, 0, 0, width, height);
            }
            int filled = (int)Math.Round(width * (displayValue / 100.0));
            if (filled <= 0)
            {
                return;
            }
            using (var fill = new LinearGradientBrush(
                new Rectangle(0, 0, Math.Max(1, filled), height),
                Color.FromArgb(240, 166, 58),
                Color.FromArgb(247, 183, 89),
                LinearGradientMode.Horizontal))
            {
                e.Graphics.FillRectangle(fill, 0, 0, filled, height);
            }
        }
    }

    internal sealed class PhaseReadout : Control
    {
        private readonly Font labelFont = new Font("Microsoft YaHei UI", 18.5F,
            FontStyle.Bold, GraphicsUnit.Point);
        private readonly Font valueFont = new Font("Microsoft YaHei UI", 23.5F,
            FontStyle.Bold, GraphicsUnit.Point);
        private string decodeValue = "—";
        private string prefillValue = "—";
        private Color decodeLabelColor = Color.FromArgb(142, 154, 168);
        private Color prefillLabelColor = Color.FromArgb(142, 154, 168);
        private Color decodeValueColor = Color.FromArgb(235, 240, 246);
        private Color prefillValueColor = Color.FromArgb(235, 240, 246);

        public PhaseReadout()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
        }

        public void SetReadout(string decode, string prefill, Color labelColor,
            Color decodeColor, Color prefillColor)
        {
            decodeValue = string.IsNullOrEmpty(decode) ? "—" : decode;
            prefillValue = string.IsNullOrEmpty(prefill) ? "—" : prefill;
            decodeLabelColor = labelColor;
            prefillLabelColor = labelColor;
            decodeValueColor = decodeColor;
            prefillValueColor = prefillColor;
            Invalidate();
        }

        public void ClearValues()
        {
            decodeValue = "—";
            prefillValue = "—";
            decodeValueColor = Color.FromArgb(125, 138, 153);
            prefillValueColor = Color.FromArgb(125, 138, 153);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            int dividerX = (int)Math.Round(Width * 280f / 590f);
            using (var divider = new Pen(Color.FromArgb(35, 45, 56), Math.Max(1f, S(1))))
            {
                e.Graphics.DrawLine(divider, dividerX, S(1), dividerX, Height - S(1));
            }

            DrawGroup(e.Graphics, 0, UiLanguage.T("解码", "DECODE"), decodeValue,
                decodeLabelColor, decodeValueColor);
            DrawGroup(e.Graphics, dividerX + S(16), UiLanguage.T("预填充", "PREFILL"), prefillValue,
                prefillLabelColor, prefillValueColor);
        }

        private void DrawGroup(Graphics graphics, int x, string label, string value,
            Color labelColor, Color valueColor)
        {
            const TextFormatFlags measureFlags = TextFormatFlags.NoPadding |
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            const TextFormatFlags drawFlags = TextFormatFlags.VerticalCenter |
                TextFormatFlags.Left | TextFormatFlags.NoPrefix |
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;

            Size labelSize = TextRenderer.MeasureText(graphics, label, UiScale.FontFor(this, labelFont),
                new Size(int.MaxValue, Height), measureFlags);
            int labelWidth = Math.Max(1, labelSize.Width + S(2));
            TextRenderer.DrawText(graphics, label, UiScale.FontFor(this, labelFont),
                new Rectangle(x, 0, labelWidth, Height), labelColor, drawFlags);

            int valueX = x + labelWidth + S(10);
            if (valueX >= Width)
            {
                return;
            }
            TextRenderer.DrawText(graphics, value, UiScale.FontFor(this, valueFont),
                new Rectangle(valueX, 0, Width - valueX, Height), valueColor, drawFlags);
        }

        private int S(float value)
        {
            return (int)Math.Round(value * UiScale.For(this));
        }
    }

    internal sealed class MiniToggle : Control
    {
        private bool isChecked;
        private float toggleT;
        private float hoverT;

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return isChecked; }
            set
            {
                if (isChecked == value)
                {
                    return;
                }
                isChecked = value;
                UiMotion.Animate(this, "toggle", toggleT, value ? 1f : 0f, 170,
                    delegate(float progress)
                    {
                        toggleT = progress;
                        Invalidate();
                    });
                if (CheckedChanged != null)
                {
                    CheckedChanged(this, EventArgs.Empty);
                }
            }
        }

        public MiniToggle(string text)
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.Selectable |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Text = text;
            Size = new Size(226, 24);
            TabStop = true;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                Checked = !Checked;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                Checked = !Checked;
                e.Handled = true;
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            UiMotion.Animate(this, "toggle-hover", hoverT, 1f, 130, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            UiMotion.Animate(this, "toggle-hover", hoverT, 0f, 180, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            int trackW = S(23);
            int trackH = S(13);
            int x = S(1);
            int y = (Height - trackH) / 2;
            Rectangle track = new Rectangle(x, y, trackW, trackH);
            Color trackColor = UiMotion.Blend(Color.FromArgb(24, 32, 41),
                Color.FromArgb(240, 166, 58), toggleT);
            Color idleBorder = UiMotion.Blend(Color.FromArgb(52, 65, 80),
                Color.FromArgb(76, 92, 110), hoverT);
            Color borderColor = UiMotion.Blend(idleBorder,
                Color.FromArgb(246, 181, 84), toggleT);
            using (GraphicsPath path = CardPanel.RoundRect(track, trackH / 2))
            using (var fill = new SolidBrush(trackColor))
            using (var border = new Pen(borderColor, Math.Max(1f, S(1))))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(border, path);
            }

            int thumb = trackH - S(4);
            int thumbLeft = track.Left + S(2);
            int thumbRight = track.Right - thumb - S(2);
            int thumbX = (int)Math.Round(thumbLeft + (thumbRight - thumbLeft) * toggleT);
            Color idleKnob = UiMotion.Blend(Color.FromArgb(151, 165, 180),
                Color.FromArgb(191, 203, 216), hoverT);
            Color knobColor = UiMotion.Blend(idleKnob, Color.FromArgb(27, 20, 9), toggleT);
            using (var knob = new SolidBrush(knobColor))
            {
                e.Graphics.FillEllipse(knob, thumbX, y + S(2), thumb, thumb);
            }

            Color idleText = UiMotion.Blend(Color.FromArgb(126, 139, 154),
                Color.FromArgb(151, 164, 179), hoverT);
            Color textColor = UiMotion.Blend(idleText, Color.FromArgb(216, 190, 151), toggleT);
            using (var font = UiScale.CreateFont("Microsoft YaHei UI", 7.5F, FontStyle.Regular, UiScale.For(this)))
            {
                TextRenderer.DrawText(e.Graphics, Text, font,
                    new Rectangle(track.Right + S(9), 0, Width - track.Right - S(9), Height),
                    textColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        private int S(float value)
        {
            return (int)Math.Round(value * UiScale.For(this));
        }
    }

    internal sealed class MetricTile : Control
    {
        private readonly string caption;
        private readonly Font captionFont;
        private readonly Font valueFont;
        private readonly List<double> history = new List<double>();
        private string value = "—";
        private double ratio;
        private float shownRatio;
        private const int MaxHistory = 40;

        public bool ShowRatio = true;
        public bool ShowSparkline;
        public double SparkMax = 100;

        public void PushHistory(double sample)
        {
            if (double.IsNaN(sample) || double.IsInfinity(sample))
            {
                return;
            }
            history.Add(Math.Max(0, sample));
            if (history.Count > MaxHistory)
            {
                history.RemoveAt(0);
            }
            Invalidate();
        }

        public void ClearHistory()
        {
            if (history.Count == 0)
            {
                return;
            }
            history.Clear();
            Invalidate();
        }

        public string Value
        {
            get { return value; }
            set
            {
                string next = value ?? "—";
                if (this.value != next)
                {
                    this.value = next;
                    Invalidate();
                }
            }
        }

        public double Ratio
        {
            get { return ratio; }
            set
            {
                double next = value;
                if (next < 0) next = 0;
                if (next > 1) next = 1;
                if (Math.Abs(ratio - next) > 0.0005)
                {
                    ratio = next;
                    UiMotion.Animate(this, "metric-ratio", shownRatio, (float)next, 260,
                        delegate(float progress)
                        {
                            shownRatio = progress;
                            Invalidate();
                        });
                }
            }
        }

        public MetricTile(string label, string caption)
        {
            this.caption = caption;
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Size = new Size(196, 52);
            captionFont = new Font("Microsoft YaHei UI", 7.1F, FontStyle.Regular, GraphicsUnit.Point);
            valueFont = new Font("Microsoft YaHei UI", 9.8F, FontStyle.Bold, GraphicsUnit.Point);
            Text = label;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = S(10);
            using (GraphicsPath path = CardPanel.RoundRect(rect, radius))
            using (var fill = new LinearGradientBrush(rect,
                       Color.FromArgb(27, 35, 45), Color.FromArgb(20, 27, 35), 90f))
            using (var border = new Pen(Color.FromArgb(39, 51, 64), Math.Max(1f, UiScale.For(this) * 0.7f)))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(border, path);
            }

            using (var accent = new SolidBrush(Color.FromArgb(31, 240, 166, 58)))
            {
                e.Graphics.FillRectangle(accent, 0, S(10), Math.Max(1, S(2)), Height - S(20));
            }

            int pad = S(11);
            TextRenderer.DrawText(e.Graphics, Text, UiScale.FontFor(this, captionFont),
                new Rectangle(pad, S(6), Width - pad * 2, S(14)),
                Color.FromArgb(132, 145, 159),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, value, UiScale.FontFor(this, valueFont),
                new Rectangle(pad, S(21), Width - pad * 2, S(22)),
                Color.FromArgb(235, 240, 246),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            if (ShowSparkline)
            {
                DrawSparkline(e.Graphics, pad);
            }
            else if (ShowRatio)
            {
                int barX = pad;
                int barY = Height - S(7);
                int barW = Width - pad * 2;
                int barH = Math.Max(1, S(2));
                using (var track = new SolidBrush(Color.FromArgb(31, 40, 50)))
                {
                    e.Graphics.FillRectangle(track, barX, barY, barW, barH);
                }
                if (shownRatio > 0.005)
                {
                    using (var fill = new SolidBrush(Color.FromArgb(210, 240, 166, 58)))
                    {
                        e.Graphics.FillRectangle(fill, barX, barY,
                            Math.Max(1, (int)Math.Round(barW * shownRatio)), barH);
                    }
                }
            }
        }

        private void DrawSparkline(Graphics g, int pad)
        {
            int left = pad;
            int right = Math.Max(left + 1, Width - pad);
            int bottom = Height - S(8);
            int top = bottom - S(17);
            if (right <= left || bottom <= top)
            {
                return;
            }

            using (var grid = new Pen(Color.FromArgb(26, 255, 255, 255), 1f))
            {
                g.DrawLine(grid, left, top + (bottom - top) / 2f, right, top + (bottom - top) / 2f);
            }
            if (history.Count < 2)
            {
                return;
            }

            float step = history.Count > 1
                ? (right - left) / (float)(history.Count - 1)
                : 0;
            var points = new PointF[history.Count];
            double max = SparkMax > 0 ? SparkMax : 100;
            for (int i = 0; i < history.Count; i++)
            {
                double normalized = Math.Max(0, Math.Min(1, history[i] / max));
                points[i] = new PointF(
                    left + i * step,
                    bottom - (float)(normalized * (bottom - top)));
            }

            using (var line = new GraphicsPath())
            {
                line.AddLines(points);
                using (var area = (GraphicsPath)line.Clone())
                {
                    area.AddLine(right, bottom, left, bottom);
                    area.CloseFigure();
                    using (var fill = new LinearGradientBrush(
                        new Rectangle(left, top, right - left, bottom - top),
                        Color.FromArgb(74, 240, 166, 58),
                        Color.FromArgb(2, 240, 166, 58),
                        90f))
                    {
                        g.FillPath(fill, area);
                    }
                }
                using (var pen = new Pen(Color.FromArgb(226, 246, 183, 89),
                           Math.Max(1f, UiScale.For(this) * 0.85f)))
                {
                    g.DrawPath(pen, line);
                }
                float dotRadius = Math.Max(1.5f, UiScale.For(this) * 1.2f);
                using (var dot = new SolidBrush(Color.FromArgb(246, 183, 89)))
                {
                    PointF last = points[points.Length - 1];
                    g.FillEllipse(dot, last.X - dotRadius, last.Y - dotRadius,
                        dotRadius * 2, dotRadius * 2);
                }
            }
        }

        private int S(int value)
        {
            return (int)Math.Round(value * UiScale.For(this));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                captionFont.Dispose();
                valueFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class ContextChip : Control
    {
        private bool pressed;
        private float hoverT;
        private float pressT;
        private readonly Font captionFont;
        private readonly Font valueFont;

        public ContextChip()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            captionFont = new Font("Microsoft YaHei UI", 7.1F, FontStyle.Regular, GraphicsUnit.Point);
            valueFont = new Font("Microsoft YaHei UI", 11.2F, FontStyle.Bold, GraphicsUnit.Point);
            Cursor = Cursors.Hand;
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            UiMotion.Animate(this, "context-hover", hoverT, 1f, 150, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pressed = false;
            UiMotion.Animate(this, "context-hover", hoverT, 0f, 190, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            UiMotion.Animate(this, "context-press", pressT, 0f, 110, delegate(float value)
            {
                pressT = value;
                Invalidate();
            });
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                pressed = true;
                UiMotion.Animate(this, "context-press", pressT, 1f, 80, delegate(float value)
                {
                    pressT = value;
                    Invalidate();
                });
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                pressed = false;
                UiMotion.Animate(this, "context-press", pressT, 0f, 130, delegate(float value)
                {
                    pressT = value;
                    Invalidate();
                });
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture && (pressed || pressT > 0.01f))
            {
                pressed = false;
                UiMotion.Animate(this, "context-press", pressT, 0f, 130, delegate(float value)
                {
                    pressT = value;
                    Invalidate();
                });
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            if (!Enabled)
            {
                hoverT = 0f;
                pressT = 0f;
                pressed = false;
            }
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = S(12);
            Color borderColor;
            if (!Enabled)
            {
                borderColor = Color.FromArgb(48, 57, 68);
            }
            else
            {
                borderColor = UiMotion.Blend(Color.FromArgb(82, 63, 38),
                    Color.FromArgb(126, 91, 45), hoverT);
                if (pressT > 0f)
                {
                    borderColor = UiMotion.Blend(borderColor,
                        Color.FromArgb(121, 86, 42), pressT);
                }
            }
            Color fillTop = UiMotion.Blend(Color.FromArgb(27, 35, 45),
                Color.FromArgb(32, 41, 52), hoverT);
            Color fillBottom = UiMotion.Blend(Color.FromArgb(15, 21, 28),
                Color.FromArgb(13, 19, 26), hoverT);
            if (pressT > 0f)
            {
                fillTop = UiMotion.Blend(fillTop, Color.FromArgb(19, 26, 34), pressT);
                fillBottom = UiMotion.Blend(fillBottom, Color.FromArgb(12, 17, 23), pressT);
            }
            using (GraphicsPath path = CardPanel.RoundRect(rect, radius))
            using (var fill = new LinearGradientBrush(rect, fillTop, fillBottom, 90f))
            using (var border = new Pen(borderColor, Math.Max(1f, S(1))))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(border, path);
            }

            using (var edge = new SolidBrush(Color.FromArgb(
                       Enabled ? (int)Math.Round(190 + 34 * hoverT) : 60,
                       240, 166, 58)))
            {
                e.Graphics.FillRectangle(edge, 0, S(12), Math.Max(1, S(2)), Height - S(24));
            }

            int pad = S(15);
            TextRenderer.DrawText(e.Graphics, UiLanguage.T("上下文", "CONTEXT"), UiScale.FontFor(this, captionFont),
                new Rectangle(pad, S(6), Width - pad * 2, S(14)),
                Color.FromArgb(139, 151, 164),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, Text, UiScale.FontFor(this, valueFont),
                new Rectangle(pad, S(21), Width - S(48), S(20)),
                Enabled ? Color.FromArgb(242, 176, 78) : Color.FromArgb(105, 113, 124),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            int cx = Width - S(22);
            int cy = Height / 2 + S(3);
            Color arrowColor = !Enabled
                ? Color.FromArgb(88, 98, 111)
                : UiMotion.Blend(Color.FromArgb(174, 137, 84),
                    Color.FromArgb(246, 184, 92), hoverT);
            using (var arrow = new Pen(arrowColor, Math.Max(1f, S(1.4f))))
            {
                e.Graphics.DrawLine(arrow, cx - S(4), cy - S(3), cx, cy + S(1));
                e.Graphics.DrawLine(arrow, cx, cy + S(1), cx + S(4), cy - S(3));
            }
        }

        private int S(float value)
        {
            return (int)Math.Round(value * UiScale.For(this));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                captionFont.Dispose();
                valueFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class BasaltReleaseInfo
    {
        public string Tag;
        public string Url;
        public string Name;
        public DateTime? PublishedAt;
    }

    internal sealed class BasaltReleaseAsset
    {
        public string FileName;
        public string Url;
        public string Sha256;
    }

    internal static class BasaltUpdateChecker
    {
        public const string RepositoryUrl = "https://github.com/jesdga95/basalt";
        private const string RepositoryApi = "https://api.github.com/repos/jesdga95/basalt";
        private const string LatestReleaseApi = RepositoryApi + "/releases/latest";
        private static bool tlsReady;

        public static string ReadLocalVersion(string root)
        {
            string exe = Path.Combine(root, "bin", "basalt.exe");
            return File.Exists(exe) ? ReadVersionFromExe(exe, root, RuntimeEnvironment.Python(root)) : null;
        }

        public static string ReadVersionFromExe(string exe, string workingDirectory, string python)
        {
            try
            {
                if (!File.Exists(exe))
                {
                    return null;
                }

                var psi = new ProcessStartInfo(exe, "--version");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.WorkingDirectory = workingDirectory;
                RuntimeEnvironment.SetLibraryPath(psi, python);

                using (Process process = Process.Start(psi))
                {
                    if (process == null)
                    {
                        return null;
                    }
                    var output = process.StandardOutput.ReadToEndAsync();
                    var error = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(15000))
                    {
                        try
                        {
                            process.Kill();
                        }
                        catch
                        {
                        }
                        return null;
                    }

                    Match match = Regex.Match(output.Result + "\n" + error.Result, @"v?\d+\.\d+(?:\.\d+)?");
                    return match.Success ? NormalizeTag(match.Value) : null;
                }
            }
            catch
            {
                return null;
            }
        }

        public static BasaltReleaseInfo FetchLatestRelease()
        {
            ConfigureTls();
            Exception firstError = null;
            try
            {
                // 优先走公开的 Release Atom，避免 api.github.com 的匿名限流。
                return FetchFromReleasesAtom();
            }
            catch (Exception ex)
            {
                firstError = ex;
            }

            try
            {
                return FetchFromApi();
            }
            catch (Exception ex)
            {
                firstError = firstError ?? ex;
            }

            try
            {
                return FetchFromRedirect();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("无法读取 GitHub 版本信息", firstError ?? ex);
            }
        }

        public static int CompareVersions(string left, string right)
        {
            Version a;
            Version b;
            if (TryParseVersion(left, out a) && TryParseVersion(right, out b))
            {
                return a.CompareTo(b);
            }
            return string.Compare(left ?? "", right ?? "", StringComparison.OrdinalIgnoreCase);
        }

        public static BasaltReleaseAsset FetchWindowsAsset(string tag)
        {
            ConfigureTls();
            string normalizedTag = NormalizeTag(tag);
            string page = FetchText(RepositoryUrl + "/releases/expanded_assets/" +
                Uri.EscapeDataString(normalizedTag));
            string fileName = "basalt-" + normalizedTag + "-windows-x64.zip";
            int nameIndex = page.IndexOf(fileName, StringComparison.OrdinalIgnoreCase);
            if (nameIndex < 0)
            {
                throw new InvalidOperationException("官方 Release 中没有 Windows x64 更新包");
            }

            int end = page.IndexOf("</li>", nameIndex, StringComparison.OrdinalIgnoreCase);
            if (end < 0) throw new InvalidDataException("无法识别官方附件信息。");
            string tail = page.Substring(nameIndex, end - nameIndex);
            Match hash = Regex.Match(tail, "sha256\\s*:\\s*([0-9a-fA-F]{64})");
            if (!hash.Success)
            {
                throw new InvalidOperationException("官方 Release 没有提供更新包校验值");
            }

            return new BasaltReleaseAsset
            {
                FileName = fileName,
                Url = RepositoryUrl + "/releases/download/" +
                    Uri.EscapeDataString(normalizedTag) + "/" +
                    Uri.EscapeDataString(fileName),
                Sha256 = hash.Groups[1].Value.ToLowerInvariant()
            };
        }

        public static DateTime? FetchRepositoryPushedAt()
        {
            ConfigureTls();
            Exception firstError = null;
            try
            {
                // 公开 commits Atom 不占 GitHub API 匿名额度。
                return FetchRepositoryPushedAtFromAtom();
            }
            catch (Exception ex)
            {
                firstError = ex;
            }

            try
            {
                return FetchRepositoryPushedAtFromApi();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("无法读取 GitHub main 最近提交时间", firstError ?? ex);
            }
        }

        private static DateTime? FetchRepositoryPushedAtFromApi()
        {
            var request = (HttpWebRequest)WebRequest.Create(RepositoryApi);
            request.UserAgent = "Basalt-Control-Panel/3.0";
            request.Accept = "application/vnd.github+json";
            request.Timeout = 20000;
            request.ReadWriteTimeout = 30000;

            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string json = reader.ReadToEnd();
                var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                if (data == null || !data.ContainsKey("pushed_at"))
                {
                    throw new InvalidOperationException("GitHub 未返回仓库更新时间");
                }
                DateTimeOffset pushed;
                if (!DateTimeOffset.TryParse(Convert.ToString(data["pushed_at"]), out pushed))
                {
                    throw new InvalidOperationException("GitHub 仓库更新时间格式异常");
                }
                return pushed.UtcDateTime;
            }
        }

        private static BasaltReleaseInfo FetchFromReleasesAtom()
        {
            string xml = FetchText("https://github.com/jesdga95/basalt/releases.atom");
            string entry = FirstAtomEntry(xml);
            Match link = Regex.Match(entry, "<link[^>]*href=\"([^\"]+)\"", RegexOptions.IgnoreCase);
            if (!link.Success)
            {
                throw new InvalidOperationException("GitHub Release Atom 未返回链接");
            }

            string url = link.Groups[1].Value.Replace("&amp;", "&");
            Match tagMatch = Regex.Match(url, @"/releases/tag/([^/?#]+)");
            if (!tagMatch.Success)
            {
                throw new InvalidOperationException("GitHub Release Atom 未返回标签");
            }

            string tag = NormalizeTag(Uri.UnescapeDataString(tagMatch.Groups[1].Value));
            DateTime? publishedAt = ParseAtomUpdated(entry);
            return new BasaltReleaseInfo
            {
                Tag = tag,
                Url = url,
                Name = tag,
                PublishedAt = publishedAt
            };
        }

        private static DateTime? FetchRepositoryPushedAtFromAtom()
        {
            string xml = FetchText("https://github.com/jesdga95/basalt/commits/main.atom");
            string entry = FirstAtomEntry(xml);
            DateTime? updated = ParseAtomUpdated(entry);
            if (!updated.HasValue)
            {
                throw new InvalidOperationException("GitHub commits Atom 未返回提交时间");
            }
            return updated.Value;
        }

        private static string FirstAtomEntry(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml))
            {
                throw new InvalidOperationException("GitHub 返回为空");
            }

            int start = xml.IndexOf("<entry>", StringComparison.OrdinalIgnoreCase);
            int end = start < 0
                ? -1
                : xml.IndexOf("</entry>", start, StringComparison.OrdinalIgnoreCase);
            if (start < 0 || end <= start)
            {
                throw new InvalidOperationException("GitHub Atom 中没有发布记录");
            }
            return xml.Substring(start, end - start + "</entry>".Length);
        }

        private static DateTime? ParseAtomUpdated(string entry)
        {
            Match updated = Regex.Match(entry, "<updated>([^<]+)</updated>", RegexOptions.IgnoreCase);
            DateTimeOffset value;
            if (!updated.Success ||
                !DateTimeOffset.TryParse(updated.Groups[1].Value, out value))
            {
                return null;
            }
            return value.UtcDateTime;
        }

        private static string FetchText(string url)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Basalt-Control-Panel/3.0";
            request.Accept = "application/atom+xml,text/html,*/*";
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            request.Timeout = 20000;
            request.ReadWriteTimeout = 30000;

            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        private static BasaltReleaseInfo FetchFromApi()
        {
            var request = (HttpWebRequest)WebRequest.Create(LatestReleaseApi);
            request.UserAgent = "Basalt-Control-Panel/3.0";
            request.Accept = "application/vnd.github+json";
            request.Timeout = 20000;
            request.ReadWriteTimeout = 30000;

            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string json = reader.ReadToEnd();
                var serializer = new JavaScriptSerializer();
                var data = serializer.Deserialize<Dictionary<string, object>>(json);
                if (data == null)
                {
                    throw new InvalidOperationException("GitHub 返回为空");
                }

                string tag = Convert.ToString(data.ContainsKey("tag_name") ? data["tag_name"] : null);
                string url = Convert.ToString(data.ContainsKey("html_url") ? data["html_url"] : null);
                string name = Convert.ToString(data.ContainsKey("name") ? data["name"] : null);
                string published = Convert.ToString(data.ContainsKey("published_at") ? data["published_at"] : null);
                DateTimeOffset publishedAt;
                DateTime? publishedValue = DateTimeOffset.TryParse(published, out publishedAt)
                    ? publishedAt.UtcDateTime
                    : (DateTime?)null;
                if (string.IsNullOrWhiteSpace(tag))
                {
                    throw new InvalidOperationException("GitHub 未返回版本号");
                }
                tag = NormalizeTag(tag);
                if (string.IsNullOrWhiteSpace(url))
                {
                    url = RepositoryUrl + "/releases/tag/" + Uri.EscapeDataString(tag);
                }
                return new BasaltReleaseInfo
                {
                    Tag = tag,
                    Url = url,
                    Name = name,
                    PublishedAt = publishedValue
                };
            }
        }

        private static BasaltReleaseInfo FetchFromRedirect()
        {
            var request = (HttpWebRequest)WebRequest.Create(RepositoryUrl + "/releases/latest");
            request.UserAgent = "Basalt-Control-Panel/3.0";
            request.AllowAutoRedirect = true;
            request.Timeout = 20000;
            request.ReadWriteTimeout = 30000;

            using (var response = (HttpWebResponse)request.GetResponse())
            {
                string finalUrl = response.ResponseUri == null ? "" : response.ResponseUri.AbsoluteUri;
                Match match = Regex.Match(finalUrl, @"/releases/tag/([^/?#]+)");
                if (!match.Success)
                {
                    throw new InvalidOperationException("GitHub 未返回发布标签");
                }
                string tag = NormalizeTag(Uri.UnescapeDataString(match.Groups[1].Value));
                return new BasaltReleaseInfo
                {
                    Tag = tag,
                    Url = RepositoryUrl + "/releases/tag/" + Uri.EscapeDataString(tag),
                    Name = tag
                };
            }
        }

        private static void ConfigureTls()
        {
            if (tlsReady)
            {
                return;
            }
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            }
            catch
            {
            }
            tlsReady = true;
        }

        private static string NormalizeTag(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag))
            {
                return tag;
            }
            tag = tag.Trim();
            if (tag.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                return tag;
            }
            return "v" + tag;
        }

        private static bool TryParseVersion(string text, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            Match match = Regex.Match(text, @"\d+(?:\.\d+){0,3}");
            if (!match.Success)
            {
                return false;
            }

            string numeric = match.Value;
            int dots = 0;
            foreach (char c in numeric)
            {
                if (c == '.')
                {
                    dots++;
                }
            }
            while (dots < 2)
            {
                numeric += ".0";
                dots++;
            }
            return Version.TryParse(numeric, out version);
        }
    }

    internal sealed class BasaltPreparedUpdate
    {
        public string Tag;
        public string StagingDirectory;
        public string PackageDirectory;
        public string ZipPath;
        public string Sha256;

        public void Cleanup()
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(StagingDirectory) &&
                    Directory.Exists(StagingDirectory))
                {
                    Directory.Delete(StagingDirectory, true);
                }
            }
            catch
            {
            }
        }
    }

    internal static class BasaltUpdater
    {
        private static readonly string[] PackageDirectories =
        {
            "bin", "serve", "data", "docs", "tools"
        };

        private static readonly string[] PackageFiles =
        {
            "README.md", "requirements.txt", "LICENSE", "THIRD_PARTY_LICENSES"
        };

        public static BasaltPreparedUpdate Prepare(
            string tag,
            Action<int, long, long> progress, string target, Action<string> dependencyProgress)
        {
            BasaltReleaseAsset asset = BasaltUpdateChecker.FetchWindowsAsset(tag);
            string staging = Path.Combine(
                Path.GetTempPath(),
                "basalt-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);

            try
            {
                string zipPath = Path.Combine(staging, asset.FileName);
                EnsureDownloadSpace(asset.Url, target);
                DownloadFile(asset.Url, zipPath, progress);

                string actualHash = ComputeSha256(zipPath);
                if (!string.Equals(actualHash, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        "更新包校验失败（SHA-256 不匹配），已取消升级");
                }

                string extractRoot = Path.Combine(staging, "extract");
                Directory.CreateDirectory(extractRoot);
                ExtractZipSafely(zipPath, extractRoot);

                string engineExe = FindEngineExe(extractRoot);
                if (string.IsNullOrWhiteSpace(engineExe))
                {
                    throw new InvalidOperationException("更新包里没有找到 bin\\basalt.exe");
                }

                string packageRoot = Directory.GetParent(
                    Directory.GetParent(engineExe).FullName).FullName;
                if (!Directory.Exists(Path.Combine(packageRoot, "serve")))
                {
                    throw new InvalidOperationException("更新包结构不完整，缺少 serve 目录");
                }

                string python = RuntimeEnvironment.Prepare(target, packageRoot, dependencyProgress);
                string packageVersion = BasaltUpdateChecker.ReadVersionFromExe(
                    engineExe, packageRoot, python);
                if (string.IsNullOrWhiteSpace(packageVersion) ||
                    BasaltUpdateChecker.CompareVersions(packageVersion, tag) != 0)
                {
                    throw new InvalidOperationException(
                        "更新包版本不匹配：期望 " + tag +
                        "，实际 " + (packageVersion ?? "无法读取"));
                }

                return new BasaltPreparedUpdate
                {
                    Tag = tag,
                    StagingDirectory = staging,
                    PackageDirectory = packageRoot,
                    ZipPath = zipPath,
                    Sha256 = actualHash
                };
            }
            catch
            {
                try
                {
                    if (Directory.Exists(staging))
                    {
                        Directory.Delete(staging, true);
                    }
                }
                catch
                {
                }
                throw;
            }
        }

        public static void Install(
            BasaltPreparedUpdate prepared,
            string root,
            Action<string> progress)
        {
            string updates = Path.Combine(root, "updates");
            Directory.CreateDirectory(updates);
            EnsureFreeSpace(prepared, root);
            string pending = Path.Combine(updates, "pending-install");
            using (var gate = new FileStream(Path.Combine(updates, "install.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                if (Directory.Exists(pending)) RollBack(root, pending);
                string incoming = Path.Combine(pending, "new");
                string previous = Path.Combine(pending, "old");
                Directory.CreateDirectory(incoming);
                Directory.CreateDirectory(previous);
                var names = new List<string>();
                try
                {
                    foreach (string name in PackageDirectories)
                    {
                        string source = Path.Combine(prepared.PackageDirectory, name);
                        if (!Directory.Exists(source)) continue;
                        CopyDirectory(source, Path.Combine(incoming, name));
                        names.Add(name);
                    }
                    foreach (string name in PackageFiles)
                    {
                        string source = Path.Combine(prepared.PackageDirectory, name);
                        if (!File.Exists(source)) continue;
                        File.Copy(source, Path.Combine(incoming, name));
                        names.Add(name);
                    }
                    if (!names.Contains("bin") || !names.Contains("serve"))
                        throw new InvalidDataException("更新包缺少 bin 或 serve。");
                    LauncherConfig.Write(Path.Combine(pending, "install.txt"), string.Join(Environment.NewLine, names));
                    foreach (string name in names)
                    {
                        if (progress != null) progress("正在安装 " + name);
                        string target = Path.Combine(root, name);
                        if (File.Exists(target) || Directory.Exists(target))
                            MoveEntry(target, Path.Combine(previous, name));
                        MoveEntry(Path.Combine(incoming, name), target);
                        if (name == "data" && Directory.Exists(Path.Combine(previous, "data")) &&
                            Directory.Exists(target))
                        {
                            MergeMissing(Path.Combine(previous, "data"), target);
                        }
                    }
                    File.WriteAllText(Path.Combine(pending, "release.txt"), prepared.Tag + Environment.NewLine + prepared.Sha256);
                    string backup = Path.Combine(updates, "backup-" + Guid.NewGuid().ToString("N"));
                    Directory.Move(pending, backup);
                    CleanupBackups(updates, backup, 1);
                }
                catch (Exception ex)
                {
                    try { RollBack(root, pending); }
                    catch (Exception restore)
                    {
                        throw new IOException("更新失败，回滚未完成。备份位于 " + previous + "：" + restore.Message, ex);
                    }
                    throw new IOException("更新未完成，已恢复安装前的文件：" + ex.Message, ex);
                }
            }
            try
            {
                RuntimeEnvironment.EnsureModelsFolder(root);
            }
            catch
            {
            }
            if (progress != null) progress("引擎文件替换完成");
        }

        private static void MoveEntry(string from, string to)
        {
            if (Directory.Exists(from)) Directory.Move(from, to);
            else if (File.Exists(from)) File.Move(from, to);
        }

        private static void RollBack(string root, string pending)
        {
            string journal = Path.Combine(pending, "install.txt");
            if (File.Exists(journal))
            {
                var allowed = new HashSet<string>(PackageDirectories);
                allowed.UnionWith(PackageFiles);
                foreach (string name in File.ReadAllLines(journal))
                {
                    if (!allowed.Contains(name)) throw new InvalidDataException("更新记录无效。");
                    string target = Path.Combine(root, name);
                    string incoming = Path.Combine(pending, "new", name);
                    string previous = Path.Combine(pending, "old", name);
                    if (!File.Exists(incoming) && !Directory.Exists(incoming) &&
                        (File.Exists(target) || Directory.Exists(target))) MoveEntry(target, incoming);
                    if (File.Exists(previous) || Directory.Exists(previous)) MoveEntry(previous, target);
                }
            }
            Directory.Delete(pending, true);
        }

        private static string FindEngineExe(string extractRoot)
        {
            foreach (string file in Directory.GetFiles(
                extractRoot, "basalt.exe", SearchOption.AllDirectories))
            {
                if (string.Equals(
                    Path.GetFileName(Path.GetDirectoryName(file)),
                    "bin",
                    StringComparison.OrdinalIgnoreCase))
                {
                    return file;
                }
            }
            return null;
        }

        private static void ExtractZipSafely(string zipPath, string destination)
        {
            string root = Path.GetFullPath(destination).TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                Path.DirectorySeparatorChar;
            using (ZipArchive archive = ZipFile.OpenRead(zipPath))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (string.IsNullOrWhiteSpace(entry.FullName)) continue;
                    string relative = entry.FullName.Replace(
                        '/', Path.DirectorySeparatorChar);
                    string full = Path.GetFullPath(Path.Combine(root, relative));
                    if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(
                            "更新包包含非法路径：" + entry.FullName);
                    }
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        Directory.CreateDirectory(full);
                        continue;
                    }
                    string parent = Path.GetDirectoryName(full);
                    if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                    entry.ExtractToFile(full, true);
                }
            }
        }

        private static string ComputeSha256(string path)
        {
            using (var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                var text = new StringBuilder(hash.Length * 2);
                foreach (byte value in hash)
                {
                    text.Append(value.ToString("x2"));
                }
                return text.ToString();
            }
        }

        private static void EnsureDownloadSpace(string url, string target)
        {
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "HEAD";
                request.UserAgent = "Basalt-Control-Panel/3.0";
                request.AllowAutoRedirect = true;
                request.Timeout = 20000;
                request.ReadWriteTimeout = 30000;
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    long length = response.ContentLength;
                    if (length <= 0) return;
                    string volume = Path.GetPathRoot(Path.GetFullPath(target));
                    if (string.IsNullOrWhiteSpace(volume)) return;
                    var drive = new DriveInfo(volume);
                    if (!drive.IsReady) return;
                    long required = length * 2 + 256L * 1024L * 1024L;
                    if (drive.AvailableFreeSpace < required)
                    {
                        throw new IOException(
                            "磁盘空间不足：下载和解压需要约 " +
                            (required / 1024.0 / 1024.0).ToString("0") + " MB，" +
                            "当前可用 " +
                            (drive.AvailableFreeSpace / 1024.0 / 1024.0).ToString("0") + " MB。");
                    }
                }
            }
            catch (IOException)
            {
                throw;
            }
            catch
            {
                // HEAD may be blocked; the install step checks again with the
                // real extracted package.
            }
        }

        private static void DownloadFile(
            string url,
            string destination,
            Action<int, long, long> progress)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Basalt-Control-Panel/3.0";
            request.AllowAutoRedirect = true;
            request.Timeout = 60000;
            request.ReadWriteTimeout = 180000;

            using (var response = (HttpWebResponse)request.GetResponse())
            using (var input = response.GetResponseStream())
            using (var output = new FileStream(
                destination, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                long total = response.ContentLength;
                long received = 0;
                int lastPercent = -1;
                byte[] buffer = new byte[128 * 1024];
                int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, count);
                    received += count;
                    if (progress != null)
                    {
                        int percent = total > 0
                            ? (int)Math.Min(100, received * 100 / total)
                            : -1;
                        if (percent != lastPercent)
                        {
                            lastPercent = percent;
                            progress(percent, received, total);
                        }
                    }
                }
            }
        }

        private static void EnsureFreeSpace(BasaltPreparedUpdate prepared, string root)
        {
            try
            {
                long packageSize = DirectorySize(prepared.PackageDirectory);
                string volume = Path.GetPathRoot(Path.GetFullPath(root));
                if (string.IsNullOrWhiteSpace(volume)) return;
                var drive = new DriveInfo(volume);
                if (!drive.IsReady) return;
                long required = packageSize * 2 + 256L * 1024L * 1024L;
                if (drive.AvailableFreeSpace < required)
                {
                    throw new IOException(
                        "磁盘空间不足：更新需要约 " +
                        (required / 1024.0 / 1024.0).ToString("0") + " MB，" +
                        "当前可用 " +
                        (drive.AvailableFreeSpace / 1024.0 / 1024.0).ToString("0") + " MB。");
                }
            }
            catch (IOException)
            {
                throw;
            }
            catch
            {
            }
        }

        private static long DirectorySize(string path)
        {
            long total = 0;
            try
            {
                foreach (string file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(file).Length; } catch { }
                }
            }
            catch
            {
            }
            return total;
        }

        private static void CleanupBackups(string updates, string current, int keep)
        {
            try
            {
                var backups = new List<DirectoryInfo>(
                    new DirectoryInfo(updates).GetDirectories("backup-*"));
                backups.Sort(delegate(DirectoryInfo left, DirectoryInfo right)
                {
                    return right.CreationTimeUtc.CompareTo(left.CreationTimeUtc);
                });
                int kept = 0;
                foreach (DirectoryInfo backup in backups)
                {
                    kept++;
                    if (string.Equals(backup.FullName, current, StringComparison.OrdinalIgnoreCase)) continue;
                    if (kept <= keep + 1) continue;
                    try { backup.Delete(true); } catch { }
                }
            }
            catch
            {
            }
        }

        private static void MergeMissing(string source, string destination)
        {
            try
            {
                Directory.CreateDirectory(destination);
                foreach (string file in Directory.GetFiles(source))
                {
                    string target = Path.Combine(destination, Path.GetFileName(file));
                    if (!File.Exists(target))
                    {
                        try { File.Copy(file, target); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                }
                foreach (string directory in Directory.GetDirectories(source))
                {
                    MergeMissing(directory, Path.Combine(destination, Path.GetFileName(directory)));
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.GetFiles(source))
            {
                CopyFileWithRetry(file, Path.Combine(destination, Path.GetFileName(file)));
            }
            foreach (string directory in Directory.GetDirectories(source))
            {
                CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
            }
        }

        private static void CopyFileWithRetry(string source, string destination)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Copy(source, destination, true);
                    return;
                }
                catch (IOException)
                {
                    if (attempt >= 30)
                    {
                        throw;
                    }
                    Thread.Sleep(200);
                }
                catch (UnauthorizedAccessException)
                {
                    if (attempt >= 30)
                    {
                        throw;
                    }
                    Thread.Sleep(200);
                }
            }
        }

    }

    internal static class BasaltModelValidator
    {
        public static bool IsUsable(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) ||
                    !string.Equals(Path.GetExtension(path), ".basalt", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                var info = new FileInfo(path);
                if (!info.Exists || info.Length < 1024 * 1024)
                {
                    return false;
                }

                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long length = stream.Length;
                    if (length < 2L * 1024 * 1024)
                    {
                        return false;
                    }

                    byte[] header = new byte[64 * 1024];
                    int read = 0;
                    while (read < header.Length)
                    {
                        int count = stream.Read(header, read, header.Length - read);
                        if (count <= 0)
                        {
                            break;
                        }
                        read += count;
                    }
                    if (read < header.Length)
                    {
                        return false;
                    }
                    if (Encoding.ASCII.GetString(header, 0, 8) != "BASALTMF")
                    {
                        return false;
                    }
                    int version = BitConverter.ToInt32(header, 8);
                    int sections = BitConverter.ToInt32(header, 12);
                    if (version != 2 || sections < 3 || sections > 511)
                    {
                        return false;
                    }

                    var names = new HashSet<string>(StringComparer.Ordinal);
                    bool hasMeta = false;
                    bool hasGguf = false;
                    bool hasTokenizer = false;
                    for (int i = 0; i < sections; i++)
                    {
                        int baseOffset = 64 + i * 128;
                        if (baseOffset + 112 > header.Length)
                        {
                            return false;
                        }

                        string name = Encoding.ASCII.GetString(header, baseOffset, 64).TrimEnd('\0');
                        if (string.IsNullOrWhiteSpace(name) || !names.Add(name))
                        {
                            return false;
                        }

                        ulong offset = BitConverter.ToUInt64(header, baseOffset + 64);
                        ulong size = BitConverter.ToUInt64(header, baseOffset + 72);
                        if (offset < 64 * 1024 || size == 0 || offset > (ulong)length ||
                            size > (ulong)length - offset)
                        {
                            return false;
                        }

                        if (string.Equals(name, "meta", StringComparison.Ordinal))
                        {
                            hasMeta = size > 1024;
                        }
                        else if (string.Equals(name, "gguf", StringComparison.Ordinal))
                        {
                            hasGguf = size > 1024 * 1024;
                        }
                        else if (name.StartsWith("tokenizer/", StringComparison.Ordinal))
                        {
                            hasTokenizer = true;
                        }
                    }
                    return hasMeta && hasGguf && hasTokenizer;
                }
            }
            catch
            {
                return false;
            }
        }
    }

    internal sealed class ModelRow : Control
    {
        public readonly string ModelPath;
        public readonly string ModelName;
        public readonly string SizeText;
        public event EventHandler Activated;

        private readonly Font nameFont;
        private readonly Font detailFont;
        private bool selected;
        private float hoverT;

        public bool Selected
        {
            get { return selected; }
            set
            {
                if (selected != value)
                {
                    selected = value;
                    Invalidate();
                }
            }
        }

        public ModelRow(string path, string name, string sizeText)
        {
            ModelPath = path;
            ModelName = name;
            SizeText = sizeText;
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Height = 52;
            Cursor = Cursors.Hand;
            nameFont = new Font("Microsoft YaHei UI", 8.9F, FontStyle.Bold, GraphicsUnit.Point);
            detailFont = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Regular, GraphicsUnit.Point);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            UiMotion.Animate(this, "model-row-hover", hoverT, 1f, 140, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            UiMotion.Animate(this, "model-row-hover", hoverT, 0f, 180, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && Activated != null)
            {
                Activated(this, EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            float scale = UiScale.For(this);
            int pad = (int)Math.Round(13 * scale);
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = CardPanel.RoundRect(rect, (int)Math.Round(9 * scale)))
            using (var fill = new SolidBrush(selected
                       ? Color.FromArgb(42, 34, 22)
                       : UiMotion.Blend(Color.FromArgb(20, 27, 35),
                           Color.FromArgb(31, 41, 53), hoverT)))
            using (var border = new Pen(selected
                       ? Color.FromArgb(116, 84, 40)
                       : UiMotion.Blend(Color.FromArgb(34, 44, 55),
                           Color.FromArgb(53, 66, 81), hoverT),
                       Math.Max(1f, scale * 0.75f)))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(border, path);
            }

            if (selected)
            {
                using (var accent = new SolidBrush(Color.FromArgb(240, 166, 58)))
                {
                    e.Graphics.FillRectangle(accent, 1, (int)Math.Round(11 * scale),
                        Math.Max(1, (int)Math.Round(2 * scale)), Height - (int)Math.Round(22 * scale));
                }
            }

            TextRenderer.DrawText(e.Graphics, ModelName, UiScale.FontFor(this, nameFont),
                new Rectangle(pad, (int)Math.Round(6 * scale), Width - pad * 2 - (int)Math.Round(52 * scale), (int)Math.Round(21 * scale)),
                Color.FromArgb(236, 241, 247),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, SizeText + "   ·   BASALTMF v2", UiScale.FontFor(this, detailFont),
                new Rectangle(pad, (int)Math.Round(27 * scale), Width - pad * 2 - (int)Math.Round(52 * scale), (int)Math.Round(15 * scale)),
                Color.FromArgb(121, 135, 150),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            int cx = Width - (int)Math.Round(28 * scale);
            int cy = Height / 2;
            int radius = (int)Math.Round(9 * scale);
            using (var circle = new SolidBrush(selected
                       ? Color.FromArgb(240, 166, 58)
                       : Color.FromArgb(39, 50, 62)))
            using (var ring = new Pen(selected
                       ? Color.FromArgb(240, 166, 58)
                       : Color.FromArgb(74, 88, 103), Math.Max(1f, scale * 0.9f)))
            {
                e.Graphics.FillEllipse(circle, cx - radius, cy - radius, radius * 2, radius * 2);
                e.Graphics.DrawEllipse(ring, cx - radius, cy - radius, radius * 2, radius * 2);
            }
            if (selected)
            {
                using (var check = new Pen(Color.FromArgb(36, 27, 12), Math.Max(1.5f, scale * 1.35f)))
                {
                    check.StartCap = LineCap.Round;
                    check.EndCap = LineCap.Round;
                    e.Graphics.DrawLines(check, new[]
                    {
                        new PointF(cx - radius * 0.44f, cy),
                        new PointF(cx - radius * 0.08f, cy + radius * 0.34f),
                        new PointF(cx + radius * 0.48f, cy - radius * 0.38f)
                    });
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                nameFont.Dispose();
                detailFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class ModelPickerForm : ScaledForm
    {
        public string SelectedModelPath { get; private set; }

        private readonly string currentModelPath;
        private readonly string modelsFolder;
        private readonly Label folderLabel;
        private readonly Label statusLabel;
        private readonly Label emptyLabel;
        private readonly FlowLayoutPanel listPanel;
        private readonly FlatButton loadButton;
        private ModelRow selectedRow;

        public ModelPickerForm(string currentPath, string currentAlias, string modelsFolder)
        {
            currentModelPath = currentPath;
            this.modelsFolder = modelsFolder;
            Text = "切换模型";
            ClientSize = new Size(520, 392);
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
            KeyPreview = true;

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
            title.Size = new Size(330, 32);
            title.Font = new Font("Microsoft YaHei UI", 15.5F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = Color.FromArgb(246, 248, 251);
            title.BackColor = Color.Transparent;
            title.Text = "切换模型";
            Controls.Add(title);

            var subtitle = new Label();
            subtitle.AutoSize = false;
            subtitle.Location = new Point(22, 40);
            subtitle.Size = new Size(480, 18);
            subtitle.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
            subtitle.ForeColor = Color.FromArgb(136, 148, 162);
            subtitle.BackColor = Color.Transparent;
            subtitle.Text = "默认读取 models 文件夹；只显示可用的 Basalt v2 模型";
            Controls.Add(subtitle);

            var folderCard = new CardPanel();
            folderCard.Location = new Point(20, 64);
            folderCard.Size = new Size(480, 58);
            folderCard.BackColor = Color.FromArgb(19, 25, 33);
            folderCard.BorderColor = Color.FromArgb(40, 51, 63);
            folderCard.Radius = 12;
            Controls.Add(folderCard);

            var folderCaption = new Label();
            folderCaption.AutoSize = false;
            folderCaption.Location = new Point(14, 7);
            folderCaption.Size = new Size(200, 15);
            folderCaption.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Bold, GraphicsUnit.Point);
            folderCaption.ForeColor = Color.FromArgb(126, 139, 153);
            folderCaption.BackColor = Color.Transparent;
            folderCaption.Text = "模型目录（固定）";
            folderCard.Controls.Add(folderCaption);

            folderLabel = new Label();
            folderLabel.AutoSize = false;
            folderLabel.Location = new Point(14, 25);
            folderLabel.Size = new Size(450, 22);
            folderLabel.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Regular, GraphicsUnit.Point);
            folderLabel.ForeColor = Color.FromArgb(208, 216, 225);
            folderLabel.BackColor = Color.Transparent;
            folderLabel.AutoEllipsis = true;
            folderLabel.Text = "";
            folderCard.Controls.Add(folderLabel);

            var listCard = new CardPanel();
            listCard.Location = new Point(20, 132);
            listCard.Size = new Size(480, 200);
            listCard.BackColor = Color.FromArgb(19, 25, 33);
            listCard.BorderColor = Color.FromArgb(40, 51, 63);
            listCard.Radius = 12;
            Controls.Add(listCard);

            var listCaption = new Label();
            listCaption.AutoSize = false;
            listCaption.Location = new Point(14, 8);
            listCaption.Size = new Size(120, 15);
            listCaption.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Bold, GraphicsUnit.Point);
            listCaption.ForeColor = Color.FromArgb(126, 139, 153);
            listCaption.BackColor = Color.Transparent;
            listCaption.Text = "可用模型";
            listCard.Controls.Add(listCaption);

            statusLabel = new Label();
            statusLabel.AutoSize = false;
            statusLabel.Location = new Point(268, 8);
            statusLabel.Size = new Size(194, 15);
            statusLabel.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Regular, GraphicsUnit.Point);
            statusLabel.ForeColor = Color.FromArgb(112, 125, 140);
            statusLabel.TextAlign = ContentAlignment.MiddleRight;
            statusLabel.BackColor = Color.Transparent;
            listCard.Controls.Add(statusLabel);

            listPanel = new FlowLayoutPanel();
            listPanel.Location = new Point(10, 28);
            listPanel.Size = new Size(460, 162);
            listPanel.FlowDirection = FlowDirection.TopDown;
            listPanel.WrapContents = false;
            listPanel.AutoScroll = true;
            listPanel.BackColor = Color.FromArgb(17, 23, 30);
            listPanel.Padding = new Padding(0);
            listPanel.Margin = new Padding(0);
            listCard.Controls.Add(listPanel);

            emptyLabel = new Label();
            emptyLabel.AutoSize = false;
            emptyLabel.Location = new Point(20, 44);
            emptyLabel.Size = new Size(440, 112);
            emptyLabel.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Regular, GraphicsUnit.Point);
            emptyLabel.ForeColor = Color.FromArgb(100, 114, 129);
            emptyLabel.BackColor = Color.Transparent;
            emptyLabel.TextAlign = ContentAlignment.MiddleCenter;
            emptyLabel.Text = "没有找到可用的 .basalt 模型\n请把模型放到 models 文件夹";
            emptyLabel.Visible = false;
            listCard.Controls.Add(emptyLabel);
            emptyLabel.BringToFront();

            var note = new Label();
            note.AutoSize = false;
            note.Location = new Point(20, 342);
            note.Size = new Size(292, 34);
            note.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Regular, GraphicsUnit.Point);
            note.ForeColor = Color.FromArgb(100, 113, 127);
            note.BackColor = Color.Transparent;
            note.Text = "模型请放进上面的固定目录；只显示后缀为 .basalt 且通过 Basalt v2 文件头校验的模型。\n无效模型不会出现在列表中。";
            Controls.Add(note);

            var cancel = new FlatButton();
            cancel.Text = "取消";
            cancel.Location = new Point(324, 346);
            cancel.Size = new Size(76, 30);
            cancel.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Regular, GraphicsUnit.Point);
            cancel.NormalBack = Color.FromArgb(27, 34, 43);
            cancel.HoverBack = Color.FromArgb(40, 49, 61);
            cancel.PressedBack = Color.FromArgb(22, 28, 36);
            cancel.BorderColor = Color.FromArgb(44, 55, 68);
            cancel.ForeColor = Color.FromArgb(170, 181, 193);
            cancel.BackColor = Color.Transparent;
            cancel.Cursor = Cursors.Hand;
            cancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(cancel);

            loadButton = new FlatButton();
            loadButton.Text = "加载模型";
            loadButton.Location = new Point(408, 346);
            loadButton.Size = new Size(92, 30);
            loadButton.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Bold, GraphicsUnit.Point);
            loadButton.NormalBack = Color.FromArgb(240, 166, 58);
            loadButton.HoverBack = Color.FromArgb(247, 183, 89);
            loadButton.PressedBack = Color.FromArgb(219, 148, 46);
            loadButton.BorderColor = Color.Transparent;
            loadButton.ForeColor = Color.FromArgb(27, 20, 9);
            loadButton.BackColor = Color.Transparent;
            loadButton.Cursor = Cursors.Hand;
            loadButton.Enabled = false;
            loadButton.Icon = FlatIcon.Play;
            loadButton.Click += delegate { AcceptSelection(); };
            Controls.Add(loadButton);

            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
            };

            Shown += delegate
            {
                Activate();
                BringToFront();
            };

            string startFolder = modelsFolder;
            LoadModels(startFolder);
            SyncButtonBackgrounds(this);
        }

        private void LoadModels(string folder)
        {
            folderLabel.Text = folder ?? "";
            selectedRow = null;
            loadButton.Enabled = false;
            statusLabel.Text = "";

            while (listPanel.Controls.Count > 0)
            {
                Control child = listPanel.Controls[0];
                listPanel.Controls.RemoveAt(0);
                child.Dispose();
            }

            emptyLabel.Visible = false;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                emptyLabel.Text = "模型目录不存在\n请创建并放入 .basalt 模型：\n" + (folder ?? "");
                emptyLabel.Visible = true;
                emptyLabel.BringToFront();
                return;
            }

            var rows = new List<ModelRow>();
            bool hadBasaltFile = false;
            try
            {
                foreach (string path in Directory.GetFiles(folder, "*.basalt", SearchOption.TopDirectoryOnly))
                {
                    hadBasaltFile = true;
                    string full = Path.GetFullPath(path);
                    if (!BasaltModelValidator.IsUsable(full))
                    {
                        continue;
                    }
                    bool isCurrent = !string.IsNullOrWhiteSpace(currentModelPath) &&
                        string.Equals(full, Path.GetFullPath(currentModelPath), StringComparison.OrdinalIgnoreCase);
                    var info = new FileInfo(full);
                    var row = new ModelRow(
                        full,
                        Path.GetFileNameWithoutExtension(full) + (isCurrent ? "   · 当前" : ""),
                        FormatSize(info.Length));
                    row.Width = Math.Max(100, listPanel.ClientSize.Width - 8);
                    row.Margin = new Padding(0, 0, 0, 6);
                    row.Click += delegate(object sender, EventArgs e)
                    {
                        SelectRow((ModelRow)sender);
                    };
                    row.Activated += delegate(object sender, EventArgs e)
                    {
                        SelectRow((ModelRow)sender);
                        AcceptSelection();
                    };
                    listPanel.Controls.Add(row);
                    rows.Add(row);
                }
            }
            catch
            {
            }

            statusLabel.Text = rows.Count == 0 ? "0 个可用" : rows.Count + " 个可用";
            if (rows.Count == 0)
            {
                emptyLabel.Text = hadBasaltFile
                    ? "模型目录里有 .basalt 文件，但没有通过校验\n请确认模型是 Basalt v2 格式：\n" + folder
                    : "没有找到可用的 .basalt 模型\n请把模型放到：\n" + folder;
                emptyLabel.Visible = true;
                emptyLabel.BringToFront();
                FitModelRows(rows);
                return;
            }

            FitModelRows(rows);
            SelectRow(rows[0]);
        }

        private void FitModelRows(List<ModelRow> rows)
        {
            if (rows == null || rows.Count == 0)
            {
                listPanel.AutoScroll = false;
                return;
            }

            int rowHeight = Math.Max(1, rows[0].Height + rows[0].Margin.Bottom);
            bool needScroll = rows.Count * rowHeight > listPanel.ClientSize.Height;
            if (listPanel.AutoScroll != needScroll)
            {
                listPanel.AutoScroll = needScroll;
                listPanel.PerformLayout();
            }

            int width = Math.Max(100, listPanel.ClientSize.Width - 8);
            foreach (ModelRow row in rows)
            {
                row.Width = width;
            }
        }

        private void SelectRow(ModelRow row)
        {
            if (selectedRow != null)
            {
                selectedRow.Selected = false;
            }
            selectedRow = row;
            if (selectedRow != null)
            {
                selectedRow.Selected = true;
                bool isCurrent = !string.IsNullOrWhiteSpace(currentModelPath) &&
                    string.Equals(selectedRow.ModelPath, Path.GetFullPath(currentModelPath), StringComparison.OrdinalIgnoreCase);
                loadButton.Enabled = !isCurrent;
                loadButton.Text = isCurrent ? "当前模型" : "加载模型";
            }
            else
            {
                loadButton.Enabled = false;
                loadButton.Text = "加载模型";
            }
        }

        private void AcceptSelection()
        {
            if (selectedRow == null)
            {
                return;
            }
            if (!string.IsNullOrWhiteSpace(currentModelPath) &&
                string.Equals(selectedRow.ModelPath, Path.GetFullPath(currentModelPath), StringComparison.OrdinalIgnoreCase))
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return;
            }
            SelectedModelPath = selectedRow.ModelPath;
            DialogResult = DialogResult.OK;
            Close();
        }

        private static string FormatSize(long bytes)
        {
            double gib = bytes / 1024d / 1024d / 1024d;
            if (gib >= 1)
            {
                return gib.ToString("F1") + " GB";
            }
            return (bytes / 1024d / 1024d).ToString("F0") + " MB";
        }

        private static void SyncButtonBackgrounds(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                var button = child as FlatButton;
                if (button != null && button.Parent != null)
                {
                    button.BackColor = button.Parent.BackColor;
                }
                SyncButtonBackgrounds(child);
            }
        }

    }

    internal class CardPanel : Panel
    {
        public Color BorderColor = Color.FromArgb(42, 52, 64);
        public Color FillColor = Color.Empty;
        private int radius = 18;

        public int Radius
        {
            get { return radius; }
            set
            {
                radius = Math.Max(4, value);
                ApplyRegion();
                Invalidate();
            }
        }

        public CardPanel()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw, true);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyRegion();
        }

        private void ApplyRegion()
        {
            if (Width <= 0 || Height <= 0)
            {
                return;
            }
            using (GraphicsPath path = RoundRect(new Rectangle(0, 0, Width, Height), radius))
            {
                Region old = Region;
                Region = new Region(path);
                if (old != null)
                {
                    old.Dispose();
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = RoundRect(rect, Radius))
            using (Brush brush = FillColor.IsEmpty
                       ? (Brush)new LinearGradientBrush(rect,
                           Color.FromArgb(24, 31, 40), Color.FromArgb(17, 23, 30), 90f)
                       : new SolidBrush(FillColor))
            using (var pen = new Pen(BorderColor, 1))
            {
                e.Graphics.FillPath(brush, path);
                using (var highlight = new Pen(Color.FromArgb(24, 231, 238, 245), 1f))
                {
                    e.Graphics.DrawLine(highlight, Radius + 8, 1, Width - Radius - 8, 1);
                }
                e.Graphics.DrawPath(pen, path);
            }
        }

        internal static GraphicsPath RoundRect(Rectangle rect, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class FlatButton : Control
    {
        public Color NormalBack = Color.FromArgb(39, 47, 58);
        public Color HoverBack = Color.FromArgb(54, 64, 77);
        public Color PressedBack = Color.FromArgb(34, 42, 52);
        public Color BorderColor = Color.Transparent;
        public FlatIcon Icon = FlatIcon.None;
        private bool pressed;
        private float hoverT;
        private float pressT;

        public FlatButton()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.Selectable, true);
            TabStop = false;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateRegion();
        }

        private void UpdateRegion()
        {
            if (Width <= 0 || Height <= 0)
            {
                return;
            }
            int radius = Math.Min(S(12), Math.Max(S(7), Height / 3));
            using (GraphicsPath path = CardPanel.RoundRect(
                       new Rectangle(0, 0, Width, Height), radius))
            {
                Region old = Region;
                Region = new Region(path);
                if (old != null)
                {
                    old.Dispose();
                }
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            UiMotion.Animate(this, "hover", hoverT, 1f, 140, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pressed = false;
            UiMotion.Animate(this, "hover", hoverT, 0f, 180, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            UiMotion.Animate(this, "press", pressT, 0f, 100, delegate(float value)
            {
                pressT = value;
                Invalidate();
            });
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            if (mevent.Button == MouseButtons.Left)
            {
                pressed = true;
                UiMotion.Animate(this, "press", pressT, 1f, 80, delegate(float value)
                {
                    pressT = value;
                    Invalidate();
                });
            }
            base.OnMouseDown(mevent);
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            if (mevent.Button == MouseButtons.Left)
            {
                pressed = false;
                UiMotion.Animate(this, "press", pressT, 0f, 130, delegate(float value)
                {
                    pressT = value;
                    Invalidate();
                });
            }
            base.OnMouseUp(mevent);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture && (pressed || pressT > 0.01f))
            {
                pressed = false;
                UiMotion.Animate(this, "press", pressT, 0f, 130, delegate(float value)
                {
                    pressT = value;
                    Invalidate();
                });
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            bool over = Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position));
            UiMotion.Animate(this, "hover", hoverT, over ? 1f : 0f, 140,
                delegate(float value)
                {
                    hoverT = value;
                    Invalidate();
                });
            if (!Enabled)
            {
                pressed = false;
                UiMotion.Animate(this, "press", pressT, 0f, 100, delegate(float value)
                {
                    pressT = value;
                    Invalidate();
                });
            }
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            Graphics g = pevent.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            float scale = UiScale.For(this);
            Color back;
            if (Enabled)
            {
                back = UiMotion.Blend(NormalBack, HoverBack, hoverT);
                if (pressT > 0f)
                {
                    back = UiMotion.Blend(back, PressedBack, pressT);
                }
            }
            else
            {
                back = Color.FromArgb(29, 36, 44);
            }
            Color fore = Enabled ? ForeColor : Color.FromArgb(91, 102, 115);
            int pressOffset = Enabled ? (int)Math.Round(S(1) * pressT) : 0;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);

            int radius = Math.Min(S(12), Math.Max(S(7), Height / 3));
            using (GraphicsPath path = CardPanel.RoundRect(rect, radius))
            using (var brush = new SolidBrush(back))
            {
                g.FillPath(brush, path);
                using (var shine = new Pen(Color.FromArgb(Enabled ? 24 : 10, 255, 255, 255), 1f))
                {
                    g.DrawLine(shine, radius + S(6), 1, Width - radius - S(6), 1);
                }
                if (BorderColor.A > 0)
                {
                    Color effectiveBorder = Enabled
                        ? BorderColor
                        : Color.FromArgb(44, 53, 64);
                    using (var pen = new Pen(effectiveBorder, Math.Max(1f, scale * 0.8f)))
                    {
                        g.DrawPath(pen, path);
                    }
                }
            }

            int iconSize = Icon == FlatIcon.None ? 0 : S(14);
            int gap = Icon == FlatIcon.None ? 0 : S(8);
            if (Icon == FlatIcon.None)
            {
                Rectangle plainTextRect = new Rectangle(
                    S(4), pressOffset, Math.Max(1, Width - S(8)), Height);
                TextRenderer.DrawText(g, Text, Font, plainTextRect, fore,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }
            Size textSize = TextRenderer.MeasureText(Text, Font,
                new Size(10000, Height),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            int total = iconSize + gap + textSize.Width;
            int startX = Math.Max(S(8), (Width - total) / 2);
            if (Icon != FlatIcon.None)
            {
                RectangleF box = new RectangleF(startX,
                    (Height - iconSize) / 2f + pressOffset, iconSize, iconSize);
                DrawIcon(g, Icon, box, fore, scale);
            }

            Rectangle textRect = new Rectangle(
                startX + iconSize + gap,
                pressOffset,
                Math.Max(1, Width - (startX + iconSize + gap) - S(8)),
                Height);
            TextRenderer.DrawText(g, Text, Font, textRect, fore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private static void DrawIcon(Graphics g, FlatIcon icon, RectangleF box, Color color, float scale)
        {
            float x = box.X;
            float y = box.Y;
            float w = box.Width;
            float h = box.Height;
            float stroke = Math.Max(1.4f, scale * 1.45f);
            using (var pen = new Pen(color, stroke))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                switch (icon)
                {
                    case FlatIcon.Play:
                        using (var path = new GraphicsPath())
                        using (var fill = new SolidBrush(color))
                        {
                            path.AddPolygon(new[]
                            {
                                new PointF(x + w * 0.22f, y + h * 0.12f),
                                new PointF(x + w * 0.22f, y + h * 0.88f),
                                new PointF(x + w * 0.86f, y + h * 0.50f)
                            });
                            g.FillPath(fill, path);
                        }
                        break;
                    case FlatIcon.Stop:
                        using (var fill = new SolidBrush(color))
                        {
                            g.FillRectangle(fill, x + w * 0.24f, y + h * 0.24f, w * 0.52f, h * 0.52f);
                        }
                        break;
                    case FlatIcon.Sliders:
                        g.DrawLine(pen, x + w * 0.12f, y + h * 0.24f, x + w * 0.88f, y + h * 0.24f);
                        g.DrawLine(pen, x + w * 0.12f, y + h * 0.50f, x + w * 0.88f, y + h * 0.50f);
                        g.DrawLine(pen, x + w * 0.12f, y + h * 0.76f, x + w * 0.88f, y + h * 0.76f);
                        using (var fill = new SolidBrush(color))
                        {
                            g.FillEllipse(fill, x + w * 0.32f, y + h * 0.13f, w * 0.22f, w * 0.22f);
                            g.FillEllipse(fill, x + w * 0.58f, y + h * 0.39f, w * 0.22f, w * 0.22f);
                            g.FillEllipse(fill, x + w * 0.42f, y + h * 0.65f, w * 0.22f, w * 0.22f);
                        }
                        break;
                    case FlatIcon.Globe:
                        g.DrawEllipse(pen, x + w * 0.12f, y + h * 0.12f, w * 0.76f, h * 0.76f);
                        g.DrawEllipse(pen, x + w * 0.36f, y + h * 0.12f, w * 0.28f, h * 0.76f);
                        g.DrawLine(pen, x + w * 0.12f, y + h * 0.50f, x + w * 0.88f, y + h * 0.50f);
                        break;
                    case FlatIcon.Document:
                        g.DrawRectangle(pen, x + w * 0.22f, y + h * 0.12f, w * 0.56f, h * 0.76f);
                        g.DrawLine(pen, x + w * 0.34f, y + h * 0.38f, x + w * 0.66f, y + h * 0.38f);
                        g.DrawLine(pen, x + w * 0.34f, y + h * 0.56f, x + w * 0.66f, y + h * 0.56f);
                        break;
                    case FlatIcon.Folder:
                        using (var folderPath = new GraphicsPath())
                        {
                            folderPath.AddLine(x + w * 0.12f, y + h * 0.34f, x + w * 0.42f, y + h * 0.34f);
                            folderPath.AddLine(x + w * 0.42f, y + h * 0.34f, x + w * 0.50f, y + h * 0.24f);
                            folderPath.AddLine(x + w * 0.50f, y + h * 0.24f, x + w * 0.88f, y + h * 0.24f);
                            folderPath.AddLine(x + w * 0.88f, y + h * 0.24f, x + w * 0.88f, y + h * 0.76f);
                            folderPath.AddLine(x + w * 0.88f, y + h * 0.76f, x + w * 0.12f, y + h * 0.76f);
                            folderPath.CloseFigure();
                            g.DrawPath(pen, folderPath);
                        }
                        break;
                    case FlatIcon.Check:
                        g.DrawLines(pen, new[]
                        {
                            new PointF(x + w * 0.14f, y + h * 0.52f),
                            new PointF(x + w * 0.40f, y + h * 0.78f),
                            new PointF(x + w * 0.88f, y + h * 0.22f)
                        });
                        break;
                    case FlatIcon.Copy:
                        g.DrawRectangle(pen, x + w * 0.16f, y + h * 0.28f, w * 0.50f, h * 0.56f);
                        g.DrawRectangle(pen, x + w * 0.34f, y + h * 0.12f, w * 0.50f, h * 0.56f);
                        break;
                    case FlatIcon.Close:
                        g.DrawLine(pen, x + w * 0.22f, y + h * 0.22f, x + w * 0.78f, y + h * 0.78f);
                        g.DrawLine(pen, x + w * 0.78f, y + h * 0.22f, x + w * 0.22f, y + h * 0.78f);
                        break;
                }
            }
        }

        private int S(float value)
        {
            return (int)Math.Round(value * UiScale.For(this));
        }
    }
}













