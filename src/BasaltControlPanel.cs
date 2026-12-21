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
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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
[assembly: AssemblyVersion("3.1.28.0")]
[assembly: AssemblyFileVersion("3.1.28.0")]

namespace BasaltLauncher
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            int maintenanceExitCode;
            if (TryRunMaintenanceCommand(args, out maintenanceExitCode))
            {
                return maintenanceExitCode;
            }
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
            string mutexName = "BasaltControlPanel_SingleInstance_v3";
#if BASALT_GPU_SIMULATION
            mutexName += "_gpu_sim";
            GpuInfo.SimulationMode = true;
#endif
            using (var mutex = new Mutex(true, mutexName, out created))
            {
                if (!created)
                {
                    BringExistingToFront();
                    return 0;
                }

                // Migrate legacy data before language, theme, paths or history
                // are read for the first time.
                LauncherStorage.PrepareAtStartup();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                UiTheme.Load();
                UiTheme.StartSystemWatcher();
                // Start CPU baseline, GPU snapshot and TCP listener discovery in
                // parallel with window creation so the first frame can already
                // render live hardware values instead of empty placeholders.
                ControlForm.BeginStartupPrefetch();
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
                {
                    HandleUnhandled(e.Exception, "界面线程");
                };
                AppDomain.CurrentDomain.UnhandledException +=
                    delegate(object sender, UnhandledExceptionEventArgs e)
                    {
                        HandleUnhandled(e.ExceptionObject as Exception, "后台线程");
                    };
                DiagnosticsLog.Info(DiagnosticsArea.Startup, "启动控制台", "版本",
                    "Basalt 控制台 " + LauncherUpdateChecker.CurrentVersion +
                    " · 会话 " + DiagnosticsLog.SessionId);
                TryCleanStaleUpdateStaging();
                using (var main = new ControlForm())
                using (var pointer = new CardPointer())
                using (var tray = new TrayHost(main))
                    Application.Run(main);
            }
            return 0;
        }

        // Manual maintenance commands run before the single-instance UI and never
// run automatically during ordinary startup or uninstall.
        internal static bool TryRunMaintenanceCommand(string[] args, out int exitCode)
        {
            exitCode = 0;
            if (args == null || args.Length == 0) return false;
            if (string.Equals(args[0], "--cleanup-legacy-docs", StringComparison.OrdinalIgnoreCase))
            {
                exitCode = LegacyDocsCleanup.Run(LauncherStorage.LauncherDirectory);
                return true;
            }
            if (string.Equals(args[0], "--prepare-legacy-rollback", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    LauncherStorage.PrepareAtStartup();
                    LauncherStorageRollbackReport report = LauncherStorage.PrepareLegacyRollback();
                    exitCode = report.Success ? 0 : 1;
                }
                catch
                {
                    exitCode = 1;
                }
                return true;
            }
            return false;
        }

        // A finished or interrupted update leaves its package in %TEMP%.
        // Anything older than a day cannot belong to a running update, so it
        // is safe to remove on the next start.
        private static void TryCleanStaleUpdateStaging()
        {
            try
            {
                string temp = Path.GetTempPath();
                DateTime cutoff = DateTime.UtcNow.AddDays(-1);
                string[] patterns = { "basalt-launcher-update-*", "basalt-update-*" };
                foreach (string pattern in patterns)
                {
                    string[] dirs;
                    try
                    {
                        dirs = Directory.GetDirectories(temp, pattern);
                    }
                    catch
                    {
                        continue;
                    }
                    foreach (string dir in dirs)
                    {
                        try
                        {
                            if (Directory.GetLastWriteTimeUtc(dir) > cutoff)
                            {
                                continue;
                            }
                            Directory.Delete(dir, true);
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private static void HandleUnhandled(Exception error, string thread)
        {
            try
            {
                DiagnosticsLog.Error(DiagnosticsArea.Ui, "未处理异常", thread,
                    error == null ? "未知异常" : error.Message, error);
            }
            catch
            {
            }
            if (error == null) return;
            try
            {
                Form host = Form.ActiveForm;
                if (host == null && Application.OpenForms.Count > 0) host = Application.OpenForms[0];
                if (host != null && !host.IsDisposed && host.InvokeRequired)
                {
                    host.BeginInvoke(new Action(delegate
                    {
                        try
                        {
                            FailureDialog.ShowError(host, UiLanguage.T("程序运行错误", "Runtime error"),
                                thread, error, DiagnosticsArea.Ui, null);
                        }
                        catch
                        {
                        }
                    }));
                    return;
                }
                FailureDialog.ShowError(host, UiLanguage.T("程序运行错误", "Runtime error"),
                    thread, error, DiagnosticsArea.Ui, null);
            }
            catch
            {
                try
                {
                    UiPrompt.Show(
                        "程序遇到一个未处理的错误：" + error.Message +
                        "\n\n详细信息已写入运行日志。",
                        "Basalt 控制台", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch
                {
                }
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
                var psi = new ProcessStartInfo(ServerEndpoint.BaseUrl + "/");
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch
            {
            }
        }

        /// <summary>
        /// Opens the web UI without blocking the UI thread: launching the
        /// default browser through the shell can take a visible moment and
        /// used to freeze the frame right after the startup view closed.
        /// </summary>
        internal static void OpenBrowserDeferred()
        {
            Task.Run(delegate { OpenBrowser(); });
        }

        private static void BringExistingToFront()
        {
#if BASALT_GPU_SIMULATION
            IntPtr hwnd = FindWindow(null, "Basalt 控制台 · GPU 模拟测试");
#else
            IntPtr hwnd = FindWindow(null, "Basalt 控制台");
            if (hwnd == IntPtr.Zero) hwnd = FindWindow(null, "Basalt Console");
            if (hwnd == IntPtr.Zero)
            {
                hwnd = FindWindow(null, "Basalt 512K 控制台");
            }
#endif
            if (hwnd != IntPtr.Zero)
            {
                if (TrayHost.RestoreMessage != 0 && TrayHost.PostMessage(hwnd, TrayHost.RestoreMessage, IntPtr.Zero, IntPtr.Zero)) return;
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
        private readonly Label prefillNoteLabel;
        private readonly StartupProgressBar startupProgress;
        private readonly Label startupStage, startupPercent;
        private bool showingStartup;
        private readonly PhaseReadout phaseReadout;
        private readonly SpeedTrendPanel speedTrend;
        private readonly StatusDot statusDot;
        private readonly Label titleLabel;
        private readonly HistoryIconButton historyButton;
        private readonly ToolTip historyTip;
        private readonly Panel headerDivider;
        private readonly RunHistoryStore runHistoryStore = new RunHistoryStore(LauncherStorage.HistoryPath);
        private readonly object runHistoryGate = new object();
        private RunHistoryRecorder runHistoryRecorder;
        private RunSystemSampler runHistorySampler;
        private int runHistorySampling;
        private long runHistoryPollSequence;
        private long runHistoryLastCompleted = -1;
        private long runHistoryServerStarted = -1;
        private string runHistoryModelId = "";
        private string lastPrefillLiveRequestKey = "";
        private double lastPrefillLiveRate;
        private bool runHistoryOwned;
        private DateTime pendingRunStartedUtc;
        private string pendingRunLaunchId = "";
        private int pendingRunPid;
        private RunHardwareSnapshot pendingRunMeta;
        private PoolWorkerEvidenceRecord pendingPoolWorkerEvidence;
        private string poolModelId;
        private double poolLastStart;
        private int poolCandidate, poolStored;
        private long pendingPoolWorkerServerStarted;
        private long pendingPoolWorkerCompletedBaseline = -1;
        private string stopReasonHint = "manual_stop";
        private readonly CardPanel mainCard;
        private readonly Panel mainCardDivider;
        private readonly Rectangle[] metricDividers = new Rectangle[7];
        private readonly Label addressLabel;
        private readonly MetricTile ramMetric;
        private readonly MetricTile expertMetric;
        private readonly MetricTile backgroundMetric;
        private readonly MetricTile cpuMetric;
        private readonly MetricTile vramMetric;
        private readonly MetricTile gpuMetric;
        private readonly MetricTile gpuPowerMetric;
        private readonly MetricTile gpuTempMetric;
        private readonly GpuMonitorTile gpuMonitor;
        private bool dualGpuView;
        private readonly MiniToggle openWebToggle;
        private readonly FlatButton lanShareButton;
        private readonly Label footerLabel;
        private readonly ToolTip footerTip;
        private readonly Label modelSubtitle;
        private readonly FlatButton startButton;
        private readonly FlatButton gpuButton;
        private readonly FlatButton agentButton;
        private readonly FlatButton openButton;
        private readonly FlatButton launcherUpdateButton;
        private readonly FlatButton updateButton;
        private readonly LinkLabel launcherUpdateNotice;
        private readonly FlatButton autoStopButton;
        private readonly FlatButton setupButton;
        private StartupAttempt activeStartupAttempt;
        private bool lastStartupCleanupFailed;
        internal Func<StartupAttempt, Task<StartupPreflightResult>> StartupPreflightOverride;
        internal Action<StartupAttempt, StartupPreflightResult, bool, int> StartupLaunchOverride;
        internal Func<StartupAttempt, Task<ServerState>> StartupFetchStateOverride;
        internal Action<StartupAttempt> StartupReadyRaceHook;
        internal Func<StartupAttempt, bool> StartupProcessCleanupOverride;
        internal Action<StartupFailure> StartupFailureHook;
        internal Func<string, bool> SwitchConfirmOverride;
        private readonly ContextChip contextChip;
        private readonly FlatButton modelButton;
        private ContextSelectorPopup contextPopup;
        private readonly System.Windows.Forms.Timer pollTimer;
        private string localBasaltVersion;
        private EngineChannelSnapshot engineChannel;
        private string latestReleaseTag;
        private CommunityEngineRelease pendingCommunity;
        private string lastEngineCheckKey = "";
        private DateTime? latestBasaltPublishedAt;
        private bool basaltUpdateAvailable;
        private DateTime lastBasaltUpdateCheckUtc;
        private static readonly TimeSpan BasaltUpdateCheckInterval = TimeSpan.FromHours(24);
        private const int BasaltUpdateCheckTimeoutMs = 15000;
        private const int LauncherUpdateCheckTimeoutMs = 12000;
        private LauncherReleaseInfo pendingLauncherUpdate;
        private bool updateCheckRunning;
        private bool updateInProgress;
        private bool launcherUpdateCheckRunning;
        private bool launcherUpdateInProgress;
        private bool launcherUpdateButtonActive;
        private bool launcherUpdateCheckFailed;
        private int launcherStatusRevision;
        private volatile int basaltStatusRevision;
        // Update downloads can still be stopped from the window close button;
        // once the installer/replace step starts the window has to stay open
        // so the update is never left half applied.
        private CancellationTokenSource updateCancelSource;
        private bool updateCancelAllowed;
        private bool closeAfterUpdateCancel;
        private bool allowImmediateClose;
        // Engine-context generation changes on every root switch/re-identify
        // and on window close. It distinguishes A -> B -> A switches and lets
        // automatic/manual official recovery abandon stale tasks safely.
        private volatile int engineContextGeneration;
        private readonly object autoRecoveryGate = new object();
        private CancellationTokenSource autoRecoveryCancelSource;
        protected internal override bool AllowCloseToTray { get { return !allowImmediateClose; } }

        private bool refreshing;
        private bool busy;
        private bool running;
        private bool loaded;
        private bool requestBusy;
        private bool idleMetricsInitialized;
        private int selectedContext = SetupWizardForm.DefaultContextIndex;
        private string yarnSelection = "";
        private long liveContextTokens;
        private long overlayContextUsed;
        private long overlayContextMax;
        private bool contextPreferenceNeedsSave;
        private bool prefsLoadFailed;
        private string modelId = "Qwen4-35B-A3B";
        private string modelDisplayName = "Qwen4-35B-A3B-NVFP4";
        private string selectedModelPath;
        private bool openWebOnStart;
        private bool lanShareEnabled;
        private string lanApiKey;
        private string lanCredentialWarning;
        private bool unreadableLanKey;
        private DateTime footerExpiresUtc;
        private bool gpuDialogOpen;
        private string restartPrefix;
        private string restartFooter;
        private bool lanServiceShareEnabled;
        private string lanServiceApiKey;
        private bool lanServiceStateKnown;
        private List<int> gpuCardPreference;
        private List<string> gpuCardUuidPreference;
        private string gpuPreferenceWarning = "";
        private string lanKeyFilePath;
        private bool lanDialogOpening;
        private string selectedModelAlias;
        private int autoStopMinutes;
        private DateTime lastServiceActivityUtc;
        private DateTime nextModelCheckUtc;
        private bool checkingModels;
        private string modelNoticeFolder;
        private Process serverProcess;
        private ServerState lastState;
        // The server reports live decode rate over a 2 s window (~240 samples
        // at 120-260 tok/s), so per-poll numbers jump when draft acceptance or
        // an adaptive expert swap round changes. Ease the displayed live rate
        // toward the engine value while keeping the transition immediate.
        private double smoothedLiveDecodeTokS;
        private bool smoothedDecodeLive;
        private AgentConfigForm agentDialog;
        private bool agentDialogOpening;
        private ModelPickerForm modelPicker;
        private bool modelPickerOpening;
        private bool startupDialogOpen;
        private bool exitReported;
        private StartupFailure lastStartupFailure;
        private long startupLogOffset;
        private DateTime? startupLogStart;
        private ServiceDiagnostics serviceTrace;
        private bool lazyLaunch;
        private bool setupOpen;
        private bool mainLayoutReady;
        private bool serviceDiscoveryDone;
        private Task initialRefreshTask;
        private bool initialRefreshComplete;
        private bool startupPrefetchApplied;
        protected override bool UseNativeOpenTransition { get { return false; } }
        internal static Func<Task> StartupRefreshOverride;
        private static Task<StartupPrefetchResult> startupPrefetchTask;

        private sealed class StartupPrefetchResult
        {
            internal bool PortOpen;
            internal ServerState LocalSample;
        }

        internal static void BeginStartupPrefetch()
        {
            if (StartupRefreshOverride != null || startupPrefetchTask != null)
            {
                return;
            }
            startupPrefetchTask = Task.Run(delegate
            {
                var result = new StartupPrefetchResult();
                try
                {
                    ReadLocalCpuPercent();
                    List<GpuReading> gpus = GpuInfo.Read();
                    bool anyListening = false;
                    bool? listenerTable = HasAnyPoolTcpListener(ServerEndpoint.Port);
                    if (listenerTable == null)
                    {
                        // Listener enumeration failed; let RefreshAsync run
                        // DiscoverServicePort() instead of assuming stopped.
                        result.PortOpen = true;
                        return result;
                    }
                    if (listenerTable == true)
                    {
                        anyListening = PortOpen(ServerEndpoint.Port, 150);
                        if (!anyListening)
                        {
                            for (int candidate = ServerEndpoint.DefaultPort;
                                 candidate <= ServerEndpoint.LastPort; candidate++)
                            {
                                if (candidate == ServerEndpoint.Port) continue;
                                if (HasLocalTcpListener(candidate) == true && PortOpen(candidate, 120))
                                {
                                    anyListening = true;
                                    break;
                                }
                            }
                        }
                    }
                    result.PortOpen = anyListening;
                    if (!anyListening)
                    {
                        var sample = new ServerState();
                        sample.Gpus = gpus;
                        if (gpus != null && gpus.Count > 0)
                        {
                            GpuReading gpu = gpus[0];
                            sample.GpuPercent = gpu.Utilization;
                            sample.GpuPower = gpu.Power;
                            sample.GpuTemp = gpu.Temperature;
                            if (gpu.PowerLimit > 0) sample.GpuPowerLimit = gpu.PowerLimit;
                        }
                        sample.CpuPercent = ReadLocalCpuPercent();
                        result.LocalSample = sample;
                    }
                }
                catch
                {
                }
                return result;
            });
        }

        private void TryApplyStartupPrefetch()
        {
            Task<StartupPrefetchResult> task = startupPrefetchTask;
            startupPrefetchTask = null;
            if (StartupRefreshOverride != null || NeedsSetup())
            {
                return;
            }
            try
            {
                if (task != null && task.Wait(180) && !task.IsFaulted && !task.IsCanceled &&
                    task.Result != null && !task.Result.PortOpen && task.Result.LocalSample != null)
                {
                    serviceDiscoveryDone = true;
                    running = false;
                    loaded = false;
                    requestBusy = false;
                    idleMetricsInitialized = true;
                    startupPrefetchApplied = true;
                    SetStopped();
                    ApplyLocalMetrics(task.Result.LocalSample);
                    return;
                }
            }
            catch
            {
            }
            // Non-blocking fallback: populate RAM immediately so frame 0 isn't blank.
            double ramTotal, ramFree;
            if (SystemMemory.TryRead(out ramTotal, out ramFree))
            {
                double ramUsed = Math.Max(0, ramTotal - ramFree);
                ramMetric.Value = SystemMemory.FormatGiB(ramUsed) + " / " +
                    SystemMemory.FormatGiB(ramTotal);
                ramMetric.Ratio = ramTotal > 0 ? Math.Max(0, Math.Min(1, ramUsed / ramTotal)) : 0;
            }
        }

        private void StartBackgroundCacheWarmup()
        {
            string warmRoot = root;
            string warmModel = selectedModelPath;
            Task.Run(delegate
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(warmModel))
                    {
                        BasaltModelInspector.Inspect(warmModel);
                    }
                    if (!string.IsNullOrWhiteSpace(warmRoot))
                    {
                        SetupWizardForm.ScanModels(warmRoot);
                        foreach (string name in SetupWizardForm.ContextConfigs)
                        {
                            string cfg = Path.Combine(warmRoot, name);
                            if (File.Exists(cfg))
                            {
                                string ignored;
                                LauncherConfig.IsUsableConfig(cfg, out ignored);
                            }
                        }
                    }
                }
                catch
                {
                }
            });
        }

        public ControlForm()
        {
            launcherDir = LauncherStorage.LauncherDirectory;
            prefsPath = LauncherStorage.PrefsWritePath;
            pathsPath = LauncherStorage.PathsWritePath;
            root = ResolveBasaltRoot();
            LoadPreferences();
            LoadAutoStopPreference();
            Text = "Basalt 控制台";
#if BASALT_GPU_SIMULATION
            Text = "Basalt 控制台 · GPU 模拟测试";
#endif
            ClientSize = new Size(800, 500);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = true;
            BackColor = Color.FromArgb(12, 16, 22);
            ForeColor = Color.FromArgb(235, 239, 244);
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            var logoBox = new PictureBox();
            logoBox.Location = new Point(25, 9);
            logoBox.Size = new Size(66, 66);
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
            titleLabel.Location = new Point(104, 7);
            titleLabel.Size = new Size(470, 36);
            titleLabel.Font = new Font("Microsoft YaHei UI", 18.5F, FontStyle.Bold, GraphicsUnit.Point);
            titleLabel.ForeColor = Color.FromArgb(246, 248, 251);
            titleLabel.BackColor = Color.Transparent;
            titleLabel.Text = "Basalt 控制台";
#if BASALT_GPU_SIMULATION
            titleLabel.Text = "Basalt 控制台 · GPU 模拟";
#endif
            Controls.Add(titleLabel);

            historyTip = new ToolTip();
            historyButton = new HistoryIconButton();
            historyButton.Location = new Point(180, 11);
            historyButton.Size = new Size(28, 28);
            historyButton.AccessibleName = UiLanguage.T("运行记录", "Run history");
            historyButton.TabStop = true;
            historyButton.Click += delegate { ShowRunHistory(); };
            historyTip.SetToolTip(historyButton, UiLanguage.T("运行记录", "Run history"));
            Controls.Add(historyButton);
            historyButton.BringToFront();

            modelSubtitle = new Label();
            modelSubtitle.AutoSize = false;
            modelSubtitle.Location = new Point(104, 43);
            modelSubtitle.Size = new Size(470, 20);
            modelSubtitle.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular, GraphicsUnit.Point);
            modelSubtitle.ForeColor = Color.FromArgb(136, 148, 162);
            modelSubtitle.BackColor = Color.Transparent;
            modelSubtitle.AutoEllipsis = true;
            modelSubtitle.Text = "Qwen4-35B-A3B   ·   NVFP4   ·   本地推理";
            if (!string.IsNullOrWhiteSpace(selectedModelPath))
            {
                modelSubtitle.Text = ModelSubtitleText();
            }
            Controls.Add(modelSubtitle);

            launcherUpdateNotice = new LinkLabel();
            launcherUpdateNotice.AutoSize = false;
            launcherUpdateNotice.AutoEllipsis = true;
            launcherUpdateNotice.Location = new Point(104, 63);
            launcherUpdateNotice.Size = new Size(470, 16);
            launcherUpdateNotice.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Regular, GraphicsUnit.Point);
            launcherUpdateNotice.ForeColor = Color.FromArgb(201, 161, 96);
            launcherUpdateNotice.LinkColor = Color.FromArgb(240, 166, 58);
            launcherUpdateNotice.ActiveLinkColor = Color.FromArgb(247, 183, 89);
            launcherUpdateNotice.VisitedLinkColor = Color.FromArgb(240, 166, 58);
            launcherUpdateNotice.DisabledLinkColor = Color.FromArgb(146, 158, 172);
            launcherUpdateNotice.LinkBehavior = LinkBehavior.AlwaysUnderline;
            launcherUpdateNotice.BackColor = Color.Transparent;
            launcherUpdateNotice.TextAlign = ContentAlignment.MiddleLeft;
            launcherUpdateNotice.Visible = false;
            launcherUpdateNotice.LinkClicked += OnUpdateNoticeLinkClicked;
            Controls.Add(launcherUpdateNotice);

            headerDivider = new Panel();
            headerDivider.Location = new Point(28, 81);
            headerDivider.Size = new Size(744, 1);
            headerDivider.BackColor = Color.FromArgb(36, 45, 56);
            Controls.Add(headerDivider);

            contextChip = new ContextChip();
            contextChip.Location = new Point(596, 9);
            contextChip.Size = new Size(136, 42);
            contextChip.Text = Contexts[selectedContext].Label;
            contextChip.Cursor = Cursors.Hand;
            contextChip.Click += delegate { ShowContextMenu(); };
            Controls.Add(contextChip);



            modelButton = new FlatButton();
            modelButton.Location = new Point(596, 55);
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
            mainCard.Paint += PaintMetricDividers;
            mainCard.Location = new Point(28, 88);
            mainCard.Size = new Size(744, 320);
            mainCard.BackColor = Color.FromArgb(19, 25, 33);
            mainCard.BorderColor = Color.FromArgb(40, 51, 63);
            mainCard.Radius = 16;
            Controls.Add(mainCard);

            statusDot = new StatusDot();
            statusDot.Location = new Point(21, 18);
            statusDot.Size = new Size(20, 20);
            statusDot.DotColor = Color.FromArgb(142, 154, 168);
            mainCard.Controls.Add(statusDot);

            phaseReadout = new PhaseReadout();
            phaseReadout.Location = new Point(48, 5);
            phaseReadout.Size = new Size(688, 46);
            mainCard.Controls.Add(phaseReadout);

            speedTrend = new SpeedTrendPanel();
            speedTrend.Location = new Point(48, 52);
            speedTrend.Size = new Size(688, 52);
            mainCard.Controls.Add(speedTrend);

            detailLabel = new Label();
            detailLabel.AutoSize = false;
            detailLabel.AutoEllipsis = true;
            detailLabel.Location = new Point(48, 106);
            detailLabel.Size = new Size(299, 16);
            detailLabel.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Regular, GraphicsUnit.Point);
            detailLabel.ForeColor = Color.FromArgb(118, 131, 146);
            detailLabel.BackColor = Color.Transparent;
            detailLabel.Text = "正在读取 " + ServerEndpoint.Port + " 状态…";
            mainCard.Controls.Add(detailLabel);

            int prefillLeft = 48 + (int)Math.Round(688 * 280f / 590f) + 16;
            prefillNoteLabel = new Label();
            prefillNoteLabel.AutoSize = false;
            prefillNoteLabel.Location = new Point(prefillLeft, 106);
            prefillNoteLabel.Size = new Size(48 + 688 - prefillLeft, 16);
            prefillNoteLabel.Font = new Font("Microsoft YaHei UI", 7.5F, FontStyle.Regular, GraphicsUnit.Point);
            prefillNoteLabel.ForeColor = Color.FromArgb(128, 140, 153);
            prefillNoteLabel.BackColor = Color.Transparent;
            prefillNoteLabel.TextAlign = ContentAlignment.MiddleLeft;
            prefillNoteLabel.Text = "";
            mainCard.Controls.Add(prefillNoteLabel);
            prefillNoteLabel.BringToFront();

            startupStage = new Label {
                Bounds = new Rectangle(32, 23, 556, 42), Visible = false, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent,
                ForeColor = Color.FromArgb(232, 237, 243), UseMnemonic = false,
                Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold)
            };
            startupPercent = new Label {
                Bounds = new Rectangle(588, 23, 124, 42), Visible = false,
                TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent,
                ForeColor = Color.FromArgb(240, 188, 113),
                Font = new Font("Segoe UI", 19F, FontStyle.Bold)
            };
            mainCard.Controls.Add(startupStage);
            mainCard.Controls.Add(startupPercent);
            startupProgress = new StartupProgressBar();
            startupProgress.Location = new Point(32, 78);
            startupProgress.Size = new Size(680, 10);
            startupProgress.Visible = false;
            mainCard.Controls.Add(startupProgress);

            mainCardDivider = new Panel();
            mainCardDivider.Location = new Point(24, 124);
            mainCardDivider.Size = new Size(696, 1);
            mainCardDivider.BackColor = Color.FromArgb(34, 44, 55);
            mainCard.Controls.Add(mainCardDivider);

            cpuMetric = new MetricTile("CPU 占用", "CPU");
            cpuMetric.ShowRatio = false;
            cpuMetric.ShowSparkline = true;
            cpuMetric.SparkMax = 100;
            cpuMetric.Location = new Point(24, 117);
            cpuMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(cpuMetric);

            ramMetric = new MetricTile("内存", "RAM");
            ramMetric.Location = new Point(191, 117);
            ramMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(ramMetric);

            gpuTempMetric = new MetricTile("GPU 温度", "GPU TEMP");
            gpuTempMetric.ShowRatio = false;
            gpuTempMetric.ShowSparkline = true;
            gpuTempMetric.SparkMax = 100;
            gpuTempMetric.Location = new Point(358, 117);
            gpuTempMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(gpuTempMetric);

            backgroundMetric = new MetricTile("上下文占用", "CONTEXT USED");
            backgroundMetric.Location = new Point(525, 117);
            backgroundMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(backgroundMetric);

            gpuMetric = new MetricTile("GPU 占用", "GPU");
            gpuMetric.ShowRatio = false;
            gpuMetric.ShowSparkline = true;
            gpuMetric.SparkMax = 100;
            gpuMetric.Location = new Point(24, 193);
            gpuMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(gpuMetric);

            vramMetric = new MetricTile("显存", "VRAM");
            vramMetric.Location = new Point(191, 193);
            vramMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(vramMetric);

            gpuPowerMetric = new MetricTile("GPU 功耗", "GPU POWER");
            gpuPowerMetric.ShowRatio = false;
            gpuPowerMetric.ShowSparkline = true;
            gpuPowerMetric.SparkMax = 300;
            gpuPowerMetric.Location = new Point(358, 193);
            gpuPowerMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(gpuPowerMetric);

            expertMetric = new MetricTile("专家", "EXPERTS");
            expertMetric.Location = new Point(525, 193);
            expertMetric.Size = new Size(155, 72);
            mainCard.Controls.Add(expertMetric);

            gpuMonitor = new GpuMonitorTile();
            gpuMonitor.Location = new Point(358, 117);
            gpuMonitor.Size = new Size(310, 148);
            gpuMonitor.Visible = false;
            mainCard.Controls.Add(gpuMonitor);

            addressLabel = new Label();
            addressLabel.AutoSize = false;
            addressLabel.Location = new Point(24, 272);
            addressLabel.Size = new Size(440, 16);
            addressLabel.Font = new Font("Microsoft YaHei UI", 7.4F, FontStyle.Regular, GraphicsUnit.Point);
            addressLabel.ForeColor = Color.FromArgb(116, 129, 144);
            addressLabel.BackColor = Color.Transparent;
            addressLabel.Cursor = Cursors.Hand;
            addressLabel.AccessibleRole = AccessibleRole.Link;
            addressLabel.Text = UiLanguage.T(
                ServerEndpoint.ApiBaseUrl + "    ·    关闭窗口不会卸载模型",
                ServerEndpoint.ApiBaseUrl + "    ·    Model stays loaded on close");
            addressLabel.Click += delegate
            {
                try
                {
                    Clipboard.SetText(ServerEndpoint.ApiBaseUrl);
                    footerLabel.Text = UiLanguage.T("已复制 API 地址", "API URL copied");
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    footerLabel.Text = UiLanguage.T("无法复制 API 地址", "Could not copy the API URL");
                }
            };
            mainCard.Controls.Add(addressLabel);

            openWebToggle = new MiniToggle("启动时打开 Web UI");
            openWebToggle.AlignContentRight = true;
            openWebToggle.Location = new Point(480, 262);
            openWebToggle.Size = new Size(136, 24);
            openWebToggle.Checked = openWebOnStart;
            openWebToggle.CheckedChanged += delegate
            {
                if (openWebOnStart == openWebToggle.Checked) return;
                bool previous = openWebOnStart;
                openWebOnStart = openWebToggle.Checked;
                if (busy || !SavePreferences())
                {
                    openWebOnStart = previous;
                    openWebToggle.Checked = previous;
                    if (!busy) UiPrompt.Show(this, UiLanguage.T("无法保存启动偏好，已恢复原设置。",
                        "Could not save startup preferences. The change was reverted."), Text,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            mainCard.Controls.Add(openWebToggle);

            lanShareButton = new FlatButton();
            lanShareButton.Location = new Point(356, 262);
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

            startButton = MakeButton(UiLanguage.T("启动服务", "Start service"), 28, 396, 168, Color.FromArgb(240, 166, 58), Color.FromArgb(27, 20, 9));
            startButton.BorderColor = Color.Transparent;
            startButton.Icon = FlatIcon.Play;
            startButton.Click += async delegate { await ToggleServiceAsync(); };
            Controls.Add(startButton);

            gpuButton = MakeButton("多卡配置", 206, 396, 168, Color.FromArgb(33, 41, 51), Color.FromArgb(229, 235, 241));
            gpuButton.BorderColor = Color.FromArgb(46, 58, 71);
            gpuButton.Icon = FlatIcon.Sliders;
            gpuButton.Click += async delegate { await ShowGpuConfigAsync(); };
            Controls.Add(gpuButton);

            agentButton = MakeButton("Agent 配置", 384, 396, 168, Color.FromArgb(33, 41, 51), Color.FromArgb(229, 235, 241));
            agentButton.BorderColor = Color.FromArgb(46, 58, 71);
            agentButton.Icon = FlatIcon.Sliders;
            agentButton.Click += async delegate { await ShowAgentConfigAsync(); };
            Controls.Add(agentButton);

            openButton = MakeButton("打开 Web UI", 562, 396, 168, Color.FromArgb(33, 41, 51), Color.FromArgb(229, 235, 241));
            openButton.BorderColor = Color.FromArgb(46, 58, 71);
            openButton.Icon = FlatIcon.Globe;
            openButton.Click += delegate { Program.OpenBrowser(); };
            Controls.Add(openButton);

            launcherUpdateButton = MakeButton(LauncherUpdateLabel(), 28, 444, 160, Color.FromArgb(12, 16, 22), Color.FromArgb(146, 158, 172));
            launcherUpdateButton.BorderColor = Color.Transparent;
            launcherUpdateButton.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            launcherUpdateButton.Height = 26;
            launcherUpdateButton.Click += async delegate { await OnLauncherUpdateButtonClickAsync(); };
            Controls.Add(launcherUpdateButton);

            updateButton = MakeButton(BasaltVersionLabel(), 196, 444, 160, Color.FromArgb(12, 16, 22), Color.FromArgb(146, 158, 172));
            updateButton.BorderColor = Color.Transparent;
            updateButton.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            updateButton.Height = 26;
            updateButton.Click += async delegate { await OnUpdateButtonClickAsync(); };
            Controls.Add(updateButton);

            autoStopButton = MakeButton("自动停止服务", 364, 444, 112, Color.FromArgb(12, 16, 22), Color.FromArgb(146, 158, 172));
            autoStopButton.BorderColor = Color.Transparent;
            autoStopButton.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Regular, GraphicsUnit.Point);
            autoStopButton.Height = 26;
            autoStopButton.Click += delegate { ShowAutoStopDialog(); };
            Controls.Add(autoStopButton);
            UpdateAutoStopButton();

            footerLabel = new Label();
            footerLabel.AutoSize = false;
            // Long status lines wrap to a second line instead of being clipped
            // with an ellipsis; the footer row is tall enough for two lines.
            footerLabel.AutoEllipsis = false;
            footerLabel.Location = new Point(484, 440);
            footerLabel.Size = new Size(130, 34);
            footerLabel.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Regular, GraphicsUnit.Point);
            footerLabel.ForeColor = Color.FromArgb(88, 101, 116);
            footerLabel.BackColor = Color.Transparent;
            footerLabel.TextAlign = ContentAlignment.MiddleRight;
            footerLabel.Text = "";
            Controls.Add(footerLabel);
            footerTip = new ToolTip();
            footerTip.SetToolTip(addressLabel, UiLanguage.T(
                "点击复制 API 地址", "Click to copy the API URL"));
            footerTip.SetToolTip(autoStopButton, UiLanguage.T(
                "设置自动停止服务", "Set automatic service stop"));
            footerTip.SetToolTip(launcherUpdateButton, UiLanguage.T(
                "检查控制台更新", "Check for console updates"));
            footerTip.SetToolTip(updateButton, UiLanguage.T(
                "点击手动检查或更新 Basalt 引擎",
                "Click to manually check for or install Basalt updates"));
            footerTip.SetToolTip(launcherUpdateNotice, UiLanguage.T(
                "点击 Basalt 版本号手动检查并更新引擎",
                "Click the Basalt version to check for and install engine updates"));
            footerLabel.TextChanged += delegate
            {
                footerExpiresUtc = DateTime.UtcNow.AddSeconds(8);
                footerTip.SetToolTip(footerLabel, footerLabel.Text);
            };

            setupButton = MakeButton("配置向导", 622, 444, 110, Color.FromArgb(12, 16, 22), Color.FromArgb(201, 161, 96));
            setupButton.BorderColor = Color.Transparent;
            setupButton.Font = new Font("Microsoft YaHei UI", 7.5F, FontStyle.Regular, GraphicsUnit.Point);
            setupButton.Height = 26;
            setupButton.Icon = FlatIcon.Sliders;
            setupButton.Click += async delegate { await ShowSetupWizardAsync(); };
            Controls.Add(setupButton);

            pollTimer = new System.Windows.Forms.Timer();
            // Match the web UI's cadence: about one refreshed frame a second.
            // The guard below keeps a slow read from overlapping the next tick.
            pollTimer.Interval = 1000;
            pollTimer.Tick += async delegate
            {
                if (initialRefreshComplete && !checkingModels && !setupOpen && !busy &&
                    DateTime.UtcNow >= nextModelCheckUtc)
                    CheckCatalogOnTimer();
                if (!busy && !refreshing)
                {
                    if (!string.IsNullOrEmpty(footerLabel.Text) && DateTime.UtcNow >= footerExpiresUtc)
                        footerLabel.Text = "";
                    await RefreshAsync(false);
                    await CheckAutoStopAsync();
                }
            };
            pollTimer.Start();
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (allowImmediateClose)
                {
                    InvalidateEngineRecoveryContext();
                    return;
                }
                if (launcherUpdateInProgress || updateInProgress)
                {
                    e.Cancel = true;
                    if (!updateCancelAllowed)
                    {
                        // Installing or swapping files: closing now would leave a
                        // half applied update, so the window stays open.
                        return;
                    }
                    DialogResult stop = UiPrompt.Show(this,
                        "更新正在下载。关闭窗口会停止本次更新，已下载的临时文件会被删除。\n\n" +
                        "是否停止更新并退出？",
                        "Basalt 控制台 · 停止更新",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);
                    if (stop != DialogResult.Yes)
                    {
                        return;
                    }
                    InvalidateEngineRecoveryContext();
                    closeAfterUpdateCancel = true;
                    footerLabel.Text = "正在停止更新…";
                    footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                    return;
                }
                // Do not dispose the form while an async start/stop or update
                // is still using its controls and child process handle.
                if (busy || setupOpen)
                {
                    e.Cancel = true;
                    return;
                }
                InvalidateEngineRecoveryContext();
            };

            TrayHost.CanPromptCloseChoice = delegate
            {
                return !busy && !setupOpen && !gpuDialogOpen &&
                    !updateInProgress && !launcherUpdateInProgress;
            };
            SyncButtonBackgrounds(this);
            UpdateContextSelection();
            ApplyLanguage();
            SetInitializingState();
            // Prime GetSystemTimes baseline so the very first telemetry poll
            // populates CPU % together with RAM and GPU instead of lagging one poll.
            if (startupPrefetchTask == null) ReadLocalCpuPercent();
            Shown += async delegate
            {
                string storageNotice = LauncherStorage.ConsumeStartupNotice();
                if (!string.IsNullOrWhiteSpace(storageNotice))
                {
                    UiPrompt.Show(this, storageNotice, "数据目录",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                try
                {
                    bool startupHealthy = !prefsLoadFailed;
                    if (contextPreferenceNeedsSave)
                    {
                        contextPreferenceNeedsSave = false;
                        if (!SavePreferences())
                        {
                            startupHealthy = false;
                            footerLabel.Text = UiLanguage.T("无法保存校正后的上下文偏好。",
                                "Could not save the corrected context preference.");
                        }
                    }
                    if (NeedsSetup())
                    {
                        await ShowSetupWizardAsync();
                        if (NeedsSetup()) startupHealthy = false;
                    }
                    // The overlay is optional and independent of the service;
                    // create it after the first-run wizard so it cannot cover
                    // the setup dialog on a fresh install.
                    PerformanceOverlayForm.SetAnchor(this);
                    // Keep the initializing frame coherent: apply the first
                    // status refresh and local metrics together instead of
                    // letting a separate metrics task fill only some tiles
                    // before the service state arrives.
                    Task versionTask = RefreshLocalBasaltVersionAsync();
                    initialRefreshTask = StartupRefreshOverride != null
                        ? StartupRefreshOverride()
                        : RefreshAsync(true);
                    await initialRefreshTask;
                    // The overlay can now reuse the first complete metrics sample
                    // instead of briefly reporting an offline service.
                    if (!IsDisposed && !Disposing) PerformanceOverlayForm.ApplyPreference();
                    await versionTask;
                    // Only confirm cleanup after configuration reads, optional
                    // wizard completion and the first refresh all succeeded.
                    if (startupHealthy && !prefsLoadFailed && !NeedsSetup() &&
                        !IsDisposed && !Disposing)
                    {
                        LauncherStorage.ConfirmFirstRunHealthy();
                    }
                }
                catch (Exception ex)
                {
                    try
                    {
                        if (footerLabel != null && !footerLabel.IsDisposed)
                        {
                            footerLabel.Text = UiLanguage.T(
                                "初始化未完成，本次不会清理旧版数据；请查看运行日志。",
                                "Startup did not complete; legacy data was not cleaned this time.");
                        }
                    }
                    catch
                    {
                    }
                    try
                    {
                        DiagnosticsLog.Warn(DiagnosticsArea.Startup, "控制台初始化", "启动异常",
                            ex.Message, ex.ToString());
                    }
                    catch
                    {
                    }
                }
                finally
                {
                    initialRefreshComplete = true;
                }
                StartBackgroundCacheWarmup();
                await CheckForUpdatesAsync(false);
                await CheckLauncherUpdateAsync(false);
            };
        }

        protected override void WndProc(ref Message message)
        {
            const int WmSysCommand = 0x0112;
            const int ScMinimize = 0xF020;
            if (message.Msg == WmSysCommand &&
                (message.WParam.ToInt64() & 0xFFF0) == ScMinimize &&
                WindowState != FormWindowState.Minimized)
            {
                // ScaledForm disables DWM transitions to avoid a fade-in on
                // open. Re-enable them for this window just before minimizing
                // so Windows can play its native collapse-to-taskbar motion.
                UiMotion.EnableWindowTransitions(Handle);
            }
            base.WndProc(ref message);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            mainLayoutReady = true;
            ApplyResponsiveLayout();
            TryApplyStartupPrefetch();
            if (startButton != null) ActiveControl = startButton;
            // The size the window opens at is the user's minimum size. It can
            // grow freely, but cannot be dragged smaller than this snapshot.
            if (MinimumSize != Size) MinimumSize = Size;
        }

        protected override void OnUiScaleApplied()
        {
            base.OnUiScaleApplied();
            // Zoom changes rebuild the window at a new scale; re-pin the
            // minimum to that size instead of the previous (larger) one.
            if (mainLayoutReady)
            {
                MinimumSize = Size;
            }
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
            int extraHeight = Math.Max(0, ClientSize.Height - Px(500));
            int left = Px(28);
            int contentWidth = clientWidth - left - Px(28);

            SuspendLayout();
            mainCard.SuspendLayout();
            try
            {

            // Header: the context chip stays pinned to the right while the
            // title column absorbs the extra width.
            int contextX = clientWidth - Px(28) - Px(136);
            contextChip.SetBounds(contextX, Px(9), Px(136), Px(42));
            modelButton.SetBounds(contextX, Px(55), Px(136), Px(21));
            int titleWidth = Math.Max(Px(180), contextX - Px(104) - Px(16));
            titleLabel.SetBounds(Px(104), Px(7), titleWidth, Px(36));
            // C-D layout: the history icon follows the actual rendered title
            // width instead of a fixed offset, and never collides with the
            // context chip on the right at 125/150/200% DPI.
            int titleTextWidth = 0;
            try
            {
                titleTextWidth = TextRenderer.MeasureText(titleLabel.Text, titleLabel.Font).Width;
            }
            catch
            {
                titleTextWidth = Px(160);
            }
            int historySize = Math.Max(Px(28), 28);
            int historyX = Math.Min(contextX - historySize - Px(8),
                Px(104) + titleTextWidth + Px(8));
            historyX = Math.Max(Px(104), historyX);
            historyButton.SetBounds(historyX, Px(11), historySize, historySize);
            historyButton.BringToFront();
            modelSubtitle.SetBounds(Px(104), Px(43), titleWidth, Px(20));
            launcherUpdateNotice.SetBounds(Px(104), Px(63), titleWidth, Px(16));
            headerDivider.SetBounds(left, Px(81), contentWidth, Px(1));

            // Main card grows in both directions. The extra baseline height
            // enriches the speed trend plot while window resize height goes to
            // the metric rows.
            int cardWidth = contentWidth;
            int cardHeight = Px(320) + extraHeight;
            mainCard.SetBounds(left, Px(88), cardWidth, cardHeight);
            int innerLeft = Px(24);
            int innerWidth = cardWidth - Px(48);
            mainCardDivider.SetBounds(innerLeft, Px(124), innerWidth, Px(1));

            statusDot.SetBounds(Px(21), Px(18), Px(20), Px(20));
            int readoutWidth = Math.Max(Px(200), cardWidth - Px(56));
            phaseReadout.SetBounds(Px(48), Px(5), readoutWidth, Px(46));
            speedTrend.SetBounds(Px(48), Px(52), readoutWidth, Px(52));
            int prefillLeft = Px(48) +
                (int)Math.Round(readoutWidth * 280f / 590f) + Px(16);
            detailLabel.SetBounds(Px(48), Px(106),
                Math.Max(Px(80), prefillLeft - Px(48) - Px(8)), Px(16));
            startupStage.SetBounds(Px(32), Px(23), cardWidth - Px(188), Px(42));
            startupPercent.SetBounds(cardWidth - Px(156), Px(23), Px(124), Px(42));
            startupProgress.SetBounds(Px(32), Px(78), cardWidth - Px(64), Px(10));
            prefillNoteLabel.SetBounds(prefillLeft, Px(106),
                Math.Max(Px(40), Px(48) + readoutWidth - prefillLeft), Px(16));

            int metricGap = Px(12);
            int metricWidth = Math.Max(Px(80), (innerWidth - metricGap * 3) / 4);
            int metricHeight = Px(76) + extraHeight / 2;
            int rowOne = Px(127);
            int rowTwo = rowOne + metricHeight + Px(7);
            SetMetricBounds(cpuMetric, innerLeft, rowOne, metricWidth, metricHeight);
            SetMetricBounds(ramMetric, innerLeft + metricWidth + metricGap, rowOne, metricWidth, metricHeight);
            if (dualGpuView)
            {
                SetMetricBounds(backgroundMetric, innerLeft, rowTwo, metricWidth, metricHeight);
                SetMetricBounds(expertMetric, innerLeft + metricWidth + metricGap, rowTwo, metricWidth, metricHeight);
                SetMetricBounds(gpuMonitor, innerLeft + (metricWidth + metricGap) * 2, rowOne,
                    metricWidth * 2 + metricGap, metricHeight * 2 + Px(7));
            }
            else
            {
                SetMetricBounds(gpuTempMetric, innerLeft + (metricWidth + metricGap) * 2, rowOne,
                    metricWidth, metricHeight);
                SetMetricBounds(backgroundMetric, innerLeft + (metricWidth + metricGap) * 3, rowOne,
                    metricWidth, metricHeight);
                SetMetricBounds(gpuMetric, innerLeft, rowTwo, metricWidth, metricHeight);
                SetMetricBounds(vramMetric, innerLeft + metricWidth + metricGap, rowTwo,
                    metricWidth, metricHeight);
                SetMetricBounds(gpuPowerMetric, innerLeft + (metricWidth + metricGap) * 2, rowTwo,
                    metricWidth, metricHeight);
                SetMetricBounds(expertMetric, innerLeft + (metricWidth + metricGap) * 3, rowTwo,
                    metricWidth, metricHeight);
            }
            // Leave the combined GPU monitor intact on the right in multi-GPU mode.
            int rule = Math.Max(1, Px(1));
            int stride = metricWidth + metricGap;
            int split = innerLeft + 2 * stride - metricGap / 2;
            int right = dualGpuView ? split - metricGap / 2 : innerLeft + 4 * stride - metricGap;
            metricDividers[0] = new Rectangle(innerLeft, (rowOne + metricHeight + rowTwo - rule) / 2,
                right - innerLeft, rule);
            for (int col = 1; col <= 3; col++)
            {
                int x = innerLeft + col * stride - (metricGap + rule) / 2;
                for (int row = 0; row < 2; row++)
                {
                    int y = (row == 0 ? rowOne : rowTwo) + Px(7);
                    metricDividers[2 * col - 1 + row] = dualGpuView && col >= 2
                        ? Rectangle.Empty : new Rectangle(x, y, rule, metricHeight - Px(14));
                }
            }
            mainCard.Invalidate();
            gpuMonitor.Visible = dualGpuView;
            gpuTempMetric.Visible = !dualGpuView;
            gpuMetric.Visible = !dualGpuView;
            gpuPowerMetric.Visible = !dualGpuView;
            vramMetric.Visible = !dualGpuView;

            int lanWidth = Px(104);
            int webWidth = Px(136);
            int footerRightInset = Px(24);
            int webX = cardWidth - footerRightInset - webWidth;
            // Align the LAN card's right edge with the third card in the
            // second metric row (GPU power in the normal single-GPU view).
            int thirdMetricRight = innerLeft + (metricWidth + metricGap) * 2 + metricWidth;
            int lanX = thirdMetricRight - lanWidth;

            addressLabel.SetBounds(innerLeft, cardHeight - Px(23),
                Math.Max(Px(140), lanX - Px(8) - innerLeft),
                Px(15));
            lanShareButton.SetBounds(lanX, cardHeight - Px(27),
                lanWidth, Px(22));
            openWebToggle.SetBounds(webX, cardHeight - Px(27),
                webWidth, Px(22));

            // Action row and footer stay anchored to the bottom edge.
            int actionY = Px(418) + extraHeight;
            int actionGap = Px(10);
            int actionWidth = Math.Max(Px(100), (contentWidth - actionGap * 3) / 4);
            startButton.SetBounds(left, actionY, actionWidth, Px(36));
            gpuButton.SetBounds(left + actionWidth + actionGap, actionY, actionWidth, Px(36));
            agentButton.SetBounds(left + (actionWidth + actionGap) * 2, actionY, actionWidth, Px(36));
            openButton.SetBounds(left + (actionWidth + actionGap) * 3, actionY, actionWidth, Px(36));

            int footerY = Px(462) + extraHeight;
            launcherUpdateButton.SetBounds(left, footerY, Px(160), Px(26));
            updateButton.SetBounds(Px(196), footerY, Px(160), Px(26));
            autoStopButton.SetBounds(Px(364), footerY, Px(112), Px(26));
            int setupX = clientWidth - Px(28) - Px(110);
            setupButton.SetBounds(setupX, footerY, Px(110), Px(26));
            footerLabel.SetBounds(Px(484), footerY - Px(4),
                Math.Max(Px(20), setupX - Px(8) - Px(484)), Px(34));
            }
            finally
            {
                mainCard.ResumeLayout(false);
                ResumeLayout(false);
            }
        }

        private void PaintMetricDividers(object sender, PaintEventArgs e)
        {
            using (var ink = new SolidBrush(UiTheme.IsLight
                ? Color.FromArgb(203, 212, 223) : Color.FromArgb(56, 66, 79)))
            {
                foreach (Rectangle line in metricDividers)
                    if (line.IntersectsWith(e.ClipRectangle)) e.Graphics.FillRectangle(ink, line);
            }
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
            bool known = running && lanServiceStateKnown;
            bool effective = known && lanServiceShareEnabled;
            bool pending = lanShareEnabled &&
                (!known || lanServiceShareEnabled != lanShareEnabled);
            lanShareButton.Text = effective
                ? (pending
                    ? UiLanguage.T("局域网共享 · 开（待应用）", "LAN share · on (pending)")
                    : UiLanguage.T("局域网共享 · 开", "LAN share · on"))
                : (pending
                    ? UiLanguage.T("局域网共享 · 待生效", "LAN share · pending")
                    : UiLanguage.T("局域网共享", "LAN share"));
            lanShareButton.ForeColor = effective || pending
                ? Color.FromArgb(240, 166, 58)
                : Color.FromArgb(166, 178, 191);
            lanShareButton.Invalidate();
        }

        private bool NeedsSetup()
        {
            if (!RuntimeLayout.IsRoot(root))
            {
                return true;
            }
            try
            {
                if (!File.Exists(RuntimeEnvironment.Python(root)) || !RuntimeLayout.HasServer(root) ||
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

        private bool HasBasaltListener()
        {
            bool wasRunning = false;
            if (PortOpen())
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
            return wasRunning;
        }

        private void ShowServiceRestart(bool restoring)
        {
            SetBusy(restoring ? UiLanguage.T("正在恢复原服务", "Restoring service")
                : UiLanguage.T("正在重启 Basalt 服务", "Restarting Basalt"));
            ApplyServiceButton(false, false, restoring ? UiLanguage.T("恢复中…", "Restoring…")
                : UiLanguage.T("重启中…", "Restarting…"));
            restartPrefix = restoring ? UiLanguage.T("正在恢复服务 · ", "Restoring · ")
                : UiLanguage.T("服务重启中 · ", "Restarting · ");
            footerLabel.Text = restartFooter = restoring ? UiLanguage.T("正在恢复原配置", "Restoring settings")
                : UiLanguage.T("正在应用新配置", "Applying settings");
            footerLabel.ForeColor = Color.FromArgb(240, 166, 58);
        }

        private async Task ApplyWizardAsync(SetupWizardForm wizard, string newRoot, bool restart)
        {
            if (restart && !wizard.HasModel) return;
            string oldRoot = root, oldPath = selectedModelPath, oldAlias = selectedModelAlias;
            int oldContext = selectedContext;
            var snapshots = CapturePresetSnapshots(newRoot);
            snapshots.Add(CaptureFile(pathsPath));
            snapshots.Add(CaptureFile(LauncherStorage.PrefsWritePath));

            SetOperationBusy(true);
            try
            {
                if (restart)
                {
                    ShowServiceRestart(false);
                    if (!await StopServerInternalAsync())
                    {
                        SetError("无法停止当前服务，本次修改未保存。");
                        FailureDialog.ShowNotice(this, UiLanguage.T("无法应用配置", "Cannot apply setup"),
                            "", "无法停止当前服务，本次修改未保存。",
                            DiagnosticsLog.LauncherLogPath(root),
                            UiLanguage.T("请先手动停止正在运行的服务后再试。", "Stop the running service manually and retry."));
                        return;
                    }
                    running = loaded = false;
                }

                string failure;
                try
                {
                    wizard.ApplyConfiguration();
                    ApplyWizardSelection(wizard, newRoot, restart);
                    if (!restart) return;
                    BasaltModelInfo wizardInfo = ContextPresets.Inspect(selectedModelPath);
                    ModelValidationResult wizardCheck = ModelValidation.Describe(wizardInfo, root,
                        selectedModelPath, ValidationEngineVersion(), ValidationEngineChannel());
                    if (!wizardCheck.Usable)
                    {
                        throw new IOException(wizardCheck.Cause +
                            (wizardCheck.Advice.Count > 0 ? " " + wizardCheck.Advice[0] : ""));
                    }
                    string reason;
                    if (!LauncherConfig.IsUsableConfig(Path.Combine(root, Contexts[selectedContext].Config), out reason))
                        throw new IOException("配置文件不可用：" + reason);
                    StartupOutcome wizardOutcome = await StartServerInternalAsync();
                    if (wizardOutcome == StartupOutcome.Ready)
                    {
                        if (openWebOnStart) Program.OpenBrowserDeferred();
                        return;
                    }
                    if (wizardOutcome == StartupOutcome.Cancelled)
                    {
                        bool cleanupFailed = lastStartupCleanupFailed;
                        root = oldRoot;
                        InvalidateEngineRecoveryContext();
                        selectedContext = oldContext;
                        ApplyModelSelection(oldPath, oldAlias);
                        UpdateContextSelection();
                        string cancelRestoreError;
                        bool restorable = RestorePresetSnapshots(snapshots, out cancelRestoreError);
                        if (cleanupFailed)
                        {
                            running = PortOpen(ServerEndpoint.Port, 150);
                            SetError(UiLanguage.T(
                                "已取消启动，但本次服务未能完全清理，可能仍在运行；未自动恢复旧配置服务，请手动停止后重试。",
                                "Start cancelled, but this attempt could not be fully cleaned up and may still be running; the old service was not started automatically. Stop it manually and retry."));
                            return;
                        }
                        bool oldReady = false;
                        if (restorable && restart)
                        {
                            ShowServiceRestart(true);
                            try { oldReady = await StartServerInternalAsync(true, false) == StartupOutcome.Ready; }
                            catch (Exception ex) { cancelRestoreError = ex.Message; }
                        }
                        if (restart && !oldReady)
                        {
                            SetStopped();
                            SetError(UiLanguage.T("已取消新配置启动，但原服务恢复失败，请检查日志。",
                                "New start cancelled, but the previous service could not be restored; check the log."));
                            return;
                        }
                        footerLabel.Text = UiLanguage.T("已取消应用新配置，已恢复原配置。",
                            "New setup cancelled; previous settings restored.");
                        footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                        return;
                    }
                    failure = "新配置启动失败";
                }
                catch (Exception ex) { failure = ex.Message; }

                root = oldRoot;
                InvalidateEngineRecoveryContext();
                selectedContext = oldContext;
                ApplyModelSelection(oldPath, oldAlias);
                UpdateContextSelection();
                string error;
                bool restored = RestorePresetSnapshots(snapshots, out error);
                if (restored && restart)
                {
                    ShowServiceRestart(true);
                    try { restored = await StartServerInternalAsync(true, false) == StartupOutcome.Ready; }
                    catch (Exception ex) { restored = false; error = ex.Message; }
                }
                if (!restored && restart)
                {
                    SetStopped();
                    footerLabel.Text = UiLanguage.T("恢复失败，请检查日志", "Recovery failed");
                    footerLabel.ForeColor = Color.FromArgb(219, 132, 132);
                }
                FailureDialog.ShowNotice(this, UiLanguage.T("应用配置失败", "Failed to apply configuration"), "",
                    failure + "\n" + (restored
                        ? (restart ? "已恢复原配置并重新启动服务。" : "已恢复原配置。")
                        : "未能完整恢复，请检查配置和运行日志。" + error),
                    DiagnosticsLog.LauncherLogPath(root),
                    UiLanguage.T("点“查看日志”核对保存或重启阶段的异常记录。", "Open the run log to inspect the failure details."));
            }
            finally
            {
                SetOperationBusy(false);
                SetContextButtonsEnabled(true);
            }
        }

        private void ApplyWizardSelection(SetupWizardForm wizard, string newRoot, bool restart)
        {
            bool sameRoot = string.Equals(
                Path.GetFullPath(root).TrimEnd('\\'), newRoot.TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase);
            string oldModelsFolder = SetupWizardForm.FindModelsFolder(root, false);
            SaveLauncherRoot(pathsPath, newRoot);
            if (!LauncherStorage.WriteModelsDirectory(wizard.SelectedModelsDir))
            {
                throw new IOException("无法保存模型目录，请检查目录写入权限。");
            }
            string newModelsFolder = SetupWizardForm.FindModelsFolder(newRoot, false);
            bool sameModelsDir = string.Equals(
                LauncherStorage.NormalizeConfiguredDirectory(oldModelsFolder),
                LauncherStorage.NormalizeConfiguredDirectory(newModelsFolder),
                StringComparison.OrdinalIgnoreCase);
            root = newRoot;
            if (!sameRoot)
            {
                InvalidateEngineRecoveryContext();
                localBasaltVersion = null;
                engineChannel = null;
                latestReleaseTag = null;
                basaltUpdateAvailable = false;
                try { EngineCapabilities.Invalidate(root); } catch { }
                GpuInfo.Invalidate();
            }
            else if (wizard.WizardReidentifiedEngine)
            {
                InvalidateEngineRecoveryContext();
                localBasaltVersion = null;
                InvalidateEngineCaches();
                engineChannel = EngineChannelDetector.Detect(root, false);
                if (engineChannel.CompatibleVersion.Length > 0)
                {
                    localBasaltVersion = engineChannel.IsCommunity
                        ? engineChannel.DisplayVersion
                        : "v" + engineChannel.CompatibleVersion.TrimStart('v', 'V');
                }
            }
            int previousTier = selectedContext;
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
            else if (sameRoot && sameModelsDir)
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
                ApplyModelSelection(selectedModelPath, selectedModelAlias);
            }
            else
            {
                ApplyModelSelection(null, null);
            }
            var wizardInfo = ContextPresets.Inspect(selectedModelPath);
            selectedContext = sameRoot && YarnSelected(wizardInfo, previousTier)
                ? previousTier : ContextPresets.Correct(wizardInfo, selectedContext);
            liveContextTokens = 0;
            LoadAutoStopPreference();
            if (!SavePreferences()) throw new IOException("无法保存控制台配置，请检查目录写入权限。");

            UpdateContextSelection();
            if (running || (restart && wizard.HasModel)) return;
            SetStopped();
            if (wizard.GeneratedConfigCount > 0)
            {
                footerLabel.Text = "配置完成 · 已生成 " + wizard.GeneratedConfigCount + " 个配置文件";
                footerLabel.ForeColor = Color.FromArgb(78, 211, 154);
            }
            else if (!wizard.HasModel)
            {
                footerLabel.Text = "已保存目录 · 请放入模型后重开向导";
                footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
            }
            else
            {
                footerLabel.Text = UiLanguage.T("配置完成 · 可以启动服务",
                    "Setup complete · ready to start");
                footerLabel.ForeColor = Color.FromArgb(78, 211, 154);
            }
        }

        private async Task ShowSetupWizardAsync()
        {
            if (busy || setupOpen || gpuDialogOpen)
            {
                return;
            }

            setupOpen = true;
            try
            {
                bool langBefore = UiLanguage.English;
                int zoomBefore = UiZoom.Percent;
                using (var wizard = new SetupWizardForm(root, selectedContext,
                    selectedModelPath, selectedModelAlias))
                {
                    DialogResult wizardResult = wizard.ShowDialog(this);
                    // The wizard's settings can change the language, the zoom
                    // level and the close button behavior; apply them only when
                    // they actually changed so closing the wizard stays instant.
                    if (UiLanguage.English != langBefore) ApplyLanguage();
                    if (UiZoom.Percent != zoomBefore) RefreshUiScale();
                    if (wizardResult != DialogResult.OK)
                    {
                        return;
                    }

                    string newRoot = wizard.SelectedRoot;
                    if (string.IsNullOrWhiteSpace(newRoot))
                    {
                        return;
                    }
                    newRoot = Path.GetFullPath(newRoot);

                    if (!initialRefreshComplete && initialRefreshTask != null) await initialRefreshTask;
                    bool change = !string.Equals(Path.GetFullPath(root).TrimEnd('\\'),
                        newRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
                        (selectedContext != wizard.SelectedContextIndex &&
                            !YarnSelected(ContextPresets.Inspect(selectedModelPath), selectedContext)) ||
                        !string.Equals(selectedModelPath, wizard.SelectedModelPath, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(selectedModelAlias ?? "", wizard.SelectedModelAlias ?? "",
                            StringComparison.OrdinalIgnoreCase);
                    // A timed-out metrics poll can clear running while Basalt still owns the port.
                    bool needsRestart = change || wizard.TuningChanged;
                    bool listenerFound = needsRestart && !running && await Task.Run(() => HasBasaltListener());
                    bool restart = needsRestart && (running || listenerFound);
                    if (restart) TrayHost.RestoreIfBackground();
                    if (restart && !wizard.HasModel)
                    {
                        UiPrompt.Show(this, UiLanguage.T(
                            "所选目录没有可用模型，无法重启服务。本次未保存，原服务继续运行。请先添加模型，或停止服务后再切换目录。",
                            "No model is available. Nothing was saved. Add a model or stop the service before changing folders."),
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    if (restart && UiPrompt.Show(this, UiLanguage.T(
                        "保存配置需要重启 Basalt 服务，当前生成中的请求会中断。\n\n是否保存并重启？选择“否”将放弃本次修改。",
                        "Saving requires restarting Basalt and will interrupt active requests.\n\nSave and restart? No discards these changes."),
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

                    await ApplyWizardAsync(wizard, newRoot, restart);
                }
            }
            catch (Exception ex)
            {
                SetError(ex.Message);
                FailureDialog.ShowError(this, UiLanguage.T("配置向导异常", "Setup wizard error"),
                    "", ex, DiagnosticsArea.Config, DiagnosticsLog.LauncherLogPath(root));
            }
            finally
            {
                LoadAutoStopPreference();
                setupOpen = false;
                if (!string.IsNullOrWhiteSpace(root))
                    modelNoticeFolder = SetupWizardForm.FindModelsFolder(root, false);
                nextModelCheckUtc = DateTime.MinValue;
                RefreshUpdateNotice();
                ApplyBasaltVersionLabel();
                if (string.IsNullOrWhiteSpace(localBasaltVersion))
                {
                    Task _ = RefreshLocalBasaltVersionAsync();
                }
                setupButton.Enabled = true;
            }
            try
            {
                await RefreshAsync(false);
            }
            catch
            {
            }
            if (!RuntimeLayout.IsRoot(root))
            {
                footerLabel.Text = "默认目录已设置 · 点“配置向导”";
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

            Color bgTop = UiTheme.IsLight ? UiTheme.WindowBack : Color.FromArgb(11, 15, 21);
            Color bgBottom = UiTheme.IsLight ? Color.FromArgb(218, 225, 232) : Color.FromArgb(16, 22, 30);
            using (var backdrop = new LinearGradientBrush(rect, bgTop, bgBottom, 90f))
            {
                e.Graphics.FillRectangle(backdrop, rect);
            }

            if (UiTheme.IsLight) return;
            // Anchor the reflected amber light to the logo at every zoom level.
            Rectangle halo = new Rectangle(Px(-230), Px(-192), Px(820), Px(420));
            if (!halo.IntersectsWith(e.ClipRectangle)) return;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(halo);
                using (var light = new PathGradientBrush(path))
                {
                    light.CenterColor = Color.FromArgb(24, 255, 169, 68);
                    light.SurroundColors = new[] { Color.FromArgb(0, 255, 169, 68) };
                    e.Graphics.FillPath(light, path);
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

        // A legacy 512K preference or a switch from a native 1M model must
        // never enable scaling. Consent belongs to one model, alias and tier.
        private string YarnKeyWithIndex(BasaltModelInfo info, int index, int hashIndex)
        {
            if (string.IsNullOrWhiteSpace(root) || index < 0 || index >= Contexts.Count ||
                ContextPresets.YarnScale(info, Contexts[index].Tokens) == 0) return "";
            return RuntimeEnvironment.HashText(string.Join("\n",
                Path.GetFullPath(root).TrimEnd('\\').ToUpperInvariant(), info.Path.ToUpperInvariant(),
                selectedModelAlias ?? "", info.Name, hashIndex.ToString(CultureInfo.InvariantCulture)));
        }

        private string YarnKey(BasaltModelInfo info, int index)
        {
            return YarnKeyWithIndex(info, index, index);
        }

        // The pre-64K schema hashed the old seven-tier index (128K was 0).
        // Accept that hash once during migration so an existing YaRN consent
        // survives the index shift instead of silently reverting to native.
        private string LegacyYarnKey(BasaltModelInfo info, int index)
        {
            int shift = Contexts.Count - SetupWizardForm.LegacyContextPresetCount;
            return shift > 0 ? YarnKeyWithIndex(info, index, index - shift) : "";
        }

        private bool YarnSelected(BasaltModelInfo info, int index)
        {
            return !string.IsNullOrEmpty(yarnSelection) && yarnSelection == YarnKey(info, index);
        }

        private int CorrectSelectedContext(BasaltModelInfo info)
        {
            return YarnSelected(info, selectedContext)
                ? selectedContext : ContextPresets.Correct(info, selectedContext);
        }

        private long SelectedTokens(BasaltModelInfo info)
        {
            return YarnSelected(info, selectedContext)
                ? Contexts[selectedContext].Tokens : ContextPresets.EffectiveTokens(info, selectedContext);
        }

        private void UpdateContextSelection()
        {
            if (contextChip == null)
            {
                return;
            }
            BasaltModelInfo info = ContextPresets.Inspect(selectedModelPath);
            int corrected = CorrectSelectedContext(info);
            if (corrected != selectedContext)
            {
                selectedContext = corrected;
            }
            contextChip.Yarn = YarnSelected(info, selectedContext);
            contextChip.Text = ContextPresets.ChipText(contextChip.Yarn ? null : info,
                selectedContext, liveContextTokens);
            contextChip.Invalidate();
        }

        internal List<ContextSelectorItem> BuildContextItems(BasaltModelInfo info)
        {
            var items = new List<ContextSelectorItem>();
            bool offerYarn = ContextPresets.SupportsYarn(info) && ContextPresets.EngineSupportsYarn(root);
            foreach (int index in offerYarn ? ContextPresets.AllIndexes() : ContextPresets.Indexes(info))
            {
                items.Add(new ContextSelectorItem(index, ContextPresets.MenuLabel(info, index),
                    Contexts[index].Tokens));
            }
            return items;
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

            BasaltModelInfo info = ContextPresets.Inspect(selectedModelPath);
            if (info == null || !info.Valid)
            {
                footerLabel.Text = UiLanguage.T("请先选择模型，再选择上下文档位。",
                    "Select a model before choosing a context tier.");
                footerLabel.ForeColor = Color.FromArgb(240, 188, 116);
                return;
            }

            int corrected = CorrectSelectedContext(info);
            if (corrected != selectedContext)
            {
                selectedContext = corrected;
                UpdateContextSelection();
            }

            var items = BuildContextItems(info);
            if (items.Count == 0)
            {
                footerLabel.Text = ContextPresets.FooterText(info) +
                    UiLanguage.T("，无法切换档位。", "; switching is unavailable.");
                footerLabel.ForeColor = Color.FromArgb(240, 188, 116);
                return;
            }

            float scale = UiScale.For(contextChip);
            Rectangle working = Screen.FromControl(this).WorkingArea;
            Rectangle host = RectangleToScreen(ClientRectangle);
            Rectangle bounds = Rectangle.Intersect(host, working);
            if (bounds.Width <= 0 || bounds.Height <= 0) bounds = host;
            int gap = (int)Math.Round(8 * scale);
            long currentTokens = SelectedTokens(info);
            string footer = ContextPresets.SupportsYarn(info) && items.Count == Contexts.Count
                ? UiLanguage.T("原生 256K · YaRN 扩展需重启", "Native 256K · YaRN needs restart")
                : ContextPresets.FooterText(info);

            // The selector is anchored under the context chip and must stay
            // inside the main window (and the screen work area). Cap its
            // height up front, then clamp both axes instead of only checking
            // the monitor bounds like a normal screen dropdown.
            Rectangle anchor = contextChip.RectangleToScreen(contextChip.ClientRectangle);
            int maxHeight = ContextPopupMaxHeight(anchor, bounds, gap);
            var popup = new ContextSelectorPopup(
                items, selectedContext, currentTokens, footer,
                scale, contextChip, maxHeight);
            popup.ContextChosen += async delegate(int index)
            {
                await OnContextClickedAsync(index);
            };
            popup.FormClosed += delegate
            {
                if (contextPopup == popup) contextPopup = null;
            };
            contextPopup = popup;

            popup.Location = PlaceContextPopup(anchor, popup.Size, bounds, gap);
            popup.Show(this);
        }

        private int ContextIndexFor(long tokens)
        {
            var info = ContextPresets.Inspect(selectedModelPath);
            int index = ContextPresets.IndexForTokens(YarnSelected(info, selectedContext) ? null : info, tokens);
            return index >= 0 ? index : selectedContext;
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
                if (initial && !serviceDiscoveryDone)
                {
                    serviceDiscoveryDone = true;
                    int discovered = await Task.Run(() => DiscoverServicePort());
                    if (discovered > 0)
                    {
                        if (discovered != ServerEndpoint.Port)
                        {
                            int previousPort = ServerEndpoint.Port;
                            ServerEndpoint.Use(discovered);
                            await Task.Run(() => AgentPresets.Retarget(previousPort, discovered));
                            UpdateEndpointText();
                        }
                        SavePreferences();
                    }
                }
                bool portOpen = await Task.Run(() => PortOpen());
                if (busy && !force)
                {
                    return;
                }
                if (!portOpen)
                {
                    bool runtimeStopped = false;
                    // While a start/stop is in flight that flow owns the UI and the
                    // explanation. Flipping the card to "stopped" here used to show
                    // "started, then stopped, then start again" two seconds into a
                    // normal load, which read as a silent failure.
                    if (busy && !force)
                    {
                        return;
                    }
                    // The engine may have died after it had become ready. Confirm
                    // with a second probe so a slow frame cannot fake a crash, then
                    // tell the user why instead of silently flipping to "stopped".
                    if (wasRunning && !busy && !exitReported)
                    {
                        bool stillClosed = await Task.Run(() => !PortOpen());
                        if (stillClosed && !busy)
                        {
                            // AI/debug tooling often stops and replaces the engine
                            // in one go. Give the endpoint a short window to come
                            // back before reporting a stop.
                            bool recovered = false;
                            for (int i = 0; i < 8; i++)
                            {
                                await Task.Delay(250);
                                if (PortOpen())
                                {
                                    recovered = true;
                                    break;
                                }
                            }
                            if (recovered)
                            {
                                // The next timed refresh will pick up the new
                                // process and its metrics. Do not flash "stopped".
                                return;
                            }
                            int exitCode = -1;
                            try
                            {
                                if (serverProcess != null && serverProcess.HasExited)
                                {
                                    exitCode = serverProcess.ExitCode;
                                }
                            }
                            catch
                            {
                            }
                            runtimeStopped = true;
                            // A runtime stop is reported inline, never as a modal
                            // dialog. External AI/debug tools routinely replace
                            // the service; blocking the whole console with an
                            // "unexpected exit" window is not useful and looks
                            // like the user's request failed.
                            RecordRuntimeStop(exitCode);
                        }
                    }
                    running = false;
                    loaded = false;
                    requestBusy = false;
                    lastState = null;
                    lanServiceShareEnabled = false;
                    lanServiceApiKey = null;
                    lanServiceStateKnown = false;
                    // Reuse the fresh prefetch sample captured during OnLoad so
                    // the CPU tile doesn't jump ~67 ms after opening.
                    if (initial && !force && startupPrefetchApplied && !wasRunning)
                    {
                        startupPrefetchApplied = false;
                        return;
                    }
                    // Read local metrics before touching the UI so the stopped
                    // state and its metric tiles enter one frame together.
                    ServerState localSample = await ReadLocalMetricsSampleAsync();
                    UiPaint.Batch(mainCard, delegate
                    {
                        if (wasRunning || !idleMetricsInitialized || restoreUi || !startButton.Enabled)
                        {
                            SetStopped();
                            if (runtimeStopped)
                            {
                                detailLabel.Text = UiLanguage.T(
                                    "已停止 · 服务已退出，详情见运行日志。",
                                    "Stopped · service exited; details are in the run log.");
                                detailLabel.ForeColor = Color.FromArgb(118, 131, 146);
                            }
                        }
                        idleMetricsInitialized = true;
                        ApplyLocalMetrics(localSample);
                    });
                    return;
                }

                ServerState state = await Task.Run(() => FetchState());
                if (busy && !force)
                {
                    return;
                }
                if (state == null)
                {
                    // A failed /metrics poll is a disconnect: no runtime speed
                    // interval may bridge across it.
                    NotifyRunHistoryRuntimeDisconnect();
                    bool owned = await Task.Run(() => HasBasaltListener());
                    if (busy && !force) return;
                    if (owned)
                    {
                        running = true;
                        loaded = false;
                        requestBusy = true;
                        lastState = null;
                        lastServiceActivityUtc = DateTime.UtcNow;
                        HideStartupProgress();
                        ClearMetrics();
                        statusDot.DotColor = Color.FromArgb(240, 166, 58);
                        phaseReadout.SetReadout("—", "—", statusDot.DotColor, Color.Gray, Color.Gray);
                        detailLabel.Text = UiLanguage.T("服务未响应，重试中…",
                            "Service is running but unresponsive. Retrying…");
                        detailLabel.ForeColor = statusDot.DotColor;
                        ApplyServiceButton(true, true, UiLanguage.T("停止服务", "Stop service"));
                        openButton.Enabled = false;
                        gpuButton.Enabled = agentButton.Enabled = setupButton.Enabled = true;
                        SetContextButtonsEnabled(!busy);
                        UpdatePerformanceOverlay(null);
                        return;
                    }
                    running = false;
                    loaded = false;
                    requestBusy = false;
                    lastState = null;
                    ClearActualLanState();
                    // No confirmed Basalt identity. Leave the listener alone.
                    SetStopped();
                    detailLabel.Text = UiLanguage.T(
                        "无法确认服务 · " + ServerEndpoint.Port + " 已占用，启动时会自动换端口。",
                        "Unconfirmed service on port " + ServerEndpoint.Port + ". Starting will use another free port.");
                    return;
                }

                ApplyServerState(state, wasRunning);
            }
            finally
            {
                refreshing = false;
            }
        }

        private void ApplyServerState(ServerState state, bool wasRunning)
        {
            running = true;
            idleMetricsInitialized = false;
            lanServiceStateKnown = true;
            lanServiceShareEnabled = ListeningOnAnyAddress(ServerEndpoint.Port);
            lanServiceApiKey = lanServiceShareEnabled ? lanApiKey : null;
            if (!wasRunning) lastServiceActivityUtc = DateTime.UtcNow;
            modelId = state.ModelId;
            bool completed = lastState != null && lastState.CompletedRequests != state.CompletedRequests;
            if (state.DecodeLive)
            {
                smoothedLiveDecodeTokS = SmoothLiveDecodeRate(
                    smoothedLiveDecodeTokS, smoothedDecodeLive, completed, state.TokS);
                smoothedDecodeLive = true;
                state.DisplayTokS = smoothedLiveDecodeTokS;
            }
            else
            {
                smoothedLiveDecodeTokS = 0;
                smoothedDecodeLive = false;
                state.DisplayTokS = state.LastDecodeTokS;
            }
            lastState = state;
            if (serviceTrace != null && !busy)
                serviceTrace.State(state.Status, state.LiveState, state.Context, state.ContextUsed,
                    state.Queued, state.CompletedRequests, state.Gpus);
            loaded = state.Status == "loaded" && !state.Asleep;
            try { TryCapturePoolWorkerEvidence(state); } catch { }
            try { UpdateRunHistoryFromState(state); } catch { }
            requestBusy = state.LiveState == "reading" || state.LiveState == "generating" || state.Queued > 0;
            if (completed || requestBusy || state.Status == "loading" || state.LiveState == "loading")
            {
                lastServiceActivityUtc = DateTime.UtcNow;
            }

            if (!busy && state.Context > 0)
            {
                liveContextTokens = state.Context;
                int detected = ContextIndexFor(state.Context);
                if (detected != selectedContext)
                {
                    selectedContext = detected;
                    // The service is the authority while it runs. Persist the
                    // observed tier once here; the poll loop does not write on
                    // unchanged values.
                    SavePreferences();
                }
            }

            if (state.Status == "loading")
            {
                SetStatus(UiLanguage.T("模型加载中…", "Loading model…"),
                    Color.FromArgb(240, 166, 58),
                    UiLanguage.T("首次加载通常需要 6–10 秒。",
                        "First load usually takes 6–10 s."),
                    state);
            }
            else if (state.Status == "failed" || state.Status == "error")
            {
                SetStatus(UiLanguage.T("模型加载失败", "Model load failed"), Color.FromArgb(224, 132, 132),
                    ServiceDiagnostics.Bounded(state.LoadError, 160), state);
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

            ApplyServiceButton(true, true, UiLanguage.T("停止服务", "Stop service"));
            UpdateLanShareButton();
            gpuButton.Enabled = true;
            openButton.Enabled = true;
            agentButton.Enabled = true;
            setupButton.Enabled = true;
            SetContextButtonsEnabled(!busy);
            UpdateContextSelection();
        }

        private async Task<ServerState> ReadLocalMetricsSampleAsync()
        {
            return await Task.Run(delegate
            {
                var local = new ServerState();
                local.CpuPercent = ReadLocalCpuPercent();
                ReadLocalGpuMetrics(local);
                return local;
            });
        }

        private void ApplyLocalMetrics(ServerState sample)
        {
            if (sample == null || IsDisposed)
            {
                return;
            }
            UpdateSparkMetric(cpuMetric, sample.CpuPercent, FormatPercent(sample.CpuPercent), 100);
            UpdateGpuMetrics(sample);
            double ramTotal, ramFree;
            if (SystemMemory.TryRead(out ramTotal, out ramFree))
            {
                double ramUsed = Math.Max(0, ramTotal - ramFree);
                sample.RamUsed = ramUsed * 1024d * 1024d;
                sample.RamTotal = ramTotal * 1024d * 1024d;
                ramMetric.Value = SystemMemory.FormatGiB(ramUsed) + " / " +
                    SystemMemory.FormatGiB(ramTotal);
                ramMetric.Ratio = ramTotal > 0 ? Math.Max(0, Math.Min(1, ramUsed / ramTotal)) : 0;
            }
            else
            {
                ramMetric.Value = "—";
                ramMetric.Ratio = 0;
            }
            UpdatePerformanceOverlay(sample);
        }

        internal const double LiveDecodeSmoothingAlpha = 0.8;

        internal static double SmoothLiveDecodeRate(
            double previous, bool wasLive, bool requestBoundary, double current)
        {
            if (current <= 0 || double.IsNaN(current) || double.IsInfinity(current))
                return 0;
            if (!wasLive || previous <= 0 || requestBoundary)
                return current;
            if (Math.Abs(current - previous) > Math.Max(40.0, previous * 0.35))
                return current;
            return previous + (current - previous) * LiveDecodeSmoothingAlpha;
        }

        private static double DisplayedDecodeRate(ServerState state)
        {
            if (state == null) return 0;
            if (!state.DecodeLive) return state.LastDecodeTokS;
            return state.DisplayTokS > 0 ? state.DisplayTokS : state.TokS;
        }

        private void UpdatePerformanceOverlay(ServerState state)
        {
            var snapshot = new PerformanceOverlaySnapshot();
            snapshot.ContextUsed = loaded ? overlayContextUsed : 0;
            snapshot.ContextMax = loaded ? overlayContextMax : 0;
            snapshot.ServiceRunning = running;
            snapshot.Loaded = loaded;
            snapshot.Status = state == null ? "unresponsive" : state.Status;
            if (state != null)
            {
                snapshot.DecodeTokS = DisplayedDecodeRate(state);
                snapshot.DecodeLive = state.DecodeLive;
                snapshot.PrefillTokS = state.PrefillTokS;
                snapshot.PrefillLive = state.PrefillLive;
                snapshot.PrefillAvailable = state.PrefillAvailable;
                snapshot.CpuPercent = state.CpuPercent;
                snapshot.GpuPercent = state.GpuPercent;
                snapshot.GpuTemp = state.GpuTemp;
                snapshot.GpuPower = state.GpuPower;
                snapshot.ModelName = state.ModelId;
                snapshot.RamUsedMib = state.RamUsed / (1024d * 1024d);
                snapshot.RamTotalMib = state.RamTotal / (1024d * 1024d);
                if (state.Gpus != null && state.Gpus.Count > 0)
                {
                    if (state.Gpus.Count == 1 && state.Gpus[0] != null)
                    {
                        snapshot.GpuUsedMib = state.Gpus[0].MemoryUsedMib;
                        snapshot.GpuTotalMib = state.Gpus[0].MemoryTotalMib;
                    }
                    else
                    {
                        double usedSum = 0;
                        double totalSum = 0;
                        foreach (GpuReading gpu in state.Gpus)
                        {
                            if (gpu == null) continue;
                            if (gpu.MemoryUsedMib > 0) usedSum += gpu.MemoryUsedMib;
                            if (gpu.MemoryTotalMib > 0) totalSum += gpu.MemoryTotalMib;
                        }
                        snapshot.GpuUsedMib = usedSum;
                        snapshot.GpuTotalMib = totalSum;
                    }
                }
            }
            PerformanceOverlayForm.UpdateSnapshot(snapshot);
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

        private static readonly object LocalCpuLock = new object();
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
            lock (LocalCpuLock)
            {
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
        }

        private static ulong ToUInt64(NativeFileTime value)
        {
            return ((ulong)value.High << 32) | value.Low;
        }

        private static void ReadLocalGpuMetrics(ServerState state)
        {
            List<GpuReading> gpus = GpuInfo.Read();
            state.Gpus = gpus;
            if (gpus.Count == 0)
            {
                return;
            }
            GpuReading gpu = gpus[0];
            state.GpuPercent = gpu.Utilization;
            state.GpuPower = gpu.Power;
            state.GpuTemp = gpu.Temperature;
            if (gpu.PowerLimit > 0)
            {
                state.GpuPowerLimit = gpu.PowerLimit;
            }
        }

        private void UpdateGpuMetrics(ServerState state)
        {
            List<GpuReading> gpus = state != null ? state.Gpus : null;
            bool dual = gpus != null && gpus.Count >= 2;
            SetDualGpuView(dual);

            if (dual)
            {
                gpuMonitor.UpdateReadings(gpus);
                return;
            }

            GpuReading gpu = gpus != null && gpus.Count > 0 ? gpus[0] : null;
            if (gpu == null)
            {
                gpuMetric.Value = "—";
                gpuMetric.Ratio = 0;
                gpuTempMetric.Value = "—";
                gpuTempMetric.Ratio = 0;
                gpuPowerMetric.Value = "—";
                gpuPowerMetric.Ratio = 0;
                vramMetric.Value = "—";
                vramMetric.Ratio = 0;
                return;
            }

            UpdateSparkMetric(gpuMetric, gpu.Utilization, FormatPercent(gpu.Utilization), 100);
            UpdateSparkMetric(gpuTempMetric, gpu.Temperature, FormatTemp(gpu.Temperature), 100);
            UpdateSparkMetric(gpuPowerMetric, gpu.Power, FormatPower(gpu.Power),
                gpu.PowerLimit > 0 ? gpu.PowerLimit : 300);
            vramMetric.Value = gpu.MemoryTotalMib > 0
                ? GpuInfo.FormatGiB(gpu.MemoryUsedMib) + " / " + GpuInfo.FormatGiB(gpu.MemoryTotalMib)
                : "—";
            vramMetric.Ratio = gpu.MemoryTotalMib > 0
                ? Math.Max(0, Math.Min(1, gpu.MemoryUsedMib / gpu.MemoryTotalMib))
                : 0;
        }

        private void SetDualGpuView(bool dual)
        {
            if (dualGpuView == dual)
            {
                return;
            }
            dualGpuView = dual;
            if (mainLayoutReady && IsHandleCreated)
            {
                ApplyResponsiveLayout();
            }
            Invalidate(true);
        }

        private void SetStatus(string text, Color color, string detail, ServerState state)
        {
            HideStartupProgress();
            TrayHost.Update(this, text);
            statusDot.DotColor = color;
            Color activeGold = Color.FromArgb(246, 183, 89);
            Color idleValue = Color.FromArgb(226, 232, 240);
            Color dimValue = Color.FromArgb(125, 138, 153);
            double decodeTokS = DisplayedDecodeRate(state);
            Color decodeColor = !loaded
                ? dimValue
                : (state.DecodeLive
                    ? activeGold
                    : (state.LastDecodeTokS > 0 ? idleValue : dimValue));
            Color prefillColor = !loaded
                ? dimValue
                : (state.PrefillLive
                    ? activeGold
                    : (state.PrefillAvailable ? idleValue : dimValue));
            Color decodeLabel = !loaded
                ? dimValue
                : (state.DecodeLive ? activeGold : idleValue);
            Color prefillLabel = !loaded
                ? dimValue
                : (state.PrefillLive ? activeGold : idleValue);
            int promptCachePercent = state.LastPromptTokens > 0
                ? (int)Math.Round(100.0 * state.LastPromptReused / state.LastPromptTokens)
                : -1;
            phaseReadout.SetReadout(
                loaded ? FormatRate1(decodeTokS) : "—",
                loaded && state.PrefillAvailable ? FormatRate(state.PrefillTokS) : "—",
                decodeLabel, prefillLabel, decodeColor, prefillColor);
            speedTrend.SetSample(
                decodeTokS,
                state.PrefillAvailable ? state.PrefillTokS : 0,
                loaded,
                state.DecodeLive,
                state.PrefillLive);
            prefillNoteLabel.Text = loaded && state.LastPromptTokens > 0
                ? string.Format(
                    UiLanguage.T("最后提示 {0} token · {1} 秒", "Last prompt {0} tok · {1}s"),
                    state.LastPromptTokens.ToString("N0"),
                    (state.LastPromptMs / 1000.0).ToString("F2"))
                    + (promptCachePercent >= 0
                        ? UiLanguage.T(" · " + promptCachePercent + "% 缓存",
                            " · " + promptCachePercent + "% cached")
                        : "")
                : "";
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
                detailLabel.Text += UiLanguage.T("  ·  端口 " + ServerEndpoint.Port,
                    "  ·  Port " + ServerEndpoint.Port);
            }

            ramMetric.Value = state.RamTotal > 0
                ? FormatGiB(state.RamUsed) + " / " + FormatGiB(state.RamTotal) + "G"
                : "—";
            ramMetric.Ratio = state.RamTotal > 0 ? state.RamUsed / state.RamTotal : 0;
            expertMetric.Value = loaded
                ? state.ExpertSlots.ToString("N0") + " / " + state.ExpertTotal.ToString("N0")
                : "—";
            expertMetric.Ratio = loaded && state.ExpertTotal > 0
                ? (double)state.ExpertSlots / state.ExpertTotal
                : 0;
            long contextMax = state.Context > 0
                ? state.Context
                : SelectedTokens(ContextPresets.Inspect(selectedModelPath));
            long contextUsed = loaded ? Math.Max(0, state.ContextUsed) : 0;
            double contextRatio = contextMax > 0 ? (double)contextUsed / contextMax : 0;
            overlayContextUsed = loaded ? contextUsed : 0;
            overlayContextMax = loaded ? contextMax : 0;
            backgroundMetric.Value = loaded
                ? FormatCompact(contextUsed) + " / " + FormatContextSize(contextMax)
                    + " · " + Math.Round(contextRatio * 100) + "%"
                : "—";
            backgroundMetric.Ratio = loaded ? contextRatio : 0;
            UpdateSparkMetric(cpuMetric, state.CpuPercent, FormatPercent(state.CpuPercent), 100);
            UpdateGpuMetrics(state);
            UpdatePerformanceOverlay(state);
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
            footerLabel.Text = "";
            ApplyServiceButton(false, true, UiLanguage.T("启动服务", "Start service"));
            gpuButton.Enabled = true;
            agentButton.Enabled = true;
            openButton.Enabled = false;
            setupButton.Enabled = true;
            SetContextButtonsEnabled(true);
            UpdateContextSelection();
        }

        private void SetStopped()
        {
            TrayHost.Update(this, UiLanguage.T("已停止", "Stopped"));
            liveContextTokens = 0;
            HideStartupProgress();
            statusDot.DotColor = Color.FromArgb(86, 98, 112);
            phaseReadout.SetReadout("—", "—",
                Color.FromArgb(142, 154, 168),
                Color.FromArgb(125, 138, 153),
                Color.FromArgb(125, 138, 153));
            detailLabel.Text = UiLanguage.T(
                "已停止 · " + ServerEndpoint.Port + " 未监听。",
                "Stopped · " + ServerEndpoint.Port + " is not listening.");
            detailLabel.ForeColor = Color.FromArgb(118, 131, 146);
            ClearMetrics();
            ApplyServiceButton(false, true, UiLanguage.T("启动服务", "Start service"));
            gpuButton.Enabled = true;
            agentButton.Enabled = true;
            setupButton.Enabled = true;
            openButton.Enabled = false;
            SetContextButtonsEnabled(true);
            UpdateContextSelection();
            UpdateLanShareButton();
        }

        private void SetError(string message)
        {
            HideStartupProgress();
            TrayHost.Update(this, message);
            statusDot.DotColor = Color.FromArgb(240, 106, 106);
            phaseReadout.SetReadout("—", "—",
                Color.FromArgb(240, 106, 106),
                Color.FromArgb(125, 138, 153),
                Color.FromArgb(125, 138, 153));
            detailLabel.Text = message;
            if (running)
            {
                // The next metrics poll replaces the detail line.
                footerLabel.Text = message;
                footerLabel.ForeColor = Color.FromArgb(219, 132, 132);
            }
            ClearMetrics();
            detailLabel.ForeColor = Color.FromArgb(219, 132, 132);
            ApplyServiceButton(running, true, running ? UiLanguage.T("停止服务", "Stop service")
                : UiLanguage.T("启动服务", "Start service"));
            gpuButton.Enabled = true;
            agentButton.Enabled = true;
            setupButton.Enabled = true;
            openButton.Enabled = running;
            SetContextButtonsEnabled(true);
            UpdateLanShareButton();
            DiagnosticsLog.Warn(DiagnosticsArea.Ui, "主界面", "状态错误", message, "");
        }

        private string StartupModelLabel()
        {
            if (!string.IsNullOrWhiteSpace(selectedModelAlias)) return selectedModelAlias;
            return string.IsNullOrWhiteSpace(selectedModelPath)
                ? "" : Path.GetFileNameWithoutExtension(selectedModelPath);
        }

        /// <summary>
        /// Centered modal notice: the cause and advice stay on screen and the
        /// user must close the dialog before continuing.
        /// </summary>
        private void ShowStartupFailure(StartupFailure failure)
        {
            if (failure == null || startupDialogOpen) return;
            lastStartupFailure = failure;
            if (StartupFailureHook != null)
            {
                StartupFailureHook(failure);
                return;
            }
            startupDialogOpen = true;
            try
            {
                using (var dialog = new StartupFailureDialog(failure))
                {
                    dialog.LogRequested += delegate { OpenRunLog(dialog); };
                    dialog.ShowDialog(this);
                }
            }
            catch (Exception ex)
            {
                // Never let the notice itself break the recovery path.
                try
                {
                    DiagnosticsLog.Warn(DiagnosticsArea.Ui, "报错弹窗", "显示失败",
                        ex.Message, failure.Detail);
                }
                catch
                {
                }
            }
            finally
            {
                startupDialogOpen = false;
            }
        }

        private void ShowStartupException(Exception error)
        {
            ShowStartupException(error, "启动失败");
        }

        private void ShowStartupException(Exception error, string title)
        {
            StartupFailure failure = StartupFailure.FromException(StartupModelLabel(),
                Contexts[selectedContext].Label, error);
            failure.Title = title;
            RecordStartupFailure(failure);
            ShowStartupFailure(failure);
        }

        /// <summary>
        /// The engine stopped after it had become ready. Keep the reason in the
        /// run log and let the main card explain it inline. A runtime stop is
        /// deliberately not modal: external AI/debug tools replace the service
        /// as part of normal work, and a blocking "unexpected exit" window
        /// makes the whole console look broken.
        /// </summary>
        private void RecordRuntimeStop(int exitCode)
        {
            if (exitReported) return;
            exitReported = true;
            CompleteRunHistory("external_stop", exitCode);
            StartupFailure failure = null;
            try
            {
                failure = StartupFailure.FromLog(root, StartupModelLabel(),
                    Contexts[selectedContext].Label, false, exitCode, startupLogOffset, startupLogStart);
                failure.Title = "服务已停止";
                if (string.IsNullOrWhiteSpace(failure.Cause) ||
                    failure.Cause.StartsWith("引擎启动后立即退出", StringComparison.Ordinal))
                {
                    failure.Cause = exitCode >= 0
                        ? UiLanguage.T("服务运行中停止（" + StartupFailure.ExitCodeText(exitCode) + "）。",
                            "The service stopped while running (" + StartupFailure.ExitCodeText(exitCode) + ").")
                        : UiLanguage.T("服务运行中停止，引擎没有留下错误输出。",
                            "The service stopped while running with no engine error output.");
                }
                // A runtime stop is a warning, not an error: external AI tools
                // replace the service on purpose. Keep the detail for support
                // without turning the run log red.
                string detail = (serviceTrace == null ? "" : serviceTrace.Snapshot() + "\n") +
                    failure.Detail;
                DiagnosticsLog.Warn(DiagnosticsArea.Service, "服务运行", "已停止",
                    failure.Headline + " · " + failure.Cause, detail);
            }
            catch (Exception ex)
            {
                try
                {
                    DiagnosticsLog.Warn(DiagnosticsArea.Service, "服务运行", "已停止",
                        "无法生成停止原因，退出码 " + exitCode + "：" + ex.Message,
                        ex.ToString());
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// Reads the log tail the failed engine left behind, shows the card,
        /// and writes one ERROR entry with the raw lines so the run-log window
        /// keeps the reason after the engine log rotates.
        /// </summary>
        private void ReportStartupFailure(bool timedOut, int exitCode,
            string lastStage = null, TimeSpan? waited = null)
        {
            StartupFailure failure = null;
            try
            {
                failure = StartupFailure.FromLog(root, StartupModelLabel(),
                    Contexts[selectedContext].Label, timedOut, exitCode, startupLogOffset, startupLogStart,
                    lastStage, waited);
                RecordStartupFailure(failure);
                ShowStartupFailure(failure);
            }
            catch (Exception ex)
            {
                try
                {
                    DiagnosticsLog.Warn(DiagnosticsArea.Service, "启动服务", "启动失败",
                        "无法生成失败说明：" + ex.Message, ex.ToString());
                }
                catch
                {
                }
                // Never leave the user with a silent stop: show a plain notice.
                if (failure == null)
                {
                    failure = new StartupFailure
                    {
                        Model = StartupModelLabel(),
                        Context = Contexts[selectedContext].Label,
                        Title = "启动失败",
                        Cause = UiLanguage.T("服务没有启动起来：" + ex.Message,
                            "The service did not start: " + ex.Message)
                    };
                    failure.Advice.Add(UiLanguage.T("点“查看日志”看完整输出",
                        "Open the log for the full output"));
                    failure.Advice.Add(UiLanguage.T("用配置向导的“在线修复”检查运行时",
                        "Check the runtime with the setup wizard"));
                    RecordStartupFailure(failure);
                    ShowStartupFailure(failure);
                }
            }
        }

        /// <summary>
        /// Any failure before the engine is spawned still gets the same
        /// centered notice, so a start never fails silently.
        /// </summary>
        private void FailStart(string title, string cause, params string[] advice)
        {
            SetError(cause);
            var failure = new StartupFailure
            {
                Model = StartupModelLabel(),
                Context = Contexts[selectedContext].Label,
                Title = string.IsNullOrWhiteSpace(title) ? "无法启动" : title,
                Cause = cause ?? ""
            };
            if (advice != null)
            {
                foreach (string line in advice)
                {
                    if (!string.IsNullOrWhiteSpace(line)) failure.Advice.Add(line);
                }
            }
            if (failure.Advice.Count == 0)
            {
                failure.Advice.Add(UiLanguage.T("点“查看日志”看完整输出",
                    "Open the log for the full output"));
            }
            RecordStartupFailure(failure);
            ShowStartupFailure(failure);
        }

        private void ShowModelValidationFailure(ModelValidationResult check, string title)
        {
            if (check == null) return;
            SetError(check.Cause);
            var failure = new StartupFailure
            {
                Model = StartupModelLabel(),
                Context = Contexts[selectedContext].Label,
                Title = string.IsNullOrWhiteSpace(title) ? "模型不可用" : title,
                Cause = string.IsNullOrWhiteSpace(check.Cause) ? "模型文件不可用。" : check.Cause,
                Detail = check.Detail ?? ""
            };
            if (check.Advice != null)
            {
                foreach (string line in check.Advice)
                    if (!string.IsNullOrWhiteSpace(line)) failure.Advice.Add(line);
            }
            if (failure.Advice.Count == 0)
                failure.Advice.Add("重新选择模型文件后再试。");
            RecordStartupFailure(failure);
            ShowStartupFailure(failure);
        }

        private string ValidationEngineVersion()
        {
            string version = localBasaltVersion;
            if (string.IsNullOrWhiteSpace(version))
            {
                try { version = BasaltUpdateChecker.ReadLocalVersion(root); }
                catch { }
            }
            return version;
        }

        private EngineChannelSnapshot ValidationEngineChannel()
        {
            if (string.IsNullOrWhiteSpace(root)) return null;
            EngineChannelSnapshot fresh = EngineChannelDetector.Detect(root, false);
            if (engineChannel != null &&
                string.Equals(engineChannel.Root, fresh.Root, StringComparison.OrdinalIgnoreCase) &&
                fresh.State == EngineChannelState.Confirmed &&
                engineChannel.State == EngineChannelState.Confirmed &&
                fresh.Kind == engineChannel.Kind &&
                engineChannel.Identity != null && fresh.Identity != null &&
                engineChannel.Identity.SameFileIdentity(fresh.Identity))
            {
                return engineChannel;
            }
            // Keep preflight, tuning and launch on the same confirmed static
            // identity as LauncherConfig.DocumentForLaunch; never let a
            // probe-only snapshot diverge across code paths.
            engineChannel = fresh;
            return engineChannel;
        }

        private void InvalidateEngineCaches()
        {
            engineChannel = null;
            EngineCapabilities.Invalidate(root);
            GpuInfo.Invalidate();
        }

        private void ShowConfigFailure(string title, string message)
        {
            StartupFailure failure = StartupFailure.FromConfigProblem(
                StartupModelLabel(), Contexts[selectedContext].Label,
                string.IsNullOrWhiteSpace(title) ? "配置失败" : title, message ?? "");
            SetError(failure.Cause);
            RecordStartupFailure(failure);
            ShowStartupFailure(failure);
        }

        private void ShowLanFailure(Exception startError, string failure, bool started)
        {
            if (startError != null)
            {
                ShowStartupException(startError, "局域网共享失败");
                return;
            }
            if (!started) return; // the failed start already showed its own notice
            var notice = new StartupFailure
            {
                Model = StartupModelLabel(),
                Context = Contexts[selectedContext].Label,
                Title = "局域网共享失败",
                Cause = failure ?? "新共享设置未通过检查。"
            };
            notice.Advice.Add(UiLanguage.T("检查防火墙是否放行该端口",
                "Check the firewall allows this port"));
            notice.Advice.Add(UiLanguage.T("确认客户端密钥与服务端一致",
                "Make sure the client key matches the service"));
            notice.Advice.Add(UiLanguage.T("点“查看日志”看监听与鉴权输出",
                "Open the log for listener and auth output"));
            RecordStartupFailure(notice);
            ShowStartupFailure(notice);
        }

        private void RecordStartupFailure(StartupFailure failure)
        {
            if (failure == null) return;
            try
            {
                bool crash = failure.Title == "服务异常退出";
                bool runtimeStop = failure.Title == "服务已停止";
                bool runtime = crash || runtimeStop;
                string detail = (serviceTrace == null ? "" : serviceTrace.Snapshot() + "\n") + failure.Detail;
                DiagnosticsLog.Record(new DiagnosticsEntry {
                    Level = "ERROR", Area = DiagnosticsArea.Service, OperationId = serviceTrace == null ? null : serviceTrace.Id,
                    Operation = runtime ? "服务运行" : "启动服务",
                    Stage = runtimeStop ? "已停止" : (crash ? "异常退出" : "启动失败"),
                    Message = failure.Headline, Detail = detail, Code = failure.ExitStatus
                });
            }
            catch
            {
            }
        }

        private void OpenRunLog(Form owner)
        {
            try
            {
                LogTableForm.Show(owner, serviceTrace == null ? DiagnosticsLog.LastOperationId : serviceTrace.Id,
                    DiagnosticsLog.LauncherLogPath(root));
            }
            catch (Exception ex)
            {
                SetError("打开运行日志失败：" + ex.Message);
                FailureDialog.ShowError(owner ?? this, UiLanguage.T("打开运行日志失败", "Failed to open log"),
                    DiagnosticsLog.FilePath, ex, DiagnosticsArea.Ui, DiagnosticsLog.LauncherLogPath(root));
            }
        }

        private void SetOperationBusy(bool value)
        {
            busy = value;
            openWebToggle.Enabled = !value;
            autoStopButton.Enabled = !value;
            lanShareButton.Enabled = !value;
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
            detailLabel.Text = text;
            detailLabel.ForeColor = Color.FromArgb(118, 131, 146);
            startButton.Enabled = false;
            gpuButton.Enabled = false;
            agentButton.Enabled = false;
            setupButton.Enabled = false;
            openButton.Enabled = false;
            SetContextButtonsEnabled(false);
        }

        private void ApplyServiceButton(bool serviceRunning, bool enabled, string text)
        {
            if (startButton == null)
            {
                return;
            }
            startButton.Enabled = enabled;
            startButton.Text = text;
            startButton.Icon = serviceRunning ? FlatIcon.Stop : FlatIcon.Play;
            Color normal, hover, pressed, fore, border;
            if (serviceRunning)
            {
                normal = Color.FromArgb(47, 33, 37);
                hover = Color.FromArgb(62, 43, 48);
                pressed = Color.FromArgb(39, 27, 31);
                fore = Color.FromArgb(240, 151, 151);
                border = Color.FromArgb(84, 53, 60);
            }
            else
            {
                normal = Color.FromArgb(240, 166, 58);
                hover = Color.FromArgb(247, 183, 89);
                pressed = Color.FromArgb(219, 148, 46);
                fore = Color.FromArgb(27, 20, 9);
                border = Color.Transparent;
            }
            startButton.AnimatePalette(normal, hover, pressed, fore, border,
                enabled ? UiMotion.PaletteMs : 0);
        }

        private void ClearMetrics()
        {
            overlayContextUsed = 0;
            overlayContextMax = 0;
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
            gpuTempMetric.Value = "—";
            gpuTempMetric.Ratio = 0;
            gpuTempMetric.ClearHistory();
            gpuPowerMetric.Value = "—";
            gpuPowerMetric.Ratio = 0;
            gpuPowerMetric.ClearHistory();
            vramMetric.Value = "—";
            vramMetric.Ratio = 0;
            gpuMonitor.Clear();
            phaseReadout.ClearValues();
            speedTrend.ClearHistory();
            detailLabel.ForeColor = Color.FromArgb(118, 131, 146);
        }

        // Keep the original engine line in the watchdog for diagnostics.
        internal static string StartupStageLabel(string line, double elapsed)
        {
            if (line == "等待服务启动" && elapsed < 2)
                return UiLanguage.T("等待响应", "Waiting for service");
            string stage = (line ?? "").ToLowerInvariant();
            if (stage.Contains("warmup") || stage.Contains("预热"))
                return UiLanguage.T("预热模型", "Warming up");
            if (stage.Contains("compile") || stage.Contains("编译"))
                return UiLanguage.T("编译算子", "Compiling");
            if (stage.Contains("tokenizer") || stage.Contains("分词器"))
                return UiLanguage.T("加载分词器", "Loading tokenizer");
            if (stage.Contains("weights") || stage.Contains("权重"))
                return UiLanguage.T("加载权重", "Loading weights");
            return UiLanguage.T("加载模型", "Loading model");
        }

        private void ShowStartupProgress(double percent, string text)
        {
            if (startupProgress == null)
            {
                return;
            }
            int rounded = (int)Math.Round(Math.Max(0, Math.Min(100, percent)));
            startupStage.Text = (restartPrefix ?? "") + text;
            startupPercent.Text = rounded + "%";
            startupPercent.ForeColor = UiTheme.IsLight ? Color.FromArgb(36, 87, 123) : Color.FromArgb(240, 188, 113);
            detailLabel.Text = startupStage.Text + " · " + startupPercent.Text;
            SetStartupView(true);
            startupProgress.Value = rounded;
            TrayHost.Update(this, detailLabel.Text);
        }

        /// <summary>
        /// Holds the completed 100% startup view briefly so the bar can finish
        /// animating to the end and the frame is actually painted before the
        /// main view replaces it. Without this the 100% state was set and
        /// hidden in the same UI turn, leaving the bar visually stuck near the
        /// end while the percentage already read 100%.
        /// </summary>
        private async Task HoldStartupReadyAsync()
        {
            if (startupProgress == null) return;
            var clock = Stopwatch.StartNew();
            const int minimumVisibleMs = 200;
            const int maximumWaitMs = 900;
            while (clock.ElapsedMilliseconds < maximumWaitMs)
            {
                await Task.Delay(16);
                if (IsDisposed || Disposing || startupProgress == null) return;
                if (clock.ElapsedMilliseconds >= minimumVisibleMs &&
                    startupProgress.IsDisplayComplete)
                {
                    return;
                }
            }
        }

        private void SetStartupView(bool active)
        {
            if (showingStartup == active) return;
            showingStartup = active;
            if (active) PerformanceOverlayForm.ShowStarting();
            else if (!running) UpdatePerformanceOverlay(null);
            UiPaint.Batch(mainCard, delegate
            {
                mainCard.SuspendLayout();
                try
                {
                    statusDot.Visible = phaseReadout.Visible = speedTrend.Visible = !active;
                    detailLabel.Visible = prefillNoteLabel.Visible = !active;
                    startupStage.Visible = startupPercent.Visible = startupProgress.Visible = active;
                }
                finally { mainCard.ResumeLayout(false); }
            });
        }

        private void HideStartupProgress()
        {
            if (startupProgress == null) return;
            SetStartupView(false);
            startupProgress.Value = 0;
            restartPrefix = null;
            if (restartFooter != null && footerLabel.Text == restartFooter) footerLabel.Text = "";
            restartFooter = null;
        }

        internal bool RequestStartupCancel()
        {
            if (!busy) return false;
            StartupAttempt attempt = activeStartupAttempt;
            if (attempt == null || !attempt.RequestCancel()) return false;
            detailLabel.Text = UiLanguage.T("正在取消启动…", "Cancelling start…");
            startupStage.Text = detailLabel.Text;
            detailLabel.ForeColor = Color.FromArgb(240, 166, 58);
            return true;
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

        private string GpuCardsPreferenceText()
        {
            if (gpuCardPreference == null || gpuCardPreference.Count == 0)
            {
                return "";
            }
            var parts = new List<string>();
            foreach (int card in gpuCardPreference)
            {
                if (card >= 0)
                {
                    parts.Add(card.ToString(CultureInfo.InvariantCulture));
                }
            }
            return string.Join(",", parts.ToArray());
        }

        private string GpuCardsUuidPreferenceText()
        {
            if (gpuCardPreference == null || gpuCardPreference.Count == 0)
            {
                return "";
            }
            if (gpuCardUuidPreference != null &&
                gpuCardUuidPreference.Count == gpuCardPreference.Count)
            {
                return JoinUuids(gpuCardUuidPreference);
            }
            var matched = new List<string>();
            List<GpuReading> available = GpuInfo.PeekCached(300000);
            if (available == null)
            {
                available = GpuInfo.Read();
            }
            foreach (int card in gpuCardPreference)
            {
                foreach (GpuReading gpu in available)
                {
                    if (gpu.Index == card && !string.IsNullOrWhiteSpace(gpu.Uuid) &&
                        !matched.Contains(gpu.Uuid))
                    {
                        matched.Add(gpu.Uuid);
                        break;
                    }
                }
            }
            return JoinUuids(matched);
        }

        private static string JoinUuids(IList<string> uuids)
        {
            if (uuids == null || uuids.Count == 0)
            {
                return "";
            }
            var parts = new List<string>();
            foreach (string uuid in uuids)
            {
                if (!string.IsNullOrWhiteSpace(uuid))
                {
                    parts.Add(uuid.Trim());
                }
            }
            return string.Join(",", parts.ToArray());
        }

        /// <summary>
        /// Resolve the saved identity list against the cards visible now. UUIDs
        /// survive a driver renumber or a slot swap; the legacy index list is
        /// only a fallback for preferences written by older builds.
        /// </summary>
        private List<int> ResolveGpuCards(BasaltModelInfo info, IList<GpuReading> known = null,
            GpuDeviceView deviceView = null)
        {
            gpuPreferenceWarning = "";
            List<GpuReading> all = known == null
                ? GpuInfo.Read()
                : new List<GpuReading>(known);
            GpuDeviceView view = deviceView ?? GpuDeviceView.FromEnvironment(all);
            List<GpuReading> available = view.Visible;
            if (available.Count == 0)
            {
                if (view.NoDevices)
                {
                    gpuPreferenceWarning = UiLanguage.T(
                        "当前 CUDA_VISIBLE_DEVICES 看不到任何显卡；请移除 -1 或修正环境变量。",
                        "CUDA_VISIBLE_DEVICES exposes no GPU; remove -1 or fix the environment.");
                }
                return new List<int>();
            }
            EngineChannelSnapshot channel = ValidationEngineChannel();
            int limit = GpuInfo.SelectionLimit(info, channel);
            if (limit <= 0)
            {
                return new List<int>();
            }
            if (channel != null && channel.IsCommunity)
            {
                string noticeZh, noticeEn;
                List<int> scoped = GpuInfo.ReadPreferredCardIndices(available, channel,
                    out noticeZh, out noticeEn);
                if (!string.IsNullOrWhiteSpace(noticeZh))
                {
                    gpuPreferenceWarning = UiLanguage.T(noticeZh, noticeEn);
                }
                if (scoped.Count == 0)
                {
                    return GpuInfo.AutomaticCards(info, available, channel);
                }
                var scopedMatched = new List<GpuReading>();
                foreach (int index in scoped)
                {
                    foreach (GpuReading gpu in available)
                    {
                        if (gpu.Index == index) { scopedMatched.Add(gpu); break; }
                    }
                }
                List<int> scopedResolved = ClampResolvedCards(info, scopedMatched, available, limit, channel);
                if (scopedResolved.Count > 0) return scopedResolved;
                return GpuInfo.AutomaticCards(info, available, channel);
            }

            bool hadUuidPreference = gpuCardUuidPreference != null &&
                gpuCardUuidPreference.Count > 0;
            bool hadIndexPreference = gpuCardPreference != null &&
                gpuCardPreference.Count > 0;
            if (!hadUuidPreference && !hadIndexPreference)
            {
                return GpuInfo.AutomaticCards(info, available, channel);
            }

            var matched = new List<GpuReading>();
            int missing = 0;
            if (hadUuidPreference)
            {
                foreach (string uuid in gpuCardUuidPreference)
                {
                    bool found = false;
                    foreach (GpuReading gpu in available)
                    {
                        if (string.Equals(gpu.Uuid, uuid, StringComparison.OrdinalIgnoreCase))
                        {
                            if (!ContainsReading(matched, gpu.Index))
                            {
                                matched.Add(gpu);
                            }
                            found = true;
                            break;
                        }
                    }
                    if (!found)
                    {
                        missing++;
                    }
                }
            }
            else
            {
                foreach (int wanted in gpuCardPreference)
                {
                    foreach (GpuReading gpu in available)
                    {
                        if (gpu.Index == wanted)
                        {
                            if (!ContainsReading(matched, gpu.Index))
                            {
                                matched.Add(gpu);
                            }
                            break;
                        }
                    }
                }
            }

            if (matched.Count == 0)
            {
                List<int> auto = GpuInfo.AutomaticCards(info, available, channel);
                String fallback = DescribeCards(auto, all);
                gpuPreferenceWarning = missing > 0
                    ? UiLanguage.T(
                        "已保存的显卡未检测到；将自动使用：" + fallback,
                        "The saved GPU is no longer present; using: " + fallback)
                    : UiLanguage.T(
                        "已保存的显卡配置不可用；将自动使用：" + fallback,
                        "The saved GPU selection is unusable; using: " + fallback);
                return auto;
            }

            List<int> resolved = ClampResolvedCards(info, matched, available, limit, channel);
            if (missing > 0)
            {
                gpuPreferenceWarning = UiLanguage.T(
                    "有 " + missing + " 张已保存的显卡未检测到；将使用：" +
                    DescribeCards(resolved, all),
                    missing + " saved GPU(s) are no longer present; using: " +
                    DescribeCards(resolved, all));
            }
            else if (matched.Count > resolved.Count)
            {
                gpuPreferenceWarning = UiLanguage.T(
                    "当前模型最多使用 " + limit + " 张显卡；将使用：" +
                    DescribeCards(resolved, all),
                    "This model uses at most " + limit + " card(s); using: " +
                    DescribeCards(resolved, all));
            }
            return resolved;
        }

        private static bool ContainsReading(IList<GpuReading> rows, int index)
        {
            foreach (GpuReading gpu in rows)
            {
                if (gpu.Index == index) return true;
            }
            return false;
        }

        private static List<int> ClampResolvedCards(BasaltModelInfo info,
            IList<GpuReading> matched, IList<GpuReading> available, int limit,
            EngineChannelSnapshot channel = null)
        {
            var usable = new List<GpuReading>();
            foreach (GpuReading gpu in matched)
            {
                if (GpuInfo.CanBePeer(gpu, info, channel))
                {
                    usable.Add(gpu);
                }
            }
            if (usable.Count == 0)
            {
                return GpuInfo.AutomaticCards(info, available, channel);
            }

            GpuReading main = null;
            for (int i = 0; i < usable.Count; i++)
            {
                if (GpuInfo.CanBeMain(usable[i], channel))
                {
                    main = usable[i];
                    break;
                }
            }
            if (main == null)
            {
                // Every matched card is a peer-only Ada card. The engine
                // preflight has nothing to run on, so do not silently keep a
                // peer-only launch.
                return GpuInfo.AutomaticCards(info, available, channel);
            }

            var ordered = new List<GpuReading>();
            ordered.Add(main);
            foreach (GpuReading gpu in usable)
            {
                if (gpu != main && ordered.Count < limit)
                {
                    ordered.Add(gpu);
                }
            }
            var result = new List<int>();
            foreach (GpuReading gpu in ordered)
            {
                if (result.Count < limit && !result.Contains(gpu.Index))
                {
                    result.Add(gpu.Index);
                }
            }
            return result;
        }

        private static string DescribeCards(IList<int> cards, IList<GpuReading> available)
        {
            if (cards == null || cards.Count == 0)
            {
                return UiLanguage.T("无可用显卡", "no usable GPU");
            }
            var parts = new List<string>();
            foreach (int index in cards)
            {
                string label = "GPU " + index.ToString(CultureInfo.InvariantCulture);
                foreach (GpuReading gpu in available)
                {
                    if (gpu.Index == index)
                    {
                        label = "GPU " + GpuInfo.DisplayNumber(gpu).ToString(
                            CultureInfo.InvariantCulture);
                        break;
                    }
                }
                parts.Add(label);
            }
            return string.Join(" + ", parts.ToArray());
        }

        private async Task ShowGpuConfigAsync()
        {
            if (busy || gpuDialogOpen || setupOpen) return;
            gpuDialogOpen = true;
            try { await EditGpuConfigAsync(); }
            catch (Exception ex)
            {
                SetError("显卡配置失败：" + ex.Message);
                ShowStartupException(ex, "显卡配置失败");
            }
            finally { gpuDialogOpen = false; }
        }

        internal static bool SameGpuSelection(IList<int> current, IList<int> proposed)
        {
            if (current == null || proposed == null || current.Count != proposed.Count) return false;
            for (int i = 0; i < current.Count; i++)
                if (current[i] != proposed[i]) return false;
            return true;
        }

        private async Task EditGpuConfigAsync()
        {
            // Reuse the monitor's recent GPU snapshot and cached model header
            // so opening the dialog happens synchronously without spawning
            // nvidia-smi or disk I/O on the UI thread.
            List<GpuReading> gpus = GpuInfo.PeekCached(5000);
            BasaltModelInfo info = null;
            bool modelCached = string.IsNullOrWhiteSpace(selectedModelPath) ||
                BasaltModelInspector.TryGetCached(selectedModelPath, out info);
            GpuDeviceView view = null;
            if (gpus != null && modelCached)
            {
                view = GpuDeviceView.FromEnvironment(gpus);
            }
            else
            {
                await Task.Yield();
                if (gpus == null)
                {
                    gpus = await Task.Run(delegate
                    {
                        GpuInfo.Invalidate();
                        return GpuInfo.Read();
                    });
                }
                if (IsDisposed || Disposing) return;
                await Task.Run(delegate
                {
                    if (!modelCached) info = BasaltModelInspector.Inspect(selectedModelPath);
                    view = GpuDeviceView.FromEnvironment(gpus);
                });
                if (IsDisposed || Disposing) return;
            }
#if BASALT_GPU_SIMULATION
            // The simulated card has no CUDA identity. Treat the test build as
            // an unrestricted environment so both cards stay selectable.
            view = GpuDeviceView.Create(gpus, "");
#endif
            List<int> current = ResolveGpuCards(info, gpus, view);
            if (current.Count == 0 && !string.IsNullOrWhiteSpace(gpuPreferenceWarning))
            {
                footerLabel.Text = gpuPreferenceWarning;
                footerLabel.ForeColor = Color.FromArgb(240, 166, 58);
                UiPrompt.Show(this, gpuPreferenceWarning,
                    UiLanguage.T("显卡配置不可用", "GPU configuration unavailable"),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else if (!string.IsNullOrWhiteSpace(gpuPreferenceWarning))
            {
                footerLabel.Text = gpuPreferenceWarning;
                footerLabel.ForeColor = Color.FromArgb(240, 166, 58);
                UiPrompt.Show(this, gpuPreferenceWarning,
                    UiLanguage.T("显卡配置已变化", "GPU configuration changed"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            List<int> dialogSelection = current;
#if BASALT_GPU_SIMULATION
            if (gpus.Count >= 2)
            {
                dialogSelection = new List<int> { gpus[0].Index, gpus[1].Index };
            }
#endif
            while (true)
            {
                using (var dialog = new GpuConfigForm(gpus, dialogSelection, info, view, ValidationEngineChannel()))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                    {
                        return;
                    }
#if BASALT_GPU_SIMULATION
                    UiPrompt.Show(this,
                        "GPU 模拟测试模式：角色按钮和布局可以手动操作，但不会写入配置，也不会启动或调用 Basalt 引擎。",
                        "GPU 模拟测试",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
#endif
                    List<int> proposed = dialog.SelectedCards;
                    if (SameGpuSelection(current, proposed) && string.IsNullOrWhiteSpace(gpuPreferenceWarning))
                    {
                        footerLabel.Text = UiLanguage.T("显卡配置未变化", "GPU settings unchanged");
                        footerLabel.ForeColor = Color.FromArgb(126, 139, 153);
                        return;
                    }
                    List<string> proposedUuids = dialog.SelectedUuids;
                    var launchCards = new List<int>();
                    bool mapped = proposed.Count > 0;
                    foreach (int card in proposed)
                    {
                        int ordinal = view.OrdinalOf(card);
                        if (ordinal < 0)
                        {
                            mapped = false;
                            break;
                        }
                        launchCards.Add(ordinal);
                    }
                    if (!mapped)
                    {
                        string unavailable = UiLanguage.T(
                            "所选显卡在当前 CUDA 环境中不可见。请移除 CUDA_VISIBLE_DEVICES=-1，或重新选择可见的卡。",
                            "The selected GPU is not visible in this CUDA environment. Remove CUDA_VISIBLE_DEVICES=-1 or choose a visible card.");
                        UiPrompt.Show(this, unavailable,
                            UiLanguage.T("显卡不可见", "GPU not visible"),
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        dialogSelection = proposed;
                        continue;
                    }

                    if (launchCards.Count >= 2 && GpuInfo.PeerCardLimit(info) >= 2)
                    {
                        // Qwen3.8-27B's nvfp4/k8v5 refuse a second card. Say
                        // why before validating, and let the user keep the
                        // single-card setup instead of a silent KV fallback.
                        string savedKv = null;
                        try
                        {
                            EngineTuning savedTuning = EngineTuning.Load(
                                root, selectedModelPath, selectedModelAlias);
                            if (savedTuning != null) savedKv = savedTuning.Kv;
                        }
                        catch
                        {
                        }
                        if (!string.IsNullOrWhiteSpace(savedKv) &&
                            !BasaltModelInspector.SupportsKvOnSecondCard(info, savedKv))
                        {
                            string fallbackKv = BasaltModelInspector.DefaultKv(info);
                            string conflict = UiLanguage.T(
                                "当前 KV 精度 " + savedKv + " 仅支持单卡，引擎会拒绝第二张卡。\n\n" +
                                "“是”：保留双卡，启动时自动改用 " + fallbackKv +
                                "（保存的精度不变，切回单卡仍生效）。\n" +
                                "“否”：放弃本次修改，继续使用当前单卡配置。",
                                "KV precision " + savedKv + " runs on one card only; the engine refuses a second card.\n\n" +
                                "Yes: keep both cards and launch with " + fallbackKv +
                                " (the saved precision stays for single-card use).\n" +
                                "No: discard the change and keep the current single-card setup.");
                            if (UiPrompt.Show(this, conflict,
                                    UiLanguage.T("KV 精度与双卡冲突", "KV precision conflicts with peer mode"),
                                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                            {
                                return;
                            }
                        }
                    }

                    footerLabel.Text = UiLanguage.T("正在用实际引擎验证显卡组合…",
                        "Validating the GPU combination with the engine…");
                    footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                    Tuple<bool, string> check;
                    SetOperationBusy(true);
                    Enabled = false;
                    try
                    {
                        check = await Task.Run(delegate
                        {
                            try
                            {
                                Dictionary<string, object> launchDoc = LauncherConfig.DocumentForLaunch(
                                    root, Contexts[selectedContext].Config, selectedModelPath,
                                    selectedModelAlias, ServerEndpoint.Port, lanShareEnabled, launchCards,
                                    YarnSelected(info, selectedContext), LaunchPeerReserve(gpus, proposed));
                                string message;
                                bool ready = CheckGpuReady(info, proposed, launchCards, launchDoc, out message);
                                return Tuple.Create(ready, message);
                            }
                            catch (Exception ex)
                            {
                                return Tuple.Create(false, ex.Message);
                            }
                        });
                    }
                    finally
                    {
                        Enabled = true;
                        SetOperationBusy(false);
                    }
                    if (!check.Item1)
                    {
                        string reason = string.IsNullOrWhiteSpace(check.Item2)
                            ? UiLanguage.T("引擎拒绝了这组显卡配置。", "The engine rejected this GPU combination.")
                            : check.Item2;
                        footerLabel.Text = UiLanguage.T("显卡组合未通过验证。",
                            "The GPU combination did not pass validation.");
                        footerLabel.ForeColor = Color.FromArgb(240, 151, 151);
                        ShowStartupException(new InvalidOperationException(reason),
                            UiLanguage.T("显卡配置验证失败", "GPU validation failed"));
                        dialogSelection = proposed;
                        continue;
                    }

                    footerLabel.Text = "";
                    if (running && UiPrompt.Show(this, UiLanguage.T(
                        "保存多卡配置需要重启服务，会中断正在生成的请求。\n\n是否保存并重启？选择“否”将放弃修改。",
                        "Save GPU settings and restart? Active requests will be interrupted. No discards the changes."),
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

                    List<int> previous = gpuCardPreference;
                    List<string> previousUuids = gpuCardUuidPreference;
                    EngineChannelSnapshot cardChannel = ValidationEngineChannel();
                    bool channelScopedCards = cardChannel != null && cardChannel.IsCommunity;
                    await ApplyServiceSettingsAsync("多卡配置", delegate
                    {
                        if (channelScopedCards)
                        {
                            if (!GpuInfo.SavePreferredCardIndices(gpus, proposed, cardChannel))
                            {
                                throw new IOException("无法保存当前渠道的显卡偏好。");
                            }
                        }
                        else
                        {
                            gpuCardPreference = proposed;
                            gpuCardUuidPreference = proposedUuids;
                        }
                    }, delegate
                    {
                        if (!channelScopedCards)
                        {
                            gpuCardPreference = previous;
                            gpuCardUuidPreference = previousUuids;
                        }
                    });
                    return;
                }
            }
        }

        private async Task ToggleServiceAsync()
        {
            if (busy)
            {
                return;
            }
            if (running)
            {
                await StopServiceAsync();
            }
            else
            {
                await StartServiceAsync();
            }
        }

        private async Task StartServiceAsync()
        {
#if BASALT_GPU_SIMULATION
            if (GpuInfo.SimulationMode)
            {
                footerLabel.Text = "GPU 模拟测试：不会启动 Basalt 服务";
                footerLabel.ForeColor = Color.FromArgb(240, 166, 58);
                UiPrompt.Show(this,
                    "当前是 GPU 模拟测试版本。第二张 RTX 5060 Ti 只用于界面验证，不会启动真实服务。",
                    "GPU 模拟测试", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
#endif
            if (busy || running)
            {
                return;
            }

            // The main window is usable immediately, but the first service
            // probe may still be in flight. Let that probe finish before
            // deciding whether Start should create a process.
            if (!initialRefreshComplete && initialRefreshTask != null)
            {
                try
                {
                    await initialRefreshTask;
                }
                catch
                {
                }
                if (running || busy)
                {
                    return;
                }
            }

            if (!File.Exists(RuntimeLayout.Engine(root)))
            {
                FailStart("无法启动", "运行环境不完整，找不到 basalt.exe。",
                    "点右下角“配置向导”，安装或在线修复 Basalt 运行时",
                    "确认 Basalt 目录选择正确");
                return;
            }
            if (!RuntimeLayout.HasServer(root))
            {
                FailStart("无法启动", "运行环境不完整，缺少 serve/server.py 服务入口。",
                    "重新解压 Basalt ZIP，或在“配置向导”里点在线修复",
                    "确认 Basalt 目录选择正确");
                return;
            }
            string python = RuntimeEnvironment.Python(root);
            if (string.IsNullOrWhiteSpace(python) || !File.Exists(python))
            {
                FailStart("无法启动", "运行环境不完整，找不到 Python。",
                    "打开“配置向导”，点“安装 Python 环境”",
                    "装好后重新启动服务");
                return;
            }
            if (string.IsNullOrWhiteSpace(selectedModelPath))
            {
                EnsureModelFallback();
            }
            if (string.IsNullOrWhiteSpace(selectedModelPath))
            {
                FailStart("无法启动", "没有可用模型。",
                    "把 .basalt 模型放进 models 文件夹",
                    "打开“配置向导”选择模型");
                return;
            }

            BasaltModelInfo selectedInfo = ContextPresets.Inspect(selectedModelPath);
            string engineVersion = ValidationEngineVersion();
            ModelValidationResult modelCheck = ModelValidation.Describe(selectedInfo, root,
                selectedModelPath, engineVersion, ValidationEngineChannel());
            if (!modelCheck.Usable)
            {
                ShowModelValidationFailure(modelCheck, "无法启动");
                return;
            }
            selectedContext = CorrectSelectedContext(selectedInfo);
            liveContextTokens = 0;
            UpdateContextSelection();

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
                ShowConfigFailure("配置失败", "配置文件修复失败：" + ex.Message);
                return;
            }
            if (!LauncherConfig.IsUsableConfig(configPath, out configError))
            {
                ShowConfigFailure("配置失败", "启动配置不可用：" + configError);
                return;
            }

            SetOperationBusy(true);
            try
            {
                SetBusy(UiLanguage.T("启动 ", "Starting ") + Contexts[selectedContext].Label);
                startButton.Text = UiLanguage.T("启动中…", "Starting…");
                StartupOutcome outcome = await StartServerInternalAsync();
                if (outcome == StartupOutcome.Cancelled)
                {
                    if (lastStartupCleanupFailed)
                    {
                        SetError(UiLanguage.T(
                            "已取消启动，但本次服务进程或临时文件未能完全清理，服务可能仍在运行；请手动停止服务后重试。",
                            "Start cancelled, but this attempt's process or temporary file could not be fully cleaned up; the service may still be running. Stop it manually and retry."));
                    }
                    else
                    {
                        SetError(UiLanguage.T("已取消启动，服务未运行。", "Start cancelled; the service is not running."));
                    }
                }
                else if (outcome == StartupOutcome.Failed)
                {
                    // Safety net: any start path that came back without a notice
                    // still has to explain itself. lastStartupFailure is set by
                    // the reporting path, so this never double-asks the user.
                    if (lastStartupFailure == null)
                    {
                        try
                        {
                            ReportStartupFailure(false, -1);
                        }
                        catch
                        {
                        }
                    }
                    SetError("启动失败 · 原因与建议见弹窗。");
                }
                else if (openWebOnStart)
                {
                    Program.OpenBrowserDeferred();
                }
            }
            catch (Exception ex)
            {
                ShowStartupException(ex);
                SetError("启动失败：" + ex.Message);
            }
            finally
            {
                activeStartupAttempt = null;
                SetOperationBusy(false);
                SetContextButtonsEnabled(true);
            }
        }

        private bool CheckGpuReady(BasaltModelInfo info, IList<int> physicalCards,
            IList<int> launchCards, Dictionary<string, object> launchDoc, out string message, ServiceDiagnostics trace = null)
        {
            message = null;
            string engine = RuntimeLayout.Engine(root);
            if (!File.Exists(engine))
            {
                message = "缺少 basalt.exe，请先通过配置向导安装或修复 Basalt 运行时。";
                return false;
            }
            if (physicalCards == null || physicalCards.Count == 0 ||
                launchCards == null || launchCards.Count == 0)
            {
                message = "没有可用的显卡。请确认 NVIDIA 驱动正常，或打开“多卡配置”重新选择。";
                return false;
            }
            if (physicalCards.Count != launchCards.Count)
            {
                message = "显卡映射不完整，请重新打开“多卡配置”。";
                return false;
            }
            EngineChannelSnapshot readyChannel = ValidationEngineChannel();
            int allowed = GpuInfo.SelectionLimit(info, readyChannel);
            if (allowed <= 0)
            {
                message = "当前模型无法确定可用的显卡数量，请重新载入模型后再启动。";
                return false;
            }
            if (readyChannel != null && readyChannel.IsCommunity)
            {
                if (physicalCards.Count > 1)
                {
                    message = UiLanguage.T("当前社区渠道未确认副卡支持，只能使用 1 张主卡。",
                        "This community channel has no confirmed peer support; use one main card.");
                    return false;
                }
                GpuReading selectedGpu = null;
                List<GpuReading> liveGpus = GpuInfo.Read();
                foreach (GpuReading gpu in liveGpus)
                {
                    if (gpu != null && gpu.Index == physicalCards[0]) { selectedGpu = gpu; break; }
                }
                if (selectedGpu != null && !GpuInfo.CommunityMainEligible(selectedGpu, readyChannel))
                {
                    message = selectedGpu.ComputeCapability < 0
                        ? UiLanguage.T("所选显卡算力未知，社区渠道不会猜测为兼容主卡；请确认显卡或改选官方渠道。",
                            "The selected GPU capability is unknown; the community channel will not guess compatibility. Use the official channel or a confirmed card.")
                        : UiLanguage.T("所选显卡（sm_" + selectedGpu.ComputeCapability.ToString("0.0",
                            CultureInfo.InvariantCulture) + "）不是已确认的 sm_89，社区渠道拒绝作为主卡。",
                            "The selected GPU (sm_" + selectedGpu.ComputeCapability.ToString("0.0",
                            CultureInfo.InvariantCulture) + ") is not a confirmed sm_89; the community channel refuses it as main card.");
                    return false;
                }
            }
            if (physicalCards.Count > allowed)
            {
                message = "当前模型最多使用 " + allowed +
                    " 张显卡，请重新打开“多卡配置”调整选择。";
                return false;
            }
            if (string.IsNullOrWhiteSpace(selectedModelPath))
            {
                message = "没有可用的模型文件，无法进行 GPU 预检。";
                return false;
            }

            int maxOrdinal = -1;
            for (int i = 0; i < launchCards.Count; i++)
            {
                if (launchCards[i] < 0)
                {
                    message = "显卡编号无效，请重新打开“多卡配置”。";
                    return false;
                }
                maxOrdinal = Math.Max(maxOrdinal, launchCards[i]);
            }

            var argument = new StringBuilder();
            argument.Append("--gpu-plan --model ");
            argument.Append(RuntimeEnvironment.Quote(Path.GetFullPath(selectedModelPath)));
            int flagsStart = argument.Length;
            AppendPlanFlags(argument, launchDoc);
            if (launchDoc == null)
            {
                argument.Append(" --max-context ");
                argument.Append(SelectedTokens(info).ToString(
                    CultureInfo.InvariantCulture));
            }
            argument.Append(" --gpu ");
            for (int i = 0; i < launchCards.Count; i++)
            {
                if (i > 0) argument.Append(",");
                argument.Append(launchCards[i].ToString(CultureInfo.InvariantCulture));
            }
            if (launchCards.Count >= 2)
            {
                argument.Append(" --gpu-mode ").Append(GpuInfo.MultiCardMode(info));
            }

            if (trace != null) trace.Step("GPU 预检", "物理卡=" + string.Join(",", physicalCards) +
                " CUDA序号=" + string.Join(",", launchCards), argument.ToString().Substring(flagsStart));
            try
            {
                var psi = new ProcessStartInfo(engine, argument.ToString())
                {
                    WorkingDirectory = root,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                // Do not overwrite CUDA_VISIBLE_DEVICES here. The service's
                // plan_of runs model_plan in the environment the service
                // inherits; the console must rehearse that same environment.
                // The launch config uses ordinals into this visible view.
                RuntimeEnvironment.SetLibraryPath(psi, RuntimeEnvironment.Python(root));
                using (var process = EngineCapabilities.StartProbe(psi))
                {
                    if (process == null)
                    {
                        message = "无法启动引擎 GPU 预检，请检查 basalt.exe 是否完整。";
                        return false;
                    }
                    // Drain both pipes while the engine runs. An invalid flag
                    // makes basalt print its full help text; waiting before
                    // reading would fill the pipe and look like a timeout.
                    string output = "";
                    string error = "";
                    var outputThread = new Thread(delegate()
                    {
                        try { output = process.StandardOutput.ReadToEnd(); }
                        catch { }
                    });
                    var errorThread = new Thread(delegate()
                    {
                        try { error = process.StandardError.ReadToEnd(); }
                        catch { }
                    });
                    outputThread.IsBackground = true;
                    errorThread.IsBackground = true;
                    outputThread.Start();
                    errorThread.Start();
                    if (!process.WaitForExit(20000))
                    {
                        try { process.Kill(); } catch { }
                        try { outputThread.Join(1000); } catch { }
                        try { errorThread.Join(1000); } catch { }
                        if (trace != null) trace.Step("预检进程", "超时 20000ms",
                            "stdout=" + output + "\nstderr=" + error);
                        message = "GPU 预检超时。请确认显卡驱动正常，且没有其他程序占满显卡。";
                        return false;
                    }
                    outputThread.Join(2000);
                    errorThread.Join(2000);

                    if (trace != null) trace.Step("预检进程", "exit=" + process.ExitCode +
                        " (0x" + process.ExitCode.ToString("X8") + ")", "stdout=" +
                        ServiceDiagnostics.Bounded(output, 4000) + "\nstderr=" + ServiceDiagnostics.Bounded(error, 2400));
                    string detail = (output + " " + error).Trim();
                    if (detail.Length > 900) detail = detail.Substring(0, 900) + "…";
                    string loaderError = EngineCapabilities.LoaderError(process.ExitCode);
                    if (loaderError != null)
                    {
                        message = "引擎 GPU 预检无法启动：" + loaderError;
                        return false;
                    }
                    bool failed = process.ExitCode != 0;
                    string gpuError = "";
                    int visibleCount = -1;
                    IList cards = null;
                    if (!string.IsNullOrWhiteSpace(output))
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
                                gpuError = Convert.ToString(doc.ContainsKey("error")
                                    ? doc["error"] : "");
                                if (!failed && string.IsNullOrWhiteSpace(gpuError) &&
                                    YarnSelected(info, selectedContext) &&
                                    Long(doc, "max_context") != Contexts[selectedContext].Tokens)
                                {
                                    message = UiLanguage.T("GPU 预检返回的窗口与所选 YaRN 档位不一致。",
                                        "GPU plan does not match the selected YaRN context.");
                                    return false;
                                }
                                object count;
                                if (doc.TryGetValue("visible_count", out count))
                                    visibleCount = Convert.ToInt32(count);
                                object cardList;
                                if (doc.TryGetValue("cards", out cardList))
                                    cards = cardList as IList;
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

                    if (string.IsNullOrWhiteSpace(output)) failed = true;
                    string mappingError = "";
                    if (!failed && string.IsNullOrWhiteSpace(gpuError))
                    {
                        if (visibleCount >= 0 && visibleCount <= maxOrdinal)
                        {
                            failed = true;
                            mappingError = UiLanguage.T(
                                "引擎只看到 " + visibleCount + " 张卡，但需要设备序号 " + maxOrdinal + "。",
                                "The engine sees " + visibleCount + " card(s) but needs ordinal " + maxOrdinal + ".");
                        }
                        else if (cards == null || cards.Count < launchCards.Count)
                        {
                            failed = true;
                            mappingError = UiLanguage.T(
                                "引擎返回的显卡计划缺少所选设备。",
                                "The engine plan is missing the selected device.");
                        }
                        else
                        {
                            for (int i = 0; i < launchCards.Count; i++)
                            {
                                int smi = CardSmi(cards[i]);
                                if (smi < 0)
                                {
                                    // Older plans can give a visible ordinal without an nvidia-smi index.
                                    var planned = cards[i] as Dictionary<string, object>;
                                    object visible;
                                    int ordinal;
                                    if (planned != null && planned.TryGetValue("visible", out visible) &&
                                        int.TryParse(Convert.ToString(visible), out ordinal) && ordinal == launchCards[i])
                                        continue;
                                    failed = true;
                                    mappingError = "无法确认所选 GPU 的物理编号，请检查预检日志。";
                                    break;
                                }
                                if (smi != physicalCards[i])
                                {
                                    failed = true;
                                    mappingError = UiLanguage.T(
                                        "设备序号 " + launchCards[i] + " 对应 GPU " + smi +
                                        "，与所选 GPU " + physicalCards[i] + " 不一致。",
                                        "Ordinal " + launchCards[i] + " maps to GPU " + smi +
                                        ", not the selected GPU " + physicalCards[i] + ".");
                                    break;
                                }
                            }
                        }
                    }
                    if (!failed && string.IsNullOrWhiteSpace(gpuError))
                    {
                        return true;
                    }

                    // Device names, flag names and available memory are normal plan fields.
                    // Use the actual failure, never infer an architecture or CUDA error from them.
                    string hint = PlanFailureReason(mappingError, gpuError, error, process.ExitCode);
                    string selected = DescribeCards(physicalCards, GpuInfo.Read());
                    message = "GPU 预检失败：" + hint + "。\n\n" +
                        "将使用：" + selected + "\n" +
                        "请查看预检输出和运行日志。\n\n" +
                        "引擎输出：" + (string.IsNullOrWhiteSpace(detail) ? "（无）" : detail);
                    return false;
                }
            }
            catch (Exception ex)
            {
                message = "GPU 预检失败：" + ex.Message +
                    "\n\n请确认已安装 NVIDIA 显卡驱动；Python 和 CUDA 运行库由配置向导安装。";
                return false;
            }
        }

        internal static string PlanFailureReason(string mapping, string error, string stderr, int code)
        {
            if (!string.IsNullOrWhiteSpace(mapping)) return mapping;
            string reason = !string.IsNullOrWhiteSpace(error) ? error : stderr;
            if (!string.IsNullOrWhiteSpace(reason)) return ServiceDiagnostics.Bounded(reason.Trim(), 240);
            return code == 0 ? "引擎未返回有效的显卡计划" :
                "引擎未提供明确原因（退出码 " + code + "）";
        }

        private static int CardSmi(object card)
        {
            var entry = card as Dictionary<string, object>;
            if (entry == null) return -1;
            object value;
            if (!entry.TryGetValue("smi", out value)) return -1;
            int smi;
            return int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out smi)
                ? smi
                : -1;
        }

        internal static void AppendPlanFlags(StringBuilder argument,
            Dictionary<string, object> launchDoc)
        {
            if (launchDoc == null) return;
            var models = launchDoc.ContainsKey("models") ? launchDoc["models"] as IList : null;
            if (models == null || models.Count == 0) return;
            var selected = models[0] as Dictionary<string, object>;
            if (selected != null)
            {
                AppendPlanFlags(argument, selected, null);
            }
            object engineValue;
            if (launchDoc.TryGetValue("engine", out engineValue))
            {
                var engine = engineValue as Dictionary<string, object>;
                if (engine != null)
                {
                    AppendPlanFlags(argument, engine, selected);
                }
            }
        }

        private static void AppendPlanFlags(StringBuilder argument,
            Dictionary<string, object> values, Dictionary<string, object> shadowed)
        {
            foreach (KeyValuePair<string, object> pair in values)
            {
                string name = pair.Key.Trim().ToLowerInvariant().Replace('_', '-');
                if (!IsPlanFlag(name)) continue;
                if (shadowed != null && shadowed.ContainsKey(pair.Key)) continue;
                object value = pair.Value;
                if (value is bool)
                {
                    if ((bool)value)
                    {
                        argument.Append(" --").Append(name);
                    }
                    continue;
                }
                var list = value as IList;
                if (list != null)
                {
                    foreach (object item in list)
                    {
                        AppendPlanValue(argument, name, item);
                    }
                    continue;
                }
                AppendPlanValue(argument, name, value);
            }
        }

        private static void AppendPlanValue(StringBuilder argument, string name, object value)
        {
            if (value == null) return;
            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(text)) return;
            argument.Append(" --").Append(name).Append(" ");
            argument.Append(RuntimeEnvironment.Quote(text));
        }

        internal static bool IsPlanFlag(string name)
        {
            switch (name)
            {
                case "max-context":
                case "rope-scaling":
                case "rope-scale":
                case "kv":
                case "mmap-experts":
                case "resident-experts":
                case "resident-cpu-experts":
                case "adapt-swaps":
                case "peer-adapt-swaps":
                case "resident-budget-gib":
                case "spec":
                case "suffix-draft":
                case "kv-resident":
                case "prefill":
                case "prefill-cpu-share":
                case "ple-io":
                case "conversation-cache-disk-mib":
                case "ram-reserve-mib":
                // Verified against basalt 0.7.3 --gpu-plan: these launch
                // flags are parsed by the plan stage and shape the memory
                // plan, so the preflight must rehearse them too.
                case "vram-reserve-mib":
                case "peer-reserve-mib":
                case "max-running":
                case "pool-workers":
                case "drafter":
                case "mtp-max-t":
                case "mtp-window":
                case "ple-inflight":
                case "conversation-cache-mib":
                case "conversation-cache-slots":
                case "conversation-cache-min-free-mib":
                    return true;
                // Serve-stage keys stay out: the 0.7.3 plan parser rejects
                // --draft-experts, --vision <value> and --fit-max-tokens
                // (the Python server translates them at start), and the
                // cache dir / identity keys are not engine flags at all.
                default:
                    return false;
            }
        }

private async Task<StartupOutcome> StartServerInternalAsync(
            bool savePreferencesOnReady = true, bool allowCancel = true)
        {
#if BASALT_GPU_SIMULATION
            if (GpuInfo.SimulationMode)
            {
                footerLabel.Text = "GPU 模拟测试：不会启动 Basalt 服务";
                footerLabel.ForeColor = Color.FromArgb(240, 166, 58);
                UiPrompt.Show(this,
                    "当前是 GPU 模拟测试版本。第二张 RTX 5060 Ti 只用于界面验证，不会启动真实服务。",
                    "GPU 模拟测试", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return StartupOutcome.Failed;
            }
#endif
            serviceTrace = new ServiceDiagnostics();
            startupLogStart = null;
            startupLogOffset = LogLength(Path.Combine(root, "launcher_run.log"));
            // The selected preset index and the model's declared limit must
            // agree before the GPU preflight builds its launch document. This
            // is a no-op for a legal choice and never asks for a restart here;
            // callers own any user-visible confirmation.
            BasaltModelInfo contextInfo = ContextPresets.Inspect(selectedModelPath);
            ModelValidationResult modelCheck = ModelValidation.Describe(contextInfo, root,
                selectedModelPath, ValidationEngineVersion(), ValidationEngineChannel());
            if (!modelCheck.Usable)
            {
                ShowModelValidationFailure(modelCheck, "无法启动");
                return StartupOutcome.Failed;
            }
            int correctedContext = CorrectSelectedContext(contextInfo);
            if (correctedContext != selectedContext)
            {
                selectedContext = correctedContext;
                liveContextTokens = 0;
                UpdateContextSelection();
            }

            int previousPort = ServerEndpoint.Port;
            lastStartupFailure = null;
            lastStartupCleanupFailed = false;
            exitReported = false;
            var attempt = new StartupAttempt(allowCancel);
            activeStartupAttempt = attempt;
            attempt.RecordPortBeforeStart(previousPort);
            try
            {
                try
                {
                    string preflightText = UiLanguage.T("检查显卡与模型", "Checking GPU and model");
                    if (contextInfo != null && contextInfo.MetadataTruncated && contextInfo.ContextLength <= 0)
                    {
                        string requested = ContextPresets.Label(contextInfo, selectedContext);
                        preflightText = UiLanguage.T(
                            "模型上限无法验证，正在按 " + requested + " 预检",
                            "Model limit unverified. Checking " + requested);
                    }
                    ShowStartupProgress(6, preflightText);
                    StartupPreflightResult plan;
                    if (StartupPreflightOverride != null)
                    {
                        plan = await StartupPreflightOverride(attempt);
                    }
                    else
                    {
                        plan = await Task.Run(delegate
                        {
                            BasaltModelInfo launchInfo = BasaltModelInspector.Inspect(selectedModelPath);
                            List<GpuReading> all = GpuInfo.Read();
                            serviceTrace.Begin(root, localBasaltVersion, launchInfo, Contexts[selectedContext].Label, all);
                            GpuDeviceView view = GpuDeviceView.FromEnvironment(all);
                            List<int> cards = ResolveGpuCards(launchInfo, all, view);
                            var launchCards = new List<int>();
                            string message = null;
                            bool mapped = cards.Count > 0;
                            foreach (int card in cards)
                            {
                                int ordinal = view.OrdinalOf(card);
                                if (ordinal < 0)
                                {
                                    mapped = false;
                                    break;
                                }
                                launchCards.Add(ordinal);
                            }
                            int peerReserve = LaunchPeerReserve(all, cards);
                            bool ready = false;
                            if (!mapped)
                            {
                                message = view.NoDevices
                                    ? "当前 CUDA_VISIBLE_DEVICES 看不到任何显卡；请移除 -1 或修正环境变量。"
                                    : "所选显卡在当前 CUDA 环境中不可见，请打开“多卡配置”重新选择。";
                            }
                            else if (launchCards.Count == 0)
                            {
                                message = "没有可用的显卡。请打开“多卡配置”重新选择。";
                            }
                            else
                            {
                                try
                                {
                                    Dictionary<string, object> launchDoc = LauncherConfig.DocumentForLaunch(
                                        root, Contexts[selectedContext].Config, selectedModelPath,
                                        selectedModelAlias, ServerEndpoint.Port, lanShareEnabled, launchCards,
                                        YarnSelected(launchInfo, selectedContext), peerReserve, null, cards);
                                    ready = CheckGpuReady(launchInfo, cards, launchCards, launchDoc, out message, serviceTrace);
                                }
                                catch (Exception ex)
                                {
                                    message = "无法生成启动配置：" + ex.Message;
                                }
                            }
                            if (!ready && string.IsNullOrWhiteSpace(message))
                            {
                                message = "GPU 预检失败。";
                            }
                            return new StartupPreflightResult(launchInfo, cards, launchCards,
                                ready, message, peerReserve);
                        });
                    }
                    // Cancellation wins over a simultaneous preflight result,
                    // including a preflight failure, so the user never gets a
                    // failure popup after an accepted cancel.
                    if (TryFinishCancellation(attempt, previousPort, savePreferencesOnReady, null))
                        return StartupOutcome.Cancelled;
                    if (!plan.Ready)
                    {
                        throw new InvalidOperationException(plan.Message);
                    }
                    if (plan.Cards.Count == 0)
                    {
                        throw new InvalidOperationException(
                            "没有可用的显卡。请打开“多卡配置”重新选择。");
                    }
                    if (!string.IsNullOrWhiteSpace(gpuPreferenceWarning))
                    {
                        detailLabel.Text = gpuPreferenceWarning;
                        detailLabel.ForeColor = Color.FromArgb(240, 166, 58);
                    }
                    ShowStartupProgress(20, UiLanguage.T("启动引擎", "Starting engine"));
                    lastServiceActivityUtc = DateTime.UtcNow;
                    for (int launchTry = 0; launchTry < 3; launchTry++)
                    {
                        int startPort = ServerEndpoint.FirstFree(ServerEndpoint.Port);
                        if (startPort == 0)
                        {
                            throw new InvalidOperationException(
                                ServerEndpoint.PoolLabel + "端口都被占用");
                        }
                        if (startPort != ServerEndpoint.Port)
                        {
                            ServerEndpoint.Use(startPort);
                            UpdateEndpointText();
                        }
                        try
                        {
                            if (StartupLaunchOverride != null)
                            {
                                StartupLaunchOverride(attempt, plan, savePreferencesOnReady,
                                    plan.PeerReserve);
                            }
                            else
                            {
                                StartServer(plan.LaunchInfo, plan.LaunchCards, plan.Cards,
                                    savePreferencesOnReady, plan.PeerReserve);
                            }
                            attempt.AttachLaunch(serverProcess, lanKeyFilePath);
                            break;
                        }
                        catch (InvalidOperationException ex)
                        {
                            if (launchTry >= 2 ||
                                ex.Message.IndexOf("已被占用", StringComparison.Ordinal) < 0)
                            {
                                throw;
                            }
                            // Another process took the port between the probe and the
                            // bind. Treat that port as busy and try the next one.
                        }
                    }
                    if (TryFinishCancellation(attempt, previousPort, savePreferencesOnReady, null))
                        return StartupOutcome.Cancelled;
                    // The port is written to the launch config before the process starts.
                    // Remember it only after the service responds, so closing the app
                    // during a failed/slow load cannot strand Agent configs on a new port.
                    ShowStartupProgress(30, UiLanguage.T("等待响应", "Waiting for service"));
                    var startupClock = Stopwatch.StartNew();
                    ServerState state = null;
                    long nextPollMs = 0;
                    int unloadedPolls = 0;
                    long lastLogProbeMs = -900;
                    long lastIoProbeMs = -1000;
                    Task<ServerState> pollTask = null;
                    int serviceRootPid = 0;
                    try
                    {
                        Process owned = attempt.PeekOwnedProcess();
                        serviceRootPid = owned == null ? 0 : owned.Id;
                    }
                    catch { }
                    var watchdog = new StartupWatchdog(0);
                    while (true)
                    {
                        await Task.Delay(200);
                        if (TryFinishCancellation(attempt, previousPort, savePreferencesOnReady, watchdog))
                            return StartupOutcome.Cancelled;
                        serviceTrace.Sample(null);
                        bool exited = false;
                        int exitCode = -1;
                        try
                        {
                            Process owned = attempt.PeekOwnedProcess();
                            exited = owned != null && owned.HasExited;
                            if (exited) exitCode = owned.ExitCode;
                        }
                        catch
                        {
                        }
                        // The wrapper (cmd/python) can outlive the engine, so the
                        // handle alone is not proof of life. The run log is.
                        if (!exited && startupClock.ElapsedMilliseconds - lastLogProbeMs >= 900)
                        {
                            lastLogProbeMs = startupClock.ElapsedMilliseconds;
                            exited = await Task.Run(() => StartupFailure.LogShowsStopped(root, startupLogOffset));
                            if (TryFinishCancellation(attempt, previousPort, savePreferencesOnReady, watchdog))
                                return StartupOutcome.Cancelled;
                        }
                        if (exited)
                        {
                            if (TryFinishCancellation(attempt, previousPort, savePreferencesOnReady, watchdog))
                                return StartupOutcome.Cancelled;
                            attempt.CloseCancelWindow();
                            serviceTrace.Step("启动中断", exitCode == -1 ? "检测到服务停止标记或退出码不可用" : "包装进程已退出",
                                "等待=" + startupClock.ElapsedMilliseconds + "ms");
                            CleanupAttempt(attempt, previousPort, savePreferencesOnReady);
                            ReportStartupFailure(false, exitCode);
                            return StartupOutcome.Failed;
                        }

                        double elapsed = startupClock.Elapsed.TotalSeconds;
                        string progressLog = "";
                        try
                        {
                            progressLog = await Task.Run(() => StartupFailure.ReadAttemptLog(
                                root, startupLogOffset, startupLogStart));
                        }
                        catch
                        {
                        }
                        if (TryFinishCancellation(attempt, previousPort, savePreferencesOnReady, watchdog))
                            return StartupOutcome.Cancelled;
                        long? serviceReadBytes = null;
                        if (serviceRootPid > 0 &&
                            startupClock.ElapsedMilliseconds - lastIoProbeMs >= 1000)
                        {
                            lastIoProbeMs = startupClock.ElapsedMilliseconds;
                            serviceReadBytes = ServiceProcessIo.TryReadTreeReadBytes(serviceRootPid);
                        }
                        bool stillWaiting = watchdog.Observe(elapsed, progressLog, serviceReadBytes);
                        if (!stillWaiting)
                        {
                            if (TryFinishCancellation(attempt, previousPort, savePreferencesOnReady, watchdog))
                                return StartupOutcome.Cancelled;
                            attempt.CloseCancelWindow();
                            bool noProgress = watchdog.Timeout == StartupWatchdog.TimeoutKind.NoProgress;
                            serviceTrace.Step("启动超时",
                                noProgress ? "长时间无真实加载进展" : "达到等待上限（有限延长后）",
                                "最后阶段=" + watchdog.LastStage + " 等待=" +
                                ((int)Math.Round(watchdog.ElapsedSeconds)).ToString(CultureInfo.InvariantCulture) +
                                "秒 延展=" + watchdog.ExtensionsUsed);
                            DiagnosticsLog.Error(DiagnosticsArea.Service, "启动服务", "启动超时",
                                "等待服务就绪超时（" + (int)Math.Round(watchdog.ElapsedSeconds) + " 秒）。",
                                "last stage=" + watchdog.LastStage + "; kind=" + watchdog.Timeout +
                                "; extensions=" + watchdog.ExtensionsUsed + "; events=" + watchdog.ProgressEvents);
                            CleanupAttempt(attempt, previousPort, savePreferencesOnReady);
                            ReportStartupFailure(true, -1, watchdog.LastStage,
                                TimeSpan.FromSeconds(watchdog.ElapsedSeconds));
                            return StartupOutcome.Failed;
                        }
                        if (startupClock.ElapsedMilliseconds >= nextPollMs)
                        {
                            // Poll faster while the model loads: the engine usually
                            // answers /v1/models within a second of becoming ready,
                            // and a 1 s probe cadence used to add up to a second of
                            // dead time after the load itself had already finished.
                            nextPollMs = Math.Max(nextPollMs + 250,
                                startupClock.ElapsedMilliseconds + 50);
                            // One probe in flight at a time. A half-open listener makes
                            // FetchState block for seconds; launching a new one every
                            // tick stacked them up until the pool ran dry, and the log
                            // probe below stopped running — the engine died and the UI
                            // silently fell back to "stopped".
                            if (pollTask != null && pollTask.IsCompleted)
                            {
                                state = pollTask.Status == TaskStatus.RanToCompletion ? pollTask.Result : null;
                                unloadedPolls = state != null && state.Status == "unloaded" ? unloadedPolls + 1 : 0;
                                if (state != null) serviceTrace.State(state.Status, state.LiveState, state.Context,
                                    state.ContextUsed, state.Queued, state.CompletedRequests, state.Gpus);
                                pollTask = null;
                            }
                            if (state != null && (state.Status == "failed" || state.Status == "error" ||
                                (!lazyLaunch && !state.Asleep && unloadedPolls >= 20)))
                            {
                                if (TryFinishCancellation(attempt, previousPort, savePreferencesOnReady, watchdog))
                                    return StartupOutcome.Cancelled;
                                attempt.CloseCancelWindow();
                                serviceTrace.Step("模型加载失败", state.Status, state.LoadError);
                                CleanupAttempt(attempt, previousPort, savePreferencesOnReady);
                                ReportStartupFailure(false, -1);
                                return StartupOutcome.Failed;
                            }
                            if (pollTask == null)
                            {
                                if (StartupFetchStateOverride != null)
                                    pollTask = StartupFetchStateOverride(attempt);
                                else
                                    pollTask = Task.Run(() => FetchState());
                            }
                            if (state != null && IsReadyForLaunch(state.Status, state.Asleep, lazyLaunch))
                            {
                                if (TryFinishCancellation(attempt, previousPort, savePreferencesOnReady, watchdog))
                                    return StartupOutcome.Cancelled;
                                if (YarnSelected(plan.LaunchInfo, selectedContext) &&
                                    state.Context != Contexts[selectedContext].Tokens)
                                {
                                    if (TryFinishCancellation(attempt, previousPort, savePreferencesOnReady, watchdog))
                                        return StartupOutcome.Cancelled;
                                    throw new InvalidOperationException(UiLanguage.T(
                                        "服务返回的上下文与所选 YaRN 档位不一致。",
                                        "The service did not report the selected YaRN context."));
                                }
                                if (StartupReadyRaceHook != null) StartupReadyRaceHook(attempt);
                                if (!attempt.TryBeginCommit())
                                {
                                    if (TryFinishCancellation(attempt, previousPort, savePreferencesOnReady, watchdog))
                                        return StartupOutcome.Cancelled;
                                    throw new InvalidOperationException(UiLanguage.T(
                                        "本次启动已结束，无法提交就绪状态。",
                                        "This start attempt has already ended and cannot commit."));
                                }
                                DeleteAttemptLanKeyFile(attempt);
                                ShowStartupProgress(100, UiLanguage.T("已就绪", "Ready"));
                                await HoldStartupReadyAsync();
                                Process readyProcess = attempt.PeekOwnedProcess();
                                if (readyProcess != null && readyProcess.HasExited)
                                {
                                    int readyExit = -1;
                                    try { readyExit = readyProcess.ExitCode; }
                                    catch { }
                                    CleanupAttempt(attempt, previousPort, savePreferencesOnReady);
                                    ReportStartupFailure(false, readyExit);
                                    return StartupOutcome.Failed;
                                }
                                ApplyServerState(state, false);
                                int readyPort = ServerEndpoint.Port;
                                serviceTrace.Step("服务就绪", "端口 " + readyPort, "status=" + state.Status + " context=" + state.Context);
                                if (readyPort != previousPort)
                                {
                                    await Task.Run(() => AgentPresets.Retarget(previousPort, readyPort));
                                }
                                if (savePreferencesOnReady) SavePreferences();
                                if (!string.IsNullOrWhiteSpace(gpuPreferenceWarning))
                                {
                                    footerLabel.Text = gpuPreferenceWarning;
                                    footerLabel.ForeColor = Color.FromArgb(240, 166, 58);
                                }
                                return StartupOutcome.Ready;
                            }
                        }

                        double percent = 30 + 62 * (1 - Math.Exp(-elapsed / 15.0));
                        string stage = StartupStageLabel(watchdog.LastStage, elapsed);
                        ShowStartupProgress(Math.Min(92, percent), stage);
                    }
                }
                catch
                {
                    if (TryFinishCancellation(attempt, previousPort, savePreferencesOnReady, null))
                        return StartupOutcome.Cancelled;
                    attempt.CloseCancelWindow();
                    CleanupAttempt(attempt, previousPort, savePreferencesOnReady);
                    throw;
                }
            }
            finally
            {
                attempt.Finish();
                if (ReferenceEquals(activeStartupAttempt, attempt))
                {
                    activeStartupAttempt = null;
                }
            }
        }

                internal static bool IsReadyForLaunch(string status, bool asleep, bool lazy)
        {
            return status == "loaded" || (status == "unloaded" && (lazy || asleep));
        }

        private bool RestoreEndpointPort(int previousPort, bool savePreferences = true)
        {
            if (previousPort <= 0 || ServerEndpoint.Port == previousPort)
            {
                return true;
            }
            try
            {
                ServerEndpoint.Use(previousPort);
                UpdateEndpointText();
                if (savePreferences) SavePreferences();
                return ServerEndpoint.Port == previousPort;
            }
            catch
            {
                // Never mask the original startup failure with a UI/prefs error.
                return false;
            }
        }

        private bool TryFinishCancellation(StartupAttempt attempt, int previousPort,
            bool savePreferencesOnReady, StartupWatchdog watchdog)
        {
            if (attempt == null || !attempt.TryAcceptCancel()) return false;
            if (watchdog != null) watchdog.Cancel();
            string waitInfo = watchdog == null ? "" : " 最后阶段=" + watchdog.LastStage + " 等待=" +
                ((int)Math.Round(watchdog.ElapsedSeconds)).ToString(CultureInfo.InvariantCulture) + "秒";
            bool clean = CleanupAttempt(attempt, previousPort, savePreferencesOnReady);
            lastStartupCleanupFailed = !clean;
            lastStartupFailure = null;
            if (clean)
            {
                running = false;
                loaded = false;
                if (serviceTrace != null)
                    serviceTrace.Step("取消启动", "用户点击取消启动", waitInfo.Trim());
                footerLabel.Text = UiLanguage.T("已取消启动，服务未运行。",
                    "Start cancelled; the service is not running.");
                footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                TrayHost.Notify(footerLabel.Text);
            }
            else
            {
                // Never claim the attempt stopped when its process/key could
                // not be cleaned up. Keep the endpoint on the attempt's port so
                // the survivor can still be addressed by Stop service.
                running = PortOpen(ServerEndpoint.Port, 150);
                loaded = false;
                if (serviceTrace != null)
                    serviceTrace.Step("取消启动", "用户点击取消启动但清理未完成", waitInfo.Trim());
                string message = UiLanguage.T(
                    "已取消启动，但本次服务进程或临时文件未能完全清理，服务可能仍在运行；请手动停止服务后重试。",
                    "Start cancelled, but this attempt's process or temporary file could not be fully cleaned up; the service may still be running. Stop it manually and retry.");
                DiagnosticsLog.Warn(DiagnosticsArea.Service, "取消启动", "清理未完成", message, waitInfo.Trim());
                SetError(message);
            }
            return true;
        }

        private bool CleanupAttempt(StartupAttempt attempt, int previousPort,
            bool savePreferencesOnReady)
        {
            bool processStopped = StopAttemptProcess(attempt);
            bool keyCleaned = DeleteAttemptLanKeyFile(attempt);
            bool portRestored = processStopped &&
                RestoreEndpointPort(previousPort, savePreferencesOnReady);
            bool clean = processStopped && keyCleaned && portRestored;
            if (!clean) attempt.MarkCleanupFailed();
            return clean;
        }

        private bool StopAttemptProcess(StartupAttempt attempt)
        {
            if (attempt == null) return true;
            if (StartupProcessCleanupOverride != null)
                return StartupProcessCleanupOverride(attempt);
            Process process = attempt.PeekOwnedProcess();
            if (process == null) return true;
            int startedPort = ServerEndpoint.Port;
            try
            {
                if (!process.HasExited)
                {
                    var psi = new ProcessStartInfo(
                        Path.Combine(Environment.SystemDirectory, "taskkill.exe"),
                        "/F /T /PID " + process.Id)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (var stop = Process.Start(psi))
                    {
                        if (stop == null || !stop.WaitForExit(5000)) return false;
                    }
                }
                for (int i = 0; i < 20; i++)
                {
                    bool exited = false;
                    try { exited = process.HasExited; }
                    catch { }
                    bool portFree = startedPort <= 0 || !PortOpen(startedPort, 150);
                    if (exited && portFree)
                    {
                        attempt.DetachOwnedProcess();
                        if (ReferenceEquals(serverProcess, process)) serverProcess = null;
                        return true;
                    }
                    System.Threading.Thread.Sleep(100);
                }
                return false;
            }
            catch
            {
                try
                {
                    return process.HasExited &&
                        (startedPort <= 0 || !PortOpen(startedPort, 150));
                }
                catch
                {
                    return false;
                }
            }
        }

        private bool DeleteAttemptLanKeyFile(StartupAttempt attempt)
        {
            if (attempt == null) return true;
            string path = attempt.DetachOwnedLanKeyPath();
            if (string.IsNullOrWhiteSpace(path)) return true;
            if (string.Equals(lanKeyFilePath, path, StringComparison.OrdinalIgnoreCase))
                lanKeyFilePath = null;
            try
            {
                if (File.Exists(path)) File.Delete(path);
                return !File.Exists(path);
            }
            catch
            {
                return false;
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
            if (autoStopMinutes <= 0 || !running || busy || setupOpen || refreshing || requestBusy ||
                gpuDialogOpen || lanDialogOpening || agentDialogOpening || modelPickerOpening ||
                !Enabled || OwnedForms.Length > 0 || (ActiveForm != null && ActiveForm != this))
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
            stopReasonHint = "auto_stop";
            await StopServiceAsync();
            stopReasonHint = "manual_stop";
            if (!running)
            {
                footerLabel.Text = UiLanguage.T("已按设置自动停止服务",
                    "Service stopped automatically");
                footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                TrayHost.Notify(footerLabel.Text);
            }
        }

        private void ShowRunHistory()
        {
            using (var dialog = new RunHistoryDialog(
                runHistoryStore,
                () => ServerEndpoint.BaseUrl,
                () => PollingApiKey(),
                FlushLiveHistoryAfterBenchAsync))
                dialog.ShowDialog(this);
        }

        private async Task FlushLiveHistoryAfterBenchAsync()
        {
            try
            {
                ServerState state = await Task.Run(() => FetchState());
                if (state != null && !IsDisposed)
                {
                    UpdateRunHistoryFromState(state);
                }
                RunHistoryRecorder rec;
                lock (runHistoryGate) { rec = runHistoryRecorder; }
                if (rec != null)
                {
                    await Task.Run(() => rec.SaveNow());
                }
            }
            catch { }
        }

        private void OfferRunHistory(RunHistoryRecorder recorder)
        {
            if (recorder == null || !recorder.ManualStopSaved || IsDisposed || Disposing ||
                !Visible || !Enabled || WindowState == FormWindowState.Minimized ||
                TrayHost.Background || RunHistoryReminder.Suppressed) return;

            using (var prompt = new RunHistoryReminder())
            {
                bool open = prompt.ShowDialog(this) == DialogResult.OK;
                if (Disposing || IsDisposed) return;
                if (prompt.DoNotRemind && !RunHistoryReminder.Suppress())
                    footerLabel.Text = UiLanguage.T("未能保存提醒偏好，下次停止服务时仍会提示。",
                        "Could not save your preference. This reminder will appear again.");
                if (open) ShowRunHistory();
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
                var answer = UiPrompt.Show(this,
                    "当前有请求正在生成。停止服务会中断它，继续吗？",
                    "Basalt 控制台", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes)
                {
                    return;
                }
            }

            // Only a user stop from this window may offer the record it just saved.
            RunHistoryRecorder stoppedRun;
            lock (runHistoryGate)
                stoppedRun = stopReasonHint == "manual_stop" ? runHistoryRecorder : null;
            SetOperationBusy(true);
            try
            {
                SetBusy("正在停止服务");
                startButton.Text = UiLanguage.T("停止中…", "Stopping…");
                startButton.Icon = FlatIcon.Stop;
                bool stopped = await StopServerInternalAsync();
                if (!stopped)
                {
                    SetError("停止失败：" + ServerEndpoint.Port + " 仍在监听。");
                    DiagnosticsLog.Warn(DiagnosticsArea.Service, "停止服务", "失败",
                        "端口 " + ServerEndpoint.Port + " 仍在监听", "");
                    return;
                }
                running = false;
                loaded = false;
                requestBusy = false;
                SetStopped();
                DiagnosticsLog.Record(new DiagnosticsEntry { OperationId = serviceTrace == null ? null : serviceTrace.Id,
                    Level = "INFO", Area = DiagnosticsArea.Service, Operation = "停止服务", Stage = "完成",
                    Message = "端口 " + ServerEndpoint.Port });
            }
            finally
            {
                SetOperationBusy(false);
                SetContextButtonsEnabled(true);
            }
            OfferRunHistory(stoppedRun);
        }

        private void ClearActualLanState()
        {
            lanServiceStateKnown = false;
            lanServiceShareEnabled = false;
            lanServiceApiKey = null;
        }

        private async Task<bool> StopServerInternalAsync()
        {
            return await StopServerInternalAsync(stopReasonHint ?? "manual_stop");
        }

        private async Task<bool> StopServerInternalAsync(string reason)
        {
            stopReasonHint = "manual_stop";
            // The key is already in the running server's memory (it is read
            // before the listener binds), so the temporary file is no longer
            // needed on any stop path.
            DeleteLanKeyFile();
            if (!PortOpen())
            {
                DeleteLanKeyFile();
                ClearActualLanState();
                CompleteRunHistory(string.IsNullOrEmpty(reason) ? "manual_stop" : reason, -1);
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
                            if (closed)
                            {
                                DeleteLanKeyFile();
                                ClearActualLanState();
                                CompleteRunHistory(string.IsNullOrEmpty(reason) ? "manual_stop" : reason, -1);
                            }
                            return closed;
                        }
                    }
                }
            }
            catch
            {
                bool closed = !PortOpen();
                if (closed)
                {
                    DeleteLanKeyFile();
                    ClearActualLanState();
                    CompleteRunHistory(string.IsNullOrEmpty(reason) ? "manual_stop" : reason, -1);
                }
                return closed;
            }

            for (int i = 0; i < 30; i++)
            {
                await Task.Delay(200);
                if (!PortOpen())
                {
                    DeleteLanKeyFile();
                    ClearActualLanState();
                    CompleteRunHistory(string.IsNullOrEmpty(reason) ? "manual_stop" : reason, -1);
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

            // The model can change while the popup is open. Re-read it before
            // trusting the index that the popup returns.
            BasaltModelInfo info = ContextPresets.Inspect(selectedModelPath);
            if (info == null || !info.Valid)
            {
                UpdateContextSelection();
                footerLabel.Text = UiLanguage.T("请先选择模型，再选择上下文档位。",
                    "Select a model before choosing a context tier.");
                footerLabel.ForeColor = Color.FromArgb(240, 188, 116);
                return;
            }
            string targetYarn = YarnKey(info, index);
            bool extend = targetYarn.Length > 0;
            if (extend ? !ContextPresets.EngineSupportsYarn(root) : !ContextPresets.IsSelectable(info, index))
            {
                int corrected = CorrectSelectedContext(info);
                selectedContext = corrected;
                UpdateContextSelection();
                footerLabel.Text = ContextPresets.FooterText(info) +
                    UiLanguage.T("；该档位不可选，未更改。",
                        "; that tier is unavailable and was not applied.");
                footerLabel.ForeColor = Color.FromArgb(240, 188, 116);
                return;
            }

            int target = index;
            long currentTokens = SelectedTokens(info);
            long targetTokens = extend ? Contexts[index].Tokens : ContextPresets.EffectiveTokens(info, target);
            if (target == selectedContext && targetTokens == currentTokens)
            {
                UpdateContextSelection();
                return;
            }
            if (target != selectedContext && targetTokens == currentTokens)
            {
                // Two slots can clamp to the same engine value on a smaller
                // model. Correct the slot without repairing files or asking
                // for a restart: the service already runs the same context.
                selectedContext = target;
                UpdateContextSelection();
                footerLabel.Text = UiLanguage.T(
                    "上下文已是 " + ContextPresets.Label(info, target),
                    "Context is already " + ContextPresets.Label(info, target));
                footerLabel.ForeColor = Color.FromArgb(78, 211, 154);
                if (!SavePreferences())
                {
                    footerLabel.Text = UiLanguage.T("无法保存上下文偏好。",
                        "Could not save the context preference.");
                    footerLabel.ForeColor = Color.FromArgb(219, 132, 132);
                }
                return;
            }

            string prompt = ContextPresets.MenuLabel(info, selectedContext) + "  →  " +
                ContextPresets.MenuLabel(info, target);
            if (extend)
            {
                prompt += UiLanguage.T("\n\n原生上限为 256K。扩展会增加内存需求，也可能影响短文本质量。",
                    "\n\nThe native limit is 256K. Extension increases memory use and may affect short prompts.");
                if (targetTokens == 1048576)
                    prompt += UiLanguage.T("\n1M 实验档为 1,048,576 个 token，可能超过发布方的建议长度。",
                        "\nThe experimental 1M tier uses 1,048,576 tokens and may exceed the publisher's recommendation.");
            }
            if (running) prompt += UiLanguage.T("\n\n重启服务会中断当前请求。",
                "\n\nRestarting the service interrupts active requests.");
            if ((running || extend) && UiPrompt.Show(this, prompt + UiLanguage.T("\n\n继续吗？", "\n\nContinue?"),
                UiLanguage.T("切换上下文", "Change context"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                UpdateContextSelection();
                return;
            }

            await ApplyContextChoiceAsync(target, targetYarn);
        }

        private async Task ApplyContextChoiceAsync(int target, string targetYarn)
        {
            int previousContext = selectedContext;
            string previousYarn = yarnSelection;
            try
            {
                // Repair only after consent and before stopping the old service.
                var presets = CapturePresetSnapshots(root);
                if (!EnsureContextConfig(target))
                {
                    UpdateContextSelection();
                    return;
                }
                await ApplyServiceSettingsAsync("上下文", delegate
                {
                    yarnSelection = targetYarn;
                    selectedContext = target;
                    liveContextTokens = 0;
                    UpdateContextSelection();
                }, delegate
                {
                    yarnSelection = previousYarn;
                    selectedContext = previousContext;
                    liveContextTokens = 0;
                    UpdateContextSelection();
                    string error;
                    if (!RestorePresetSnapshots(presets, out error)) throw new IOException(error);
                });
            }
            catch (Exception ex)
            {
                SetError("切换上下文失败：" + ex.Message);
                ShowStartupException(ex, "切换上下文失败");
            }
        }

        private Task ApplyServiceSettingsAsync(string name, Action apply, Action undo)
        {
            return ChangeSettingsCoreAsync(name, apply, undo, StopServerInternalAsync,
                restoring => StartServerInternalAsync(restoring, !restoring),
                message => FailureDialog.ShowNotice(this, UiLanguage.T(name + "切换失败", name + " change failed"),
                    "", message, DiagnosticsLog.LauncherLogPath(root), null));
        }

        internal Task ChangeSettingsAsync(string name, Action apply, Action undo,
            Func<Task<bool>> stop, Func<bool, Task<bool>> start, Action<string> notify)
        {
            return ChangeSettingsCoreAsync(name, apply, undo, stop,
                async restoring => (await start(restoring)) ? StartupOutcome.Ready : StartupOutcome.Failed,
                notify);
        }

        private async Task ChangeSettingsCoreAsync(string name, Action apply, Action undo,
            Func<Task<bool>> stop, Func<bool, Task<StartupOutcome>> start, Action<string> notify)
        {
            bool restart = running;
            SetOperationBusy(true);
            try
            {
                if (restart)
                {
                    ShowServiceRestart(false);
                    if (!await stop())
                    {
                        SetError("旧服务未停止，" + name + "未更改。");
                        try
                        {
                            DiagnosticsLog.Warn(DiagnosticsArea.Service, name + "切换", "旧服务",
                                "旧服务未能停止，设置没有应用", "");
                        }
                        catch
                        {
                        }
                        return;
                    }
                    running = loaded = requestBusy = false;
                }
                bool started = false;
                bool cancelled = false;
                bool cleanupFailed = false;
                string failure = null;
                try
                {
                    apply();
                    if (restart)
                    {
                        StartupOutcome startOutcome = await start(false);
                        cleanupFailed = lastStartupCleanupFailed;
                        if (startOutcome == StartupOutcome.Cancelled)
                        {
                            cancelled = true;
                        }
                        else if (startOutcome != StartupOutcome.Ready)
                        {
                            // A tier switch is a start attempt too: never fold it
                            // into a footer line without the alert.
                            if (lastStartupFailure == null)
                            {
                                try
                                {
                                    ReportStartupFailure(false, -1);
                                }
                                catch
                                {
                                }
                            }
                            throw new InvalidOperationException(
                                lastStartupFailure != null && !string.IsNullOrWhiteSpace(lastStartupFailure.Cause)
                                    ? lastStartupFailure.Cause : "新配置启动失败");
                        }
                        else started = true;
                    }
                    if (!cancelled)
                    {
                        if (!SavePreferences()) throw new IOException("无法保存" + name);
                        if (!restart) SetStopped();
                        footerLabel.Text = name + (restart ? "已应用" : "已保存");
                        footerLabel.ForeColor = Color.FromArgb(78, 211, 154);
                        return;
                    }
                }
                catch (Exception ex) { failure = ex.Message; }
                if (!cancelled && failure == null) failure = "操作未完成";

                if (started && !await stop())
                {
                    running = true;
                    SetError("保存失败，新服务未能停止。请先手动停止服务再重试。");
                    return;
                }
                running = loaded = requestBusy = false;
                undo();
                if (restart)
                {
                    if (cleanupFailed)
                    {
                        running = PortOpen(ServerEndpoint.Port, 150);
                        SetError(UiLanguage.T(
                            "已取消更改，但本次服务未能完全清理，可能仍在运行；未自动恢复旧服务，请手动停止后重试。",
                            "Change cancelled, but this attempt could not be fully cleaned up and may still be running; the old service was not started automatically. Stop it manually and retry."));
                        return;
                    }
                    ShowServiceRestart(true);
                    StartupOutcome restoreOutcome = await start(true);
                    if (restoreOutcome != StartupOutcome.Ready)
                    {
                        // The restore attempt is a real start attempt: if the
                        // normal path did not explain itself, ask now instead of
                        // leaving the window on a bare footer line.
                        if (lastStartupFailure == null)
                        {
                            try
                            {
                                ReportStartupFailure(false, -1);
                            }
                            catch
                            {
                            }
                        }
                        SetError(cancelled
                            ? UiLanguage.T("已取消更改，但原服务恢复失败，请检查日志。",
                                "Change cancelled, but the previous service could not be restored; check the log.")
                            : failure + "，已恢复原设置，但原服务启动失败。");
                        try
                        {
                            DiagnosticsLog.Warn(DiagnosticsArea.Service, name + "切换", "恢复失败",
                                "恢复原设置后服务仍未能启动",
                                cancelled ? "取消启动后恢复原服务失败" : (failure ?? ""));
                        }
                        catch
                        {
                        }
                        return;
                    }
                }
                else SetStopped();
                if (cancelled)
                {
                    footerLabel.Text = UiLanguage.T("已取消更改，已恢复原设置。",
                        "Change cancelled; previous settings restored.");
                    footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                    return;
                }
                footerLabel.Text = "已恢复原设置";
                footerLabel.ForeColor = Color.FromArgb(240, 166, 58);
                string cause = lastStartupFailure == null ||
                    string.IsNullOrWhiteSpace(lastStartupFailure.Cause) ||
                    string.Equals(failure, lastStartupFailure.Cause, StringComparison.Ordinal)
                    ? "" : "（" + lastStartupFailure.Cause + "）";
                notify(failure + cause +
                    (restart ? "，已恢复原设置并重新启动服务。" : "，已恢复原设置。"));
            }
            catch (Exception ex)
            {
                SetError(name + "应用或恢复失败：" + ex.Message);
                ShowStartupException(ex, name + "失败");
            }
            finally
            {
                SetOperationBusy(false);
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
            if (string.IsNullOrWhiteSpace(selectedModelPath))
            {
                SetError("没有可用模型，无法生成上下文配置。");
                return false;
            }
            ModelValidationResult contextCheck = ModelValidation.Describe(
                ContextPresets.Inspect(selectedModelPath), root, selectedModelPath,
                ValidationEngineVersion(), ValidationEngineChannel());
            if (!contextCheck.Usable)
            {
                ShowModelValidationFailure(contextCheck, "无法生成上下文配置");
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
                string folder = SetupWizardForm.FindModelsFolder(root, false);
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

        internal sealed class PresetSnapshot
        {
            internal string Path;
            internal bool Exists;
            internal byte[] Bytes;
        }

        private sealed class ModelRestoreOutcome
        {
            internal bool ConfigsRestored;
            internal bool PreferencesSaved;
            internal bool ServiceRestored;
            internal string Error = "";
            internal bool Complete
            {
                get { return ConfigsRestored && PreferencesSaved && ServiceRestored; }
            }
        }

        private static PresetSnapshot CaptureFile(string path)
        {
            bool exists = File.Exists(path);
            return new PresetSnapshot { Path = path, Exists = exists,
                Bytes = exists ? File.ReadAllBytes(path) : null };
        }

        internal static List<PresetSnapshot> CapturePresetSnapshots(string root)
        {
            var snapshots = new List<PresetSnapshot>();
            foreach (string name in SetupWizardForm.ContextConfigs)
            {
                string path = Path.Combine(root, name);
                snapshots.Add(CaptureFile(path));
            }
            return snapshots;
        }

        internal static bool RestorePresetSnapshots(IList<PresetSnapshot> snapshots,
            out string error)
        {
            error = "";
            if (snapshots == null)
            {
                error = "没有可用的预设快照";
                return false;
            }
            bool ok = true;
            foreach (PresetSnapshot snapshot in snapshots)
            {
                try
                {
                    if (!snapshot.Exists)
                    {
                        if (File.Exists(snapshot.Path)) File.Delete(snapshot.Path);
                        continue;
                    }
                    string directory = Path.GetDirectoryName(snapshot.Path);
                    if (!string.IsNullOrWhiteSpace(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }
                    string temp = snapshot.Path + ".restore-" + Guid.NewGuid().ToString("N");
                    File.WriteAllBytes(temp, snapshot.Bytes ?? new byte[0]);
                    if (File.Exists(snapshot.Path))
                    {
                        try
                        {
                            File.Replace(temp, snapshot.Path, null);
                        }
                        catch
                        {
                            File.Copy(temp, snapshot.Path, true);
                            File.Delete(temp);
                        }
                    }
                    else
                    {
                        File.Move(temp, snapshot.Path);
                    }
                }
                catch (Exception ex)
                {
                    ok = false;
                    if (error.Length > 0) error += "；";
                    error += snapshot.Path + "：" + ex.Message;
                }
            }
            return ok;
        }

        private async Task SwitchModelAsync(string path, string alias)
        {
            if (busy || string.IsNullOrWhiteSpace(path))
            {
                return;
            }
            try
            {
                path = Path.GetFullPath(path);
            }
            catch
            {
                SetError("模型路径无效，无法切换。");
                return;
            }
            BasaltModelInfo info;
            try
            {
                info = ContextPresets.Inspect(path);
            }
            catch (Exception ex)
            {
                info = new BasaltModelInfo
                {
                    Path = path, Valid = false, Problem = BasaltModelProblem.ReadFailed,
                    Error = ex.Message, ProblemFile = Path.GetFileName(path)
                };
            }
            ModelValidationResult switchCheck = ModelValidation.Describe(info, root, path,
                ValidationEngineVersion(), ValidationEngineChannel());
            if (!switchCheck.Usable)
            {
                ShowModelValidationFailure(switchCheck, "无法切换模型");
                return;
            }
            alias = string.IsNullOrWhiteSpace(alias)
                ? Path.GetFileNameWithoutExtension(path)
                : alias.Trim();

            int targetContext = ContextPresets.Correct(info, selectedContext);
            long modelLimit;
            bool limitKnown = ContextPresets.TryLimit(info, out modelLimit);
            string contextNote = "";
            if (targetContext != selectedContext)
            {
                // The "from" value belongs to the current model, not the target.
                // Using the target info for both sides makes a 1M -> 100K switch
                // look like "100K -> 100K" because labels below the lowest preset
                // show the target model's real limit.
                string fromContext = contextChip.Text;
                string toContext = ContextPresets.Label(info, targetContext);
                contextNote = UiLanguage.T(
                    "上下文将从 " + fromContext + " 调整为 " + toContext + "。",
                    "Context will change from " + fromContext + " to " + toContext + ".");
            }
            else if (limitKnown && modelLimit < SetupWizardForm.ContextTokens[0])
            {
                string lowest = SetupWizardForm.ContextLabels[0];
                contextNote = UiLanguage.T(
                    "模型上限 " + ContextPresets.FormatTokens(modelLimit) +
                        "，低于最低预设 " + lowest + "。",
                    "The model limit " + ContextPresets.FormatTokens(modelLimit) +
                        " is below the " + lowest + " preset.");
            }

            bool sameSelection = !string.IsNullOrWhiteSpace(selectedModelPath) &&
                string.Equals(Path.GetFullPath(selectedModelPath), path,
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(string.IsNullOrWhiteSpace(selectedModelAlias)
                        ? Path.GetFileNameWithoutExtension(selectedModelPath)
                        : selectedModelAlias,
                    alias, StringComparison.OrdinalIgnoreCase);
            if (sameSelection)
            {
                if (targetContext != selectedContext && !YarnSelected(info, selectedContext))
                {
                    selectedContext = targetContext;
                    UpdateContextSelection();
                    SavePreferences();
                }
                footerLabel.Text = UiLanguage.T("已经是当前模型",
                    "This model is already selected");
                footerLabel.ForeColor = Color.FromArgb(88, 101, 116);
                return;
            }

            // Ask before touching anything. Cancel must leave the presets,
            // preferences and the running service exactly as they were. The
            // context adjustment is part of this one consent, not a second box.
            if (running)
            {
                string switchMessage =
                    "切换模型会停止并重启 Basalt 服务。\n当前正在生成的请求会被中断。\n\n" +
                    modelId + "  →  " + alias;
                if (!string.IsNullOrWhiteSpace(contextNote))
                {
                    switchMessage += "\n" + contextNote;
                }
                switchMessage += "\n\n继续吗？";
                bool proceed = SwitchConfirmOverride != null
                    ? SwitchConfirmOverride(switchMessage)
                    : UiPrompt.Show(this, switchMessage,
                        UiLanguage.T("切换模型", "Switch model"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
                if (!proceed)
                {
                    return;
                }
            }

            string previousPath = selectedModelPath;
            string previousAlias = selectedModelAlias;
            int previousContext = selectedContext;
            bool wasRunning = running;
            List<PresetSnapshot> presets;
            try
            {
                // The snapshot is taken before the first preset write. A later
                // failure, including a failed read in EnsureConfigs, restores
                // these exact bytes rather than regenerating defaults.
                presets = CapturePresetSnapshots(root);
            }
            catch (Exception ex)
            {
                SetError("切换模型失败：无法读取当前预设，未修改任何文件。" + ex.Message);
                FailureDialog.ShowError(this, UiLanguage.T("切换模型失败", "Model switch failed"),
                    alias, ex, DiagnosticsArea.Config, DiagnosticsLog.LauncherLogPath(root));
                return;
            }

            bool unexpectedShown = false;
            Exception unexpected = null;
            SetOperationBusy(true);
            try
            {
                if (wasRunning) ShowServiceRestart(false);
                else SetBusy("正在切换到 " + alias);
                try
                {
                    if (running)
                    {
                        stopReasonHint = "restart";
                        bool stopped = await StopServerInternalAsync();
                        if (!stopped)
                        {
                            // No preset or preference has been written yet: A
                            // is still selectable and restartable.
                            SetError("切换模型失败：旧服务没有完全停止。");
                            return;
                        }
                        running = false;
                    }

                    Exception configError = null;
                    try
                    {
                        // Transactional: all presets are rebuilt in memory
                        // first; a failure restores the previous bytes.
                        SetupWizardForm.EnsureConfigs(root, path, alias);
                    }
                    catch (Exception ex)
                    {
                        configError = ex;
                    }
                    if (configError != null)
                    {
                        ModelRestoreOutcome result = await RestorePreviousModelAsync(
                            previousPath, previousAlias, wasRunning, previousContext, presets);
                        SetError(result.Complete
                            ? "切换模型失败：无法生成新模型配置，已恢复原模型。" + configError.Message
                            : RestoreFailureText("无法生成新模型配置", result, configError.Message));
                        return;
                    }

                    ApplyModelSelection(path, alias);
                    selectedContext = targetContext;
                    liveContextTokens = 0;
                    UpdateContextSelection();
                    if (!wasRunning)
                    {
                        if (!SavePreferences())
                        {
                            ModelRestoreOutcome result = await RestorePreviousModelAsync(
                                previousPath, previousAlias, false, previousContext, presets);
                            SetError(result.Complete
                                ? "切换模型失败：无法保存控制台配置，已恢复原模型。"
                                : RestoreFailureText("无法保存控制台配置", result, ""));
                            return;
                        }
                        running = false;
                        SetStopped();
                        footerLabel.Text = UiLanguage.T("已切换模型 · 点“启动服务”后生效",
                            "Model switched · start the service to apply");
                        footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                        return;
                    }

                    // The running case commits the selection only after the new
                    // service is ready. Saving is suppressed inside start so a
                    // failed start cannot leave B in control_prefs.ini.
                    running = false;
                    StartupOutcome switchOutcome = await StartServerInternalAsync(false);
                    if (switchOutcome == StartupOutcome.Cancelled)
                    {
                        bool cleanupFailed = lastStartupCleanupFailed;
                        if (cleanupFailed)
                        {
                            // The new process may still be running. Do not start
                            // the old model over it; restore selection/preferences
                            // and let the user stop the survivor manually.
                            ApplyModelSelection(previousPath, previousAlias);
                            if (previousContext >= 0 && previousContext < Contexts.Count)
                            {
                                selectedContext = previousContext;
                                liveContextTokens = 0;
                                UpdateContextSelection();
                            }
                            string restoreErr;
                            RestorePresetSnapshots(presets, out restoreErr);
                            SavePreferences();
                            running = PortOpen(ServerEndpoint.Port, 150);
                            SetError(UiLanguage.T(
                                "已取消新模型启动，但本次服务未能完全清理，可能仍在运行；未恢复旧服务，请手动停止后重试。",
                                "New model start cancelled, but this attempt could not be fully cleaned up and may still be running; the old service was not restored. Stop it manually and retry."));
                            if (running)
                            {
                                ApplyServiceButton(true, true,
                                    UiLanguage.T("停止服务", "Stop service"));
                            }
                            return;
                        }
                        ModelRestoreOutcome cancelledRestore = await RestorePreviousModelAsync(
                            previousPath, previousAlias, true, previousContext, presets);
                        SetError(cancelledRestore.Complete
                            ? UiLanguage.T("已取消新模型启动，已恢复原模型。",
                                "New model start cancelled; previous model restored.")
                            : RestoreFailureText("已取消新模型启动", cancelledRestore, ""));
                        return;
                    }
                    if (switchOutcome != StartupOutcome.Ready)
                    {
                        if (lastStartupCleanupFailed)
                        {
                            ApplyModelSelection(previousPath, previousAlias);
                            if (previousContext >= 0 && previousContext < Contexts.Count)
                            {
                                selectedContext = previousContext;
                                liveContextTokens = 0;
                                UpdateContextSelection();
                            }
                            string cleanupRestoreErr;
                            RestorePresetSnapshots(presets, out cleanupRestoreErr);
                            SavePreferences();
                            running = PortOpen(ServerEndpoint.Port, 150);
                            SetError(UiLanguage.T(
                                "新模型启动失败，且本次服务未能完全清理，可能仍在运行；未恢复旧服务，请手动停止后重试。",
                                "New model failed to start and could not be fully cleaned up; the service may still be running and the old service was not restored. Stop it manually and retry."));
                            if (running)
                            {
                                ApplyServiceButton(true, true,
                                    UiLanguage.T("停止服务", "Stop service"));
                            }
                            return;
                        }
                        ModelRestoreOutcome result = await RestorePreviousModelAsync(
                            previousPath, previousAlias, true, previousContext, presets);
                        SetError(result.Complete
                            ? "新模型启动失败，已恢复原模型 · 原因与建议见弹窗。"
                            : RestoreFailureText("新模型启动失败", result,
                                "请在“配置向导”里查看日志。"));
                        return;
                    }
                    if (!SavePreferences() || !PreferencesPointTo(path, alias))
                    {
                        stopReasonHint = "rollback";
                        bool stoppedNew = await StopServerInternalAsync();
                        if (!stoppedNew)
                        {
                            // Never label the old model as restored while the
                            // new process is still serving. Keep the actual
                            // new selection visible and report both failures.
                            running = PortOpen();
                            SetError("新模型正在运行，但偏好保存失败，且新服务未能完全停止；" +
                                "未恢复旧服务，请手动停止后重试。");
                            if (running)
                            {
                                ApplyServiceButton(true, true,
                                    UiLanguage.T("停止服务", "Stop service"));
                                detailLabel.Text = "新服务仍在运行；请手动停止后重试切换。";
                            }
                            return;
                        }
                        ModelRestoreOutcome result = await RestorePreviousModelAsync(
                            previousPath, previousAlias, true, previousContext, presets);
                        SetError(result.Complete
                            ? "新模型已启动，但控制台偏好保存失败；已停止新服务并恢复原模型。"
                            : RestoreFailureText("控制台偏好保存失败", result,
                                "新服务已停止。"));
                        return;
                    }
                }
                catch (Exception ex)
                {
                    unexpected = ex;
                }
                if (unexpected != null)
                {
                    ModelRestoreOutcome result = await RestorePreviousModelAsync(
                        previousPath, previousAlias, wasRunning, previousContext, presets);
                    ShowStartupException(unexpected);
                    SetError(result.Complete
                        ? "切换模型失败，已恢复原模型：" + unexpected.Message
                        : RestoreFailureText("切换模型失败", result, unexpected.Message));
                    unexpectedShown = true;
                }
            }
            finally
            {
                // Keep the serial lock until any restoration has completed.
                SetOperationBusy(false);
                SetContextButtonsEnabled(true);
            }
            if (unexpected != null && !unexpectedShown)
            {
                ShowStartupException(unexpected);
                SetError("切换模型失败：" + unexpected.Message);
            }
        }

        private string RestoreFailureText(string prefix, ModelRestoreOutcome result,
            string detail)
        {
            var parts = new List<string>();
            if (!result.ConfigsRestored)
            {
                parts.Add("预设未完全恢复" +
                    (string.IsNullOrWhiteSpace(result.Error) ? "" : "（" + result.Error + "）"));
            }
            if (!result.PreferencesSaved) parts.Add("偏好未恢复");
            if (!result.ServiceRestored) parts.Add("原服务未恢复运行");
            string message = prefix + "；" + string.Join("、", parts.ToArray()) + "。";
            if (!string.IsNullOrWhiteSpace(detail)) message += detail;
            return message;
        }

        private async Task<ModelRestoreOutcome> RestorePreviousModelAsync(string path,
            string alias, bool restart, int previousContext, IList<PresetSnapshot> presets)
        {
            var outcome = new ModelRestoreOutcome();
            if (string.IsNullOrWhiteSpace(path) || !BasaltModelValidator.IsUsable(path))
            {
                ApplyModelSelection(null, null);
                outcome.PreferencesSaved = SavePreferences();
                outcome.ConfigsRestored = RestorePresetSnapshots(presets, out outcome.Error);
                outcome.ServiceRestored = !restart;
                running = false;
                SetStopped();
                return outcome;
            }
            ApplyModelSelection(path, alias);
            if (previousContext >= 0 && previousContext < Contexts.Count)
            {
                selectedContext = previousContext;
                liveContextTokens = 0;
                UpdateContextSelection();
            }
            outcome.ConfigsRestored = RestorePresetSnapshots(presets, out outcome.Error);
            outcome.PreferencesSaved = SavePreferences();
            if (!restart)
            {
                running = false;
                SetStopped();
                outcome.ServiceRestored = true;
                return outcome;
            }
            if (!outcome.ConfigsRestored)
            {
                // Do not start a service against a half-restored preset set.
                running = false;
                SetStopped();
                return outcome;
            }
            // This starts from the restored presets and uses savePreferences:
            // false so a failed preference write is reported instead of being
            // silently overwritten while bringing the old model back. Rollback
            // attempts do not expose the cancel button and use their own state.
            ShowServiceRestart(true);
            try
            {
                StartupOutcome restoredOutcome = await StartServerInternalAsync(false, false);
                outcome.ServiceRestored = restoredOutcome == StartupOutcome.Ready;
            }
            catch (Exception ex)
            {
                outcome.ServiceRestored = false;
                if (string.IsNullOrEmpty(outcome.Error)) outcome.Error = ex.Message;
                else outcome.Error += "；" + ex.Message;
                ShowStartupException(ex, "恢复原模型失败");
            }
            return outcome;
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
                string currentPath = GetCurrentModelPath();
                string currentAlias = selectedModelAlias ?? modelId;
                List<SetupModelEntry> preloaded;
                bool hadBasaltFile;
                if (!SetupWizardForm.TryGetCachedModels(root, out preloaded, out hadBasaltFile))
                {
                    await Task.Run(delegate
                    {
                        string folder = SetupWizardForm.FindModelsFolder(root, false);
                        hadBasaltFile = false;
                        if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
                        {
                            try
                            {
                                foreach (string p in Directory.GetFiles(folder, "*.basalt", SearchOption.TopDirectoryOnly))
                                {
                                    hadBasaltFile = true;
                                    break;
                                }
                            }
                            catch { }
                        }
                        preloaded = SetupWizardForm.ScanModels(root);
                    });
                    if (IsDisposed || Disposing) return;
                }
                using (var picker = new ModelPickerForm(currentPath,
                    currentAlias, root, preloaded, hadBasaltFile))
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
                        string alias = string.IsNullOrWhiteSpace(picker.SelectedModelAlias)
                            ? Path.GetFileNameWithoutExtension(path)
                            : picker.SelectedModelAlias;
                        await SwitchModelAsync(path, alias);
                    }
                    finally
                    {
                        modelPicker = null;
                        if (picker.FolderChanged && !string.IsNullOrWhiteSpace(root))
                        {
                            modelNoticeFolder = SetupWizardForm.FindModelsFolder(root, false);
                            nextModelCheckUtc = DateTime.MinValue;
                            RefreshUpdateNotice();
                        }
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
                launcherUpdateInProgress)
            {
                return;
            }
            if (pendingCommunity != null && basaltUpdateAvailable)
            {
                await RunOnlineUpdateAsync(pendingCommunity.Tag);
                return;
            }
            if (pendingCommunity == null && !string.IsNullOrWhiteSpace(latestReleaseTag) &&
                (string.IsNullOrWhiteSpace(localBasaltVersion) ||
                 BasaltUpdateChecker.CompareVersions(latestReleaseTag, localBasaltVersion) > 0))
            {
                await RunOnlineUpdateAsync(latestReleaseTag);
                return;
            }
            await CheckForUpdatesAsync(true);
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
                await StartLauncherUpdateAsync();
                return;
            }

            launcherStatusRevision++;
            launcherUpdateCheckFailed = false;
            launcherUpdateButton.Enabled = false;
            launcherUpdateButton.Text = UiLanguage.T("正在检查更新…", "Checking for updates…");
            launcherUpdateButton.Invalidate();
            bool found = false;
            try
            {
                found = await CheckLauncherUpdateAsync(true);
                if (found)
                {
                    await StartLauncherUpdateAsync();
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

            if (!found && !launcherUpdateCheckFailed && !IsDisposed)
            {
                ShowLauncherLatestStatus();
            }
        }

        /// <summary>
        /// Checks the launcher's own public release feed. Clicking the update
        /// entry starts the update directly; manual-install cases are handled
        /// only when the installation target cannot be updated automatically.
        /// Returns true when a newer release was found.
        /// </summary>
        private async Task<bool> CheckLauncherUpdateAsync(bool manual)
        {
            if (launcherUpdateCheckRunning)
            {
                return false;
            }

            launcherUpdateCheckRunning = true;
            launcherUpdateCheckFailed = false;
            try
            {
                LauncherUpdateTarget launcherTarget = LauncherUpdateTarget.Resolve(
                    Application.ExecutablePath);
                LauncherReleaseInfo release = await AwaitUpdateCheck<LauncherReleaseInfo>(
                    ct => LauncherUpdateChecker.FetchLatestRelease(launcherTarget, ct),
                    LauncherUpdateCheckTimeoutMs,
                    "控制台版本检查超时");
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
                    footerLabel.Text = comparison < 0
                        ? UiLanguage.T(
                            "本地控制台版本较新 (v" + LauncherUpdateChecker.CurrentVersion + ")",
                            "Local console is newer (v" + LauncherUpdateChecker.CurrentVersion + ")")
                        : UiLanguage.T(
                            "控制台已是最新版本 v" + LauncherUpdateChecker.CurrentVersion,
                            "Control panel is up to date (v" + LauncherUpdateChecker.CurrentVersion + ")");
                }
                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("launcher update check failed: " + ex.Message);
                launcherUpdateCheckFailed = true;
                if (manual)
                {
                    bool timedOut = ex is TimeoutException;
                    footerLabel.ForeColor = Color.FromArgb(214, 150, 120);
                    footerLabel.Text = UiLanguage.T(
                        timedOut
                            ? "控制台版本检查超时，请检查网络或加速器"
                            : "控制台更新检查失败，请稍后再试",
                        timedOut
                            ? "Control panel version check timed out; check your network or accelerator"
                            : "Control panel update check failed; try again later");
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
                UiPrompt.Show(this, "无法打开下载页面，请手动访问：\n" + url,
                    "Basalt 控制台 · 检查更新", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private async void CheckCatalogOnTimer()
        {
            checkingModels = true;
            nextModelCheckUtc = DateTime.UtcNow.AddMinutes(15);
            try
            {
                if (string.IsNullOrWhiteSpace(root)) return;
                string folder = SetupWizardForm.FindModelsFolder(root, false);
                await ModelCatalog.CheckAsync(folder, false);
                if (IsDisposed || folder != SetupWizardForm.FindModelsFolder(root, false)) return;
                modelNoticeFolder = folder;
                bool retry = false;
                foreach (var entry in ModelCatalog.Entries)
                    retry |= entry.CheckFailed;
                nextModelCheckUtc = DateTime.UtcNow.AddMinutes(retry ? 15 : 60);
                RefreshUpdateNotice();
            }
            catch (Exception ex) { Debug.WriteLine(ex); }
            finally { checkingModels = false; }
        }

        private async void OnUpdateNoticeLinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            string url = e.Link == null ? null : e.Link.LinkData as string;
            if (url == "models" && modelNoticeFolder != null)
            {
                ModelLibraryForm.ShowLibrary(modelNoticeFolder, RefreshUpdateNotice);
                return;
            }
            // The Basalt version in the update notice is an in-app shortcut:
            // clicking it checks/installs the engine update instead of
            // leaving the card for a browser page.
            if (BasaltUpdateChecker.IsReleaseTagUrl(url) || url == "community-update")
            {
                await OnUpdateButtonClickAsync();
                return;
            }
            if (!string.IsNullOrWhiteSpace(url))
            {
                OpenReleasePage(url);
            }
        }

        /// <summary>
        /// Renders the single-line update reminder. Each version is a link to
        /// its release page, so the changelog stays on the release page and is
        /// never duplicated (or truncated) inside the window.
        /// </summary>
        private void RefreshUpdateNotice()
        {
            if (launcherUpdateNotice == null)
            {
                return;
            }

            string consolePart = null;
            string consoleUrl = null;
            if (pendingLauncherUpdate != null &&
                !string.IsNullOrWhiteSpace(pendingLauncherUpdate.Tag))
            {
                consolePart = UiLanguage.T("控制台 ", "Console ") + pendingLauncherUpdate.Tag +
                    UpdateDateSuffix(pendingLauncherUpdate.PublishedAt);
                consoleUrl = pendingLauncherUpdate.NotesUrl;
            }

            string basaltPart = null;
            string basaltUrl = null;
            if (basaltUpdateAvailable && !string.IsNullOrWhiteSpace(latestReleaseTag))
            {
                basaltPart = (pendingCommunity == null ? "Basalt " : EngineChannelSnapshot.KindLabel(pendingCommunity.Channel) + " ") + latestReleaseTag +
                    UpdateDateSuffix(latestBasaltPublishedAt);
                basaltUrl = pendingCommunity != null ? "community-update" : BasaltUpdateChecker.RepositoryUrl + "/releases/tag/" +
                    Uri.EscapeDataString(latestReleaseTag);
            }

            var parts = new List<string>();
            var urls = new List<string>();
            if (consolePart != null)
            {
                parts.Add(consolePart);
                urls.Add(consoleUrl);
            }
            if (basaltPart != null)
            {
                parts.Add(basaltPart);
                urls.Add(basaltUrl);
            }
            launcherUpdateNotice.Links.Clear();
            if (parts.Count == 0)
            {
                launcherUpdateNotice.Text = "";
                launcherUpdateNotice.Visible = false;
                return;
            }
            string separator = " ｜ ";
            string prefix = UiLanguage.T("发现新版本：", "Updates: ");
            if (TextRenderer.MeasureText(prefix + string.Join(separator, parts), launcherUpdateNotice.Font).Width >
                launcherUpdateNotice.Width - 10)
            {
                prefix = "";
                separator = "  |  ";
                for (int i = 0; i < parts.Count; i++)
                    parts[i] = parts[i].Replace("（更新于 ", " ").Replace("）", "")
                        .Replace(" (updated ", " ").Replace(")", "");
            }
            launcherUpdateNotice.Text = prefix + string.Join(separator, parts);
            int offset = prefix.Length;
            for (int i = 0; i < parts.Count; i++)
            {
                launcherUpdateNotice.Links.Add(offset, parts[i].Length, urls[i]);
                offset += parts[i].Length + separator.Length;
            }
            launcherUpdateNotice.Visible = true;
        }

        private static string UpdateDateSuffix(DateTime? publishedAtUtc)
        {
            if (!publishedAtUtc.HasValue)
            {
                return "";
            }
            string date = publishedAtUtc.Value.ToLocalTime()
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return UiLanguage.T("（更新于 " + date + "）", " (updated " + date + ")");
        }

        private static string ReleaseDateLine(DateTime? publishedAtUtc)
        {
            if (!publishedAtUtc.HasValue)
            {
                return "";
            }
            return "发布时间：" + publishedAtUtc.Value.ToLocalTime()
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "。\n";
        }

        private void ShowLauncherUpdateAvailable(LauncherReleaseInfo release)
        {
            if (release == null || string.IsNullOrWhiteSpace(release.Tag))
            {
                return;
            }
            pendingLauncherUpdate = release;
            launcherUpdateButtonActive = true;
            launcherStatusRevision++;
            RefreshUpdateNotice();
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
            launcherStatusRevision++;
            RefreshUpdateNotice();
            if (launcherUpdateButton != null && launcherUpdateButtonActive && !launcherUpdateInProgress)
            {
                launcherUpdateButtonActive = false;
                launcherUpdateButton.Text = LauncherUpdateLabel();
                launcherUpdateButton.ForeColor = Color.FromArgb(146, 158, 172);
                launcherUpdateButton.BorderColor = Color.Transparent;
                launcherUpdateButton.Invalidate();
            }
        }

        private void ShowManualLauncherUpdatePrompt(LauncherReleaseInfo release, string reason)
        {
            if (string.IsNullOrWhiteSpace(reason))
            {
                reason = "无法确认当前控制台的安装位置或安装类型，已停用自动更新。";
            }
            string tag = release == null ? "" : release.Tag;
            DialogResult answer = UiPrompt.Show(this,
                "发现 Basalt 控制台新版本 " + tag + "。\n" +
                "当前版本 " + LauncherUpdateChecker.CurrentVersion + "。\n" +
                (release == null ? "" : ReleaseDateLine(release.PublishedAt)) +
                "\n" + reason.Trim() + "\n\n" +
                "自动更新已停止，现有文件和配置不会改动。\n" +
                "是否打开下载页面手动选择安装包？",
                "Basalt 控制台 · 手动更新",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);
            if (answer == DialogResult.Yes && release != null)
            {
                OpenReleasePage(release.NotesUrl);
            }
        }

        private async Task StartLauncherUpdateAsync()
        {
            LauncherReleaseInfo release = pendingLauncherUpdate;
            if (release == null || launcherUpdateInProgress || busy || setupOpen || updateCheckRunning)
            {
                return;
            }

            LauncherUpdateTarget currentTarget = LauncherUpdateTarget.Resolve(
                Application.ExecutablePath);
            if (currentTarget.ManualMigrationRequired ||
                currentTarget.ManualInstallRequired ||
                !string.IsNullOrWhiteSpace(currentTarget.Error))
            {
                ShowManualLauncherUpdatePrompt(release, currentTarget.Error);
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
            SetOperationBusy(true);
            LauncherPreparedUpdate prepared = null;
            bool exitAfterStart = false;
            Exception updateError = null;
            LauncherManualUpdateException manualUpdateError = null;
            try
            {
                string executablePath = Application.ExecutablePath;
                updateCancelSource = new CancellationTokenSource();
                updateCancelAllowed = true;
                CancellationToken cancelToken = updateCancelSource.Token;
                SetUpdateBusy(
                    UiLanguage.T("正在更新控制台", "Updating control panel"),
                    UiLanguage.T("正在下载 " + release.Tag + " 更新包…",
                        "Downloading " + release.Tag + "…"));

                var launcherSpeed = new DownloadSpeedMonitor();
                launcherSpeed.Reset(0);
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
                            launcherSpeed.Report(received);
                            DownloadSlowState slow = launcherSpeed.Evaluate(percent >= 0, received >= 0);
                            launcherUpdateButton.Text = percent >= 0
                                ? UiLanguage.T("控制台 " + percent + "%", "Console " + percent + "%")
                                : UiLanguage.T("控制台下载中…", "Downloading console…");
                            TrayHost.Update(this, launcherUpdateButton.Text);
                            string speedText = launcherSpeed.BytesPerSecond > 0
                                ? " · " + SetupFormat.Speed(launcherSpeed.BytesPerSecond)
                                : "";
                            if (slow == DownloadSlowState.Slow)
                            {
                                footerLabel.Text = UiLanguage.T("下载较慢", "Slow download") +
                                    (percent >= 0 ? " " + percent + "%" : "") + speedText;
                                footerLabel.ForeColor = Color.FromArgb(224, 158, 126);
                                footerTip.SetToolTip(footerLabel, UiLanguage.T(
                                    "下载较慢。可换网络或开启加速后重试。",
                                    "Slow download. Try another network or an accelerator."));
                            }
                            else
                            {
                                footerLabel.Text = UiLanguage.T("下载 ", "Download ") +
                                    (percent >= 0 ? percent + "%" : "…") + speedText;
                                footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                            }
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
                    () => LauncherUpdater.Prepare(release, executablePath, progress, status, cancelToken));

                updateCancelAllowed = false;
                if (closeAfterUpdateCancel)
                {
                    // The user asked to stop; do not start the installer.
                    throw new OperationCanceledException(cancelToken);
                }

                if (prepared.IsInstaller)
                {
                    SetUpdateBusy(
                        UiLanguage.T("正在安装控制台", "Installing control panel"),
                        UiLanguage.T("即将运行安装程序，完成后会自动启动控制台…",
                            "Starting the installer; the console will reopen afterwards…"));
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
            catch (OperationCanceledException)
            {
                Debug.WriteLine("launcher update stopped by user");
                if (prepared != null)
                {
                    prepared.Cleanup();
                    prepared = null;
                }
                launcherUpdateButton.Text = UiLanguage.T("更新已停止", "Update stopped");
                TrayHost.Update(this, launcherUpdateButton.Text);
                launcherUpdateButton.ForeColor = Color.FromArgb(201, 161, 96);
                launcherUpdateButton.BorderColor = Color.FromArgb(92, 68, 35);
                footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                footerLabel.Text = UiLanguage.T("已停止更新，控制台文件没有改动。",
                    "Update stopped; nothing was changed.");
            }
            catch (LauncherManualUpdateException ex)
            {
                Debug.WriteLine("launcher update needs manual install: " + ex.Message);
                manualUpdateError = ex;
                if (prepared != null)
                {
                    prepared.Cleanup();
                    prepared = null;
                }
                launcherUpdateButton.Text = UiLanguage.T("需要手动更新", "Manual update required");
                TrayHost.Update(this, launcherUpdateButton.Text);
                launcherUpdateButton.ForeColor = Color.FromArgb(201, 161, 96);
                launcherUpdateButton.BorderColor = Color.FromArgb(92, 68, 35);
                footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                footerLabel.Text = UiLanguage.English
                    ? "Manual update required; current files were not changed."
                    : "需要手动更新，现有文件没有改动。";
            }
            catch (Exception ex)
            {
                Debug.WriteLine("launcher update failed: " + ex.Message);
                updateError = ex;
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
                TrayHost.Update(this, launcherUpdateButton.Text);
                launcherUpdateButton.ForeColor = Color.FromArgb(224, 158, 126);
                launcherUpdateButton.BorderColor = Color.FromArgb(92, 58, 46);
                footerLabel.ForeColor = Color.FromArgb(214, 150, 120);
                footerLabel.Text = UiLanguage.English
                    ? "Control panel update failed: " + reason
                    : "控制台更新失败：" + reason;
            }
            finally
            {
                updateCancelAllowed = false;
                if (updateCancelSource != null)
                {
                    updateCancelSource.Dispose();
                    updateCancelSource = null;
                }
                launcherUpdateInProgress = false;
                SetOperationBusy(previousBusy);
                if (!exitAfterStart && !IsDisposed)
                {
                    launcherUpdateButton.Enabled = true;
                    launcherUpdateButton.Invalidate();
                    updateButton.Enabled = true;
                    updateButton.Invalidate();
                }
            }

            if (manualUpdateError != null && !IsDisposed && !closeAfterUpdateCancel)
            {
                ShowManualLauncherUpdatePrompt(release, manualUpdateError.Message);
            }
            else if (updateError != null && !IsDisposed && !closeAfterUpdateCancel)
            {
                FailureDialog.ShowError(this, UiLanguage.T("控制台更新失败", "Control panel update failed"),
                    release.Tag, updateError, DiagnosticsArea.Update, DiagnosticsLog.LauncherLogPath(root));
            }

            if (exitAfterStart)
            {
                Application.Exit();
            }
            else if (closeAfterUpdateCancel)
            {
                CloseAfterStoppedUpdate();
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

        private void CloseAfterStoppedUpdate()
        {
            try
            {
                closeAfterUpdateCancel = false;
                allowImmediateClose = true;
                Close();
            }
            catch
            {
            }
        }

        private string BasaltVersionLabel()
        {
            EngineChannelSnapshot channel = ValidationEngineChannel();
            if (channel != null && channel.IsCommunity)
            {
                string channelName = UiLanguage.T(channel.LabelZh, channel.LabelEn);
                string full = CommunityUpdates.InstalledTag(channel);
                return string.IsNullOrWhiteSpace(full) ? channelName : channelName + " " + full;
            }
            if (channel != null && channel.State == EngineChannelState.Conflict)
            {
                return UiLanguage.T("未确认引擎", "Unconfirmed engine");
            }
            if (string.IsNullOrWhiteSpace(localBasaltVersion))
            {
                return "Basalt";
            }
            return "Basalt " + BasaltShortVersionLabel();
        }

        private string BasaltShortVersionLabel()
        {
            EngineChannelSnapshot channel = ValidationEngineChannel();
            if (channel != null && channel.IsCommunity)
            {
                return UiLanguage.T(channel.LabelZh, channel.LabelEn);
            }
            if (string.IsNullOrWhiteSpace(localBasaltVersion))
            {
                return "Basalt";
            }
            string version = localBasaltVersion.Trim();
            return version.StartsWith("v", StringComparison.OrdinalIgnoreCase)
                ? version : "v" + version;
        }

        private string BasaltLatestVersionLabel()
        {
            return BasaltVersionLabel() + UiLanguage.T(" · 最新", " · latest");
        }

        private async void ResetBasaltStatusLater(int revision)
        {
            try
            {
                await Task.Delay(2600);
            }
            catch
            {
                return;
            }
            if (IsDisposed || revision != basaltStatusRevision ||
                basaltUpdateAvailable || updateInProgress || updateCheckRunning)
            {
                return;
            }
            updateButton.Text = BasaltVersionLabel();
            updateButton.ForeColor = Color.FromArgb(146, 158, 172);
            updateButton.BorderColor = Color.Transparent;
            updateButton.Invalidate();
        }

        private void ApplyBasaltVersionLabel()
        {
            if (updateButton == null || basaltUpdateAvailable || updateInProgress)
            {
                return;
            }
            updateButton.Text = BasaltVersionLabel();
            updateButton.ForeColor = Color.FromArgb(146, 158, 172);
            updateButton.BorderColor = Color.Transparent;
            updateButton.Invalidate();
        }

        private void CancelAutoRecoveryOperation()
        {
            CancellationTokenSource active;
            lock (autoRecoveryGate)
            {
                active = autoRecoveryCancelSource;
                autoRecoveryCancelSource = null;
            }
            if (active != null)
            {
                try { active.Cancel(); } catch { }
            }
        }

        private void InvalidateEngineRecoveryContext()
        {
            engineContextGeneration++;
            latestReleaseTag = null;
            pendingCommunity = null;
            basaltUpdateAvailable = false;
            CancelAutoRecoveryOperation();
            if (updateCancelAllowed && updateCancelSource != null)
            {
                try { updateCancelSource.Cancel(); } catch { }
            }
        }

        private bool IsEngineContextCurrent(string expectedRoot, int contextGeneration)
        {
            try
            {
                return !IsDisposed && contextGeneration == engineContextGeneration &&
                    string.Equals(EngineChannelDetector.NormalizeRoot(expectedRoot),
                        EngineChannelDetector.NormalizeRoot(root), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private bool ExeMetadataMatches(string expectedRoot, EngineFileIdentity identity)
        {
            try
            {
                if (identity == null || !identity.Exists) return false;
                string path = RuntimeLayout.Engine(expectedRoot);
                var info = new FileInfo(path);
                return info.Exists && info.Length == identity.Length &&
                    info.LastWriteTimeUtc.Ticks == identity.LastWriteTicks;
            }
            catch
            {
                return false;
            }
        }

        private async Task<EngineChannelSnapshot> TryAutoRecoverOfficialAsync(
            EngineChannelSnapshot channel)
        {
            if (!OfficialEngineRecovery.IsEligibleCandidate(channel) || string.IsNullOrWhiteSpace(root))
                return channel;
            if (updateInProgress || launcherUpdateInProgress || IsDisposed) return channel;
            string expectedRoot = root;
            int revision = basaltStatusRevision;
            int contextGeneration = engineContextGeneration;
            if (!IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration) ||
                !ExeMetadataMatches(expectedRoot, channel.Identity) ||
                !string.Equals(EngineChannelDetector.NormalizeRoot(channel.Root),
                    EngineChannelDetector.NormalizeRoot(expectedRoot), StringComparison.OrdinalIgnoreCase))
                return channel;
            CancellationTokenSource cts = new CancellationTokenSource();
            lock (autoRecoveryGate)
            {
                if (autoRecoveryCancelSource != null)
                {
                    try { autoRecoveryCancelSource.Cancel(); } catch { }
                }
                autoRecoveryCancelSource = cts;
            }
            try
            {
                CancellationToken token = cts.Token;
                OfficialRecoveryOutcome outcome = await Task.Run(
                    () => OfficialEngineRecovery.TryAutoRecoverFromLocalEvidence(expectedRoot,
                        channel, token, delegate
                        {
                            return !cts.IsCancellationRequested &&
                                IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration);
                        }));
                if (outcome == null || !outcome.Success || !outcome.Changed) return channel;
                if (token.IsCancellationRequested ||
                    !IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration) ||
                    !ExeMetadataMatches(expectedRoot, channel.Identity))
                    return channel;
                EngineChannelSnapshot refreshed = await Task.Run(
                    () => BasaltUpdateChecker.DetectChannel(expectedRoot, true));
                if (token.IsCancellationRequested ||
                    !IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration) ||
                    !ExeMetadataMatches(expectedRoot, channel.Identity))
                    return channel;
                if (refreshed == null || !refreshed.OfficialAuthenticated ||
                    !string.Equals(EngineChannelDetector.NormalizeRoot(refreshed.Root),
                        EngineChannelDetector.NormalizeRoot(expectedRoot), StringComparison.OrdinalIgnoreCase) ||
                    !refreshed.Identity.SameFileIdentity(channel.Identity))
                    return channel;
                engineChannel = refreshed;
                localBasaltVersion = "v" + refreshed.CompatibleVersion.TrimStart('v', 'V');
                GpuInfo.Invalidate();
                DiagnosticsLog.Record(new DiagnosticsEntry
                {
                    Level = "INFO",
                    Area = DiagnosticsArea.Update,
                    Operation = "验证当前官方版本",
                    Stage = "已自动恢复",
                    Message = "已用本机可信官方验证缓存核对当前目录，并恢复官方更新资格",
                    Detail = refreshed.DiagnosticSummary()
                });
                return refreshed;
            }
            catch
            {
                return channel;
            }
            finally
            {
                lock (autoRecoveryGate)
                {
                    if (object.ReferenceEquals(autoRecoveryCancelSource, cts))
                        autoRecoveryCancelSource = null;
                }
                try { cts.Dispose(); } catch { }
            }
        }

        private async Task<EngineChannelSnapshot> OfferManualOfficialRecoveryAsync(
            EngineChannelSnapshot channel, EngineUpdatePolicy policy, int revision, int contextGeneration)
        {
            string suggestedTag = OfficialEngineRecovery.SuggestedRecoveryTag(channel);
            string reason = UiLanguage.T(policy.ReasonZh, policy.ReasonEn);
            OfficialRecoveryPromptChoice choice = OfficialRecoveryChoiceForm.Ask(this, root,
                suggestedTag, reason);
            if (IsDisposed || choice == OfficialRecoveryPromptChoice.None)
            {
                return channel;
            }
            string expectedRoot = root;
            if (string.IsNullOrWhiteSpace(expectedRoot) || !Directory.Exists(expectedRoot))
            {
                return channel;
            }
            if (!IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration))
                return channel;
            OfficialRecoveryOutcome outcome = null;
            if (choice == OfficialRecoveryPromptChoice.ChooseZip)
            {
                string zipPath = null;
                using (var dialog = new OpenFileDialog())
                {
                    dialog.Title = UiLanguage.T("选择原版官方 ZIP", "Choose original official ZIP");
                    dialog.Filter = "Basalt 官方 ZIP (*.zip)|*.zip|" +
                        UiLanguage.T("所有文件", "All files") + " (*.*)|*.*";
                    dialog.CheckFileExists = true;
                    dialog.Multiselect = false;
                    dialog.RestoreDirectory = true;
                    if (!string.IsNullOrWhiteSpace(expectedRoot) && Directory.Exists(expectedRoot))
                        dialog.InitialDirectory = expectedRoot;
                    if (dialog.ShowDialog(this) != DialogResult.OK) return channel;
                    zipPath = dialog.FileName;
                }
                outcome = await RunOfficialRecoveryAsync(expectedRoot,
                    delegate(CancellationToken token, Action<int, long, long> progress)
                    {
                        return OfficialEngineRecovery.RecoverFromLocalZip(expectedRoot, zipPath, token,
                            delegate { return IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration); });
                    }, revision, contextGeneration);
            }
            else if (choice == OfficialRecoveryPromptChoice.Download)
            {
                if (string.IsNullOrWhiteSpace(suggestedTag))
                {
                    UiPrompt.Show(this, UiLanguage.T(
                        "未探测到当前引擎的可用官方版本号，无法自动选择同版官方包；请选择原版 ZIP，或在配置向导另选空目录安装官方 Basalt。",
                        "No usable official version was detected, so the matching package cannot be selected automatically. Choose the original ZIP or install official Basalt into a new empty folder."),
                        UiLanguage.T("暂时无法验证官方版本", "Verification temporarily unavailable"),
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return channel;
                }
                BasaltReleaseAsset asset = null;
                OfficialRecoveryOutcome metadataOutcome = null;
                updateButton.Text = UiLanguage.T("读取官方清单…", "Reading manifest…");
                updateButton.Invalidate();
                try
                {
                    BasaltReleaseAsset fetchedAsset = null;
                    OfficialRecoveryOutcome fetchedOutcome = await AwaitUpdateCheck<OfficialRecoveryOutcome>(
                        ct =>
                        {
                            BasaltReleaseAsset localAsset;
                            OfficialRecoveryOutcome result = OfficialEngineRecovery.FetchRecoveryAssetForDownload(
                                expectedRoot, suggestedTag, WindowsArchitecture.CurrentOs, ct,
                                out localAsset);
                            if (result != null && result.Success) fetchedAsset = localAsset;
                            return result;
                        },
                        BasaltUpdateCheckTimeoutMs, "官方发布清单检查超时");
                    if (fetchedOutcome != null && fetchedOutcome.Success)
                    {
                        asset = fetchedAsset;
                    }
                    else
                    {
                        metadataOutcome = fetchedOutcome ??
                            OfficialEngineRecovery.ClassifyManifestFetchFailure(suggestedTag,
                                new InvalidOperationException("官方发布清单检查未返回结果"));
                    }
                }
                catch (Exception ex)
                {
                    metadataOutcome = OfficialEngineRecovery.ClassifyManifestFetchFailure(
                        suggestedTag, ex);
                }
                if (IsDisposed || !IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration))
                    return channel;
                if (asset == null)
                {
                    if (metadataOutcome == null)
                    {
                        metadataOutcome = OfficialEngineRecovery.ClassifyManifestFetchFailure(
                            suggestedTag, new InvalidOperationException("无法读取官方发布清单。"));
                    }
                    bool metadataMissing = metadataOutcome.MissingManifest ||
                        metadataOutcome.Code == "manifest_missing";
                    bool metadataSignature = metadataOutcome.Code == "manifest_invalid";
                    string zh = (string.IsNullOrWhiteSpace(metadataOutcome.ErrorZh)
                            ? "无法读取官方发布清单。" : metadataOutcome.ErrorZh) +
                        "\n\n当前目录、文件与设置未改动，服务运行状态不受影响。" +
                        (metadataMissing ? "" :
                            (metadataSignature
                                ? "请确认所选版本与网络来源，或在配置向导另选空目录安装官方 Basalt 后切换。"
                                : "可检查网络后重试，或在配置向导另选空目录安装官方 Basalt 后切换。"));
                    string en = (string.IsNullOrWhiteSpace(metadataOutcome.ErrorEn)
                            ? "Could not read the official release manifest." : metadataOutcome.ErrorEn) +
                        "\n\nNothing was changed and the running service was not stopped." +
                        (metadataMissing ? "" :
                            (metadataSignature
                                ? " Check the release source, or install official Basalt into a new empty folder and switch."
                                : " Check the network and retry later, or install official Basalt into a new empty folder and switch."));
                    string title = metadataMissing
                        ? UiLanguage.T("历史版本缺少签名清单", "Historical release has no signed manifest")
                        : (metadataSignature
                            ? UiLanguage.T("官方清单校验失败", "Official manifest verification failed")
                            : UiLanguage.T("暂时无法验证官方版本", "Verification temporarily unavailable"));
                    UiPrompt.Show(this, UiLanguage.T(zh, en), title,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                    footerLabel.Text = metadataMissing
                        ? UiLanguage.T("该历史版本未提供官方签名清单，当前目录与设置未改动；旧目录可继续使用。",
                            "This historical release has no official signed manifest; nothing changed and the old folder can still be used.")
                        : UiLanguage.T("暂时无法验证官方版本，当前目录与设置未改动。",
                            "Verification temporarily unavailable; nothing was changed.");
                    return channel;
                }
                if (!IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration))
                {
                    return channel;
                }
                if (!OfficialRecoveryDownloadConfirmForm.Ask(this, suggestedTag, asset))
                {
                    return channel;
                }
                if (!IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration))
                {
                    return channel;
                }
                outcome = await RunOfficialRecoveryAsync(expectedRoot,
                    delegate(CancellationToken token, Action<int, long, long> progress)
                    {
                        return OfficialEngineRecovery.RecoverFromVerifiedAsset(expectedRoot,
                            suggestedTag, asset, progress, token,
                            delegate { return IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration); });
                    }, revision, contextGeneration);
            }
            if (IsDisposed) return channel;
            if (outcome == null)
            {
                return channel;
            }
            if (!IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration))
            {
                // A stale UI callback must not apply status or touch the UI for
                // an older task generation; disk metadata is already bound to
                // the verified plan and the next launch/check reads it back.
                return channel;
            }
            if (outcome.Success)
            {
                EngineChannelSnapshot refreshed = await Task.Run(
                    () => BasaltUpdateChecker.DetectChannel(expectedRoot, true));
                if (IsDisposed || !IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration))
                {
                    return channel;
                }
                if (refreshed == null || !refreshed.OfficialAuthenticated)
                {
                    ShowOfficialRecoveryFailure(new OfficialRecoveryOutcome
                    {
                        Code = "commit_failed",
                        ErrorZh = "官方身份记录未能通过回读确认，已保持未授权状态。",
                        ErrorEn = "The official identity record did not pass read-back verification; the folder remains unauthorized."
                    });
                    return channel;
                }
                engineChannel = refreshed;
                localBasaltVersion = "v" + refreshed.CompatibleVersion.TrimStart('v', 'V');
                GpuInfo.Invalidate();
                ApplyBasaltVersionLabel();
                SavePreferences();
                DiagnosticsLog.Record(new DiagnosticsEntry
                {
                    Level = "INFO",
                    Area = DiagnosticsArea.Update,
                    Operation = "验证当前官方版本",
                    Stage = "已恢复",
                    Message = "已验证当前目录与官方发布包核心文件一致，恢复官方更新资格",
                    Detail = refreshed.DiagnosticSummary()
                });
                footerLabel.ForeColor = Color.FromArgb(112, 176, 128);
                footerLabel.Text = UiLanguage.T("已恢复官方身份验证，正在重新检查可用更新…",
                    "Official identity restored; checking available updates…");
                UiPrompt.Show(this, UiLanguage.T(
                    "已验证当前目录的 exe 与启动核心文件和官方版本 " + outcome.Tag +
                    " 一致，已恢复此目录的官方更新资格。\n\n" +
                    "引擎本体、模型和配置均未修改；接下来会重新检查可用更新，真正升级前仍会再次确认。",
                    "Verified the installed exe and core startup files against official " + outcome.Tag +
                    ". Official update eligibility is restored for this folder.\n\n" +
                    "The engine body, models and configs were untouched. Available updates will be checked next; real upgrades still ask for confirmation."),
                    UiLanguage.T("官方身份已恢复", "Official identity restored"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return refreshed;
            }
            if (outcome.Cancelled)
            {
                footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                footerLabel.Text = UiLanguage.T(outcome.ErrorZh, outcome.ErrorEn);
                return channel;
            }
            ShowOfficialRecoveryFailure(outcome);
            return channel;
        }

        private void ShowOfficialRecoveryFailure(OfficialRecoveryOutcome outcome)
        {
            string reason = outcome == null ? "" : outcome.Error(UiLanguage.English);
            if (outcome != null && (outcome.MissingManifest || outcome.Code == "manifest_missing"))
            {
                string missingTitle = UiLanguage.T("历史版本缺少签名清单",
                    "Historical release has no signed manifest");
                string missingReason = string.IsNullOrWhiteSpace(reason)
                    ? UiLanguage.T(
                        "该官方版本未提供签名清单 release.json / release.json.minisig；当前目录与设置未改动。旧目录可继续使用，或在新空目录安装已签名官方最新版并指向原模型目录。",
                        "This official release does not publish the signed manifest release.json / release.json.minisig; nothing was changed. Keep using the old folder, or install the signed official latest build into a new empty folder and point it at the original models directory.")
                    : reason;
                footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                footerLabel.Text = UiLanguage.T("该历史版本未提供官方签名清单，当前目录与设置未改动；旧目录可继续使用。",
                    "This historical release has no official signed manifest; nothing changed and the old folder can still be used.");
                UiPrompt.Show(this, missingReason, missingTitle,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            bool mismatch = outcome != null && outcome.Mismatch;
            bool temporary = outcome != null && outcome.Temporary;
            string title = mismatch
                ? UiLanguage.T("与官方版本不匹配", "Does not match the official version")
                : (temporary ? UiLanguage.T("暂时无法验证官方版本", "Verification temporarily unavailable")
                    : UiLanguage.T("无法验证官方版本", "Could not verify official version"));
            string fallback = mismatch
                ? UiLanguage.T(
                    "\n\n当前目录、文件与设置未改动，此目录不会获得官方原位更新资格。请确认所选的是与旧版官方一致的原版 ZIP，或在配置向导另选空目录安装官方 Basalt 后切换。",
                    "\n\nNothing was changed and this folder will not gain in-place official updates. Confirm the ZIP matches the old official release, or install official Basalt into a new empty folder and switch.")
                : (temporary
                    ? UiLanguage.T(
                        "\n\n当前目录、文件与设置未改动。可稍后重试，或在配置向导另选空目录安装官方 Basalt 后切换。",
                        "\n\nNothing was changed. Retry later, or install official Basalt into a new empty folder and switch.")
                    : UiLanguage.T(
                        "\n\n当前目录、文件与设置未改动。请确认文件来源，或在配置向导另选空目录安装官方 Basalt 后切换。",
                        "\n\nNothing was changed. Check the source, or install official Basalt into a new empty folder and switch."));
            footerLabel.ForeColor = Color.FromArgb(214, 150, 120);
            footerLabel.Text = title + UiLanguage.T("；当前目录未改动。", "; nothing was changed.");
            UiPrompt.Show(this, reason + fallback, title,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private bool IsRecoveryTaskCurrent(string expectedRoot, int revision, int contextGeneration)
        {
            try
            {
                return revision == basaltStatusRevision &&
                    IsEngineContextCurrent(expectedRoot, contextGeneration);
            }
            catch
            {
                return false;
            }
        }

        private async Task<OfficialRecoveryOutcome> RunOfficialRecoveryAsync(string expectedRoot,
            Func<CancellationToken, Action<int, long, long>, OfficialRecoveryOutcome> action,
            int revision, int contextGeneration)
        {
            if (updateInProgress || busy || IsDisposed ||
                !IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration))
                return new OfficialRecoveryOutcome
                {
                    Cancelled = true,
                    Code = "stale_task",
                    ErrorZh = "官方版本验证任务已过期，未执行任何改动。",
                    ErrorEn = "The official verification task is stale; nothing was changed."
                };
            bool previousBusy = busy;
            updateInProgress = true;
            SetOperationBusy(true);
            updateCancelSource = new CancellationTokenSource();
            updateCancelAllowed = true;
            CancellationToken token = updateCancelSource.Token;
            try
            {
                SetUpdateBusy(
                    UiLanguage.T("正在验证官方版本", "Verifying official version"),
                    UiLanguage.T("只读核对 exe 与启动核心文件，不修改引擎本体、模型和配置…",
                        "Comparing exe and core startup files read-only; engine body, models and configs stay untouched…"));
                updateButton.Text = UiLanguage.T("正在验证官方版本…", "Verifying official version…");
                updateButton.Invalidate();
                var speed = new DownloadSpeedMonitor();
                speed.Reset(0);
                Action<int, long, long> progress = delegate(int percent, long received, long total)
                {
                    if (IsDisposed) return;
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            if (!updateInProgress || IsDisposed ||
                            !IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration)) return;
                            speed.Report(received);
                            DownloadSlowState slow = speed.Evaluate(percent >= 0, received >= 0);
                            string sizeText = total > 0
                                ? (received / 1048576.0).ToString("0.0") + "/" +
                                  (total / 1048576.0).ToString("0.0") + " MB"
                                : (received / 1048576.0).ToString("0.0") + " MB";
                            updateButton.Text = percent >= 0
                                ? UiLanguage.T("官方包 " + percent + "%", "Official package " + percent + "%")
                                : UiLanguage.T("官方包下载中…", "Downloading official package…");
                            detailLabel.Text = UiLanguage.T("只读核对准备 · ", "Read-only verification · ") + sizeText;
                            footerLabel.ForeColor = slow == DownloadSlowState.Slow
                                ? Color.FromArgb(224, 158, 126)
                                : Color.FromArgb(201, 161, 96);
                            footerLabel.Text = (slow == DownloadSlowState.Slow
                                    ? UiLanguage.T("下载较慢 · ", "Slow download · ")
                                    : UiLanguage.T("下载 ", "Download ")) +
                                (percent >= 0 ? percent + "% · " : "") + sizeText;
                            updateButton.Invalidate();
                        }));
                    }
                    catch
                    {
                    }
                };
                OfficialRecoveryOutcome outcome = await Task.Run(() => action(token, progress));
                updateCancelAllowed = false;
                updateInProgress = false;
                SetOperationBusy(previousBusy);
                if (!IsDisposed)
                {
                    updateButton.Enabled = true;
                    updateButton.Invalidate();
                }
                if (closeAfterUpdateCancel)
                {
                    CloseAfterStoppedUpdate();
                    return null;
                }
                return outcome;
            }
            catch (OperationCanceledException)
            {
                return new OfficialRecoveryOutcome
                {
                    Cancelled = true,
                    Code = "cancelled",
                    ErrorZh = "已取消官方版本验证，当前目录与设置未改动。",
                    ErrorEn = "Official version verification was cancelled; nothing was changed."
                };
            }
            catch (Exception ex)
            {
                return new OfficialRecoveryOutcome
                {
                    Code = "unexpected_error",
                    ErrorZh = "官方版本验证失败：" + (ex.Message ?? ex.GetType().Name) + "；当前目录与设置未改动。",
                    ErrorEn = "Official version verification failed: " + (ex.Message ?? ex.GetType().Name) +
                        "; nothing was changed."
                };
            }
            finally
            {
                updateCancelAllowed = false;
                if (updateCancelSource != null)
                {
                    try { updateCancelSource.Dispose(); } catch { }
                    updateCancelSource = null;
                }
                updateInProgress = false;
                if (!IsDisposed)
                {
                    SetOperationBusy(previousBusy);
                    updateButton.Enabled = true;
                    updateButton.Invalidate();
                }
            }
        }

        private async Task RefreshLocalBasaltVersionAsync()
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                ApplyBasaltVersionLabel();
                return;
            }
            string scannedRoot = root;
            int contextGeneration = engineContextGeneration;
            try
            {
                // Always verify the engine on disk once at launch. An update
                // that ran while the service was stopped may not have saved
                // the cached preference yet, and a manually replaced engine
                // would otherwise keep showing the old version forever.
                EngineChannelSnapshot detected = await Task.Run(
                    () => BasaltUpdateChecker.DetectChannel(scannedRoot, true));
                if (!IsEngineContextCurrent(scannedRoot, contextGeneration))
                {
                    return;
                }
                engineChannel = detected;
                detected = await TryAutoRecoverOfficialAsync(detected);
                if (!IsEngineContextCurrent(scannedRoot, contextGeneration))
                {
                    return;
                }
                engineChannel = detected;
                string version = detected.IsCommunity
                    ? detected.DisplayVersion
                    : (detected.CompatibleVersion.Length > 0
                        ? "v" + detected.CompatibleVersion.TrimStart('v', 'V')
                        : BasaltUpdateChecker.ReadLocalVersion(scannedRoot));
                if (string.IsNullOrWhiteSpace(version))
                {
                    ApplyBasaltVersionLabel();
                    return;
                }
                if (!IsEngineContextCurrent(scannedRoot, contextGeneration)) return;
                bool changed = !string.Equals(version, localBasaltVersion,
                    StringComparison.OrdinalIgnoreCase);
                localBasaltVersion = version;
                ApplyBasaltVersionLabel();
                if (changed)
                {
                    SavePreferences();
                }
            }
            catch
            {
                if (IsEngineContextCurrent(scannedRoot, contextGeneration))
                    ApplyBasaltVersionLabel();
            }
        }

        internal static async Task<T> AwaitUpdateCheck<T>(
            Func<CancellationToken, T> check, int timeoutMs, string timeoutMessage)
        {
            using (var deadline = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    T result = await Task.Run(() => check(deadline.Token));
                    deadline.Token.ThrowIfCancellationRequested();
                    return result;
                }
                catch (OperationCanceledException ex)
                {
                    if (!deadline.IsCancellationRequested) throw;
                    throw new TimeoutException(timeoutMessage, ex);
                }
            }
        }

        private async Task CheckForUpdatesAsync(bool manual = false)
        {
            if (updateCheckRunning || updateInProgress || busy || setupOpen)
            {
                return;
            }

            // Do not hit the Basalt release feed on every launch. The console
            // still checks once a day in the background; the visible update
            // button remains a manual, always-on-demand entry point.
            updateCheckRunning = true;
            int revision = ++basaltStatusRevision;
            string checkRoot = root;
            int contextGeneration = engineContextGeneration;
            if (manual)
            {
                updateButton.Enabled = false;
                updateButton.Text = UiLanguage.T("正在检查更新…", "Checking for updates…");
                updateButton.Invalidate();
            }
            try
            {
                string local = localBasaltVersion;
                EngineChannelSnapshot channel = engineChannel;
                if (channel == null || !channel.ProbeAttempted ||
                    !string.Equals(EngineChannelDetector.NormalizeRoot(channel.Root),
                        EngineChannelDetector.NormalizeRoot(checkRoot), StringComparison.OrdinalIgnoreCase) ||
                    !ExeMetadataMatches(checkRoot, channel.Identity))
                {
                    channel = await Task.Run(() => BasaltUpdateChecker.DetectChannel(checkRoot, true));
                    if (!IsEngineContextCurrent(checkRoot, contextGeneration)) return;
                    if (channel != null && string.Equals(EngineChannelDetector.NormalizeRoot(channel.Root),
                        EngineChannelDetector.NormalizeRoot(checkRoot), StringComparison.OrdinalIgnoreCase))
                    {
                        engineChannel = channel;
                    }
                }
                string checkKey = channel.Kind.ToString() + "|" + EngineOperationTokens.HashRootIdentity(checkRoot);
                if (!manual && checkKey == lastEngineCheckKey &&
                    DateTime.UtcNow - lastBasaltUpdateCheckUtc < BasaltUpdateCheckInterval) return;
                if (!channel.IsCommunity) channel = await TryAutoRecoverOfficialAsync(channel);
                if (!IsEngineContextCurrent(checkRoot, contextGeneration)) return;
                local = localBasaltVersion;
                if (channel.IsCommunity)
                {
                    local = channel.DisplayVersion;
                    localBasaltVersion = local;
                }
                else if (string.IsNullOrWhiteSpace(local))
                {
                    local = await Task.Run(() => BasaltUpdateChecker.ReadLocalVersion(checkRoot));
                    if (!IsEngineContextCurrent(checkRoot, contextGeneration)) return;
                    localBasaltVersion = local;
                }
                if (!manual)
                {
                    ApplyBasaltVersionLabel();
                }

                if (channel.IsConfirmed && channel.IsCommunity)
                {
                    string installed = CommunityUpdates.InstalledTag(channel);
                    Version current = CommunityUpdates.VersionOf(channel.Kind, installed);
                    CommunityEngineRelease next = await AwaitUpdateCheck<CommunityEngineRelease>(
                        ct => CommunityUpdates.Latest(channel.Kind, ct), BasaltUpdateCheckTimeoutMs,
                        "社区引擎版本检查超时");
                    if (!IsEngineContextCurrent(checkRoot, contextGeneration)) return;
                    EngineChannelSnapshot now = EngineChannelDetector.Detect(checkRoot, false);
                    if (!now.IsConfirmed || now.Kind != channel.Kind ||
                        !now.Identity.SameFileIdentity(channel.Identity)) return;
                    basaltUpdateAvailable = CommunityUpdates.VersionOf(next.Channel, next.Tag) > current;
                    pendingCommunity = basaltUpdateAvailable ? next : null;
                    latestReleaseTag = basaltUpdateAvailable ? next.Tag : null;
                    latestBasaltPublishedAt = null;
                    lastEngineCheckKey = checkKey;
                    lastBasaltUpdateCheckUtc = DateTime.UtcNow;
                    SavePreferences();
                    RefreshUpdateNotice();
                    if (basaltUpdateAvailable)
                    {
                        updateButton.Text = channel.LabelZh + " → " + next.Tag;
                        updateButton.ForeColor = Color.FromArgb(246, 183, 89);
                        updateButton.BorderColor = Color.FromArgb(92, 68, 35);
                    }
                    else if (manual)
                    {
                        updateButton.Text = channel.LabelZh + " " + installed;
                        footerLabel.Text = UiLanguage.T("没有可用更新", "No updates available");
                        ResetBasaltStatusLater(revision);
                    }
                    return;
                }
                pendingCommunity = null;
                EngineUpdatePolicy channelPolicy = EngineChannelDetector.PolicyFor(channel);
                if (!channelPolicy.AllowOfficialCheck)
                {
                    DiagnosticsLog.Record(new DiagnosticsEntry
                    {
                        Level = "INFO",
                        Area = DiagnosticsArea.Update,
                        Operation = "检查 Basalt 更新",
                        Stage = "已跳过",
                        Message = channelPolicy.ReasonZh,
                        Detail = channel.DiagnosticSummary()
                    });
                    latestReleaseTag = null;
                    latestBasaltPublishedAt = null;
                    basaltUpdateAvailable = false;
                    lastBasaltUpdateCheckUtc = DateTime.UtcNow;
                    SavePreferences();
                    RefreshUpdateNotice();
                    if (manual)
                    {
                        ApplyBasaltVersionLabel();
                        string reason = UiLanguage.T(channelPolicy.ReasonZh, channelPolicy.ReasonEn);
                        if (!string.IsNullOrWhiteSpace(channel.SourceRepository))
                        {
                            reason += "（" + channel.SourceRepository + (string.IsNullOrWhiteSpace(channel.SourceTag)
                                ? "" : " · " + channel.SourceTag) + "）";
                        }
                        footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                        footerLabel.Text = reason;
                        updateButton.ForeColor = Color.FromArgb(146, 158, 172);
                        updateButton.BorderColor = Color.Transparent;
                    }
                    return;
                }

                if (!IsEngineContextCurrent(checkRoot, contextGeneration)) return;
                BasaltReleaseInfo release = await AwaitUpdateCheck<BasaltReleaseInfo>(
                    BasaltUpdateChecker.FetchLatestRelease,
                    BasaltUpdateCheckTimeoutMs,
                    "Basalt 版本检查超时");
                if (!IsEngineContextCurrent(checkRoot, contextGeneration)) return;
                lastEngineCheckKey = checkKey;
                latestReleaseTag = release.Tag;
                latestBasaltPublishedAt = release.PublishedAt;
                lastBasaltUpdateCheckUtc = DateTime.UtcNow;
                SavePreferences();

                bool updateAvailable = string.IsNullOrWhiteSpace(local) ||
                    BasaltUpdateChecker.CompareVersions(release.Tag, local) > 0;
                basaltUpdateAvailable = updateAvailable;
                RefreshUpdateNotice();
                if (updateAvailable)
                {
                    updateButton.Text = string.IsNullOrWhiteSpace(local)
                        ? release.Tag + UiLanguage.T(" · 在线安装", " · Install")
                        : BasaltShortVersionLabel() + " → " + release.Tag;
                    updateButton.ForeColor = Color.FromArgb(246, 183, 89);
                    updateButton.BorderColor = Color.FromArgb(92, 68, 35);
                }
                else if (manual)
                {
                    int comparison = BasaltUpdateChecker.CompareVersions(release.Tag, local);
                    if (comparison < 0)
                    {
                        updateButton.Text = BasaltVersionLabel() + (UiLanguage.English
                            ? " · Local is newer"
                            : " · 本地较新");
                        ResetBasaltStatusLater(revision);
                        footerLabel.ForeColor = Color.FromArgb(88, 101, 116);
                        footerLabel.Text = UiLanguage.T(
                            "本地 Basalt 版本较新 (" + local + ")",
                            "Local Basalt is newer (" + local + ")");
                    }
                    else
                    {
                        updateButton.Text = BasaltLatestVersionLabel();
                        ResetBasaltStatusLater(revision);
                        footerLabel.ForeColor = Color.FromArgb(88, 101, 116);
                        footerLabel.Text = UiLanguage.T(
                            "Basalt 已是最新版本 " + local,
                            "Basalt is up to date (" + local + ")");
                    }
                    updateButton.ForeColor = Color.FromArgb(146, 158, 172);
                    updateButton.BorderColor = Color.Transparent;
                }
                else
                {
                    ApplyBasaltVersionLabel();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("update check failed: " + ex.Message);
                if (!IsEngineContextCurrent(checkRoot, contextGeneration)) return;
                if (manual)
                {
                    string reason = DescribeUpdateError(ex);
                    updateButton.Text = UiLanguage.T("Basalt 更新失败 · 重试",
                        "Basalt update failed · Retry");
                    updateButton.ForeColor = Color.FromArgb(224, 158, 126);
                    updateButton.BorderColor = Color.FromArgb(92, 58, 46);
                    footerLabel.ForeColor = Color.FromArgb(214, 150, 120);
                    footerLabel.Text = UiLanguage.English
                        ? "Update check failed: " + reason + ". Click the Basalt button to retry."
                        : "更新检查失败：" + reason + "，点 Basalt 按钮重试";
                }
                else
                {
                    // Background checks never touch the foreground: a blocked
                    // GitHub connection at startup must not replace the version
                    // button or footer with a retry prompt. Only manual checks
                    // surface this failure; background ones go to the log.
                    DiagnosticsLog.Record(new DiagnosticsEntry
                    {
                        Level = "WARN",
                        Area = DiagnosticsArea.Update,
                        Operation = "后台检查 Basalt 更新",
                        Stage = "失败",
                        Message = DescribeUpdateError(ex),
                        Detail = ex.ToString()
                    });
                }
            }
            finally
            {
                updateCheckRunning = false;
                if (!IsDisposed)
                {
                    updateButton.Enabled = true;
                    if (IsEngineContextCurrent(checkRoot, contextGeneration))
                    {
                        if (!manual && !basaltUpdateAvailable)
                        {
                            ApplyBasaltVersionLabel();
                        }
                        updateButton.Invalidate();
                    }
                }
            }
        }

        private async Task RunOnlineUpdateAsync(string tag)
        {
            if (updateInProgress || string.IsNullOrWhiteSpace(tag))
            {
                return;
            }
            EngineChannelSnapshot updateChannel = EngineChannelDetector.Detect(root, false);
            EngineUpdatePolicy updatePolicy = EngineChannelDetector.PolicyFor(updateChannel);
            CommunityEngineRelease community = pendingCommunity;
            if (community != null && (!updateChannel.IsConfirmed || updateChannel.Kind != community.Channel ||
                community.Tag != tag || CommunityUpdates.VersionOf(community.Channel, tag) <=
                    CommunityUpdates.VersionOf(community.Channel, CommunityUpdates.InstalledTag(updateChannel))))
            {
                pendingCommunity = null;
                latestReleaseTag = null;
                basaltUpdateAvailable = false;
                await CheckForUpdatesAsync(true);
                return;
            }
            if (community == null && !updatePolicy.AllowOfficialOverwrite)
            {
                updateChannel = await Task.Run(() => BasaltUpdateChecker.DetectChannel(root, true));
                updatePolicy = EngineChannelDetector.PolicyFor(updateChannel);
            }
            if (community == null && !updatePolicy.AllowOfficialOverwrite)
            {
                UiPrompt.Show(this,
                    UiLanguage.T(updatePolicy.ReasonZh, updatePolicy.ReasonEn) + "\n\n" +
                    UiLanguage.T(updatePolicy.MigrationZh, updatePolicy.MigrationEn),
                    "Basalt 控制台 · 在线更新",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // Clicking the update entry is already the user's confirmation:
            // start the one-click update directly without a second dialog.
            updateInProgress = true;
            SetOperationBusy(true);
            bool wasRunning = running || HasBasaltListener();
            BasaltPreparedUpdate prepared = null;
            string finalFooter = null;
            Color finalFooterColor = Color.Empty;
            Exception updateError = null;
            try
            {
                updateCancelSource = new CancellationTokenSource();
                updateCancelAllowed = true;
                CancellationToken cancelToken = updateCancelSource.Token;
                SetUpdateBusy("正在在线更新", "正在获取 " + tag + " 更新包…");
                updateButton.Text = "Basalt 准备更新…";

                var engineSpeed = new DownloadSpeedMonitor();
                engineSpeed.Reset(0);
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
                            engineSpeed.Report(received);
                            DownloadSlowState slow = engineSpeed.Evaluate(percent >= 0, received >= 0);
                            UpdateDownloadProgress(percent, received, total,
                                slow == DownloadSlowState.Slow);
                        }));
                    }
                    catch
                    {
                    }
                };

                Action<SetupProgressUpdate> dependencies = delegate(SetupProgressUpdate update)
                {
                    if (IsDisposed || update == null)
                    {
                        return;
                    }
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            string text = "第 " + update.Step + " / " + SetupSteps.Count +
                                " 步 · " + (string.IsNullOrWhiteSpace(update.Action)
                                    ? SetupSteps.Action(update.Step) : update.Action);
                            if (!string.IsNullOrWhiteSpace(update.Component))
                            {
                                text += " · " + update.Component;
                            }
                            if (update.Slow)
                            {
                                footerLabel.Text = "下载较慢。可换网络或开启加速后重试。";
                                footerLabel.ForeColor = Color.FromArgb(224, 158, 126);
                            }
                            else
                            {
                                footerLabel.Text = "正在配置 Python 与 CUDA 环境…";
                                footerLabel.ForeColor = Color.FromArgb(201, 161, 96);
                            }
                            detailLabel.Text = text;
                            TrayHost.Update(this, text);
                        }));
                    }
                    catch
                    {
                    }
                };

                prepared = await Task.Run(
                    () => community != null ? BasaltUpdater.PrepareCommunity(community, progress, root, dependencies, cancelToken) :
                    BasaltUpdater.PrepareForChannel(tag, progress, root, dependencies, cancelToken,
                        EngineWriteKind.OfficialUpdate));

                updateCancelAllowed = false;
                if (closeAfterUpdateCancel)
                {
                    throw new OperationCanceledException(cancelToken);
                }

                if (wasRunning)
                {
                    TrayHost.RestoreIfBackground();
                    SetUpdateBusy("正在停止旧服务", "更新完成后会自动重启 " +
                        Contexts[selectedContext].Label + "。");
                    stopReasonHint = "restart";
                    bool stopped = await StopServerInternalAsync();
                    if (!stopped)
                    {
                        throw new InvalidOperationException(
                            "无法停止 " + ServerEndpoint.Port + " 上的旧服务，更新已取消");
                    }
                    running = false;
                    loaded = false;
                    requestBusy = false;
                    SetStopped();
                }

                SetUpdateBusy("正在安装更新", "正在替换 " + tag + " 引擎文件…");
                updateButton.Text = "Basalt 安装中…";
                TrayHost.Update(this, updateButton.Text);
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
                pendingCommunity = null;
                latestReleaseTag = community == null ? tag : null;
                InvalidateEngineCaches();
                SavePreferences();
                updateButton.Text = "已更新到 " + tag;
                updateButton.ForeColor = Color.FromArgb(78, 211, 154);
                updateButton.BorderColor = Color.FromArgb(42, 92, 74);

                if (wasRunning)
                {
                    ShowServiceRestart(false);
                    SetUpdateBusy("正在重启服务", "更新完成，正在重新加载 " +
                        Contexts[selectedContext].Label + "…");
                    bool restarted = false;
                    StartupOutcome updateOutcome = StartupOutcome.Failed;
                    try
                    {
                        updateOutcome = await StartServerInternalAsync();
                        restarted = updateOutcome == StartupOutcome.Ready;
                    }
                    catch (Exception ex)
                    {
                        ShowStartupException(ex);
                        restarted = false;
                    }
                    if (restarted)
                    {
                        finalFooter = "已在线更新到 " + tag + "，服务已自动重启";
                        finalFooterColor = Color.FromArgb(78, 211, 154);
                    }
                    else if (updateOutcome == StartupOutcome.Cancelled &&
                        !lastStartupCleanupFailed)
                    {
                        finalFooter = "已更新到 " + tag + "，已取消启动服务；点“启动服务”可再次启动";
                        finalFooterColor = Color.FromArgb(240, 166, 58);
                    }
                    else if (updateOutcome == StartupOutcome.Cancelled)
                    {
                        finalFooter = "已更新到 " + tag + "，取消启动后清理未完成，请手动停止服务";
                        finalFooterColor = Color.FromArgb(219, 132, 132);
                    }
                    else
                    {
                        finalFooter = "已更新到 " + tag + "，但服务启动失败，请点“启动服务”";
                        finalFooterColor = Color.FromArgb(240, 166, 58);
                    }
                }
                else
                {
                    finalFooter = "已在线更新到 " + tag;
                    finalFooterColor = Color.FromArgb(78, 211, 154);
                }
                TrayHost.Notify(UiLanguage.T("Basalt 在线更新完成", "Basalt update complete") + " · " + tag);
            }
            catch (OperationCanceledException)
            {
                Debug.WriteLine("online update stopped by user");
                updateButton.Text = "Basalt 更新已停止";
                TrayHost.Update(this, updateButton.Text);
                updateButton.ForeColor = Color.FromArgb(201, 161, 96);
                updateButton.BorderColor = Color.FromArgb(92, 68, 35);
                finalFooter = "已停止更新，引擎文件没有改动。";
                finalFooterColor = Color.FromArgb(201, 161, 96);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("online update failed: " + ex.Message);
                updateError = ex;
                string reason = DescribeUpdateError(ex);
                if (string.IsNullOrWhiteSpace(reason) ||
                    reason == "无法读取 GitHub 更新信息")
                {
                    reason = ex.Message;
                }
                updateButton.Text = "Basalt 更新失败 · 重试";
                TrayHost.Update(this, updateButton.Text);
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
                updateCancelAllowed = false;
                if (updateCancelSource != null)
                {
                    updateCancelSource.Dispose();
                    updateCancelSource = null;
                }
                updateInProgress = false;
                SetOperationBusy(false);
                updateButton.Enabled = true;
                launcherUpdateButton.Enabled = true;
            }

            if (updateError != null && !IsDisposed && !closeAfterUpdateCancel)
            {
                FailureDialog.ShowError(this, UiLanguage.T("Basalt 在线更新失败", "Basalt update failed"),
                    tag, updateError, DiagnosticsArea.Update, DiagnosticsLog.LauncherLogPath(root));
            }

            if (closeAfterUpdateCancel)
            {
                CloseAfterStoppedUpdate();
                return;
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
            basaltUpdateAvailable = false;
            RefreshUpdateNotice();
            ApplyBasaltVersionLabel();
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
            gpuButton.Enabled = false;
            agentButton.Enabled = false;
            setupButton.Enabled = false;
            openButton.Enabled = false;
            // The active update button stays enabled so its progress text keeps
            // full contrast; its click handler already ignores busy states.
            updateButton.Enabled = updateInProgress;
            launcherUpdateButton.Enabled = launcherUpdateInProgress;
            SetContextButtonsEnabled(false);
        }

        private void UpdateDownloadProgress(int percent, long received, long total, bool slow)
        {
            if (!updateInProgress)
            {
                return;
            }
            string receivedText = (received / 1048576.0).ToString("0.0");
            string totalText = total <= 0 ? "?" : (total / 1048576.0).ToString("0.0");
            string sizeText = total > 0
                ? receivedText + "/" + totalText + " MB"
                : receivedText + " MB";
            if (percent >= 0)
            {
                updateButton.Text = "Basalt 下载 " + percent + "%";
                TrayHost.Update(this, updateButton.Text);
                detailLabel.Text = "更新包 " + percent + "% · " +
                    receivedText + " / " + totalText + " MB";
            }
            else
            {
                updateButton.Text = "Basalt 下载中…";
                detailLabel.Text = "已下载 " + receivedText + " MB";
            }
            // Keep the footer compact: percent plus size instead of a long
            // version sentence, so the bottom row stays readable at 800px.
            footerLabel.Text = percent >= 0
                ? (slow ? "下载较慢 " : "下载 ") + percent + "% · " + sizeText
                : (slow ? "下载较慢 · " : "") + "已下载 " + sizeText;
            footerLabel.ForeColor = slow
                ? Color.FromArgb(224, 158, 126)
                : Color.FromArgb(201, 161, 96);
            if (slow)
            {
                footerTip.SetToolTip(footerLabel, "下载较慢。可换网络或开启加速后重试。");
            }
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
                if (current is TimeoutException)
                {
                    return "连接 GitHub 超时，请检查网络或加速器";
                }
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
                ServerState live = null;
                if (running)
                {
                    await Task.Yield();
                    live = await Task.Run(() => FetchState());
                    if (live != null)
                    {
                        lastState = live;
                        if (live.Context > 0)
                        {
                            liveContextTokens = live.Context;
                            selectedContext = ContextIndexFor(live.Context);
                            UpdateContextSelection();
                        }
                    }
                }

                bool lanActive = running && lanServiceStateKnown
                    ? lanServiceShareEnabled
                    : lanShareEnabled;
                if (lanActive && unreadableLanKey && string.IsNullOrWhiteSpace(lanServiceApiKey))
                {
                    UiPrompt.Show(this, "原 API Key 无法解密，请先在局域网共享中重新设置密钥。",
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                string apiKey = lanActive
                    ? ((running && lanServiceStateKnown && lanServiceShareEnabled)
                        ? (string.IsNullOrWhiteSpace(lanServiceApiKey)
                            ? (string.IsNullOrWhiteSpace(lanApiKey) ? "local" : lanApiKey)
                            : lanServiceApiKey)
                        : EnsureLanApiKey())
                    : "local";

                long contextTokens;
                BasaltModelInfo cachedInfo = null;
                if (liveContextTokens > 0)
                {
                    contextTokens = liveContextTokens;
                }
                else if (string.IsNullOrWhiteSpace(selectedModelPath) ||
                         BasaltModelInspector.TryGetCached(selectedModelPath, out cachedInfo))
                {
                    contextTokens = SelectedTokens(cachedInfo);
                }
                else
                {
                    contextTokens = await Task.Run(() => SelectedTokens(ContextPresets.Inspect(selectedModelPath)));
                }
                if (IsDisposed || Disposing) return;
                using (var dialog = new AgentConfigForm(
                    ServerEndpoint.ApiBaseUrl,
                    apiKey,
                    string.IsNullOrWhiteSpace(modelId) ? "Qwen4-35B-A3B" : modelId,
                    contextTokens))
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
            catch (Exception ex)
            {
                FailureDialog.ShowError(this, "Agent 配置失败", "", ex, DiagnosticsArea.Config, DiagnosticsLog.LauncherLogPath(root));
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
                if (!string.IsNullOrWhiteSpace(lanCredentialWarning))
                {
                    UiPrompt.Show(this, lanCredentialWarning, "API Key 保护",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                bool actualKnown = running && lanServiceStateKnown;
                bool initialShare = actualKnown ? lanServiceShareEnabled : lanShareEnabled;
                string key = actualKnown && lanServiceShareEnabled
                    ? (lanServiceApiKey ?? "")
                    : (lanShareEnabled ? (lanApiKey ?? "") : (lanApiKey ?? ""));
                string initialKey = key;
                using (var dialog = new LanShareForm(initialShare, key, running, modelId,
                           ServerEndpoint.Port, actualKnown && lanServiceShareEnabled,
                           actualKnown))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                    {
                        return;
                    }

                    string pendingKey = (dialog.ApiKey ?? "").Trim();
                    if (dialog.ShareEnabled && string.IsNullOrWhiteSpace(pendingKey))
                    {
                        pendingKey = LanShareNetwork.NewKey();
                    }
                    bool shareChanged = dialog.ShareEnabled != initialShare;
                    bool keyChanged = !string.Equals(pendingKey, initialKey,
                        StringComparison.Ordinal);
                    bool shouldPrompt = LanShareNetwork.ShouldPromptCredential(
                        pendingKey, initialKey, dialog.ShareEnabled, shareChanged);
                    bool changed = shareChanged || keyChanged;
                    if (!changed)
                    {
                        return;
                    }

                    if (unreadableLanKey && keyChanged &&
                        UiPrompt.Show(this, "原 API Key 无法解密。确认使用新密钥覆盖原密钥吗？", Text,
                            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                            != DialogResult.Yes) return;

                    bool wasRunning = running;
                    if (wasRunning && (shareChanged || dialog.ShareEnabled))
                    {
                        string action = dialog.ShareEnabled ? "开启" : "关闭";
                        var answer = UiPrompt.Show(this,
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
                    bool previousServiceKnown = lanServiceStateKnown;
                    bool previousServiceEnabled = lanServiceShareEnabled;
                    string previousServiceKey = lanServiceApiKey;
                    if (wasRunning && !shareChanged && !dialog.ShareEnabled)
                    {
                        // A custom key can be prepared while sharing stays off.
                        // The local-only service does not use it, so no restart.
                        lanShareEnabled = false;
                        lanApiKey = pendingKey;
                        if (!SavePreferencesCore(keyChanged))
                        {
                            lanShareEnabled = previousEnabled;
                            lanApiKey = previousKey;
                            UpdateLanShareButton();
                            SetError("无法保存 API Key，请检查控制台目录写入权限。");
                            return;
                        }
                        lanServiceShareEnabled = false;
                        lanServiceApiKey = null;
                        UpdateLanShareButton();
                        footerLabel.Text = UiLanguage.T("API Key 已保存 · 开启共享后使用",
                            "API key saved · used when sharing is enabled");
                        footerLabel.ForeColor = Color.FromArgb(88, 101, 116);
                        return;
                    }

                    if (!wasRunning)
                    {
                        // No service to restart: commit the saved startup choice,
                        // but never claim it is already reachable.
                        lanShareEnabled = dialog.ShareEnabled;
                        lanApiKey = pendingKey;
                        if (!SavePreferencesCore(keyChanged))
                        {
                            lanShareEnabled = previousEnabled;
                            lanApiKey = previousKey;
                            UpdateLanShareButton();
                            SetError("无法保存局域网共享设置，请检查控制台目录写入权限。");
                            return;
                        }
                        lanServiceStateKnown = false;
                        lanServiceShareEnabled = false;
                        lanServiceApiKey = null;
                        UpdateLanShareButton();
                        footerLabel.Text = lanShareEnabled
                            ? UiLanguage.T("局域网共享已保存 · 启动服务后生效",
                                "LAN sharing saved · start the service to apply")
                            : UiLanguage.T("局域网共享已关闭", "LAN sharing is off");
                        footerLabel.ForeColor = lanShareEnabled
                            ? Color.FromArgb(201, 161, 96)
                            : Color.FromArgb(88, 101, 116);
                        if (shouldPrompt)
                        {
                            await PromptAgentCredentialUpdateAsync(keyChanged,
                                dialog.ShareEnabled);
                        }
                        return;
                    }

                    SetOperationBusy(true);
                    try
                    {
                        ShowServiceRestart(false);
                        stopReasonHint = "restart";
                        bool stopped = await StopServerInternalAsync();
                        if (!stopped)
                        {
                            // The old service is still listening. Do not persist
                            // the pending switch/key; keep the old service's
                            // actual identity for polling and UI status.
                            running = PortOpen();
                            loaded = false;
                            requestBusy = false;
                            lanServiceStateKnown = previousServiceKnown && running;
                            lanServiceShareEnabled = previousServiceEnabled;
                            lanServiceApiKey = previousServiceKey;
                            UpdateLanShareButton();
                            SetError("停止服务失败，局域网共享设置未应用。旧服务仍在运行，当前共享状态" +
                                (lanServiceStateKnown
                                    ? (lanServiceShareEnabled ? "为已开启。" : "为关闭。")
                                    : "未知。"));
                            if (running)
                            {
                                ApplyServiceButton(true, true,
                                    UiLanguage.T("停止服务", "Stop service"));
                                gpuButton.Enabled = true;
                                openButton.Enabled = true;
                                detailLabel.Text =
                                    "停止服务失败，旧服务仍在运行；设置未保存，请重试停止。";
                            }
                            return;
                        }
                        running = false;
                        loaded = false;
                        requestBusy = false;
                        lanServiceStateKnown = false;
                        lanServiceShareEnabled = false;
                        lanServiceApiKey = null;

                        // Apply the pending values in memory only. They are not
                        // written to control_prefs.ini until a correctly bound
                        // and authenticated service has started.
                        lanShareEnabled = dialog.ShareEnabled;
                        lanApiKey = pendingKey;
                        string failure = null;
                        bool started = false;
                        Exception startError = null;
                        try
                        {
                            StartupOutcome lanOutcome = await StartServerInternalAsync(false);
                            if (lanOutcome == StartupOutcome.Cancelled)
                            {
                                bool cleanupFailed = lastStartupCleanupFailed;
                                lanShareEnabled = previousEnabled;
                                lanApiKey = previousKey;
                                if (cleanupFailed)
                                {
                                    running = PortOpen(ServerEndpoint.Port, 150);
                                    lanServiceStateKnown = false;
                                    lanServiceShareEnabled = false;
                                    lanServiceApiKey = null;
                                    UpdateLanShareButton();
                                    SetError(UiLanguage.T(
                                        "已取消启动，但本次服务未能完全清理，可能仍在运行；未恢复旧服务，请手动停止后重试。",
                                        "Start cancelled, but this attempt could not be fully cleaned up and may still be running; the old service was not restored. Stop it manually and retry."));
                                    return;
                                }
                                running = loaded = requestBusy = false;
                                bool lanRestored = await RestoreLanServiceAfterFailureAsync(
                                    previousEnabled, previousKey, true);
                                UpdateLanShareButton();
                                SetError(lanRestored
                                    ? UiLanguage.T("已取消启动，已按旧设置恢复服务。",
                                        "Start cancelled; previous LAN settings restored.")
                                    : UiLanguage.T("已取消启动，但旧服务未能恢复，请检查日志。",
                                        "Start cancelled, but the previous service could not be restored; check the log."));
                                return;
                            }
                            started = lanOutcome == StartupOutcome.Ready;
                            if (!started || !await Task.Run(() => VerifyLanShareState(
                                dialog.ShareEnabled, pendingKey, ServerEndpoint.Port)))
                                failure = "新共享设置未通过启动、监听或鉴权检查。";
                            else if (!SavePreferencesCore(keyChanged))
                                failure = "无法保存局域网共享设置。";
                        }
                        catch (Exception ex) { failure = ex.Message; startError = ex; }

                        if (failure != null)
                        {
                            // Never launch a second server over an unverified listener.
                            stopReasonHint = "rollback";
                            bool stoppedNew = !PortOpen() || await StopServerInternalAsync();
                            lanShareEnabled = previousEnabled;
                            lanApiKey = previousKey;
                            if (!stoppedNew)
                            {
                                running = started || HasBasaltListener();
                                lanServiceStateKnown = running && started;
                                lanServiceShareEnabled = lanServiceStateKnown && ListeningOnAnyAddress(ServerEndpoint.Port);
                                lanServiceApiKey = lanServiceShareEnabled ? pendingKey : null;
                                SetError(failure + "新服务未完全停止，未启动第二个服务。请手动停止后重试。");
                                ShowLanFailure(startError, failure, started);
                                return;
                            }
                            running = loaded = requestBusy = false;
                            bool restored = await RestoreLanServiceAfterFailureAsync(previousEnabled, previousKey, true);
                            UpdateLanShareButton();
                            SetError(failure + (restored ? "已按旧设置恢复服务。" : "旧服务未能恢复，请检查日志。"));
                            ShowLanFailure(startError, failure, started);
                            return;
                        }

                        lanServiceStateKnown = true;
                        lanServiceShareEnabled = dialog.ShareEnabled;
                        lanServiceApiKey = dialog.ShareEnabled ? pendingKey : null;
                        UpdateLanShareButton();
                        footerLabel.Text = dialog.ShareEnabled
                            ? UiLanguage.T("局域网共享已开启 · 已通过监听与鉴权检查",
                                "LAN sharing is on · listener and auth verified")
                            : UiLanguage.T("局域网共享已关闭 · 服务仅本机可访问",
                                "LAN sharing is off · service is local-only");
                        footerLabel.ForeColor = dialog.ShareEnabled
                            ? Color.FromArgb(78, 211, 154)
                            : Color.FromArgb(88, 101, 116);
                    }
                    finally
                    {
                        SetOperationBusy(false);
                        SetContextButtonsEnabled(true);
                    }
                    if (shouldPrompt)
                    {
                        await PromptAgentCredentialUpdateAsync(keyChanged,
                            dialog.ShareEnabled);
                    }
                }
            }
            catch (Exception ex)
            {
                SetError("局域网共享设置失败：" + ex.Message);
                ShowStartupException(ex, "局域网共享失败");
            }
            finally
            {
                lanDialogOpening = false;
                UpdateLanShareButton();
            }
        }

        private async Task<bool> RestoreLanServiceAfterFailureAsync(bool enabled, string key,
            bool restart)
        {
            lanShareEnabled = enabled;
            lanApiKey = key;
            lanServiceStateKnown = false;
            lanServiceShareEnabled = false;
            lanServiceApiKey = null;
            if (!restart) return true;
            ShowServiceRestart(true);
            StartupOutcome startedOutcome = await StartServerInternalAsync(false, false);
            if (startedOutcome != StartupOutcome.Ready) return false;
            return VerifyLanShareState(enabled, key, ServerEndpoint.Port);
        }

        private async Task PromptAgentCredentialUpdateAsync(bool keyChanged,
            bool shareEnabled)
        {
            string message;
            if (!shareEnabled)
            {
                message = "局域网共享已关闭。\n\n" +
                    "本机 Agent 已回到 local；其他设备将无法继续通过共享地址连接。\n\n" +
                    "现在打开“Agent 配置”查看最新凭据吗？";
            }
            else if (keyChanged)
            {
                message = "API Key 已变更。\n\n" +
                    "已经接入本服务的 Agent 客户端（例如 DSH、WorkBuddy）仍在使用旧凭据，" +
                    "需要更新为当前 API Key 后才能继续连接。\n\n" +
                    "现在打开“Agent 配置”查看并复制最新凭据吗？";
            }
            else
            {
                message = "局域网共享已开启，且使用了非 local 的 API Key。\n\n" +
                    "已经接入本服务的 Agent 客户端（例如 DSH、WorkBuddy）需要在“Agent 配置”中" +
                    "填写同一个 API Key 才能继续连接。\n\n" +
                    "现在打开“Agent 配置”查看最新凭据吗？";
            }
            if (UiPrompt.Show(this, message, "更新 Agent 凭据",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
            {
                await ShowAgentConfigAsync();
            }
        }

        private string EnsureLanApiKey(bool persist = true)
        {
            if (string.IsNullOrWhiteSpace(lanApiKey))
            {
                if (unreadableLanKey)
                    throw new InvalidOperationException("原 API Key 无法解密，请在局域网共享中重新设置并保存密钥。");
                string generated = LanShareNetwork.NewKey();
                lanApiKey = generated;
                // Keep the generated key across restarts even if the user
                // starts the service without reopening the sharing dialog.
                if (persist && !SavePreferences())
                {
                    lanApiKey = null;
                    throw new InvalidOperationException(
                        "无法保存局域网 API Key，请检查控制台目录写入权限。");
                }
            }
            return lanApiKey;
        }

        private static long LogLength(string path)
        {
            try
            {
                var file = new FileInfo(path);
                return file.Exists ? file.Length : 0;
            }
            catch
            {
                return 0;
            }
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

        private int LaunchPeerReserve(IList<GpuReading> readings, IList<int> cards)
        {
            return cards.Count >= 2 && EngineCapabilities.SupportsFlag(root, "peer-reserve-mib")
                ? AutoTuning.SelectedPeerReserve(readings, cards) : 0;
        }

        private void StartServer(BasaltModelInfo launchInfo, IList<int> launchCards, IList<int> physicalCards,
            bool persistLanKey, int peerReserve)
        {
            if (PortOpen(ServerEndpoint.Port))
                throw new InvalidOperationException(ServerEndpoint.Port + " 已被占用，请先关闭正在监听的服务。");
            string python = RuntimeEnvironment.Python(root);
            if (!File.Exists(python)) throw new InvalidOperationException("缺少 Python 环境，请在配置向导中选择在线修复。");
            if (launchInfo == null || !launchInfo.Valid)
                throw new InvalidOperationException("模型文件不可用，无法启动。");
            // launchCards are ordinals in the CUDA view the service inherits,
            // not physical nvidia-smi indexes. The service runs model_plan in
            // that same inherited environment before it narrows the child.
            string config = LauncherConfig.ForLaunch(root, Contexts[selectedContext].Config,
                selectedModelPath, selectedModelAlias, ServerEndpoint.Port, lanShareEnabled, launchCards,
                YarnSelected(launchInfo, selectedContext), peerReserve, physicalCards);
            FinishPreviousRunForNewLaunch();
            PrepareRunHistoryLaunch(config, launchInfo);
            PreparePoolWorkerObservation(config, physicalCards);
            lazyLaunch = Bool(Get(LauncherConfig.Read(config), "server"), "lazy");
            RotateLog(Path.Combine(root, "launcher_run.log"));
            startupLogStart = DateTime.Now;
            startupLogOffset = LogLength(Path.Combine(root, "launcher_run.log"));
            DeleteLanKeyFile();
            string arguments = "/d /v:off /s /c \"\"%BASALT_CONSOLE_PYTHON%\" -B -m serve.server --engine-bin \"%BASALT_CONSOLE_ENGINE%\" --config \"%BASALT_CONSOLE_CONFIG%\"";
            if (lanShareEnabled)
            {
                lanKeyFilePath = Path.Combine(Path.GetTempPath(),
                    "basalt-console-key-" + Guid.NewGuid().ToString("N") + ".txt");
                File.WriteAllText(lanKeyFilePath, EnsureLanApiKey(persistLanKey) + Environment.NewLine,
                    new UTF8Encoding(false));
                if (!LanCredentials.RestrictFileToCurrentUser(lanKeyFilePath))
                {
                    DeleteLanKeyFile();
                    throw new InvalidOperationException(
                        "无法限制局域网 API Key 临时文件的访问权限，已拒绝启动共享。");
                }
                arguments += " --api-key-file \"%BASALT_CONSOLE_API_KEY_FILE%\"";
            }
            arguments += " >>\"launcher_run.log\" 2>&1\"";
            // Redirect through cmd so the server can keep its log open after the GUI exits.
            // Only validated paths are passed through environment variables, never model text or shell fragments.
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), arguments);
            psi.EnvironmentVariables["PYTHONNOUSERSITE"] = "1";
            psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            psi.EnvironmentVariables["BASALT_CONSOLE_PYTHON"] = python;
            psi.EnvironmentVariables["BASALT_CONSOLE_ENGINE"] = RuntimeLayout.Engine(root);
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
            serverProcess = EngineCapabilities.StartProbe(psi);
            pendingRunPid = serverProcess != null ? serverProcess.Id : 0;
            if (serviceTrace != null)
                serviceTrace.Step("进程", "端口 " + ServerEndpoint.Port + " LAN=" + lanShareEnabled,
                    "启动包装进程 PID=" + (serverProcess == null ? "未知" : serverProcess.Id.ToString()) +
                    " 日志起始偏移=" + startupLogOffset);
        }

        private static bool PortOpen()
        {
            return PortOpen(ServerEndpoint.Port, 700);
        }

        private static bool PortOpen(int port)
        {
            return PortOpen(port, 700);
        }

        private static bool? HasLocalTcpListener(int port)
        {
            try
            {
                foreach (IPEndPoint ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                {
                    if (ep != null && ep.Port == port) return true;
                }
                return false;
            }
            catch
            {
                return null;
            }
        }

        private static bool? HasAnyPoolTcpListener(int preferred)
        {
            try
            {
                foreach (IPEndPoint ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                {
                    if (ep == null) continue;
                    if (ep.Port == preferred ||
                        (ep.Port >= ServerEndpoint.DefaultPort && ep.Port <= ServerEndpoint.LastPort))
                    {
                        return true;
                    }
                }
                return false;
            }
            catch
            {
                return null;
            }
        }

        private static bool PortOpen(int port, int timeoutMs)
        {
            // Check the OS listener table first (~3 ms) so a closed loopback
            // port never waits out the full TCP connect timeout (~700 ms).
            if (HasLocalTcpListener(port) == false)
            {
                return false;
            }
            try
            {
                using (var client = new TcpClient())
                {
                    var ar = client.BeginConnect("127.0.0.1", port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs))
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

        private static bool ListeningOnAnyAddress(int port)
        {
            try
            {
                // Read the OS TCP listener table in-process. Spawning
                // netstat.exe here cost 60-140 ms on the UI thread on every
                // status poll and stalled the startup-to-main switch.
                foreach (IPEndPoint endpoint in IPGlobalProperties.GetIPGlobalProperties()
                    .GetActiveTcpListeners())
                {
                    if (endpoint == null || endpoint.Port != port) continue;
                    IPAddress address = endpoint.Address;
                    if (address != null &&
                        (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
                         address.Equals(IPAddress.IPv6None)))
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private static int HttpStatus(string url, string key, int timeoutMs)
        {
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = timeoutMs;
                request.ReadWriteTimeout = timeoutMs;
                if (!string.IsNullOrWhiteSpace(key))
                {
                    request.Headers["Authorization"] = "Bearer " + key;
                }
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    return (int)response.StatusCode;
                }
            }
            catch (WebException ex)
            {
                var response = ex.Response as HttpWebResponse;
                return response == null ? 0 : (int)response.StatusCode;
            }
            catch
            {
                return 0;
            }
        }

        private static bool VerifyLanShareState(bool enabled, string key, int port)
        {
            if (!PortOpen(port)) return false;
            bool listensOnAny = ListeningOnAnyAddress(port);
            string baseUrl = ServerEndpoint.BaseUrlFor(port);
            if (!enabled)
            {
                // localhost-only plus no API key is the expected private mode.
                return !listensOnAny &&
                    HttpStatus(baseUrl + "/v1/models", null, 1500) == 200;
            }
            if (!listensOnAny) return false;
            // Verify both sides of the boundary: without the key the engine
            // must reject the request, with the key the console must be able to
            // read the same model list it will poll.
            return HttpStatus(baseUrl + "/v1/models", null, 1500) == 401 &&
                HttpStatus(baseUrl + "/v1/models", key, 1500) == 200 &&
                FetchStateForVerification(port, key) != null;
        }

        private static ServerState FetchStateForVerification(int port, string key)
        {
            try
            {
                string baseUrl = ServerEndpoint.BaseUrlFor(port);
                var models = ReadJson(baseUrl + "/v1/models", key, 1800);
                var data = models == null ? null : AsList(Get(models, "data"));
                if (data == null || data.Count == 0) return null;
                var first = data[0] as Dictionary<string, object>;
                if (first == null) return null;
                return new ServerState { ModelId = Str(first, "id") };
            }
            catch
            {
                return null;
            }
        }

        private static int FindPidByPort()
        {
            return FindPidByPort(ServerEndpoint.Port);
        }

        private static int FindPidByPort(int port)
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
                    string suffix = ":" + port;
                    foreach (string raw in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (raw.IndexOf("LISTENING", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            continue;
                        }
                        string[] parts = raw.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length < 5 || !parts[1].EndsWith(suffix, StringComparison.Ordinal))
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

        private int DiscoverServicePort()
        {
            int preferred = ServerEndpoint.Port;
            HashSet<int> listeners = null;
            try
            {
                listeners = new HashSet<int>();
                foreach (IPEndPoint ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                {
                    if (ep != null) listeners.Add(ep.Port);
                }
            }
            catch
            {
                listeners = null;
            }
            bool preferredListening = (listeners == null || listeners.Contains(preferred)) &&
                PortOpen(preferred, 200);
            if (!preferredListening)
            {
                // The remembered port can be free while an older Basalt instance
                // is still alive on another pool port (for example if a prefs write
                // failed). Attach to it instead of starting a second model.
                for (int candidate = ServerEndpoint.DefaultPort; candidate <= ServerEndpoint.LastPort; candidate++)
                {
                    if (candidate == preferred)
                    {
                        continue;
                    }
                    if (listeners != null && !listeners.Contains(candidate))
                    {
                        continue;
                    }
                    if (!PortOpen(candidate, 120))
                    {
                        continue;
                    }
                    if (FetchState(candidate, 1200) != null)
                    {
                        return candidate;
                    }
                }
                return preferred;
            }
            if (FetchState(preferred, 1200) != null)
            {
                return preferred;
            }
            for (int candidate = ServerEndpoint.DefaultPort; candidate <= ServerEndpoint.LastPort; candidate++)
            {
                if (candidate == preferred)
                {
                    continue;
                }
                if (listeners != null && !listeners.Contains(candidate))
                {
                    continue;
                }
                if (!PortOpen(candidate, 120))
                {
                    continue;
                }
                if (FetchState(candidate, 1200) != null)
                {
                    return candidate;
                }
            }
            return 0;
        }

        private string PollingApiKey()
        {
            if (running && lanServiceStateKnown)
            {
                return lanServiceShareEnabled ? lanServiceApiKey : null;
            }
            if (!string.IsNullOrWhiteSpace(lanApiKey))
            {
                return lanShareEnabled || running ? lanApiKey : null;
            }
            return null;
        }

        private void PrepareRunHistoryLaunch(string configPath, BasaltModelInfo launchInfo)
        {
            try
            {
                pendingRunStartedUtc = DateTime.UtcNow;
                pendingRunLaunchId = Guid.NewGuid().ToString("N");
                pendingRunPid = 0;
                var meta = new RunHardwareSnapshot();
                meta.ModelAlias = selectedModelAlias ?? "";
                meta.ContextTokens = Contexts[selectedContext].Tokens;
                meta.ContextLabel = Contexts[selectedContext].Label;
                string profile = "custom";
                try
                {
                    EngineTuning tuning = EngineTuning.Load(root, selectedModelPath, selectedModelAlias);
                    tuning.TuningContext = meta.ContextTokens;
                    string saved = EngineTuning.ReadSavedAutoProfile(root, tuning.ModelInfo,
                        tuning.ModelAlias, tuning);
                    if (saved == "quality" || saved == "balanced" || saved == "speed" || saved == "custom")
                        profile = saved;
                }
                catch { }
                meta.Profile = profile;
                try
                {
                    Dictionary<string, object> doc = LauncherConfig.Read(configPath);
                    IList models = doc.ContainsKey("models") ? doc["models"] as IList : null;
                    Dictionary<string, object> entry = models != null && models.Count > 0
                        ? models[0] as Dictionary<string, object> : null;
                    Dictionary<string, object> engine = doc.ContainsKey("engine")
                        ? doc["engine"] as Dictionary<string, object> : null;
                    string[] keys =
                    {
                        "kv", "kv-resident", "max-context", "max-running", "gpu", "gpu-mode", "gpu-share",
                        "vram-reserve-mib", "ram-reserve-mib", "spec", "suffix-draft", "prefill",
                        "prefill-cpu-share", "resident-experts", "mmap-experts", "adapt-swaps",
                        "resident-budget-gib", "ple-io", "ple-inflight", "drafter", "draft-experts",
                        "mtp-max-t", "mtp-window", "pool-workers", "conversation-cache-mib",
                        "conversation-cache-disk-mib", "vision", "peer-reserve-mib"
                    };
                    foreach (string key in keys)
                    {
                        object value = null;
                        if (engine != null && engine.ContainsKey(key)) value = engine[key];
                        if (entry != null && entry.ContainsKey(key)) value = entry[key];
                        if (value != null) meta.Effective[key] = Convert.ToString(value, CultureInfo.InvariantCulture);
                    }
                }
                catch { }
                try
                {
                    double totalMib, freeMib;
                    if (SystemMemory.TryRead(out totalMib, out freeMib))
                    {
                        meta.Hardware["ram_total_gib"] = (totalMib / 1024.0).ToString("F1", CultureInfo.InvariantCulture);
                        meta.Hardware["ram_available_gib"] = (freeMib / 1024.0).ToString("F1", CultureInfo.InvariantCulture);
                    }
                    AutoTuning.CpuProfile cpu = AutoTuning.CpuInfo.Read();
                    meta.Hardware["cpu"] = (Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "CPU") +
                        "; physical=" + cpu.PhysicalCores + "; logical=" + cpu.LogicalCores +
                        "; avx2=" + (cpu.HasAvx2 ? "yes" : "no") +
                        "; avx512=" + (cpu.HasAvx512 ? "yes" : "no");
                    meta.Hardware["os"] = Environment.OSVersion.VersionString;
                    WindowsArchitectureSnapshot architecture = WindowsArchitecture.Current;
                    meta.Hardware["architecture"] = WindowsArchitecture.WindowsLabel(architecture.Os) +
                        " / process=" + WindowsArchitecture.Label(architecture.Process) +
                        " / package=" + WindowsArchitecture.Label(architecture.Package) +
                        " / source=" + architecture.Source;
                    List<GpuReading> gpus = GpuMemory.CachedReadings();
                    if (gpus == null)
                    {
                        try { gpus = GpuInfo.Read(); } catch { gpus = null; }
                    }
                    if (gpus != null)
                    {
                        double totalVram = 0;
                        var names = new List<string>();
                        foreach (GpuReading gpu in gpus)
                        {
                            if (gpu == null) continue;
                            var snapshot = new RunGpuSnapshot();
                            snapshot.Name = gpu.Name ?? "";
                            snapshot.MemoryTotalMiB = gpu.MemoryTotalMib;
                            meta.Gpus.Add(snapshot);
                            totalVram += gpu.MemoryTotalMib;
                            names.Add(snapshot.Name + " " + GpuMemory.FormatVram((int)Math.Round(gpu.MemoryTotalMib)) +
                                (gpu.UnifiedMemory ? "（统一内存，与系统内存共用）" : ""));
                        }
                        meta.Hardware["gpus"] = string.Join(" + ", names.ToArray());
                        meta.Hardware["vram_total_gib"] = (totalVram / 1024.0).ToString("F1", CultureInfo.InvariantCulture);
                    }
                }
                catch { }
                pendingRunMeta = meta;
            }
            catch
            {
                pendingRunMeta = new RunHardwareSnapshot();
                pendingRunMeta.ModelAlias = selectedModelAlias ?? "";
            }
        }

        internal void PreparePoolWorkerObservation(string configPath, IList<int> physicalCards,
            AutoTuningEnvironment environment = null)
        {
            pendingPoolWorkerEvidence = null;
            poolModelId = null;
            poolLastStart = 0;
            poolCandidate = poolStored = 0;
            pendingPoolWorkerServerStarted = 0;
            pendingPoolWorkerCompletedBaseline = -1;
            try
            {
                if (physicalCards == null || physicalCards.Count != 1 || pendingRunMeta == null || string.IsNullOrWhiteSpace(root) ||
                    string.IsNullOrWhiteSpace(selectedModelPath))
                {
                    return;
                }
                string profileText = (pendingRunMeta.Profile ?? "").Trim().ToLowerInvariant();
                AutoTuningProfile profile;
                if (profileText == "quality") profile = AutoTuningProfile.Quality;
                else if (profileText == "balanced") profile = AutoTuningProfile.Balanced;
                else if (profileText == "speed") profile = AutoTuningProfile.Speed;
                else return; // custom or unknown profile is not an automatic measurement source
                BasaltModelInfo info = BasaltModelInspector.Inspect(selectedModelPath);
                if (!EngineTuning.SupportsPoolWorkers(info, root)) return;
                Dictionary<string, object> doc = LauncherConfig.Read(configPath);
                IList models = doc.ContainsKey("models") ? doc["models"] as IList : null;
                Dictionary<string, object> entry = models != null && models.Count > 0
                    ? models[0] as Dictionary<string, object> : null;
                Dictionary<string, object> engine = doc.ContainsKey("engine")
                    ? doc["engine"] as Dictionary<string, object> : null;
                if (entry == null || models.Count != 1 || HasConfigKey(entry, engine, "pool-workers") ||
                    HasConfigKey(entry, engine, "pool-affinity"))
                {
                    // Explicit pool flags mean this launch is not an automatic
                    // engine measurement; manual logs must never become evidence.
                    return;
                }
                EngineTuning launchTuning = EngineTuning.LoadForLaunchEvidence(root,
                    selectedModelPath, selectedModelAlias, configPath);
                long context = Long(entry, "max-context");
                launchTuning.TuningContext = context > 0 ? context : Contexts[selectedContext].Tokens;
                environment = environment ?? AutoTuningEnvironment.ReadLive(
                    EngineChannelDetector.Detect(root, false));
                PoolWorkerEvidenceRecord snapshot = PoolWorkerEvidence.CreateSnapshot(root,
                    selectedModelPath, profile, launchTuning, environment.Gpus,
                    environment.TotalRamMib, environment.Cpu, physicalCards[0]);
                if (snapshot != null) pendingPoolWorkerEvidence = snapshot;
            }
            catch
            {
                pendingPoolWorkerEvidence = null;
            }
        }

        private static bool HasConfigKey(Dictionary<string, object> selected,
            Dictionary<string, object> engine, string key)
        {
            return (selected != null && selected.ContainsKey(key)) ||
                (engine != null && engine.ContainsKey(key));
        }

        internal void TryCapturePoolWorkerEvidence(ServerState state)
        {
            PoolWorkerEvidenceRecord snapshot = pendingPoolWorkerEvidence;
            if (snapshot == null || state == null) return;
            if (state.ServerStarted <= 0 || string.IsNullOrWhiteSpace(state.ModelId) ||
                (poolModelId != null && (state.ServerStarted != pendingPoolWorkerServerStarted ||
                 state.ModelId != poolModelId || state.CompletedRequests < pendingPoolWorkerCompletedBaseline)))
            {
                pendingPoolWorkerEvidence = null;
                return;
            }
            bool initial = poolModelId == null;
            poolModelId = state.ModelId;
            pendingPoolWorkerServerStarted = state.ServerStarted;
            bool advanced = !initial && state.CompletedRequests > pendingPoolWorkerCompletedBaseline;
            pendingPoolWorkerCompletedBaseline = state.CompletedRequests;
            // One poll gives only one worker observation, even for a batch.
            // Discard rows visible at attachment and never reuse a prior request.
            bool decoded = false;
            double newest = poolLastStart;
            if (state.RunRequests != null)
            {
                foreach (RunRequestRow row in state.RunRequests)
                {
                    if (row == null || !(row.StartTimeSec > 0) || double.IsInfinity(row.StartTimeSec) ||
                        row.StartTimeSec < state.ServerStarted || row.StartTimeSec <= poolLastStart)
                        continue;
                    newest = Math.Max(newest, row.StartTimeSec);
                    if (row.Finish == "stop" && row.OutputTokens >= 128 &&
                        (row.DecodeMs > 0 || row.DecodeTokS > 0)) decoded = true;
                }
            }
            poolLastStart = newest;
            if (state.Status != "loaded" || state.Asleep || state.EnginePoolWorkers <= 0 ||
                state.EnginePoolWorkers > int.MaxValue) { poolCandidate = 0; return; }
            int workers = (int)state.EnginePoolWorkers;
            // Revoke a previous 13 immediately on contradiction. Never let a
            // failed write advance the in-memory persistence marker.
            if (poolStored == 13 && workers != 13)
            {
                if (!PoolWorkerEvidence.Store(root, snapshot, 0, DateTime.UtcNow)) return;
                poolStored = 0;
            }
            if (poolCandidate != workers) poolCandidate = 0;
            if (!advanced || !decoded) return;
            // No comparison-complete bit is exposed. Require two distinct
            // natural decodes of at least 128 tokens in separate observations.
            if (poolCandidate == workers && poolStored != workers &&
                PoolWorkerEvidence.Store(root, snapshot, workers, DateTime.UtcNow))
                poolStored = workers;
            poolCandidate = workers;
        }

        private void FinishPreviousRunForNewLaunch()
        {
            CompleteRunHistory("service_replaced", -1);
        }

        private RunHardwareSnapshot BuildAdoptedRunMeta(ServerState state)
        {
            var meta = new RunHardwareSnapshot();
            meta.ModelAlias = state.ModelId ?? "";
            meta.ContextTokens = state.Context;
            meta.ContextLabel = Contexts[selectedContext].Label;
            meta.Profile = "custom";
            try
            {
                EngineTuning tuning = EngineTuning.Load(root, selectedModelPath, selectedModelAlias);
                tuning.TuningContext = state.Context > 0 ? state.Context : tuning.TuningContext;
                meta.Effective["kv"] = tuning.Kv ?? "";
                meta.Effective["kv-resident"] = tuning.KvResidentAuto ? "auto" :
                    tuning.KvResidentTokens.ToString(CultureInfo.InvariantCulture);
                meta.Effective["spec"] = tuning.Spec.ToString(CultureInfo.InvariantCulture);
                meta.Effective["suffix-draft"] = tuning.SuffixDraft.ToString(CultureInfo.InvariantCulture);
                meta.Effective["prefill"] = tuning.Prefill ?? "";
                meta.Effective["prefill-cpu-share"] =
                    (tuning.PrefillCpuSharePercent / 100.0).ToString("0.##", CultureInfo.InvariantCulture);
                meta.Effective["vram-reserve-mib"] = tuning.VramReserveMib.ToString(CultureInfo.InvariantCulture);
                meta.Effective["ram-reserve-mib"] = tuning.RamReserveMib.ToString(CultureInfo.InvariantCulture);
                meta.Effective["resident-experts"] = tuning.ResidentExperts ? "true" : "false";
                meta.Effective["adapt-swaps"] = tuning.AdaptSwaps.ToString(CultureInfo.InvariantCulture);
                meta.Effective["ple-io"] = tuning.PleIo ?? "direct";
                meta.Effective["ple-inflight"] = tuning.PleInflight.ToString(CultureInfo.InvariantCulture);
                if (tuning.RelaxedDrafting > 0 && tuning.Spec != 0)
                    meta.Effective["relaxed-drafting"] = tuning.RelaxedDrafting.ToString("0.##", CultureInfo.InvariantCulture);
                if (!string.IsNullOrEmpty(tuning.RoutePrior))
                    meta.Effective["route-prior"] = tuning.RoutePrior;
                if (!string.IsNullOrEmpty(tuning.RouteTailSkip))
                    meta.Effective["route-tail-skip"] = tuning.RouteTailSkip;
            }
            catch { }
            try
            {
                AutoTuning.CpuProfile cpu = AutoTuning.CpuInfo.Read();
                meta.Hardware["cpu"] = (Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "CPU") +
                    "; physical=" + cpu.PhysicalCores + "; logical=" + cpu.LogicalCores;
            }
            catch { }
            WindowsArchitectureSnapshot architecture = WindowsArchitecture.Current;
            meta.Hardware["architecture"] = WindowsArchitecture.WindowsLabel(architecture.Os) +
                " / process=" + WindowsArchitecture.Label(architecture.Process) +
                " / package=" + WindowsArchitecture.Label(architecture.Package) +
                " / source=" + architecture.Source;
            if (state.RamTotal > 0)
                meta.Hardware["ram_total_gib"] = (state.RamTotal / (1024.0 * 1024.0 * 1024.0)).ToString("F1", CultureInfo.InvariantCulture);
            if (state.Gpus != null)
            {
                var names = new List<string>();
                foreach (GpuReading gpu in state.Gpus)
                {
                    if (gpu == null) continue;
                    var snap = new RunGpuSnapshot();
                    snap.Name = gpu.Name ?? "";
                    snap.MemoryTotalMiB = gpu.MemoryTotalMib;
                    meta.Gpus.Add(snap);
                    names.Add(snap.Name + " " + GpuMemory.FormatVram((int)Math.Round(gpu.MemoryTotalMib)) +
                        (gpu.UnifiedMemory ? "（统一内存，与系统内存共用）" : ""));
                }
                if (names.Count > 0) meta.Hardware["gpus"] = string.Join(" + ", names.ToArray());
            }
            return meta;
        }

        private static string RunPhaseForState(ServerState state)
        {
            string live = (state.LiveState ?? "").Trim().ToLowerInvariant();
            if (state.Status == "loading" || live == "loading") return "load";
            if (live == "reading") return "prefill";
            if (live == "generating") return "decode";
            if (state.Queued > 0) return "prefill";
            return "idle";
        }

        private void UpdateRunHistoryFromState(ServerState state)
        {
            if (state == null) return;
            RunHistoryRecorder replaced = null;
            string replaceReason = "service_replaced";
            RunHistoryRecorder rec = null;
            lock (runHistoryGate)
            {
                rec = runHistoryRecorder;
                if (rec != null)
                {
                    bool replacedByProcess = runHistoryOwned && serverProcess != null &&
                        serverProcess.HasExited;
                    bool startedChanged = runHistoryServerStarted > 0 &&
                        state.ServerStarted > 0 &&
                        state.ServerStarted != runHistoryServerStarted;
                    bool resetTotals = runHistoryLastCompleted >= 0 &&
                        state.CompletedRequests < runHistoryLastCompleted;
                    bool modelChanged = !string.IsNullOrEmpty(runHistoryModelId) &&
                        !string.IsNullOrEmpty(state.ModelId) &&
                        !string.Equals(runHistoryModelId, state.ModelId, StringComparison.Ordinal);
                    if (replacedByProcess || startedChanged || resetTotals || modelChanged)
                    {
                        replaced = rec;
                        replaceReason = (replacedByProcess && !startedChanged &&
                            !resetTotals && !modelChanged) ? "external_stop" : "service_replaced";
                        runHistoryRecorder = null;
                        if (runHistorySampler != null)
                        {
                            try { runHistorySampler.Dispose(); } catch { }
                        }
                        runHistorySampler = null;
                        runHistoryOwned = false;
                        runHistoryLastCompleted = -1;
                        runHistoryModelId = "";
                        runHistoryServerStarted = -1;
                        lastPrefillLiveRequestKey = "";
                        lastPrefillLiveRate = 0;
                        rec = null;
                    }
                }
                if (rec == null)
                {
                    bool owned = pendingRunMeta != null && pendingRunPid > 0 &&
                        serverProcess != null && pendingRunLaunchId.Length > 0;
                    RunHardwareSnapshot meta = owned ? pendingRunMeta : BuildAdoptedRunMeta(state);
                    if (!owned && meta.Gpus.Count == 0 && state.Gpus != null)
                    {
                        foreach (GpuReading gpu in state.Gpus)
                        {
                            if (gpu == null) continue;
                            var snap = new RunGpuSnapshot();
                            snap.Name = gpu.Name ?? "";
                            snap.MemoryTotalMiB = gpu.MemoryTotalMib;
                            meta.Gpus.Add(snap);
                        }
                    }
                    DateTime started = owned ? pendingRunStartedUtc : DateTime.UtcNow;
                    rec = new RunHistoryRecorder(runHistoryStore, meta, started,
                        owned ? pendingRunPid : 0, owned ? pendingRunLaunchId : "", !owned,
                        owned ? "" : "接管已在运行的服务；仅记录控制台观察期（无启动时刻、PID；非完整会话）");
                    runHistoryRecorder = rec;
                    runHistoryOwned = owned;
                    runHistorySampler = new RunSystemSampler(owned ? pendingRunPid : 0);
                    runHistoryLastCompleted = -1;
                    runHistoryModelId = "";
                    runHistoryServerStarted = -1;
                    lastPrefillLiveRequestKey = "";
                    lastPrefillLiveRate = 0;
                    if (owned)
                    {
                        pendingRunMeta = null;
                        pendingRunPid = 0;
                        pendingRunLaunchId = "";
                    }
                    else
                    {
                        // Rows already present when taking over belong to the
                        // pre-observation history. Mark them seen without
                        // counting them as new requests in this window.
                        try { rec.SeedRequests(state.RunRequests); } catch { }
                        try { rec.SeedBestBaseline(state.BestDecodeTime, state.BestPrefillTime); } catch { }
                    }
                }
                int limit = 0;
                if (state.MaxRunningSlots > 0)
                {
                    limit = (int)Math.Max(1, Math.Min((long)int.MaxValue,
                        state.MaxRunningSlots));
                }
                try { rec.SetConcurrencyLimit(limit); } catch { }
                runHistoryLastCompleted = state.CompletedRequests;
                runHistoryModelId = state.ModelId ?? "";
                if (state.ServerStarted > 0) runHistoryServerStarted = state.ServerStarted;
            }
            if (replaced != null)
            {
                try { replaced.Close(replaceReason, -1); } catch { }
            }
            if (rec == null) return;
            try { rec.ObserveRequests(state.RunRequests); } catch { }
            try { rec.ObserveBest(state.BestDecodeTokS, state.BestDecodeTime, state.BestPrefillTokS, state.BestPrefillTime); } catch { }
            try
            {
                rec.UpdateRuntimeMetadata(state.EngineVersion, state.EngineCommit,
                    state.DriverVersion, state.CudaVersion,
                    state.ExpertSlots, state.ExpertTotal,
                    state.SpillExperts, state.SpillBytes,
                    state.Conversation, state.GpuSnapshots);
            }
            catch { }
            // Runtime speed sampling is tied to this successful /metrics
            // status poll and is independent of the hardware-sampler busy skip.
            try { rec.ObserveRuntimeRate(BuildRunRuntimeRateSample(state)); } catch { }
            QueueRunHistorySample(rec, state);
        }

        private RunRuntimeRateSample BuildRunRuntimeRateSample(ServerState state)
        {
            var sample = new RunRuntimeRateSample();
            if (state == null) return sample;
            string live = (state.LiveState ?? "").Trim().ToLowerInvariant();
            sample.Phase = live == "generating" ? "decode"
                : live == "reading" ? "prefill" : "other";
            sample.Rate = sample.Phase == "decode" ? state.TokS
                : sample.Phase == "prefill" ? state.LivePrefillTokS : 0;
            // Multiple active slots can mix decode/prefill or sum parallel
            // streams; /metrics gives no reliable per-phase breakdown, so mark
            // those polls as mixed-concurrency skips instead of guessing.
            sample.MixedConcurrency = state.ActiveSlots > 1;
            sample.PollId = state.PollId;
            sample.MonotonicSeconds = state.RuntimeSampleMonotonicSec;
            sample.ElapsedSeconds = state.LiveElapsedS;
            sample.GeneratedTokens = state.LiveGenerated;
            sample.PromptTokens = state.LivePromptTokens;
            sample.ReusedTokens = state.LiveReusedTokens;
            sample.PrefillDone = state.LivePrefillDone;
            sample.HasSlotPrefillState = state.HasSlotPrefillState;
            string instance = state.ServerStarted.ToString(CultureInfo.InvariantCulture) +
                "|" + (state.ModelId ?? "");
            sample.InstanceKey = instance;
            string requestKey = state.CompletedRequests.ToString(CultureInfo.InvariantCulture) +
                "|" + state.LivePromptTokens.ToString(CultureInfo.InvariantCulture);
            sample.RequestKey = requestKey;
            if (sample.Phase == "prefill" && sample.Rate > 0)
            {
                if (!state.HasSlotPrefillState && state.LiveElapsedS > 0 && state.LiveElapsedS < 0.5 &&
                    !string.Equals(requestKey, lastPrefillLiveRequestKey, StringComparison.Ordinal) &&
                    Math.Abs(sample.Rate - lastPrefillLiveRate) < 0.001)
                {
                    // Fallback guard when /slots is unavailable: batch mode
                    // carries over the previous request's prefill_tok_s_mean.
                    sample.Rate = 0;
                }
                else if (sample.Rate <= RunAggregator.MaxPlausiblePrefillTokS &&
                    (!state.HasSlotPrefillState || state.LivePrefillDone > Math.Max(0, state.LiveReusedTokens)) &&
                    (state.LivePromptTokens <= 0 || Math.Max(0, state.LivePromptTokens - Math.Max(0, state.LiveReusedTokens)) >= RunAggregator.MinPrefillRateTokens))
                {
                    lastPrefillLiveRequestKey = requestKey;
                    lastPrefillLiveRate = sample.Rate;
                }
            }
            return sample;
        }

        private void NotifyRunHistoryRuntimeDisconnect()
        {
            RunHistoryRecorder rec;
            lock (runHistoryGate) { rec = runHistoryRecorder; }
            if (rec != null)
            {
                try { rec.ObserveRuntimeDisconnect(); } catch { }
            }
        }

        private void QueueRunHistorySample(RunHistoryRecorder recorder, ServerState state)
        {
            if (recorder == null || state == null) return;
            if (Interlocked.CompareExchange(ref runHistorySampling, 1, 0) != 0) return;
            var sample = new RunSample();
            sample.Phase = RunPhaseForState(state);
            sample.TimeUtc = DateTime.UtcNow;
            try
            {
                if (state.Gpus != null && state.Gpus.Count > 0)
                {
                    double maxUtil = -1, maxTemp = -1, powerSum = 0, vramSum = 0;
                    bool hasPower = false;
                    for (int i = 0; i < state.Gpus.Count; i++)
                    {
                        GpuReading gpu = state.Gpus[i];
                        if (gpu == null) continue;
                        if (gpu.Utilization >= 0) maxUtil = Math.Max(maxUtil, gpu.Utilization);
                        if (gpu.Temperature >= 0) maxTemp = Math.Max(maxTemp, gpu.Temperature);
                        if (gpu.Power >= 0) { powerSum += gpu.Power; hasPower = true; }
                        if (gpu.MemoryUsedMib > 0)
                        {
                            vramSum += gpu.MemoryUsedMib;
                            sample.Values["vramGpu" + (gpu.Index >= 0 ? gpu.Index : i) + "MiB"] = gpu.MemoryUsedMib;
                        }
                    }
                    if (maxUtil >= 0) sample.Values["gpuPct"] = maxUtil;
                    if (maxTemp >= 0) sample.Values["gpuTempC"] = maxTemp;
                    if (hasPower) sample.Values["gpuPowerW"] = powerSum;
                    if (vramSum > 0) sample.Values["vramUsedMiB"] = vramSum;
                }
            }
            catch { }
            RunSystemSampler sampler;
            lock (runHistoryGate) { sampler = runHistorySampler; }
            Task.Run(delegate
            {
                try
                {
                    if (sampler != null)
                    {
                        try
                        {
                            double cpu = sampler.SampleCpuPercent();
                            if (cpu >= 0) sample.Values["cpuPct"] = cpu;
                        }
                        catch { }
                        try
                        {
                            sampler.SampleProcess(sample.Values, sample.TimeUtc);
                        }
                        catch { }
                        try
                        {
                            // System PhysicalDisk counters may be missing on
                            // stripped Windows installs; omit instead of
                            // blocking or writing TDP/fake values.
                            sampler.SampleDisk(sample.Values);
                        }
                        catch { }
                    }
                    try
                    {
                        double totalMib, freeMib;
                        if (SystemMemory.TryRead(out totalMib, out freeMib))
                        {
                            sample.Values["systemRamUsedMiB"] = Math.Max(0, totalMib - freeMib);
                        }
                    }
                    catch { }
                    recorder.AddSample(sample);
                }
                finally
                {
                    Interlocked.Exchange(ref runHistorySampling, 0);
                }
            });
        }

        private void CompleteRunHistory(string reason, int exitCode)
        {
            RunHistoryRecorder rec;
            lock (runHistoryGate)
            {
                rec = runHistoryRecorder;
                runHistoryRecorder = null;
                if (runHistorySampler != null) { try { runHistorySampler.Dispose(); } catch { } }
                runHistorySampler = null;
                runHistoryOwned = false;
                runHistoryLastCompleted = -1;
                runHistoryModelId = "";
                runHistoryServerStarted = -1;
                lastPrefillLiveRequestKey = "";
                lastPrefillLiveRate = 0;
            }
            pendingRunMeta = null;
            pendingRunPid = 0;
            pendingRunLaunchId = "";
            pendingPoolWorkerEvidence = null;
            poolModelId = null;
            poolLastStart = 0;
            poolCandidate = poolStored = 0;
            pendingPoolWorkerServerStarted = 0;
            pendingPoolWorkerCompletedBaseline = -1;
            if (rec != null)
            {
                try { rec.Close(reason, exitCode); } catch { }
            }
        }

        private void SuspendRunHistoryOnConsoleExit()
        {
            RunHistoryRecorder rec;
            lock (runHistoryGate)
            {
                rec = runHistoryRecorder;
                runHistoryRecorder = null;
                if (runHistorySampler != null) { try { runHistorySampler.Dispose(); } catch { } }
                runHistorySampler = null;
                runHistoryServerStarted = -1;
            }
            if (rec != null)
            {
                try { rec.MarkConsoleExit(); } catch { }
            }
        }

        private ServerState FetchState()
        {
            return FetchState(ServerEndpoint.Port, 2500);
        }

        private ServerState FetchState(int port, int timeoutMs)
        {
            try
            {
                string baseUrl = ServerEndpoint.BaseUrlFor(port);
                var models = ReadJson(baseUrl + "/v1/models",
                    PollingApiKey(), timeoutMs);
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

                var metrics = ReadJson(baseUrl + "/metrics",
                    PollingApiKey(), timeoutMs);
                if (metrics == null)
                {
                    LogDebug("metrics null");
                    return null;
                }

                var state = new ServerState();
                state.ModelId = Str(first, "id");
                state.Status = Str(Get(first, "status"), "value");
                state.LoadError = Str(Get(first, "status"), "error");
                state.Asleep = Bool(first, "asleep");
                state.Context = Long(Get(first, "meta"), "n_ctx");
                ReadRequestMetrics(state, metrics);
                state.MaxRunningSlots = Math.Max(0, Long(Get(metrics, "live", "slots"), "total"));
                state.ActiveSlots = Math.Max(0, Long(Get(metrics, "live", "slots"), "active"));
                state.Queued = Long(Get(metrics, "live"), "queued");
                state.LiveState = Str(Get(metrics, "live"), "state");
                state.TokS = Double(Get(metrics, "live"), "tok_s");
                state.LivePrefillTokS = Double(Get(metrics, "live"), "prefill_tok_s_mean");
                state.LiveElapsedS = Double(Get(metrics, "live"), "elapsed_s");
                state.LiveGenerated = Long(Get(metrics, "live"), "generated");
                state.LivePromptTokens = Long(Get(metrics, "live"), "prompt_tokens");
                // The web UI keeps the newest finished request's decode rate when
                // the engine is idle; live tok_s is only meaningful while generating.
                state.LastDecodeTokS = LastDecodeRate(metrics);
                state.DecodeLive = string.Equals(state.LiveState, "generating",
                    StringComparison.OrdinalIgnoreCase) && state.TokS > 0;
                // The engine keeps its last prefill mean after decode starts, and
                // batch mode does not clear it at request start. Read /slots first
                // so we can verify prefill_done > reused before trusting the live value.
                double livePrefill = Double(Get(metrics, "live"), "prefill_tok_s_mean");
                state.ExpertSlots = Long(Get(metrics, "engine"), "expert_slots");
                state.ExpertTotal = Long(Get(metrics, "engine"), "expert_total");
                state.EngineVersion = Str(Get(metrics, "engine"), "version");
                state.EngineCommit = Str(Get(metrics, "engine"), "commit");
                object spillObj = Get(metrics, "engine", "spill");
                if (spillObj != null)
                {
                    state.SpillExperts = Long(spillObj, "experts");
                    state.SpillBytes = Long(spillObj, "bytes");
                }
                object hwStatic = Get(metrics, "hardware_static");
                if (hwStatic != null)
                {
                    state.DriverVersion = Str(hwStatic, "driver");
                    state.CudaVersion = Str(hwStatic, "cuda");
                }
                object convObj = Get(metrics, "conversation");
                if (convObj != null)
                {
                    long parked = Long(convObj, "parked");
                    long bytes = Long(convObj, "bytes");
                    long evictions = Long(convObj, "evictions");
                    long refused = Long(convObj, "refused");
                    long restored = Long(convObj, "restored");
                    double restoredMs = Double(convObj, "restored_ms");
                    if (parked > 0 || bytes > 0 || evictions > 0 || refused > 0 || restored > 0 || restoredMs > 0)
                    {
                        state.Conversation = new RunConversationStats
                        {
                            Parked = parked,
                            Bytes = bytes,
                            Evictions = evictions,
                            Refused = refused,
                            Restored = restored,
                            RestoredMs = restoredMs
                        };
                    }
                }

                IList slots = ReadJsonList(baseUrl + "/slots",
                    PollingApiKey(), timeoutMs);
                if (slots != null)
                {
                    if (state.MaxRunningSlots <= 0 && slots.Count > 0)
                        state.MaxRunningSlots = slots.Count;
                    foreach (object item in slots)
                    {
                        long used = Long(item, "ctx_used");
                        if (used > state.ContextUsed)
                        {
                            state.ContextUsed = used;
                        }
                        string slotState = Str(item, "state");
                        bool isReadingSlot = string.Equals(slotState, "prefill", StringComparison.OrdinalIgnoreCase) ||
                            (Bool(item, "is_processing") && string.Equals(state.LiveState, "reading", StringComparison.OrdinalIgnoreCase));
                        if (isReadingSlot && !string.IsNullOrEmpty(slotState))
                        {
                            state.HasSlotPrefillState = true;
                            if (Get(item, "prefill_done") != null)
                                state.LivePrefillDone = Long(item, "prefill_done");
                            if (Get(item, "reused") != null)
                                state.LiveReusedTokens = Long(item, "reused");
                        }
                    }
                }

                long liveNewRead = state.LivePromptTokens > 0
                    ? Math.Max(0, state.LivePromptTokens - Math.Max(0, state.LiveReusedTokens))
                    : -1;
                bool prefillFresh = !state.HasSlotPrefillState ||
                    state.LivePrefillDone > Math.Max(0, state.LiveReusedTokens);
                bool prefillSizeOk = liveNewRead < 0 || liveNewRead >= RunAggregator.MinPrefillRateTokens;
                state.PrefillLive = string.Equals(state.LiveState, "reading",
                    StringComparison.OrdinalIgnoreCase) &&
                    livePrefill > 0 && livePrefill <= RunAggregator.MaxPlausiblePrefillTokS &&
                    prefillFresh && prefillSizeOk;
                state.PrefillTokS = state.PrefillLive ? livePrefill : LastPrefillRate(metrics);
                state.PrefillAvailable = state.PrefillTokS > 0;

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
                        var reading = new GpuReading
                        {
                            Index = (int)Math.Max(0, Long(item, "index")),
                            Name = Str(item, "name"),
                            Utilization = Get(item, "util") != null ? Double(item, "util") : -1,
                            Temperature = Get(item, "temp") != null ? Double(item, "temp") : -1,
                            Power = Get(item, "power") != null ? Double(item, "power") : -1,
                            PowerLimit = Get(item, "power_limit") != null
                                ? Double(item, "power_limit") : -1
                        };
                        if (Get(item, "mem_used") != null)
                        {
                            reading.MemoryUsedMib = Double(item, "mem_used") / (1024.0 * 1024.0);
                        }
                        if (Get(item, "mem_total") != null)
                        {
                            reading.MemoryTotalMib = Double(item, "mem_total") / (1024.0 * 1024.0);
                        }
                        state.Gpus.Add(reading);
                        var gpuSnap = new RunGpuSnapshot
                        {
                            Name = reading.Name ?? "",
                            MemoryTotalMiB = reading.MemoryTotalMib,
                            PowerLimitW = reading.PowerLimit > 0 ? reading.PowerLimit : 0,
                            H2dGbps = Get(item, "h2d_gbps") != null ? Double(item, "h2d_gbps") : 0,
                            Throttle = Str(item, "throttle")
                        };
                        long pcieGen = Long(item, "pcie_gen_max");
                        if (pcieGen <= 0) pcieGen = Long(item, "pcie_gen");
                        long pcieWidth = Long(item, "pcie_width");
                        if (pcieGen > 0)
                            gpuSnap.PcieLink = "Gen" + pcieGen.ToString(CultureInfo.InvariantCulture) +
                                (pcieWidth > 0 ? " x" + pcieWidth.ToString(CultureInfo.InvariantCulture) : "");
                        object vramParts = Get(item, "vram_parts");
                        if (vramParts != null)
                        {
                            double expBytes = Double(vramParts, "experts");
                            double kvBytes = Double(vramParts, "kv");
                            if (expBytes > 0) gpuSnap.VramExpertsMiB = expBytes / (1024.0 * 1024.0);
                            if (kvBytes > 0) gpuSnap.VramKvMiB = kvBytes / (1024.0 * 1024.0);
                        }
                        state.GpuSnapshots.Add(gpuSnap);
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
                if (state.Gpus.Count == 0)
                {
                    state.Gpus = GpuInfo.Read();
                }
                state.RamUsed = Double(hardware, "ram_used");
                state.RamTotal = Double(hardware, "ram_total");
                state.PollId = Interlocked.Increment(ref runHistoryPollSequence);
                state.RuntimeSampleMonotonicSec = RunMonotonicClock.NowSeconds();
                return state;
            }
            catch (Exception ex)
            {
                LogDebug("fetch " + ex);
                return null;
            }
        }

        internal static void ReadRequestMetrics(ServerState state, object metrics)
        {
            state.EnginePoolWorkers = Long(Get(metrics, "engine"), "pool_workers");
            state.CompletedRequests = Long(Get(metrics, "totals"), "requests");
            state.ServerStarted = Long(metrics, "started");
            object bestDecode = Get(metrics, "best", "decode");
            if (bestDecode != null)
            {
                state.BestDecodeTokS = Double(bestDecode, "tok_s");
                state.BestDecodeTime = Double(bestDecode, "time");
            }
            object bestPrefill = Get(metrics, "best", "prefill");
            if (bestPrefill != null)
            {
                state.BestPrefillTokS = Double(bestPrefill, "tok_s");
                state.BestPrefillTime = Double(bestPrefill, "time");
            }
            IList recent = AsList(Get(metrics, "requests"));
            if (recent != null && recent.Count > 0)
            {
                object newest = recent[0];
                state.LastPromptTokens = Long(newest, "prompt_tokens");
                state.LastPromptReused = Long(newest, "reused");
                state.LastPromptMs = Double(newest, "prompt_ms");
            }
            // D: keep the raw finished-request rows for the run-history
            // aggregator. Only numeric fields are consumed; prompts and
            // replies are never present in /metrics.
            state.RunRequests = new List<RunRequestRow>();
            if (recent != null)
            {
                foreach (object item in recent)
                {
                    var row = new RunRequestRow();
                    string id = Str(item, "id");
                    string slot = Str(item, "slot");
                    double time = Double(item, "time");
                    row.Id = id;
                    row.Path = Str(item, "path");
                    row.Key = id + "|" + time.ToString("R", CultureInfo.InvariantCulture) + "|" + slot;
                    row.Sequence = RequestSequence(id);
                    row.Slot = slot;
                    row.Finish = Str(item, "finish");
                    if (string.IsNullOrEmpty(row.Finish)) row.Finish = Str(item, "finish_reason");
                    row.PromptTokens = Long(item, "prompt_tokens");
                    row.Reused = Long(item, "reused");
                    row.PromptMs = Double(item, "prompt_ms");
                    row.OutputTokens = Long(item, "output_tokens");
                    row.DecodeTokS = Double(item, "decode_tok_s");
                    row.DecodeMs = Double(item, "decode_ms");
                    row.TtftS = Double(item, "ttft_s");
                    if (row.TtftS <= 0) row.TtftS = Double(item, "first_token_s");
                    row.DraftsOffered = Long(item, "drafts_offered");
                    row.DraftsAccepted = Long(item, "drafts_accepted");
                    row.DraftLen = Double(item, "draft_len");
                    if (Get(item, "hit_rate") != null)
                    {
                        row.HasHitRate = true;
                        row.HitRate = Double(item, "hit_rate");
                    }
                    if (Get(item, "pcie_share") != null)
                    {
                        row.HasPcieShare = true;
                        row.PcieShare = Double(item, "pcie_share");
                    }
                    if (Get(item, "ssd_share") != null)
                    {
                        row.HasSsdShare = true;
                        row.SsdShare = Double(item, "ssd_share");
                    }
                    // Request line "time" is the request start time; duration_s
                    // is only a 0.1 s rounded value. Prefer an explicit end or
                    // millisecond duration when the engine exposes one.
                    row.StartTimeSec = time;
                    row.DurationS = Double(item, "duration_s");
                    string[] endKeys = { "end_time", "finished_at", "finish_time", "ended_at" };
                    foreach (string endKey in endKeys)
                    {
                        double endValue = Double(item, endKey);
                        if (endValue > time) { row.EndTimeSec = endValue; break; }
                    }
                    string[] msKeys = { "duration_ms", "total_ms" };
                    foreach (string msKey in msKeys)
                    {
                        double msValue = Double(item, msKey);
                        if (msValue > 0) { row.DurationExactMs = msValue; break; }
                    }
                    state.RunRequests.Add(row);
                }
            }
        }

        private static long RequestSequence(string id)
        {
            if (string.IsNullOrEmpty(id)) return 0;
            int end = id.Length;
            int start = end;
            while (start > 0 && char.IsDigit(id[start - 1])) start--;
            if (start == end) return 0;
            long value;
            return long.TryParse(id.Substring(start, end - start), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        private static double LastDecodeRate(object metrics)
        {
            IList requests = AsList(Get(metrics, "requests"));
            if (requests == null)
            {
                return 0;
            }
            foreach (object item in requests)
            {
                double rate = Double(item, "decode_tok_s");
                if (rate > 0)
                {
                    return rate;
                }
            }
            return 0;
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

        private static Dictionary<string, object> ReadJson(string url, string apiKey = null, int timeoutMs = 2500)
        {
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Timeout = timeoutMs;
                request.ReadWriteTimeout = timeoutMs;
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

        private static IList ReadJsonList(string url, string apiKey = null, int timeoutMs = 2500)
        {
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Timeout = timeoutMs;
                request.ReadWriteTimeout = timeoutMs;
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
            LauncherStorage.AppendErrorLog(
                DateTime.Now.ToString("s") + " " + message + Environment.NewLine);
        }

        private static PostResult PostJson(string path, string body)
        {
            var result = new PostResult();
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(ServerEndpoint.BaseUrl + path);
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

        private static string FormatRate1(double value)
        {
            return value > 0 ? value.ToString("F1") + " tok/s" : "0.0 tok/s";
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

        private static string FormatContextSize(long value)
        {
            // The web UI's context figures: a whole number of K once past 100K
            // (524288 reads 524K, not 524.3K), one decimal below that.
            if (value <= 0)
            {
                return "0";
            }
            if (value >= 1000000)
            {
                return (value / 1000000d).ToString("0.#") + "M";
            }
            if (value >= 100000)
            {
                return Math.Round(value / 1000d).ToString("0") + "K";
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
                if (!LauncherStorage.UpdateValues(path, new[]
                    {
                        new System.Collections.Generic.KeyValuePair<string, string>(
                            "basalt_root", root ?? "")
                    }))
                {
                    throw new IOException("写入失败");
                }
            }
            catch (Exception ex) { throw new IOException("无法保存运行目录：" + path, ex); }
        }

        private string ResolveBasaltRoot()
        {
            // Always honor an explicitly selected installation first.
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
            if (RuntimeLayout.IsRoot(configured))
            {
                return Path.GetFullPath(configured);
            }

            if (RuntimeLayout.IsRoot(launcherDir)) return launcherDir;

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
                        if (RuntimeLayout.IsRoot(sibling))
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
            prefsLoadFailed = false;
            yarnSelection = "";
            openWebOnStart = false;
            lanShareEnabled = false;
            lanApiKey = null;
            lanCredentialWarning = "";
            unreadableLanKey = false;
            lanServiceShareEnabled = false;
            lanServiceApiKey = null;
            lanServiceStateKnown = false;
            gpuCardPreference = null;
            gpuCardUuidPreference = null;
            gpuPreferenceWarning = "";
            UiLanguage.English = false;
            UiZoom.Load();
            ServerEndpoint.Use(ServerEndpoint.DefaultPort);
            string savedModel = null;
            string savedModelAlias = null;
            int? rawSelectedContext = null;
            int preferenceSchema = 0;
            bool legacyContextPreference = false;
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
                    else if (line.StartsWith("gpu_cards=", StringComparison.OrdinalIgnoreCase))
                    {
                        var cards = new List<int>();
                        foreach (string part in line.Substring("gpu_cards=".Length)
                                     .Split(new[] { ',', ' ', ';' },
                                         StringSplitOptions.RemoveEmptyEntries))
                        {
                            int card;
                            if (int.TryParse(part.Trim(), out card) && card >= 0 &&
                                !cards.Contains(card))
                            {
                                cards.Add(card);
                            }
                        }
                        if (cards.Count > 0)
                        {
                            gpuCardPreference = cards;
                        }
                    }
                    else if (line.StartsWith("gpu_cards_uuid=", StringComparison.OrdinalIgnoreCase))
                    {
                        var uuids = new List<string>();
                        foreach (string part in line.Substring("gpu_cards_uuid=".Length)
                                     .Split(new[] { ',', ' ', ';' },
                                         StringSplitOptions.RemoveEmptyEntries))
                        {
                            string uuid = part.Trim();
                            if (uuid.Length >= 8 && !uuids.Contains(uuid))
                            {
                                uuids.Add(uuid);
                            }
                        }
                        if (uuids.Count > 0)
                        {
                            gpuCardUuidPreference = uuids;
                        }
                    }
                    else if (line.StartsWith("language=", StringComparison.OrdinalIgnoreCase))
                    {
                        string value = line.Substring("language=".Length).Trim();
                        UiLanguage.English = value.Equals("en", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (line.StartsWith("server_port=", StringComparison.OrdinalIgnoreCase))
                    {
                        int savedPort;
                        if (int.TryParse(line.Substring("server_port=".Length).Trim(), out savedPort) &&
                            ServerEndpoint.InPool(savedPort))
                        {
                            ServerEndpoint.Use(savedPort);
                        }
                    }
                    else if (line.StartsWith("yarn_selection=", StringComparison.OrdinalIgnoreCase))
                    {
                        yarnSelection = line.Substring("yarn_selection=".Length).Trim();
                    }
                    else if (line.StartsWith("selected_context=", StringComparison.OrdinalIgnoreCase))
                    {
                        string value = line.Substring("selected_context=".Length).Trim();
                        int context;
                        if (int.TryParse(value, out context))
                        {
                            rawSelectedContext = context;
                        }
                    }
                    else if (line.StartsWith("context_preference_schema=", StringComparison.OrdinalIgnoreCase))
                    {
                        string value = line.Substring("context_preference_schema=".Length).Trim();
                        int schema;
                        if (int.TryParse(value, out schema))
                        {
                            preferenceSchema = schema;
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
                    else if (line.StartsWith("last_engine_check_key=", StringComparison.OrdinalIgnoreCase))
                        lastEngineCheckKey = line.Substring("last_engine_check_key=".Length).Trim();
                    else if (line.StartsWith("last_basalt_update_check=", StringComparison.OrdinalIgnoreCase))
                    {
                        string value = line.Substring("last_basalt_update_check=".Length).Trim();
                        DateTime parsed;
                        if (DateTime.TryParse(value, CultureInfo.InvariantCulture,
                                DateTimeStyles.RoundtripKind, out parsed))
                        {
                            lastBasaltUpdateCheckUtc = parsed.ToUniversalTime();
                        }
                    }
                    else if (line.StartsWith("local_basalt_version=", StringComparison.OrdinalIgnoreCase))
                    {
                        localBasaltVersion = line.Substring("local_basalt_version=".Length).Trim();
                    }
                }

                if (rawSelectedContext.HasValue)
                {
                    int rawContext = rawSelectedContext.Value;
                    if (preferenceSchema < SetupWizardForm.ContextPreferenceSchema)
                    {
                        // Older preference files numbered 128K as index 0.
                        // Shift them to the current layout (64K is index 0).
                        if (rawContext >= 0 && rawContext < SetupWizardForm.LegacyContextPresetCount)
                        {
                            int shift = Contexts.Count - SetupWizardForm.LegacyContextPresetCount;
                            selectedContext = rawContext + shift;
                            legacyContextPreference = true;
                        }
                    }
                    else if (rawContext >= 0 && rawContext < Contexts.Count)
                    {
                        selectedContext = rawContext;
                    }
                }

                string credentialWarning;
                lanApiKey = LanCredentials.LoadFromPreferences(
                    LauncherStorage.PrefsReadPath, LauncherStorage.PrefsWritePath,
                    out credentialWarning);
                if (!string.IsNullOrWhiteSpace(credentialWarning))
                {
                    lanCredentialWarning = credentialWarning;
                    unreadableLanKey = string.IsNullOrWhiteSpace(lanApiKey);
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
                        string savedAlias = savedModelAlias == null
                            ? ""
                            : savedModelAlias.Trim();
                        if (string.IsNullOrWhiteSpace(savedAlias) ||
                            !SetupWizardForm.HasAliasForModel(root,
                                selectedModelPath, savedAlias))
                        {
                            // The remembered alias is gone (or was never
                            // written): use the alias the presets actually
                            // carry instead of inventing a second identity.
                            savedAlias = SetupWizardForm.FindAliasForModel(root,
                                selectedModelPath);
                        }
                        selectedModelAlias = string.IsNullOrWhiteSpace(savedAlias)
                            ? Path.GetFileNameWithoutExtension(selectedModelPath)
                            : savedAlias;
                        modelDisplayName = Path.GetFileNameWithoutExtension(selectedModelPath);
                        modelId = selectedModelAlias;
                    }
                }
            }
            catch (Exception ex)
            {
                prefsLoadFailed = true;
                DiagnosticsLog.Error(DiagnosticsArea.Config, "读取配置", "LoadPreferences",
                    "读取 control_prefs.ini 失败，已使用默认配置：" + ex.Message, ex);
            }
            EnsureModelFallback();

            // A preference written for a larger model is still legal input.
            // Keep the largest valid slot for the model that is actually
            // selected, and persist the correction once so the next start,
            // GPU preflight and the visible chip agree.
            var savedInfo = ContextPresets.Inspect(selectedModelPath);
            if (legacyContextPreference)
            {
                if (!string.IsNullOrEmpty(yarnSelection) &&
                    yarnSelection == LegacyYarnKey(savedInfo, selectedContext))
                {
                    yarnSelection = YarnKey(savedInfo, selectedContext);
                }
            }
            if (!YarnSelected(savedInfo, selectedContext) || !ContextPresets.EngineSupportsYarn(root))
                yarnSelection = "";
            int correctedContext = CorrectSelectedContext(savedInfo);
            if (correctedContext != selectedContext)
            {
                selectedContext = correctedContext;
                liveContextTokens = 0;
                // The window is not built yet. Persist once the first frame is
                // shown instead of touching the preference file in a load path
                // that tests and headless callers also use.
                contextPreferenceNeedsSave = true;
            }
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
                List<SetupModelEntry> models = SetupWizardForm.ScanModels(root);
                if (models.Count == 0)
                {
                    return;
                }
                SetupModelEntry first = models[0];
                // Prefer the alias the presets already use for this file so a
                // fallback does not create a second cache identity.
                string alias = SetupWizardForm.FindAliasForModel(root, first.Path);
                if (string.IsNullOrWhiteSpace(alias)) alias = first.Alias;
                selectedModelPath = Path.GetFullPath(first.Path);
                modelDisplayName = Path.GetFileNameWithoutExtension(selectedModelPath);
                selectedModelAlias = alias;
                modelId = alias;
            }
            catch
            {
            }
        }

        private void ApplyModelSelection(string path, string alias)
        {
            selectedModelPath = path;
            selectedModelAlias = string.IsNullOrWhiteSpace(alias)
                ? (string.IsNullOrWhiteSpace(path) ? null : Path.GetFileNameWithoutExtension(path))
                : alias.Trim();
            modelDisplayName = string.IsNullOrWhiteSpace(path)
                ? ""
                : Path.GetFileNameWithoutExtension(path);
            modelId = string.IsNullOrWhiteSpace(selectedModelAlias)
                ? modelDisplayName
                : selectedModelAlias;
            if (modelSubtitle != null)
            {
                modelSubtitle.Text = ModelSubtitleText();
            }
        }

        private string ModelSubtitleText()
        {
            if (string.IsNullOrWhiteSpace(selectedModelPath))
            {
                return UiLanguage.T("未选择模型 · 把 .basalt 放进 models 文件夹",
                    "No model · put a .basalt file in models");
            }
            string text = modelDisplayName;
            if (!string.IsNullOrWhiteSpace(selectedModelAlias) &&
                !string.Equals(selectedModelAlias, modelDisplayName,
                    StringComparison.OrdinalIgnoreCase))
            {
                text += "   ·   " + selectedModelAlias;
            }
            return text + "   ·   " + UiLanguage.T("本地推理", "Local inference");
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
                ? UiLanguage.T("自动停止服务 关", "Auto-stop off")
                : UiLanguage.T("自动停止服务 " + autoStopMinutes + "分",
                    "Auto-stop " + autoStopMinutes + "m");
        }

        private static string LauncherUpdateLabel()
        {
            return UiLanguage.T(
                "控制台 v" + LauncherUpdateChecker.CurrentVersion,
                "Console v" + LauncherUpdateChecker.CurrentVersion);
        }

        private static string LauncherLatestVersionLabel()
        {
            return LauncherUpdateLabel() + UiLanguage.T(" · 最新", " · latest");
        }

        private void ShowLauncherLatestStatus()
        {
            if (launcherUpdateButton == null || IsDisposed ||
                launcherUpdateButtonActive || launcherUpdateInProgress ||
                launcherUpdateCheckRunning || pendingLauncherUpdate != null)
            {
                return;
            }
            int revision = ++launcherStatusRevision;
            launcherUpdateButton.Text = LauncherLatestVersionLabel();
            launcherUpdateButton.ForeColor = Color.FromArgb(146, 158, 172);
            launcherUpdateButton.BorderColor = Color.Transparent;
            launcherUpdateButton.Invalidate();
            ResetLauncherStatusLater(revision);
        }

        private async void ResetLauncherStatusLater(int revision)
        {
            try
            {
                await Task.Delay(2600);
            }
            catch
            {
                return;
            }
            if (IsDisposed || revision != launcherStatusRevision ||
                launcherUpdateButtonActive || launcherUpdateInProgress ||
                launcherUpdateCheckRunning || pendingLauncherUpdate != null)
            {
                return;
            }
            launcherUpdateButton.Text = LauncherUpdateLabel();
            launcherUpdateButton.ForeColor = Color.FromArgb(146, 158, 172);
            launcherUpdateButton.BorderColor = Color.Transparent;
            launcherUpdateButton.Invalidate();
        }

        private void ShowAutoStopDialog()
        {
            if (busy) return;
            using (var dialog = new AutoStopForm(autoStopMinutes))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
            }
            LoadAutoStopPreference();
            lastServiceActivityUtc = DateTime.UtcNow;
            footerLabel.ForeColor = Color.FromArgb(88, 101, 116);
            footerLabel.Text = autoStopMinutes <= 0
                ? UiLanguage.T("已关闭自动停止服务", "Auto-stop service disabled")
                : UiLanguage.T("已设置空闲 " + autoStopMinutes + " 分钟后停止服务",
                    "Stop after " + autoStopMinutes + " idle minutes");
        }

        private bool PreferencesPointTo(string path, string alias)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                string saved = LauncherStorage.ReadValue(prefsPath,
                    "selected_model").Trim();
                if (string.IsNullOrWhiteSpace(saved)) return false;
                string savedPath = Path.IsPathRooted(saved)
                    ? Path.GetFullPath(saved)
                    : Path.GetFullPath(Path.Combine(root, saved));
                if (!string.Equals(savedPath, Path.GetFullPath(path),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                string expected = string.IsNullOrWhiteSpace(alias)
                    ? Path.GetFileNameWithoutExtension(path)
                    : alias.Trim();
                string savedAlias = LauncherStorage.ReadValue(prefsPath,
                    "selected_model_alias").Trim();
                if (string.IsNullOrWhiteSpace(savedAlias))
                {
                    savedAlias = Path.GetFileNameWithoutExtension(savedPath);
                }
                return string.Equals(savedAlias, expected,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private bool SavePreferences()
        {
            return SavePreferencesCore(false);
        }

        private bool SavePreferencesCore(bool replaceKey)
        {
            try
            {
                bool writeKey = !unreadableLanKey || replaceKey;
                string protectedKey = "";
                string protectError;
                if (writeKey && !LanCredentials.TryProtect(lanApiKey ?? "", out protectedKey,
                        out protectError))
                {
                    lanCredentialWarning = protectError;
                    return false;
                }
                var values = new List<KeyValuePair<string, string>>();
                values.Add(new KeyValuePair<string, string>("open_web_on_start",
                    openWebOnStart ? "1" : "0"));
                values.Add(new KeyValuePair<string, string>("lan_share",
                    lanShareEnabled ? "1" : "0"));
                // Never write the long-lived key in plaintext. lan_api_key is
                // explicitly blanked so a file migrated from an older build
                // cannot keep both a protected and a readable copy.
                if (writeKey)
                {
                    values.Add(new KeyValuePair<string, string>("lan_api_key", ""));
                    values.Add(new KeyValuePair<string, string>(LanCredentials.ProtectedKey, protectedKey));
                }
                values.Add(new KeyValuePair<string, string>("language",
                    UiLanguage.English ? "en" : "zh"));
                values.Add(new KeyValuePair<string, string>("server_port",
                    ServerEndpoint.Port.ToString(CultureInfo.InvariantCulture)));
                values.Add(new KeyValuePair<string, string>("gpu_cards",
                    GpuCardsPreferenceText()));
                values.Add(new KeyValuePair<string, string>("gpu_cards_uuid",
                    GpuCardsUuidPreferenceText()));
                values.Add(new KeyValuePair<string, string>("selected_context",
                    selectedContext.ToString(CultureInfo.InvariantCulture)));
                values.Add(new KeyValuePair<string, string>("context_preference_schema",
                    SetupWizardForm.ContextPreferenceSchema.ToString(CultureInfo.InvariantCulture)));
                values.Add(new KeyValuePair<string, string>("yarn_selection",
                    !string.IsNullOrEmpty(yarnSelection) &&
                    YarnSelected(ContextPresets.Inspect(selectedModelPath), selectedContext)
                        ? yarnSelection : ""));
                values.Add(new KeyValuePair<string, string>("selected_model",
                    GetModelPreferenceValue()));
                values.Add(new KeyValuePair<string, string>("selected_model_alias",
                    selectedModelAlias ?? ""));
                values.Add(new KeyValuePair<string, string>("auto_stop_minutes",
                    autoStopMinutes.ToString(CultureInfo.InvariantCulture)));
                values.Add(new KeyValuePair<string, string>("local_basalt_version",
                    localBasaltVersion ?? ""));
                values.Add(new KeyValuePair<string, string>("last_engine_check_key", lastEngineCheckKey));
                values.Add(new KeyValuePair<string, string>("last_basalt_update_check",
                    lastBasaltUpdateCheckUtc == DateTime.MinValue
                        ? ""
                        : lastBasaltUpdateCheckUtc.ToString("o", CultureInfo.InvariantCulture)));
                // Keep the legacy global KV mode, and leave every scoped
                // kv_resident_* key in the file untouched.
                string kvResidentMode = LauncherStorage.ReadValue(
                    LauncherStorage.PrefsReadPath, "kv_resident_mode");
                if (!string.IsNullOrWhiteSpace(kvResidentMode))
                {
                    values.Add(new KeyValuePair<string, string>("kv_resident_mode",
                        kvResidentMode));
                }
                if (!LauncherStorage.UpdateValues(prefsPath, values)) return false;
                if (writeKey)
                {
                    unreadableLanKey = false;
                    lanCredentialWarning = "";
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void UpdateEndpointText()
        {
            if (addressLabel == null)
            {
                return;
            }
            addressLabel.Text = UiLanguage.T(
                ServerEndpoint.ApiBaseUrl + "    ·    关闭窗口不会卸载模型",
                ServerEndpoint.ApiBaseUrl + "    ·    Model stays loaded on close");
        }

        internal void ApplyLanguage()
        {
            UiLanguage.Apply(this);
            UpdateEndpointText();
            UpdateAutoStopButton();
            UpdateLanShareButton();
            if (gpuButton != null)
            {
                gpuButton.Text = UiLanguage.T("多卡配置", "Multi-GPU");
            }
            if (startButton != null && !busy)
            {
                ApplyServiceButton(running, true, running
                    ? UiLanguage.T("停止服务", "Stop service")
                    : UiLanguage.T("启动服务", "Start service"));
            }
            if (launcherUpdateButton != null && !launcherUpdateButtonActive &&
                !launcherUpdateInProgress && !launcherUpdateCheckRunning)
            {
                launcherUpdateButton.Text = LauncherUpdateLabel();
            }
            ApplyBasaltVersionLabel();
            if (phaseReadout != null)
            {
                phaseReadout.Invalidate();
            }
            if (contextChip != null)
            {
                contextChip.Invalidate();
            }
            if (historyButton != null)
            {
                string historyText = UiLanguage.T("运行记录", "Run history");
                historyButton.AccessibleName = historyText;
                if (historyTip != null) historyTip.SetToolTip(historyButton, historyText);
            }
            Invalidate(true);
        }

        private void OpenLog()
        {
            try
            {
                if (File.Exists(DiagnosticsLog.FilePath))
                {
                    Process.Start(new ProcessStartInfo(DiagnosticsLog.FilePath)
                    {
                        UseShellExecute = true
                    });
                    return;
                }
                DiagnosticsLog.OpenLogFolder();
            }
            catch (Exception ex)
            {
                FailureDialog.ShowError(this, UiLanguage.T("打开运行日志失败", "Failed to open log"),
                    DiagnosticsLog.FilePath, ex, DiagnosticsArea.Ui, DiagnosticsLog.LauncherLogPath(root));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SuspendRunHistoryOnConsoleExit();
                if (pollTimer != null)
                {
                    pollTimer.Stop();
                    pollTimer.Dispose();
                }
                if (footerTip != null)
                {
                    footerTip.Dispose();
                }
                if (updateCancelSource != null)
                {
                    updateCancelSource.Dispose();
                    updateCancelSource = null;
                }
                PerformanceOverlayForm.Shutdown();
            }
            base.Dispose(disposing);
        }

        internal static int ContextPopupMaxHeight(Rectangle anchor, Rectangle bounds, int gap)
        {
            int belowSpace = bounds.Bottom - gap - (anchor.Bottom + gap);
            int aboveSpace = anchor.Top - gap - (bounds.Top + gap);
            int sideSpace = Math.Max(belowSpace, aboveSpace);
            int maxHeight = bounds.Height - gap * 2;
            if (sideSpace > 0) maxHeight = Math.Min(maxHeight, sideSpace);
            return Math.Max(1, maxHeight);
        }

        internal static Point PlaceContextPopup(Rectangle anchor, Size popupSize, Rectangle bounds, int gap)
        {
            int minX = bounds.Left + gap;
            int maxX = bounds.Right - gap - popupSize.Width;
            if (maxX < minX) maxX = minX;
            int minY = bounds.Top + gap;
            int maxY = bounds.Bottom - gap - popupSize.Height;
            if (maxY < minY) maxY = minY;
            Point point = new Point(anchor.Right - popupSize.Width, anchor.Bottom + gap);
            if (point.Y + popupSize.Height > bounds.Bottom - gap)
            {
                int aboveY = anchor.Top - gap - popupSize.Height;
                point.Y = aboveY >= minY ? aboveY : maxY;
            }
            if (point.X > maxX) point.X = maxX;
            if (point.X < minX) point.X = minX;
            if (point.Y > maxY) point.Y = maxY;
            if (point.Y < minY) point.Y = minY;
            return point;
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

        internal sealed class ServerState
        {
            public string ModelId = "Qwen4-35B-A3B";
            public string Status = "";
            public string LoadError = "";
            public long CompletedRequests, Queued;
            public long ServerStarted;
            public long MaxRunningSlots;
            public string LiveState = "";
            public bool Asleep;
            public long Context;
            public long ExpertSlots;
            public long ExpertTotal;
            public long EnginePoolWorkers;
            public long ContextUsed;
            public double VramUsed;
            public double VramTotal;
            public double RamUsed;
            public double RamTotal;
            public double TokS;
            public double DisplayTokS;
            public double LivePrefillTokS;
            public double LiveElapsedS;
            public long LiveGenerated;
            public long LivePromptTokens;
            public long LiveReusedTokens;
            public long LivePrefillDone;
            public bool HasSlotPrefillState;
            public double BestDecodeTokS;
            public double BestDecodeTime;
            public double BestPrefillTokS;
            public double BestPrefillTime;
            public string EngineVersion = "";
            public string EngineCommit = "";
            public string DriverVersion = "";
            public string CudaVersion = "";
            public long SpillExperts;
            public long SpillBytes;
            public RunConversationStats Conversation;
            public List<RunGpuSnapshot> GpuSnapshots = new List<RunGpuSnapshot>();
            public long ActiveSlots;
            public long PollId;
            public double RuntimeSampleMonotonicSec;
            public double LastDecodeTokS;
            public bool DecodeLive;
            public long LastPromptTokens;
            public long LastPromptReused;
            public double LastPromptMs;
            public double PrefillTokS;
            public bool PrefillLive;
            public bool PrefillAvailable;
            public double CpuPercent = -1;
            public List<RunRequestRow> RunRequests = new List<RunRequestRow>();
            public List<GpuReading> Gpus = new List<GpuReading>();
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
            get { return UiTheme.IsLight ? UiTheme.CardTopBack : Color.FromArgb(21, 27, 35); }
        }
        public override Color ImageMarginGradientBegin
        {
            get { return UiTheme.IsLight ? UiTheme.CardTopBack : Color.FromArgb(21, 27, 35); }
        }
        public override Color ImageMarginGradientMiddle
        {
            get { return UiTheme.IsLight ? UiTheme.CardTopBack : Color.FromArgb(21, 27, 35); }
        }
        public override Color ImageMarginGradientEnd
        {
            get { return UiTheme.IsLight ? UiTheme.CardTopBack : Color.FromArgb(21, 27, 35); }
        }
        public override Color MenuBorder
        {
            get { return UiTheme.IsLight ? Color.FromArgb(208, 216, 226) : Color.FromArgb(45, 56, 69); }
        }
        public override Color MenuItemBorder
        {
            get { return UiTheme.IsLight ? Color.FromArgb(196, 206, 218) : Color.FromArgb(45, 56, 69); }
        }
        public override Color MenuItemSelected
        {
            get { return UiTheme.IsLight ? Color.FromArgb(234, 240, 247) : Color.FromArgb(39, 47, 58); }
        }
        public override Color MenuItemSelectedGradientBegin
        {
            get { return UiTheme.IsLight ? Color.FromArgb(234, 240, 247) : Color.FromArgb(39, 47, 58); }
        }
        public override Color MenuItemSelectedGradientEnd
        {
            get { return UiTheme.IsLight ? Color.FromArgb(234, 240, 247) : Color.FromArgb(39, 47, 58); }
        }
        public override Color SeparatorDark
        {
            get { return UiTheme.IsLight ? Color.FromArgb(220, 227, 236) : Color.FromArgb(45, 56, 69); }
        }
        public override Color SeparatorLight
        {
            get { return UiTheme.IsLight ? Color.FromArgb(220, 227, 236) : Color.FromArgb(45, 56, 69); }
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
        private readonly int currentIndex;
        private readonly long currentTokens;
        private readonly string footerText;
        private readonly Control anchorControl;
        private readonly float scale;
        private readonly Font titleFont;
        private readonly Font subFont;
        private readonly Font itemFont;
        private readonly Font tokenFont;
        private readonly Font footFont;
        private int hoverIndex = -1;
        private int activeIndex = -1;
        private bool readyToClose;
        private bool cloakedForFirstFrame;
        private bool windowShown;
        private bool layeredEntrance;
        private Point targetLocation;

        private const int BaseWidth = 136;
        private const int MaxBaseWidth = 216;
        private const int BaseHeader = 6;
        private const int BaseRow = 42;
        private const int BaseFooter = 30;

        internal static int NaturalHeight(int itemCount, float dpiScale)
        {
            int baseHeight = BaseHeader + BaseRow * Math.Max(1, itemCount) + BaseFooter;
            return (int)Math.Round(baseHeight * dpiScale);
        }

        public ContextSelectorPopup(IList<ContextSelectorItem> options, int current,
            long tokens, string footer, float dpiScale, Control anchor, int maxHeight = 0)
        {
            items = new List<ContextSelectorItem>(options);
            currentIndex = current;
            currentTokens = tokens;
            footerText = footer ?? "";
            anchorControl = anchor;
            // A short work area at 200% must not push the last row or the footer
            // outside the screen. Shrink the popup as one block, never clip it.
            int naturalHeight = BaseHeader + BaseRow * Math.Max(1, items.Count) + BaseFooter;
            float fittedScale = dpiScale;
            if (maxHeight > 0 && naturalHeight * fittedScale > maxHeight)
            {
                fittedScale = Math.Min(fittedScale,
                    Math.Max(0.75f, maxHeight / (float)naturalHeight));
            }
            scale = fittedScale;

            Text = UiLanguage.T("上下文长度", "Context length");
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = UiTheme.WindowBack;
            DoubleBuffered = true;
            KeyPreview = true;
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw, true);

            titleFont = UiScale.CreateFont("Microsoft YaHei UI", 8.6F, FontStyle.Bold, scale);
            subFont = UiScale.CreateFont("Microsoft YaHei UI", 6.9F, FontStyle.Regular, scale);
            itemFont = UiScale.CreateFont("Microsoft YaHei UI", 9.6F, FontStyle.Bold, scale);
            tokenFont = UiScale.CreateFont("Microsoft YaHei UI", 6.8F, FontStyle.Regular, scale);
            footFont = UiScale.CreateFont("Microsoft YaHei UI", 6.9F, FontStyle.Regular, scale);

            activeIndex = CurrentItemIndex();
            if (activeIndex < 0 && items.Count > 0)
            {
                activeIndex = 0;
            }

            int popupWidth = ComputePopupWidth(anchor);
            ClientSize = new Size(
                popupWidth,
                S(BaseHeader + BaseRow * Math.Max(1, items.Count) + BaseFooter));
            UpdateRegion();

            Shown += delegate
            {
                readyToClose = true;
                Activate();
                Focus();
            };
        }

        private int ComputePopupWidth(Control anchor)
        {
            int targetWidth = anchor != null && !anchor.IsDisposed && anchor.Width > 0
                ? anchor.Width
                : S(BaseWidth);
            int maxWidth = Math.Max(targetWidth, S(MaxBaseWidth));
            int needed = targetWidth;

            // RowBounds insets by S(10) and OnPaint reserves S(48) for dot/checkmark padding.
            int labelPadding = S(60);
            for (int i = 0; i < items.Count; i++)
            {
                string label = items[i].Label;
                if (string.IsNullOrEmpty(label))
                {
                    continue;
                }
                int labelWidth = TextRenderer.MeasureText(
                    label, itemFont, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPrefix).Width + labelPadding;
                if (labelWidth > needed)
                {
                    needed = labelWidth;
                }
            }

            if (!string.IsNullOrWhiteSpace(footerText))
            {
                int footerWidth = TextRenderer.MeasureText(
                    footerText, footFont, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPrefix).Width + S(26);
                if (footerWidth > needed)
                {
                    needed = footerWidth;
                }
            }

            return Math.Min(maxWidth, needed);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000;
                if (UiMotion.Enabled)
                {
                    cp.ExStyle |= 0x00080000; // WS_EX_LAYERED for smooth flyout fade
                    layeredEntrance = true;
                }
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

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UiMotion.DisableWindowTransitions(Handle);
            if (layeredEntrance)
            {
                UiMotion.SetWindowAlpha(Handle, 0);
                cloakedForFirstFrame = false;
            }
            else if (!windowShown)
            {
                cloakedForFirstFrame = UiMotion.SetWindowCloaked(Handle, true);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            windowShown = true;
            if (layeredEntrance)
            {
                targetLocation = Location;
                int dropOffset = Math.Max(2, (int)Math.Round(4f * scale));
                Rectangle work = Screen.FromControl(this).WorkingArea;
                int startY = Math.Max(work.Top, targetLocation.Y - dropOffset);
                Location = new Point(targetLocation.X, startY);
                UiMotion.PaintWindowSynchronously(this);
                UiMotion.Animate(this, "popup-entrance", 0f, 1f, UiMotion.PopupEntranceMs,
                    delegate(float t)
                    {
                        if (IsDisposed || !IsHandleCreated) return;
                        byte alpha = (byte)Math.Round(255f * t);
                        int y = (int)Math.Round(startY + (targetLocation.Y - startY) * t);
                        if (Location.Y != y) Location = new Point(targetLocation.X, y);
                        UiMotion.SetWindowAlpha(Handle, alpha);
                    }, UiMotionCurve.Windows11Decelerate, true);
            }
            else
            {
                UiMotion.PaintAndRevealCloakedWindow(this, ref cloakedForFirstFrame);
            }
            base.OnShown(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            UiMotion.Stop(this, "popup-entrance");
            UiMotion.ClearCloakIfNeeded(this, ref cloakedForFirstFrame);
            base.OnFormClosing(e);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            cloakedForFirstFrame = false;
            base.OnHandleDestroyed(e);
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
            if (keyData == Keys.Up)
            {
                MoveActive(-1);
                return true;
            }
            if (keyData == Keys.Down)
            {
                MoveActive(1);
                return true;
            }
            if (keyData == Keys.Home)
            {
                MoveActive(-items.Count);
                return true;
            }
            if (keyData == Keys.End)
            {
                MoveActive(items.Count);
                return true;
            }
            if (keyData == Keys.Enter)
            {
                Choose(activeIndex);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void MoveActive(int delta)
        {
            if (items.Count == 0)
            {
                return;
            }
            int next = activeIndex < 0 ? 0 : activeIndex + delta;
            next = Math.Max(0, Math.Min(items.Count - 1, next));
            if (next != activeIndex)
            {
                activeIndex = next;
                hoverIndex = next;
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int next = HitTest(e.Location);
            if (next != hoverIndex)
            {
                hoverIndex = next;
                if (next >= 0)
                {
                    activeIndex = next;
                }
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
            Choose(HitTest(e.Location));
        }

        private void Choose(int index)
        {
            if (index < 0 || index >= items.Count)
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
            e.Graphics.Clear(UiTheme.Surface(BackColor));

            UiTheme.PaintMenu(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), S(13));
            for (int i = 0; i < items.Count; i++)
            {
                Rectangle row = RowBounds(i);
                bool hover = i == hoverIndex;
                bool current = i == CurrentItemIndex();
                bool active = i == activeIndex;

                if (hover || current || active)
                {
                    UiTheme.PaintMenuSelection(e.Graphics, row, S(8), hover || active);
                }

                int dotX = row.X + S(11);
                int dotY = row.Top + row.Height / 2;
                using (var dot = new SolidBrush(hover || current || active
                           ? Color.FromArgb(240, 166, 58)
                           : (UiTheme.IsLight ? Color.FromArgb(164, 178, 196) : Color.FromArgb(78, 92, 108))))
                {
                    e.Graphics.FillEllipse(dot, dotX, dotY - S(2), S(4), S(4));
                }

                Color itemInk = UiTheme.IsLight
                    ? (hover || active || current ? Color.FromArgb(148, 78, 8) : Color.FromArgb(30, 40, 52))
                    : (hover ? Color.FromArgb(255, 242, 218)
                        : active ? Color.FromArgb(246, 231, 205)
                        : current ? Color.FromArgb(236, 222, 198)
                        : Color.FromArgb(226, 233, 241));
                TextRenderer.DrawText(e.Graphics, items[i].Label, itemFont,
                    new Rectangle(row.X + S(21), row.Y, row.Width - S(48), row.Height),
                    itemInk,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                int cx = row.Right - S(16);
                int cy = row.Top + row.Height / 2;
                Color accentInk = UiTheme.IsLight ? Color.FromArgb(200, 118, 18) : Color.FromArgb(240, 166, 58);
                if (current)
                {
                    using (var check = new Pen(accentInk,
                               Math.Max(1.2f, scale * 1.15f)))
                    {
                        check.StartCap = LineCap.Round;
                        check.EndCap = LineCap.Round;
                        e.Graphics.DrawLines(check, new[]
                        {
                            new PointF(cx - S(4), cy),
                            new PointF(cx - S(1), cy + S(3)),
                            new PointF(cx + S(4), cy - S(4))
                        });
                    }
                }
                else if (hover)
                {
                    using (var arrow = new Pen(accentInk, Math.Max(1f, scale)))
                    {
                        e.Graphics.DrawLine(arrow, cx - S(3), cy - S(3), cx, cy);
                        e.Graphics.DrawLine(arrow, cx, cy, cx - S(3), cy + S(3));
                    }
                }

                if (i < items.Count - 1)
                {
                    Color sepColor = UiTheme.IsLight ? Color.FromArgb(226, 232, 240) : Color.FromArgb(31, 40, 51);
                    using (var sep = new Pen(sepColor, Math.Max(1f, scale * 0.7f)))
                    {
                        e.Graphics.DrawLine(sep, row.X + S(14), row.Bottom - S(1),
                            row.Right - S(14), row.Bottom - S(1));
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(footerText))
            {
                int footerTop = S(BaseHeader + BaseRow * items.Count);
                TextRenderer.DrawText(e.Graphics, footerText, footFont,
                    new Rectangle(S(12), footerTop, Width - S(24), S(BaseFooter - 6)),
                    UiTheme.Ink(Color.FromArgb(126, 140, 155)),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        private int CurrentItemIndex()
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Index == currentIndex)
                {
                    return i;
                }
            }
            if (currentTokens > 0)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].Tokens == currentTokens)
                    {
                        return i;
                    }
                }
            }
            return -1;
        }

        internal int ActiveIndex
        {
            get { return activeIndex; }
        }

        internal string FooterText
        {
            get { return footerText; }
        }

        internal Rectangle RowBounds(int index)
        {
            return new Rectangle(S(5), S(BaseHeader) + S(BaseRow * index),
                Width - S(10), S(BaseRow));
        }

        private int HitTest(Point point)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (RowBounds(i).Contains(point))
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
                UiMotion.Stop(this, "popup-entrance");
                UiMotion.ClearCloakIfNeeded(this, ref cloakedForFirstFrame);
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
        private readonly long currentContext;
        private readonly string apiKey;
        private readonly Dictionary<AgentPresetKind, Label> presetStates =
            new Dictionary<AgentPresetKind, Label>();

        public AgentConfigForm(string baseUrl, string apiKey, string model,
            long contextTokens = 0)
        {
            currentModel = model;
            currentContext = contextTokens;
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

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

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

            var close = new FlatButton();
            close.Text = "关闭";
            close.Location = new Point(384, 318);
            close.Size = new Size(76, 28);
            close.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
            close.NormalBack = Color.FromArgb(27, 34, 43);
            close.HoverBack = Color.FromArgb(40, 49, 61);
            close.PressedBack = Color.FromArgb(22, 28, 36);
            close.BorderColor = Color.FromArgb(44, 55, 68);
            close.ForeColor = Color.FromArgb(170, 181, 193);
            close.BackColor = Color.Transparent;
            close.TabStop = true;
            close.Cursor = Cursors.Hand;
            close.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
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
            copyStatus.Location = new Point(20, 320);
            copyStatus.Size = new Size(354, 24);
            copyStatus.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            copyStatus.ForeColor = Color.FromArgb(78, 211, 154);
            copyStatus.BackColor = Color.Transparent;
            copyStatus.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(copyStatus);

            // Populate preset states before the window appears so cards do
            // not first paint "检测中" and then change a frame later.
            RefreshPresetStates();
            Shown += delegate
            {
                if (!ContainsFocus)
                {
                    Activate();
                    BringToFront();
                }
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
                ServerEndpoint.ApiBaseUrl, apiKey,
                GetPresetModelName(), GetPresetContextTokens());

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

        /// <summary>
        /// Snapshot taken when the Agent dialog opened: the running service's
        /// actual n_ctx when available, otherwise the corrected preset value.
        /// </summary>
        private long GetPresetContextTokens()
        {
            return currentContext;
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
        Close,
        Gear
    }

    internal sealed class StatusDot : Control
    {
        private Color dotColor = Color.FromArgb(142, 154, 168);
        private Color shownColor = Color.FromArgb(142, 154, 168);
        private bool colorInitialized;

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
                if (!colorInitialized)
                {
                    colorInitialized = true;
                    shownColor = value;
                    Invalidate();
                    return;
                }
                Color from = shownColor;
                Color to = value;
                UiMotion.Stop(this, "status-dot");
                UiMotion.Animate(this, "status-dot", 0f, 1f, UiMotion.StatusMs, delegate(float progress)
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
            using (var core = new SolidBrush(Enabled ? UiTheme.Ink(shownColor)
                       : (UiTheme.IsLight ? Color.FromArgb(154, 166, 180) : Color.FromArgb(84, 95, 108))))
            {
                e.Graphics.FillEllipse(core, cx - unit * 0.16f, cy - unit * 0.16f, unit * 0.32f, unit * 0.32f);
            }
        }
    }

    internal sealed class StartupProgressBar : Control
    {
        private int value;
        private float displayValue;

        private readonly System.Windows.Forms.Timer sweep = new System.Windows.Forms.Timer { Interval = 16 };
        private readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();

        private void SyncSweep()
        {
            bool active = Visible && value > 0 && value < 100 && UiMotion.Enabled;
            if (active == sweep.Enabled) return;
            if (active) clock.Restart();
            else clock.Reset();
            sweep.Enabled = active;
            Invalidate();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Disposing && !IsDisposed) SyncSweep();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                sweep.Dispose();
                UiMotion.Stop(this);
            }
            base.Dispose(disposing);
        }

        public StartupProgressBar()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.ResizeRedraw, true);
            sweep.Tick += delegate
            {
                SyncSweep();
                if (sweep.Enabled) Invalidate();
            };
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
                SyncSweep();
                // Finishing at 100% gets a slightly quicker response so the
                // completed state lands promptly instead of dragging behind
                // the just-set percentage.
                float response = next >= 100 ? 0.24f : 0.34f;
                UiMotion.Spring(this, "startup-progress", displayValue, next, response, 1.0f,
                    delegate(float progress)
                    {
                        displayValue = Math.Max(0f, Math.Min(100f, progress));
                        Invalidate();
                    }, 0.04f);
            }
        }

        internal float DisplayValue
        {
            get { return displayValue; }
        }

        internal bool IsDisplayComplete
        {
            get { return value >= 100 && displayValue >= 99.95f; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 0 || Height <= 0) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float h = Height;
            bool light = UiTheme.IsLight;
            var rail = new RectangleF(0, 0, Width, h);
            using (var path = CardPanel.RoundRectF(rail, h / 2))
            using (var track = new SolidBrush(light ? Color.FromArgb(204, 214, 224) : Color.FromArgb(39, 50, 64)))
                g.FillPath(track, path);

            float end = Width * displayValue / 100f;
            if (end < 0.5f) return;
            var bounds = new RectangleF(0, 0, end, h);
            using (var path = CardPanel.RoundRectF(bounds, h / 2))
            using (var fill = new LinearGradientBrush(bounds, Color.Black, Color.Black, 0f))
            {
                fill.InterpolationColors = new ColorBlend {
                    Positions = new[] { 0f, 0.56f, 0.94f, 1f },
                    Colors = light
                        ? new[] { Color.FromArgb(53, 85, 128), Color.FromArgb(44, 118, 161),
                            Color.FromArgb(24, 150, 177), Color.FromArgb(25, 109, 151) }
                        : new[] { Color.FromArgb(198, 88, 40), Color.FromArgb(244, 133, 41),
                            Color.FromArgb(255, 186, 70), Color.FromArgb(255, 218, 140) }
                };
                g.FillPath(fill, path);
                if (!sweep.Enabled || end < h) return;
                GraphicsState state = g.Save();
                try
                {
                    // Lighting stays inside the animated value, including during a stall.
                    g.SetClip(path, CombineMode.Intersect);
                    PaintFlow(g, end, h, light, clock.Elapsed.TotalSeconds);
                }
                finally { g.Restore(state); }
            }
        }

        private void PaintFlow(Graphics g, float end, float h, bool light, double seconds)
        {
            Color ice = light ? Color.FromArgb(198, 252, 255) : Color.FromArgb(255, 247, 206);
            // A short burst for each advance. At rest a pair of staggered
            // streaks accelerates into the leading edge, then dissipates.
            float advance = UiMotion.Clamp01((value - displayValue) / 6f);
            float phase = (float)((seconds % 1.58) / 1.58);
            float travel = Math.Min(1f, phase / 0.78f);
            float x = end * travel * (0.52f + 0.48f * travel);
            float impact = (float)Math.Exp(-Math.Pow((phase - 0.79) / 0.092, 2));
            float tail = Math.Min(end, h * (7f + 10f * advance + 5f * impact));
            Streak(g, end, tail, 0, h, ice, 95 + (int)(125 * advance + 32 * impact));
            float length = Math.Min(end * 0.6f, h * 17);
            int alpha = (int)(190 * Math.Min(1f, travel * 5) * Math.Min(1f, (1f - phase) * 5));
            Streak(g, x, length, 0, h, ice, alpha / 2);
            Streak(g, x, length * 0.72f, h * 0.18f, h * 0.28f, ice, alpha);
            Streak(g, x - length * 0.22f, length * 0.52f, h * 0.63f, h * 0.2f, ice, alpha);
            float core = h * (0.42f + 0.22f * impact);
            using (var tip = new SolidBrush(Color.FromArgb(192 + (int)(60 * impact), ice)))
                g.FillEllipse(tip, end - (h + core) / 2f, (h - core) / 2f, core, core);
        }

        private static void Streak(Graphics g, float head, float length, float y,
            float height, Color color, int alpha)
        {
            if (alpha <= 0 || head <= 0 || length < 1f) return;
            var rect = new RectangleF(head - length, y, length, height);
            using (var brush = new LinearGradientBrush(rect, Color.FromArgb(0, color),
                Color.FromArgb(alpha, color), 0f))
            {
                brush.Blend = new Blend {
                    Positions = new[] { 0f, 0.62f, 0.92f, 1f },
                    Factors = new[] { 0f, 0.22f, 1f, 0f }
                };
                g.FillRectangle(brush, rect);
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

        public void SetReadout(string decode, string prefill, Color decodeLabel, Color prefillLabel,
            Color decodeColor, Color prefillColor)
        {
            decodeValue = string.IsNullOrEmpty(decode) ? "—" : decode;
            prefillValue = string.IsNullOrEmpty(prefill) ? "—" : prefill;
            decodeLabelColor = decodeLabel;
            prefillLabelColor = prefillLabel;
            decodeValueColor = decodeColor;
            prefillValueColor = prefillColor;
            Invalidate();
        }

        public void SetReadout(string decode, string prefill, Color labelColor,
            Color decodeColor, Color prefillColor)
        {
            SetReadout(decode, prefill, labelColor, labelColor, decodeColor, prefillColor);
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
            Color dividerColor = UiTheme.IsLight
                ? Color.FromArgb(218, 226, 236)
                : Color.FromArgb(35, 45, 56);
            using (var divider = new Pen(dividerColor, Math.Max(1f, S(1))))
            {
                e.Graphics.DrawLine(divider, dividerX, S(1), dividerX, Height - S(1));
            }

            DrawGroup(e.Graphics, 0, dividerX - S(8), UiLanguage.T("解码", "DECODE"), decodeValue,
                UiTheme.Ink(decodeLabelColor), UiTheme.Ink(decodeValueColor));
            DrawGroup(e.Graphics, dividerX + S(16), Width, UiLanguage.T("预填充", "PREFILL"), prefillValue,
                UiTheme.Ink(prefillLabelColor), UiTheme.Ink(prefillValueColor));
        }

        private void DrawGroup(Graphics graphics, int x, int maxRight, string label, string value,
            Color labelColor, Color valueColor)
        {
            const TextFormatFlags measureFlags = TextFormatFlags.NoPadding |
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            const TextFormatFlags drawFlags = TextFormatFlags.VerticalCenter |
                TextFormatFlags.Left | TextFormatFlags.NoPrefix |
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;

            Size labelSize = TextRenderer.MeasureText(graphics, label, UiScale.FontFor(this, labelFont),
                new Size(10000, Math.Max(1, Height)), measureFlags);
            int labelWidth = Math.Max(1, labelSize.Width + S(2));
            TextRenderer.DrawText(graphics, label, UiScale.FontFor(this, labelFont),
                new Rectangle(x, 0, Math.Min(labelWidth, Math.Max(1, maxRight - x)), Height), labelColor, drawFlags);

            int valueX = x + labelWidth + S(10);
            if (valueX >= maxRight)
            {
                return;
            }
            int available = maxRight - valueX;
            Font valueFace = UiScale.FontFor(this, valueFont);
            Size needed = TextRenderer.MeasureText(graphics, value, valueFace,
                new Size(10000, Math.Max(1, Height)), measureFlags);
            if (needed.Width > available)
            {
                float fit = Math.Max(0.78f, available / (float)needed.Width);
                using (var compact = new Font(valueFace.FontFamily,
                    valueFace.Size * fit, valueFace.Style, valueFace.Unit))
                {
                    TextRenderer.DrawText(graphics, value, compact,
                        new Rectangle(valueX, 0, available, Height), valueColor, drawFlags);
                }
            }
            else
            {
                TextRenderer.DrawText(graphics, value, valueFace,
                    new Rectangle(valueX, 0, available, Height), valueColor, drawFlags);
            }
        }

        private int S(float value)
        {
            return (int)Math.Round(value * UiScale.For(this));
        }
    }

    internal sealed class SpeedTrendPanel : Control
    {
        private const int Capacity = 60;
        private const int MinimumSampleMilliseconds = 1000;
        private readonly List<float> decodeHistory = new List<float>();
        private readonly List<float> prefillHistory = new List<float>();
        private readonly Color activeLine = Color.FromArgb(246, 183, 89);
        private readonly Color idleLine = Color.FromArgb(196, 205, 216);
        private readonly Font axisFont = new Font("Consolas", 7.2F,
            FontStyle.Regular, GraphicsUnit.Point);
        private long lastSampleTick;
        private bool decodeActive;
        private bool prefillActive;
        private double shownDecode;
        private double shownPrefill;

        public SpeedTrendPanel()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
        }

        public void SetSample(double decode, double prefill, bool loaded,
            bool decodeLive, bool prefillLive)
        {
            if (!loaded)
            {
                ClearHistory();
                return;
            }

            decode = Sanitize(decode);
            prefill = Sanitize(prefill);
            shownDecode = decode;
            shownPrefill = prefill;
            bool wasDecodeActive = decodeActive;
            bool wasPrefillActive = prefillActive;
            decodeActive = decodeLive;
            prefillActive = prefillLive;

            long now = Stopwatch.GetTimestamp();
            bool newSlot = lastSampleTick == 0 ||
                (now - lastSampleTick) * 1000.0 / Stopwatch.Frequency >=
                MinimumSampleMilliseconds;
            if (newSlot)
            {
                // Idle time is sampled as zero, so the rolling line stays
                // continuous across gaps between requests instead of breaking
                // into disconnected fragments. The official Web history
                // behaves the same way: a flat bottom run with the request
                // bumps still visible when the chart is idle.
                AddSample(decodeHistory, decodeActive ? (float)decode : 0f);
                AddSample(prefillHistory, prefillActive ? (float)prefill : 0f);
                lastSampleTick = now;
            }
            else
            {
                // Within the current second, keep the newest active slot live.
                if (decodeActive)
                {
                    ReplaceLast(decodeHistory, (float)decode);
                }
                if (prefillActive)
                {
                    ReplaceLast(prefillHistory, (float)prefill);
                }
            }

            if (newSlot || decodeActive || prefillActive ||
                wasDecodeActive != decodeActive || wasPrefillActive != prefillActive)
            {
                Invalidate();
            }
        }

        public void ClearHistory()
        {
            bool hadHistory = decodeHistory.Count > 0 || prefillHistory.Count > 0 ||
                decodeActive || prefillActive || lastSampleTick != 0;
            decodeHistory.Clear();
            prefillHistory.Clear();
            decodeActive = false;
            prefillActive = false;
            shownDecode = 0;
            shownPrefill = 0;
            lastSampleTick = 0;
            if (hadHistory)
            {
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            int dividerX = (int)Math.Round(Width * 280f / 590f);
            Color dividerColor = UiTheme.IsLight
                ? Color.FromArgb(218, 226, 236)
                : Color.FromArgb(35, 45, 56);
            using (var divider = new Pen(dividerColor, Math.Max(1f, S(1))))
            {
                e.Graphics.DrawLine(divider, dividerX, S(1), dividerX, Height - S(1));
            }

            int gap = S(16);
            int chartTop = S(1);
            int chartHeight = Math.Max(S(18), Height - S(2));
            int leftWidth = Math.Max(S(30), dividerX - gap);
            DrawChart(e.Graphics,
                new Rectangle(0, chartTop, leftWidth, chartHeight),
                decodeHistory, decodeActive, shownDecode);
            int rightX = dividerX + gap;
            int rightWidth = Math.Max(S(30), Width - rightX);
            DrawChart(e.Graphics,
                new Rectangle(rightX, chartTop, rightWidth, chartHeight),
                prefillHistory, prefillActive, shownPrefill);
        }

        private void DrawChart(Graphics graphics, Rectangle bounds, List<float> samples,
            bool active, double shown)
        {
            if (bounds.Width < S(24) || bounds.Height < S(16))
            {
                return;
            }

            GraphicsState state = graphics.Save();
            graphics.SetClip(bounds);

            // Port of the official Web hero chart: a 60 s rolling series, a
            // quiet baseline at the bottom, and the axis maximum in a right
            // gutter so the latest point never collides with the tick label.
            int tickGutter = S(30);
            float left = bounds.Left + S(1);
            float right = Math.Max(left + S(20), bounds.Right - tickGutter);
            float baseline = bounds.Bottom - S(1);
            float top = bounds.Top + S(3);
            float plotWidth = Math.Max(1f, right - left);

            float maximum = 40f;
            for (int i = 0; i < samples.Count; i++)
            {
                float value = samples[i];
                if (!float.IsNaN(value) && value > maximum)
                {
                    maximum = value;
                }
            }
            // Scale to the samples that are actually drawn, not to the larger
            // headline value, so the curve uses the full chart height.
            maximum = TightMaximum(maximum);

            int offset = Capacity - samples.Count;
            var segments = new List<List<PointF>>();
            List<PointF> segment = null;
            for (int i = 0; i < samples.Count; i++)
            {
                float value = samples[i];
                if (float.IsNaN(value))
                {
                    segment = null;
                    continue;
                }
                float x = left + plotWidth * (offset + i) / (Capacity - 1f);
                float y = baseline - (baseline - top) *
                    Math.Min(value, maximum) / maximum;
                if (segment == null)
                {
                    segment = new List<PointF>();
                    segments.Add(segment);
                }
                segment.Add(new PointF(x, y));
            }

            Color lineColor = UiTheme.IsLight
                ? (active ? Color.FromArgb(204, 116, 12) : Color.FromArgb(100, 116, 139))
                : (active ? activeLine : idleLine);
            using (var fill = new LinearGradientBrush(
                new Rectangle((int)left, (int)top, Math.Max(1, (int)plotWidth),
                    Math.Max(1, (int)(baseline - top))),
                Color.FromArgb(active ? 38 : 18, lineColor),
                Color.FromArgb(0, lineColor), 90f))
            {
                for (int s = 0; s < segments.Count; s++)
                {
                    List<PointF> points = segments[s];
                    if (points.Count < 2)
                    {
                        continue;
                    }
                    using (var area = new GraphicsPath())
                    {
                        area.AddLines(points.ToArray());
                        area.AddLine(points[points.Count - 1].X, baseline,
                            points[0].X, baseline);
                        area.CloseFigure();
                        graphics.FillPath(fill, area);
                    }
                }
            }

            using (var basePen = new Pen(UiTheme.IsLight
                ? Color.FromArgb(115, 130, 148, 168)
                : Color.FromArgb(70, 205, 214, 224),
                Math.Max(1f, S(0.8f))))
            {
                graphics.DrawLine(basePen, left, baseline, right, baseline);
            }

            using (var line = new Pen(lineColor, Math.Max(1.2f, S(1.35f))))
            {
                line.StartCap = LineCap.Round;
                line.EndCap = LineCap.Round;
                line.LineJoin = LineJoin.Round;
                for (int s = 0; s < segments.Count; s++)
                {
                    List<PointF> points = segments[s];
                    if (points.Count == 1)
                    {
                        graphics.DrawLine(line, points[0].X, points[0].Y,
                            Math.Min(right, points[0].X + S(2)), points[0].Y);
                    }
                    else
                    {
                        graphics.DrawLines(line, points.ToArray());
                    }
                }
            }

            int tickX = (int)right + S(3);
            Font tickFont = UiScale.FontFor(this, axisFont);
            TextRenderer.DrawText(graphics, FormatAxis(maximum), tickFont,
                new Rectangle(tickX, bounds.Top, Math.Max(S(12), bounds.Right - tickX), S(13)),
                UiTheme.Ink(Color.FromArgb(112, 124, 138)),
                TextFormatFlags.Right | TextFormatFlags.Top | TextFormatFlags.NoPrefix);

            graphics.Restore(state);
        }

        private static float TightMaximum(float value)
        {
            // Keep the axis close to the real peak so the curve uses the full
            // chart height instead of hugging the baseline under a much larger
            // "nice" ceiling.
            float target = Math.Max(40f, value * 1.05f);
            float step;
            if (target < 100f)
            {
                step = 5f;
            }
            else if (target < 1000f)
            {
                step = 10f;
            }
            else if (target < 10000f)
            {
                step = 100f;
            }
            else
            {
                step = 1000f;
            }
            return (float)(Math.Ceiling(target / step) * step);
        }

        private static string FormatAxis(float value)
        {
            if (value >= 1000000f)
            {
                return (value / 1000000f).ToString("0.#") + "M";
            }
            if (value >= 1000f)
            {
                return (value / 1000f).ToString("0.#") + "k";
            }
            return Math.Round(value).ToString("0");
        }
        private static void AddSample(List<float> samples, float value)
        {
            samples.Add(value);
            if (samples.Count > Capacity)
            {
                samples.RemoveRange(0, samples.Count - Capacity);
            }
        }

        private static void ReplaceLast(List<float> samples, float value)
        {
            if (samples.Count == 0)
            {
                samples.Add(value);
                return;
            }
            samples[samples.Count - 1] = value;
        }

        private static double Sanitize(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0)
            {
                return 0;
            }
            return Math.Min(value, 1000000);
        }

        private int S(float value)
        {
            return (int)Math.Round(value * UiScale.For(this));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                axisFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class MiniToggle : Control
    {
        private bool isChecked;
        private float toggleT;
        private float hoverT;
        private float pressT;
        private bool alignContentRight;

        public event EventHandler CheckedChanged;

        internal bool AlignContentRight
        {
            get { return alignContentRight; }
            set
            {
                if (alignContentRight == value) return;
                alignContentRight = value;
                Invalidate();
            }
        }

        public bool Checked
        {
            get { return isChecked; }
            set { SetChecked(value, true); }
        }

        private void SetChecked(bool value, bool animate)
        {
            if (isChecked == value)
            {
                return;
            }
            isChecked = value;
            if (animate)
            {
                UiMotion.Spring(this, "toggle", toggleT, value ? 1f : 0f, 0.20f, 1.0f,
                    delegate(float progress)
                    {
                        toggleT = progress;
                        Invalidate();
                    });
            }
            else
            {
                UiMotion.Stop(this, "toggle");
                toggleT = value ? 1f : 0f;
                Invalidate();
            }
            if (CheckedChanged != null)
            {
                CheckedChanged(this, EventArgs.Empty);
            }
        }

        private void AnimatePress(bool down)
        {
            UiMotion.Animate(this, "toggle-press", pressT, down ? 1f : 0f,
                down ? UiMotion.PressDownMs : UiMotion.PressUpMs,
                delegate(float value)
                {
                    pressT = UiMotion.Clamp01(value);
                    Invalidate();
                });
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
            AccessibleRole = AccessibleRole.CheckButton;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                if (CanFocus) Focus();
                AnimatePress(true);
                SetChecked(!isChecked, true);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                AnimatePress(false);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                SetChecked(!isChecked, false);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            UiMotion.Animate(this, "toggle-hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            UiMotion.Animate(this, "toggle-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            AnimatePress(false);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            int trackW = S(23);
            int trackH = S(13);
            int gap = S(9);
            float clampedT = UiMotion.Clamp01(toggleT);
            float clampedPress = UiMotion.Clamp01(pressT);
            using (var font = UiScale.CreateFont("Microsoft YaHei UI", 7.5F, FontStyle.Regular, UiScale.For(this)))
            {
                int textWidth = TextRenderer.MeasureText(e.Graphics, Text, font,
                    new Size(10000, Height), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                int contentWidth = S(1) + trackW + gap + textWidth;
                int trackLeft = alignContentRight
                    ? Math.Max(S(1), Width - S(1) - contentWidth)
                    : S(1);
                int y = (Height - trackH) / 2;
                RectangleF track = new RectangleF(trackLeft, y, trackW, trackH);
                Color offTrack = UiTheme.IsLight ? Color.FromArgb(202, 212, 224) : Color.FromArgb(24, 32, 41);
                Color accentTrack = Color.FromArgb(240, 166, 58);
                Color trackTop = UiMotion.Blend(offTrack, accentTrack, clampedT);
                Color trackBottom = UiMotion.Blend(
                    UiTheme.IsLight ? Color.FromArgb(192, 203, 216) : Color.FromArgb(17, 23, 31),
                    Color.FromArgb(222, 147, 39), clampedT);
                Color idleBorder = UiMotion.Blend(
                    UiTheme.IsLight ? Color.FromArgb(156, 170, 188) : Color.FromArgb(52, 65, 80),
                    UiTheme.IsLight ? Color.FromArgb(128, 144, 164) : Color.FromArgb(76, 92, 110), hoverT);
                Color borderColor = UiMotion.Blend(idleBorder,
                    Color.FromArgb(246, 181, 84), clampedT);
                using (GraphicsPath path = CardPanel.RoundRectF(track, trackH / 2f))
                using (Brush fill = new LinearGradientBrush(track, trackTop, trackBottom, 90f))
                using (var border = new Pen(borderColor, Math.Max(1f, S(1))))
                {
                    e.Graphics.FillPath(fill, path);
                    e.Graphics.DrawPath(border, path);
                }
                if (Focused && ShowFocusCues)
                {
                    float focusInset = Math.Max(1f, 1.2f * UiScale.For(this));
                    RectangleF ringRect = new RectangleF(focusInset, focusInset,
                        Math.Max(1f, Width - focusInset * 2f), Math.Max(1f, Height - focusInset * 2f));
                    using (GraphicsPath ringPath = CardPanel.RoundRectF(ringRect,
                               Math.Max(2f, S(6))))
                    using (var ring = new Pen(UiTheme.FocusRing, Math.Max(1.2f, 1.25f * UiScale.For(this))))
                    {
                        e.Graphics.DrawPath(ring, ringPath);
                    }
                }

                float inset = Math.Max(1.5f, 2f * UiScale.For(this));
                float thumbH = Math.Max(4f, trackH - inset * 2f);
                float stretch = thumbH * 0.24f * clampedPress;
                float thumbW = thumbH + stretch;
                float thumbLeft = track.Left + inset;
                float thumbRight = track.Right - thumbW - inset;
                float thumbX = thumbLeft + (thumbRight - thumbLeft) * toggleT;
                thumbX = Math.Max(track.Left + inset * 0.6f, Math.Min(track.Right - thumbW - inset * 0.6f, thumbX));
                Color idleKnob = UiMotion.Blend(
                    UiTheme.IsLight ? Color.FromArgb(255, 255, 255) : Color.FromArgb(151, 165, 180),
                    UiTheme.IsLight ? Color.FromArgb(255, 255, 255) : Color.FromArgb(191, 203, 216), hoverT);
                Color knobColor = UiMotion.Blend(idleKnob, Color.FromArgb(27, 20, 9), clampedT);
                RectangleF knobRect = new RectangleF(thumbX, y + inset, thumbW, thumbH);
                using (GraphicsPath knobPath = CardPanel.RoundRectF(knobRect, thumbH / 2f))
                using (var knob = new SolidBrush(knobColor))
                {
                    e.Graphics.FillPath(knob, knobPath);
                }

                Color idleText = UiMotion.Blend(
                    UiTheme.IsLight ? Color.FromArgb(72, 86, 104) : Color.FromArgb(126, 139, 154),
                    UiTheme.IsLight ? Color.FromArgb(38, 50, 66) : Color.FromArgb(151, 164, 179), hoverT);
                Color textColor = UiMotion.Blend(idleText,
                    UiTheme.IsLight ? Color.FromArgb(166, 90, 8) : Color.FromArgb(216, 190, 151), clampedT);
                int textLeft = (int)Math.Round(track.Right + gap);
                TextRenderer.DrawText(e.Graphics, Text, font,
                    new Rectangle(textLeft, 0, Math.Max(1, Width - textLeft), Height),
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
        private bool ratioInitialized;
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
                    // The first real sample fills the bar in one frame. The
                    // initial "—" state must not make every card animate from
                    // zero on every launch.
                    if (!ratioInitialized && next > 0.0001)
                    {
                        ratioInitialized = true;
                        shownRatio = (float)next;
                        Invalidate();
                        return;
                    }
                    if (!ratioInitialized)
                    {
                        shownRatio = 0f;
                        Invalidate();
                        return;
                    }
                    UiMotion.Spring(this, "metric-ratio", shownRatio, (float)next, 0.22f, 1.0f,
                        delegate(float progress)
                        {
                            shownRatio = UiMotion.Clamp01(progress);
                            Invalidate();
                        }, 0.0004f);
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
            captionFont = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular, GraphicsUnit.Point);
            valueFont = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold, GraphicsUnit.Point);
            Text = label;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            int pad = S(11);
            TextRenderer.DrawText(e.Graphics, Text, UiScale.FontFor(this, captionFont),
                new Rectangle(pad, S(5), Width - pad * 2, S(16)),
                UiTheme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            Font face = UiScale.FontFor(this, valueFont);
            Rectangle valueRect = new Rectangle(pad, S(21), Width - pad * 2, S(22));
            const TextFormatFlags valueFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                                               TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            Color valueInk = UiTheme.Ink(Color.FromArgb(235, 240, 246));
            Size needed = TextRenderer.MeasureText(value, face, new Size(10000, Math.Max(1, valueRect.Height)),
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (needed.Width > valueRect.Width)
            {
                // A longer figure (used / total · percent) shrinks a little instead of losing its tail.
                float fit = Math.Max(0.75f, valueRect.Width / (float)needed.Width);
                using (var compact = new Font(face.FontFamily, face.Size * fit, face.Style, face.Unit))
                {
                    TextRenderer.DrawText(e.Graphics, value, compact, valueRect, valueInk, valueFlags);
                }
            }
            else
            {
                TextRenderer.DrawText(e.Graphics, value, face, valueRect, valueInk, valueFlags);
            }

            if (ShowSparkline)
            {
                DrawSparkline(e.Graphics, pad);
            }
            else if (ShowRatio)
            {
                int barX = pad;
                int barY = Height - S(8);
                int barW = Width - pad * 2;
                int barH = Math.Max(2, S(3));
                Rectangle trackRect = new Rectangle(barX, barY, barW, barH);
                using (var track = new SolidBrush(UiTheme.IsLight
                    ? Color.FromArgb(222, 229, 238)
                    : Color.FromArgb(31, 40, 50)))
                {
                    if (barH >= 4 && barW >= barH)
                    {
                        using (GraphicsPath tp = CardPanel.RoundRect(trackRect, barH / 2))
                            e.Graphics.FillPath(track, tp);
                    }
                    else
                    {
                        e.Graphics.FillRectangle(track, trackRect);
                    }
                }
                if (shownRatio > 0.003f)
                {
                    float fillW = Math.Max(1f, barW * shownRatio);
                    RectangleF fillRect = new RectangleF(barX, barY, fillW, barH);
                    using (var fill = new LinearGradientBrush(fillRect,
                        Color.FromArgb(232, 160, 52), Color.FromArgb(248, 192, 98), LinearGradientMode.Horizontal))
                    {
                        if (barH >= 4 && fillW >= barH)
                        {
                            using (GraphicsPath fp = CardPanel.RoundRectF(fillRect, barH / 2f))
                                e.Graphics.FillPath(fill, fp);
                        }
                        else
                        {
                            e.Graphics.FillRectangle(fill, fillRect);
                        }
                    }
                }
            }
        }

        private void DrawSparkline(Graphics g, int pad)
        {
            int left = pad;
            int right = Math.Max(left + 1, Width - pad);
            int bottom = Height - S(6);
            int top = Math.Min(bottom - S(12), S(44));
            if (right <= left || bottom <= top)
            {
                return;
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
                Color sparkPen = UiTheme.IsLight
                    ? Color.FromArgb(230, 214, 130, 22)
                    : Color.FromArgb(226, 246, 183, 89);
                using (var pen = new Pen(sparkPen,
                           Math.Max(1f, UiScale.For(this) * 0.85f)))
                {
                    g.DrawPath(pen, line);
                }
                float dotRadius = Math.Max(1.5f, UiScale.For(this) * 1.2f);
                using (var dot = new SolidBrush(UiTheme.IsLight
                    ? Color.FromArgb(214, 130, 22)
                    : Color.FromArgb(246, 183, 89)))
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
        internal bool Yarn;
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
                     ControlStyles.Selectable |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
            captionFont = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular, GraphicsUnit.Point);
            valueFont = new Font("Microsoft YaHei UI", 11.2F, FontStyle.Bold, GraphicsUnit.Point);
            Cursor = Cursors.Hand;
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        private void AnimatePress(bool down)
        {
            UiMotion.Animate(this, "context-press", pressT, down ? 1f : 0f,
                down ? UiMotion.PressDownMs : UiMotion.PressUpMs,
                delegate(float value)
                {
                    pressT = UiMotion.Clamp01(value);
                    Invalidate();
                });
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            UiMotion.Animate(this, "context-hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pressed = false;
            UiMotion.Animate(this, "context-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            AnimatePress(false);
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                pressed = true;
                AnimatePress(true);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                pressed = false;
                AnimatePress(false);
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture && (pressed || pressT > 0.01f))
            {
                pressed = false;
                AnimatePress(false);
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                OnClick(EventArgs.Empty);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            if (!Enabled)
            {
                UiMotion.Stop(this, "context-hover");
                UiMotion.Stop(this, "context-press");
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
                borderColor = UiTheme.IsLight ? Color.FromArgb(200, 210, 222) : Color.FromArgb(48, 57, 68);
            }
            else
            {
                Color idleB = UiTheme.IsLight ? Color.FromArgb(224, 179, 112) : Color.FromArgb(82, 63, 38);
                Color hoverB = UiTheme.IsLight ? Color.FromArgb(214, 146, 52) : Color.FromArgb(126, 91, 45);
                borderColor = UiMotion.Blend(idleB, hoverB, hoverT);
                if (pressT > 0f)
                {
                    borderColor = UiMotion.Blend(borderColor,
                        UiTheme.IsLight ? Color.FromArgb(196, 128, 36) : Color.FromArgb(121, 86, 42), pressT);
                }
            }
            Color fillTop = UiMotion.Blend(
                UiTheme.IsLight ? UiTheme.CardTopBack : Color.FromArgb(27, 35, 46),
                UiTheme.IsLight ? Color.FromArgb(236, 241, 246) : Color.FromArgb(34, 42, 54), hoverT);
            Color fillBottom = UiMotion.Blend(
                UiTheme.IsLight ? UiTheme.CardBottomBack : Color.FromArgb(19, 25, 34),
                UiTheme.IsLight ? Color.FromArgb(219, 227, 235) : Color.FromArgb(25, 32, 42), hoverT);
            if (pressT > 0f)
            {
                fillTop = UiMotion.Blend(fillTop,
                    UiTheme.IsLight ? Color.FromArgb(244, 236, 220) : Color.FromArgb(22, 28, 37), pressT);
                fillBottom = UiMotion.Blend(fillBottom,
                    UiTheme.IsLight ? Color.FromArgb(238, 228, 208) : Color.FromArgb(16, 22, 30), pressT);
            }
            using (GraphicsPath path = CardPanel.RoundRect(rect, radius))
            using (Brush brush = new LinearGradientBrush(rect, fillTop, fillBottom, 90f))
            using (var border = new Pen(borderColor, Math.Max(1f, S(1))))
            {
                e.Graphics.FillPath(brush, path);
                if (!UiTheme.IsLight && Height > radius * 2 + 4)
                {
                    GraphicsState clipState = e.Graphics.Save();
                    try
                    {
                        e.Graphics.SetClip(path);
                        using (var highlight = new Pen(Color.FromArgb(14, 255, 255, 255), 1f))
                        {
                            e.Graphics.DrawLine(highlight, radius + 7, 1.5f,
                                Width - radius - 8, 1.5f);
                        }
                    }
                    finally
                    {
                        e.Graphics.Restore(clipState);
                    }
                }
                e.Graphics.DrawPath(border, path);
                if (Focused && ShowFocusCues)
                {
                    float ringScale = UiScale.For(this);
                    float inset = Math.Max(1.2f, 1.4f * ringScale);
                    RectangleF ringRect = new RectangleF(inset, inset,
                        Math.Max(1f, Width - 1f - inset * 2f),
                        Math.Max(1f, Height - 1f - inset * 2f));
                    using (GraphicsPath ringPath = CardPanel.RoundRectF(ringRect,
                               Math.Max(1f, radius - inset)))
                    using (var ring = new Pen(UiTheme.FocusRing, Math.Max(1.4f, 1.4f * ringScale)))
                    {
                        e.Graphics.DrawPath(ring, ringPath);
                    }
                }
            }

            using (var edge = new SolidBrush(Color.FromArgb(
                       Enabled ? (int)Math.Round(190 + 34 * hoverT) : 60,
                       240, 166, 58)))
            {
                e.Graphics.FillRectangle(edge, 0, S(12), Math.Max(1, S(2)), Height - S(24));
            }

            int pad = S(15);
            TextRenderer.DrawText(e.Graphics, Yarn ? UiLanguage.T("上下文 · YaRN", "CTX · YaRN")
                : UiLanguage.T("上下文", "CONTEXT"), UiScale.FontFor(this, captionFont),
                new Rectangle(pad, S(5), Width - pad * 2, S(16)),
                UiTheme.Ink(Color.FromArgb(139, 151, 164)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, Text, UiScale.FontFor(this, valueFont),
                new Rectangle(pad, S(21), Width - S(48), S(20)),
                Enabled ? (UiTheme.IsLight ? Color.FromArgb(192, 102, 8) : Color.FromArgb(242, 176, 78))
                        : (UiTheme.IsLight ? Color.FromArgb(148, 160, 174) : Color.FromArgb(105, 113, 124)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            float scale = UiScale.For(this);
            float cx = Width - 22f * scale;
            float cy = Height / 2f + 3f * scale + 1.2f * scale * pressT;
            Color arrowColor = !Enabled
                ? (UiTheme.IsLight ? Color.FromArgb(148, 160, 174) : Color.FromArgb(88, 98, 111))
                : UiMotion.Blend(
                    UiTheme.IsLight ? Color.FromArgb(182, 118, 36) : Color.FromArgb(174, 137, 84),
                    UiTheme.IsLight ? Color.FromArgb(214, 130, 22) : Color.FromArgb(246, 184, 92), hoverT);
            using (var arrow = new Pen(arrowColor, Math.Max(1f, 1.4f * scale)))
            {
                arrow.StartCap = LineCap.Round;
                arrow.EndCap = LineCap.Round;
                e.Graphics.DrawLine(arrow, cx - 4f * scale, cy - 3f * scale, cx, cy + 1f * scale);
                e.Graphics.DrawLine(arrow, cx, cy + 1f * scale, cx + 4f * scale, cy - 3f * scale);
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

        /// <summary>The upstream release page doubles as the changelog.</summary>
        public string NotesUrl
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Url))
                {
                    return Url;
                }
                if (string.IsNullOrWhiteSpace(Tag))
                {
                    return BasaltUpdateChecker.RepositoryUrl + "/releases";
                }
                return BasaltUpdateChecker.RepositoryUrl + "/releases/tag/" +
                    Uri.EscapeDataString(Tag);
            }
        }
    }

    internal sealed class BasaltReleaseAsset
    {
        public string FileName;
        public string Url;
        public string Sha256;
        public long Size;
        public WindowsArchitectureKind Architecture = WindowsArchitectureKind.Unknown;
        public string CudaVersion = "";
        public bool ManifestVerified;
    }

    internal static class BasaltUpdateChecker
    {
        public const string RepositoryUrl = "https://github.com/jesdga95/basalt";
        private const string RepositoryApi = "https://api.github.com/repos/jesdga95/basalt";
        private const string LatestReleaseApi = RepositoryApi + "/releases/latest";
        private static bool tlsReady;
        // Test seam only: production always uses FetchWindowsAsset's real
        // release.json + MiniSign verification path.
        internal static Func<string, WindowsArchitectureKind, CancellationToken, BasaltReleaseAsset>
            WindowsAssetFetcherOverrideForTests { get; set; }

        internal static bool IsReleaseTagUrl(string url)
        {
            return !string.IsNullOrWhiteSpace(url) &&
                url.StartsWith(RepositoryUrl + "/releases/tag/", StringComparison.OrdinalIgnoreCase);
        }

        public static string ReadLocalVersion(string root)
        {
            string exe = RuntimeLayout.Engine(root);
            return File.Exists(exe) ? ReadVersionFromExe(exe, root, RuntimeEnvironment.Python(root)) : null;
        }

        public static EngineChannelSnapshot DetectChannel(string root, bool allowProbe)
        {
            return EngineChannelDetector.Detect(root, allowProbe);
        }

        public static string ReadRawVersionFromExe(string exe, string workingDirectory, string python)
        {
            if (!File.Exists(exe)) return null;
            EngineProbeResult probe = EngineChannelDetector.ProbeVersion(exe, workingDirectory, python);
            if (!probe.Started || probe.TimedOut || !probe.ExitOk) return null;
            string raw = EngineChannelDetector.ExtractRawVersion(probe.Combined);
            return raw.Length == 0 ? null : raw;
        }

        public static string ReadVersionFromExe(string exe, string workingDirectory, string python, bool verifyPackage = false)
        {
            try
            {
                if (!File.Exists(exe))
                {
                    return null;
                }
                EngineProbeResult probe = EngineChannelDetector.ProbeVersion(exe, workingDirectory, python);
                if (!probe.Started)
                {
                    if (verifyPackage) throw new InvalidOperationException("无法启动引擎进行版本检查");
                    return null;
                }
                if (probe.TimedOut)
                {
                    if (verifyPackage) throw new InvalidOperationException("引擎版本检查超时");
                    return null;
                }
                if (!probe.ExitOk)
                {
                    if (verifyPackage)
                    {
                        string loader = string.IsNullOrWhiteSpace(probe.LoaderError)
                            ? EngineCapabilities.LoaderError(probe.ExitCode) : probe.LoaderError;
                        if (loader != null) throw new EngineLoadException(loader);
                        throw new InvalidOperationException("引擎启动失败，退出码 " + probe.ExitCode);
                    }
                    return null;
                }
                Match match = Regex.Match(probe.Combined, @"v?\d+\.\d+(?:\.\d+)?");
                return match.Success ? NormalizeTag(match.Value) : null;
            }
            catch
            {
                if (verifyPackage) throw;
                return null;
            }
        }

        public static BasaltReleaseInfo FetchLatestRelease(CancellationToken cancel = default(CancellationToken))
        {
            ConfigureTls();
            return DownloadRetry.Run(delegate { return FetchLatestReleaseOnce(cancel); }, cancel);
        }

        private static BasaltReleaseInfo FetchLatestReleaseOnce(CancellationToken cancel)
        {
            // GitHub's Atom feed includes unsigned test builds. Both latest
            // endpoints below refer to the repository's designated release.
            try { return FetchFromApi(cancel); }
            catch (Exception)
            {
                cancel.ThrowIfCancellationRequested();
                return FetchFromRedirect(cancel);
            }
        }

        internal static string OfficialReleaseTag(string tag)
        {
            string normalized = NormalizeTag(tag);
            if (!Regex.IsMatch(normalized ?? "", @"\Av\d+\.\d+\.\d+\z"))
                throw new InvalidDataException("未找到 Basalt 正式版，已跳过测试版本。");
            return normalized;
        }

        public static string NormalizeVersionText(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return "";
            string value = version.Trim();
            if (value.StartsWith("v", StringComparison.OrdinalIgnoreCase)) return "v" + value.Substring(1);
            return "v" + value;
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
            return FetchWindowsAsset(tag, WindowsArchitecture.CurrentOs, CancellationToken.None);
        }

        public static BasaltReleaseAsset FetchWindowsAsset(string tag,
            WindowsArchitectureKind architecture, CancellationToken cancel = default(CancellationToken))
        {
            ConfigureTls();
            if (architecture != WindowsArchitectureKind.X64 &&
                architecture != WindowsArchitectureKind.Arm64)
            {
                throw new InvalidOperationException("无法识别 Windows 原生架构，无法更新 Basalt 引擎；已保留当前版本");
            }
            if (WindowsAssetFetcherOverrideForTests != null)
            {
                return WindowsAssetFetcherOverrideForTests(tag, architecture, cancel);
            }
            string normalizedTag = NormalizeTag(tag);
            if (string.IsNullOrWhiteSpace(normalizedTag))
            {
                throw new InvalidOperationException("Basalt 引擎版本标签无效");
            }
            string baseUrl = RepositoryUrl + "/releases/download/" +
                Uri.EscapeDataString(normalizedTag) + "/";
            byte[] manifestBytes;
            string signatureText;
            try
            {
                manifestBytes = FetchBytes(baseUrl + "release.json", cancel);
                signatureText = Encoding.UTF8.GetString(
                    FetchBytes(baseUrl + "release.json.minisig", cancel));
            }
            catch (WebException ex)
            {
                cancel.ThrowIfCancellationRequested();
                var response = ex.Response as HttpWebResponse;
                if (response != null && response.StatusCode == HttpStatusCode.NotFound)
                {
                    throw new BasaltReleaseManifestMissingException(
                        "该版本 Release 未提供签名清单 release.json / release.json.minisig（HTTP 404）；已保留当前版本", ex);
                }
                throw new BasaltReleaseManifestUnavailableException(
                    "无法读取 Basalt 引擎发布清单（网络或服务不可用）；已保留当前版本", ex);
            }
            BasaltReleaseManifest manifest;
            string manifestError;
            if (!BasaltReleaseManifestVerifier.TryVerifyAndParse(
                manifestBytes, signatureText, out manifest, out manifestError))
            {
                throw new BasaltReleaseManifestSignatureException(manifestError);
            }
            BasaltReleaseManifestAsset selected;
            string selectError;
            if (!BasaltReleaseManifestVerifier.TrySelectAsset(
                manifest, normalizedTag, architecture, out selected, out selectError))
            {
                throw new InvalidOperationException(selectError);
            }
            return new BasaltReleaseAsset
            {
                FileName = selected.Name,
                Url = BasaltReleaseManifestVerifier.AssetUrl(normalizedTag, selected.Name),
                Sha256 = selected.Sha256.ToLowerInvariant(),
                Size = selected.Size,
                Architecture = architecture,
                CudaVersion = selected.CudaVersion,
                ManifestVerified = true
            };
        }

        private static byte[] FetchBytes(string url,
            CancellationToken cancel = default(CancellationToken))
        {
            ConfigureTls();
            return DownloadRetry.Run(delegate { return FetchBytesOnce(url, cancel); }, cancel);
        }

        private static byte[] FetchBytesOnce(string url, CancellationToken cancel)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Basalt-Control-Panel/3.0";
            request.Accept = "application/octet-stream,*/*";
            request.AllowAutoRedirect = true;
            request.Timeout = 20000;
            request.ReadWriteTimeout = 30000;
            cancel.ThrowIfCancellationRequested();
            using (cancel.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var memory = new MemoryStream())
            {
                byte[] buffer = new byte[16384];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    memory.Write(buffer, 0, read);
                    if (memory.Length > 4 * 1024 * 1024)
                    {
                        throw new InvalidDataException("发布清单文件过大");
                    }
                }
                return memory.ToArray();
            }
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
            return DownloadRetry.Run(FetchRepositoryPushedAtFromApiOnce, CancellationToken.None);
        }

        private static DateTime? FetchRepositoryPushedAtFromApiOnce()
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

        private static string FetchText(string url, CancellationToken cancel = default(CancellationToken))
        {
            return DownloadRetry.Run(delegate { return FetchTextOnce(url, cancel); }, cancel);
        }

        private static string FetchTextOnce(string url, CancellationToken cancel)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Basalt-Control-Panel/3.0";
            request.Accept = "application/atom+xml,text/html,*/*";
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            request.Timeout = 20000;
            request.ReadWriteTimeout = 30000;

            cancel.ThrowIfCancellationRequested();
            using (cancel.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        private static BasaltReleaseInfo FetchFromApi(CancellationToken cancel)
        {
            var request = (HttpWebRequest)WebRequest.Create(LatestReleaseApi);
            request.UserAgent = "Basalt-Control-Panel/3.0";
            request.Accept = "application/vnd.github+json";
            request.Timeout = 20000;
            request.ReadWriteTimeout = 30000;

            cancel.ThrowIfCancellationRequested();
            using (cancel.Register(request.Abort))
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
                tag = OfficialReleaseTag(tag);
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

        private static BasaltReleaseInfo FetchFromRedirect(CancellationToken cancel)
        {
            var request = (HttpWebRequest)WebRequest.Create(RepositoryUrl + "/releases/latest");
            request.UserAgent = "Basalt-Control-Panel/3.0";
            request.AllowAutoRedirect = true;
            request.Timeout = 20000;
            request.ReadWriteTimeout = 30000;

            cancel.ThrowIfCancellationRequested();
            using (cancel.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                string finalUrl = response.ResponseUri == null ? "" : response.ResponseUri.AbsoluteUri;
                Match match = Regex.Match(finalUrl, @"/releases/tag/([^/?#]+)");
                if (!match.Success)
                {
                    throw new InvalidOperationException("GitHub 未返回发布标签");
                }
                string tag = OfficialReleaseTag(Uri.UnescapeDataString(match.Groups[1].Value));
                return new BasaltReleaseInfo
                {
                    Tag = tag,
                    Url = RepositoryUrl + "/releases/tag/" + Uri.EscapeDataString(tag),
                    Name = tag
                };
            }
        }

        internal static void ConfigureTls()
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
        public string RuntimeSelection;
        private string runtimeRoot;
        private string ownedRuntime;
        private bool createdRuntimeHome;

        // Only register a newly allocated, unique directory. Never infer ownership
        // from the active selector, the downloaded package or an existing venv.
        internal void TrackRuntime(string root, string directory)
        {
            runtimeRoot = Path.GetFullPath(root);
            string full = Path.GetFullPath(directory);
            if (!string.Equals(Path.GetDirectoryName(full), RuntimeEnvironment.RuntimeRoot(runtimeRoot),
                    StringComparison.OrdinalIgnoreCase) ||
                !Regex.IsMatch(Path.GetFileName(full), @"^v1-[0-9a-f]{16}-[0-9a-f]{32}$") ||
                Directory.Exists(full))
                throw new IOException("更新环境必须使用新的独立目录。");
            ownedRuntime = full;
        }

        // A fresh online provisioning target starts empty. Remember when this
        // prepare created .basalt-runtime so a failed or cancelled attempt can
        // return the folder to its original empty state and be retried.
        internal void TrackRuntimeHome(string root)
        {
            runtimeRoot = Path.GetFullPath(root);
            createdRuntimeHome = true;
        }

        internal void CommitRuntime()
        {
            ownedRuntime = null;
            createdRuntimeHome = false;
        }

        internal void ReleaseRuntime()
        {
            try
            {
                if (ownedRuntime != null)
                {
                    string selector = Path.Combine(runtimeRoot, RuntimeEnvironment.Selector);
                    if (File.Exists(selector) && string.Equals(File.ReadAllText(selector).Trim(),
                        Path.GetFileName(ownedRuntime), StringComparison.OrdinalIgnoreCase))
                    {
                        createdRuntimeHome = false;
                        return;
                    }
                    RemoveTemporaryDirectory(ownedRuntime);
                    ownedRuntime = null;
                }
                if (createdRuntimeHome && !string.IsNullOrWhiteSpace(runtimeRoot))
                {
                    string home = RuntimeEnvironment.RuntimeRoot(runtimeRoot);
                    if (Directory.Exists(home) &&
                        !File.Exists(Path.Combine(runtimeRoot, RuntimeEnvironment.Selector)))
                    {
                        RemoveTemporaryDirectory(home);
                        createdRuntimeHome = false;
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Warn(DiagnosticsArea.Environment, "清理更新环境", "保留未使用的目录",
                    ownedRuntime ?? runtimeRoot, ex.Message);
            }
        }
        public string StagingDirectory;
        public string PackageDirectory;
        public string ZipPath;
        public string Sha256;
        public long ExpectedSize;
        public WindowsArchitectureKind Architecture = WindowsArchitectureKind.Unknown;
        public string CudaVersion = "";
        public EngineOperationToken EngineToken;
        public string SourceRecordContent;
        public string VerifiedVersion = "";
        public string VerifiedExeSha256 = "";
        public bool VerifiedOfficialInstall;

        private static void RemoveTemporaryDirectory(string path)
        {
            // Windows can briefly retain a file handle after the version check exits.
            for (int attempt = 0; Directory.Exists(path); attempt++)
            {
                try { Directory.Delete(path, true); return; }
                catch (IOException) { if (attempt >= 5) throw; }
                catch (UnauthorizedAccessException) { if (attempt >= 5) throw; }
                Thread.Sleep(100 << attempt);
            }
        }

        public void Cleanup()
        {
            ReleaseRuntime();
            if (string.IsNullOrWhiteSpace(StagingDirectory)) return;
            try { RemoveTemporaryDirectory(StagingDirectory); }
            catch (Exception ex)
            {
                DiagnosticsLog.Warn(DiagnosticsArea.Environment, "清理更新环境", "未能删除临时更新包",
                    StagingDirectory, ex.Message);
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
            "README.md", "requirements.txt", "pyproject.toml", "uv.lock", "LICENSE", "THIRD_PARTY_LICENSES"
        };

        public static BasaltPreparedUpdate Prepare(
            string tag,
            Action<int, long, long> progress, string target,
            Action<SetupProgressUpdate> dependencyProgress)
        {
            return Prepare(tag, progress, target, dependencyProgress, CancellationToken.None);
        }

        public static BasaltPreparedUpdate Prepare(
            string tag,
            Action<int, long, long> progress, string target,
            Action<SetupProgressUpdate> dependencyProgress,
            CancellationToken cancel)
        {
            return PrepareCore(tag, progress, target, dependencyProgress, cancel, null);
        }

        public static BasaltPreparedUpdate PrepareForChannel(
            string tag,
            Action<int, long, long> progress, string target,
            Action<SetupProgressUpdate> dependencyProgress,
            CancellationToken cancel, EngineWriteKind operation)
        {
            string root = EngineChannelDetector.NormalizeRoot(target);
            EngineChannelDetector.AssertWriteAllowed(root, operation);
            EngineChannelSnapshot snapshot = EngineChannelDetector.Detect(root,
                new EngineDetectionOptions { AllowProbe = operation != EngineWriteKind.OnlineProvision });
            EngineOperationToken token = EngineOperationTokens.Create(root, operation, snapshot,
                WindowsArchitecture.CurrentOs);
            return PrepareCore(tag, progress, target, dependencyProgress, cancel, token);
        }

        internal static BasaltPreparedUpdate PrepareCommunity(CommunityEngineRelease release,
            Action<int, long, long> progress, string target,
            Action<SetupProgressUpdate> dependencies, CancellationToken cancel)
        {
            var current = EngineChannelDetector.Detect(target, false);
            if (!current.IsConfirmed || !current.IsCommunity || release.Channel != current.Kind ||
                release.RepositoryUrl != CommunityUpdates.Repository(current.Kind) ||
                !string.IsNullOrEmpty(release.CustomDownloadUrl) ||
                CommunityUpdates.VersionOf(current.Kind, release.Tag) <=
                    CommunityUpdates.VersionOf(current.Kind, CommunityUpdates.InstalledTag(current)))
                throw new EngineChannelRejectedException("当前引擎与社区更新不匹配。");
            var token = EngineOperationTokens.Create(target, EngineWriteKind.CommunityUpdate,
                current, WindowsArchitecture.CurrentOs);
            return PrepareCore(release.Tag, progress, target, dependencies, cancel, token, release);
        }

        private static BasaltPreparedUpdate PrepareCore(
            string tag,
            Action<int, long, long> progress, string target,
            Action<SetupProgressUpdate> dependencyProgress,
            CancellationToken cancel, EngineOperationToken token, CommunityEngineRelease community = null)
        {
            cancel.ThrowIfCancellationRequested();
            WindowsArchitectureKind architecture = WindowsArchitecture.CurrentOs;
            if (architecture != WindowsArchitectureKind.X64 &&
                architecture != WindowsArchitectureKind.Arm64)
            {
                throw new InvalidOperationException(
                    "无法识别 Windows 原生架构或当前架构不受支持，已保留当前版本");
            }
            if (token != null)
            {
                EngineOperationTokens.VerifyForWrite(token, target, token.Kind, architecture);
            }
            BasaltReleaseAsset asset = community == null ? BasaltUpdateChecker.FetchWindowsAsset(
                tag, architecture, cancel) : new BasaltReleaseAsset {
                    FileName = community.AssetName, Size = community.Size, Url = community.DownloadUrl,
                    Sha256 = community.Sha256, Architecture = WindowsArchitectureKind.X64
                };
            string staging = StagingDirectory(target);
            var prepared = new BasaltPreparedUpdate();
            Directory.CreateDirectory(staging);

            try
            {
                string zipPath = Path.Combine(staging, asset.FileName);
                EnsureDownloadSpace(asset.Url, target, staging);
                DownloadFile(asset.Url, zipPath, progress, cancel);

                cancel.ThrowIfCancellationRequested();
                if (asset.Size > 0 && new FileInfo(zipPath).Length != asset.Size)
                {
                    throw new InvalidOperationException(
                        "更新包大小与签名清单不一致，已取消升级");
                }
                string actualHash = ComputeSha256(zipPath);
                cancel.ThrowIfCancellationRequested();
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
                WindowsArchitectureKind actualEngineArch = WindowsArchitecture.PeArchitecture(engineExe);
                if (actualEngineArch != architecture)
                {
                    throw new InvalidOperationException(
                        "更新包内的引擎架构为 " + WindowsArchitecture.Label(actualEngineArch) +
                        "，与当前系统 " + WindowsArchitecture.Label(architecture) +
                        " 不匹配，已拒绝安装");
                }

                string packageRoot = Directory.GetParent(
                    Directory.GetParent(engineExe).FullName).FullName;
                if (!Directory.Exists(Path.Combine(packageRoot, "serve")))
                {
                    throw new InvalidOperationException("更新包结构不完整，缺少 serve 目录");
                }

                string python = RuntimeEnvironment.PrepareForUpdate(target, packageRoot, dependencyProgress, cancel, prepared);
                string packageVersion = community != null
                    ? CommunityUpdates.ProbePackage(community, engineExe, packageRoot, python)
                    : BasaltUpdateChecker.ReadVersionFromExe(engineExe, packageRoot, python, true);
                if (string.IsNullOrWhiteSpace(packageVersion))
                    throw new InvalidOperationException("无法读取更新包引擎版本，请检查运行环境和更新包完整性。");
                string expectedVersion = community == null ? tag :
                    CommunityUpdates.VersionOf(community.Channel, tag).ToString(3);
                if (BasaltUpdateChecker.CompareVersions(packageVersion, expectedVersion) != 0)
                {
                    throw new InvalidOperationException(
                        "更新包版本不匹配：期望 " + tag +
                        "，实际 " + (packageVersion ?? "无法读取"));
                }

                cancel.ThrowIfCancellationRequested();
                if (community == null)
                {
                    try
                    {
                        List<OfficialRecoveryCoreFile> verifiedCore =
                            OfficialEngineRecovery.BuildCoreManifest(packageRoot);
                        if (verifiedCore != null)
                        {
                            OfficialRecoveryEvidenceStore.Record(asset, tag, verifiedCore);
                        }
                    }
                    catch
                    {
                    }
                }
                prepared.Tag = tag;
                prepared.RuntimeSelection = RuntimeEnvironment.Selection(python);
                prepared.StagingDirectory = staging;
                prepared.PackageDirectory = packageRoot;
                prepared.ZipPath = zipPath;
                prepared.Sha256 = actualHash;
                prepared.ExpectedSize = asset.Size;
                prepared.Architecture = architecture;
                prepared.CudaVersion = asset.CudaVersion ?? "";
                prepared.EngineToken = token;
                EngineFileIdentity packageIdentity = EngineFileIdentity.Capture(engineExe);
                prepared.VerifiedVersion = BasaltUpdateChecker.NormalizeVersionText(packageVersion);
                prepared.VerifiedExeSha256 = packageIdentity.Sha256 ?? "";
                prepared.VerifiedOfficialInstall = community == null;
                prepared.SourceRecordContent = EngineChannelDetector.FormatSourceRecord(
                    community == null ? EngineChannelKind.OfficialBlackwell : community.Channel, packageIdentity,
                    community == null ? BasaltUpdateChecker.NormalizeVersionText(packageVersion) : tag,
                    community == null ? BasaltUpdateChecker.RepositoryUrl : community.RepositoryUrl, tag, asset.FileName, asset.Sha256);
                return prepared;
            }
            catch
            {
                prepared.ReleaseRuntime();
                // A download stopped from the window close button must not leave
                // a multi-gigabyte staging folder behind.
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

        private static string StagingDirectory(string target)
        {
            string key = (target ?? "").Trim().ToLowerInvariant();
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
                var text = new StringBuilder();
                for (int i = 0; i < 8 && i < hash.Length; i++)
                {
                    text.Append(hash[i].ToString("x2"));
                }
                return Path.Combine(Path.GetTempPath(), "basalt-update-" + text);
            }
        }

        public static void DiscardStaging(string target)
        {
            try
            {
                string staging = StagingDirectory(target);
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, true);
                }
            }
            catch
            {
            }
        }

        public static void Install(
            BasaltPreparedUpdate prepared,
            string root,
            Action<string> progress)
        {
            if (prepared == null)
            {
                throw new InvalidOperationException("更新包尚未准备");
            }
            if (prepared.Architecture != WindowsArchitectureKind.X64 &&
                prepared.Architecture != WindowsArchitectureKind.Arm64)
            {
                throw new InvalidOperationException("更新包目标架构无效，已拒绝安装");
            }
            if (prepared.Architecture != WindowsArchitecture.CurrentOs)
            {
                throw new InvalidOperationException(
                    "更新包架构（" + WindowsArchitecture.Label(prepared.Architecture) +
                    "）与当前系统（" + WindowsArchitecture.Label(WindowsArchitecture.CurrentOs) +
                    "）不匹配，已拒绝安装");
            }
            string stagedEngine = Path.Combine(
                prepared.PackageDirectory ?? "", "bin", "basalt.exe");
            if (!File.Exists(stagedEngine))
            {
                throw new InvalidOperationException("更新包缺少 bin\\basalt.exe，已拒绝安装");
            }
            if (!WindowsArchitecture.IsExpectedPe(stagedEngine, prepared.Architecture))
            {
                throw new InvalidOperationException(
                    "更新包内 basalt.exe 的 PE 架构与目标架构不匹配，已拒绝安装");
            }
            if (prepared.EngineToken == null &&
                (prepared.VerifiedOfficialInstall || !string.IsNullOrEmpty(prepared.SourceRecordContent)))
            {
                throw new EngineChannelRejectedException("缺少更新操作令牌，已拒绝写入");
            }
            if (prepared.EngineToken != null)
            {
                EngineOperationTokens.VerifyForWrite(prepared.EngineToken, root,
                    prepared.EngineToken.Kind, prepared.Architecture);
            }
            OfficialInstallCredential previousCredential = null;
            bool hadPreviousCredential = false;
            if (prepared.VerifiedOfficialInstall)
            {
                hadPreviousCredential = OfficialInstallCredentialStore.TryGet(root, out previousCredential);
            }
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
                string backup = null;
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
                    if (prepared.SourceRecordContent != null)
                    {
                        File.WriteAllText(Path.Combine(incoming, EngineChannelDetector.SourceRecordName),
                            prepared.SourceRecordContent, new UTF8Encoding(false));
                        names.Add(EngineChannelDetector.SourceRecordName);
                    }
                    // Commit the runtime selection in the same rollback journal as the engine.
                    if (!string.IsNullOrEmpty(prepared.RuntimeSelection))
                    {
                        LauncherConfig.Write(Path.Combine(incoming, RuntimeEnvironment.Selector), prepared.RuntimeSelection);
                        names.Add(RuntimeEnvironment.Selector);
                    }
                    LauncherConfig.Write(Path.Combine(pending, "install.txt"), string.Join(Environment.NewLine, names));
                    if (prepared.EngineToken != null && prepared.EngineToken.Kind == EngineWriteKind.CommunityUpdate)
                    {
                        EngineOperationTokens.VerifyForWrite(prepared.EngineToken, root,
                            EngineWriteKind.CommunityUpdate, prepared.Architecture);
                        var staged = EngineChannelDetector.Detect(incoming, false);
                        if (!staged.IsConfirmed || staged.Kind != prepared.EngineToken.Channel ||
                            staged.Authentication != "community-record" || prepared.VerifiedOfficialInstall ||
                            staged.SourceTag != prepared.Tag || staged.SourceAssetSha256 != prepared.Sha256 ||
                            staged.SourceRepository != CommunityUpdates.Repository(staged.Kind))
                            throw new InvalidDataException("社区更新来源验证失败，已保留当前版本。");
                    }
                    // Archive superseded manifests so they cannot override a later downgrade.
                    if (names.Contains("pyproject.toml") || names.Contains("requirements.txt"))
                        foreach (string file in DependencyFiles)
                            if (!names.Contains(file) && File.Exists(Path.Combine(root, file)))
                                MoveEntry(Path.Combine(root, file), Path.Combine(previous, file));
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
                    backup = Path.Combine(updates, "backup-" + Guid.NewGuid().ToString("N"));
                    Directory.Move(pending, backup);
                    prepared.CommitRuntime();
                    if (prepared.VerifiedOfficialInstall)
                    {
                        string installedExe = RuntimeLayout.Engine(root);
                        EngineFileIdentity installedIdentity = EngineFileIdentity.Capture(installedExe);
                        if (prepared.EngineToken == null ||
                            !EngineChannelDetector.TryValidateOfficialSourceRecord(
                                prepared.SourceRecordContent, installedIdentity,
                                prepared.VerifiedVersion, prepared.Tag, prepared.Sha256,
                                prepared.VerifiedExeSha256))
                        {
                            throw new InvalidDataException("官方安装记录与已验证安装结果不一致，已撤销本次安装");
                        }
                        OfficialInstallCredentialStore.Register(root, prepared.Architecture,
                            prepared.VerifiedVersion, prepared.Tag, prepared.Sha256,
                            installedIdentity.Sha256);
                    }
                    CleanupBackups(updates, backup, 1);
                }
                catch (Exception ex)
                {
                    string restorePending = Directory.Exists(pending)
                        ? pending : (backup != null && Directory.Exists(backup) ? backup : null);
                    try
                    {
                        if (restorePending != null) RollBack(root, restorePending);
                        if (prepared.VerifiedOfficialInstall)
                            OfficialInstallCredentialStore.Restore(root,
                                hadPreviousCredential ? previousCredential : null);
                    }
                    catch (Exception restore)
                    {
                        if (prepared.VerifiedOfficialInstall)
                        {
                            try { OfficialInstallCredentialStore.Remove(root); } catch { }
                        }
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
            try { EngineCapabilities.Invalidate(root); } catch { }
            if (progress != null) progress("引擎文件替换完成");
        }

        private static void MoveEntry(string from, string to)
        {
            // Antivirus scanners and just-stopped processes can hold a handle
            // for a moment after the service closes. Retry brief sharing
            // violations instead of rolling the whole update back.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (Directory.Exists(from)) Directory.Move(from, to);
                    else if (File.Exists(from)) File.Move(from, to);
                    return;
                }
                catch (IOException)
                {
                    if (attempt >= 20) throw;
                    Thread.Sleep(200);
                }
                catch (UnauthorizedAccessException)
                {
                    if (attempt >= 20) throw;
                    Thread.Sleep(200);
                }
            }
        }

        private static readonly string[] DependencyFiles = { "requirements.txt", "pyproject.toml", "uv.lock" };

        private static void RollBack(string root, string pending)
        {
            string journal = Path.Combine(pending, "install.txt");
            if (File.Exists(journal))
            {
                var allowed = new HashSet<string>(PackageDirectories);
                allowed.UnionWith(PackageFiles);
                allowed.Add(RuntimeEnvironment.Selector);
                allowed.Add(EngineChannelDetector.SourceRecordName);
                string[] installed = File.ReadAllLines(journal);
                foreach (string file in DependencyFiles)
                    if (Array.IndexOf(installed, file) < 0 && File.Exists(Path.Combine(pending, "old", file)))
                        MoveEntry(Path.Combine(pending, "old", file), Path.Combine(root, file));
                foreach (string name in installed)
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

        internal static void ExtractZipSafely(string zipPath, string destination)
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

        private static void EnsureDownloadSpace(string url, params string[] paths)
        {
            long length;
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
                    length = response.ContentLength;
                }
            }
            catch
            {
                // HEAD may be blocked; the install step checks again with the
                // real extracted package.
                return;
            }
            if (length <= 0) return;

            long required = length * 2 + 256L * 1024L * 1024L;
            var checkedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths ?? new string[0])
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                string volume;
                try { volume = Path.GetPathRoot(Path.GetFullPath(path)); }
                catch { continue; }
                if (string.IsNullOrWhiteSpace(volume) || !checkedRoots.Add(volume)) continue;
                try
                {
                    var drive = new DriveInfo(volume);
                    if (!drive.IsReady) continue;
                    if (drive.AvailableFreeSpace < required)
                    {
                        throw new IOException(
                            "磁盘空间不足：" + volume.TrimEnd('\\') + " 下载和解压需要约 " +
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
                    // Unsupported volume (e.g. a network share); skip the precheck.
                }
            }
        }

        private const int DownloadMaxAttempts = 30;
        // Timeouts without new bytes use the shared 5-attempt network policy
        // before the download reports failure.
        private const int DownloadMaxStalled = DownloadRetry.MaxAttempts;

        private static long FileLength(string path)
        {
            try
            {
                return File.Exists(path) ? new FileInfo(path).Length : 0;
            }
            catch
            {
                return 0;
            }
        }

        private static void DeleteFileQuiet(string path)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }

        private static bool IsRetryableDownloadError(Exception error)
        {
            if (error == null) return false;
            if (error is EndOfStreamException) return true;
            var web = error as WebException;
            if (web != null)
            {
                var response = web.Response as HttpWebResponse;
                if (response != null)
                {
                    int status = (int)response.StatusCode;
                    return status == 408 || status == 429 || (status >= 500 && status <= 599);
                }
                switch (web.Status)
                {
                    case WebExceptionStatus.Timeout:
                    case WebExceptionStatus.ConnectFailure:
                    case WebExceptionStatus.SendFailure:
                    case WebExceptionStatus.ReceiveFailure:
                    case WebExceptionStatus.ConnectionClosed:
                    case WebExceptionStatus.KeepAliveFailure:
                    case WebExceptionStatus.PipelineFailure:
                        return true;
                }
                return false;
            }
            var io = error as IOException;
            if (io != null)
            {
                int hr = io.HResult & 0xFFFF;
                string text = io.Message ?? "";
                // Disk problems must be reported, not retried as if the link dropped.
                if (hr == 0x27 || hr == 0x70 || hr == 0x20 || hr == 0x21 ||
                    text.IndexOf("空间不足", StringComparison.Ordinal) >= 0 ||
                    text.IndexOf("disk full", StringComparison.OrdinalIgnoreCase) >= 0)
                    return false;
                return true;
            }
            return false;
        }

        private static HttpWebResponse OpenUpdateResponse(string url, long offset,
            CancellationToken cancel, out HttpWebRequest request)
        {
            Uri current = new Uri(url);
            for (int hop = 0; hop <= 10; hop++)
            {
                cancel.ThrowIfCancellationRequested();
                request = (HttpWebRequest)WebRequest.Create(current);
                request.UserAgent = "Basalt-Control-Panel/" + LauncherUpdateChecker.CurrentVersion;
                request.AllowAutoRedirect = false;
                request.Timeout = 60000;
                request.ReadWriteTimeout = 180000;
                if (offset > 0) request.AddRange(offset);
                HttpWebResponse response;
                using (cancel.Register(request.Abort))
                    response = (HttpWebResponse)request.GetResponse();
                int status = (int)response.StatusCode;
                if (status == 200 || status == 206) return response;
                using (response)
                {
                    string location = response.Headers["Location"];
                    Uri next;
                    bool redirect = status == 301 || status == 302 || status == 303 ||
                        status == 307 || status == 308;
                    if (!redirect || string.IsNullOrWhiteSpace(location) ||
                        !Uri.TryCreate(current, location, out next) ||
                        (next.Scheme != Uri.UriSchemeHttps &&
                            !(current.Scheme == Uri.UriSchemeHttp && next.Scheme == Uri.UriSchemeHttp)) ||
                        !string.IsNullOrEmpty(next.UserInfo))
                    {
                        throw new InvalidDataException("下载跳转无效（HTTP " + status + "）。");
                    }
                    current = next;
                }
            }
            throw new InvalidDataException("下载跳转次数过多。");
        }

        private static void DownloadAttempt(string url, string destination,
            Action<int, long, long> progress, CancellationToken cancel)
        {
            long existing = FileLength(destination);
            HttpWebRequest request;
            HttpWebResponse response;
            try
            {
                response = OpenUpdateResponse(url, existing, cancel, out request);
            }
            catch (WebException ex)
            {
                var denied = ex.Response as HttpWebResponse;
                if (denied != null)
                {
                    int status = 0;
                    try { status = (int)denied.StatusCode; } catch { }
                    if (status == 416 && existing > 0)
                    {
                        denied.Close();
                        DeleteFileQuiet(destination);
                        throw new IOException("续传位置无效，重新下载更新包。", ex);
                    }
                    try { denied.Close(); } catch { }
                }
                throw;
            }

            using (response)
            using (cancel.Register(request.Abort))
            using (var input = response.GetResponseStream())
            {
                bool resuming = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
                long total;
                if (resuming)
                {
                    long start, end, rangeTotal;
                    if (!FileDownloader.TryParseContentRange(response.Headers["Content-Range"],
                            out start, out end, out rangeTotal) ||
                        start != existing || rangeTotal <= existing)
                    {
                        DeleteFileQuiet(destination);
                        throw new IOException("服务器返回了不一致的续传位置。");
                    }
                    total = rangeTotal;
                }
                else
                {
                    existing = 0;
                    total = response.ContentLength;
                }
                using (var output = new FileStream(destination,
                           resuming ? FileMode.Append : FileMode.Create,
                           FileAccess.Write, FileShare.None))
                {
                    long received = existing;
                    int lastPercent = -1;
                    long lastReport = Environment.TickCount;
                    byte[] buffer = new byte[128 * 1024];
                    int count;
                    while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, count);
                        received += count;
                        if (progress != null)
                        {
                            int percent = total > 0
                                ? (int)Math.Min(100, received * 100 / total)
                                : -1;
                            // Report on percent changes and at least every 400 ms so
                            // the UI can measure speed and flag slow downloads.
                            int now = Environment.TickCount;
                            if (percent != lastPercent || now - lastReport >= 400)
                            {
                                lastPercent = percent;
                                lastReport = now;
                                progress(percent, received, total);
                            }
                        }
                    }
                    if (total > 0 && received != total)
                    {
                        if (received > total) DeleteFileQuiet(destination);
                        throw new EndOfStreamException("下载长度与预期不符（已收到 " + received +
                            " / " + total + " 字节）。");
                    }
                    if (received <= 0)
                    {
                        throw new IOException("下载源没有返回更新包数据。");
                    }
                    if (progress != null && lastPercent != 100)
                    {
                        progress(100, received, total > 0 ? total : received);
                    }
                }
            }
        }

        /// <summary>
        /// Downloads an engine update package. A dropped connection is resumed
        /// with an HTTP Range request instead of restarting, and only repeated
        /// stalls without new bytes end the download with a clean interrupted
        /// error so the dialog can explain it and offer a retry.
        /// </summary>
        internal static void DownloadFile(
            string url,
            string destination,
            Action<int, long, long> progress,
            CancellationToken cancel)
        {
            Exception lastError = null;
            int attempts = 0;
            int stalled = 0;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                attempts++;
                long before = FileLength(destination);
                try
                {
                    DownloadAttempt(url, destination, progress, cancel);
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!IsRetryableDownloadError(ex)) throw;
                    lastError = ex;
                    long after = FileLength(destination);
                    stalled = after > before ? 0 : stalled + 1;
                    if (stalled >= DownloadMaxStalled || attempts >= DownloadMaxAttempts)
                    {
                        long held = Math.Max(0, after);
                        throw new EndOfStreamException(
                            "更新包下载中断（已下载 " + (held / 1048576.0).ToString("0.0") +
                            " MB，已重试 " + (attempts - 1) + " 次）：" +
                            (lastError.Message ?? lastError.GetType().Name), lastError);
                    }
                    int waitMs = Math.Min(8000, 1000 * stalled);
                    if (cancel.WaitHandle.WaitOne(waitMs)) cancel.ThrowIfCancellationRequested();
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

                return BasaltModelInspector.HasValidHeader(path);
            }
            catch
            {
                return false;
            }
        }
    }

    internal sealed class ModelRow : Control, ICardLightTarget
    {
        public readonly string ModelPath;
        public readonly string ModelName;
        public readonly string Alias;
        public readonly string SizeText;
        public readonly string FormatText;
        public readonly bool IsCurrent;
        public event EventHandler Activated;

        private readonly Font nameFont;
        private readonly Font detailFont;
        private bool selected;
        private readonly CardEdgeLight edge = new CardEdgeLight();
        CardEdgeLight ICardLightTarget.Edge { get { return edge; } }
        private float selectT;

        public bool Selected
        {
            get { return selected; }
            set
            {
                if (selected != value)
                {
                    selected = value;
                    UiMotion.Spring(this, "model-row-select", selectT, value ? 1f : 0f, 0.20f, 1.0f,
                        delegate(float amount)
                        {
                            selectT = UiMotion.Clamp01(amount);
                            Invalidate();
                        });
                    Invalidate();
                }
            }
        }

        public ModelRow(string path, string name, string alias, string sizeText,
            bool isCurrent)
        {
            ModelPath = path;
            ModelName = name;
            Alias = alias;
            SizeText = sizeText;
            IsCurrent = isCurrent;
            FormatText = "BASALTMF";
            try
            {
                BasaltModelInfo modelInfo = BasaltModelInspector.Inspect(path);
                if (modelInfo != null && modelInfo.Valid)
                {
                    FormatText = BasaltModelInspector.FormatLabel(modelInfo);
                }
            }
            catch
            {
            }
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
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            int pad = (int)Math.Round(13 * scale);
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            Color idleFill = UiTheme.IsLight ? UiTheme.CardTopBack : Color.FromArgb(20, 27, 35);
            Color selectedFill = UiTheme.IsLight ? Color.FromArgb(219, 229, 239) : Color.FromArgb(42, 34, 22);
            Color rowFill = UiMotion.Blend(idleFill, selectedFill, selectT);
            Color idleBorder = UiTheme.IsLight ? Color.FromArgb(212, 220, 230) : Color.FromArgb(34, 44, 55);
            Color selectedBorder = UiTheme.IsLight ? Color.FromArgb(224, 179, 112) : Color.FromArgb(116, 84, 40);
            Color rowBorder = UiMotion.Blend(idleBorder, selectedBorder, selectT);
            using (GraphicsPath path = CardPanel.RoundRect(rect, (int)Math.Round(9 * scale)))
            using (var fill = new SolidBrush(rowFill))
            using (var border = new Pen(rowBorder, Math.Max(1f, scale * 0.75f)))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(border, path);
                edge.Paint(e.Graphics, path, e.ClipRectangle);
            }

            if (selectT > 0.01f)
            {
                float fullBarH = Math.Max(4f, Height - 22f * scale);
                float barH = fullBarH * (0.4f + 0.6f * selectT);
                float barY = (Height - barH) / 2f;
                using (var accent = new SolidBrush(Color.FromArgb((int)Math.Round(255 * selectT), 240, 166, 58)))
                {
                    e.Graphics.FillRectangle(accent, 1f, barY, Math.Max(1.5f, 2f * scale), barH);
                }
            }

            string title = ModelName;
            if (!string.IsNullOrWhiteSpace(Alias) &&
                !string.Equals(Alias, ModelName, StringComparison.OrdinalIgnoreCase))
            {
                title += "   ·   " + Alias;
            }
            if (IsCurrent) title += "   ·   " + UiLanguage.T("当前", "current");
            TextRenderer.DrawText(e.Graphics, title, UiScale.FontFor(this, nameFont),
                new Rectangle(pad, (int)Math.Round(6 * scale), Width - pad * 2 - (int)Math.Round(52 * scale), (int)Math.Round(21 * scale)),
                UiTheme.Ink(Color.FromArgb(236, 241, 247)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, SizeText + "   ·   " + FormatText, UiScale.FontFor(this, detailFont),
                new Rectangle(pad, (int)Math.Round(27 * scale), Width - pad * 2 - (int)Math.Round(52 * scale), (int)Math.Round(15 * scale)),
                UiTheme.Ink(Color.FromArgb(121, 135, 150)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            int cx = Width - (int)Math.Round(28 * scale);
            int cy = Height / 2;
            int radius = (int)Math.Round(9 * scale);
            Color circleColor = UiMotion.Blend(
                UiTheme.IsLight ? Color.FromArgb(228, 234, 242) : Color.FromArgb(39, 50, 62),
                Color.FromArgb(240, 166, 58), selectT);
            Color ringColor = UiMotion.Blend(
                UiTheme.IsLight ? Color.FromArgb(172, 184, 200) : Color.FromArgb(74, 88, 103),
                Color.FromArgb(240, 166, 58), selectT);
            using (var circle = new SolidBrush(circleColor))
            using (var ring = new Pen(ringColor, Math.Max(1f, scale * 0.9f)))
            {
                e.Graphics.FillEllipse(circle, cx - radius, cy - radius, radius * 2, radius * 2);
                e.Graphics.DrawEllipse(ring, cx - radius, cy - radius, radius * 2, radius * 2);
            }
            if (selectT > 0.02f)
            {
                using (var check = new Pen(Color.FromArgb((int)Math.Round(255 * selectT), 36, 27, 12), Math.Max(1.5f, scale * 1.35f)))
                {
                    check.StartCap = LineCap.Round;
                    check.EndCap = LineCap.Round;
                    check.LineJoin = LineJoin.Round;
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
        public string SelectedModelAlias { get; private set; }

        private readonly string currentModelPath;
        private readonly string currentModelAlias;
        private readonly string root;
        private string modelsFolder;
        private readonly Label folderLabel;
        private readonly Label changeFolderLink;
        private readonly Label statusLabel;
        private readonly Label emptyLabel;
        private readonly UiBufferedPanel listPanel;
        private readonly DarkScrollBar listScroll;
        private int listScrollOffset;
        private readonly FlatButton loadButton;
        private ModelRow selectedRow;
        public bool FolderChanged { get; private set; }

        public ModelPickerForm(string currentPath, string currentAlias, string root,
            List<SetupModelEntry> preloadedModels = null, bool? preloadedHadBasaltFile = null)
        {
            currentModelPath = currentPath;
            currentModelAlias = currentAlias;
            this.root = root;
            modelsFolder = SetupWizardForm.FindModelsFolder(root, false);
            Text = "切换模型";
            ClientSize = new Size(520, 368);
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

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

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
            subtitle.Text = "扫描当前模型目录第一层；只显示通过文件头校验的模型";
            Controls.Add(subtitle);

            var listCard = new CardPanel();
            listCard.Location = new Point(20, 64);
            listCard.Size = new Size(480, 246);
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
            listCaption.Text = "通过文件校验";
            listCard.Controls.Add(listCaption);

            folderLabel = new Label();
            folderLabel.AutoSize = false;
            folderLabel.Location = new Point(14, 24);
            folderLabel.Size = new Size(374, 16);
            folderLabel.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Regular, GraphicsUnit.Point);
            folderLabel.ForeColor = Color.FromArgb(110, 123, 138);
            folderLabel.BackColor = Color.Transparent;
            folderLabel.AutoEllipsis = true;
            folderLabel.Text = "";
            listCard.Controls.Add(folderLabel);

            changeFolderLink = new Label();
            changeFolderLink.AutoSize = false;
            changeFolderLink.Location = new Point(394, 24);
            changeFolderLink.Size = new Size(68, 16);
            changeFolderLink.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Regular, GraphicsUnit.Point);
            changeFolderLink.ForeColor = Color.FromArgb(201, 161, 96);
            changeFolderLink.BackColor = Color.Transparent;
            changeFolderLink.TextAlign = ContentAlignment.MiddleRight;
            changeFolderLink.Cursor = Cursors.Hand;
            changeFolderLink.Text = "更换目录";
            changeFolderLink.Click += delegate { ChangeModelsFolder(); };
            listCard.Controls.Add(changeFolderLink);

            statusLabel = new Label();
            statusLabel.AutoSize = false;
            statusLabel.Location = new Point(268, 8);
            statusLabel.Size = new Size(194, 15);
            statusLabel.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Regular, GraphicsUnit.Point);
            statusLabel.ForeColor = Color.FromArgb(112, 125, 140);
            statusLabel.TextAlign = ContentAlignment.MiddleRight;
            statusLabel.BackColor = Color.Transparent;
            listCard.Controls.Add(statusLabel);

            listPanel = new UiBufferedPanel();
            listPanel.Location = new Point(10, 46);
            listPanel.Size = new Size(446, 190);
            listPanel.AutoScroll = false;
            listPanel.BackColor = Color.FromArgb(17, 23, 30);
            listPanel.Padding = new Padding(0);
            listPanel.Margin = new Padding(0);
            listPanel.MouseWheel += ListMouseWheel;
            listCard.Controls.Add(listPanel);

            // The native AutoScroll bar is painted light grey by Windows and
            // broke the dark theme, so the list scrolls through the same slim
            // thumb the model library and the run log use.
            listScroll = new DarkScrollBar();
            listScroll.Location = new Point(461, 46);
            listScroll.Size = new Size(8, 190);
            listScroll.ValueChanged += delegate { ApplyListScroll(listScroll.Value); };
            listCard.Controls.Add(listScroll);

            emptyLabel = new Label();
            emptyLabel.AutoSize = false;
            emptyLabel.Location = new Point(20, 62);
            emptyLabel.Size = new Size(440, 172);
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
            note.Location = new Point(20, 318);
            note.Size = new Size(292, 34);
            note.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Regular, GraphicsUnit.Point);
            note.ForeColor = Color.FromArgb(100, 113, 127);
            note.BackColor = Color.Transparent;
            note.Text = "同一文件可按多个别名出现；别名决定缓存与调优。\n通过文件头校验不代表引擎能加载，以实际启动为准。";
            Controls.Add(note);

            var cancel = new FlatButton();
            cancel.Text = "取消";
            cancel.Location = new Point(324, 322);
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
            loadButton.Location = new Point(408, 322);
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
            AcceptButton = loadButton;
            CancelButton = cancel;

            Shown += delegate
            {
                Activate();
                BringToFront();
            };

            string startFolder = modelsFolder;
            LoadModels(startFolder, preloadedModels, preloadedHadBasaltFile);
            SyncButtonBackgrounds(this);
        }

        private void ChangeModelsFolder()
        {
            string picked = FolderPicker.PickFolder(this,
                UiLanguage.T("选择模型目录", "Choose models folder"),
                modelsFolder);
            if (string.IsNullOrWhiteSpace(picked))
            {
                return;
            }
            string normalized = LauncherStorage.NormalizeConfiguredDirectory(picked);
            string defaultDir = LauncherStorage.NormalizeConfiguredDirectory(
                LauncherStorage.DefaultModelsDirectory(root));
            string toSave = string.Equals(normalized, defaultDir, StringComparison.OrdinalIgnoreCase)
                ? ""
                : normalized;
            if (!LauncherStorage.WriteModelsDirectory(toSave))
            {
                UiPrompt.Show(this,
                    UiLanguage.T("无法保存模型目录，请检查写入权限。",
                        "Unable to save the models folder. Check write permissions."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            FolderChanged = true;
            modelsFolder = SetupWizardForm.FindModelsFolder(root, false);
            LoadModels(modelsFolder);
        }

        private void LoadModels(string folder, List<SetupModelEntry> preloadedModels = null,
            bool? preloadedHadBasaltFile = null)
        {
            UiPaint.Batch(listPanel.Parent ?? (Control)this, delegate
            {
                listPanel.SuspendLayout();
                try
                {
                    LoadModelsCore(folder, preloadedModels, preloadedHadBasaltFile);
                }
                finally
                {
                    listPanel.ResumeLayout(true);
                }
            });
        }

        private void LoadModelsCore(string folder, List<SetupModelEntry> preloadedModels,
            bool? preloadedHadBasaltFile)
        {
            folderLabel.Text = folder ?? "";
            selectedRow = null;
            loadButton.Enabled = false;
            loadButton.Text = "加载模型";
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
            bool hadBasaltFile = preloadedHadBasaltFile ?? false;
            try
            {
                if (!preloadedHadBasaltFile.HasValue)
                {
                    foreach (string path in Directory.GetFiles(folder, "*.basalt",
                        SearchOption.TopDirectoryOnly))
                    {
                        hadBasaltFile = true;
                        break;
                    }
                }
                // ScanModels reads first-level files, validates the header,
                // and expands each file into every alias the presets already
                // use for it. Selecting a different alias of the same file is
                // a real switch because it carries another cache and tuning.
                List<SetupModelEntry> entries = preloadedModels ?? SetupWizardForm.ScanModels(root);
                foreach (SetupModelEntry entry in entries)
                {
                    bool isCurrent = IsCurrentSelection(entry.Path, entry.Alias);
                    var row = new ModelRow(
                        entry.Path,
                        Path.GetFileNameWithoutExtension(entry.Path),
                        entry.Alias,
                        FormatSize(entry.Size),
                        isCurrent);
                    row.Width = Math.Max(100, listPanel.ClientSize.Width);
                    row.Margin = new Padding(0, 0, 0, 6);
                    row.MouseWheel += ListMouseWheel;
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

            statusLabel.Text = rows.Count == 0 ? "0 个通过" : rows.Count + " 个通过";
            if (rows.Count == 0)
            {
                emptyLabel.Text = hadBasaltFile
                    ? "模型目录里有 .basalt 文件，但没有通过校验\n请确认模型是 BASALTMF v2/v3 格式（分片模型请保留全部 -01/-02 文件）：\n" + folder
                    : "没有找到可用的 .basalt 模型\n请把模型放到：\n" + folder;
                emptyLabel.Visible = true;
                emptyLabel.BringToFront();
                FitModelRows(rows);
                return;
            }

            FitModelRows(rows);
            // Select the current identity when it exists, but do not select an
            // arbitrary first row: a stray double click must not switch away
            // from the model the user is running.
            foreach (ModelRow row in rows)
            {
                if (row.IsCurrent)
                {
                    SelectRow(row);
                    break;
                }
            }
        }

        private bool IsCurrentSelection(string path, string alias)
        {
            if (string.IsNullOrWhiteSpace(currentModelPath) ||
                string.IsNullOrWhiteSpace(path))
            {
                return false;
            }
            if (!string.Equals(Path.GetFullPath(path),
                    Path.GetFullPath(currentModelPath), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            string wanted = string.IsNullOrWhiteSpace(currentModelAlias)
                ? Path.GetFileNameWithoutExtension(currentModelPath)
                : currentModelAlias.Trim();
            return string.Equals(alias, wanted, StringComparison.OrdinalIgnoreCase);
        }

        private void FitModelRows(List<ModelRow> rows)
        {
            if (rows == null || rows.Count == 0)
            {
                listScrollOffset = 0;
                listScroll.Configure(0, listPanel.ClientSize.Height, 0);
                return;
            }

            int rowHeight = Math.Max(1, rows[0].Height + rows[0].Margin.Bottom);
            int content = rows.Count * rowHeight;
            int viewport = Math.Max(1, listPanel.ClientSize.Height);

            int width = Math.Max(100, listPanel.ClientSize.Width);
            foreach (ModelRow row in rows)
            {
                row.Width = width;
            }

            listScroll.Configure(Math.Max(0, content - viewport), viewport, listScrollOffset);
            ApplyListScroll(listScroll.Value);
        }

        private void ApplyListScroll(int offset)
        {
            int pitch = 0;
            foreach (Control child in listPanel.Controls)
            {
                pitch = child.Height + child.Margin.Bottom;
                break;
            }
            int content = listPanel.Controls.Count * Math.Max(1, pitch);
            int maximum = Math.Max(0, content - listPanel.ClientSize.Height);
            listScrollOffset = Math.Max(0, Math.Min(maximum, offset));
            for (int i = 0; i < listPanel.Controls.Count; i++)
            {
                Control child = listPanel.Controls[i];
                child.Left = 0;
                child.Top = i * Math.Max(1, pitch) - listScrollOffset;
            }
            if (listScroll.Value != listScrollOffset)
            {
                listScroll.Value = listScrollOffset;
            }
        }

        private void ListMouseWheel(object sender, MouseEventArgs e)
        {
            if (listScroll == null || !listScroll.Visible)
            {
                return;
            }
            int lines = SystemInformation.MouseWheelScrollLines;
            int distance = lines > 0
                ? Math.Max(24, lines * 24)
                : Math.Max(24, listPanel.ClientSize.Height);
            ApplyListScroll(listScrollOffset - Math.Sign(e.Delta) * distance);
            var handled = e as HandledMouseEventArgs;
            if (handled != null)
            {
                handled.Handled = true;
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
                bool isCurrent = IsCurrentSelection(selectedRow.ModelPath,
                    selectedRow.Alias);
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
            if (IsCurrentSelection(selectedRow.ModelPath, selectedRow.Alias))
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return;
            }
            SelectedModelPath = selectedRow.ModelPath;
            SelectedModelAlias = selectedRow.Alias;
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

    internal class CardPanel : Panel, ICardLightTarget
    {
        public Color BorderColor = Color.FromArgb(42, 52, 64);
        public Color FillColor = Color.Empty;
        internal readonly CardEdgeLight Edge = new CardEdgeLight();
        CardEdgeLight ICardLightTarget.Edge { get { return Edge; } }
        private int radius = 18;

        public int Radius
        {
            get { return radius; }
            set
            {
                radius = Math.Max(4, value);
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

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Control parent = Parent;
            if (parent == null)
            {
                e.Graphics.Clear(UiTheme.WindowBack);
                return;
            }
            GraphicsState state = e.Graphics.Save();
            try
            {
                e.Graphics.TranslateTransform(-Left, -Top);
                // Paint only the invalidated strip of the parent behind this
                // control. Transparent children used to repaint the full card
                // on every paint, making dialogs appear row by row on open.
                Rectangle clip = e.ClipRectangle;
                Rectangle client = new Rectangle(0, 0, Width, Height);
                if (clip.Width <= 0 || clip.Height <= 0)
                {
                    clip = client;
                }
                clip.Intersect(client);
                clip.Offset(Left, Top);
                using (var pe = new PaintEventArgs(e.Graphics, clip))
                {
                    InvokePaintBackground(parent, pe);
                    InvokePaint(parent, pe);
                }
            }
            finally
            {
                e.Graphics.Restore(state);
            }
        }

        protected virtual Color ResolveFillColor()
        {
            return UiTheme.Surface(FillColor);
        }

        protected virtual Color ResolveBorderColor()
        {
            return UiTheme.Border(BorderColor);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            bool tinted = !FillColor.IsEmpty;
            Color fillColor = ResolveFillColor();
            Color borderColor = ResolveBorderColor();
            using (GraphicsPath path = RoundRect(rect, Radius))
            using (Brush brush = tinted
                       ? (Brush)new SolidBrush(fillColor)
                       : UiTheme.CardBrush(this, rect))
            using (var pen = new Pen(borderColor, 1))
            {
                e.Graphics.FillPath(brush, path);
                e.Graphics.DrawPath(pen, path);
                Edge.Paint(e.Graphics, path, e.ClipRectangle);
            }
            base.OnPaint(e);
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

        internal static GraphicsPath RoundRectF(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
            if (d <= 0.1f)
            {
                path.AddRectangle(rect);
                return path;
            }
            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class FlatButton : Control, IButtonControl
    {
        public Color NormalBack = Color.FromArgb(39, 47, 58);
        public Color HoverBack = Color.FromArgb(54, 64, 77);
        public Color PressedBack = Color.FromArgb(34, 42, 52);
        public Color BorderColor = Color.Transparent;
        public Color SelectedBack = Color.Transparent;
        public Color SelectedFore = Color.Empty;
        public FlatIcon Icon = FlatIcon.None;
        private bool pressed;
        private bool selected;
        private float hoverT;
        private float pressT;
        private float selectT;

        // Palette tween state. Endpoints are resolved in the active theme and
        // blended in that final colour space so light-theme transitions never
        // pass through an unmapped cream/grey intermediate colour.
        private bool paletteActive;
        private float paletteT = 1f;
        private Color paletteFromNormal, paletteFromHover, paletteFromPressed;
        private Color paletteFromFore, paletteFromBorder;
        private Color paletteToNormal, paletteToHover, paletteToPressed;
        private Color paletteToFore, paletteToBorder;
        private Color paletteTargetNormal, paletteTargetHover, paletteTargetPressed;
        private Color paletteTargetFore, paletteTargetBorder;

        // Forms use these controls as their AcceptButton/CancelButton. Keeping
        // the standard IButtonControl contract means Enter and Esc behave the
        // same here as they do for a stock WinForms button.
        public DialogResult DialogResult { get; set; }

        public void NotifyDefault(bool value)
        {
            Invalidate();
        }

        internal bool Selected
        {
            get { return selected; }
            set
            {
                if (selected == value) return;
                selected = value;
                // Selection is a colour change, never a size or position
                // change: the pill fades between its two palettes instead of
                // snapping, so switching filters/pages stays calm.
                UiMotion.Spring(this, "select", selectT, value ? 1f : 0f, 0.20f, 1.0f,
                    delegate(float valueNow)
                    {
                        selectT = UiMotion.Clamp01(valueNow);
                        Invalidate();
                    });
                Invalidate();
            }
        }

        /// <summary>
        /// Cross-fades the whole palette between two states. Used by tab and
        /// choice rows whose selected look is expressed through explicit
        /// colours instead of the Selected flag.
        /// </summary>
        internal void AnimatePalette(Color normal, Color hover, Color pressed,
            Color fore, Color border, int duration)
        {
            UiMotion.Stop(this, "palette");
            if (duration <= 0 || !UiMotion.CanAnimate(this))
            {
                paletteActive = false;
                paletteT = 1f;
                NormalBack = normal;
                HoverBack = hover;
                PressedBack = pressed;
                ForeColor = fore;
                BorderColor = border;
                Invalidate();
                return;
            }

            Color curNormal, curHover, curPressed, curFore, curBorder;
            ResolveCurrentPalette(out curNormal, out curHover, out curPressed,
                out curFore, out curBorder);
            paletteFromNormal = curNormal;
            paletteFromHover = curHover;
            paletteFromPressed = curPressed;
            paletteFromFore = curFore;
            paletteFromBorder = curBorder;
            paletteToNormal = UiTheme.Surface(normal);
            paletteToHover = UiTheme.Surface(hover);
            paletteToPressed = UiTheme.Surface(pressed);
            paletteToFore = UiTheme.Ink(fore);
            paletteToBorder = border.A > 0 ? UiTheme.Border(border) : Color.Empty;
            paletteTargetNormal = normal;
            paletteTargetHover = hover;
            paletteTargetPressed = pressed;
            paletteTargetFore = fore;
            paletteTargetBorder = border;
            paletteActive = true;
            paletteT = 0f;
            UiMotion.Animate(this, "palette", 0f, 1f, duration, delegate(float amount)
            {
                paletteT = UiMotion.Clamp01(amount);
                if (amount >= 0.999f)
                {
                    paletteActive = false;
                    paletteT = 1f;
                    NormalBack = paletteTargetNormal;
                    HoverBack = paletteTargetHover;
                    PressedBack = paletteTargetPressed;
                    ForeColor = paletteTargetFore;
                    BorderColor = paletteTargetBorder;
                }
                Invalidate();
            }, UiMotionCurve.AppleEaseOut);
        }

        /// <summary>
        /// Called before a theme switch repaints the tree: snap any in-flight
        /// palette tween to its final raw keys so the new theme maps the exact
        /// target palette rather than an intermediate blend.
        /// </summary>
        internal void FinishPalette()
        {
            if (!paletteActive)
            {
                return;
            }
            UiMotion.Stop(this, "palette");
            paletteActive = false;
            paletteT = 1f;
            NormalBack = paletteTargetNormal;
            HoverBack = paletteTargetHover;
            PressedBack = paletteTargetPressed;
            ForeColor = paletteTargetFore;
            BorderColor = paletteTargetBorder;
            Invalidate();
        }

        private void ResolveCurrentPalette(out Color normal, out Color hover,
            out Color pressed, out Color fore, out Color border)
        {
            if (paletteActive)
            {
                float t = UiMotion.Clamp01(paletteT);
                normal = UiMotion.Blend(paletteFromNormal, paletteToNormal, t);
                hover = UiMotion.Blend(paletteFromHover, paletteToHover, t);
                pressed = UiMotion.Blend(paletteFromPressed, paletteToPressed, t);
                fore = UiMotion.Blend(paletteFromFore, paletteToFore, t);
                border = UiMotion.Blend(paletteFromBorder, paletteToBorder, t);
                return;
            }
            normal = UiTheme.Surface(NormalBack);
            hover = UiTheme.Surface(HoverBack);
            pressed = UiTheme.Surface(PressedBack);
            fore = UiTheme.Ink(ForeColor);
            border = BorderColor.A > 0 ? UiTheme.Border(BorderColor) : Color.Empty;
        }

        public FlatButton()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            UiMotion.Animate(this, "hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            UiMotion.Animate(this, "hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            SetPressed(false);
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            if (mevent.Button == MouseButtons.Left)
            {
                if (CanFocus) Focus();
                SetPressed(true);
            }
            base.OnMouseDown(mevent);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                UiMotion.WithKeyboardTrigger(PerformClick);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        public void PerformClick()
        {
            if (Enabled) OnClick(EventArgs.Empty);
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            if (mevent.Button == MouseButtons.Left)
            {
                SetPressed(false);
            }
            base.OnMouseUp(mevent);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture)
            {
                SetPressed(false);
            }
            base.OnMouseCaptureChanged(e);
        }

        private void SetPressed(bool next)
        {
            if (pressed == next) return;
            pressed = next;
            UiMotion.Animate(this, "press", pressT, next ? 1f : 0f,
                next ? UiMotion.PressDownMs : UiMotion.PressUpMs,
                delegate(float value)
                {
                    pressT = UiMotion.Clamp01(value);
                    Invalidate();
                });
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            bool over = Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position));
            UiMotion.Animate(this, "hover", hoverT, over ? 1f : 0f,
                over ? UiMotion.HoverInMs : UiMotion.HoverOutMs,
                delegate(float value)
                {
                    hoverT = value;
                    Invalidate();
                });
            if (!Enabled)
            {
                pressed = false;
                UiMotion.Stop(this, "press");
                pressT = 0;
            }
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            if (string.IsNullOrEmpty(AccessibleName)) AccessibleName = Text;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            Control parent = Parent;
            if (parent == null)
            {
                pevent.Graphics.Clear(UiTheme.WindowBack);
                return;
            }
            GraphicsState state = pevent.Graphics.Save();
            try
            {
                pevent.Graphics.TranslateTransform(-Left, -Top);
                Rectangle clip = pevent.ClipRectangle;
                Rectangle client = new Rectangle(0, 0, Width, Height);
                if (clip.Width <= 0 || clip.Height <= 0)
                {
                    clip = client;
                }
                clip.Intersect(client);
                clip.Offset(Left, Top);
                using (var pe = new PaintEventArgs(pevent.Graphics, clip))
                {
                    InvokePaintBackground(parent, pe);
                    InvokePaint(parent, pe);
                }
            }
            finally
            {
                pevent.Graphics.Restore(state);
            }
        }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            Graphics g = pevent.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            float scale = UiScale.For(this);
            Color back;
            Color fore;
            Color baseBack, effHover, effPressed, baseFore, baseBorder;
            ResolveCurrentPalette(out baseBack, out effHover, out effPressed,
                out baseFore, out baseBorder);
            if (SelectedBack.A > 0)
            {
                baseBack = UiMotion.Blend(baseBack, UiTheme.Surface(SelectedBack), selectT);
                if (!SelectedFore.IsEmpty)
                {
                    baseFore = UiMotion.Blend(baseFore, UiTheme.Ink(SelectedFore), selectT);
                }
            }
            if (Enabled)
            {
                // Hover fades out as the selected colour fades in; otherwise a
                // selected pill would dip through the neutral hover grey.
                back = UiMotion.Blend(baseBack, effHover, hoverT * (1f - selectT));
                if (pressT > 0f)
                {
                    back = UiMotion.Blend(back, effPressed, pressT);
                }
                fore = baseFore;
            }
            else
            {
                back = UiTheme.IsLight ? Color.FromArgb(228, 234, 241) : Color.FromArgb(29, 36, 44);
                fore = UiTheme.IsLight ? Color.FromArgb(108, 122, 138) : Color.FromArgb(91, 102, 115);
            }
            float inset = Enabled ? 0.65f * scale * pressT : 0f;
            RectangleF rect = new RectangleF(inset, inset,
                Math.Max(1f, (Width - 1f) - inset * 2f),
                Math.Max(1f, (Height - 1f) - inset * 2f));

            float radius = Math.Min(S(9), Math.Max(S(5), Height / 4));
            bool accentFill = Enabled && back.R >= 190 && back.G >= 110 && back.B <= 125;
            using (GraphicsPath path = CardPanel.RoundRectF(rect, radius))
            using (Brush brush = accentFill
                       ? (Brush)new LinearGradientBrush(rect,
                           UiMotion.Blend(back, Color.White, 0.14f * (1f - 0.5f * pressT)),
                           UiMotion.Blend(back, Color.Black, 0.025f), 90f)
                       : new SolidBrush(back))
            {
                g.FillPath(brush, path);
                if (baseBorder.A > 0 || (!Enabled && UiTheme.IsLight))
                {
                    Color effectiveBorder = Enabled
                        ? baseBorder
                        : (UiTheme.IsLight ? Color.FromArgb(196, 206, 219) : Color.FromArgb(44, 53, 64));
                    using (var pen = new Pen(effectiveBorder, Math.Max(1f, scale * 0.8f)))
                    {
                        g.DrawPath(pen, path);
                    }
                }
            }
            if (Focused && ShowFocusCues)
            {
                float focusInset = Math.Max(1.3f, 1.5f * scale);
                RectangleF ringRect = new RectangleF(focusInset, focusInset,
                    Math.Max(1f, Width - 1f - focusInset * 2f),
                    Math.Max(1f, Height - 1f - focusInset * 2f));
                Color ringColor = accentFill
                    ? (UiTheme.IsLight ? Color.FromArgb(255, 255, 255) : Color.FromArgb(62, 38, 9))
                    : UiTheme.FocusRing;
                using (GraphicsPath ringPath = CardPanel.RoundRectF(ringRect,
                           Math.Max(1f, radius - focusInset)))
                using (var ring = new Pen(ringColor, Math.Max(1.4f, 1.35f * scale)))
                {
                    g.DrawPath(ring, ringPath);
                }
            }

            bool iconOnly = Icon != FlatIcon.None && string.IsNullOrEmpty(Text);
            int iconSize = Icon == FlatIcon.None ? 0 : S(iconOnly ? 16 : 14);
            int gap = Icon == FlatIcon.None || iconOnly ? 0 : S(8);
            if (Icon == FlatIcon.None)
            {
                Rectangle plainTextRect = new Rectangle(
                    S(4), 0, Math.Max(1, Width - S(8)), Height);
                TextRenderer.DrawText(g, Text, Font, plainTextRect, fore,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }
            if (iconOnly)
            {
                RectangleF iconBox = new RectangleF((Width - iconSize) / 2f,
                    (Height - iconSize) / 2f, iconSize, iconSize);
                DrawIcon(g, Icon, iconBox, fore, scale);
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
                    (Height - iconSize) / 2f, iconSize, iconSize);
                DrawIcon(g, Icon, box, fore, scale);
            }

            Rectangle textRect = new Rectangle(
                startX + iconSize + gap,
                0,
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
                    case FlatIcon.Gear:
                        {
                            float cx = x + w / 2f;
                            float cy = y + h / 2f;
                            float ring = w * 0.31f;
                            float hole = w * 0.12f;
                            for (int i = 0; i < 8; i++)
                            {
                                double angle = i * Math.PI / 4.0;
                                float dx = (float)Math.Cos(angle);
                                float dy = (float)Math.Sin(angle);
                                g.DrawLine(pen,
                                    cx + dx * w * 0.27f, cy + dy * h * 0.27f,
                                    cx + dx * w * 0.45f, cy + dy * h * 0.45f);
                            }
                            g.DrawEllipse(pen, cx - ring, cy - ring, ring * 2f, ring * 2f);
                            g.DrawEllipse(pen, cx - hole, cy - hole, hole * 2f, hole * 2f);
                        }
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













