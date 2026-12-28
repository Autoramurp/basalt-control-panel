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
[assembly: AssemblyVersion("3.1.30.0")]
[assembly: AssemblyFileVersion("3.1.30.0")]

namespace BasaltLauncher
{
    // WinForms normally installs WindowsFormsSynchronizationContext itself, but
    // after some window/dialog transitions SynchronizationContext.Current can
    // be null or a plain base context. Async button handlers that await
    // Task.Yield()/Task.Run then resume on a worker thread and crash while
    // creating/adding pages. Restore the WinForms context before message
    // dispatch and at async UI entry points so continuations always return to
    // the UI thread.
    internal static class UiSyncContext
    {
        internal static void Ensure()
        {
            if (SynchronizationContext.Current is WindowsFormsSynchronizationContext) return;
            try
            {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            }
            catch
            {
            }
        }
    }

    internal sealed class UiSyncContextFilter : IMessageFilter
    {
        public bool PreFilterMessage(ref Message m)
        {
            UiSyncContext.Ensure();
            return false;
        }
    }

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
                {
                    UiSyncContext.Ensure();
                    Application.AddMessageFilter(new UiSyncContextFilter());
                    Application.Run(main);
                }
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

        internal static Action OpenBrowserOverride;
        // Lets the main window hand the browser its keyless loopback entry (a
        // local relay that adds the LAN API key) while LAN sharing is on.
        internal static Func<string> OpenBrowserUrlProvider;

        internal static void OpenBrowser()
        {
            Action overrideAction = OpenBrowserOverride;
            if (overrideAction != null)
            {
                overrideAction();
                return;
            }
            try
            {
                string url = null;
                Func<string> provider = OpenBrowserUrlProvider;
                if (provider != null)
                {
                    try { url = provider(); }
                    catch { url = null; }
                }
                if (string.IsNullOrEmpty(url)) url = ServerEndpoint.BaseUrl + "/";
                var psi = new ProcessStartInfo(url);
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

    internal sealed class ControlForm : ScaledForm, IB3ThemedForm
    {
        internal static ControlForm ActiveInstance;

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
        private readonly Label startupStage, startupPercent, startupElapsed, startupFeedback;
        private readonly StartupMilestoneBar startupMilestones;
        private readonly LinkLabel startupLogLink;
        private bool showingStartup;
        private StartupPhase startupPhase = StartupPhase.None;
        private bool startupTerminal;
        private bool startupTerminalFailed;
        private int startupViewAttemptId;
        private double startupLastPercent;
        private TimeSpan startupLastElapsed;
        private readonly PhaseReadout phaseReadout;
        private readonly SpeedTrendPanel speedTrend;
        private readonly StatusDot statusDot;
        private readonly Label statusLabel;
        private readonly Label modeLabel;
        private readonly Label startupSubtitle;
        private readonly Label resourcesTitleLabel;
        private readonly Label deviceSummaryLabel;
        private readonly PictureBox logoBox;
        private readonly Label titleLabel;
        private readonly B3SidebarToggle sidebarToggle;
        private bool sidebarCollapsed;
        private bool sidebarLayoutInitialized;
        private readonly B3NavButton overviewButton;
        private readonly B3NavButton historyButton;
        private readonly B3NavButton modelLibraryButton;
        private readonly B3NavButton settingsButton;
        private readonly ToolTip historyTip;
        private readonly CardPanel mainCard;
        private readonly CardPanel resourcesCard;
        private readonly Rectangle[] metricDividers = new Rectangle[7];
        private readonly B3AddressButton addressLabel;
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
        private readonly B3NavButton lanShareButton;
        private readonly B3NavButton tuningButton;
        private bool engineTuningOpening;
        private readonly Label footerLabel;
        private readonly ToolTip footerTip;
        private readonly FlatButton startButton;
        private readonly B3NavButton gpuButton;
        private readonly B3NavButton agentButton;
        private readonly FlatButton openButton;
        private readonly B3VersionButton launcherUpdateButton;
        private readonly B3VersionButton updateButton;
        private readonly B3UpdatePill launcherUpdateNotice;
        private readonly B3NavButton autoStopButton;
        private readonly B3NavButton setupButton;
        private bool settingsOpen;
        private SettingsForm settingsPage;
        private MaintenancePage maintenancePage;
        private bool engineRecoveryOffered;
        private string engineRecoveryReason = "";
        private string engineRecoveryTag = "";
        private readonly HashSet<B3PageControl> deferredDisposePages = new HashSet<B3PageControl>();
        private string cachedModelQuant = "";
        private string cachedModelBaseName = "";
        private string lastDeviceSummary = "";
        private Rectangle headerDivider1;
        private Rectangle headerDivider2;
        private int sidebarDividerTopY;
        private int sidebarDividerBottomY;
        private int currentSideW = 165;
        private int currentSideDivX = 21;
        protected override bool EnableDarkAmberGlow { get { return false; } }
        protected override Size MinimumDesignSize { get { return new Size(800, 500); } }
        private StartupAttempt activeStartupAttempt;
        private bool lastStartupCleanupFailed;
        internal Func<StartupAttempt, Task<StartupPreflightResult>> StartupPreflightOverride;
        internal Action<StartupAttempt, StartupPreflightResult, bool, int> StartupLaunchOverride;
        internal Func<StartupAttempt, Task<ServerState>> StartupFetchStateOverride;
        internal Action<StartupAttempt> StartupReadyRaceHook;
        internal Func<StartupAttempt, bool> StartupProcessCleanupOverride;
        internal Action<StartupFailure> StartupFailureHook;
        internal Func<string, bool> SwitchConfirmOverride;
        internal static Func<CancellationToken, LauncherReleaseInfo> LauncherUpdateFetchOverride;
        private readonly ContextChip contextChip;
        private readonly B3ModelButton modelButton;
        private readonly B3QuantBadge quantChip;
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
        private WebUiLocalProxy webUiProxy;
        private readonly object webUiProxyGate = new object();
        private OnDemandProxy onDemandProxy;
        private readonly object onDemandProxyGate = new object();
        private EngineProcessJob proxyEngineJob;
        private bool onDemandWakeEnabled;
        private int engineInternalPort;
        private bool autoWakeInProgress;
        private string lastWakeFailureMessage;
        private LanCompanionService lanCompanion;
        private readonly object lanCompanionGate = new object();
        private bool lanPairPromptOpen;
        private Func<string> openBrowserUrlHandler;
        private string selectedModelAlias;
        private int autoStopMinutes;
        private int autoStopSeconds;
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
        // B3-IV single-window page host and navigation stack.
        private readonly List<Control> overviewControls = new List<Control>();
        private readonly HashSet<Control> overviewHiddenForPage = new HashSet<Control>();
        private readonly Dictionary<string, PageBranch> pageBranches = new Dictionary<string, PageBranch>();
        private Panel pageHost;
        private Panel pageHeaderPanel;
        private FlatButton pageBackButton;
        private FlatButton pageStatusButton;
        private Label pageTitleLabel;
        private string activeBranchKey = "";
        private PageEntry activePageEntry;
        private int transientPageSerial;
        private int navigationRevision;
        private int pageShellLeft;
        private int pageShellWidth;
        private int pageShellHeight;
        private bool pageShellBoundsValid;
        private bool pageBackArrowVisible = true;
        private bool pageShellReady;
        internal const int DefaultWindowClientWidth = 800;
        internal const int DefaultWindowClientHeight = 548;
        private bool startMaximized;
        private int lastNormalClientWidth = DefaultWindowClientWidth;
        private int lastNormalClientHeight = DefaultWindowClientHeight;
        private bool windowSizeDirty;
        private bool lastWindowMaximized;
        private System.Windows.Forms.Timer windowSizeSaveTimer;

        private sealed class PageEntry
        {
            internal B3PageControl Page;
            internal string Title;
            internal string Route;
            internal bool Modal;
            internal bool Closed;
            internal bool Loaded;
            internal bool Shown;
            internal Control LastFocused;
            internal B3NavButton HighlightButton;
        }

        private sealed class PageBranch
        {
            internal string Key;
            internal readonly List<PageEntry> Stack = new List<PageEntry>();
            internal B3NavButton HighlightButton;
            internal bool Transient;
        }
        protected override bool UseNativeOpenTransition { get { return false; } }
        internal static Func<Task> StartupRefreshOverride;
        internal static Func<Task> AutoStopActionOverride;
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

        protected override Color WindowCaptionBackColor { get { return DashboardPalette.WorkspaceBack; } }
        protected override Color WindowCaptionTextColor { get { return DashboardPalette.Ink; } }
        protected override Color WindowCaptionBorderColor { get { return DashboardPalette.Line; } }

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

        public ControlForm()
        {
            UiSyncContext.Ensure();
            launcherDir = LauncherStorage.LauncherDirectory;
            prefsPath = LauncherStorage.PrefsWritePath;
            pathsPath = LauncherStorage.PathsWritePath;
            root = ResolveBasaltRoot();
            LoadPreferences();
            LoadAutoStopPreference();
            openBrowserUrlHandler = BuildWebUiUrl;
            Program.OpenBrowserUrlProvider = openBrowserUrlHandler;
            Text = "Basalt 控制台";
#if BASALT_GPU_SIMULATION
            Text = "Basalt 控制台 · GPU 模拟测试";
#endif
            ClientSize = new Size(DefaultWindowClientWidth, DefaultWindowClientHeight);
            ApplySavedWindowSize();
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = true;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = B3Fonts.TextPx(12.5f, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            logoBox = new PictureBox();
            logoBox.Name = "logoBox";
            logoBox.Location = new Point(20, 22);
            logoBox.Size = new Size(29, 29);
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
            titleLabel.Name = "titleLabel";
            titleLabel.AutoSize = false;
            titleLabel.Location = new Point(58, 20);
            titleLabel.Size = new Size(92, 32);
            titleLabel.Font = B3Fonts.NumericPx(21f, FontStyle.Bold);
            titleLabel.ForeColor = DashboardPalette.Ink;
            titleLabel.BackColor = Color.Transparent;
            titleLabel.TextAlign = ContentAlignment.MiddleLeft;
            titleLabel.Text = "Basalt";
            Controls.Add(titleLabel);

            // B3-III sidebar collapse toggle: independent 32x32 hit target at
            // the top-left corner, reachable by Tab, Enter/Space toggles once.
            sidebarToggle = new B3SidebarToggle();
            sidebarToggle.Name = "sidebarToggle";
            sidebarToggle.Location = new Point(12, 20);
            sidebarToggle.Size = new Size(32, 32);
            sidebarToggle.Expanded = true;
            sidebarToggle.AccessibleName = UiLanguage.T("收起侧栏", "Collapse sidebar");
            sidebarToggle.AccessibleDescription = sidebarToggle.AccessibleName;
            sidebarToggle.Click += delegate { SetSidebarCollapsed(!sidebarCollapsed); };
            Controls.Add(sidebarToggle);

            historyTip = B3Visuals.CreateToolTip();

            overviewButton = new B3NavButton();
            overviewButton.Name = "overviewButton";
            overviewButton.Icon = B3Icon.Grid;
            overviewButton.Selected = true;
            overviewButton.Location = new Point(11, 71);
            overviewButton.Size = new Size(128, 34);
            overviewButton.Text = UiLanguage.T("服务概览", "Overview");
            overviewButton.AccessibleName = overviewButton.Text;
            overviewButton.Click += delegate { NavigateToOverview(); };
            Controls.Add(overviewButton);

            historyButton = new B3NavButton();
            historyButton.Name = "historyButton";
            historyButton.Icon = B3Icon.Clock;
            historyButton.Location = new Point(11, 109);
            historyButton.Size = new Size(128, 34);
            historyButton.Text = UiLanguage.T("运行记录", "Run history");
            historyButton.AccessibleName = historyButton.Text;
            historyButton.Click += delegate { OpenRunHistoryPage(); };
            historyTip.SetToolTip(historyButton, UiLanguage.T("查看最近运行记录", "View recent run history"));
            Controls.Add(historyButton);

            modelLibraryButton = new B3NavButton();
            modelLibraryButton.Name = "modelLibraryButton";
            modelLibraryButton.Icon = B3Icon.Layers;
            modelLibraryButton.Location = new Point(11, 147);
            modelLibraryButton.Size = new Size(128, 34);
            modelLibraryButton.Text = UiLanguage.T("模型库", "Models");
            modelLibraryButton.AccessibleName = modelLibraryButton.Text;
            modelLibraryButton.Click += delegate { OpenModelLibraryPage(); };
            historyTip.SetToolTip(modelLibraryButton, UiLanguage.T("已安装与可下载模型", "Installed and downloadable models"));
            Controls.Add(modelLibraryButton);

            gpuButton = new B3NavButton();
            gpuButton.Name = "gpuButton";
            gpuButton.Icon = B3Icon.Gpu;
            gpuButton.Location = new Point(11, 189);
            gpuButton.Size = new Size(128, 34);
            gpuButton.Text = UiLanguage.T("多卡配置", "Multi-GPU");
            gpuButton.AccessibleName = gpuButton.Text;
            gpuButton.Click += async delegate { await ShowGpuConfigAsync(); };
            Controls.Add(gpuButton);

            agentButton = new B3NavButton();
            agentButton.Name = "agentButton";
            agentButton.Icon = B3Icon.Bot;
            agentButton.Location = new Point(11, 227);
            agentButton.Size = new Size(128, 34);
            agentButton.Text = UiLanguage.T("Agent 配置", "Agents");
            agentButton.AccessibleName = agentButton.Text;
            agentButton.Click += async delegate { await ShowAgentConfigAsync(); };
            Controls.Add(agentButton);

            lanShareButton = new B3NavButton();
            lanShareButton.Name = "lanShareButton";
            lanShareButton.Icon = B3Icon.Lan;
            lanShareButton.Location = new Point(11, 265);
            lanShareButton.Size = new Size(128, 34);
            lanShareButton.Text = UiLanguage.T("局域网共享", "LAN sharing");
            lanShareButton.AccessibleName = lanShareButton.Text;
            lanShareButton.Click += async delegate { await ShowLanShareDialogAsync(); };
            Controls.Add(lanShareButton);

            tuningButton = new B3NavButton();
            tuningButton.Name = "tuningButton";
            tuningButton.Icon = B3Icon.Cpu;
            tuningButton.Location = new Point(11, 303);
            tuningButton.Size = new Size(128, 34);
            tuningButton.Text = UiLanguage.T("性能调优", "Tuning");
            tuningButton.AccessibleName = tuningButton.Text;
            tuningButton.Click += async delegate { await ShowEngineTuningPageAsync(); };
            historyTip.SetToolTip(tuningButton, UiLanguage.T("调整模型显存与推理性能参数", "Tune VRAM and inference performance"));
            Controls.Add(tuningButton);

            // B3-IV: auto-stop moved into Settings; keep the control detached
            // so legacy diagnostic helpers do not need a second sidebar row.
            autoStopButton = new B3NavButton();
            autoStopButton.Name = "autoStopButton";
            autoStopButton.Icon = B3Icon.Timer;
            autoStopButton.Text = UiLanguage.T("自动停止", "Auto-stop");
            autoStopButton.Visible = false;
            autoStopButton.Enabled = false;
            autoStopButton.TabStop = false;

            setupButton = new B3NavButton();
            setupButton.Name = "setupButton";
            setupButton.Icon = B3Icon.Setting;
            setupButton.Location = new Point(11, 345);
            setupButton.Size = new Size(128, 34);
            setupButton.Text = UiLanguage.T("配置向导", "Setup wizard");
            setupButton.AccessibleName = setupButton.Text;
            setupButton.Click += async delegate { await ShowSetupWizardAsync(); };
            Controls.Add(setupButton);

            settingsButton = new B3NavButton();
            settingsButton.Name = "settingsButton";
            settingsButton.Icon = B3Icon.Gear;
            settingsButton.Location = new Point(11, 383);
            settingsButton.Size = new Size(128, 34);
            settingsButton.Text = UiLanguage.T("设置", "Settings");
            settingsButton.AccessibleName = settingsButton.Text;
            settingsButton.Click += delegate { ShowSettingsDialog(); };
            Controls.Add(settingsButton);

            launcherUpdateButton = new B3VersionButton();
            launcherUpdateButton.Name = "launcherUpdateButton";
            launcherUpdateButton.LeftLabel = UiLanguage.T("控制台", "Console");
            launcherUpdateButton.Location = new Point(11, 442);
            launcherUpdateButton.Size = new Size(128, 21);
            launcherUpdateButton.Text = LauncherUpdateLabel();
            launcherUpdateButton.Click += async delegate { await OnLauncherUpdateButtonClickAsync(); };
            launcherUpdateButton.Visible = true;
            launcherUpdateButton.TabStop = true;
            Controls.Add(launcherUpdateButton);

            updateButton = new B3VersionButton();
            updateButton.Name = "updateButton";
            updateButton.LeftLabel = UiLanguage.T("引擎", "Engine");
            updateButton.Location = new Point(11, 467);
            updateButton.Size = new Size(128, 21);
            updateButton.Text = BasaltVersionLabel();
            updateButton.Click += async delegate { await OnUpdateButtonClickAsync(); };
            updateButton.Visible = true;
            updateButton.TabStop = true;
            Controls.Add(updateButton);

            modelButton = new B3ModelButton();
            modelButton.Name = "modelButton";
            modelButton.Location = new Point(172, 16);
            modelButton.Size = new Size(182, 28);
            modelButton.Text = "";
            modelButton.Click += delegate { ShowModelSwitchMenu(modelButton); };
            Controls.Add(modelButton);

            quantChip = new B3QuantBadge();
            quantChip.Name = "quantChip";
            quantChip.Location = new Point(362, 20);
            quantChip.Size = new Size(46, 19);
            quantChip.Visible = false;
            Controls.Add(quantChip);

            launcherUpdateNotice = new B3UpdatePill();
            launcherUpdateNotice.Name = "launcherUpdateNotice";
            launcherUpdateNotice.Location = new Point(420, 20);
            launcherUpdateNotice.Size = new Size(112, 26);
            launcherUpdateNotice.Visible = false;
            launcherUpdateNotice.Click += OnUpdateNoticeClicked;
            Controls.Add(launcherUpdateNotice);

            statusDot = new StatusDot();
            statusDot.Name = "statusDot";
            statusDot.B3Style = true;
            statusDot.Location = new Point(172, 54);
            statusDot.Size = new Size(10, 10);
            statusDot.DotColor = DashboardPalette.Muted;
            Controls.Add(statusDot);

            statusLabel = new Label();
            statusLabel.Name = "statusLabel";
            statusLabel.AutoSize = false;
            statusLabel.Location = new Point(188, 49);
            statusLabel.Size = new Size(76, 20);
            statusLabel.Font = B3Fonts.TextPx(12f, FontStyle.Bold);
            statusLabel.ForeColor = DashboardPalette.Muted;
            statusLabel.BackColor = Color.Transparent;
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            statusLabel.UseMnemonic = false;
            statusLabel.Text = UiLanguage.T("正在检查", "Checking");
            Controls.Add(statusLabel);

            modeLabel = new Label();
            modeLabel.Name = "modeLabel";
            modeLabel.AutoSize = false;
            modeLabel.Location = new Point(280, 49);
            modeLabel.Size = new Size(64, 20);
            modeLabel.Font = B3Fonts.TextPx(11.5f, FontStyle.Regular);
            modeLabel.ForeColor = DashboardPalette.Muted;
            modeLabel.BackColor = Color.Transparent;
            modeLabel.TextAlign = ContentAlignment.MiddleLeft;
            modeLabel.UseMnemonic = false;
            modeLabel.Text = UiLanguage.T("本地推理", "Local inference");
            modeLabel.Visible = false;
            Controls.Add(modeLabel);

            contextChip = new ContextChip();
            contextChip.Name = "contextChip";
            contextChip.B3Style = true;
            contextChip.Location = new Point(360, 49);
            contextChip.Size = new Size(132, 20);
            contextChip.Text = Contexts[selectedContext].Label;
            contextChip.Cursor = Cursors.Hand;
            contextChip.Click += delegate { ShowContextMenu(); };
            Controls.Add(contextChip);

            startButton = MakeButton(UiLanguage.T("启动服务", "Start service"), 657, 24, 122, Color.Empty, Color.Empty);
            startButton.Name = "startButton";
            startButton.Height = 34;
            startButton.B3Variant = B3ButtonVariant.Primary;
            startButton.B3VectorIcon = B3Icon.Play;
            startButton.Click += async delegate { await ToggleServiceAsync(); };
            Controls.Add(startButton);

            mainCard = new CardPanel();
            mainCard.Name = "mainCard";
            mainCard.B3Style = true;
            mainCard.Radius = 9;
            mainCard.Paint += PaintSpeedDivider;
            mainCard.Location = new Point(172, 82);
            mainCard.Size = new Size(607, 167);
            Controls.Add(mainCard);

            phaseReadout = new PhaseReadout();
            phaseReadout.Name = "phaseReadout";
            phaseReadout.B3Style = true;
            phaseReadout.Location = new Point(0, 16);
            phaseReadout.Size = new Size(607, 62);
            mainCard.Controls.Add(phaseReadout);

            speedTrend = new SpeedTrendPanel();
            speedTrend.Name = "speedTrend";
            speedTrend.B3Style = true;
            speedTrend.Location = new Point(0, 82);
            speedTrend.Size = new Size(607, 56);
            mainCard.Controls.Add(speedTrend);

            detailLabel = new Label();
            detailLabel.Name = "detailLabel";
            detailLabel.AutoSize = false;
            detailLabel.AutoEllipsis = true;
            detailLabel.Location = new Point(18, 143);
            detailLabel.Size = new Size(268, 16);
            detailLabel.Font = B3Fonts.TextPx(11f, FontStyle.Regular);
            detailLabel.ForeColor = DashboardPalette.Muted;
            detailLabel.BackColor = Color.Transparent;
            detailLabel.UseMnemonic = false;
            detailLabel.Text = "正在读取 " + ServerEndpoint.Port + " 状态…";
            mainCard.Controls.Add(detailLabel);

            prefillNoteLabel = new Label();
            prefillNoteLabel.Name = "prefillNoteLabel";
            prefillNoteLabel.AutoSize = false;
            prefillNoteLabel.AutoEllipsis = true;
            prefillNoteLabel.Location = new Point(321, 143);
            prefillNoteLabel.Size = new Size(268, 16);
            prefillNoteLabel.Font = B3Fonts.TextPx(11f, FontStyle.Regular);
            prefillNoteLabel.ForeColor = DashboardPalette.Muted;
            prefillNoteLabel.BackColor = Color.Transparent;
            prefillNoteLabel.TextAlign = ContentAlignment.MiddleLeft;
            prefillNoteLabel.UseMnemonic = false;
            prefillNoteLabel.Text = "";
            mainCard.Controls.Add(prefillNoteLabel);

            startupStage = new Label {
                Name = "startupStage",
                Bounds = new Rectangle(24, 38, 440, 30), Visible = false, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent,
                ForeColor = DashboardPalette.Ink, UseMnemonic = false,
                Font = B3Fonts.TextPx(17f, FontStyle.Bold)
            };
            startupPercent = new Label {
                Name = "startupPercent",
                Bounds = new Rectangle(495, 38, 88, 30), Visible = false,
                TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent,
                ForeColor = DashboardPalette.Accent,
                Font = B3Fonts.TextPx(14f, FontStyle.Bold)
            };
            startupElapsed = new Label {
                Name = "startupElapsed",
                Bounds = new Rectangle(470, 14, 116, 24), Visible = false,
                TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent,
                ForeColor = DashboardPalette.Muted, UseMnemonic = false,
                Font = B3Fonts.NumericPx(12f, FontStyle.Regular),
                Text = ""
            };
            startupFeedback = new Label {
                Name = "startupFeedback",
                Bounds = new Rectangle(24, 148, 480, 22), Visible = false,
                AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.Transparent, ForeColor = DashboardPalette.Muted,
                UseMnemonic = false,
                Font = B3Fonts.TextPx(11.5f, FontStyle.Regular),
                Text = ""
            };
            startupMilestones = new StartupMilestoneBar();
            startupMilestones.Name = "startupMilestones";
            startupMilestones.Bounds = new Rectangle(24, 106, 559, 24);
            startupMilestones.Visible = false;
            startupLogLink = new LinkLabel();
            startupLogLink.Name = "startupLogLink";
            startupLogLink.AutoSize = false;
            startupLogLink.TextAlign = ContentAlignment.MiddleRight;
            startupLogLink.BackColor = Color.Transparent;
            startupLogLink.LinkBehavior = LinkBehavior.HoverUnderline;
            startupLogLink.UseMnemonic = false;
            startupLogLink.Visible = false;
            startupLogLink.TabStop = false;
            startupLogLink.Font = B3Fonts.TextPx(11.5f, FontStyle.Regular);
            startupLogLink.Text = UiLanguage.T("查看日志", "View log");
            startupLogLink.Click += delegate { OpenRunLog(this); };
            startupProgress = new StartupProgressBar();
            startupProgress.Name = "startupProgress";
            startupProgress.B3Style = true;
            startupProgress.Location = new Point(24, 84);
            startupProgress.Size = new Size(470, 16);
            startupProgress.Visible = false;
            startupSubtitle = new Label {
                Name = "startupSubtitle",
                Bounds = new Rectangle(24, 102, 559, 20), Visible = false, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent,
                ForeColor = DashboardPalette.Muted, UseMnemonic = false,
                Font = B3Fonts.TextPx(11.5f, FontStyle.Regular),
                Text = ""
            };
            mainCard.Controls.Add(startupStage);
            mainCard.Controls.Add(startupPercent);
            mainCard.Controls.Add(startupElapsed);
            mainCard.Controls.Add(startupProgress);
            mainCard.Controls.Add(startupSubtitle);
            mainCard.Controls.Add(startupMilestones);
            mainCard.Controls.Add(startupFeedback);

            resourcesTitleLabel = new Label();
            resourcesTitleLabel.Name = "resourcesTitleLabel";
            resourcesTitleLabel.AutoSize = false;
            resourcesTitleLabel.Location = new Point(172, 249);
            resourcesTitleLabel.Size = new Size(180, 40);
            resourcesTitleLabel.Font = B3Fonts.TextPx(14f, FontStyle.Bold);
            resourcesTitleLabel.ForeColor = DashboardPalette.Ink;
            resourcesTitleLabel.BackColor = Color.Transparent;
            resourcesTitleLabel.TextAlign = ContentAlignment.MiddleLeft;
            resourcesTitleLabel.Text = UiLanguage.T("资源监控", "Resources");
            Controls.Add(resourcesTitleLabel);

            deviceSummaryLabel = new Label();
            deviceSummaryLabel.Name = "deviceSummaryLabel";
            deviceSummaryLabel.AutoSize = false;
            deviceSummaryLabel.AutoEllipsis = true;
            deviceSummaryLabel.Location = new Point(360, 249);
            deviceSummaryLabel.Size = new Size(419, 40);
            deviceSummaryLabel.Font = B3Fonts.NumericPx(11.5f, FontStyle.Regular);
            deviceSummaryLabel.ForeColor = DashboardPalette.Muted;
            deviceSummaryLabel.BackColor = Color.Transparent;
            deviceSummaryLabel.TextAlign = ContentAlignment.MiddleRight;
            deviceSummaryLabel.UseMnemonic = false;
            deviceSummaryLabel.Text = "";
            deviceSummaryLabel.Click += delegate
            {
                if (dualGpuView && gpuMonitor != null && gpuMonitor.CardCount > 2)
                {
                    gpuMonitor.SelectNextCard();
                    UpdateDeviceSummary();
                }
            };
            Controls.Add(deviceSummaryLabel);

            resourcesCard = new CardPanel();
            resourcesCard.Name = "resourcesCard";
            resourcesCard.B3Style = true;
            resourcesCard.Radius = 9;
            resourcesCard.Paint += PaintMetricDividers;
            resourcesCard.Location = new Point(172, 289);
            resourcesCard.Size = new Size(607, 158);
            Controls.Add(resourcesCard);

            cpuMetric = new MetricTile(UiLanguage.T("CPU 占用", "CPU"), "CPU");
            cpuMetric.B3Style = true;
            cpuMetric.Icon = B3Icon.Cpu;
            cpuMetric.ShowRatio = false;
            cpuMetric.ShowSparkline = true;
            cpuMetric.SparkMax = 100;
            cpuMetric.SparkFixedScale = true;
            resourcesCard.Controls.Add(cpuMetric);

            gpuMetric = new MetricTile(UiLanguage.T("GPU 占用", "GPU"), "GPU");
            gpuMetric.B3Style = true;
            gpuMetric.Icon = B3Icon.Gpu;
            gpuMetric.ShowRatio = false;
            gpuMetric.ShowSparkline = true;
            gpuMetric.SparkMax = 100;
            gpuMetric.SparkFixedScale = true;
            resourcesCard.Controls.Add(gpuMetric);

            gpuTempMetric = new MetricTile(UiLanguage.T("GPU 温度", "GPU Temp"), "GPU TEMP");
            gpuTempMetric.B3Style = true;
            gpuTempMetric.Icon = B3Icon.Temp;
            gpuTempMetric.ShowRatio = false;
            gpuTempMetric.ShowSparkline = true;
            gpuTempMetric.SparkMax = 100;
            resourcesCard.Controls.Add(gpuTempMetric);

            gpuPowerMetric = new MetricTile(UiLanguage.T("GPU 功耗", "GPU Power"), "GPU POWER");
            gpuPowerMetric.B3Style = true;
            gpuPowerMetric.Icon = B3Icon.Power;
            gpuPowerMetric.ShowRatio = false;
            gpuPowerMetric.ShowSparkline = true;
            gpuPowerMetric.SparkMax = 300;
            resourcesCard.Controls.Add(gpuPowerMetric);

            ramMetric = new MetricTile(UiLanguage.T("内存", "RAM"), "RAM");
            ramMetric.B3Style = true;
            ramMetric.Icon = B3Icon.Ram;
            resourcesCard.Controls.Add(ramMetric);

            vramMetric = new MetricTile(UiLanguage.T("显存", "VRAM"), "VRAM");
            vramMetric.B3Style = true;
            vramMetric.Icon = B3Icon.Layers;
            resourcesCard.Controls.Add(vramMetric);

            backgroundMetric = new MetricTile(UiLanguage.T("上下文占用", "Context used"), "CONTEXT USED");
            backgroundMetric.B3Style = true;
            backgroundMetric.Icon = B3Icon.Context;
            resourcesCard.Controls.Add(backgroundMetric);

            expertMetric = new MetricTile(UiLanguage.T("专家", "Experts"), "EXPERTS");
            expertMetric.B3Style = true;
            expertMetric.Icon = B3Icon.Grid;
            resourcesCard.Controls.Add(expertMetric);

            gpuMonitor = new GpuMonitorTile();
            gpuMonitor.Name = "gpuMonitor";
            gpuMonitor.Visible = false;
            gpuMonitor.SelectionChanged += delegate { UpdateDeviceSummary(); };
            resourcesCard.Controls.Add(gpuMonitor);

            addressLabel = new B3AddressButton();
            addressLabel.Name = "addressLabel";
            addressLabel.Location = new Point(172, 460);
            addressLabel.Size = new Size(182, 26);
            addressLabel.Text = ServerEndpoint.ApiBaseUrl;
            addressLabel.Click += delegate
            {
                try
                {
                    Clipboard.SetText(ServerEndpoint.ApiBaseUrl);
                    footerLabel.ForeColor = DashboardPalette.Muted;
                    footerLabel.Text = UiLanguage.T("已复制 API 地址", "API URL copied");
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    footerLabel.ForeColor = DashboardPalette.Red;
                    footerLabel.Text = UiLanguage.T("无法复制 API 地址", "Could not copy the API URL");
                }
            };
            Controls.Add(addressLabel);

            footerLabel = new Label();
            footerLabel.Name = "footerLabel";
            footerLabel.AutoSize = false;
            footerLabel.AutoEllipsis = false;
            footerLabel.Location = new Point(364, 455);
            footerLabel.Size = new Size(277, 36);
            footerLabel.Font = B3Fonts.TextPx(11f, FontStyle.Regular);
            footerLabel.ForeColor = DashboardPalette.Muted;
            footerLabel.BackColor = Color.Transparent;
            footerLabel.TextAlign = ContentAlignment.MiddleLeft;
            footerLabel.UseMnemonic = false;
            footerLabel.Text = "";
            Controls.Add(footerLabel);

            openButton = MakeButton(UiLanguage.T("打开 Web UI", "Open Web UI"), 651, 456, 128, Color.Empty, Color.Empty);
            openButton.Name = "openButton";
            openButton.Height = 34;
            openButton.B3Variant = B3ButtonVariant.Primary;
            openButton.B3VectorIcon = B3Icon.Globe;
            openButton.Click += delegate { Program.OpenBrowser(); };
            Controls.Add(openButton);

            footerTip = B3Visuals.CreateToolTip();
            UpdateStaticToolTips();
            footerLabel.TextChanged += delegate
            {
                footerExpiresUtc = DateTime.UtcNow.AddSeconds(8);
                footerTip.SetToolTip(footerLabel, footerLabel.Text);
            };

            UpdateLanShareButton();
            UpdateAutoStopButton();
            RefreshModelHeaderText();

            // §9.1 Tab order: sidebar collapse toggle -> model -> context -> start -> gpuMonitor -> address -> openWeb -> sidebar top-to-bottom.
            // Hidden sidebar rows drop out of the tab order automatically (Visible/TabStop false).
            sidebarToggle.TabIndex = 0;
            modelButton.TabIndex = 1;
            contextChip.TabIndex = 2;
            startButton.TabIndex = 3;
            gpuMonitor.TabIndex = 4;
            addressLabel.TabIndex = 5;
            openButton.TabIndex = 6;
            overviewButton.TabIndex = 7;
            historyButton.TabIndex = 8;
            modelLibraryButton.TabIndex = 9;
            gpuButton.TabIndex = 10;
            agentButton.TabIndex = 11;
            lanShareButton.TabIndex = 12;
            tuningButton.TabIndex = 13;
            autoStopButton.TabIndex = 18;
            setupButton.TabIndex = 14;
            settingsButton.TabIndex = 15;
            launcherUpdateButton.TabIndex = 16;
            updateButton.TabIndex = 17;

            pollTimer = new System.Windows.Forms.Timer();
            // Match the web UI's cadence: about one refreshed frame a second.
            // The guard below keeps a slow read from overlapping the next tick.
            pollTimer.Interval = 1000;
            pollTimer.Tick += async delegate
            {
                PollLanPairingPrompt();
                if (initialRefreshComplete && !checkingModels && !IsSetupBlocking && !busy &&
                    DateTime.UtcNow >= nextModelCheckUtc)
                    CheckCatalogOnTimer();
                if (!busy && !refreshing)
                {
                    if (!string.IsNullOrEmpty(footerLabel.Text) && DateTime.UtcNow >= footerExpiresUtc)
                        footerLabel.Text = "";
                    await RefreshAsync(false);
                    await CheckAutoStopAsync();
                    UpdatePageHeaderStatus();
                }
            };
            pollTimer.Start();
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (allowImmediateClose)
                {
                    TrackWindowStateForSave();
                    CaptureNormalWindowSize();
                    SaveWindowSizePreference();
                    DisposeAllPages();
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
                    footerLabel.ForeColor = DashboardPalette.Warning;
                    return;
                }
                // Do not dispose the form while an async start/stop or update
                // is still using its controls and child process handle.
                if (busy)
                {
                    e.Cancel = true;
                    return;
                }
                if (activePageEntry != null && activePageEntry.Page != null &&
                    !activePageEntry.Page.CanLeavePage())
                {
                    e.Cancel = true;
                    return;
                }
                // In on-demand proxy mode, the engine runs on an internal
                // loopback port behind this console's public listener. Closing
                // the console stops the proxy, so confirm and clean up the
                // internal engine instead of leaving an unreachable process
                // holding VRAM.
                if (IsOnDemandProxyActive() && running && engineInternalPort > 0)
                {
                    DialogResult confirmExit = UiPrompt.Show(this,
                        UiLanguage.T(
                            "当前处于“请求自动唤醒”模式，关闭控制台将同时停止端口代理和后台模型进程以释放显存。\n\n如需保持后台休眠待命，请在设置中选择“关闭主窗口时：最小化到托盘”。确定退出吗？",
                            "Wake-on-request is active. Closing the console will stop both the port proxy and the background engine to free VRAM.\n\nTo stay on standby in the background, choose \"Minimize to tray\" in Settings. Exit now?"),
                        UiLanguage.T("关闭控制台", "Close console"),
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2);
                    if (confirmExit != DialogResult.Yes)
                    {
                        e.Cancel = true;
                        return;
                    }
                    StopOnDemandProxy();
                    StopInternalEngineOnExit();
                }
                else if (IsOnDemandProxyActive())
                {
                    StopOnDemandProxy();
                }
                InvalidateEngineRecoveryContext();
            };

            TrayHost.CanPromptCloseChoice = delegate
            {
                return !busy && !updateInProgress && !launcherUpdateInProgress;
            };
            TrayHost.ServiceActionProvider = BuildTrayServiceAction;
            UpdateContextSelection();
            ApplyB3Theme();
            ApplyLanguage();
            SetInitializingState();
            InitializePageShell();
            // Prime GetSystemTimes baseline so the very first telemetry poll
            // populates CPU % together with RAM and GPU instead of lagging one poll.
            if (startupPrefetchTask == null) ReadLocalCpuPercent();
            Shown += async delegate
            {
                lastWindowMaximized = WindowState == FormWindowState.Maximized;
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

        private void ApplySavedWindowSize()
        {
            int width = 0, height = 0;
            string rawW = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, "window_client_width");
            string rawH = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, "window_client_height");
            int.TryParse(rawW, out width);
            int.TryParse(rawH, out height);
            if (width >= 800 && width <= 4096 && height >= 500 && height <= 3000)
            {
                ClientSize = new Size(width, height);
                lastNormalClientWidth = width;
                lastNormalClientHeight = height;
            }
            else
            {
                lastNormalClientWidth = DefaultWindowClientWidth;
                lastNormalClientHeight = DefaultWindowClientHeight;
            }
            string rawMax = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, "window_start_maximized");
            startMaximized = rawMax == "1" || rawMax.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        private void CaptureNormalWindowSize()
        {
            if (WindowState != FormWindowState.Normal || !IsHandleCreated) return;
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            float scale = Math.Max(0.5f, EffectiveScale);
            int logicalW = (int)Math.Round(ClientSize.Width / scale);
            int logicalH = (int)Math.Round(ClientSize.Height / scale);
            if (logicalW < 800 || logicalH < 500) return;
            logicalW = Math.Min(logicalW, 4096);
            logicalH = Math.Min(logicalH, 3000);
            if (logicalW == lastNormalClientWidth && logicalH == lastNormalClientHeight) return;
            lastNormalClientWidth = logicalW;
            lastNormalClientHeight = logicalH;
            windowSizeDirty = true;
        }

        private void TrackWindowStateForSave()
        {
            if (!HasBeenShown || IsDisposed || WindowState == FormWindowState.Minimized) return;
            bool maximized = WindowState == FormWindowState.Maximized;
            if (maximized != lastWindowMaximized)
            {
                lastWindowMaximized = maximized;
                windowSizeDirty = true;
            }
            if (!maximized) CaptureNormalWindowSize();
        }

        private void ScheduleWindowSizeSave()
        {
            if (!HasBeenShown || IsDisposed || windowSizeSaveTimer == null) return;
            windowSizeSaveTimer.Stop();
            windowSizeSaveTimer.Start();
        }

        private void SaveWindowSizePreference()
        {
            if (windowSizeSaveTimer != null) windowSizeSaveTimer.Stop();
            if (!windowSizeDirty) return;
            windowSizeDirty = false;
            try
            {
                var values = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("window_client_width",
                        lastNormalClientWidth.ToString(CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, string>("window_client_height",
                        lastNormalClientHeight.ToString(CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, string>("window_start_maximized",
                        lastWindowMaximized ? "1" : "0")
                };
                LauncherStorage.UpdateValues(prefsPath, values);
            }
            catch
            {
            }
        }

        private void ConstrainWindowToWorkingArea()
        {
            if (!IsHandleCreated) return;
            Rectangle working = Screen.FromPoint(new Point(Cursor.Position.X, Cursor.Position.Y)).WorkingArea;
            Size outer = Size;
            Size border = Size - ClientSize;
            int maxClientW = Math.Max(1, working.Width - border.Width);
            int maxClientH = Math.Max(1, working.Height - border.Height);
            if (ClientSize.Width > maxClientW || ClientSize.Height > maxClientH)
            {
                ClientSize = new Size(Math.Min(ClientSize.Width, maxClientW),
                    Math.Min(ClientSize.Height, maxClientH));
                if (WindowState == FormWindowState.Normal)
                {
                    lastNormalClientWidth = (int)Math.Round(ClientSize.Width / Math.Max(0.5f, EffectiveScale));
                    lastNormalClientHeight = (int)Math.Round(ClientSize.Height / Math.Max(0.5f, EffectiveScale));
                }
            }
            if (WindowState == FormWindowState.Normal)
            {
                Rectangle bounds = Bounds;
                int x = Math.Max(working.Left, Math.Min(bounds.Left, working.Right - bounds.Width));
                int y = Math.Max(working.Top, Math.Min(bounds.Top, working.Bottom - bounds.Height));
                if (x != bounds.Left || y != bounds.Top) Location = new Point(x, y);
            }
        }

        internal bool CanHostPages { get { return pageShellReady && !IsDisposed && !Disposing; } }

        internal int BackdropSidebarWidth
        {
            get { return sidebarLayoutInitialized ? currentSideW : Px(165); }
        }

        internal float BackdropScale
        {
            get { return EffectiveScale; }
        }

        private void InitializePageShell()
        {
            ActiveInstance = this;
            pageHeaderPanel = new B3BackdropPanel();
            pageHeaderPanel.Name = "pageHeaderPanel";
            pageHeaderPanel.BackColor = DashboardPalette.WorkspaceBack;
            pageHeaderPanel.Visible = false;

            pageBackButton = new FlatButton();
            pageBackButton.Name = "pageBackButton";
            pageBackButton.Text = "";
            pageBackButton.B3VectorIcon = B3Icon.Back;
            pageBackButton.B3Variant = B3ButtonVariant.Ghost;
            pageBackButton.Font = B3Fonts.TextPx(15f, FontStyle.Bold);
            pageBackButton.AccessibleName = UiLanguage.T("返回", "Back");
            pageBackButton.Click += delegate { RequestActivePageBack(); };
            pageHeaderPanel.Controls.Add(pageBackButton);

            pageTitleLabel = new Label();
            pageTitleLabel.Name = "pageTitleLabel";
            pageTitleLabel.AutoSize = false;
            pageTitleLabel.BackColor = Color.Transparent;
            pageTitleLabel.ForeColor = DashboardPalette.Ink;
            pageTitleLabel.Font = B3Fonts.TextPx(19f, FontStyle.Bold);
            pageTitleLabel.TextAlign = ContentAlignment.MiddleLeft;
            pageTitleLabel.UseMnemonic = false;
            pageTitleLabel.AutoEllipsis = true;
            pageHeaderPanel.Controls.Add(pageTitleLabel);

            pageStatusButton = new FlatButton();
            pageStatusButton.Name = "pageStatusButton";
            pageStatusButton.B3Variant = B3ButtonVariant.Ghost;
            pageStatusButton.B3VectorIcon = B3Icon.Monitor;
            pageStatusButton.Font = B3Fonts.TextPx(12.5f, FontStyle.Regular);
            pageStatusButton.Text = UiLanguage.T("服务已停止", "Service stopped");
            pageStatusButton.AccessibleName = UiLanguage.T("返回服务概览", "Back to overview");
            pageStatusButton.Click += delegate { NavigateToOverview(); };
            pageHeaderPanel.Controls.Add(pageStatusButton);

            pageHost = new B3BackdropPanel();
            pageHost.Name = "pageHost";
            pageHost.BackColor = DashboardPalette.WorkspaceBack;
            pageHost.Visible = false;

            Controls.Add(pageHost);
            Controls.Add(pageHeaderPanel);
            pageHeaderPanel.BringToFront();

            foreach (Control child in Controls)
            {
                if (child == null || IsSidebarControl(child) || child == pageHost || child == pageHeaderPanel)
                    continue;
                overviewControls.Add(child);
            }
            pageShellReady = true;

            windowSizeSaveTimer = new System.Windows.Forms.Timer();
            windowSizeSaveTimer.Interval = 450;
            windowSizeSaveTimer.Tick += delegate
            {
                windowSizeSaveTimer.Stop();
                CaptureNormalWindowSize();
                SaveWindowSizePreference();
            };
            ResizeEnd += delegate
            {
                TrackWindowStateForSave();
                if (WindowState == FormWindowState.Normal) CaptureNormalWindowSize();
                ScheduleWindowSizeSave();
            };
            Resize += delegate
            {
                TrackWindowStateForSave();
                if (WindowState == FormWindowState.Maximized || WindowState == FormWindowState.Normal)
                    ScheduleWindowSizeSave();
            };
            Disposed += delegate
            {
                if (windowSizeSaveTimer != null)
                {
                    try { windowSizeSaveTimer.Stop(); windowSizeSaveTimer.Dispose(); } catch { }
                    windowSizeSaveTimer = null;
                }
                if (ActiveInstance == this) ActiveInstance = null;
            };
        }

        private void LayoutPageShell(int left, int contentWidth, int clientHeight)
        {
            if (pageHost == null || pageHeaderPanel == null) return;
            pageShellLeft = left;
            pageShellWidth = contentWidth;
            pageShellHeight = clientHeight;
            pageShellBoundsValid = true;
            int padTop = Px(10);
            int headerH = Px(52);
            pageHeaderPanel.SetBounds(left, padTop, Math.Max(1, contentWidth), headerH);
            pageBackButton.SetBounds(0, Px(8), Px(34), Px(32));
            int statusW = Math.Min(Px(172), Math.Max(Px(96), contentWidth / 3));
            pageStatusButton.SetBounds(Math.Max(0, contentWidth - statusW), Px(8), statusW, Px(32));
            int titleLeft = pageBackArrowVisible ? pageBackButton.Right + Px(8) : 0;
            int titleW = Math.Max(Px(40), pageStatusButton.Left - titleLeft - Px(8));
            pageTitleLabel.SetBounds(titleLeft, Px(6), titleW, Px(36));
            int top = padTop + headerH + Px(2);
            pageHost.SetBounds(left, top, Math.Max(1, contentWidth), Math.Max(Px(80), clientHeight - top - Px(12)));
        }

        private void HideOverviewControls()
        {
            for (int i = 0; i < overviewControls.Count; i++)
            {
                Control c = overviewControls[i];
                if (c == null || c.IsDisposed) continue;
                if (c.Visible)
                {
                    overviewHiddenForPage.Add(c);
                    c.Visible = false;
                }
            }
        }

        private void RestoreOverviewControls()
        {
            foreach (Control c in overviewHiddenForPage)
            {
                if (c == null || c.IsDisposed) continue;
                c.Visible = true;
            }
            overviewHiddenForPage.Clear();
            // Background checks may have completed while the dashboard was hidden.
            RefreshUpdateNotice();
        }

        private void SetSidebarSelected(B3NavButton active)
        {
            B3NavButton[] navs = { overviewButton, historyButton, modelLibraryButton,
                gpuButton, agentButton, lanShareButton, tuningButton, setupButton, settingsButton };
            for (int i = 0; i < navs.Length; i++)
            {
                if (navs[i] == null) continue;
                navs[i].Selected = navs[i] == active;
            }
        }

        private PageBranch ActiveBranch
        {
            get
            {
                PageBranch branch;
                if (!string.IsNullOrEmpty(activeBranchKey) &&
                    pageBranches.TryGetValue(activeBranchKey, out branch)) return branch;
                return null;
            }
        }

        private bool HasActiveModalPage()
        {
            PageBranch branch = ActiveBranch;
            if (branch == null) return false;
            for (int i = branch.Stack.Count - 1; i >= 0; i--)
            {
                PageEntry entry = branch.Stack[i];
                if (entry == null || entry.Closed || entry.Page == null || entry.Page.IsDisposed)
                {
                    branch.Stack.RemoveAt(i);
                    continue;
                }
                // Only a modal page that is actually on screen blocks navigation.
                // A hidden modal entry left over from an interrupted transition
                // must never lock the sidebar.
                if (entry.Modal && entry.Page.Visible &&
                    ReferenceEquals(activePageEntry, entry))
                    return true;
            }
            return false;
        }

        private PageEntry PreparePageEntry(B3PageControl page, string title, string route, bool modal, B3NavButton highlight)
        {
            page.AttachToHost(this, modal);
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            pageHost.Controls.Add(page);
            return new PageEntry
            {
                Page = page,
                Title = string.IsNullOrWhiteSpace(title) ? DescribePageTitle(page) : title,
                Route = route ?? "",
                Modal = modal,
                HighlightButton = highlight
            };
        }

        private static Control FindFocusedDescendant(Control parent)
        {
            if (parent == null) return null;
            if (parent.Focused) return parent;
            for (int i = 0; i < parent.Controls.Count; i++)
            {
                Control found = FindFocusedDescendant(parent.Controls[i]);
                if (found != null) return found;
            }
            return null;
        }

        private void RememberFocus(PageEntry entry)
        {
            if (entry == null || entry.Page == null || entry.Page.IsDisposed) return;
            if (!entry.Page.ContainsFocus) return;
            Control focused = FindFocusedDescendant(entry.Page);
            if (focused != null) entry.LastFocused = focused;
        }

        private void ShowEntry(PageBranch branch, PageEntry entry)
        {
            if (branch == null || entry == null || entry.Closed ||
                entry.Page == null || entry.Page.IsDisposed) return;
            // Freeze the whole shell while the old page hides, the new page is
            // laid out and its lifecycle runs, then reveal one final frame.
            // Without the batch, intermediate visibility/z-order/layout states
            // can reach the compositor as a short jitter on every page switch.
            UiPaint.Batch(this, delegate
            {
                if (activePageEntry != null && !ReferenceEquals(activePageEntry, entry))
                    RememberFocus(activePageEntry);
                for (int i = branch.Stack.Count - 1; i >= 0; i--)
                {
                    PageEntry stale = branch.Stack[i];
                    if (stale == null || stale.Closed || stale.Page == null || stale.Page.IsDisposed)
                        branch.Stack.RemoveAt(i);
                }
                activeBranchKey = branch.Key;
                activePageEntry = entry;
                // Every page hosted in pageHost obeys one visibility rule: only the
                // active entry may be visible, even if another branch left its pages
                // marked Visible=true earlier.
                for (int i = 0; i < pageHost.Controls.Count; i++)
                {
                    Control c = pageHost.Controls[i];
                    if (c is B3PageControl && !c.IsDisposed)
                        c.Visible = ReferenceEquals(c, entry.Page);
                }
                bool showBack = ShouldShowPageBack(branch, entry);
                pageBackArrowVisible = showBack;
                pageHeaderPanel.Visible = true;
                pageHost.Visible = true;
                pageBackButton.Visible = showBack;
                if (pageShellBoundsValid)
                    LayoutPageShell(pageShellLeft, pageShellWidth, pageShellHeight);
                HideOverviewControls();
                pageTitleLabel.Text = entry.Page is MaintenancePage
                    ? DescribePageTitle(entry.Page) : BuildBreadcrumb(branch, entry);
                UpdatePageHeaderStatus();
                SetSidebarSelected(branch.HighlightButton);

                // Make the page visible before layout so WinForms positions
                // its children for the real host size, not a hidden default.
                entry.Page.Visible = true;
                pageHost.BringToFront();
                pageHeaderPanel.BringToFront();
                entry.Page.BringToFront();
                pageHost.PerformLayout();
                entry.Page.PerformLayout();
                try
                {
                    if (!entry.Loaded)
                    {
                        entry.Loaded = true;
                        entry.Page.RaiseLoad();
                    }
                    if (!entry.Shown)
                    {
                        entry.Shown = true;
                        entry.Page.RaiseShown();
                    }
                    else
                    {
                        entry.Page.RaisePageActivated();
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("Page lifecycle error: " + ex);
                }
                entry.Page.PerformLayout();
                SetSidebarSelected(branch.HighlightButton);
                Control restore = entry.LastFocused;
                if (restore != null && !restore.IsDisposed && restore.IsHandleCreated &&
                    restore.Visible && restore.Enabled && restore.CanFocus)
                {
                    try { restore.Focus(); } catch { }
                }
                else if (entry.Page.Visible && entry.Page.CanSelect)
                {
                    try { entry.Page.Focus(); } catch { }
                }
                entry.Page.PerformLayout();
                Invalidate(false);
            });
        }

        private string BuildBreadcrumb(PageBranch branch, PageEntry entry)
        {
            if (branch == null || entry == null) return "";
            int endIndex = branch.Stack.IndexOf(entry);
            if (endIndex < 0) endIndex = branch.Stack.Count - 1;
            var parts = new List<string>();
            for (int i = 0; i <= endIndex && i < branch.Stack.Count; i++)
            {
                PageEntry item = branch.Stack[i];
                if (item == null || item.Closed) continue;
                if (!string.IsNullOrWhiteSpace(item.Title) &&
                    (parts.Count == 0 || !string.Equals(parts[parts.Count - 1], item.Title, StringComparison.Ordinal)))
                    parts.Add(item.Title);
            }
            return string.Join(" / ", parts.ToArray());
        }

        internal string DescribePageTitle(B3PageControl page)
        {
            if (page == null) return "";
            if (page is MaintenancePage) return UiLanguage.T("版本与维护", "Versions & maintenance");
            if (page is RunHistoryDialog) return UiLanguage.T("运行记录", "Run history");
            if (page is LogTableForm) return UiLanguage.T("运行日志", "Run log");
            if (page is ModelLibraryForm) return UiLanguage.T("模型库", "Model library");
            if (page is ModelPickerForm) return UiLanguage.T("选择已安装模型", "Choose installed model");
            if (page is EngineTuningForm) return UiLanguage.T("性能调优", "Performance tuning");
            if (page is AdvancedTuningForm) return UiLanguage.T("高级参数", "Advanced tuning");
            if (page is SetupWizardForm) return UiLanguage.T("配置向导", "Setup wizard");
            if (page is GpuConfigForm) return UiLanguage.T("多卡配置", "Multi-GPU");
            if (page is AgentConfigForm) return UiLanguage.T("Agent 配置", "Agent settings");
            if (page is LanShareForm) return UiLanguage.T("局域网共享", "LAN sharing");
            if (page is SettingsForm) return UiLanguage.T("设置", "Settings");
            string text = (page.Text ?? "").Trim();
            return text;
        }

        private bool HasOpenPrimaryPage(string key)
        {
            PageBranch branch;
            if (string.IsNullOrEmpty(key) || !pageBranches.TryGetValue(key, out branch))
                return false;
            if (branch == null || branch.Stack.Count == 0) return false;
            PageEntry root = branch.Stack[0];
            return root != null && !root.Closed && root.Page != null && !root.Page.IsDisposed;
        }

        // Cached pages remain in pageBranches while hidden; setupOpen stays true
        // for that whole lifetime, including the visible wizard page. It only
        // blocks other work after the wizard closed while ApplyWizardAsync is
        // still saving (HasOpenPrimaryPage("setup") is already false then).
        private bool IsSetupBlocking
        {
            get { return setupOpen && !HasOpenPrimaryPage("setup"); }
        }

        private bool ShouldShowPageBack(PageBranch branch, PageEntry entry)
        {
            if (branch == null || entry == null) return false;
            if (entry.Modal) return true;
            if (branch.Transient || branch.HighlightButton == null) return true;
            int index = branch.Stack.IndexOf(entry);
            if (index > 0) return true;
            return false;
        }

        private bool CanLeaveSubpages(PageBranch branch)
        {
            if (branch == null) return true;
            for (int i = branch.Stack.Count - 1; i >= 1; i--)
            {
                PageEntry entry = branch.Stack[i];
                if (entry == null || entry.Closed || entry.Modal) continue;
                if (entry.Page != null && !entry.Page.IsDisposed && !entry.Page.CanLeavePage())
                    return false;
            }
            return true;
        }

        private void CloseBranchEntriesFrom(PageBranch branch, int startIndex, bool removeBranchIfEmpty)
        {
            if (branch == null) return;
            var closing = new List<PageEntry>();
            for (int i = branch.Stack.Count - 1; i >= startIndex && i >= 0; i--)
            {
                PageEntry entry = branch.Stack[i];
                if (entry == null)
                {
                    branch.Stack.RemoveAt(i);
                    continue;
                }
                // Close hidden/leftover modal entries too when tearing down a
                // slice so no unclosed modal zombie stays behind in Stack.
                branch.Stack.RemoveAt(i);
                if (entry.Modal && entry.Page != null && !entry.Page.IsDisposed)
                {
                    try { entry.Page.DialogResult = DialogResult.Cancel; } catch { }
                }
                if (!entry.Closed) closing.Add(entry);
                entry.Closed = true;
            }
            for (int i = 0; i < closing.Count; i++)
            {
                PageEntry entry = closing[i];
                B3PageControl page = entry.Page;
                if (page == null) continue;
                if (ReferenceEquals(activePageEntry, entry)) activePageEntry = null;
                try
                {
                    page.Visible = false;
                    if (page.Parent != null) page.Parent.Controls.Remove(page);
                    // Keep windowHost until CloseRequestedFromShell has run so
                    // FormClosed handlers fire normally; DetachFromHost happens
                    // right after or when CloseHostedPageFromPage sees it.
                    page.CloseRequestedFromShell();
                }
                catch { }
                if (!page.IsDisposed)
                {
                    try { page.DetachFromHost(); } catch { }
                }
                deferredDisposePages.Remove(page);
                if (!page.IsDisposed)
                {
                    try { page.Dispose(); } catch { }
                }
            }
            if (activePageEntry != null && (activePageEntry.Closed ||
                activePageEntry.Page == null || activePageEntry.Page.IsDisposed))
            {
                activePageEntry = null;
            }
            if (removeBranchIfEmpty && branch.Stack.Count == 0)
                pageBranches.Remove(branch.Key);
        }

        private void NavigateToOverview()
        {
            if (!pageShellReady || HasActiveModalPage()) return;
            PageBranch current = ActiveBranch;
            if (current != null)
            {
                RememberFocus(activePageEntry);
                for (int i = 0; i < current.Stack.Count; i++)
                {
                    PageEntry entry = current.Stack[i];
                    if (!entry.Closed && entry.Page != null && !entry.Page.IsDisposed)
                    {
                        if (!entry.Page.CanLeavePage()) return;
                    }
                }
            }
            UiPaint.Batch(this, delegate
            {
                if (current != null)
                {
                    HideAllBranchPages(current);
                    bool transientRoot = current.Transient && current.Stack.Count > 0 &&
                        !current.Stack[0].Modal;
                    CloseBranchEntriesFrom(current, transientRoot ? 0 : 1, transientRoot);
                }
                navigationRevision++;
                activeBranchKey = "";
                activePageEntry = null;
                pageHeaderPanel.Visible = false;
                pageHost.Visible = false;
                RestoreOverviewControls();
                SetSidebarSelected(overviewButton);
                if (mainLayoutReady) ApplyResponsiveLayout();
                if (startButton != null && startButton.Visible && startButton.Enabled && startButton.CanFocus)
                    startButton.Focus();
                Invalidate(false);
            });
        }

        private bool NavigateToPrimary(string key, Func<B3PageControl> factory, string title, B3NavButton highlight, bool transient = false)
        {
            if (!pageShellReady || HasActiveModalPage()) return false;
            PageBranch previous = ActiveBranch;
            PageBranch target;
            pageBranches.TryGetValue(key, out target);
            if (target != null && target.Stack.Count == 0)
            {
                pageBranches.Remove(key);
                target = null;
            }
            if (activeBranchKey == key && target != null)
            {
                // Clicking a sidebar entry always returns to the branch root.
                // Subpages stacked above it (tuning, maintenance, logs, ...)
                // must be closed rather than shown in its place.
                if (!CanLeaveSubpages(target)) return false;
                PageEntry sameRoot = null;
                UiPaint.Batch(this, delegate
                {
                    CloseBranchEntriesFrom(target, 1, false);
                    sameRoot = target.Stack.Count > 0 && !target.Stack[0].Closed
                        ? target.Stack[0] : null;
                    if (sameRoot == null) return;
                    navigationRevision++;
                    ShowEntry(target, sameRoot);
                });
                return sameRoot != null;
            }
            if (previous != null)
            {
                for (int i = previous.Stack.Count - 1; i >= 0; i--)
                {
                    PageEntry entry = previous.Stack[i];
                    if (entry.Closed || entry.Page == null) continue;
                    if (!entry.Page.CanLeavePage()) return false;
                }
            }
            if (target != null && !CanLeaveSubpages(target)) return false;
            B3PageControl created = null;
            if (target == null)
            {
                created = factory == null ? null : factory();
                if (created == null) return false;
            }
            if (previous != null)
            {
                UiPaint.Batch(this, delegate
                {
                    HideAllBranchPages(previous);
                    bool transientRoot = previous.Transient && previous.Stack.Count > 0 &&
                        !previous.Stack[0].Modal;
                    CloseBranchEntriesFrom(previous, transientRoot ? 0 : 1, transientRoot);
                });
            }
            PageBranch activated = target;
            if (activated == null)
            {
                activated = new PageBranch { Key = key, HighlightButton = highlight, Transient = transient };
                PageEntry entry = PreparePageEntry(created, title, key, false, highlight);
                activated.Stack.Add(entry);
                pageBranches[key] = activated;
            }
            else
            {
                CloseBranchEntriesFrom(activated, 1, false);
            }
            navigationRevision++;
            activeBranchKey = key;
            ShowEntry(activated, activated.Stack[0]);
            return true;
        }

        private void CloseHiddenModalEntries(PageBranch branch)
        {
            if (branch == null) return;
            for (int i = branch.Stack.Count - 1; i >= 0; i--)
            {
                PageEntry entry = branch.Stack[i];
                if (entry == null || entry.Modal && !entry.Closed &&
                    (entry.Page == null || entry.Page.IsDisposed || !entry.Page.Visible))
                {
                    CloseBranchEntriesFrom(branch, i, false);
                }
            }
        }

        private bool OpenTransientPage(B3PageControl page, string title, bool modal, B3NavButton highlight = null)
        {
            if (!pageShellReady || page == null || page.IsDisposed || IsDisposed) return false;
            if (!modal && HasActiveModalPage()) return false;
            PageBranch branch = ActiveBranch;
            if (branch == null || string.IsNullOrEmpty(activeBranchKey))
            {
                string key = "__transient_" + (++transientPageSerial).ToString(CultureInfo.InvariantCulture);
                branch = new PageBranch
                {
                    Key = key,
                    Transient = true,
                    HighlightButton = highlight
                };
                PageEntry entry = PreparePageEntry(page, title, key, modal, highlight);
                branch.Stack.Add(entry);
                pageBranches[key] = branch;
                activeBranchKey = key;
                navigationRevision++;
                ShowEntry(branch, entry);
                return true;
            }
            CloseHiddenModalEntries(branch);
            PageEntry sub = PreparePageEntry(page, title, branch.Key, modal,
                highlight ?? branch.HighlightButton);
            branch.Stack.Add(sub);
            navigationRevision++;
            ShowEntry(branch, sub);
            return true;
        }

        private TaskCompletionSource<DialogResult> CreatePageResultSource(
            B3PageControl page, out Action release)
        {
            var tcs = new TaskCompletionSource<DialogResult>();
            bool cleaned = false;
            EventHandler onDisposed = null;
            FormClosedEventHandler onClosed = null;
            Action cleanup = null;
            Action postComplete = null;
            cleanup = delegate
            {
                if (cleaned) return;
                cleaned = true;
                page.FormClosed -= onClosed;
                page.Disposed -= onDisposed;
                deferredDisposePages.Remove(page);
            };
            // Complete the awaited task on a later message loop turn. If the
            // continuation runs inline inside FormClosed, its "using (dialog)"
            // Dispose would tear the page down before CloseRequestedFromShell
            // has told the shell to drop the entry, leaving activePageEntry
            // pointing at a disposed page and the host blank.
            Action<DialogResult> complete = delegate(DialogResult result)
            {
                Action finish = delegate
                {
                    try { tcs.TrySetResult(result); }
                    catch { }
                };
                if (!IsDisposed && IsHandleCreated)
                {
                    try { BeginInvoke(finish); return; }
                    catch { }
                }
                finish();
            };
            postComplete = delegate { };
            onClosed = delegate
            {
                DialogResult result = DialogResult.Cancel;
                try { result = page.DialogResult; } catch { }
                cleanup();
                complete(result);
            };
            onDisposed = delegate
            {
                DialogResult result = DialogResult.Cancel;
                try { result = page.DialogResult; } catch { }
                cleanup();
                complete(result);
            };
            page.FormClosed += onClosed;
            page.Disposed += onDisposed;
            deferredDisposePages.Add(page);
            release = cleanup;
            return tcs;
        }

        internal async Task<DialogResult> ShowPageForResultAsync(B3PageControl page, string key, string title, B3NavButton highlight)
        {
            if (page == null || page.IsDisposed) return DialogResult.Cancel;
            Action release;
            TaskCompletionSource<DialogResult> tcs = CreatePageResultSource(page, out release);

            // A fresh page supplied by the caller must become the branch root
            // itself. Never show a different cached root while awaiting an
            // orphan page that was never attached to the window.
            PageBranch existing;
            if (!string.IsNullOrEmpty(key) && pageBranches.TryGetValue(key, out existing) &&
                existing != null && existing.Stack.Count > 0 &&
                !ReferenceEquals(existing.Stack[0].Page, page))
            {
                bool canCloseRoot = CanLeaveSubpages(existing) &&
                    (existing.Stack[0].Page == null || existing.Stack[0].Closed ||
                     existing.Stack[0].Page.CanLeavePage());
                if (!canCloseRoot || HasActiveModalPage())
                {
                    release();
                    tcs.TrySetResult(DialogResult.Cancel);
                    if (!page.IsDisposed && !page.IsHostedInWindow) { try { page.Dispose(); } catch { } }
                    return DialogResult.Cancel;
                }
                HideAllBranchPages(existing);
                if (ReferenceEquals(activeBranchKey, key)) activePageEntry = null;
                CloseBranchEntriesFrom(existing, 0, true);
            }

            bool opened = NavigateToPrimary(key, delegate { return page; }, title, highlight);
            if (!opened || page.IsDisposed || !page.IsHostedInWindow)
            {
                release();
                tcs.TrySetResult(DialogResult.Cancel);
                if (!page.IsDisposed && !page.IsHostedInWindow) { try { page.Dispose(); } catch { } }
                return DialogResult.Cancel;
            }
            return await tcs.Task;
        }

        internal async Task<DialogResult> ShowTransientPageForResultAsync(B3PageControl page, string title, B3NavButton highlight = null)
        {
            if (page == null || page.IsDisposed) return DialogResult.Cancel;
            Action release;
            TaskCompletionSource<DialogResult> tcs = CreatePageResultSource(page, out release);
            bool opened = OpenTransientPage(page, title, false,
                highlight ?? (ActiveBranch != null ? ActiveBranch.HighlightButton : null));
            if (!opened || page.IsDisposed || !page.IsHostedInWindow)
            {
                release();
                tcs.TrySetResult(DialogResult.Cancel);
                if (!page.IsDisposed && !page.IsHostedInWindow) { try { page.Dispose(); } catch { } }
                return DialogResult.Cancel;
            }
            return await tcs.Task;
        }

        internal DialogResult RunModalPage(B3PageControl page)
        {
            if (page == null || page.IsDisposed) return DialogResult.Cancel;
            if (!pageShellReady) return page.ShowDialog(null);
            bool createdBranch = false;
            PageBranch branch = ActiveBranch;
            if (branch == null || string.IsNullOrEmpty(activeBranchKey))
            {
                string key = "__modal_" + (++transientPageSerial).ToString(CultureInfo.InvariantCulture);
                branch = new PageBranch { Key = key, Transient = true, HighlightButton = null };
                pageBranches[key] = branch;
                activeBranchKey = key;
                createdBranch = true;
            }
            string title = DescribePageTitle(page);
            PageEntry entry = PreparePageEntry(page, title, branch.Key, true, branch.HighlightButton);
            branch.Stack.Add(entry);
            ShowEntry(branch, entry);
            try
            {
                while (!entry.Closed && !page.IsDisposed && !IsDisposed && !Disposing)
                {
                    Application.DoEvents();
                    if (entry.Closed || page.IsDisposed || IsDisposed || Disposing) break;
                    System.Threading.Thread.Sleep(2);
                }
            }
            finally
            {
                if (!entry.Closed)
                {
                    entry.Closed = true;
                    branch.Stack.Remove(entry);
                }
                if (createdBranch && branch.Stack.Count == 0 && activeBranchKey == branch.Key)
                {
                    pageBranches.Remove(branch.Key);
                    ReturnToOverviewInternal();
                }
                if (!page.IsDisposed) { try { page.Dispose(); } catch { } }
            }
            return page.DialogResult;
        }

        internal void OpenModallessPageFromPage(B3PageControl page)
        {
            if (page == null || page.IsDisposed) return;
            if (!OpenTransientPage(page, DescribePageTitle(page), false, null) &&
                !page.IsDisposed && !page.IsHostedInWindow)
            {
                try { page.Dispose(); } catch { }
            }
        }

        internal void CloseHostedPageFromPage(B3PageControl page)
        {
            if (page == null || pageHost == null) return;
            PageBranch foundBranch = null;
            PageEntry found = null;
            foreach (PageBranch branch in pageBranches.Values)
            {
                for (int i = branch.Stack.Count - 1; i >= 0; i--)
                {
                    PageEntry candidate = branch.Stack[i];
                    if (candidate == null)
                    {
                        branch.Stack.RemoveAt(i);
                        continue;
                    }
                    if (ReferenceEquals(candidate.Page, page))
                    {
                        foundBranch = branch;
                        found = candidate;
                        break;
                    }
                    if (candidate.Closed || candidate.Page == null || candidate.Page.IsDisposed)
                    {
                        branch.Stack.RemoveAt(i);
                        continue;
                    }
                }
                if (found != null) break;
            }
            if (found == null || found.Closed) return;
            found.Closed = true;
            bool wasModal = found.Modal;
            foundBranch.Stack.Remove(found);
            if (!page.IsDisposed)
            {
                page.Visible = false;
                if (page.Parent != null) page.Parent.Controls.Remove(page);
                page.DetachFromHost();
            }
            bool wasActive = ReferenceEquals(activePageEntry, found);
            if (ReferenceEquals(activePageEntry, found)) activePageEntry = null;
            navigationRevision++;
            if (foundBranch.Stack.Count == 0)
            {
                pageBranches.Remove(foundBranch.Key);
                if (activeBranchKey == foundBranch.Key || wasActive)
                {
                    activeBranchKey = "";
                    activePageEntry = null;
                    if (!HasAnyOtherOpenModalBranch())
                    {
                        ReturnToOverviewInternal();
                    }
                }
            }
            else if (wasActive)
            {
                PageEntry top = null;
                for (int i = foundBranch.Stack.Count - 1; i >= 0; i--)
                {
                    PageEntry item = foundBranch.Stack[i];
                    if (item != null && !item.Closed && item.Page != null && !item.Page.IsDisposed)
                    {
                        top = item;
                        break;
                    }
                }
                if (top != null)
                {
                    activeBranchKey = foundBranch.Key;
                    ShowEntry(foundBranch, top);
                }
            }
            if (!wasModal || page.Parent == null)
            {
                if (!page.IsDisposed) { try { page.Dispose(); } catch { } }
            }
        }

        private bool HasAnyOtherOpenModalBranch()
        {
            foreach (PageBranch branch in pageBranches.Values)
            {
                for (int i = 0; i < branch.Stack.Count; i++)
                {
                    PageEntry e = branch.Stack[i];
                    if (e != null && e.Modal && !e.Closed && e.Page != null &&
                        !e.Page.IsDisposed && e.Page.Visible) return true;
                }
            }
            return false;
        }

        private void ReturnToOverviewInternal()
        {
            UiPaint.Batch(this, delegate
            {
                navigationRevision++;
                activeBranchKey = "";
                activePageEntry = null;
                if (pageHost != null)
                {
                    for (int i = 0; i < pageHost.Controls.Count; i++)
                        if (pageHost.Controls[i] is B3PageControl && !pageHost.Controls[i].IsDisposed)
                            pageHost.Controls[i].Visible = false;
                    pageHost.Visible = false;
                }
                if (pageHeaderPanel != null) pageHeaderPanel.Visible = false;
                RestoreOverviewControls();
                SetSidebarSelected(overviewButton);
                if (mainLayoutReady) ApplyResponsiveLayout();
                Invalidate(false);
            });
        }

        internal bool RequestPageBack(B3PageControl page)
        {
            if (page == null || activePageEntry == null || !ReferenceEquals(activePageEntry.Page, page))
                return false;
            if (page.CloseRequestedFromShell()) return true;
            return false;
        }

        private void RequestActivePageBack()
        {
            PageEntry entry = activePageEntry;
            if (entry == null || entry.Closed || entry.Page == null) return;
            if (entry.Modal)
            {
                if (entry.Page.CloseFromShellBack()) return;
                return;
            }
            entry.Page.RequestBackFromShell();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if ((keyData == (Keys.Alt | Keys.Left) || keyData == Keys.BrowserBack) &&
                activePageEntry != null && !HasActiveModalPage())
            {
                RequestActivePageBack();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void HideAllBranchPages(PageBranch branch)
        {
            if (branch == null) return;
            for (int i = 0; i < branch.Stack.Count; i++)
            {
                PageEntry entry = branch.Stack[i];
                if (entry.Page != null && !entry.Page.IsDisposed) entry.Page.Visible = false;
            }
        }

        internal void OpenRunHistoryPage()
        {
            if (HasActiveModalPage()) return;
            NavigateToPrimary("history", delegate
            {
                var dialog = new RunHistoryDialog(
                    runHistoryStore,
                    delegate { return ActiveEngineBaseUrl(); },
                    delegate { return PollingApiKey(); },
                    FlushLiveHistoryAfterBenchAsync);
                return dialog;
            }, UiLanguage.T("运行记录", "Run history"), historyButton);
        }

        internal void OpenModelLibraryPage()
        {
            if (HasActiveModalPage()) return;
            NavigateToPrimary("modelLibrary", delegate
            {
                string folder = SetupWizardForm.FindModelsFolder(root, false);
                var library = ModelLibraryForm.CreateHosted(folder, null);
                library.FormClosed += delegate
                {
                    RefreshUpdateNotice();
                    nextModelCheckUtc = DateTime.MinValue;
                };
                return library;
            }, UiLanguage.T("模型库", "Model library"), modelLibraryButton);
        }

        internal bool BringExistingPage(B3PageControl page)
        {
            if (page == null || page.IsDisposed || HasActiveModalPage()) return false;
            foreach (KeyValuePair<string, PageBranch> pair in pageBranches)
            {
                PageBranch branch = pair.Value;
                for (int i = branch.Stack.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(branch.Stack[i].Page, page))
                    {
                        if (branch.Stack.Count - 1 > i && !CanLeaveSubpages(branch))
                            return false;
                        CloseBranchEntriesFrom(branch, i + 1, false);
                        CloseHiddenModalEntries(branch);
                        PageEntry targetEntry = FindEntryInBranch(branch, page);
                        if (targetEntry == null) return false;
                        pageBranches[pair.Key] = branch;
                        activeBranchKey = pair.Key;
                        ShowEntry(branch, targetEntry);
                        return true;
                    }
                }
            }
            return false;
        }

        private static PageEntry FindEntryInBranch(PageBranch branch, B3PageControl page)
        {
            for (int i = branch.Stack.Count - 1; i >= 0; i--)
                if (ReferenceEquals(branch.Stack[i].Page, page)) return branch.Stack[i];
            return branch.Stack[branch.Stack.Count - 1];
        }

        private System.Windows.Forms.Timer logsDeferTimer;
        private int logsDeferAttempts;

        internal void OpenLogsPage(string operationId, string logPath)
        {
            if (!pageShellReady || IsDisposed || Disposing) return;
            if (HasActiveModalPage())
            {
                // Retry on a paced timer instead of re-posting into the message
                // loop every tick (which floods BeginInvoke while a modal page
                // stays open and then opens dozens of log pages at once).
                if (logsDeferTimer == null)
                {
                    logsDeferTimer = new System.Windows.Forms.Timer { Interval = 150 };
                    Disposed += delegate { try { logsDeferTimer.Dispose(); } catch { } };
                    logsDeferTimer.Tick += delegate
                    {
                        logsDeferAttempts++;
                        if (logsDeferAttempts > 100 || IsDisposed || Disposing || !HasActiveModalPage())
                        {
                            logsDeferTimer.Stop();
                            if (logsDeferAttempts <= 100 && !IsDisposed && !Disposing)
                            {
                                string op = (string)logsDeferTimer.Tag;
                                OpenLogsPage(op, null);
                            }
                            return;
                        }
                    };
                }
                logsDeferTimer.Tag = operationId;
                logsDeferAttempts = 0;
                logsDeferTimer.Start();
                return;
            }
            var page = new LogTableForm(operationId, logPath);
            page.FormClosed += delegate
            {
                if (mainLayoutReady) ApplyResponsiveLayout();
                UpdatePageHeaderStatus();
            };
            if (!OpenTransientPage(page, UiLanguage.T("运行日志", "Run log"), false, null) &&
                !page.IsDisposed)
            {
                try { page.Dispose(); } catch { }
            }
        }

        internal bool OpenLibraryPage(string folder, Action onClosed)
        {
            if (!pageShellReady || IsDisposed || HasActiveModalPage()) return false;
            if (HasOpenPrimaryPage("modelLibrary"))
            {
                NavigateToPrimary("modelLibrary", null,
                    UiLanguage.T("模型库", "Model library"), modelLibraryButton);
                if (onClosed != null)
                {
                    PageBranch branch;
                    if (pageBranches.TryGetValue("modelLibrary", out branch) &&
                        branch != null && branch.Stack.Count > 0)
                        branch.Stack[0].Page.FormClosed += delegate { onClosed(); };
                }
                return true;
            }
            var library = ModelLibraryForm.CreateHosted(folder, onClosed);
            library.FormClosed += delegate { RefreshUpdateNotice(); };
            bool opened = NavigateToPrimary("modelLibrary", delegate { return library; },
                UiLanguage.T("模型库", "Model library"), modelLibraryButton);
            if (!opened && !library.IsDisposed)
            {
                try { library.Dispose(); } catch { }
            }
            return opened;
        }

        private void UpdatePageHeaderStatus()
        {
            if (pageStatusButton == null || pageStatusButton.IsDisposed) return;
            string text;
            if (showingStartup || (busy && !running))
            {
                string stage = startupStage != null ? (startupStage.Text ?? "").Trim() : "";
                text = !string.IsNullOrEmpty(stage)
                    ? stage
                    : UiLanguage.T("正在启动…", "Starting…");
            }
            else if (running && loaded)
                text = UiLanguage.T("服务运行中", "Service running");
            else if (running)
                text = UiLanguage.T("服务加载中", "Service loading");
            else if (IsStandbySleeping())
                text = UiLanguage.T("服务休眠待命", "Service standby");
            else
                text = UiLanguage.T("服务已停止", "Service stopped");
            if (!string.Equals(pageStatusButton.Text, text, StringComparison.Ordinal))
            {
                pageStatusButton.Text = text;
                pageStatusButton.AccessibleName = text + " · " + UiLanguage.T("返回服务概览", "Back to overview");
            }
        }

        private void ApplyThemeToCachedPages()
        {
            foreach (PageBranch branch in pageBranches.Values)
            {
                for (int i = 0; i < branch.Stack.Count; i++)
                {
                    B3PageControl page = branch.Stack[i].Page;
                    if (page != null && !page.IsDisposed) page.ApplyPageTheme();
                }
            }
            if (pageHeaderPanel != null)
            {
                pageHeaderPanel.BackColor = DashboardPalette.WorkspaceBack;
                pageHost.BackColor = DashboardPalette.WorkspaceBack;
                pageTitleLabel.ForeColor = DashboardPalette.Ink;
                pageBackButton.BackColor = DashboardPalette.WorkspaceBack;
                pageStatusButton.BackColor = DashboardPalette.WorkspaceBack;
                pageHeaderPanel.Invalidate(true);
            }
        }

        private void ApplyScaleToCachedPages()
        {
            float scale = EffectiveScale;
            foreach (PageBranch branch in pageBranches.Values)
            {
                for (int i = 0; i < branch.Stack.Count; i++)
                {
                    B3PageControl page = branch.Stack[i].Page;
                    if (page != null && !page.IsDisposed) page.ApplyHostScale(scale);
                }
            }
        }

        private void DisposeAllPages()
        {
            var branches = new List<PageBranch>(pageBranches.Values);
            pageBranches.Clear();
            activeBranchKey = "";
            activePageEntry = null;
            foreach (PageBranch branch in branches)
            {
                for (int i = 0; i < branch.Stack.Count; i++)
                {
                    B3PageControl page = branch.Stack[i].Page;
                    if (page == null || page.IsDisposed) continue;
                    try
                    {
                        page.Visible = false;
                        page.DetachFromHost();
                        page.Dispose();
                    }
                    catch { }
                }
            }
        }

        protected override void WndProc(ref Message message)
        {
            const int WmSysCommand = 0x0112;
            const int ScMinimize = 0xF020;
            const int WmAppCommand = 0x0319;
            const int WmXButtonUp = 0x020C;
            const int AppCommandBrowserBack = 1;
            if (message.Msg == WmSysCommand &&
                (message.WParam.ToInt64() & 0xFFF0) == ScMinimize &&
                WindowState != FormWindowState.Minimized)
            {
                // ScaledForm disables DWM transitions to avoid a fade-in on
                // open. Re-enable them for this window just before minimizing
                // so Windows can play its native collapse-to-taskbar motion.
                UiMotion.EnableWindowTransitions(Handle);
            }
            if (activePageEntry != null && !HasActiveModalPage() && !IsPageDropdownOpen())
            {
                long lParam = message.LParam.ToInt64();
                long wParam = message.WParam.ToInt64();
                bool browserBack = message.Msg == WmAppCommand &&
                    (((lParam >> 16) & 0x0FFF) == AppCommandBrowserBack);
                bool mouseBack = message.Msg == WmXButtonUp && ((wParam >> 16) & 0xFFFF) == 1;
                if (browserBack || mouseBack)
                {
                    RequestActivePageBack();
                    message.Result = (IntPtr)1;
                    return;
                }
            }
            base.WndProc(ref message);
        }

        private bool IsPageDropdownOpen()
        {
            Control active = ActiveControl;
            if (active == null && activePageEntry != null && activePageEntry.Page != null)
                active = FindFocusedDescendant(activePageEntry.Page);
            ComboBox combo = active as ComboBox;
            return combo != null && combo.DroppedDown;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            mainLayoutReady = true;
            MinimumSize = SizeFromClientSize(new Size(Px(800), Px(500)));
            ConstrainWindowToWorkingArea();
            ApplyResponsiveLayout();
            TryApplyStartupPrefetch();
            if (startMaximized) WindowState = FormWindowState.Maximized;
            if (startButton != null) ActiveControl = startButton;
            // Allow shrinking down to the compact 800x500 baseline even though
            // the default window opens at 800x548.
            MinimumSize = SizeFromClientSize(new Size(Px(800), Px(500)));
        }

        protected override void OnUiScaleApplied()
        {
            base.OnUiScaleApplied();
            if (mainLayoutReady)
            {
                ApplyScaleToCachedPages();
                ApplyResponsiveLayout();
                MinimumSize = SizeFromClientSize(new Size(Px(800), Px(500)));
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

        private static float Lerp(float a, float b, float t)
        {
            return a + (b - a) * t;
        }

        private void ApplyResponsiveLayout()
        {
            if (mainCard == null || resourcesCard == null || titleLabel == null ||
                WindowState == FormWindowState.Minimized)
            {
                return;
            }

            int clientWidth = ClientSize.Width;
            int clientHeight = ClientSize.Height;
            float scale = Math.Max(0.5f, EffectiveScale);
            float logicalW = clientWidth / scale;
            float logicalH = clientHeight / scale;
            float u = UiMotion.Clamp01((logicalW - 800f) / 100f);
            float v = UiMotion.Clamp01((logicalH - 500f) / 60f);
            float f = Math.Min(u, v);

            float sideLog = Lerp(151f, 165f, u);
            float padXLog = Lerp(21f, 24f, u);
            float headerHLog = Lerp(82f, 90f, v);
            float navTopLog = Lerp(68f, 78f, v);
            float navHLog = Lerp(34f, 36f, v);
            float navStepLog = navHLog + Lerp(2.5f, 4f, v);
            float div1Log = Lerp(185f, 204f, v);
            float grp2Log = Lerp(195f, 215f, v);
            float speedBaseHLog = Lerp(167f, 194f, v);
            float resTitleHLog = Lerp(40f, 44f, v);
            float endHLog = Lerp(53f, 58f, v);
            float btnHLog = Lerp(34f, 36f, v);
            float openWLog = Lerp(128f, 134f, u);
            float modelYLog = Lerp(16f, 19f, v);
            float modelHLog = Lerp(28f, 31f, v);
            float subYLog = Lerp(49f, 54f, v);

            float extraHLog = Math.Max(0f, logicalH - 560f);
            if (logicalH < 560f) extraHLog = 0f;

            int expandedSideW = Px(sideLog);
            // Collapsed sidebar becomes a narrow icon rail: the toggle, nav icons
            // and compact version cards stay visible and clickable.
            int collapsedSideW = Px(56f);
            int sideW = sidebarCollapsed ? collapsedSideW : expandedSideW;
            currentSideW = sideW;
            sidebarLayoutInitialized = true;
            int padX = Px(padXLog);
            int left = sideW + padX;
            int headerLeft = left;
            int rightEdge = clientWidth - padX;
            int contentWidth = Math.Max(Px(320), rightEdge - left);
            int navX = sidebarCollapsed ? Px(8f) : Px(11);
            int navW = sidebarCollapsed ? Px(40f) : Math.Max(Px(90), expandedSideW - Px(23));
            int navH = Px(navHLog);
            int sideBottom = clientHeight;
            currentSideDivX = sidebarCollapsed ? Px(12f) : Px(21);

            float bottomSpanSetup = Lerp(500f - 345f, 560f - 399f, v);
            float bottomSpanSettings = Lerp(500f - 383f, 560f - 440f, v);
            float bottomSpanDiv = Lerp(500f - 429f, 560f - 489f, v);
            float bottomSpanLu = Lerp(500f - 436f, 560f - 496f, v);
            float bottomSpanBu = Lerp(500f - 466f, 560f - 526f, v);

            SuspendLayout();
            mainCard.SuspendLayout();
            resourcesCard.SuspendLayout();
            try
            {
                // Top-left collapse toggle + brand lockup. The 32x32 toggle sits at x=12
            // and keeps its hit target in both states; logo/title start at x>=48
            // so they never overlap it. Title width is measured against the real
            // expanded sidebar width so 151px mode never truncates "Basalt".
            int titleY = Px(Lerp(17f, 20f, v));
            int toggleSize = Px(32);
            sidebarToggle.SetBounds(Px(12), titleY + Px(16) - toggleSize / 2, toggleSize, toggleSize);
            float brandU = UiMotion.Clamp01((expandedSideW / scale - 151f) / 14f);
            int logoX = Px(Lerp(48f, 50f, brandU));
            int logoSize = Px(Lerp(20f, 22f, brandU));
            logoBox.SetBounds(logoX, titleY + Px(16) - logoSize / 2, logoSize, logoSize);
            int titleX = logoBox.Right + Px(Lerp(5f, 6f, brandU));
            // Compact 151px rail gives the 70px "Basalt" wordmark two spare pixels.
            int titleRightPad = Px(Lerp(7f, 8f, brandU));
            titleLabel.SetBounds(titleX, titleY + Px(1), Math.Max(Px(50), expandedSideW - titleX - titleRightPad), Px(30));

                B3NavButton[] navButtons = { overviewButton, historyButton, modelLibraryButton, gpuButton, agentButton, lanShareButton, tuningButton, setupButton, settingsButton };
                for (int i = 0; i < navButtons.Length; i++)
                {
                    if (navButtons[i] != null) navButtons[i].LayoutInterpolation = f;
                }
                if (modelButton != null) modelButton.LayoutInterpolation = f;
                if (phaseReadout != null) phaseReadout.LayoutInterpolation = f;
                MetricTile[] allMetrics = { cpuMetric, gpuMetric, gpuTempMetric, gpuPowerMetric, ramMetric, vramMetric, backgroundMetric, expertMetric };
                for (int i = 0; i < allMetrics.Length; i++)
                {
                    if (allMetrics[i] != null) allMetrics[i].LayoutInterpolation = f;
                }

                overviewButton.SetBounds(navX, Px(navTopLog), navW, navH);
                historyButton.SetBounds(navX, Px(navTopLog + navStepLog), navW, navH);
                modelLibraryButton.SetBounds(navX, Px(navTopLog + navStepLog * 2f), navW, navH);
                sidebarDividerTopY = Px(div1Log);
                gpuButton.SetBounds(navX, Px(grp2Log), navW, navH);
                agentButton.SetBounds(navX, Px(grp2Log + navStepLog), navW, navH);
                lanShareButton.SetBounds(navX, Px(grp2Log + navStepLog * 2f), navW, navH);
                tuningButton.SetBounds(navX, Px(grp2Log + navStepLog * 3f), navW, navH);

                setupButton.SetBounds(navX, sideBottom - Px(bottomSpanSetup), navW, navH);
                settingsButton.SetBounds(navX, sideBottom - Px(bottomSpanSettings), navW, navH);
                sidebarDividerBottomY = sideBottom - Px(bottomSpanDiv);
                launcherUpdateButton.SetBounds(navX, sideBottom - Px(bottomSpanLu), navW, Px(26));
                updateButton.SetBounds(navX, sideBottom - Px(bottomSpanBu), navW, Px(26));
                int footerValueX = B3VersionButton.MeasureValueColumnX(launcherUpdateButton, updateButton, scale);
                launcherUpdateButton.ValueColumnX = footerValueX;
                updateButton.ValueColumnX = footerValueX;

                // Header
                int headerH = Px(headerHLog);
                int startW = Px(122);
                int startH = Px(btnHLog);
                startButton.SetBounds(rightEdge - startW, (headerH - startH) / 2, startW, startH);

                bool showUpdatePill = launcherUpdateNotice != null &&
                    activePageEntry == null &&
                    !string.IsNullOrEmpty(launcherUpdateNotice.Text);
                int pillGap = showUpdatePill ? Px(10) : 0;
                int pillH = Px(26);
                int pillMaxW = Math.Max(Px(84), Math.Min(Px(190), contentWidth / 3));
                int pillW = showUpdatePill
                    ? Math.Min(pillMaxW, Math.Max(Px(76), launcherUpdateNotice.MeasureIdealWidth(scale)))
                    : 0;
                if (launcherUpdateNotice != null)
                {
                    if (showUpdatePill)
                    {
                        launcherUpdateNotice.SetBounds(
                            startButton.Left - pillGap - pillW,
                            (headerH - pillH) / 2,
                            pillW,
                            pillH);
                    }
                    else
                    {
                        launcherUpdateNotice.SetBounds(startButton.Left, (headerH - pillH) / 2, 0, pillH);
                    }
                }

                int maxHeaderRight = (showUpdatePill ? launcherUpdateNotice.Left : startButton.Left) - Px(12);
                bool hasQuant = !string.IsNullOrEmpty(quantChip.Text);
                int quantW = hasQuant ? quantChip.MeasureIdealWidth(scale) : 0;
                int quantGap = hasQuant ? Px(8) : 0;
                int maxModelW = Math.Max(Px(80), maxHeaderRight - headerLeft - quantW - quantGap);
                int modelW = modelButton.MeasureIdealWidth(scale, maxModelW);
                int modelY = Px(modelYLog);
                int modelH = Px(modelHLog);
                modelButton.SetBounds(headerLeft, modelY, modelW, modelH);
                quantChip.Visible = hasQuant;
                if (hasQuant)
                {
                    quantChip.SetBounds(modelButton.Right + quantGap, modelY + (modelH - Px(19)) / 2, quantW, Px(19));
                }

                int subY = Px(subYLog);
                int subH = Px(20);
                int dotSize = Px(10);
                statusDot.SetBounds(headerLeft, subY + (subH - dotSize) / 2, dotSize, dotSize);

                int statusW = MeasureLabelWidth(statusLabel, Px(120));
                statusLabel.SetBounds(statusDot.Right + Px(6), subY, statusW, subH);
                // B3-III: vertical hairlines between status/mode/context were
                // removed; grouping now relies on a consistent 14px gap.
                headerDivider1 = Rectangle.Empty;
                headerDivider2 = Rectangle.Empty;
                int groupGap = Px(14);

                int ctxX = statusLabel.Right + groupGap;
                if (modeLabel != null && modeLabel.Visible)
                {
                    int modeW = MeasureLabelWidth(modeLabel, Px(120));
                    modeLabel.SetBounds(statusLabel.Right + groupGap, subY, modeW, subH);
                    ctxX = modeLabel.Right + groupGap;
                }
                int ctxMaxW = Math.Max(Px(60), maxHeaderRight - ctxX);
                int ctxW = Math.Min(ctxMaxW, contextChip.MeasureB3Width(scale));
                contextChip.SetBounds(ctxX, subY, ctxW, subH);

                // Speed card
                int speedTop = headerH;
                int speedH = Math.Max(Px(140), Px(speedBaseHLog + 0.55f * extraHLog));
                int speedBottom = speedTop + speedH;
                mainCard.SetBounds(left, speedTop, contentWidth, speedH);

                int halfW = contentWidth / 2;
                int speedPadX = Px(20);
                int winLabelW = Px(38);
                int readoutH = Px(Lerp(62f, 68f, v));
                phaseReadout.SetBounds(0, Px(15), contentWidth, readoutH);
                int trendTop = phaseReadout.Bottom + Px(2);
                speedTrend.SetBounds(0, trendTop, contentWidth, Math.Max(Px(44), speedH - trendTop - Px(32)));
                detailLabel.SetBounds(speedPadX, speedH - Px(28), Math.Max(Px(60), halfW - speedPadX * 2 - winLabelW), Px(16));
                prefillNoteLabel.SetBounds(halfW + speedPadX, speedH - Px(28), Math.Max(Px(60), contentWidth - halfW - speedPadX * 2 - winLabelW), Px(16));

                int stTop = speedH >= Px(183) ? Px(16) : Px(8);
                int stTitleH = Px(28);
                int stSubY = stTop + Px(30);
                int stSubH = Px(18);
                int stProgressY = stSubY + stSubH + (speedH >= Px(183) ? Px(20) : Px(10));
                int stProgressH = Math.Max(8, Px(16));
                int stMileY = stProgressY + stProgressH + (speedH >= Px(183) ? Px(10) : Px(7));
                int stMileH = Px(24);
                int stFootH = Px(20);
                int stFootY = Math.Max(stMileY + stMileH + Px(4), speedH - Px(speedH >= Px(183) ? 32 : 28));
                int stLeft = Px(24);
                int stRight = Px(24);
                int stElapsedW = 0;
                startupStage.SetBounds(stLeft, stTop, Math.Max(Px(120), contentWidth - stLeft - stRight), stTitleH);
                startupElapsed.SetBounds(contentWidth - stRight - stElapsedW, stTop, stElapsedW, stTitleH);
                startupSubtitle.SetBounds(stLeft, stSubY, Math.Max(Px(120), contentWidth - stLeft - stRight), stSubH);
                int stPercentW = Math.Max(Px(68), Px(82));
                int stBarW = Math.Max(Px(100), contentWidth - stLeft - stRight - stPercentW - Px(8));
                startupProgress.SetBounds(stLeft, stProgressY, stBarW, stProgressH);
                startupPercent.SetBounds(startupProgress.Right + Px(8), stProgressY - Px(6), stPercentW, stProgressH + Px(12));
                startupMilestones.SetBounds(stLeft, stMileY, stBarW, stMileH);
                startupMilestones.SetUiScale(scale);
                startupFeedback.SetBounds(stLeft, stFootY, Math.Max(Px(100), contentWidth - stLeft - stRight), stFootH);

                // Group title row (top-heavy breathing gap so the title visually anchors to the card below)
                int resTitleH = Px(resTitleHLog);
                int resTitleTopPad = Px(Lerp(11f, 13f, v));
                int resTitleInnerH = Math.Max(Px(18), resTitleH - resTitleTopPad - Px(4));
                resourcesTitleLabel.SetBounds(left, speedBottom + resTitleTopPad, Px(180), resTitleInnerH);
                deviceSummaryLabel.SetBounds(left + Px(184), speedBottom + resTitleTopPad, Math.Max(Px(80), contentWidth - Px(184)), resTitleInnerH);

                // Resource card
                int endBarH = Px(endHLog);
                int metricsTop = speedBottom + resTitleH;
                int metricsBottom = clientHeight - endBarH;
                int resH = Math.Max(Px(120), metricsBottom - metricsTop);
                resourcesCard.SetBounds(left, metricsTop, contentWidth, resH);

                int padIn = Px(5);
                int[] colX = new int[5];
                for (int i = 0; i < 5; i++)
                {
                    colX[i] = padIn + (int)Math.Round(i * (contentWidth - padIn * 2) / 4.0);
                }
                int row1Y = Px(4);
                int rowH = Math.Max(Px(50), (resH - Px(8)) / 2);
                int row2Y = row1Y + rowH;
                int row2H = Math.Max(Px(50), resH - Px(4) - row2Y);

                SetMetricBounds(cpuMetric, colX[0], row1Y, colX[1] - colX[0], rowH);
                if (dualGpuView)
                {
                    SetMetricBounds(ramMetric, colX[1], row1Y, colX[2] - colX[1], rowH);
                    SetMetricBounds(backgroundMetric, colX[0], row2Y, colX[1] - colX[0], row2H);
                    SetMetricBounds(expertMetric, colX[1], row2Y, colX[2] - colX[1], row2H);
                    SetMetricBounds(gpuMonitor, colX[2], row1Y, colX[4] - colX[2], rowH + row2H);
                }
                else
                {
                    SetMetricBounds(gpuMetric, colX[1], row1Y, colX[2] - colX[1], rowH);
                    SetMetricBounds(gpuTempMetric, colX[2], row1Y, colX[3] - colX[2], rowH);
                    SetMetricBounds(gpuPowerMetric, colX[3], row1Y, colX[4] - colX[3], rowH);
                    SetMetricBounds(ramMetric, colX[0], row2Y, colX[1] - colX[0], row2H);
                    SetMetricBounds(vramMetric, colX[1], row2Y, colX[2] - colX[1], row2H);
                    SetMetricBounds(backgroundMetric, colX[2], row2Y, colX[3] - colX[2], row2H);
                    SetMetricBounds(expertMetric, colX[3], row2Y, colX[4] - colX[3], row2H);
                }

                // Shared dividers inside resourcesCard
                int rule = 1;
                int hInset = Px(14);
                int divLeft = colX[0] + hInset - padIn;
                int divRight = (dualGpuView ? colX[2] : colX[4]) - (dualGpuView ? 0 : (hInset - padIn));
                int vInset = Px(12);
                int vHeight = Math.Max(Px(12), rowH + row2H - vInset * 2);
                metricDividers[0] = new Rectangle(divLeft, row2Y, Math.Max(1, divRight - divLeft), rule);
                for (int col = 1; col <= 3; col++)
                {
                    if (dualGpuView && col == 3)
                    {
                        metricDividers[2 * col - 1] = Rectangle.Empty;
                        metricDividers[2 * col] = Rectangle.Empty;
                    }
                    else
                    {
                        metricDividers[2 * col - 1] = new Rectangle(colX[col], row1Y + vInset, rule, vHeight);
                        metricDividers[2 * col] = Rectangle.Empty;
                    }
                }
                gpuMonitor.Visible = dualGpuView;
                gpuTempMetric.Visible = !dualGpuView;
                gpuMetric.Visible = !dualGpuView;
                gpuPowerMetric.Visible = !dualGpuView;
                vramMetric.Visible = !dualGpuView;

                // Bottom bar
                int openW = Px(openWLog);
                int openH = Px(btnHLog);
                openButton.SetBounds(rightEdge - openW, metricsBottom + (endBarH - openH) / 2, openW, openH);

                int addrMaxW = Math.Max(Px(100), openButton.Left - left - Px(12));
                int addrW = Math.Min(addrMaxW, addressLabel.MeasureIdealWidth(scale));
                addressLabel.SetBounds(left, metricsBottom + (endBarH - Px(26)) / 2, addrW, Px(26));

                int footX = addressLabel.Right + Px(16);
                int footW = Math.Max(Px(20), openButton.Left - Px(12) - footX);
                footerLabel.SetBounds(footX, metricsBottom + (endBarH - Px(36)) / 2, footW, Px(36));

                LayoutPageShell(left, contentWidth, clientHeight);
                if (!string.IsNullOrEmpty(activeBranchKey)) HideOverviewControls();
                mainCard.Invalidate();
                resourcesCard.Invalidate();
                Invalidate(false);
            }
            finally
            {
                resourcesCard.ResumeLayout(false);
                mainCard.ResumeLayout(false);
                ResumeLayout(false);
            }
        }

        private static int MeasureLabelWidth(Label label, int maxWidth)
        {
            if (label == null) return 20;
            try
            {
                Size sz = UiText.Measure(label.Text ?? "", label.Font,
                    new Size(1000, Math.Max(1, label.Height)),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                // Label reserves DPI-scaled internal padding when it paints; without
                // that slack the caption wraps once the layout narrows it. Use the
                // label's own preferred width (which includes the padding) when larger.
                int width = sz.Width + 6;
                try
                {
                    int preferred = label.GetPreferredSize(new Size(10000, Math.Max(1, label.Height))).Width;
                    if (preferred > width) width = preferred;
                }
                catch { }
                return Math.Max(16, Math.Min(maxWidth, width));
            }
            catch
            {
                return 60;
            }
        }

        private void PaintSpeedDivider(object sender, PaintEventArgs e)
        {
            if (showingStartup || mainCard == null) return;
            int midX = mainCard.Width / 2;
            int y1 = Px(16);
            int y2 = Math.Max(y1 + 1, mainCard.Height - Px(16));
            using (var pen = new Pen(DashboardPalette.InnerLine, Math.Max(1f, EffectiveScale)))
            {
                e.Graphics.DrawLine(pen, midX, y1, midX, y2);
            }
            string windowText = UiLanguage.T("60 秒", "60 s");
            float scale = EffectiveScale;
            Font f = B3Fonts.ScaledTextPx(11f, FontStyle.Regular, scale);
            try
            {
                int noteY = mainCard.Height - Px(28);
                int padX = Px(20);
                int labelW = Px(42);
                TextFormatFlags tf = TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                TextRenderer.DrawText(e.Graphics, windowText, f,
                    new Rectangle(midX - padX - labelW, noteY, labelW, Px(16)),
                    DashboardPalette.Muted, tf);
                TextRenderer.DrawText(e.Graphics, windowText, f,
                    new Rectangle(mainCard.Width - padX - labelW, noteY, labelW, Px(16)),
                    DashboardPalette.Muted, tf);
            }
            finally
            {
                f.Dispose();
            }
        }

        private void PaintMetricDividers(object sender, PaintEventArgs e)
        {
            using (var ink = new SolidBrush(DashboardPalette.Line))
            {
                foreach (Rectangle line in metricDividers)
                    if (!line.IsEmpty && line.IntersectsWith(e.ClipRectangle)) e.Graphics.FillRectangle(ink, line);
            }
        }

        private static void SetMetricBounds(Control control, int x, int y, int width, int height)
        {
            if (control != null)
            {
                control.SetBounds(x, y, width, height);
            }
        }

        private bool IsOnDemandProxyActive()
        {
            lock (onDemandProxyGate)
            {
                return onDemandProxy != null && onDemandProxy.IsRunning;
            }
        }

        private bool IsStandbySleeping()
        {
            return onDemandWakeEnabled && IsOnDemandProxyActive() && !running && !busy;
        }

        // True only while StopServiceAsync(true) is tearing down the engine into
        // proxy standby. busy/running are still mid-transition there, so
        // IsStandbySleeping() is false until the finally block completes.
        private bool stoppingToStandby;

        private int ActiveEnginePort()
        {
            return engineInternalPort > 0 ? engineInternalPort : ServerEndpoint.Port;
        }

        private string ActiveEngineBaseUrl()
        {
            return ServerEndpoint.BaseUrlFor(ActiveEnginePort());
        }

        private bool EnginePortOpen(int timeoutMs = 700)
        {
            if (IsOnDemandProxyActive())
            {
                if (engineInternalPort <= 0) return false;
                return PortOpen(engineInternalPort, timeoutMs);
            }
            return PortOpen(ServerEndpoint.Port, timeoutMs);
        }

        private int GetProxyUpstreamPort()
        {
            if (!running || busy) return 0;
            int port = engineInternalPort;
            if (port <= 0 || port == ServerEndpoint.Port) return 0;
            return port;
        }

        private string GetProxyLanApiKey()
        {
            if (!lanShareEnabled) return "";
            string key = (lanServiceApiKey ?? lanApiKey ?? "").Trim();
            return key;
        }

        private void OnProxyActivity()
        {
            lastServiceActivityUtc = DateTime.UtcNow;
        }

        private OnDemandWakeStatus BuildProxyWakeStatus()
        {
            bool ready = running && loaded && engineInternalPort > 0 && !busy;
            string state;
            int progress = 0;
            string stage = "";
            string error = "";
            if (ready)
            {
                state = "ready";
                progress = 100;
                stage = UiLanguage.T("服务已就绪", "Service ready");
            }
            else if (busy || showingStartup || (running && !loaded))
            {
                state = "waking";
                int pct = (int)Math.Round(startupLastPercent);
                progress = Math.Max(8, Math.Min(99, pct > 0 ? pct : 15));
                stage = startupStage != null && !string.IsNullOrWhiteSpace(startupStage.Text)
                    ? startupStage.Text
                    : UiLanguage.T("正在唤醒模型…", "Waking model…");
            }
            else if (!string.IsNullOrWhiteSpace(lastWakeFailureMessage))
            {
                state = "failed";
                progress = 0;
                error = lastWakeFailureMessage;
                stage = UiLanguage.T("唤醒失败", "Wake failed");
            }
            else
            {
                state = "sleeping";
                progress = 0;
                stage = UiLanguage.T("休眠待命", "Standby");
            }
            return new OnDemandWakeStatus
            {
                State = state,
                Progress = progress,
                Stage = stage,
                Model = !string.IsNullOrWhiteSpace(modelDisplayName) ? modelDisplayName : (modelId ?? "Basalt"),
                Error = error,
                English = UiLanguage.English
            };
        }

        private bool EnsureOnDemandProxyRunning(bool forceRebind = false)
        {
            if (!onDemandWakeEnabled || IsDisposed || Disposing) return false;
            OnDemandProxy oldToDispose = null;
            lock (onDemandProxyGate)
            {
                if (!forceRebind && onDemandProxy != null && onDemandProxy.IsRunning &&
                    onDemandProxy.ListenPort == ServerEndpoint.Port &&
                    onDemandProxy.ListenAnyAddress == lanShareEnabled)
                {
                    return true;
                }
                oldToDispose = onDemandProxy;
                onDemandProxy = null;
            }
            if (oldToDispose != null)
            {
                try { oldToDispose.Dispose(); } catch { }
            }

            if (lanShareEnabled && string.IsNullOrWhiteSpace(lanApiKey))
            {
                try { EnsureLanApiKey(true); } catch { }
            }

            if (!running && !ServerEndpoint.IsFree(ServerEndpoint.Port))
            {
                int free = ServerEndpoint.FirstFree(ServerEndpoint.Port);
                if (free > 0 && free != ServerEndpoint.Port)
                {
                    int prev = ServerEndpoint.Port;
                    ServerEndpoint.Use(free);
                    UpdateEndpointText();
                    try { AgentPresets.Retarget(prev, free); } catch { }
                    SavePreferences();
                }
            }

            try
            {
                var created = new OnDemandProxy(
                    ServerEndpoint.Port,
                    lanShareEnabled,
                    GetProxyUpstreamPort,
                    HandleProxyWakeRequestAsync,
                    BuildProxyWakeStatus,
                    GetProxyLanApiKey,
                    OnProxyActivity);
                lock (onDemandProxyGate)
                {
                    if (IsDisposed || Disposing || !onDemandWakeEnabled)
                    {
                        try { created.Dispose(); } catch { }
                        return false;
                    }
                    onDemandProxy = created;
                }
                lastWakeFailureMessage = null;
                if (lanShareEnabled)
                {
                    lanServiceStateKnown = true;
                    lanServiceShareEnabled = created.ListenAnyAddress;
                    lanServiceApiKey = created.ListenAnyAddress ? lanApiKey : null;
                }
                else if (!running)
                {
                    lanServiceStateKnown = true;
                    lanServiceShareEnabled = false;
                    lanServiceApiKey = null;
                }
                UpdateLanShareButton();
                return true;
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Warn(DiagnosticsArea.Service, "按需唤醒代理", "启动失败",
                    "无法监听端口 " + ServerEndpoint.Port + "：" + ex.Message, ex.ToString());
                return false;
            }
        }

        private void StopOnDemandProxy()
        {
            OnDemandProxy toDispose;
            lock (onDemandProxyGate)
            {
                toDispose = onDemandProxy;
                onDemandProxy = null;
            }
            if (toDispose != null)
            {
                try { toDispose.Dispose(); } catch { }
            }
            if (!running)
            {
                ClearActualLanState();
                UpdateLanShareButton();
            }
        }

        private void ApplyOnDemandWakePreferenceChange()
        {
            if (busy || IsDisposed || Disposing) return;
            if (onDemandWakeEnabled)
            {
                if (!running && !IsStandbySleeping())
                {
                    footerLabel.Text = UiLanguage.T(
                        "已开启请求自动唤醒 · 点击“启动服务”后生效",
                        "Wake-on-request enabled · takes effect after you start the service");
                    footerLabel.ForeColor = DashboardPalette.Muted;
                }
                else if (running && engineInternalPort <= 0)
                {
                    footerLabel.Text = UiLanguage.T(
                        "已开启请求自动唤醒 · 下次启动服务或空闲休眠后切换为按需代理模式",
                        "Wake-on-request enabled · will switch to on-demand proxy after next start or idle sleep");
                    footerLabel.ForeColor = DashboardPalette.Muted;
                }
            }
            else
            {
                if (!running)
                {
                    if (IsOnDemandProxyActive())
                    {
                        StopOnDemandProxy();
                        SetStopped();
                    }
                    footerLabel.Text = UiLanguage.T(
                        "已关闭请求自动唤醒",
                        "Wake-on-request disabled");
                    footerLabel.ForeColor = DashboardPalette.Muted;
                }
                else if (engineInternalPort > 0)
                {
                    footerLabel.Text = UiLanguage.T(
                        "已关闭请求自动唤醒 · 当前会话将在停止服务后切回直连模式",
                        "Wake-on-request disabled · current session will return to direct mode after stop");
                    footerLabel.ForeColor = DashboardPalette.Muted;
                }
            }
            UpdatePageHeaderStatus();
        }

        private void StopInternalEngineOnExit()
        {
            int port = engineInternalPort;
            engineInternalPort = 0;
            running = false;
            loaded = false;
            requestBusy = false;
            DeleteLanKeyFile();
            try
            {
                if (port > 0 && PortOpen(port, 150))
                {
                    int pid = FindPidByPort(port);
                    if (pid > 0)
                    {
                        using (var listener = Process.GetProcessById(pid))
                        {
                            if (ServiceIdentity.Matches(listener, root))
                            {
                                var psi = new ProcessStartInfo(
                                    Path.Combine(Environment.SystemDirectory, "taskkill.exe"),
                                    "/F /T /PID " + pid)
                                {
                                    UseShellExecute = false,
                                    CreateNoWindow = true
                                };
                                using (var stop = Process.Start(psi))
                                {
                                    if (stop != null) stop.WaitForExit(3500);
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            KillServerProcess();
            CompleteRunHistory("manual_stop", -1);
        }

        private Task<OnDemandWakeResult> HandleProxyWakeRequestAsync()
        {
            var tcs = new TaskCompletionSource<OnDemandWakeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (IsDisposed || Disposing || !IsHandleCreated)
            {
                tcs.TrySetResult(new OnDemandWakeResult
                {
                    Ready = false,
                    ErrorMessage = "Basalt Console is closing."
                });
                return tcs.Task;
            }
            try
            {
                BeginInvoke(new Action(async delegate
                {
                    try
                    {
                        if (running && engineInternalPort > 0 && !busy)
                        {
                            tcs.TrySetResult(new OnDemandWakeResult
                            {
                                Ready = true,
                                UpstreamPort = engineInternalPort
                            });
                            return;
                        }
                        int spin = 0;
                        while (busy && spin < 600 && !IsDisposed)
                        {
                            await Task.Delay(150);
                            spin++;
                        }
                        if (running && engineInternalPort > 0)
                        {
                            tcs.TrySetResult(new OnDemandWakeResult
                            {
                                Ready = true,
                                UpstreamPort = engineInternalPort
                            });
                            return;
                        }
                        if (!onDemandWakeEnabled || !IsOnDemandProxyActive())
                        {
                            tcs.TrySetResult(new OnDemandWakeResult
                            {
                                Ready = false,
                                ErrorMessage = UiLanguage.T("按需唤醒已关闭。", "Wake-on-request is disabled.")
                            });
                            return;
                        }
                        await StartServiceAsync(true);
                        if (running && engineInternalPort > 0)
                        {
                            tcs.TrySetResult(new OnDemandWakeResult
                            {
                                Ready = true,
                                UpstreamPort = engineInternalPort
                            });
                        }
                        else
                        {
                            string err = !string.IsNullOrWhiteSpace(lastWakeFailureMessage)
                                ? lastWakeFailureMessage
                                : (lastStartupFailure != null && !string.IsNullOrWhiteSpace(lastStartupFailure.Cause)
                                    ? lastStartupFailure.Cause
                                    : UiLanguage.T("自动唤醒引擎失败，请查看控制台运行日志。",
                                        "Failed to wake the engine; check the console run log."));
                            tcs.TrySetResult(new OnDemandWakeResult
                            {
                                Ready = false,
                                ErrorMessage = err
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetResult(new OnDemandWakeResult
                        {
                            Ready = false,
                            ErrorMessage = ex.Message
                        });
                    }
                }));
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(new OnDemandWakeResult
                {
                    Ready = false,
                    ErrorMessage = ex.Message
                });
            }
            return tcs.Task;
        }

        private void AssignProxyEngineJob(Process process)
        {
            if (process == null) return;
            try
            {
                if (proxyEngineJob == null || !proxyEngineJob.IsValid)
                {
                    if (proxyEngineJob != null) proxyEngineJob.Dispose();
                    proxyEngineJob = new EngineProcessJob();
                }
                proxyEngineJob.Assign(process);
            }
            catch
            {
            }
        }

        private int EffectiveAutoStopSeconds()
        {
            if (autoStopSeconds > 0) return autoStopSeconds;
            return autoStopMinutes > 0 ? autoStopMinutes * 60 : 0;
        }

        private string FormatIdleCountdownSuffix()
        {
            int limitSec = EffectiveAutoStopSeconds();
            if (limitSec <= 0 || busy || requestBusy || lastServiceActivityUtc == default(DateTime))
            {
                return "";
            }
            double remainingSec = limitSec - (DateTime.UtcNow - lastServiceActivityUtc).TotalSeconds;
            if (remainingSec <= 0)
            {
                return onDemandWakeEnabled
                    ? UiLanguage.T(" · 即将休眠", " · sleeping soon")
                    : UiLanguage.T(" · 即将停止", " · stopping soon");
            }
            if (remainingSec < 60.0)
            {
                int secs = Math.Max(1, (int)Math.Ceiling(remainingSec));
                return onDemandWakeEnabled
                    ? UiLanguage.T(" · " + secs + " 秒后休眠", " · sleeps in " + secs + "s")
                    : UiLanguage.T(" · " + secs + " 秒后停止", " · stops in " + secs + "s");
            }
            int mins = (int)Math.Ceiling(remainingSec / 60.0);
            return onDemandWakeEnabled
                ? UiLanguage.T(" · 约 " + mins + " 分钟后休眠", " · sleeps in ~" + mins + "m")
                : UiLanguage.T(" · 约 " + mins + " 分钟后停止", " · stops in ~" + mins + "m");
        }

        private string FormatRunningDetailText()
        {
            string baseText = UiLanguage.T(
                (requestBusy ? "运行中 · 正在生成" : "运行中 · 空闲") + " · 端口 " + ServerEndpoint.Port,
                (requestBusy ? "Running · generating" : "Running · idle") + " · Port " + ServerEndpoint.Port);
            return baseText + FormatIdleCountdownSuffix();
        }

        private TrayServiceAction BuildTrayServiceAction()
        {
            if (IsDisposed || Disposing || !onDemandWakeEnabled) return null;
            if (running)
            {
                return new TrayServiceAction
                {
                    Label = UiLanguage.T("立即休眠释放显存", "Sleep now (free VRAM)"),
                    Enabled = !busy,
                    Invoke = delegate
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            BeginInvoke(new Action(async delegate { await StopServiceAsync(true); }));
                        }
                    }
                };
            }
            if (IsStandbySleeping())
            {
                return new TrayServiceAction
                {
                    Label = UiLanguage.T("立即唤醒模型", "Wake model now"),
                    Enabled = !busy,
                    Invoke = delegate
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            BeginInvoke(new Action(async delegate { await StartServiceAsync(false); }));
                        }
                    },
                    SecondaryLabel = UiLanguage.T("停止服务（释放端口）", "Stop service (release port)"),
                    SecondaryInvoke = delegate
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            BeginInvoke(new Action(async delegate { await StopServiceAsync(false); }));
                        }
                    }
                };
            }
            return null;
        }

        private void UpdateLanShareButton()
        {
            if (lanShareButton == null)
            {
                return;
            }
            bool standbyProxy = IsStandbySleeping() || stoppingToStandby;
            bool known = (running || standbyProxy) && lanServiceStateKnown;
            bool effective = known && lanServiceShareEnabled;
            bool pending = known ? lanServiceShareEnabled != lanShareEnabled : lanShareEnabled;
            bool lanClosing = effective && pending;
            bool lanWaiting = pending && !effective;

            lanShareButton.Text = UiLanguage.T("局域网共享", "LAN sharing");

            string lanText;
            if (effective && !pending) lanText = UiLanguage.T("局域网已开启", "LAN on");
            else if (lanClosing) lanText = UiLanguage.T("局域网仍开启（待关闭）", "LAN still on (closing)");
            else if (lanWaiting) lanText = UiLanguage.T("局域网待应用", "LAN pending");
            else lanText = UiLanguage.T("局域网已关闭", "LAN off");

            lanShareButton.AccessibleName = lanText;

            if (effective && !pending)
            {
                lanShareButton.BadgeText = UiLanguage.T("开", "ON");
                lanShareButton.BadgeColor = DashboardPalette.Green;
            }
            else if (lanClosing)
            {
                lanShareButton.BadgeText = UiLanguage.T("待关闭", "Off");
                lanShareButton.BadgeColor = DashboardPalette.Warning;
            }
            else if (lanWaiting)
            {
                lanShareButton.BadgeText = UiLanguage.T("待", "···");
                lanShareButton.BadgeColor = DashboardPalette.Warning;
            }
            else
            {
                lanShareButton.BadgeText = "";
            }
            if (footerTip != null) footerTip.SetToolTip(lanShareButton, lanShareButton.AccessibleName);
            lanShareButton.Invalidate();
            SyncLanCompanionService(effective);
            PageBranch lanBranch;
            if (pageBranches != null && pageBranches.TryGetValue("lanShare", out lanBranch) &&
                lanBranch != null && lanBranch.Stack.Count > 0)
            {
                var lanPage = lanBranch.Stack[0].Page as LanShareForm;
                if (lanPage != null && !lanPage.IsDisposed)
                {
                    lanPage.SyncServiceStatus(running || standbyProxy, effective, known, ServerEndpoint.Port, modelId);
                }
            }
        }

        private LanCompanionService GetLanCompanionService()
        {
            lock (lanCompanionGate)
            {
                return lanCompanion;
            }
        }

        private LanCompanionState BuildLanCompanionState()
        {
            bool standbyProxy = IsStandbySleeping() || stoppingToStandby;
            bool known = (running || standbyProxy) && lanServiceStateKnown;
            bool active = known && lanServiceShareEnabled;
            string key = active ? ((lanServiceApiKey ?? lanApiKey ?? "").Trim()) : "";
            string model = !string.IsNullOrWhiteSpace(modelId)
                ? modelId.Trim()
                : (selectedModelAlias ?? "").Trim();
            string hostName = "";
            try { hostName = Environment.MachineName; } catch { }
            return new LanCompanionState
            {
                ApiPort = ServerEndpoint.Port,
                ApiKey = key,
                ModelName = model,
                Running = running || standbyProxy,
                LanActive = active,
                HostName = hostName
            };
        }

        private void PollLanPairingPrompt()
        {
            if (lanPairPromptOpen || IsDisposed || Disposing) return;
            Form activeForm = Form.ActiveForm;
            if (activeForm != null && activeForm != this) return;
            LanCompanionService companion = GetLanCompanionService();
            if (companion == null) return;
            LanPairRequest request = companion.NextPendingPairingPrompt();
            if (request == null) return;
            lanPairPromptOpen = true;
            bool allow = false;
            try
            {
                if (TrayHost.Background)
                {
                    TrayHost.RestoreIfBackground();
                }
                if (!Visible) Show();
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Activate();
                string currentModel = !string.IsNullOrWhiteSpace(modelId)
                    ? modelId.Trim()
                    : (selectedModelAlias ?? "").Trim();
                using (var dialog = new LanPairDialog(request, currentModel))
                {
                    allow = dialog.ShowDialog(this) == DialogResult.OK;
                }
            }
            catch
            {
                allow = false;
            }
            finally
            {
                lanPairPromptOpen = false;
            }
            try { companion.ResolvePairing(request.RequestId, allow); } catch { }
        }

        private void SyncLanCompanionService(bool lanActive)
        {
            string activeKey = (lanServiceApiKey ?? lanApiKey ?? "").Trim();
            bool shouldRun = lanActive && activeKey.Length > 0 && !IsDisposed && !Disposing;
            LanCompanionService toDispose = null;
            lock (lanCompanionGate)
            {
                if (shouldRun)
                {
                    if (lanCompanion == null || !lanCompanion.IsRunning)
                    {
                        toDispose = lanCompanion;
                        lanCompanion = null;
                        try
                        {
                            lanCompanion = new LanCompanionService(BuildLanCompanionState);
                        }
                        catch
                        {
                            lanCompanion = null;
                        }
                    }
                }
                else if (lanCompanion != null)
                {
                    toDispose = lanCompanion;
                    lanCompanion = null;
                }
            }
            if (toDispose != null)
            {
                try { toDispose.Dispose(); } catch { }
            }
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
            if (EnginePortOpen())
            {
                int pid = FindPidByPort(ActiveEnginePort());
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
            footerLabel.ForeColor = DashboardPalette.Warning;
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
                        footerLabel.ForeColor = DashboardPalette.Warning;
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
                lastEngineCheckKey = "";
                lastBasaltUpdateCheckUtc = DateTime.MinValue;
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
                lastEngineCheckKey = "";
                lastBasaltUpdateCheckUtc = DateTime.MinValue;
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
                footerLabel.ForeColor = DashboardPalette.Warning;
            }
            else
            {
                footerLabel.Text = UiLanguage.T("配置完成 · 可以启动服务",
                    "Setup complete · ready to start");
                footerLabel.ForeColor = Color.FromArgb(78, 211, 154);
            }
        }

        private async Task ShowEngineTuningPageAsync()
        {
            UiSyncContext.Ensure();
            if (engineTuningOpening)
            {
                if (HasOpenPrimaryPage("tuning"))
                    NavigateToPrimary("tuning", null,
                        UiLanguage.T("性能调优", "Performance tuning"), tuningButton);
                return;
            }
            if (busy || IsSetupBlocking || updateInProgress || launcherUpdateInProgress || HasActiveModalPage())
                return;
            if (string.IsNullOrWhiteSpace(root) || !RuntimeLayout.IsRoot(root))
            {
                footerLabel.ForeColor = DashboardPalette.Warning;
                footerLabel.Text = UiLanguage.T("请先配置 Basalt 运行目录。", "Configure a Basalt runtime folder first.");
                return;
            }
            if (string.IsNullOrWhiteSpace(selectedModelPath) || !File.Exists(selectedModelPath))
            {
                footerLabel.ForeColor = DashboardPalette.Warning;
                footerLabel.Text = UiLanguage.T("请先在配置向导中选择模型。", "Choose a model in the setup wizard first.");
                return;
            }
            string target = Path.GetFullPath(root);
            string path = selectedModelPath;
            string alias = selectedModelAlias;
            engineTuningOpening = true;
            try
            {
                EngineTuning tuning = EngineTuning.Load(target, path, alias);
                if (tuning == null)
                    throw new InvalidOperationException(UiLanguage.T("没有找到可用的性能配置。", "No usable performance profile was found."));
                tuning.TuningContext = SetupWizardForm.ContextTokens[ContextPresets.Correct(tuning.ModelInfo, selectedContext)];
                EngineTuning capturedInitial = null, capturedEdited = null;
                string capturedProfile = "";
                EngineTuning capturedProfileTuning = null;
                using (var dialog = new EngineTuningForm(target, path, tuning, alias))
                {
                    dialog.FormClosed += delegate
                    {
                        capturedInitial = dialog.InitialValues;
                        capturedEdited = dialog.EditedValues;
                        capturedProfile = dialog.StagedAutoProfile;
                        capturedProfileTuning = dialog.StagedAutoProfileTuning;
                    };
                    DialogResult result = await ShowPageForResultAsync(dialog, "tuning",
                        UiLanguage.T("性能调优", "Performance tuning"), tuningButton);
                    if (result != DialogResult.OK) return;
                }
                bool tuningChanged = capturedEdited != null && capturedInitial != null &&
                    !capturedInitial.SameSettings(capturedEdited);
                bool profileChanged = !string.IsNullOrEmpty(capturedProfile) && capturedProfileTuning != null;
                if (!tuningChanged && !profileChanged)
                {
                    footerLabel.ForeColor = DashboardPalette.Muted;
                    footerLabel.Text = UiLanguage.T("性能调优未修改", "Tuning unchanged");
                    return;
                }
                var snapshots = CapturePresetSnapshots(target);
                snapshots.Add(CaptureFile(LauncherStorage.PrefsWritePath));
                await ApplyServiceSettingsAsync(UiLanguage.T("性能调优", "Performance tuning"),
                    delegate
                    {
                        if (tuningChanged)
                        {
                            if (capturedEdited.Save(target, path, alias) == 0)
                                throw new IOException(UiLanguage.T("没有找到可写入的性能配置。",
                                    "No matching performance configuration."));
                        }
                        if (profileChanged)
                        {
                            try
                            {
                                BasaltModelInfo info = ContextPresets.Inspect(path);
                                if (info != null && info.Valid)
                                {
                                    EngineTuning persistedTuning = tuningChanged
                                        ? (EngineTuning.Load(target, path, alias) ?? capturedProfileTuning)
                                        : capturedProfileTuning;
                                    EngineTuning.SaveAutoProfileSelection(target, info, alias,
                                        capturedProfile, persistedTuning);
                                }
                            }
                            catch
                            {
                                // The profile label is cosmetic; the saved values are authoritative.
                            }
                        }
                    },
                    delegate
                    {
                        string restoreError;
                        RestorePresetSnapshots(snapshots, out restoreError);
                    });
            }
            catch (Exception ex)
            {
                FailureDialog.ShowError(this, UiLanguage.T("性能调优失败", "Performance tuning failed"), "",
                    ex, DiagnosticsArea.Config, null);
            }
            finally
            {
                engineTuningOpening = false;
            }
        }

        private async Task ShowSetupWizardAsync()
        {
            UiSyncContext.Ensure();
            if (setupOpen)
            {
                if (HasOpenPrimaryPage("setup"))
                {
                    NavigateToPrimary("setup", null, UiLanguage.T("配置向导", "Setup wizard"), setupButton);
                }
                else
                {
                    footerLabel.ForeColor = DashboardPalette.Muted;
                    footerLabel.Text = UiLanguage.T("正在应用配置，请稍候…", "Applying configuration…");
                }
                return;
            }
            if (busy)
            {
                return;
            }

            setupOpen = true;
            bool wizardSaved = false;
            try
            {
                bool langBefore = UiLanguage.English;
                int zoomBefore = UiZoom.Percent;
                using (var wizard = new SetupWizardForm(root, selectedContext,
                    selectedModelPath, selectedModelAlias))
                {
                    DialogResult wizardResult = await ShowPageForResultAsync(wizard, "setup",
                        UiLanguage.T("配置向导", "Setup wizard"), setupButton);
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
                    bool needsRestart = change;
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
                    wizardSaved = true;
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
                footerLabel.ForeColor = DashboardPalette.Warning;
            }
            else if (wizardSaved)
            {
                Task _ = CheckForUpdatesAsync(false);
            }
            ApplyLanguage();
        }

        public void ApplyB3Theme()
        {
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            if (logoBox != null) logoBox.BackColor = Color.Transparent;
            if (titleLabel != null)
            {
                titleLabel.BackColor = Color.Transparent;
                titleLabel.ForeColor = DashboardPalette.Ink;
            }
            if (statusLabel != null) statusLabel.BackColor = Color.Transparent;
            if (modeLabel != null)
            {
                modeLabel.BackColor = Color.Transparent;
                modeLabel.ForeColor = DashboardPalette.Muted;
            }
            if (resourcesTitleLabel != null)
            {
                resourcesTitleLabel.BackColor = Color.Transparent;
                resourcesTitleLabel.ForeColor = DashboardPalette.Ink;
            }
            if (deviceSummaryLabel != null)
            {
                deviceSummaryLabel.BackColor = Color.Transparent;
                deviceSummaryLabel.ForeColor = DashboardPalette.Muted;
            }
            if (footerLabel != null) footerLabel.BackColor = Color.Transparent;
            if (detailLabel != null) detailLabel.ForeColor = DashboardPalette.Muted;
            if (prefillNoteLabel != null) prefillNoteLabel.ForeColor = DashboardPalette.Muted;
            if (startupStage != null) startupStage.ForeColor = DashboardPalette.Ink;
            if (startupPercent != null) startupPercent.ForeColor = DashboardPalette.Accent;
            if (startupSubtitle != null) startupSubtitle.ForeColor = DashboardPalette.Muted;
            if (startupElapsed != null) startupElapsed.ForeColor = DashboardPalette.Muted;
            if (startupFeedback != null) startupFeedback.ForeColor = DashboardPalette.Muted;
            if (startupLogLink != null)
            {
                startupLogLink.BackColor = Color.Transparent;
                startupLogLink.LinkColor = DashboardPalette.Accent;
                startupLogLink.ActiveLinkColor = DashboardPalette.Accent;
                startupLogLink.VisitedLinkColor = DashboardPalette.Accent;
                startupLogLink.DisabledLinkColor = DashboardPalette.Muted;
            }
            if (startupMilestones != null) startupMilestones.ApplyPalette();
            if (launcherUpdateNotice != null)
            {
                launcherUpdateNotice.Invalidate();
            }
            if (statusDot != null && statusLabel != null)
            {
                bool standby = IsStandbySleeping();
                Color dotCol = lastState != null && running
                    ? (loaded ? DashboardPalette.Green : DashboardPalette.Warning)
                    : (showingStartup || busy ? DashboardPalette.Warning
                        : (standby ? DashboardPalette.Accent : DashboardPalette.Muted));
                statusDot.DotColor = dotCol;
                statusLabel.ForeColor = showingStartup || busy
                    ? DashboardPalette.Warning
                    : (running ? (loaded ? DashboardPalette.Green : DashboardPalette.Warning)
                        : (standby ? DashboardPalette.Accent : DashboardPalette.Muted));
            }
            UpdateLanShareButton();
            UpdateAutoStopButton();
            if (pageHeaderPanel != null)
            {
                pageHeaderPanel.BackColor = DashboardPalette.WorkspaceBack;
                pageHost.BackColor = DashboardPalette.WorkspaceBack;
                pageTitleLabel.ForeColor = DashboardPalette.Ink;
                pageBackButton.BackColor = DashboardPalette.WorkspaceBack;
                pageStatusButton.BackColor = DashboardPalette.WorkspaceBack;
                pageHeaderPanel.Invalidate(true);
            }
            ApplyThemeToCachedPages();
            ApplyWindowTheme(true);
            Invalidate(true);
        }

        private void ShowSettingsDialog()
        {
            if (settingsOpen)
            {
                NavigateToPrimary("settings", null, UiLanguage.T("设置", "Settings"), settingsButton);
                return;
            }
            if (busy || updateInProgress || launcherUpdateInProgress)
            {
                return;
            }
            if (HasActiveModalPage()) return;
            settingsOpen = true;
            bool opened = false;
            try
            {
                opened = NavigateToPrimary("settings", delegate
                {
                    var dialog = new SettingsForm(
                        UiLanguage.English,
                        TrayHost.CloseToTray,
                        UiZoom.Percent,
                        PerformanceOverlayPreference.Enabled,
                        openWebOnStart);
                    settingsPage = dialog;
                    dialog.AutoStopPolicyLocked = busy;
                    dialog.SettingsSaved += delegate(SettingsForm saved)
                    {
                        int previousAutoStopSec = EffectiveAutoStopSeconds();
                        bool previousWake = onDemandWakeEnabled;
                        openWebOnStart = saved.SelectedOpenWebOnStart;
                        onDemandWakeEnabled = saved.SelectedOnDemandWake;
                        if (saved.SelectedAutoStopSeconds != previousAutoStopSec)
                        {
                            LoadAutoStopPreference();
                            lastServiceActivityUtc = DateTime.UtcNow;
                        }
                        if (onDemandWakeEnabled != previousWake)
                        {
                            ApplyOnDemandWakePreferenceChange();
                        }
                    };
                    dialog.FormClosed += delegate
                    {
                        if (ReferenceEquals(settingsPage, dialog)) settingsPage = null;
                        settingsOpen = false;
                        InvalidateEngineRecoveryContext();
                        UpdatePageHeaderStatus();
                    };
                    return dialog;
                }, UiLanguage.T("设置", "Settings"), settingsButton);
            }
            finally
            {
                if (!opened)
                {
                    settingsOpen = false;
                    settingsPage = null;
                }
            }
        }

        private void OpenMaintenancePage()
        {
            if (!pageShellReady || IsDisposed) return;
            if (maintenancePage != null && !maintenancePage.IsDisposed)
            {
                // A logs page may be above maintenance. Pop it through the ordinary
                // close path so Back cannot reopen a stale child above its parent.
                if (activePageEntry != null && activePageEntry.Page is LogTableForm &&
                    ActiveBranch != null && ActiveBranch.Stack.Count > 1 &&
                    ActiveBranch.Stack[ActiveBranch.Stack.Count - 2].Page == maintenancePage)
                    activePageEntry.Page.Close();
                BringExistingPage(maintenancePage);
                maintenancePage.RefreshData();
                return;
            }
            var page = new MaintenancePage();
            page.ConsoleVersionProvider = delegate { return "v" + LauncherUpdateChecker.CurrentVersion; };
            page.EngineVersionProvider = delegate { return BasaltVersionLabel(); };
            page.ChannelProvider = MaintenanceChannelText;
            page.ConsoleUpdateReady = delegate { return pendingLauncherUpdate != null; };
            page.CheckConsoleUpdate = CheckLauncherUpdateFromMaintenanceAsync;
            page.CheckEngineUpdate = CheckEngineUpdateFromMaintenanceAsync;
            page.RecoveryAvailableProvider = delegate { return engineRecoveryOffered; };
            page.RecoveryReasonProvider = delegate
            {
                string tag = GetRecoveryTagForCurrentRoot();
                string reason = string.IsNullOrWhiteSpace(engineRecoveryReason)
                    ? UiLanguage.T("需要核对此版本的原始文件。本地使用不受影响。",
                        "Verify the original files for this version. Local use is unaffected.")
                    : engineRecoveryReason;
                if (!string.IsNullOrWhiteSpace(tag))
                    reason += UiLanguage.T("\n当前探测版本：" + tag + "。", "\nDetected version: " + tag + ".");
                return reason;
            };
            page.RecoverFromZip = RecoverEngineFromZipAsync;
            page.RecoverFromDownload = RecoverEngineFromDownloadAsync;
            page.CancelRecovery = CancelOfficialRecoveryOperation;
            page.OpenLogs = delegate
            {
                OpenLogsPage(serviceTrace == null ? DiagnosticsLog.LastOperationId : serviceTrace.Id,
                    DiagnosticsLog.LauncherLogPath(root));
            };
            page.FormClosed += delegate
            {
                if (ReferenceEquals(maintenancePage, page)) maintenancePage = null;
            };
            maintenancePage = page;
            if (!OpenTransientPage(page, UiLanguage.T("版本与维护", "Versions & maintenance"), false, null))
            {
                maintenancePage = null;
            }
        }

        private string MaintenanceChannelText()
        {
            try
            {
                EngineChannelSnapshot channel = ValidationEngineChannel();
                if (channel == null) return UiLanguage.T("未检测", "Not detected");
                string label = UiLanguage.T(channel.LabelZh, channel.LabelEn);
                if (channel.IsCommunity) return label;
                if (channel.State == EngineChannelState.Confirmed &&
                    channel.Kind == EngineChannelKind.OfficialBlackwell)
                    return label;
                if (channel.State == EngineChannelState.Conflict)
                    return label + UiLanguage.T(" · 来源冲突", " · source conflict");
                if (channel.State == EngineChannelState.InstalledUnconfirmed)
                    return label + UiLanguage.T(" · 待核验", " · needs verification");
                return label;
            }
            catch
            {
                return UiLanguage.T("未检测", "Not detected");
            }
        }

        private async Task<string> CheckLauncherUpdateFromMaintenanceAsync()
        {
            if (busy || IsSetupBlocking || launcherUpdateInProgress || updateInProgress)
                return UiLanguage.T("当前任务完成后可检查更新。", "Finish the current operation before checking for updates.");
            if (launcherUpdateCheckRunning)
                return UiLanguage.T("正在检查控制台版本…", "Checking console version…");
            if (pendingLauncherUpdate != null)
            {
                await StartLauncherUpdateAsync();
                return launcherUpdateButton.Text;
            }
            bool failed = false;
            bool found = false;
            try
            {
                found = await CheckLauncherUpdateAsync(true);
                failed = launcherUpdateCheckFailed;
            }
            catch (Exception ex)
            {
                failed = true;
                return UiLanguage.T("暂时无法连接更新服务：", "Update service unavailable: ") + ex.Message;
            }
            if (found)
            {
                string tag = pendingLauncherUpdate != null ? pendingLauncherUpdate.Tag : "";
                return UiLanguage.T("发现控制台新版本 " + tag + "，点击「更新控制台」安装。",
                    "Console update " + tag + " available. Choose Update console to install.");
            }
            if (failed)
                return UiLanguage.T("暂时无法连接更新服务，请稍后重试。",
                    "Update service is temporarily unreachable. Try again later.");
            return UiLanguage.T("控制台 v" + LauncherUpdateChecker.CurrentVersion + " 已是最新。",
                "Control panel v" + LauncherUpdateChecker.CurrentVersion + " is up to date.");
        }

        private async Task<string> CheckEngineUpdateFromMaintenanceAsync()
        {
            await CheckForUpdatesAsync(true);
            if (IsDisposed) return "";
            if (engineRecoveryOffered)
            {
                string tag = GetRecoveryTagForCurrentRoot();
                return UiLanguage.T(
                    "需要核对此版本的原始文件。本地使用不受影响。" +
                        (string.IsNullOrWhiteSpace(tag) ? "" : "（探测版本 " + tag + "）"),
                    "Verify the original files for this version. Local use is unaffected." +
                        (string.IsNullOrWhiteSpace(tag) ? "" : " (detected " + tag + ")"));
            }
            string version = BasaltVersionLabel();
            if (basaltUpdateAvailable && !string.IsNullOrWhiteSpace(latestReleaseTag))
            {
                return UiLanguage.T("发现引擎新版本 " + latestReleaseTag + "；可在服务概览按提示确认更新。",
                    "Engine update " + latestReleaseTag + " is available; confirm the update from the overview.");
            }
            int successColor = Color.FromArgb(88, 101, 116).ToArgb();
            if (!string.IsNullOrWhiteSpace(footerLabel.Text) &&
                footerLabel.ForeColor.ToArgb() != successColor)
                return version + " · " + footerLabel.Text;
            return version + UiLanguage.T(" · 已是最新", " · up to date");
        }

        private string GetRecoveryTagForCurrentRoot()
        {
            try
            {
                EngineChannelSnapshot snapshot = engineChannel;
                if (snapshot == null || string.IsNullOrWhiteSpace(root) ||
                    !string.Equals(EngineChannelDetector.NormalizeRoot(snapshot.Root),
                        EngineChannelDetector.NormalizeRoot(root), StringComparison.OrdinalIgnoreCase))
                    snapshot = ValidationEngineChannel();
                string tag = OfficialEngineRecovery.SuggestedRecoveryTag(snapshot);
                if (string.IsNullOrWhiteSpace(tag) && engineChannel != null)
                    tag = OfficialEngineRecovery.SuggestedRecoveryTag(engineChannel);
                return tag ?? "";
            }
            catch
            {
                return "";
            }
        }

        private void CancelOfficialRecoveryOperation()
        {
            try
            {
                if (updateCancelSource != null && updateCancelAllowed)
                    updateCancelSource.Cancel();
            }
            catch
            {
            }
        }

        private async Task<string> RecoverEngineFromZipAsync()
        {
            if (IsDisposed) return "";
            if (updateInProgress || launcherUpdateInProgress || busy || IsSetupBlocking)
                throw new InvalidOperationException(UiLanguage.T(
                    "当前有其他任务正在运行，请稍后再试；未改动任何文件。",
                    "Another task is running; try again later. Nothing was changed."));
            string expectedRoot = root;
            if (string.IsNullOrWhiteSpace(expectedRoot) || !Directory.Exists(expectedRoot))
                throw new InvalidOperationException(UiLanguage.T(
                    "当前引擎目录不存在，无法核对。", "The current engine folder does not exist."));
            string zipPath = null;
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = UiLanguage.T("选择原版官方 ZIP", "Choose original official ZIP");
                dialog.Filter = "Basalt 官方 ZIP (*.zip)|*.zip|" +
                    UiLanguage.T("所有文件", "All files") + " (*.*)|*.*";
                dialog.CheckFileExists = true;
                dialog.Multiselect = false;
                dialog.RestoreDirectory = true;
                dialog.InitialDirectory = expectedRoot;
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return UiLanguage.T("已取消选择 ZIP，当前目录未改动。",
                        "ZIP selection cancelled; nothing was changed.");
                zipPath = dialog.FileName;
            }
            if (IsDisposed || !Directory.Exists(expectedRoot)) return "";
            int revision = basaltStatusRevision;
            int contextGeneration = engineContextGeneration;
            if (!IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration))
                throw new InvalidOperationException(UiLanguage.T(
                    "引擎目录已变化，请重新检查后再试；未改动任何文件。",
                    "The engine folder changed; check again. Nothing was changed."));
            OfficialRecoveryOutcome outcome = await RunOfficialRecoveryAsync(expectedRoot,
                delegate(CancellationToken token, Action<int, long, long> progress)
                {
                    return OfficialEngineRecovery.RecoverFromLocalZip(expectedRoot, zipPath, token,
                        delegate { return IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration); });
                }, revision, contextGeneration,
                delegate(string text)
                {
                    if (!IsDisposed && maintenancePage != null && !maintenancePage.IsDisposed)
                        maintenancePage.SetRecoveryStatus(text, DashboardPalette.Warning);
                });
            return await CompleteOfficialRecoveryAsync(outcome, expectedRoot, revision, contextGeneration);
        }

        private async Task<string> RecoverEngineFromDownloadAsync()
        {
            if (IsDisposed) return "";
            if (updateInProgress || launcherUpdateInProgress || busy || IsSetupBlocking)
                throw new InvalidOperationException(UiLanguage.T(
                    "当前有其他任务正在运行，请稍后再试；未改动任何文件。",
                    "Another task is running; try again later. Nothing was changed."));
            string expectedRoot = root;
            if (string.IsNullOrWhiteSpace(expectedRoot) || !Directory.Exists(expectedRoot))
                throw new InvalidOperationException(UiLanguage.T(
                    "当前引擎目录不存在，无法核对。", "The current engine folder does not exist."));
            string tag = GetRecoveryTagForCurrentRoot();
            if (string.IsNullOrWhiteSpace(tag))
                throw new InvalidOperationException(UiLanguage.T(
                    "未探测到当前引擎的可用官方版本号，无法自动选择同版官方包；请选择已有原版 ZIP。",
                    "No usable official version was detected, so the matching package cannot be selected; choose the existing official ZIP instead."));
            int revision = basaltStatusRevision;
            int contextGeneration = engineContextGeneration;
            if (!IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration))
                throw new InvalidOperationException(UiLanguage.T(
                    "引擎目录已变化，请重新检查后再试；未改动任何文件。",
                    "The engine folder changed; check again. Nothing was changed."));
            BasaltReleaseAsset asset = null;
            OfficialRecoveryOutcome metadataOutcome = null;
            if (maintenancePage != null && !maintenancePage.IsDisposed)
                maintenancePage.SetRecoveryStatus(UiLanguage.T("正在读取官方发布清单…", "Reading official manifest…"),
                    DashboardPalette.Warning);
            updateInProgress = true;
            updateCancelSource = new CancellationTokenSource();
            updateCancelAllowed = true;
            CancellationToken metadataToken = updateCancelSource.Token;
            try
            {
                SetOperationBusy(true);
                BasaltReleaseAsset fetchedAsset = null;
                OfficialRecoveryOutcome fetchedOutcome = await AwaitUpdateCheck<OfficialRecoveryOutcome>(
                    delegate(CancellationToken ct)
                    {
                        BasaltReleaseAsset localAsset;
                        OfficialRecoveryOutcome result = OfficialEngineRecovery.FetchRecoveryAssetForDownload(
                            expectedRoot, tag, WindowsArchitecture.CurrentOs, ct, out localAsset);
                        if (result != null && result.Success) fetchedAsset = localAsset;
                        return result;
                    }, BasaltUpdateCheckTimeoutMs, "官方发布清单检查超时", metadataToken);
                if (metadataToken.IsCancellationRequested)
                    return UiLanguage.T("已取消下载核对，当前目录与设置未改动。",
                        "Download verification cancelled; nothing was changed.");
                if (fetchedOutcome != null && fetchedOutcome.Success) asset = fetchedAsset;
                else
                {
                    metadataOutcome = fetchedOutcome ??
                        OfficialEngineRecovery.ClassifyManifestFetchFailure(tag,
                            new InvalidOperationException("官方发布清单检查未返回结果"));
                }
            }
            catch (Exception ex)
            {
                if (metadataToken.IsCancellationRequested)
                    return UiLanguage.T("已取消下载核对，当前目录与设置未改动。",
                        "Download verification cancelled; nothing was changed.");
                metadataOutcome = OfficialEngineRecovery.ClassifyManifestFetchFailure(tag, ex);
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
                if (!IsDisposed) SetOperationBusy(false);
            }
            if (IsDisposed) return "";
            if (asset == null)
            {
                if (metadataOutcome == null)
                {
                    metadataOutcome = OfficialEngineRecovery.ClassifyManifestFetchFailure(
                        tag, new InvalidOperationException("无法读取官方发布清单。"));
                }
                footerLabel.ForeColor = DashboardPalette.Warning;
                footerLabel.Text = metadataOutcome.Code == "manifest_missing"
                    ? UiLanguage.T("该历史版本未提供官方签名清单，当前目录与设置未改动；旧目录可继续使用。",
                        "This historical release has no official signed manifest; nothing changed and the old folder can still be used.")
                    : UiLanguage.T("暂时无法验证官方版本，当前目录与设置未改动。",
                        "Verification temporarily unavailable; nothing was changed.");
                throw new InvalidOperationException(DescribeMetadataFailure(metadataOutcome, tag));
            }
            if (!IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration))
                throw new InvalidOperationException(UiLanguage.T(
                    "引擎目录已变化，请重新检查后再试；未改动任何文件。",
                    "The engine folder changed; check again. Nothing was changed."));
            if (!OfficialRecoveryDownloadConfirmForm.Ask(this, tag, asset))
                return UiLanguage.T("已取消下载核对，当前目录与设置未改动。",
                    "Download verification cancelled; nothing was changed.");
            if (IsDisposed) return "";
            if (!IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration))
                throw new InvalidOperationException(UiLanguage.T(
                    "引擎目录已变化，请重新检查后再试；未改动任何文件。",
                    "The engine folder changed; check again. Nothing was changed."));
            OfficialRecoveryOutcome outcome = await RunOfficialRecoveryAsync(expectedRoot,
                delegate(CancellationToken token, Action<int, long, long> progress)
                {
                    return OfficialEngineRecovery.RecoverFromVerifiedAsset(expectedRoot, tag, asset,
                        progress, token,
                        delegate { return IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration); });
                }, revision, contextGeneration,
                delegate(string text)
                {
                    if (!IsDisposed && maintenancePage != null && !maintenancePage.IsDisposed)
                        maintenancePage.SetRecoveryStatus(text, DashboardPalette.Warning);
                });
            return await CompleteOfficialRecoveryAsync(outcome, expectedRoot, revision, contextGeneration);
        }

        private string DescribeMetadataFailure(OfficialRecoveryOutcome outcome, string tag)
        {
            if (outcome == null) return UiLanguage.T("暂时无法验证官方版本，当前目录与设置未改动。",
                "Verification temporarily unavailable; nothing was changed.");
            if (outcome.MissingManifest || outcome.Code == "manifest_missing")
            {
                return UiLanguage.T(
                    "官方版本 " + tag + " 的 Release 未提供签名清单 release.json / release.json.minisig；当前目录、文件与设置均未改动。旧目录可继续使用，无需删除或替换；如需使用新版本，可在配置向导中用新的空目录安装已签名的官方最新版，并把模型目录指向原 models。",
                    "Official release " + tag + " does not publish the signed manifest release.json / release.json.minisig; nothing was changed. Keep using the old folder as-is, or install the signed latest official build into a new empty folder in Setup and point its model folder at the original models directory.");
            }
            if (outcome.Code == "manifest_invalid")
            {
                return string.IsNullOrWhiteSpace(outcome.ErrorZh)
                    ? UiLanguage.T("官方发布清单签名验证失败，当前目录与设置未改动。",
                        "Official release manifest signature verification failed; nothing was changed.")
                    : outcome.ErrorZh;
            }
            string detail = outcome.Error(UiLanguage.English);
            if (outcome.Temporary || outcome.Code == "manifest_unavailable")
            {
                return UiLanguage.T("暂时无法连接更新服务：", "Update service temporarily unavailable: ") +
                    detail;
            }
            return string.IsNullOrWhiteSpace(detail)
                ? UiLanguage.T("无法验证官方版本，当前目录与设置未改动。",
                    "Could not verify the official version; nothing was changed.") : detail;
        }

        private string DescribeRecoveryFailure(OfficialRecoveryOutcome outcome)
        {
            if (outcome == null) return UiLanguage.T("核对未返回结果，当前目录未改动。",
                "Verification returned no result; nothing was changed.");
            if (outcome.Code == "already_authenticated")
                return UiLanguage.T("当前目录已通过官方身份验证，无需重复核对。",
                    "This folder is already authenticated; no repeat verification is needed.");
            if (outcome.NotCandidate)
                return UiLanguage.T("当前目录状态已变化或不再符合官方核对条件，未改动任何文件。",
                    "The folder state changed or no longer qualifies for official verification; nothing was changed.");
            if (outcome.MissingManifest || outcome.Code == "manifest_missing")
                return DescribeMetadataFailure(outcome, outcome.Tag);
            string detail = outcome.Error(UiLanguage.English);
            return string.IsNullOrWhiteSpace(detail)
                ? UiLanguage.T("未能验证当前官方版本，当前目录与设置未改动。",
                    "Could not verify the current official version; nothing was changed.") : detail;
        }

        private async Task<string> CompleteOfficialRecoveryAsync(OfficialRecoveryOutcome outcome,
            string expectedRoot, int revision, int contextGeneration)
        {
            if (IsDisposed) return "";
            if (outcome == null)
                throw new InvalidOperationException(DescribeRecoveryFailure(null));
            if (outcome.Cancelled)
                return UiLanguage.T("已取消核对，当前目录与设置未改动。",
                    "Verification cancelled; nothing was changed.");
            if (!outcome.Success)
            {
                string failure = DescribeRecoveryFailure(outcome);
                footerLabel.ForeColor = DashboardPalette.Warning;
                footerLabel.Text = UiLanguage.T("核对未完成；当前目录未改动。", "Verification incomplete; nothing was changed.");
                DiagnosticsLog.Record(new DiagnosticsEntry
                {
                    Level = "WARN",
                    Area = DiagnosticsArea.Update,
                    Operation = "验证当前官方版本",
                    Stage = "失败",
                    Message = outcome.Code + ": " + failure,
                    Detail = "tag=" + (outcome.Tag ?? "") + "; root=" + expectedRoot
                });
                if (maintenancePage != null && !maintenancePage.IsDisposed) maintenancePage.RefreshData();
                throw new InvalidOperationException(failure);
            }
            EngineChannelSnapshot refreshed = await Task.Run(
                () => BasaltUpdateChecker.DetectChannel(expectedRoot, true));
            if (IsDisposed) return "";
            string normalizedExpected = EngineChannelDetector.NormalizeRoot(expectedRoot);
            if (refreshed == null || !refreshed.OfficialAuthenticated ||
                !string.Equals(EngineChannelDetector.NormalizeRoot(refreshed.Root),
                    normalizedExpected, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(UiLanguage.T(
                    "官方身份记录未能通过回读确认，当前目录保持未授权状态。",
                    "The official identity record did not pass read-back verification; the folder remains unauthorized."));
            }
            EngineUpdatePolicy verifiedPolicy = EngineChannelDetector.PolicyFor(refreshed);
            if (!verifiedPolicy.AllowOfficialCheck || !verifiedPolicy.AllowOfficialOverwrite)
            {
                throw new InvalidOperationException(UiLanguage.T(
                    "官方身份已记录，但更新策略复核未通过；已保持受限状态。",
                    "The official record was written but policy re-verification failed; updates remain restricted."));
            }
            bool sameRoot = !string.IsNullOrWhiteSpace(root) &&
                string.Equals(EngineChannelDetector.NormalizeRoot(root), normalizedExpected,
                    StringComparison.OrdinalIgnoreCase);
            if (sameRoot)
            {
                engineChannel = refreshed;
                localBasaltVersion = "v" + refreshed.CompatibleVersion.TrimStart('v', 'V');
                GpuInfo.Invalidate();
                engineRecoveryOffered = false;
                engineRecoveryReason = "";
                engineRecoveryTag = "";
                latestReleaseTag = null;
                latestBasaltPublishedAt = null;
                basaltUpdateAvailable = false;
                pendingCommunity = null;
                lastEngineCheckKey = "";
                lastBasaltUpdateCheckUtc = DateTime.MinValue;
                ApplyBasaltVersionLabel();
                RefreshUpdateNotice();
                if (maintenancePage != null && !maintenancePage.IsDisposed) maintenancePage.RefreshData();
                DiagnosticsLog.Record(new DiagnosticsEntry
                {
                    Level = "INFO",
                    Area = DiagnosticsArea.Update,
                    Operation = "验证当前官方版本",
                    Stage = "已恢复",
                    Message = "已验证当前目录与官方发布包核心文件一致，恢复官方更新资格",
                    Detail = "tag=" + outcome.Tag + "; mode=" + (outcome.Changed ? "recovered" : "already_authenticated") +
                        "; policy=official; " + refreshed.DiagnosticSummary()
                });
                // Continue the update query in the same user operation; no
                // auto-install happens and a real upgrade still asks first.
                await CheckForUpdatesAsync(true);
                if (IsDisposed) return "";
                if (basaltUpdateAvailable && !string.IsNullOrWhiteSpace(latestReleaseTag))
                {
                    return UiLanguage.T("已恢复官方身份，发现引擎新版本 " + latestReleaseTag +
                        "；可在服务概览按提示确认更新。",
                        "Official identity restored; engine update " + latestReleaseTag +
                        " is available. Confirm from the overview.");
                }
                int successColor = Color.FromArgb(88, 101, 116).ToArgb();
                if (footerLabel.ForeColor.ToArgb() != successColor &&
                    !string.IsNullOrWhiteSpace(footerLabel.Text) &&
                    footerLabel.ForeColor == DashboardPalette.Warning)
                {
                    return UiLanguage.T("已恢复官方身份；", "Official identity restored; ") + footerLabel.Text;
                }
                string version = BasaltVersionLabel();
                return UiLanguage.T("已恢复官方身份，" + version + " 已是最新。",
                    "Official identity restored; " + version + " is up to date.");
            }
            return UiLanguage.T("已验证官方身份 " + outcome.Tag + "；当前页面已切换到其他目录，未更新当前页状态。",
                "Verified official identity " + outcome.Tag + "; the page now points at another folder.");
        }

        internal bool SidebarCollapsed { get { return sidebarCollapsed; } }
        internal B3SidebarToggle SidebarToggleButton { get { return sidebarToggle; } }

        /// <summary>
        /// B3-III sidebar collapse. Instant, single-pass relayout (no frame-by-frame
        /// snapshots). The toggle never moves; the main content column expands into
        /// the freed width and header content shifts left to clear the toggle.
        /// </summary>
        internal void SetSidebarCollapsed(bool collapsed)
        {
            if (sidebarCollapsed == collapsed) return;
            // Close popups anchored to the old geometry before moving; no selection commits.
            if (contextPopup != null && !contextPopup.IsDisposed && contextPopup.Visible)
            {
                ContextSelectorPopup openPopup = contextPopup;
                contextPopup = null;
                openPopup.Close();
            }
            Control focused = FindDeepFocused(this);
            bool focusWasInSidebar = IsSidebarControl(focused);
            sidebarCollapsed = collapsed;
            if (sidebarToggle != null) sidebarToggle.Expanded = !collapsed;
            ApplySidebarVisibility();
            UpdateSidebarToggleText();
            if (mainLayoutReady && IsHandleCreated)
            {
                ApplyResponsiveLayout();
            }
            if (collapsed && focusWasInSidebar && sidebarToggle != null &&
                sidebarToggle.Visible && sidebarToggle.Enabled && sidebarToggle.CanFocus)
            {
                sidebarToggle.Focus();
            }
            if (sidebarToggle != null) sidebarToggle.Invalidate();
            Invalidate(true);
        }

        private static Control FindDeepFocused(Control root)
        {
            Control current = root;
            while (current is ContainerControl)
            {
                Control next = ((ContainerControl)current).ActiveControl;
                if (next == null || next == current) break;
                current = next;
            }
            return current == root ? null : current;
        }

        private bool IsSidebarControl(Control control)
        {
            if (control == null) return false;
            return control == overviewButton || control == historyButton || control == modelLibraryButton ||
                   control == gpuButton || control == agentButton || control == lanShareButton ||
                   control == tuningButton || control == setupButton || control == settingsButton ||
                   control == launcherUpdateButton || control == updateButton ||
                   control == sidebarToggle || control == logoBox || control == titleLabel;
        }

        /// <summary>
        /// Sidebar (row) visibility follows the collapsed state only; Enabled and
        /// business permissions are untouched. Restoring never resurrects a row
        /// that was hidden for another reason because all rows derive from this
        /// single condition.
        /// </summary>
        private void ApplySidebarVisibility()
        {
            bool showBrand = !sidebarCollapsed;
            if (logoBox != null) logoBox.Visible = showBrand;
            if (titleLabel != null) titleLabel.Visible = showBrand;
            B3NavButton[] navs = { overviewButton, historyButton, modelLibraryButton, gpuButton, agentButton,
                lanShareButton, tuningButton, setupButton, settingsButton };
            for (int i = 0; i < navs.Length; i++)
            {
                if (navs[i] == null) continue;
                navs[i].Compact = sidebarCollapsed;
                navs[i].Visible = true;
                navs[i].TabStop = true;
                navs[i].Invalidate();
            }
            // Version cards remain visible in both expanded sidebar and the
            // collapsed icon rail; click checks/downloads updates as before.
            if (launcherUpdateButton != null)
            {
                launcherUpdateButton.Compact = sidebarCollapsed;
                launcherUpdateButton.Visible = true;
                launcherUpdateButton.TabStop = true;
                launcherUpdateButton.Invalidate();
            }
            if (updateButton != null)
            {
                updateButton.Compact = sidebarCollapsed;
                updateButton.Visible = true;
                updateButton.TabStop = true;
                updateButton.Invalidate();
            }
        }

        private void UpdateSidebarToggleText()
        {
            if (sidebarToggle == null) return;
            string label = sidebarCollapsed
                ? UiLanguage.T("展开侧栏", "Expand sidebar")
                : UiLanguage.T("收起侧栏", "Collapse sidebar");
            sidebarToggle.AccessibleName = label;
            sidebarToggle.AccessibleDescription = label;
            if (footerTip != null) footerTip.SetToolTip(sidebarToggle, label);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Rectangle rect = ClientRectangle;
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return;
            }
            int sideW = sidebarLayoutInitialized ? currentSideW : Px(165);
            using (var workBrush = new SolidBrush(DashboardPalette.WorkspaceBack))
            {
                e.Graphics.FillRectangle(workBrush, 0, 0, rect.Width, rect.Height);
            }
            if (sideW > 0)
            {
                using (var sideBrush = new SolidBrush(DashboardPalette.SidebarBack))
                {
                    e.Graphics.FillRectangle(sideBrush, 0, 0, sideW, rect.Height);
                }
            }
            B3Backdrop.PaintMainWindowGlow(e.Graphics, sideW, rect.Width, rect.Height, EffectiveScale);
            if (sideW <= 0) return;
            using (var lineBrush = new SolidBrush(DashboardPalette.Line))
            {
                int divX = currentSideDivX > 0 ? currentSideDivX : Px(21);
                int divW = Math.Max(1, sideW - divX * 2);
                e.Graphics.FillRectangle(lineBrush, sideW - 1, 0, 1, rect.Height);
                if (sidebarDividerTopY > 0)
                    e.Graphics.FillRectangle(lineBrush, divX, sidebarDividerTopY, divW, 1);
                if (sidebarDividerBottomY > 0)
                    e.Graphics.FillRectangle(lineBrush, divX, sidebarDividerBottomY, divW, 1);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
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
                footerLabel.ForeColor = DashboardPalette.Warning;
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
                footerLabel.ForeColor = DashboardPalette.Warning;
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
                if (contextChip != null && !contextChip.IsDisposed)
                {
                    contextChip.Expanded = false;
                }
                if (contextPopup == popup) contextPopup = null;
            };
            contextPopup = popup;

            popup.Location = PlaceContextPopup(anchor, popup.Size, bounds, gap);
            contextChip.Expanded = true;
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
                bool portOpen = await Task.Run(() => EnginePortOpen());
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
                        bool stillClosed = await Task.Run(() => !EnginePortOpen());
                        if (stillClosed && !busy)
                        {
                            // AI/debug tooling often stops and replaces the engine
                            // in one go. Give the endpoint a short window to come
                            // back before reporting a stop.
                            bool recovered = false;
                            for (int i = 0; i < 8; i++)
                            {
                                await Task.Delay(250);
                                if (EnginePortOpen())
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
                            TrayHost.Notify(UiLanguage.T(
                                "Basalt 服务运行中异常退出，详情见运行日志。",
                                "Basalt service exited unexpectedly; see the run log."), ToolTipIcon.Warning);
                        }
                    }
                    running = false;
                    loaded = false;
                    requestBusy = false;
                    lastState = null;
                    engineInternalPort = 0;
                    if (runtimeStopped && IsOnDemandProxyActive())
                    {
                        StopOnDemandProxy();
                    }
                    else if (!onDemandWakeEnabled && IsOnDemandProxyActive())
                    {
                        StopOnDemandProxy();
                    }
                    if (!IsStandbySleeping())
                    {
                        lanServiceShareEnabled = false;
                        lanServiceApiKey = null;
                        lanServiceStateKnown = false;
                    }
                    // Reuse the fresh prefetch sample captured during OnLoad so
                    // the CPU tile doesn't jump ~67 ms after opening.
                    if (initial && !force && startupPrefetchApplied && !wasRunning && !IsStandbySleeping())
                    {
                        startupPrefetchApplied = false;
                        return;
                    }
                    // Read local metrics before touching the UI so the stopped
                    // state and its metric tiles enter one frame together.
                    ServerState localSample = await ReadLocalMetricsSampleAsync();
                    UiPaint.Batch(mainCard, delegate
                    {
                        if (wasRunning || !idleMetricsInitialized || restoreUi || !startButton.Enabled || IsStandbySleeping())
                        {
                            SetStopped();
                            if (runtimeStopped)
                            {
                                detailLabel.Text = IsStandbySleeping()
                                    ? UiLanguage.T(
                                        "休眠待命 · 服务此前异常退出（详情见运行日志），下次请求可重新唤醒。",
                                        "Standby · service exited unexpectedly (see run log); next request can wake it.")
                                    : UiLanguage.T(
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
                        statusDot.DotColor = DashboardPalette.Warning;
                        statusLabel.Text = UiLanguage.T("未响应", "Unresponsive");
                        statusLabel.ForeColor = DashboardPalette.Warning;
                        phaseReadout.SetB3Readout("—", "—", "", "", false, false, false);
                        speedTrend.ServiceRunning = false;
                        detailLabel.Text = UiLanguage.T("服务未响应，重试中…",
                            "Service is running but unresponsive. Retrying…");
                        detailLabel.ForeColor = DashboardPalette.Warning;
                        ApplyServiceButton(true, true, UiLanguage.T("停止服务", "Stop service"));
                        openButton.Enabled = false;
                        gpuButton.Enabled = agentButton.Enabled = setupButton.Enabled = settingsButton.Enabled = true;
                        SetContextButtonsEnabled(!busy);
                        UpdatePerformanceOverlay(null);
                        ApplyResponsiveLayout();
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
            OnDemandProxy activeProxy;
            lock (onDemandProxyGate) { activeProxy = onDemandProxy; }
            if (activeProxy != null && activeProxy.LastActivityUtc > lastServiceActivityUtc)
            {
                lastServiceActivityUtc = activeProxy.LastActivityUtc;
            }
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
                    DashboardPalette.Warning,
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
                    DashboardPalette.Warning,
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
            settingsButton.Enabled = true;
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
            cpuMetric.ServiceRunning = running;
            UpdateGpuMetrics(sample);
            double ramTotal, ramFree;
            if (SystemMemory.TryRead(out ramTotal, out ramFree))
            {
                double ramUsed = Math.Max(0, ramTotal - ramFree);
                sample.RamUsed = ramUsed * 1024d * 1024d;
                sample.RamTotal = ramTotal * 1024d * 1024d;
                ramMetric.SetStructuredValue(
                    SystemMemory.FormatGiB(ramUsed),
                    " / " + SystemMemory.FormatGiB(ramTotal),
                    "");
                ramMetric.Ratio = ramTotal > 0 ? Math.Max(0, Math.Min(1, ramUsed / ramTotal)) : 0;
            }
            else
            {
                ramMetric.SetStructuredValue("—", "", "");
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

            cpuMetric.ServiceRunning = running;
            gpuMetric.ServiceRunning = running;
            gpuTempMetric.ServiceRunning = running;
            gpuPowerMetric.ServiceRunning = running;
            gpuMonitor.ServiceRunning = running;

            if (dual)
            {
                List<int> confirmed = null;
                try
                {
                    if (gpuCardPreference != null && gpuCardPreference.Count > 0)
                    {
                        confirmed = ResolveGpuCards(ContextPresets.Inspect(selectedModelPath), gpus, null);
                        if (confirmed == null || confirmed.Count < 2)
                        {
                            var filtered = new List<int>();
                            for (int i = 0; i < gpuCardPreference.Count; i++)
                            {
                                int wanted = gpuCardPreference[i];
                                for (int j = 0; j < gpus.Count; j++)
                                {
                                    if (gpus[j] != null && gpus[j].Index == wanted && !filtered.Contains(wanted))
                                    {
                                        filtered.Add(wanted);
                                        break;
                                    }
                                }
                            }
                            if (filtered.Count > 0) confirmed = filtered;
                        }
                    }
                }
                catch
                {
                }
                gpuMonitor.SetConfirmedRoles(confirmed);
                gpuMonitor.UpdateReadings(gpus);
                UpdateDeviceSummary(gpus);
                return;
            }

            GpuReading gpu = gpus != null && gpus.Count > 0 ? gpus[0] : null;
            UpdateDeviceSummary(gpus);
            if (gpu == null)
            {
                gpuMetric.SetStructuredValue("—", "", "");
                gpuMetric.Ratio = 0;
                gpuMetric.PushGap();
                gpuTempMetric.SetStructuredValue("—", "", "");
                gpuTempMetric.Ratio = 0;
                gpuTempMetric.PushGap();
                gpuPowerMetric.SetStructuredValue("—", "", "");
                gpuPowerMetric.Ratio = 0;
                gpuPowerMetric.PushGap();
                vramMetric.SetStructuredValue("—", "", "");
                vramMetric.Ratio = 0;
                return;
            }

            UpdateSparkMetric(gpuMetric, gpu.Utilization, FormatPercent(gpu.Utilization), 100);
            UpdateSparkMetric(gpuTempMetric, gpu.Temperature, FormatTemp(gpu.Temperature), 100);
            UpdateSparkMetric(gpuPowerMetric, gpu.Power, FormatPower(gpu.Power),
                gpu.PowerLimit > 0 ? gpu.PowerLimit : 300);
            if (gpu.MemoryTotalMib > 0)
            {
                vramMetric.SetStructuredValue(
                    (gpu.MemoryUsedMib / 1024.0).ToString("F1", CultureInfo.InvariantCulture),
                    " / " + (gpu.MemoryTotalMib / 1024.0).ToString("F1", CultureInfo.InvariantCulture) + " GB",
                    "");
                vramMetric.Ratio = Math.Max(0, Math.Min(1, gpu.MemoryUsedMib / gpu.MemoryTotalMib));
            }
            else
            {
                vramMetric.SetStructuredValue("—", "", "");
                vramMetric.Ratio = 0;
            }
        }

        private void UpdateDeviceSummary()
        {
            UpdateDeviceSummary(lastState != null ? lastState.Gpus : null);
        }

        private void UpdateDeviceSummary(IList<GpuReading> gpus)
        {
            if (deviceSummaryLabel == null) return;
            string summary = "";
            if (gpus != null && gpus.Count >= 2)
            {
                string page = gpuMonitor != null ? gpuMonitor.PageSummary() : "";
                string countText = gpus.Count + UiLanguage.T(" 张 GPU", " GPUs");
                string selectedName = "";
                if (gpuMonitor != null)
                {
                    for (int i = 0; i < gpus.Count; i++)
                    {
                        if (gpus[i] != null && gpus[i].Index == gpuMonitor.SelectedGpuIndex && !string.IsNullOrWhiteSpace(gpus[i].Name))
                        {
                            selectedName = gpus[i].Name.Replace("NVIDIA GeForce ", "").Trim();
                            break;
                        }
                    }
                }
                summary = string.IsNullOrEmpty(selectedName) ? countText : (selectedName + "  ·  " + countText);
                if (!string.IsNullOrEmpty(page)) summary += "  ·  " + page + " ›";
                deviceSummaryLabel.Cursor = gpus.Count > 2 ? Cursors.Hand : Cursors.Default;
            }
            else if (gpus != null && gpus.Count == 1 && gpus[0] != null && !string.IsNullOrWhiteSpace(gpus[0].Name))
            {
                summary = gpus[0].Name.Replace("NVIDIA GeForce ", "").Trim();
                deviceSummaryLabel.Cursor = Cursors.Default;
            }
            else
            {
                summary = lastDeviceSummary ?? "";
                deviceSummaryLabel.Cursor = Cursors.Default;
            }
            lastDeviceSummary = summary;
            deviceSummaryLabel.Text = summary;
            if (footerTip != null)
            {
                footerTip.SetToolTip(deviceSummaryLabel,
                    gpus != null && gpus.Count > 2
                        ? UiLanguage.T("点击切换显示的 GPU", "Click to cycle displayed GPUs")
                        : summary);
            }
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
            bool isGreen = color.G > color.R + 20;
            bool isRed = color.R > color.G + 40 && color.R > color.B + 40;
            Color b3Dot = isGreen ? DashboardPalette.Green : (isRed ? DashboardPalette.Red : DashboardPalette.Warning);
            statusDot.DotColor = b3Dot;
            statusLabel.ForeColor = b3Dot;
            if (text.IndexOf("运行中", StringComparison.Ordinal) >= 0 || text.IndexOf("Running", StringComparison.Ordinal) >= 0)
            {
                statusLabel.Text = UiLanguage.T("运行中", "Running");
            }
            else if (text.IndexOf("加载失败", StringComparison.Ordinal) >= 0 || text.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                statusLabel.Text = UiLanguage.T("加载失败", "Load failed");
            }
            else if (text.IndexOf("加载中", StringComparison.Ordinal) >= 0 || text.IndexOf("Loading", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                statusLabel.Text = UiLanguage.T("加载中", "Loading");
            }
            else if (text.IndexOf("卸载", StringComparison.Ordinal) >= 0 || text.IndexOf("unloaded", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                statusLabel.Text = UiLanguage.T("已卸载", "Unloaded");
            }
            else
            {
                statusLabel.Text = text;
            }

            double decodeTokS = DisplayedDecodeRate(state);
            int promptCachePercent = state.LastPromptTokens > 0
                ? (int)Math.Round(100.0 * state.LastPromptReused / state.LastPromptTokens)
                : -1;
            string decodeTag = !loaded ? ""
                : (state.DecodeLive ? UiLanguage.T("实时", "Live")
                    : (decodeTokS > 0 ? UiLanguage.T("上次请求", "Last request") : ""));
            string prefillTag = !loaded ? ""
                : (state.PrefillLive ? UiLanguage.T("实时", "Live")
                    : (state.PrefillAvailable ? UiLanguage.T("上次请求", "Last request") : ""));
            phaseReadout.SetB3Readout(
                loaded && decodeTokS > 0 ? decodeTokS.ToString("N1", CultureInfo.InvariantCulture) : "—",
                loaded && state.PrefillAvailable ? Math.Round(state.PrefillTokS).ToString("N0", CultureInfo.InvariantCulture) : "—",
                decodeTag, prefillTag, state.DecodeLive, state.PrefillLive, loaded);
            speedTrend.ServiceRunning = running;
            speedTrend.SetSample(
                decodeTokS,
                state.PrefillAvailable ? state.PrefillTokS : 0,
                loaded,
                state.DecodeLive,
                state.PrefillLive);
            prefillNoteLabel.Text = loaded && state.LastPromptTokens > 0
                ? string.Format(
                    UiLanguage.T("{0} token · {1}s", "{0} tok · {1}s"),
                    state.LastPromptTokens.ToString("N0"),
                    (state.LastPromptMs / 1000.0).ToString("F2"))
                    + (promptCachePercent >= 0
                        ? UiLanguage.T(" · " + promptCachePercent + "% 缓存",
                            " · " + promptCachePercent + "% cache")
                        : "")
                : UiLanguage.T("等待首次请求", "Waiting for first request");
            detailLabel.Text = text;
            detailLabel.ForeColor = DashboardPalette.Muted;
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
                detailLabel.Text = FormatRunningDetailText();
            }

            if (state.RamTotal > 0)
            {
                ramMetric.SetStructuredValue(FormatGiB(state.RamUsed), " / " + FormatGiB(state.RamTotal) + " GB", "");
                ramMetric.Ratio = state.RamUsed / state.RamTotal;
            }
            else
            {
                ramMetric.SetStructuredValue("—", "", "");
                ramMetric.Ratio = 0;
            }
            if (loaded)
            {
                expertMetric.SetStructuredValue(state.ExpertSlots.ToString("N0"), " / " + state.ExpertTotal.ToString("N0"), "");
                expertMetric.Ratio = state.ExpertTotal > 0 ? (double)state.ExpertSlots / state.ExpertTotal : 0;
            }
            else
            {
                expertMetric.SetStructuredValue("—", "", "");
                expertMetric.Ratio = 0;
            }
            long contextMax = state.Context > 0
                ? state.Context
                : SelectedTokens(ContextPresets.Inspect(selectedModelPath));
            long contextUsed = loaded ? Math.Max(0, state.ContextUsed) : 0;
            double contextRatio = contextMax > 0 ? (double)contextUsed / contextMax : 0;
            overlayContextUsed = loaded ? contextUsed : 0;
            overlayContextMax = loaded ? contextMax : 0;
            if (loaded)
            {
                backgroundMetric.SetStructuredValue(
                    FormatCompact(contextUsed),
                    " / " + FormatContextSize(contextMax),
                    "");
                backgroundMetric.Ratio = contextRatio;
                if (footerTip != null)
                {
                    footerTip.SetToolTip(backgroundMetric,
                        FormatCompact(contextUsed) + " / " + FormatContextSize(contextMax) +
                        " · " + Math.Round(contextRatio * 100) + "%");
                }
            }
            else
            {
                backgroundMetric.SetStructuredValue("—", "", "");
                backgroundMetric.Ratio = 0;
            }
            cpuMetric.ServiceRunning = running;
            UpdateSparkMetric(cpuMetric, state.CpuPercent, FormatPercent(state.CpuPercent), 100);
            UpdateGpuMetrics(state);
            UpdatePerformanceOverlay(state);
            ApplyResponsiveLayout();
        }

        private void SetInitializingState()
        {
            HideStartupProgress();
            statusDot.DotColor = DashboardPalette.Muted;
            statusLabel.Text = UiLanguage.T("正在检查", "Checking");
            statusLabel.ForeColor = DashboardPalette.Muted;
            phaseReadout.SetB3Readout("—", "—", "", "", false, false, false);
            speedTrend.ServiceRunning = false;
            detailLabel.Text = UiLanguage.T(
                "正在检查 Basalt 服务状态…",
                "Checking Basalt service…");
            detailLabel.ForeColor = DashboardPalette.Muted;
            ClearMetrics();
            footerLabel.Text = "";
            ApplyServiceButton(false, true, UiLanguage.T("启动服务", "Start service"));
            gpuButton.Enabled = true;
            agentButton.Enabled = true;
            openButton.Enabled = false;
            setupButton.Enabled = true;
            settingsButton.Enabled = true;
            SetContextButtonsEnabled(true);
            UpdateContextSelection();
            ApplyResponsiveLayout();
        }

        private void SetStopped()
        {
            bool standby = IsStandbySleeping();
            TrayHost.Update(this, standby
                ? UiLanguage.T("休眠待命 · 端口 " + ServerEndpoint.Port, "Standby · Port " + ServerEndpoint.Port)
                : UiLanguage.T("已停止", "Stopped"));
            liveContextTokens = 0;
            HideStartupProgress();
            statusDot.DotColor = standby ? DashboardPalette.Accent : DashboardPalette.Muted;
            statusLabel.Text = standby
                ? UiLanguage.T("休眠待命", "Standby")
                : UiLanguage.T("已停止", "Stopped");
            statusLabel.ForeColor = standby ? DashboardPalette.Accent : DashboardPalette.Muted;
            phaseReadout.SetB3Readout("—", "—", "", "", false, false, false);
            speedTrend.ServiceRunning = false;
            int standbyIdleSec = EffectiveAutoStopSeconds();
            detailLabel.Text = standby
                ? (standbyIdleSec > 0
                    ? UiLanguage.T(
                        "休眠待命 · 端口 " + ServerEndpoint.Port + " · 收到请求自动唤醒 · 空闲 " +
                            EngineTuning.FormatAutoStopDuration(standbyIdleSec, false) + "休眠",
                        "Standby · Port " + ServerEndpoint.Port + " · Wake on request · Sleep after " +
                            EngineTuning.FormatAutoStopShort(standbyIdleSec, true))
                    : UiLanguage.T(
                        "休眠待命 · 端口 " + ServerEndpoint.Port + " · 收到请求自动唤醒",
                        "Standby · Port " + ServerEndpoint.Port + " · Wake on request"))
                : UiLanguage.T(
                    "已停止 · " + ServerEndpoint.Port + " 未监听",
                    "Stopped · " + ServerEndpoint.Port + " idle");
            detailLabel.ForeColor = DashboardPalette.Muted;
            prefillNoteLabel.Text = UiLanguage.T("等待首次请求", "Waiting for first request");
            ClearMetrics();
            ApplyServiceButton(standby, true, standby
                ? UiLanguage.T("停止服务", "Stop service")
                : UiLanguage.T("启动服务", "Start service"));
            gpuButton.Enabled = true;
            agentButton.Enabled = true;
            setupButton.Enabled = true;
            settingsButton.Enabled = true;
            openButton.Enabled = standby;
            SetContextButtonsEnabled(true);
            UpdateContextSelection();
            UpdateLanShareButton();
            UpdateEndpointText();
            ApplyResponsiveLayout();
        }

        private void SetError(string message)
        {
            bool keepStartup = showingStartup && !running;
            if (keepStartup)
            {
                bool cancelled = message != null &&
                    (message.StartsWith("已取消启动", StringComparison.Ordinal) ||
                     message.StartsWith("Start cancelled", StringComparison.OrdinalIgnoreCase));
                if (!startupTerminal)
                {
                    string reason = cancelled ? message : message;
                    if (message != null && message.StartsWith("启动失败 · 原因与建议见弹窗", StringComparison.Ordinal))
                        reason = UiLanguage.T("启动失败，详情见失败说明。", "Startup failed; see the failure notice.");
                    MarkStartupTerminal(reason, !cancelled, cancelled);
                }
            }
            else
            {
                HideStartupProgress();
            }
            TrayHost.Update(this, message);
            statusDot.DotColor = DashboardPalette.Red;
            statusLabel.Text = running ? UiLanguage.T("运行异常", "Error") : UiLanguage.T("已停止", "Stopped");
            statusLabel.ForeColor = DashboardPalette.Red;
            phaseReadout.SetB3Readout("—", "—", "", "", false, false, false);
            speedTrend.ServiceRunning = false;
            detailLabel.Text = message;
            if (running)
            {
                footerLabel.Text = message;
                footerLabel.ForeColor = DashboardPalette.Red;
            }
            ClearMetrics();
            detailLabel.ForeColor = DashboardPalette.Red;
            ApplyServiceButton(running, true, running ? UiLanguage.T("停止服务", "Stop service")
                : UiLanguage.T("启动服务", "Start service"));
            gpuButton.Enabled = true;
            agentButton.Enabled = true;
            setupButton.Enabled = true;
            settingsButton.Enabled = true;
            openButton.Enabled = running;
            SetContextButtonsEnabled(true);
            UpdateLanShareButton();
            ApplyResponsiveLayout();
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
            if (showingStartup && !startupTerminal && startupPhase != StartupPhase.Ready)
            {
                string cause = !string.IsNullOrWhiteSpace(failure.Cause)
                    ? failure.Cause : failure.Headline;
                MarkStartupTerminal(cause, true, false);
            }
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
                if (autoWakeInProgress)
                {
                    lastWakeFailureMessage = failure != null ? failure.Cause : null;
                }
                else
                {
                    ShowStartupFailure(failure);
                }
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
                    if (autoWakeInProgress)
                    {
                        lastWakeFailureMessage = failure.Cause;
                    }
                    else
                    {
                        ShowStartupFailure(failure);
                    }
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
            if (settingsButton != null) settingsButton.Enabled = !value;
            if (autoStopButton != null) autoStopButton.Enabled = !value;
            if (lanShareButton != null) lanShareButton.Enabled = !value;
            if (settingsPage != null && !settingsPage.IsDisposed)
                settingsPage.AutoStopPolicyLocked = value;
        }

        private void SetBusy(string text)
        {
            HideStartupProgress();
            statusDot.DotColor = DashboardPalette.Warning;
            string busyMsg = text ?? "";
            if (autoWakeInProgress)
                statusLabel.Text = UiLanguage.T("唤醒中", "Waking");
            else if (busyMsg.IndexOf("停止", StringComparison.Ordinal) >= 0 || busyMsg.IndexOf("Stopping", StringComparison.OrdinalIgnoreCase) >= 0)
                statusLabel.Text = UiLanguage.T("停止中", "Stopping");
            else if (busyMsg.IndexOf("恢复", StringComparison.Ordinal) >= 0 || busyMsg.IndexOf("Restoring", StringComparison.OrdinalIgnoreCase) >= 0)
                statusLabel.Text = UiLanguage.T("恢复中", "Restoring");
            else if (busyMsg.IndexOf("重启", StringComparison.Ordinal) >= 0 || busyMsg.IndexOf("Restarting", StringComparison.OrdinalIgnoreCase) >= 0)
                statusLabel.Text = UiLanguage.T("重启中", "Restarting");
            else if (busyMsg.IndexOf("切换", StringComparison.Ordinal) >= 0 || busyMsg.IndexOf("Switching", StringComparison.OrdinalIgnoreCase) >= 0)
                statusLabel.Text = UiLanguage.T("切换中", "Switching");
            else
                statusLabel.Text = UiLanguage.T("启动中", "Starting");
            statusLabel.ForeColor = DashboardPalette.Warning;
            phaseReadout.SetB3Readout("—", "—", "", "", false, false, false);
            speedTrend.ServiceRunning = false;
            ClearMetrics();
            detailLabel.Text = text;
            detailLabel.ForeColor = DashboardPalette.Muted;
            startButton.Enabled = false;
            gpuButton.Enabled = false;
            agentButton.Enabled = false;
            setupButton.Enabled = false;
            settingsButton.Enabled = false;
            openButton.Enabled = false;
            SetContextButtonsEnabled(false);
            ApplyResponsiveLayout();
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
            startButton.B3VectorIcon = serviceRunning ? B3Icon.Stop : B3Icon.Play;
            startButton.B3Variant = serviceRunning ? B3ButtonVariant.Stop : B3ButtonVariant.Primary;
            startButton.Invalidate();
        }

        private void ClearMetrics()
        {
            overlayContextUsed = 0;
            overlayContextMax = 0;
            ramMetric.SetStructuredValue("—", "", "");
            ramMetric.Ratio = 0;
            expertMetric.SetStructuredValue("—", "", "");
            expertMetric.Ratio = 0;
            backgroundMetric.SetStructuredValue("—", "", "");
            backgroundMetric.Ratio = 0;
            cpuMetric.ServiceRunning = false;
            cpuMetric.SetStructuredValue("—", "", "");
            cpuMetric.Ratio = 0;
            cpuMetric.ClearHistory();
            gpuMetric.ServiceRunning = false;
            gpuMetric.SetStructuredValue("—", "", "");
            gpuMetric.Ratio = 0;
            gpuMetric.ClearHistory();
            gpuTempMetric.ServiceRunning = false;
            gpuTempMetric.SetStructuredValue("—", "", "");
            gpuTempMetric.Ratio = 0;
            gpuTempMetric.ClearHistory();
            gpuPowerMetric.ServiceRunning = false;
            gpuPowerMetric.SetStructuredValue("—", "", "");
            gpuPowerMetric.Ratio = 0;
            gpuPowerMetric.ClearHistory();
            vramMetric.SetStructuredValue("—", "", "");
            vramMetric.Ratio = 0;
            gpuMonitor.ServiceRunning = false;
            gpuMonitor.Clear();
            phaseReadout.ClearValues();
            speedTrend.ServiceRunning = false;
            speedTrend.ClearHistory();
            detailLabel.ForeColor = DashboardPalette.Muted;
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
            StartupPhase phase;
            if (percent >= 100) phase = StartupPhase.Ready;
            else if (percent < 30) phase = StartupPhase.Preflight;
            else if (percent < 60) phase = StartupPhase.Launch;
            else phase = StartupPhase.Load;
            string feedback;
            if (phase == StartupPhase.Preflight)
                feedback = UiLanguage.T("正在检查环境与启动条件", "Checking environment and launch conditions");
            else if (phase == StartupPhase.Launch)
                feedback = UiLanguage.T("环境检查已通过，正在启动引擎", "Environment checked; starting the engine");
            else if (phase == StartupPhase.Ready)
                feedback = UiLanguage.T("服务已就绪", "Service ready");
            else
                feedback = UiLanguage.T("正在等待引擎完成加载", "Waiting for the engine to finish loading");
            ShowStartupStage(activeStartupAttempt, phase, percent, text, feedback, true);
        }

        private void ShowStartupStage(StartupAttempt attempt, StartupPhase phase, double percent,
            string text, string feedback, bool estimated)
        {
            if (startupProgress == null) return;
            int rounded = (int)Math.Round(Math.Max(0, Math.Min(100, percent)));
            int attemptId = attempt == null ? 0 : attempt.Id;
            if (startupTerminal && phase != StartupPhase.Ready && attemptId != 0 &&
                attemptId != startupViewAttemptId)
                return;
            if (phase == StartupPhase.Preflight || phase == StartupPhase.Launch ||
                phase == StartupPhase.Load || phase == StartupPhase.Ready)
            {
                startupTerminal = false;
                startupTerminalFailed = false;
            }
            startupViewAttemptId = attemptId;
            startupPhase = phase;
            startupLastPercent = rounded;
            startupLastElapsed = attempt == null ? TimeSpan.Zero : attempt.Elapsed;
            bool wakeMode = autoWakeInProgress && string.IsNullOrEmpty(restartPrefix);
            startupProgress.IsTerminal = false;
            startupProgress.WakeStyle = wakeMode;
            if (startupMilestones != null) startupMilestones.WakeMode = wakeMode;
            startupStage.Text = (restartPrefix ?? "") +
                (wakeMode ? WakeStartupPhaseDisplayTitle(phase) : StartupPhaseDisplayTitle(phase, text));
            if (phase == StartupPhase.Ready)
                startupPercent.Text = "100%";
            else if (estimated)
                startupPercent.Text = UiLanguage.T("约 " + rounded + "%", "~" + rounded + "%");
            else
                startupPercent.Text = rounded + "%";
            startupPercent.ForeColor = DashboardPalette.Accent;
            startupSubtitle.Text = wakeMode
                ? UiLanguage.T("按需唤醒 · ", "On-demand wake · ") + StartupInfoLine()
                : StartupInfoLine();
            startupFeedback.Text = wakeMode
                ? WakeStartupFeedback(phase, feedback, attempt != null ? attempt.Elapsed : TimeSpan.Zero)
                : (feedback ?? "");
            if (phase != StartupPhase.Ready && attempt != null &&
                startupFeedback.Text.IndexOf("已用", StringComparison.Ordinal) < 0 &&
                startupFeedback.Text.IndexOf("elapsed", StringComparison.OrdinalIgnoreCase) < 0)
            {
                startupFeedback.Text += " · " + UiLanguage.T("已用 ", "elapsed ") +
                    FormatStartupElapsed(attempt.Elapsed);
            }
            startupFeedback.ForeColor = phase == StartupPhase.Ready
                ? DashboardPalette.Green : DashboardPalette.Muted;
            statusDot.DotColor = DashboardPalette.Accent;
            statusLabel.ForeColor = DashboardPalette.Accent;
            statusLabel.Text = wakeMode
                ? UiLanguage.T("唤醒中", "Waking")
                : UiLanguage.T("启动中", "Starting");
            detailLabel.Text = startupStage.Text + " · " + startupPercent.Text;
            startupProgress.Value = rounded;
            SetStartupView(true);
            startupMilestones.SetProgress(phase, false, startupSubtitle.Text);
            TrayHost.Update(this, detailLabel.Text);
            ApplyResponsiveLayout();
        }

        private static string StartupPhaseDisplayTitle(StartupPhase phase, string raw)
        {
            string stage = (raw ?? "").Trim();
            string lower = stage.ToLowerInvariant();
            if (phase == StartupPhase.Preflight)
                return string.IsNullOrEmpty(stage)
                    ? UiLanguage.T("正在检查环境", "Checking environment") : stage;
            if (phase == StartupPhase.Launch)
                return string.IsNullOrEmpty(stage)
                    ? UiLanguage.T("正在启动引擎", "Starting engine") : stage;
            if (phase == StartupPhase.Ready)
                return UiLanguage.T("服务已就绪", "Service ready");
            if (phase == StartupPhase.Load)
            {
                if (lower.Contains("warmup") || stage.Contains("预热"))
                    return UiLanguage.T("正在预热模型", "Warming up the model");
                if (lower.Contains("compile") || stage.Contains("编译"))
                    return UiLanguage.T("正在编译算子", "Compiling kernels");
                if (lower.Contains("tokenizer") || stage.Contains("分词器"))
                    return UiLanguage.T("正在加载分词器", "Loading tokenizer");
                if (lower.Contains("weights") || stage.Contains("权重"))
                    return UiLanguage.T("正在加载模型权重", "Loading model weights");
                if (lower.Contains("waitservice") || lower.Contains("waiting") ||
                    stage.Contains("等待响应") || stage.Contains("等待引擎响应"))
                    return UiLanguage.T("正在等待引擎响应", "Waiting for the engine");
                return UiLanguage.T("正在加载模型", "Loading model");
            }
            if (phase == StartupPhase.Failed)
                return UiLanguage.T("启动失败", "Startup failed");
            if (phase == StartupPhase.Cancelled)
                return UiLanguage.T("已取消启动", "Startup cancelled");
            return stage;
        }

        private static string WakeStartupPhaseDisplayTitle(StartupPhase phase)
        {
            if (phase == StartupPhase.Preflight)
                return UiLanguage.T("正在检查唤醒环境", "Checking wake environment");
            if (phase == StartupPhase.Launch)
                return UiLanguage.T("正在唤醒引擎", "Waking engine");
            if (phase == StartupPhase.Ready)
                return UiLanguage.T("模型已唤醒就绪", "Model awake and ready");
            if (phase == StartupPhase.Failed)
                return UiLanguage.T("自动唤醒失败", "Auto-wake failed");
            if (phase == StartupPhase.Cancelled)
                return UiLanguage.T("已取消自动唤醒", "Auto-wake cancelled");
            return UiLanguage.T("正在唤醒模型", "Waking model");
        }

        private static string WakeStartupFeedback(StartupPhase phase, string rawFeedback, TimeSpan elapsed)
        {
            if (phase == StartupPhase.Preflight)
                return UiLanguage.T("收到请求自动唤醒 · 正在检查唤醒条件",
                    "Wake requested · checking wake conditions");
            if (phase == StartupPhase.Launch)
                return UiLanguage.T("收到请求自动唤醒 · 正在拉起引擎进程",
                    "Wake requested · launching engine process");
            if (phase == StartupPhase.Ready)
                return UiLanguage.T("自动唤醒成功 · 耗时 ", "Auto-wake complete · elapsed ") +
                    FormatStartupElapsed(elapsed);
            string raw = rawFeedback ?? "";
            const string stageMarkerZh = "当前阶段 ";
            const string stageMarkerEn = "this stage ";
            int marker = raw.IndexOf(stageMarkerZh, StringComparison.Ordinal);
            if (marker < 0)
                marker = raw.IndexOf(stageMarkerEn, StringComparison.OrdinalIgnoreCase);
            if (marker >= 0)
                return UiLanguage.T("唤醒模型中 · ", "Waking model · ") + raw.Substring(marker);
            return UiLanguage.T("收到请求自动唤醒 · 正在加载模型并等待就绪",
                "Wake requested · loading model and waiting for ready");
        }

        private string StartupInfoLine()
        {
            var parts = new List<string>();
            string model = StartupModelLabel();
            if (!string.IsNullOrWhiteSpace(model)) parts.Add(model);
            if (quantChip != null && !string.IsNullOrWhiteSpace(quantChip.Text))
                parts.Add(quantChip.Text.Trim());
            try
            {
                string ctx = Contexts[selectedContext].Label;
                if (!string.IsNullOrWhiteSpace(ctx)) parts.Add(ctx);
            }
            catch { }
            if (parts.Count == 0 && !string.IsNullOrWhiteSpace(deviceSummaryLabel.Text))
                parts.Add(deviceSummaryLabel.Text.Trim());
            if (parts.Count == 0)
                parts.Add(UiLanguage.T("端口 " + ServerEndpoint.Port, "Port " + ServerEndpoint.Port));
            return string.Join(" · ", parts.ToArray());
        }

        private static string FormatStartupElapsed(TimeSpan elapsed)
        {
            long total = Math.Max(0, (long)elapsed.TotalSeconds);
            long hours = total / 3600;
            long minutes = (total % 3600) / 60;
            long seconds = total % 60;
            if (hours > 0)
                return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}",
                    hours, minutes, seconds);
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", minutes, seconds);
        }

        private void MarkStartupTerminal(string reason, bool failed, bool cancel = false)
        {
            if (startupProgress == null || !showingStartup) return;
            if (startupPhase == StartupPhase.Ready) return;
            if (startupTerminal)
            {
                if (string.IsNullOrWhiteSpace(startupFeedback.Text) && !string.IsNullOrWhiteSpace(reason))
                    startupFeedback.Text = reason;
                return;
            }
            startupTerminal = true;
            startupTerminalFailed = failed;
            startupPhase = failed ? StartupPhase.Failed : StartupPhase.Cancelled;
            bool terminalWake = autoWakeInProgress && string.IsNullOrEmpty(restartPrefix);
            startupProgress.IsTerminal = true;
            startupProgress.WakeStyle = terminalWake;
            if (startupMilestones != null) startupMilestones.WakeMode = terminalWake;
            startupMilestones.SetProgress(startupPhase, failed, startupSubtitle.Text);
            startupStage.Text = terminalWake
                ? (failed ? UiLanguage.T("自动唤醒失败", "Auto-wake failed")
                    : UiLanguage.T("已取消自动唤醒", "Auto-wake cancelled"))
                : (failed
                    ? UiLanguage.T("启动失败", "Startup failed")
                    : UiLanguage.T("已取消启动", "Startup cancelled"));
            string message = string.IsNullOrWhiteSpace(reason)
                ? (failed ? UiLanguage.T("启动没有完成", "Startup did not complete")
                    : UiLanguage.T("启动已取消", "Startup cancelled"))
                : reason.Trim();
            startupFeedback.Text = message;
            startupFeedback.ForeColor = failed ? DashboardPalette.Red : DashboardPalette.Warning;
            startupPercent.ForeColor = failed ? DashboardPalette.Red : DashboardPalette.Warning;
            statusLabel.Text = failed ? UiLanguage.T("启动失败", "Start failed")
                : UiLanguage.T("已取消", "Cancelled");
            detailLabel.Text = message;
            TrayHost.Update(this, message);
            ApplyResponsiveLayout();
        }

        /// <summary>
        /// Holds the completed 100% startup view briefly so the bar can finish
        /// animating to the end and the frame is actually painted before the
        /// main view replaces it.
        /// </summary>
        private async Task HoldStartupReadyAsync()
        {
            if (startupProgress == null) return;
            var clock = Stopwatch.StartNew();
            const int settleHoldMs = 650;
            const int maximumWaitMs = 1800;
            long completedAt = -1;
            while (clock.ElapsedMilliseconds < maximumWaitMs)
            {
                await Task.Delay(16);
                if (IsDisposed || Disposing || startupProgress == null) return;
                if (completedAt < 0 && startupProgress.IsDisplayComplete)
                    completedAt = clock.ElapsedMilliseconds;
                if (completedAt >= 0 && clock.ElapsedMilliseconds - completedAt >= settleHoldMs)
                    return;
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
                    phaseReadout.Visible = speedTrend.Visible = !active;
                    detailLabel.Visible = prefillNoteLabel.Visible = !active;
                    startupStage.Visible = startupPercent.Visible = startupProgress.Visible = active;
                    if (startupSubtitle != null) startupSubtitle.Visible = active;
                    if (startupElapsed != null) startupElapsed.Visible = false;
                    if (startupFeedback != null) startupFeedback.Visible = active;
                    if (startupMilestones != null) startupMilestones.Visible = active;
                    if (startupLogLink != null) startupLogLink.Visible = false;
                }
                finally { mainCard.ResumeLayout(false); }
            });
            startupMilestones.SetViewActive(active);
            startupProgress.SetActive(active);
            mainCard.Invalidate();
        }

        private void HideStartupProgress()
        {
            if (startupProgress == null) return;
            SetStartupView(false);
            startupProgress.IsTerminal = false;
            startupProgress.WakeStyle = false;
            startupProgress.Value = 0;
            startupTerminal = false;
            startupTerminalFailed = false;
            startupPhase = StartupPhase.None;
            startupViewAttemptId = 0;
            startupLastPercent = 0;
            startupLastElapsed = TimeSpan.Zero;
            if (startupStage != null) startupStage.Text = "";
            if (startupPercent != null) startupPercent.Text = "";
            if (startupElapsed != null) startupElapsed.Text = "";
            if (startupSubtitle != null) startupSubtitle.Text = "";
            if (startupFeedback != null) startupFeedback.Text = "";
            if (startupMilestones != null)
            {
                startupMilestones.WakeMode = false;
                startupMilestones.Reset();
            }
            restartPrefix = null;
            if (restartFooter != null && footerLabel.Text == restartFooter) footerLabel.Text = "";
            restartFooter = null;
        }

        internal bool RequestStartupCancel()
        {
            if (!busy) return false;
            StartupAttempt attempt = activeStartupAttempt;
            if (attempt == null || !attempt.RequestCancel()) return false;
            string message = UiLanguage.T("正在取消启动…", "Cancelling start…");
            detailLabel.Text = message;
            detailLabel.ForeColor = DashboardPalette.Warning;
            if (showingStartup && !startupTerminal)
            {
                startupProgress.IsTerminal = true;
                startupMilestones.SetProgress(StartupPhase.Cancelled, false, startupSubtitle.Text);
                startupFeedback.Text = message + " · " + UiLanguage.T("已用 ", "elapsed ") +
                    FormatStartupElapsed(attempt.Elapsed);
                startupFeedback.ForeColor = DashboardPalette.Warning;
            }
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

        private bool gpuOpeningPreparing;

        private async Task ShowGpuConfigAsync()
        {
            UiSyncContext.Ensure();
            if (HasOpenPrimaryPage("gpuConfig"))
            {
                if (activeBranchKey != "gpuConfig" || activePageEntry == null ||
                    activePageEntry.Page == null || !activePageEntry.Page.Visible)
                    NavigateToPrimary("gpuConfig", null, UiLanguage.T("多卡配置", "Multi-GPU"), gpuButton);
                return;
            }
            if (gpuOpeningPreparing) return;
            if (gpuDialogOpen)
            {
                footerLabel.ForeColor = DashboardPalette.Muted;
                footerLabel.Text = UiLanguage.T("正在处理显卡配置，请稍候…", "Finishing GPU settings…");
                return;
            }
            if (busy || IsSetupBlocking) return;
            gpuDialogOpen = true;
            try { await EditGpuConfigAsync(); }
            catch (Exception ex)
            {
                SetError("显卡配置失败：" + ex.Message);
                ShowStartupException(ex, "显卡配置失败");
            }
            finally
            {
                gpuOpeningPreparing = false;
                gpuDialogOpen = false;
            }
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
            int navRevision = navigationRevision;
            gpuOpeningPreparing = true;
            List<GpuReading> gpus;
            BasaltModelInfo info;
            GpuDeviceView view;
            try
            {
                // Reuse the monitor's recent GPU snapshot and cached model header
                // so opening the dialog happens synchronously without spawning
                // nvidia-smi or disk I/O on the UI thread.
                gpus = GpuInfo.PeekCached(5000);
                info = null;
                bool modelCached = string.IsNullOrWhiteSpace(selectedModelPath) ||
                    BasaltModelInspector.TryGetCached(selectedModelPath, out info);
                view = null;
                if (gpus != null && modelCached)
                {
                    view = GpuDeviceView.FromEnvironment(gpus);
                }
                else
                {
                    await Task.Yield();
                    if (IsDisposed || Disposing || navRevision != navigationRevision) return;
                    if (gpus == null)
                    {
                        gpus = await Task.Run(delegate
                        {
                            GpuInfo.Invalidate();
                            return GpuInfo.Read();
                        });
                    }
                    if (IsDisposed || Disposing || navRevision != navigationRevision) return;
                    await Task.Run(delegate
                    {
                        if (!modelCached) info = BasaltModelInspector.Inspect(selectedModelPath);
                        view = GpuDeviceView.FromEnvironment(gpus);
                    });
                    if (IsDisposed || Disposing || navRevision != navigationRevision) return;
                }
            }
            finally
            {
                gpuOpeningPreparing = false;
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
                footerLabel.ForeColor = DashboardPalette.Warning;
                UiPrompt.Show(this, gpuPreferenceWarning,
                    UiLanguage.T("显卡配置不可用", "GPU configuration unavailable"),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else if (!string.IsNullOrWhiteSpace(gpuPreferenceWarning))
            {
                footerLabel.Text = gpuPreferenceWarning;
                footerLabel.ForeColor = DashboardPalette.Warning;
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
                    DialogResult gpuResult = await ShowPageForResultAsync(dialog, "gpuConfig",
                        UiLanguage.T("多卡配置", "Multi-GPU"), gpuButton);
                    if (gpuResult != DialogResult.OK)
                    {
                        return;
                    }
                    int navRevisionAfterClose = navigationRevision;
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
                        if (navigationRevision != navRevisionAfterClose) return;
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
                    footerLabel.ForeColor = DashboardPalette.Warning;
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
                        if (navigationRevision != navRevisionAfterClose) return;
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
            if (running || IsStandbySleeping())
            {
                await StopServiceAsync(false);
            }
            else
            {
                await StartServiceAsync();
            }
        }

        private async Task StartServiceAsync(bool triggeredByProxyWake = false)
        {
#if BASALT_GPU_SIMULATION
            if (GpuInfo.SimulationMode)
            {
                footerLabel.Text = "GPU 模拟测试：不会启动 Basalt 服务";
                footerLabel.ForeColor = DashboardPalette.Warning;
                if (!triggeredByProxyWake)
                {
                    UiPrompt.Show(this,
                        "当前是 GPU 模拟测试版本。第二张 RTX 5060 Ti 只用于界面验证，不会启动真实服务。",
                        "GPU 模拟测试", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    lastWakeFailureMessage = "GPU simulation mode does not start the engine.";
                }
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

            lastWakeFailureMessage = null;
            if (!File.Exists(RuntimeLayout.Engine(root)))
            {
                if (triggeredByProxyWake)
                {
                    lastWakeFailureMessage = UiLanguage.T("运行环境不完整，找不到 basalt.exe。", "Runtime incomplete: basalt.exe not found.");
                    SetError(lastWakeFailureMessage);
                    TrayHost.Notify(UiLanguage.T("自动唤醒失败：", "Auto-wake failed: ") + lastWakeFailureMessage, ToolTipIcon.Error);
                    return;
                }
                FailStart("无法启动", "运行环境不完整，找不到 basalt.exe。",
                    "点左侧“配置向导”，安装或在线修复 Basalt 运行时",
                    "确认 Basalt 目录选择正确");
                return;
            }
            if (!RuntimeLayout.HasServer(root))
            {
                if (triggeredByProxyWake)
                {
                    lastWakeFailureMessage = UiLanguage.T("运行环境不完整，缺少 serve/server.py。", "Runtime incomplete: serve/server.py missing.");
                    SetError(lastWakeFailureMessage);
                    TrayHost.Notify(UiLanguage.T("自动唤醒失败：", "Auto-wake failed: ") + lastWakeFailureMessage, ToolTipIcon.Error);
                    return;
                }
                FailStart("无法启动", "运行环境不完整，缺少 serve/server.py 服务入口。",
                    "重新解压 Basalt ZIP，或在“配置向导”里点在线修复",
                    "确认 Basalt 目录选择正确");
                return;
            }
            string python = RuntimeEnvironment.Python(root);
            if (string.IsNullOrWhiteSpace(python) || !File.Exists(python))
            {
                if (triggeredByProxyWake)
                {
                    lastWakeFailureMessage = UiLanguage.T("运行环境不完整，找不到 Python。", "Runtime incomplete: Python not found.");
                    SetError(lastWakeFailureMessage);
                    TrayHost.Notify(UiLanguage.T("自动唤醒失败：", "Auto-wake failed: ") + lastWakeFailureMessage, ToolTipIcon.Error);
                    return;
                }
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
                if (triggeredByProxyWake)
                {
                    lastWakeFailureMessage = UiLanguage.T("没有可用模型。", "No usable model selected.");
                    SetError(lastWakeFailureMessage);
                    TrayHost.Notify(UiLanguage.T("自动唤醒失败：", "Auto-wake failed: ") + lastWakeFailureMessage, ToolTipIcon.Error);
                    return;
                }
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
                if (triggeredByProxyWake)
                {
                    lastWakeFailureMessage = modelCheck.Cause;
                    SetError(lastWakeFailureMessage);
                    TrayHost.Notify(UiLanguage.T("自动唤醒失败：", "Auto-wake failed: ") + lastWakeFailureMessage, ToolTipIcon.Error);
                    return;
                }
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
                if (triggeredByProxyWake)
                {
                    lastWakeFailureMessage = "配置文件修复失败：" + ex.Message;
                    SetError(lastWakeFailureMessage);
                    TrayHost.Notify(UiLanguage.T("自动唤醒失败：", "Auto-wake failed: ") + ex.Message, ToolTipIcon.Error);
                    return;
                }
                ShowConfigFailure("配置失败", "配置文件修复失败：" + ex.Message);
                return;
            }
            if (!LauncherConfig.IsUsableConfig(configPath, out configError))
            {
                if (triggeredByProxyWake)
                {
                    lastWakeFailureMessage = "启动配置不可用：" + configError;
                    SetError(lastWakeFailureMessage);
                    TrayHost.Notify(UiLanguage.T("自动唤醒失败：", "Auto-wake failed: ") + configError, ToolTipIcon.Error);
                    return;
                }
                ShowConfigFailure("配置失败", "启动配置不可用：" + configError);
                return;
            }

            autoWakeInProgress = triggeredByProxyWake;
            OnDemandProxy existingProxy;
            lock (onDemandProxyGate) { existingProxy = onDemandProxy; }
            if (existingProxy != null) existingProxy.ClearWakeFailureCooldown();
            var wakeWatch = Stopwatch.StartNew();
            SetOperationBusy(true);
            try
            {
                if (triggeredByProxyWake)
                {
                    SetBusy(UiLanguage.T("收到请求，正在自动唤醒 ", "Request received, waking ") + Contexts[selectedContext].Label);
                    startButton.Text = UiLanguage.T("唤醒中…", "Waking…");
                    TrayHost.Notify(UiLanguage.T(
                        "收到请求，正在自动唤醒模型（" + StartupModelLabel() + "）…",
                        "Request received, waking model (" + StartupModelLabel() + ")…"), ToolTipIcon.Info);
                }
                else
                {
                    SetBusy(UiLanguage.T("启动 ", "Starting ") + Contexts[selectedContext].Label);
                    startButton.Text = UiLanguage.T("启动中…", "Starting…");
                }
                StartupOutcome outcome = await StartServerInternalAsync(true, true, triggeredByProxyWake);
                if (outcome == StartupOutcome.Cancelled)
                {
                    lastWakeFailureMessage = UiLanguage.T("已取消启动。", "Start cancelled.");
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
                    lastWakeFailureMessage = lastStartupFailure != null && !string.IsNullOrWhiteSpace(lastStartupFailure.Cause)
                        ? lastStartupFailure.Cause
                        : UiLanguage.T("启动失败，详情见运行日志。", "Startup failed; see the run log.");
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
                    if (triggeredByProxyWake)
                    {
                        SetError(UiLanguage.T("自动唤醒失败：", "Auto-wake failed: ") + lastWakeFailureMessage);
                        TrayHost.Notify(UiLanguage.T("自动唤醒失败：", "Auto-wake failed: ") + lastWakeFailureMessage, ToolTipIcon.Error);
                    }
                    else
                    {
                        SetError("启动失败 · 原因与建议见弹窗。");
                    }
                }
                else
                {
                    lastWakeFailureMessage = null;
                    if (triggeredByProxyWake)
                    {
                        string elapsedText = FormatStartupElapsed(wakeWatch.Elapsed);
                        footerLabel.Text = UiLanguage.T(
                            "已响应请求自动唤醒模型（耗时 " + elapsedText + "）",
                            "Model woken on request (" + elapsedText + ")");
                        footerLabel.ForeColor = DashboardPalette.Green;
                        TrayHost.Notify(UiLanguage.T(
                            "模型已自动唤醒就绪（" + StartupModelLabel() + " · 耗时 " + elapsedText + "）",
                            "Model woken and ready (" + StartupModelLabel() + " · " + elapsedText + ")"), ToolTipIcon.Info);
                    }
                    else if (openWebOnStart)
                    {
                        Program.OpenBrowserDeferred();
                    }
                }
            }
            catch (Exception ex)
            {
                lastWakeFailureMessage = ex.Message;
                if (triggeredByProxyWake)
                {
                    DiagnosticsLog.Error(DiagnosticsArea.Service, "自动唤醒", "异常", ex.Message, ex.ToString());
                    SetError(UiLanguage.T("自动唤醒失败：", "Auto-wake failed: ") + ex.Message);
                    TrayHost.Notify(UiLanguage.T("自动唤醒失败：", "Auto-wake failed: ") + ex.Message, ToolTipIcon.Error);
                }
                else
                {
                    ShowStartupException(ex);
                    SetError("启动失败：" + ex.Message);
                }
            }
            finally
            {
                autoWakeInProgress = false;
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
                            CultureInfo.InvariantCulture) + "）不是已确认的 " + readyChannel.RequiredSm + "，社区渠道拒绝作为主卡。",
                            "The selected GPU (sm_" + selectedGpu.ComputeCapability.ToString("0.0",
                            CultureInfo.InvariantCulture) + ") is not a confirmed " + readyChannel.RequiredSm + "; the community channel refuses it as main card.");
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
            bool savePreferencesOnReady = true, bool allowCancel = true, bool triggeredByProxyWake = false)
        {
#if BASALT_GPU_SIMULATION
            if (GpuInfo.SimulationMode)
            {
                footerLabel.Text = "GPU 模拟测试：不会启动 Basalt 服务";
                footerLabel.ForeColor = DashboardPalette.Warning;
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
                    ShowStartupStage(attempt, StartupPhase.Preflight, 6, preflightText,
                        UiLanguage.T("正在检查环境与启动条件", "Checking environment and launch conditions"), true);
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
                        detailLabel.ForeColor = DashboardPalette.Warning;
                    }
                    ShowStartupStage(attempt, StartupPhase.Launch, 33,
                        UiLanguage.T("正在启动引擎", "Starting engine"),
                        UiLanguage.T("环境检查已通过，正在启动引擎", "Environment checked; starting the engine"), true);
                    lastServiceActivityUtc = DateTime.UtcNow;
                    bool useProxyMode = onDemandWakeEnabled && StartupLaunchOverride == null;
                    if (useProxyMode)
                    {
                        if (!EnsureOnDemandProxyRunning())
                        {
                            throw new InvalidOperationException(
                                UiLanguage.T("无法在端口 " + ServerEndpoint.Port + " 启动按需唤醒代理，请检查端口占用。",
                                    "Could not bind the on-demand wake proxy on port " + ServerEndpoint.Port + "."));
                        }
                    }
                    else if (!onDemandWakeEnabled)
                    {
                        StopOnDemandProxy();
                        engineInternalPort = 0;
                    }
                    for (int launchTry = 0; launchTry < 3; launchTry++)
                    {
                        int launchPort;
                        if (useProxyMode)
                        {
                            launchPort = OnDemandProxy.FindFreeInternalPort(engineInternalPort);
                            if (launchPort == 0)
                            {
                                throw new InvalidOperationException(
                                    UiLanguage.T("找不到可用的内部回环端口启动引擎。",
                                        "No free internal loopback port available for the engine."));
                            }
                            engineInternalPort = launchPort;
                        }
                        else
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
                            launchPort = startPort;
                            engineInternalPort = 0;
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
                                    savePreferencesOnReady, plan.PeerReserve, launchPort, useProxyMode);
                            }
                            attempt.AttachLaunch(serverProcess, lanKeyFilePath);
                            break;
                        }
                        catch (InvalidOperationException ex)
                        {
                            if (useProxyMode) engineInternalPort = 0;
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
                    ShowStartupStage(attempt, StartupPhase.Load, 66,
                        UiLanguage.T("正在等待引擎响应", "Waiting for the engine"),
                        UiLanguage.T("正在等待引擎完成加载", "Waiting for the engine to finish loading"), true);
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
                                ShowStartupStage(attempt, StartupPhase.Ready, 100,
                                    UiLanguage.T("服务已就绪", "Service ready"),
                                    UiLanguage.T("服务已就绪 · 耗时 ", "Service ready · elapsed ") +
                                        FormatStartupElapsed(attempt.Elapsed), false);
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
                                    footerLabel.ForeColor = DashboardPalette.Warning;
                                }
                                return StartupOutcome.Ready;
                            }
                        }

                        double percent = 66 + 33 * (1 - Math.Exp(-elapsed / 15.0));
                        string stage = StartupStageLabel(watchdog.LastStage, elapsed);
                        string loadFeedback;
                        if (watchdog.LastStageFraction.HasValue)
                        {
                            int stagePercent = (int)Math.Round(
                                watchdog.LastStageFraction.Value * 100.0);
                            loadFeedback = UiLanguage.T(
                                "仍在加载 · 当前阶段 " + stagePercent + "%",
                                "Still loading · this stage " + stagePercent + "%");
                        }
                        else
                        {
                            loadFeedback = UiLanguage.T("正在等待引擎完成加载",
                                "Waiting for the engine to finish loading");
                        }
                        ShowStartupStage(attempt, StartupPhase.Load, Math.Min(99, percent), stage,
                            loadFeedback, true);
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
                footerLabel.ForeColor = DashboardPalette.Warning;
                TrayHost.Notify(footerLabel.Text);
                MarkStartupTerminal(footerLabel.Text, false, true);
            }
            else
            {
                // Never claim the attempt stopped when its process/key could
                // not be cleaned up. Keep the endpoint on the attempt's port so
                // the survivor can still be addressed by Stop service.
                running = EnginePortOpen(150);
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
            int startedPort = ActiveEnginePort();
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
                        engineInternalPort = 0;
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

        private bool HasVisibleOwnedModalForm()
        {
            Form[] owned = OwnedForms;
            for (int i = 0; i < owned.Length; i++)
            {
                Form f = owned[i];
                if (f != null && !f.IsDisposed && f.Visible && f.Modal) return true;
            }
            return false;
        }

        private async Task CheckAutoStopAsync()
        {
            int limitSec = EffectiveAutoStopSeconds();
            // Hosted B3 pages keep their branch root cached after tab switches, so
            // page-lifetime flags (gpuDialogOpen / lanDialogOpening) stay true even
            // after the user leaves the page. Only real service work, active proxy
            // traffic and on-screen modal UI defer background sleep; the busy flag
            // already covers post-close apply/restart work.
            if (limitSec <= 0 || !running || busy || refreshing || requestBusy ||
                gpuOpeningPreparing || agentDialogOpening || modelPickerOpening ||
                !Enabled || HasVisibleOwnedModalForm() || HasActiveModalPage() ||
                (ActiveForm != null && ActiveForm != this))
            {
                return;
            }
            OnDemandProxy activeProxy;
            lock (onDemandProxyGate) { activeProxy = onDemandProxy; }
            if (activeProxy != null)
            {
                if (activeProxy.ActiveConnections > 0)
                {
                    lastServiceActivityUtc = DateTime.UtcNow;
                    return;
                }
                if (activeProxy.LastActivityUtc > lastServiceActivityUtc)
                {
                    lastServiceActivityUtc = activeProxy.LastActivityUtc;
                }
            }
            if (lastServiceActivityUtc == default(DateTime))
            {
                lastServiceActivityUtc = DateTime.UtcNow;
                return;
            }
            if ((DateTime.UtcNow - lastServiceActivityUtc).TotalSeconds < limitSec)
            {
                return;
            }
            stopReasonHint = "auto_stop";
            bool wantStandby = onDemandWakeEnabled && !NeedsSetup();
            if (AutoStopActionOverride != null) await AutoStopActionOverride();
            else await StopServiceAsync(wantStandby);
            stopReasonHint = "manual_stop";
            if (!running)
            {
                if (wantStandby && IsStandbySleeping())
                {
                    footerLabel.Text = UiLanguage.T(
                        "空闲已达 " + EngineTuning.FormatAutoStopDuration(limitSec, false) + "，已自动休眠释放显存（收到请求自动唤醒）",
                        "Slept after " + EngineTuning.FormatAutoStopDuration(limitSec, true) + " idle to free VRAM (will wake on request)");
                }
                else
                {
                    footerLabel.Text = UiLanguage.T("已按设置自动停止服务",
                        "Service stopped automatically");
                }
                footerLabel.ForeColor = DashboardPalette.Warning;
                TrayHost.Notify(footerLabel.Text);
            }
        }

        private void ShowRunHistory()
        {
            OpenRunHistoryPage();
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

        private async Task StopServiceAsync(bool enterStandby = false)
        {
            if (busy)
            {
                return;
            }
            if (!running)
            {
                if (IsStandbySleeping() && !enterStandby)
                {
                    StopOnDemandProxy();
                    SetStopped();
                    UpdatePageHeaderStatus();
                    footerLabel.Text = UiLanguage.T("服务已停止", "Service stopped");
                    footerLabel.ForeColor = DashboardPalette.Muted;
                }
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
                stoppedRun = !enterStandby && stopReasonHint == "manual_stop" ? runHistoryRecorder : null;
            stoppingToStandby = enterStandby && onDemandWakeEnabled;
            SetOperationBusy(true);
            try
            {
                SetBusy(enterStandby ? UiLanguage.T("正在休眠释放显存", "Sleeping to free VRAM") : "正在停止服务");
                startButton.Text = enterStandby ? UiLanguage.T("休眠中…", "Sleeping…") : UiLanguage.T("停止中…", "Stopping…");
                startButton.Icon = FlatIcon.Stop;
                bool stopped = await StopServerInternalAsync(
                    stopReasonHint ?? "manual_stop", stoppingToStandby);
                if (!stopped)
                {
                    SetError("停止失败：" + ActiveEnginePort() + " 仍在监听。");
                    DiagnosticsLog.Warn(DiagnosticsArea.Service, "停止服务", "失败",
                        "端口 " + ActiveEnginePort() + " 仍在监听", "");
                    return;
                }
                running = false;
                loaded = false;
                requestBusy = false;
                if (enterStandby && onDemandWakeEnabled && !NeedsSetup())
                {
                    EnsureOnDemandProxyRunning();
                }
                else
                {
                    StopOnDemandProxy();
                }
                SetStopped();
                if (enterStandby && (IsStandbySleeping() || stoppingToStandby))
                {
                    footerLabel.Text = UiLanguage.T(
                        "引擎已休眠释放显存 · 端口 " + ServerEndpoint.Port + " 保持待命，收到请求自动唤醒",
                        "Engine slept to free VRAM · Port " + ServerEndpoint.Port + " on standby");
                    footerLabel.ForeColor = DashboardPalette.Accent;
                }
                DiagnosticsLog.Record(new DiagnosticsEntry { OperationId = serviceTrace == null ? null : serviceTrace.Id,
                    Level = "INFO", Area = DiagnosticsArea.Service, Operation = enterStandby ? "休眠服务" : "停止服务", Stage = "完成",
                    Message = "端口 " + ServerEndpoint.Port });
            }
            finally
            {
                SetOperationBusy(false);
                stoppingToStandby = false;
                UpdateLanShareButton();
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

        private void PreserveOrClearLanStateForStop(bool preserveLanStandby)
        {
            if (preserveLanStandby && onDemandWakeEnabled && IsOnDemandProxyActive())
            {
                // Proxy keeps listening during standby; keep LAN companion
                // service and topology state alive so phone presence survives.
                lanServiceStateKnown = true;
                lanServiceShareEnabled = ListeningOnAnyAddress(ServerEndpoint.Port);
                lanServiceApiKey = lanServiceShareEnabled ? lanApiKey : null;
                return;
            }
            ClearActualLanState();
        }

        private async Task<bool> StopServerInternalAsync()
        {
            return await StopServerInternalAsync(stopReasonHint ?? "manual_stop", false);
        }

        private async Task<bool> StopServerInternalAsync(string reason, bool preserveLanStandby = false)
        {
            stopReasonHint = "manual_stop";
            // The key is already in the running server's memory (it is read
            // before the listener binds), so the temporary file is no longer
            // needed on any stop path.
            DeleteLanKeyFile();
            int targetPort = ActiveEnginePort();
            if (!EnginePortOpen())
            {
                engineInternalPort = 0;
                DeleteLanKeyFile();
                PreserveOrClearLanStateForStop(preserveLanStandby);
                CompleteRunHistory(string.IsNullOrEmpty(reason) ? "manual_stop" : reason, -1);
                return true;
            }

            int pid = FindPidByPort(targetPort);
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
                            bool closed = !PortOpen(targetPort);
                            if (closed)
                            {
                                engineInternalPort = 0;
                                DeleteLanKeyFile();
                                PreserveOrClearLanStateForStop(preserveLanStandby);
                                CompleteRunHistory(string.IsNullOrEmpty(reason) ? "manual_stop" : reason, -1);
                            }
                            return closed;
                        }
                    }
                }
            }
            catch
            {
                bool closed = !PortOpen(targetPort);
                if (closed)
                {
                    engineInternalPort = 0;
                    DeleteLanKeyFile();
                    PreserveOrClearLanStateForStop(preserveLanStandby);
                    CompleteRunHistory(string.IsNullOrEmpty(reason) ? "manual_stop" : reason, -1);
                }
                return closed;
            }

            for (int i = 0; i < 30; i++)
            {
                await Task.Delay(200);
                if (!PortOpen(targetPort))
                {
                    engineInternalPort = 0;
                    DeleteLanKeyFile();
                    PreserveOrClearLanStateForStop(preserveLanStandby);
                    CompleteRunHistory(string.IsNullOrEmpty(reason) ? "manual_stop" : reason, -1);
                    return true;
                }
            }
            return false;
        }

        private async Task OnContextClickedAsync(int index)
        {
            UiSyncContext.Ensure();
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
                footerLabel.ForeColor = DashboardPalette.Warning;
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
                footerLabel.ForeColor = DashboardPalette.Warning;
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
                    footerLabel.ForeColor = DashboardPalette.Warning;
                    return;
                }
                footerLabel.Text = "已恢复原设置";
                footerLabel.ForeColor = DashboardPalette.Warning;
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
                        footerLabel.ForeColor = DashboardPalette.Warning;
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
            UiSyncContext.Ensure();
            if (busy || modelPickerOpening)
            {
                return;
            }

            int navRevision = navigationRevision;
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
                    if (IsDisposed || Disposing || navRevision != navigationRevision) return;
                }
                using (var picker = new ModelPickerForm(currentPath,
                    currentAlias, root, preloaded, hadBasaltFile))
                {
                    modelPicker = picker;
                    try
                    {
                        // Picker is a modal popup over the current page, not a
                        // hosted page: the overview keeps its layout and state.
                        if (picker.ShowModalWindow(this) != DialogResult.OK ||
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
            UiSyncContext.Ensure();
            if (updateCheckRunning || updateInProgress || busy || IsSetupBlocking ||
                launcherUpdateInProgress)
            {
                return;
            }
            bool sameCachedEngine = engineChannel != null &&
                !string.IsNullOrWhiteSpace(root) &&
                string.Equals(EngineChannelDetector.NormalizeRoot(engineChannel.Root),
                    EngineChannelDetector.NormalizeRoot(root), StringComparison.OrdinalIgnoreCase) &&
                ExeMetadataMatches(root, engineChannel.Identity);
            if (!sameCachedEngine)
            {
                pendingCommunity = null;
                latestReleaseTag = null;
                basaltUpdateAvailable = false;
            }
            EngineUpdatePolicy currentPolicy = sameCachedEngine
                ? EngineChannelDetector.PolicyFor(engineChannel) : null;
            bool officialReady = sameCachedEngine && pendingCommunity == null &&
                (engineChannel.OfficialAuthenticated ||
                 (currentPolicy != null && currentPolicy.AllowOfficialCheck &&
                  currentPolicy.AllowOfficialOverwrite));
            if (sameCachedEngine && pendingCommunity != null && basaltUpdateAvailable &&
                engineChannel.IsConfirmed && engineChannel.IsCommunity &&
                engineChannel.Kind == pendingCommunity.Channel)
            {
                await RunOnlineUpdateAsync(pendingCommunity.Tag);
                return;
            }
            if (officialReady && !string.IsNullOrWhiteSpace(latestReleaseTag) &&
                (string.IsNullOrWhiteSpace(localBasaltVersion) ||
                 BasaltUpdateChecker.CompareVersions(latestReleaseTag, localBasaltVersion) > 0))
            {
                await RunOnlineUpdateAsync(latestReleaseTag);
                return;
            }
            // One click on the engine version card checks the release feed,
            // verifies the original official files on demand when the folder
            // is blocked by policy (for example a stale credential), then
            // installs a newly found update without another dialog.
            await CheckForUpdatesAsync(true, true);
            if (IsDisposed || updateInProgress || updateCheckRunning) return;
            string installTag = pendingCommunity != null
                ? (basaltUpdateAvailable ? pendingCommunity.Tag : null)
                : (basaltUpdateAvailable ? latestReleaseTag : null);
            if (!string.IsNullOrWhiteSpace(installTag))
            {
                await RunOnlineUpdateAsync(installTag);
            }
        }

        private async Task OnLauncherUpdateButtonClickAsync()
        {
            UiSyncContext.Ensure();
            if (launcherUpdateCheckRunning || launcherUpdateInProgress || updateInProgress ||
                busy || IsSetupBlocking)
            {
                return;
            }
            if (pendingLauncherUpdate != null)
            {
                await StartLauncherUpdateAsync();
                return;
            }

            if (launcherUpdateButton != null)
            {
                launcherUpdateButton.Enabled = false;
                launcherUpdateButton.Text = UiLanguage.T("正在检查控制台更新…", "Checking console update…");
                launcherUpdateButton.ForeColor = DashboardPalette.Muted;
                launcherUpdateButton.BorderColor = Color.Transparent;
                launcherUpdateButton.Invalidate();
            }
            bool found = false;
            try
            {
                found = await CheckLauncherUpdateAsync(true);
            }
            finally
            {
                if (!IsDisposed && launcherUpdateButton != null)
                    launcherUpdateButton.Enabled = true;
            }
            if (IsDisposed || Disposing) return;
            if (found && pendingLauncherUpdate != null)
            {
                await StartLauncherUpdateAsync();
                return;
            }
            if (launcherUpdateCheckFailed)
            {
                if (launcherUpdateButton != null)
                {
                    launcherUpdateButton.Text = UiLanguage.T("控制台更新失败 · 重试", "Console update failed · retry");
                    launcherUpdateButton.ForeColor = DashboardPalette.Warning;
                    launcherUpdateButton.BorderColor = DashboardPalette.Stroke;
                    launcherUpdateButton.Invalidate();
                }
                return;
            }
            if (pendingLauncherUpdate == null)
                ShowLauncherLatestStatus();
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
                    ct => LauncherUpdateFetchOverride != null
                        ? LauncherUpdateFetchOverride(ct)
                        : LauncherUpdateChecker.FetchLatestRelease(launcherTarget, ct),
                    LauncherUpdateCheckTimeoutMs,
                    "控制台版本检查超时");
                int comparison = BasaltUpdateChecker.CompareVersions(
                    release.Tag, LauncherUpdateChecker.CurrentVersion);
                if (comparison > 0)
                {
                    ShowLauncherUpdateAvailable(release);
                    if (manual)
                    {
                        footerLabel.ForeColor = DashboardPalette.Warning;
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

        private async void OnUpdateNoticeClicked(object sender, EventArgs e)
        {
            // Top-right update pill triggers in-app one-click update directly,
            // matching the bottom-left Engine / Console update buttons instead
            // of opening GitHub in an external browser.
            if (basaltUpdateAvailable && !string.IsNullOrWhiteSpace(latestReleaseTag))
            {
                await OnUpdateButtonClickAsync();
                return;
            }
            if (pendingLauncherUpdate != null && !string.IsNullOrWhiteSpace(pendingLauncherUpdate.Tag))
            {
                await OnLauncherUpdateButtonClickAsync();
            }
        }

        /// <summary>
        /// Renders the compact top-right update pill beside the Start/Stop
        /// button. Clicking it launches the in-app update directly.
        /// </summary>
        private void RefreshUpdateNotice()
        {
            if (launcherUpdateNotice == null)
            {
                return;
            }

            bool hasEngine = basaltUpdateAvailable && !string.IsNullOrWhiteSpace(latestReleaseTag);
            bool hasConsole = pendingLauncherUpdate != null &&
                !string.IsNullOrWhiteSpace(pendingLauncherUpdate.Tag);
            bool wasVisible = launcherUpdateNotice.Visible;
            string prevText = launcherUpdateNotice.Text;

            if (!hasEngine && !hasConsole)
            {
                launcherUpdateNotice.Text = "";
                launcherUpdateNotice.Visible = false;
                if (wasVisible) ApplyResponsiveLayout();
                return;
            }

            string engineTag = hasEngine
                ? (pendingCommunity == null
                    ? latestReleaseTag
                    : CommunityUpdates.ShortDisplayTag(pendingCommunity.Channel, latestReleaseTag))
                : "";
            string consoleTag = hasConsole ? pendingLauncherUpdate.Tag : "";

            string pillText;
            string tipText;
            if (hasEngine && hasConsole)
            {
                pillText = UiLanguage.T(engineTag + " 等 2 项可更新", "2 updates ready");
                string engineName = pendingCommunity == null
                    ? "Basalt" : EngineChannelSnapshot.KindLabel(pendingCommunity.Channel);
                tipText = UiLanguage.T(
                    "点击直接在线更新 " + engineName + " " + engineTag + "（控制台 " + consoleTag + " 也可更新）",
                    "Click to update " + engineName + " " + engineTag + " directly (Console " + consoleTag + " also available)");
            }
            else if (hasEngine)
            {
                pillText = UiLanguage.T(engineTag + " 可更新", "Update " + engineTag);
                string engineName = pendingCommunity == null
                    ? "Basalt" : EngineChannelSnapshot.KindLabel(pendingCommunity.Channel);
                tipText = UiLanguage.T(
                    "点击直接在线更新 " + engineName + " 到 " + engineTag,
                    "Click to update " + engineName + " to " + engineTag);
            }
            else
            {
                pillText = UiLanguage.T("控制台 " + consoleTag + " 可更新", "Console " + consoleTag);
                tipText = UiLanguage.T(
                    "点击直接更新控制台到 " + consoleTag,
                    "Click to update the console to " + consoleTag);
            }

            launcherUpdateNotice.Text = pillText;
            launcherUpdateNotice.Visible = activePageEntry == null;
            if (footerTip != null)
            {
                footerTip.SetToolTip(launcherUpdateNotice, tipText);
            }
            if (wasVisible != launcherUpdateNotice.Visible ||
                !string.Equals(prevText, pillText, StringComparison.Ordinal))
            {
                ApplyResponsiveLayout();
            }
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
                launcherUpdateButton.ForeColor = DashboardPalette.Warning;
                launcherUpdateButton.BorderColor = DashboardPalette.Stroke;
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
            if (release == null || launcherUpdateInProgress || busy || IsSetupBlocking || updateCheckRunning)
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
            if (release == null || launcherUpdateInProgress || updateInProgress || busy || IsSetupBlocking)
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
                                footerLabel.ForeColor = DashboardPalette.Warning;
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
                launcherUpdateButton.ForeColor = DashboardPalette.Warning;
                launcherUpdateButton.BorderColor = DashboardPalette.Stroke;
                footerLabel.ForeColor = DashboardPalette.Warning;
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
                launcherUpdateButton.ForeColor = DashboardPalette.Warning;
                launcherUpdateButton.BorderColor = DashboardPalette.Stroke;
                footerLabel.ForeColor = DashboardPalette.Warning;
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
                string full = CommunityUpdates.ShortDisplayTag(channel.Kind, CommunityUpdates.InstalledTag(channel));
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
                // The recovered channel invalidates every old failure/update
                // cache derived from the unconfirmed snapshot. Continue the
                // caller's check with a fresh key instead of showing stale
                // updates or an old unverified-channel warning.
                engineRecoveryOffered = false;
                engineRecoveryReason = "";
                engineRecoveryTag = "";
                latestReleaseTag = null;
                latestBasaltPublishedAt = null;
                basaltUpdateAvailable = false;
                pendingCommunity = null;
                lastEngineCheckKey = "";
                lastBasaltUpdateCheckUtc = DateTime.MinValue;
                ApplyBasaltVersionLabel();
                RefreshUpdateNotice();
                if (maintenancePage != null && !maintenancePage.IsDisposed) maintenancePage.RefreshData();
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

        private bool IsOfficialVerificationCandidate(EngineChannelSnapshot channel)
        {
            return channel != null && !channel.IsCommunity && !channel.OfficialAuthenticated &&
                OfficialEngineRecovery.IsEligibleCandidate(channel);
        }

        private string DescribeAutoRecoveryFailure(OfficialRecoveryOutcome outcome)
        {
            if (outcome == null)
                return UiLanguage.T("未能核对当前版本的原始官方文件，当前目录未改动。",
                    "Could not verify the original official files for this version; nothing was changed.");
            if (outcome.MissingManifest || outcome.Code == "manifest_missing")
                return UiLanguage.T("该历史版本未提供官方签名清单，未改动当前目录；旧目录可继续使用。",
                    "This historical release has no signed official manifest; nothing changed and the old folder remains usable.");
            if (outcome.Code == "manifest_invalid")
                return UiLanguage.T("官方发布清单签名验证失败，未改动当前目录。",
                    "Official release manifest signature verification failed; nothing was changed.");
            if (outcome.Code == "manifest_unavailable" || outcome.Code == "download_failed")
                return UiLanguage.T("暂时无法获取官方同版包，未改动当前目录；请稍后重试。",
                    "Could not obtain the signed official package right now; nothing was changed; try again later.");
            if (outcome.Mismatch || outcome.Code == "content_mismatch" ||
                outcome.Code == "package_invalid" || outcome.Code == "package_platform" ||
                outcome.Code == "download_mismatch")
                return UiLanguage.T("当前目录核心文件与官方同版包不一致，已拒绝恢复。",
                    "The current folder's core files do not match the signed official package; recovery was refused.");
            if (outcome.Cancelled)
                return UiLanguage.T("已取消官方版本核对，当前目录未改动。",
                    "Official version verification was cancelled; nothing was changed.");
            if (outcome.Temporary)
                return UiLanguage.T("暂时无法验证官方版本，当前目录未改动。",
                    "Official verification is temporarily unavailable; nothing was changed.");
            return UiLanguage.T("未能核对当前版本的原始官方文件，当前目录未改动。",
                "Could not verify the original official files for this version; nothing was changed.");
        }

        private void ApplyAutoRecoveryFailureState(OfficialRecoveryOutcome outcome, string tag)
        {
            engineRecoveryOffered = true;
            engineRecoveryTag = tag ?? "";
            engineRecoveryReason = UiLanguage.T(
                "自动核对原始文件未通过；可在维护页手动核对或选择原版 ZIP。",
                "Automatic original-file verification failed; verify manually or choose the original ZIP from maintenance.");
            latestReleaseTag = null;
            latestBasaltPublishedAt = null;
            basaltUpdateAvailable = false;
            pendingCommunity = null;
            lastEngineCheckKey = "";
            lastBasaltUpdateCheckUtc = DateTime.UtcNow;
            if (!IsDisposed)
            {
                ApplyBasaltVersionLabel();
                RefreshUpdateNotice();
                footerLabel.ForeColor = DashboardPalette.Warning;
                footerLabel.Text = DescribeAutoRecoveryFailure(outcome);
                updateButton.ForeColor = Color.FromArgb(146, 158, 172);
                updateButton.BorderColor = Color.Transparent;
                updateButton.Invalidate();
            }
            if (maintenancePage != null && !maintenancePage.IsDisposed) maintenancePage.RefreshData();
            try
            {
                DiagnosticsLog.Record(new DiagnosticsEntry
                {
                    Level = "WARN",
                    Area = DiagnosticsArea.Update,
                    Operation = "自动核对当前官方版本",
                    Stage = "失败",
                    Message = DescribeAutoRecoveryFailure(outcome),
                    Detail = "code=" + (outcome == null ? "" : outcome.Code) +
                        "; tag=" + (tag ?? "") + "; detail=" + (outcome == null ? "" : outcome.Error(false))
                });
            }
            catch
            {
            }
        }

        /// <summary>
        /// User-clicked verification for legacy/copied official folders: read the
        /// signed official manifest for the detected version, download the
        /// matching official package, compare every core file read-only and
        /// commit only the official identity record/credential transactionally.
        /// Never bypasses manifest signature, SHA-256, archive or root checks.
        /// </summary>
        private async Task<OfficialRecoveryOutcome> TryAutoVerifyOfficialFilesAsync(
            string expectedRoot, EngineChannelSnapshot channel, int revision, int contextGeneration)
        {
            if (!IsOfficialVerificationCandidate(channel))
            {
                return new OfficialRecoveryOutcome
                {
                    Code = "not_candidate",
                    NotCandidate = true,
                    ErrorZh = "当前目录不符合自动核对条件，未改动任何文件。",
                    ErrorEn = "This folder does not qualify for automatic verification; nothing was changed."
                };
            }
            string tag = OfficialEngineRecovery.SuggestedRecoveryTag(channel);
            if (string.IsNullOrWhiteSpace(tag))
            {
                var unknown = new OfficialRecoveryOutcome
                {
                    Code = "version_unknown",
                    ErrorZh = "未探测到当前引擎的可用官方版本号，无法自动核对原始文件。",
                    ErrorEn = "No usable official version was detected, so the original files cannot be verified automatically."
                };
                ApplyAutoRecoveryFailureState(unknown, tag);
                return unknown;
            }
            OfficialRecoveryOutcome outcome = await RunOfficialRecoveryAsync(expectedRoot,
                delegate(CancellationToken token, Action<int, long, long> progress)
                {
                    if (token.IsCancellationRequested)
                        return new OfficialRecoveryOutcome { Cancelled = true, Code = "cancelled" };
                    BasaltReleaseAsset asset = null;
                    OfficialRecoveryOutcome fetched = OfficialEngineRecovery.FetchRecoveryAssetForDownload(
                        expectedRoot, tag, WindowsArchitecture.CurrentOs, token, out asset);
                    if (fetched == null)
                    {
                        return new OfficialRecoveryOutcome
                        {
                            Code = "manifest_unavailable",
                            Temporary = true,
                            ErrorZh = "官方发布清单检查未返回结果。",
                            ErrorEn = "The official manifest check returned no result."
                        };
                    }
                    if (!fetched.Success || asset == null) return fetched;
                    return OfficialEngineRecovery.RecoverFromVerifiedAsset(expectedRoot, tag, asset,
                        progress, token, delegate
                        {
                            return IsRecoveryTaskCurrent(expectedRoot, revision, contextGeneration);
                        });
                }, revision, contextGeneration, null);
            if (outcome == null)
            {
                outcome = new OfficialRecoveryOutcome
                {
                    Code = "no_result",
                    ErrorZh = "官方版本自动核对未返回结果。",
                    ErrorEn = "Automatic official verification returned no result."
                };
            }
            if (outcome.Cancelled)
            {
                if (!IsDisposed)
                {
                    ApplyBasaltVersionLabel();
                    footerLabel.ForeColor = DashboardPalette.Warning;
                    footerLabel.Text = DescribeAutoRecoveryFailure(outcome);
                    updateButton.Invalidate();
                }
                return outcome;
            }
            if (!outcome.Success)
            {
                ApplyAutoRecoveryFailureState(outcome, tag);
                return outcome;
            }
            EngineChannelSnapshot refreshed = await Task.Run(
                () => BasaltUpdateChecker.DetectChannel(expectedRoot, true));
            if (IsDisposed) return outcome;
            string normalizedExpected = EngineChannelDetector.NormalizeRoot(expectedRoot);
            EngineUpdatePolicy verifiedPolicy = refreshed == null ? null : EngineChannelDetector.PolicyFor(refreshed);
            if (refreshed == null || !refreshed.OfficialAuthenticated ||
                !string.Equals(EngineChannelDetector.NormalizeRoot(refreshed.Root),
                    normalizedExpected, StringComparison.OrdinalIgnoreCase) ||
                verifiedPolicy == null || !verifiedPolicy.AllowOfficialCheck ||
                !verifiedPolicy.AllowOfficialOverwrite ||
                !IsEngineContextCurrent(expectedRoot, contextGeneration))
            {
                var readback = new OfficialRecoveryOutcome
                {
                    Code = "readback_failed",
                    ErrorZh = "官方身份记录未能通过回读确认，当前目录保持未授权状态。",
                    ErrorEn = "The official identity record did not pass read-back verification; the folder remains unauthorized."
                };
                if (IsEngineContextCurrent(expectedRoot, contextGeneration))
                    ApplyAutoRecoveryFailureState(readback, tag);
                return readback;
            }
            if (!IsEngineContextCurrent(expectedRoot, contextGeneration)) return outcome;
            engineChannel = refreshed;
            localBasaltVersion = "v" + refreshed.CompatibleVersion.TrimStart('v', 'V');
            GpuInfo.Invalidate();
            engineRecoveryOffered = false;
            engineRecoveryReason = "";
            engineRecoveryTag = "";
            latestReleaseTag = null;
            latestBasaltPublishedAt = null;
            basaltUpdateAvailable = false;
            pendingCommunity = null;
            lastEngineCheckKey = "";
            lastBasaltUpdateCheckUtc = DateTime.MinValue;
            ApplyBasaltVersionLabel();
            RefreshUpdateNotice();
            if (maintenancePage != null && !maintenancePage.IsDisposed) maintenancePage.RefreshData();
            try
            {
                DiagnosticsLog.Record(new DiagnosticsEntry
                {
                    Level = "INFO",
                    Area = DiagnosticsArea.Update,
                    Operation = "验证当前官方版本",
                    Stage = "已自动恢复",
                    Message = "已自动获取并校验官方签名清单与同版官方包，逐项核对当前目录核心文件一致后恢复官方更新资格",
                    Detail = "tag=" + outcome.Tag + "; mode=" + (outcome.Changed ? "recovered" : "already_authenticated") +
                        "; policy=official; " + refreshed.DiagnosticSummary()
                });
            }
            catch
            {
            }
            return outcome;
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
            int revision, int contextGeneration, Action<string> statusSink = null)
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
                if (statusSink != null)
                    statusSink(UiLanguage.T("正在核对本机版本…", "Verifying local version…"));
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
                                : DashboardPalette.Warning;
                            footerLabel.Text = (slow == DownloadSlowState.Slow
                                    ? UiLanguage.T("下载较慢 · ", "Slow download · ")
                                    : UiLanguage.T("下载 ", "Download ")) +
                                (percent >= 0 ? percent + "% · " : "") + sizeText;
                            updateButton.Invalidate();
                            if (statusSink != null)
                            {
                                statusSink(percent >= 0
                                    ? UiLanguage.T("正在下载同版官方包 " + percent + "% · " + sizeText,
                                        "Downloading matching official package " + percent + "% · " + sizeText)
                                    : UiLanguage.T("正在下载同版官方包 · " + sizeText,
                                        "Downloading matching official package · " + sizeText));
                            }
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
            int revision = basaltStatusRevision;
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
            Func<CancellationToken, T> check, int timeoutMs, string timeoutMessage,
            CancellationToken cancel = default(CancellationToken))
        {
            using (var deadline = new CancellationTokenSource(timeoutMs))
            using (var linked = cancel.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancel) : null)
            {
                CancellationToken token = linked != null ? linked.Token : deadline.Token;
                try
                {
                    T result = await Task.Run(() => check(token));
                    token.ThrowIfCancellationRequested();
                    return result;
                }
                catch (OperationCanceledException ex)
                {
                    if (cancel.IsCancellationRequested) throw;
                    if (!deadline.IsCancellationRequested) throw;
                    throw new TimeoutException(timeoutMessage, ex);
                }
            }
        }

        private async Task CheckForUpdatesAsync(bool manual = false, bool autoVerifyOfficial = false)
        {
            if (updateCheckRunning || updateInProgress || busy || IsSetupBlocking)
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
                engineRecoveryOffered = false;
                engineRecoveryReason = "";
                engineRecoveryTag = "";
                updateButton.Enabled = false;
                updateButton.Text = UiLanguage.T("正在检查更新…", "Checking for updates…");
                updateButton.Invalidate();
            }
            try
            {
                string local = localBasaltVersion;
                EngineChannelSnapshot channel = engineChannel;
                if (manual || channel == null || !channel.ProbeAttempted ||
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
                bool needsCommunityPersist =
                    (!channel.IsCommunity &&
                     channel.ProbeSucceeded &&
                     channel.State == EngineChannelState.InstalledUnconfirmed &&
                     (EngineChannelSnapshot.IsCommunityKind(channel.HintKind))) ||
                    (channel.IsConfirmed &&
                     channel.IsCommunity &&
                     channel.Authentication == "probe" &&
                     channel.ProbeSucceeded);
                if (needsCommunityPersist)
                {
                    string autoZh, autoEn;
                    if (EngineChannelDetector.AutoPersistChannel(channel, out autoZh, out autoEn))
                    {
                        EngineChannelSnapshot persisted = await Task.Run(
                            () => BasaltUpdateChecker.DetectChannel(checkRoot, true));
                        if (!IsEngineContextCurrent(checkRoot, contextGeneration)) return;
                        if (persisted != null && persisted.IsConfirmed && persisted.IsCommunity)
                        {
                            channel = persisted;
                            engineChannel = persisted;
                        }
                    }
                }
                if (!channel.IsCommunity) channel = await TryAutoRecoverOfficialAsync(channel);
                if (!IsEngineContextCurrent(checkRoot, contextGeneration)) return;
                EngineUpdatePolicy preCheckPolicy = channel.IsCommunity
                    ? null : EngineChannelDetector.PolicyFor(channel);
                if (!channel.IsCommunity && manual && autoVerifyOfficial &&
                    (preCheckPolicy == null || !preCheckPolicy.AllowOfficialCheck ||
                     !preCheckPolicy.AllowOfficialOverwrite) &&
                    IsOfficialVerificationCandidate(channel))
                {
                    OfficialRecoveryOutcome verified = await TryAutoVerifyOfficialFilesAsync(
                        checkRoot, channel, revision, contextGeneration);
                    if (!IsEngineContextCurrent(checkRoot, contextGeneration)) return;
                    if (verified == null || verified.Cancelled || !verified.Success)
                    {
                        if (manual && !IsDisposed)
                        {
                            if (verified == null || verified.Cancelled)
                            {
                                ApplyBasaltVersionLabel();
                                footerLabel.ForeColor = DashboardPalette.Warning;
                                footerLabel.Text = DescribeAutoRecoveryFailure(verified);
                            }
                            updateButton.Invalidate();
                        }
                        return;
                    }
                    channel = engineChannel;
                    if (channel == null || !channel.OfficialAuthenticated)
                    {
                        ApplyAutoRecoveryFailureState(null, "");
                        return;
                    }
                }
                checkKey = channel.Kind.ToString() + "|" + EngineOperationTokens.HashRootIdentity(checkRoot);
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
                    if (WindowsArchitecture.CurrentOs != WindowsArchitectureKind.X64)
                    {
                        pendingCommunity = null;
                        latestReleaseTag = null;
                        latestBasaltPublishedAt = null;
                        basaltUpdateAvailable = false;
                        RefreshUpdateNotice();
                        if (manual)
                        {
                            ApplyBasaltVersionLabel();
                            footerLabel.ForeColor = DashboardPalette.Warning;
                            footerLabel.Text = UiLanguage.T(
                                "社区引擎在线更新仅支持 Windows x64。",
                                "Community engine online updates require Windows x64.");
                        }
                        return;
                    }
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
                    latestBasaltPublishedAt = basaltUpdateAvailable ? next.PublishedAt : null;
                    lastEngineCheckKey = checkKey;
                    lastBasaltUpdateCheckUtc = DateTime.UtcNow;
                    SavePreferences();
                    RefreshUpdateNotice();
                    string communityLabel = UiLanguage.T(channel.LabelZh, channel.LabelEn);
                    string shortNext = CommunityUpdates.ShortDisplayTag(next.Channel, next.Tag);
                    string shortInstalled = CommunityUpdates.ShortDisplayTag(channel.Kind, installed);
                    if (basaltUpdateAvailable)
                    {
                        updateButton.Text = communityLabel + " → " + shortNext;
                        updateButton.ForeColor = DashboardPalette.Warning;
                        updateButton.BorderColor = DashboardPalette.Stroke;
                    }
                    else if (manual)
                    {
                        updateButton.Text = BasaltLatestVersionLabel();
                        updateButton.ForeColor = Color.FromArgb(146, 158, 172);
                        updateButton.BorderColor = Color.Transparent;
                        footerLabel.ForeColor = Color.FromArgb(88, 101, 116);
                        footerLabel.Text = UiLanguage.T(
                            channel.LabelZh + " 已是最新版本 " + shortInstalled,
                            channel.LabelEn + " is up to date (" + shortInstalled + ")");
                        ResetBasaltStatusLater(revision);
                    }
                    else
                    {
                        ApplyBasaltVersionLabel();
                    }
                    return;
                }
                pendingCommunity = null;
                EngineUpdatePolicy channelPolicy = EngineChannelDetector.PolicyFor(channel);
                if (!channelPolicy.AllowOfficialCheck)
                {
                    if (OfficialEngineRecovery.IsEligibleCandidate(channel))
                    {
                        engineRecoveryOffered = true;
                        engineRecoveryTag = OfficialEngineRecovery.SuggestedRecoveryTag(channel);
                        engineRecoveryReason = UiLanguage.T(
                            "需要核对此版本的原始文件。本地使用不受影响。",
                            "Verify the original files for this version. Local use is unaffected.");
                    }
                    else
                    {
                        engineRecoveryOffered = false;
                        engineRecoveryReason = "";
                        engineRecoveryTag = "";
                    }
                    DiagnosticsLog.Record(new DiagnosticsEntry
                    {
                        Level = "INFO",
                        Area = DiagnosticsArea.Update,
                        Operation = "检查 Basalt 更新",
                        Stage = engineRecoveryOffered ? "需要核验" : "已跳过",
                        Message = engineRecoveryOffered ? engineRecoveryReason : channelPolicy.ReasonZh,
                        Detail = "state=" + channel.State + "; auth=" + channel.Authentication +
                            "; probe=" + channel.ProbeAttempted + "/" + channel.ProbeSucceeded +
                            "; version=" + channel.ProbeVersion + "; tag=" + engineRecoveryTag +
                            "; policy=" + channelPolicy.ReasonZh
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
                        string reason = engineRecoveryOffered
                            ? UiLanguage.T(engineRecoveryReason, "Verify the original files for this version. Local use is unaffected.")
                            : UiLanguage.T(channelPolicy.ReasonZh, channelPolicy.ReasonEn);
                        if (!engineRecoveryOffered && !string.IsNullOrWhiteSpace(channel.SourceRepository))
                        {
                            reason += "（" + channel.SourceRepository + (string.IsNullOrWhiteSpace(channel.SourceTag)
                                ? "" : " · " + channel.SourceTag) + "）";
                        }
                        footerLabel.ForeColor = DashboardPalette.Warning;
                        footerLabel.Text = reason;
                        updateButton.ForeColor = Color.FromArgb(146, 158, 172);
                        updateButton.BorderColor = Color.Transparent;
                    }
                    if (maintenancePage != null && !maintenancePage.IsDisposed) maintenancePage.RefreshData();
                    return;
                }
                engineRecoveryOffered = false;
                engineRecoveryReason = "";
                engineRecoveryTag = "";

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
                    updateButton.ForeColor = DashboardPalette.Warning;
                    updateButton.BorderColor = DashboardPalette.Stroke;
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
                                footerLabel.ForeColor = DashboardPalette.Warning;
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

                if (IsOnDemandProxyActive())
                {
                    StopOnDemandProxy();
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
                            "无法停止 " + ActiveEnginePort() + " 上的旧服务，更新已取消");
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

                pendingCommunity = null;
                latestReleaseTag = community == null ? tag : null;
                InvalidateEngineCaches();
                EngineChannelSnapshot updatedChannel = ValidationEngineChannel();
                if (community != null && updatedChannel != null && updatedChannel.IsCommunity)
                {
                    localBasaltVersion = CommunityUpdates.InstalledTag(updatedChannel);
                    lastEngineCheckKey = updatedChannel.Kind.ToString() + "|" +
                        EngineOperationTokens.HashRootIdentity(root);
                    lastBasaltUpdateCheckUtc = DateTime.UtcNow;
                }
                else
                {
                    localBasaltVersion = BasaltUpdateChecker.ReadLocalVersion(root) ?? tag;
                }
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
                        finalFooterColor = DashboardPalette.Warning;
                    }
                    else if (updateOutcome == StartupOutcome.Cancelled)
                    {
                        finalFooter = "已更新到 " + tag + "，取消启动后清理未完成，请手动停止服务";
                        finalFooterColor = Color.FromArgb(219, 132, 132);
                    }
                    else
                    {
                        finalFooter = "已更新到 " + tag + "，但服务启动失败，请点“启动服务”";
                        finalFooterColor = DashboardPalette.Warning;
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
                updateButton.ForeColor = DashboardPalette.Warning;
                updateButton.BorderColor = DashboardPalette.Stroke;
                finalFooter = "已停止更新，引擎文件没有改动。";
                finalFooterColor = DashboardPalette.Warning;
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
            statusDot.DotColor = DashboardPalette.Warning;
            statusLabel.Text = UiLanguage.T("更新中", "Updating");
            statusLabel.ForeColor = DashboardPalette.Warning;
            phaseReadout.SetB3Readout("—", "—", "", "", false, false, false);
            speedTrend.ServiceRunning = false;
            detailLabel.Text = status + " · " + detail;
            detailLabel.ForeColor = DashboardPalette.Muted;
            startButton.Enabled = false;
            gpuButton.Enabled = false;
            agentButton.Enabled = false;
            setupButton.Enabled = false;
            settingsButton.Enabled = false;
            openButton.Enabled = false;
            // The active update button stays enabled so its progress text keeps
            // full contrast; its click handler already ignores busy states.
            updateButton.Enabled = updateInProgress;
            launcherUpdateButton.Enabled = launcherUpdateInProgress;
            SetContextButtonsEnabled(false);
            ApplyResponsiveLayout();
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
                : DashboardPalette.Warning;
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
            UiSyncContext.Ensure();
            if (busy || agentDialogOpening)
            {
                return;
            }
            if (agentDialog != null && !agentDialog.IsDisposed)
            {
                NavigateToPrimary("agent", delegate { return agentDialog; },
                    UiLanguage.T("Agent 配置", "Agent settings"), agentButton);
                return;
            }

            int navRevision = navigationRevision;
            agentDialogOpening = true;
            try
            {
                ServerState live = null;
                if (running)
                {
                    await Task.Yield();
                    if (navRevision != navigationRevision) return;
                    live = await Task.Run(() => FetchState());
                    if (IsDisposed || Disposing || navRevision != navigationRevision) return;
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
                if (IsDisposed || Disposing || navRevision != navigationRevision) return;
                string modelArchitecture = cachedInfo == null ? null : cachedInfo.Architecture;
                if (string.IsNullOrWhiteSpace(modelArchitecture) &&
                    !string.IsNullOrWhiteSpace(selectedModelPath))
                {
                    BasaltModelInfo architectureInfo;
                    if (BasaltModelInspector.TryGetCached(selectedModelPath, out architectureInfo))
                    {
                        modelArchitecture = architectureInfo.Architecture;
                    }
                }
                var dialog = new AgentConfigForm(
                    ServerEndpoint.ApiBaseUrl,
                    apiKey,
                    string.IsNullOrWhiteSpace(modelId) ? "Qwen4-35B-A3B" : modelId,
                    contextTokens, modelArchitecture);
                agentDialog = dialog;
                dialog.FormClosed += delegate
                {
                    if (ReferenceEquals(agentDialog, dialog)) agentDialog = null;
                    UpdatePageHeaderStatus();
                };
                bool opened = NavigateToPrimary("agent", delegate { return dialog; },
                    UiLanguage.T("Agent 配置", "Agent settings"), agentButton);
                if (!opened)
                {
                    if (ReferenceEquals(agentDialog, dialog)) agentDialog = null;
                    dialog.Dispose();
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
            UiSyncContext.Ensure();
            if (HasOpenPrimaryPage("lanShare"))
            {
                NavigateToPrimary("lanShare", null, UiLanguage.T("局域网共享", "LAN sharing"), lanShareButton);
                return;
            }
            if (lanDialogOpening)
            {
                footerLabel.ForeColor = DashboardPalette.Muted;
                footerLabel.Text = UiLanguage.T("正在应用局域网共享设置，请稍候…",
                    "Applying LAN sharing settings…");
                return;
            }
            if (busy)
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
                           actualKnown, GetLanCompanionService))
                {
                    DialogResult lanResult = await ShowPageForResultAsync(dialog, "lanShare",
                        UiLanguage.T("局域网共享", "LAN sharing"), lanShareButton);
                    if (lanResult != DialogResult.OK)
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
                        if (IsStandbySleeping())
                        {
                            EnsureOnDemandProxyRunning(true);
                            SetStopped();
                        }
                        else
                        {
                            UpdateLanShareButton();
                        }
                        footerLabel.Text = IsStandbySleeping()
                            ? (lanShareEnabled
                                ? UiLanguage.T("局域网共享已开启 · 休眠待命端口已生效",
                                    "LAN sharing is on · standby port updated")
                                : UiLanguage.T("局域网共享已关闭 · 休眠待命仅本机可访问",
                                    "LAN sharing is off · standby port is local-only"))
                            : (lanShareEnabled
                                ? UiLanguage.T("局域网共享已保存 · 启动服务后生效",
                                    "LAN sharing saved · start the service to apply")
                                : UiLanguage.T("局域网共享已关闭", "LAN sharing is off"));
                        footerLabel.ForeColor = lanShareEnabled
                            ? DashboardPalette.Warning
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
                        if (IsOnDemandProxyActive())
                        {
                            StopOnDemandProxy();
                        }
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
            bool persistLanKey, int peerReserve, int launchPort = 0, bool bindLocalOnly = false)
        {
            int targetPort = launchPort > 0 ? launchPort : ServerEndpoint.Port;
            if (PortOpen(targetPort))
                throw new InvalidOperationException(targetPort + " 已被占用，请先关闭正在监听的服务。");
            string python = RuntimeEnvironment.Python(root);
            if (!File.Exists(python)) throw new InvalidOperationException("缺少 Python 环境，请在配置向导中选择在线修复。");
            if (launchInfo == null || !launchInfo.Valid)
                throw new InvalidOperationException("模型文件不可用，无法启动。");
            // launchCards are ordinals in the CUDA view the service inherits,
            // not physical nvidia-smi indexes. The service runs model_plan in
            // that same inherited environment before it narrows the child.
            string config = LauncherConfig.ForLaunch(root, Contexts[selectedContext].Config,
                selectedModelPath, selectedModelAlias, targetPort, lanShareEnabled, launchCards,
                YarnSelected(launchInfo, selectedContext), peerReserve, physicalCards, bindLocalOnly);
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
            if (bindLocalOnly && serverProcess != null)
            {
                AssignProxyEngineJob(serverProcess);
            }
            pendingRunPid = serverProcess != null ? serverProcess.Id : 0;
            if (serviceTrace != null)
                serviceTrace.Step("进程", "端口 " + targetPort + (bindLocalOnly ? " (代理=" + ServerEndpoint.Port + ")" : "") + " LAN=" + lanShareEnabled,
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

        // URL for Program.OpenBrowser. Null keeps the plain loopback address;
        // while LAN sharing runs, the Web UI goes through a local relay that
        // adds the API key so the browser does not stop at the key screen.
        private string BuildWebUiUrl()
        {
            try
            {
                bool sharing = (running || IsStandbySleeping()) &&
                    (lanServiceStateKnown ? lanServiceShareEnabled : lanShareEnabled);
                if (!sharing || string.IsNullOrWhiteSpace(lanApiKey)) return null;
                lock (webUiProxyGate)
                {
                    if (IsDisposed || Disposing) return null;
                    if (webUiProxy == null)
                    {
                        webUiProxy = new WebUiLocalProxy(delegate { return lanApiKey; });
                    }
                    return webUiProxy.Url;
                }
            }
            catch
            {
                return null;
            }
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
            return FetchState(ActiveEnginePort(), 2500);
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
                // Never treat a missing reading as 0: show a dash and break the trend.
                tile.SetStructuredValue("—", "", "");
                tile.Ratio = 0;
                tile.PushGap();
                return;
            }
            tile.ClearStructuredValue();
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
            UiLanguage.SetCommitted(false);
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
                        UiLanguage.SetCommitted(value.Equals("en", StringComparison.OrdinalIgnoreCase));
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
            RefreshModelHeaderText();
        }

        private static void SplitModelNameAndQuant(string rawName, BasaltModelInfo info,
            out string baseName, out string quant)
        {
            baseName = (rawName ?? "").Trim();
            quant = "";
            if (string.IsNullOrEmpty(baseName)) return;

            string[] tokens = new[]
            {
                "NVFP4", "MXFP8", "MXFP4", "FP8", "FP4", "BF16", "FP16", "INT8", "INT4",
                "Q8_0", "Q6_K", "Q5_K_M", "Q4_K_M", "Q4_K_S", "Q4_0", "AWQ", "GPTQ"
            };
            for (int i = 0; i < tokens.Length; i++)
            {
                string tok = tokens[i];
                string suffixDash = "-" + tok;
                string suffixUnder = "_" + tok;
                string suffixSpace = " " + tok;
                if (baseName.EndsWith(suffixDash, StringComparison.OrdinalIgnoreCase) && baseName.Length > suffixDash.Length)
                {
                    quant = tok;
                    baseName = baseName.Substring(0, baseName.Length - suffixDash.Length).Trim();
                    return;
                }
                if (baseName.EndsWith(suffixUnder, StringComparison.OrdinalIgnoreCase) && baseName.Length > suffixUnder.Length)
                {
                    quant = tok;
                    baseName = baseName.Substring(0, baseName.Length - suffixUnder.Length).Trim();
                    return;
                }
                if (baseName.EndsWith(suffixSpace, StringComparison.OrdinalIgnoreCase) && baseName.Length > suffixSpace.Length)
                {
                    quant = tok;
                    baseName = baseName.Substring(0, baseName.Length - suffixSpace.Length).Trim();
                    return;
                }
            }
        }

        private void RefreshModelHeaderText()
        {
            if (modelButton == null || quantChip == null) return;
            if (string.IsNullOrWhiteSpace(selectedModelPath))
            {
                cachedModelBaseName = UiLanguage.T("未选择模型", "No model");
                cachedModelQuant = "";
            }
            else
            {
                string raw = !string.IsNullOrWhiteSpace(modelDisplayName)
                    ? modelDisplayName
                    : (!string.IsNullOrWhiteSpace(selectedModelAlias) ? selectedModelAlias : Path.GetFileNameWithoutExtension(selectedModelPath));
                BasaltModelInfo info = null;
                try { info = ContextPresets.Inspect(selectedModelPath); } catch { }
                SplitModelNameAndQuant(raw, info, out cachedModelBaseName, out cachedModelQuant);
                if (string.IsNullOrEmpty(cachedModelBaseName)) cachedModelBaseName = raw;
            }
            modelButton.Text = cachedModelBaseName;
            modelButton.AccessibleName = string.IsNullOrEmpty(cachedModelQuant)
                ? cachedModelBaseName
                : (cachedModelBaseName + " " + cachedModelQuant);
            quantChip.Text = cachedModelQuant;
            quantChip.Visible = !string.IsNullOrEmpty(cachedModelQuant);
            if (footerTip != null)
            {
                footerTip.SetToolTip(modelButton, string.IsNullOrWhiteSpace(selectedModelPath)
                    ? UiLanguage.T("点击选择或切换模型", "Click to select or switch model")
                    : ModelSubtitleText());
            }
            if (mainLayoutReady && IsHandleCreated)
            {
                ApplyResponsiveLayout();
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
            autoStopSeconds = EngineTuning.LoadAutoStopSeconds();
            autoStopMinutes = autoStopSeconds >= 60 && autoStopSeconds % 60 == 0
                ? autoStopSeconds / 60 : 0;
            onDemandWakeEnabled = EngineTuning.LoadOnDemandWake();
            UpdateAutoStopButton();
        }

        private void UpdateAutoStopButton()
        {
            if (autoStopButton == null)
            {
                return;
            }
            int limitSec = EffectiveAutoStopSeconds();
            autoStopButton.Text = UiLanguage.T("自动停止", "Auto-stop");
            if (limitSec <= 0)
            {
                autoStopButton.BadgeText = "";
                autoStopButton.AccessibleName = UiLanguage.T("自动停止 · 关", "Auto-stop · off");
            }
            else
            {
                autoStopButton.BadgeText = EngineTuning.FormatAutoStopShort(limitSec, UiLanguage.English);
                autoStopButton.BadgeColor = DashboardPalette.Accent;
                autoStopButton.AccessibleName = UiLanguage.T(
                    "自动停止 · " + EngineTuning.FormatAutoStopDuration(limitSec, false),
                    "Auto-stop · " + EngineTuning.FormatAutoStopDuration(limitSec, true));
            }
            if (footerTip != null) footerTip.SetToolTip(autoStopButton, autoStopButton.AccessibleName);
            autoStopButton.Invalidate();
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
                    UiLanguage.CommittedEnglish ? "en" : "zh"));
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
                int savedSec = EffectiveAutoStopSeconds();
                int savedMin = savedSec >= 60 && savedSec % 60 == 0 ? savedSec / 60 : 0;
                values.Add(new KeyValuePair<string, string>("auto_stop_minutes",
                    savedMin.ToString(CultureInfo.InvariantCulture)));
                values.Add(new KeyValuePair<string, string>("auto_stop_seconds",
                    savedSec.ToString(CultureInfo.InvariantCulture)));
                values.Add(new KeyValuePair<string, string>("on_demand_wake",
                    onDemandWakeEnabled ? "1" : "0"));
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
            addressLabel.Text = ServerEndpoint.ApiBaseUrl;
            if (footerTip != null)
            {
                string tooltip = IsStandbySleeping()
                    ? UiLanguage.T(
                        "点击复制 API 地址 · 休眠待命中，收到请求将自动唤醒模型",
                        "Click to copy API URL · Standby: incoming requests wake the model automatically")
                    : (IsOnDemandProxyActive()
                        ? UiLanguage.T(
                            "点击复制 API 地址 · 按需代理运行中，空闲自动休眠释放显存",
                            "Click to copy API URL · On-demand proxy active; sleeps when idle to free VRAM")
                        : UiLanguage.T(
                            "点击复制 API 地址 · 关闭窗口不会卸载模型",
                            "Click to copy API URL · Model stays loaded on close"));
                footerTip.SetToolTip(addressLabel, tooltip);
            }
        }

        private void UpdateStaticToolTips()
        {
            if (footerTip == null) return;
            footerTip.SetToolTip(addressLabel, UiLanguage.T(
                "点击复制 API 地址 · 关闭窗口不会卸载模型",
                "Click to copy API URL · Model stays loaded on close"));
            footerTip.SetToolTip(autoStopButton, UiLanguage.T(
                "设置自动停止服务", "Set automatic service stop"));
            footerTip.SetToolTip(overviewButton, UiLanguage.T("服务概览", "Overview"));
            footerTip.SetToolTip(historyButton, UiLanguage.T("查看最近运行记录", "View recent run history"));
            footerTip.SetToolTip(modelLibraryButton, UiLanguage.T("已安装与可下载模型", "Installed and downloadable models"));
            footerTip.SetToolTip(launcherUpdateButton, UiLanguage.T(
                "控制台 " + LauncherUpdateLabel() + " · 点击检查并更新控制台",
                "Console " + LauncherUpdateLabel() + " · click to check and update the console"));
            footerTip.SetToolTip(updateButton, UiLanguage.T(
                "引擎 " + BasaltVersionLabel() + " · 点击检查并更新 Basalt",
                "Engine " + BasaltVersionLabel() + " · click to check and update Basalt"));
            footerTip.SetToolTip(launcherUpdateNotice, UiLanguage.T(
                "点击直接在线更新",
                "Click to update directly"));
            footerTip.SetToolTip(settingsButton, UiLanguage.T("打开设置", "Open settings"));
            footerTip.SetToolTip(setupButton, UiLanguage.T("打开配置向导", "Open setup wizard"));
            footerTip.SetToolTip(gpuButton, UiLanguage.T("配置多卡分工", "Configure multi-GPU roles"));
            footerTip.SetToolTip(agentButton, UiLanguage.T("配置编程 Agent 接入", "Configure coding agents"));
            footerTip.SetToolTip(tuningButton, UiLanguage.T(
                "调整模型显存与推理性能参数", "Tune VRAM and inference performance"));
            footerTip.SetToolTip(lanShareButton, UiLanguage.T("局域网共享", "LAN sharing"));
            if (sidebarToggle != null)
            {
                string toggleLabel = sidebarCollapsed
                    ? UiLanguage.T("展开侧栏", "Expand sidebar")
                    : UiLanguage.T("收起侧栏", "Collapse sidebar");
                footerTip.SetToolTip(sidebarToggle, toggleLabel);
            }
        }

        internal void ApplyLanguage()
        {
            Text = UiLanguage.T("Basalt 控制台", "Basalt Console");
#if BASALT_GPU_SIMULATION
            Text = UiLanguage.T("Basalt 控制台 · GPU 模拟测试", "Basalt Console · GPU Simulation");
#endif
            if (overviewButton != null)
            {
                overviewButton.Text = UiLanguage.T("服务概览", "Overview");
                overviewButton.AccessibleName = overviewButton.Text;
            }
            if (historyButton != null)
            {
                historyButton.Text = UiLanguage.T("运行记录", "Run history");
                historyButton.AccessibleName = historyButton.Text;
                if (historyTip != null) historyTip.SetToolTip(historyButton, UiLanguage.T("查看最近运行记录", "View recent run history"));
            }
            if (modelLibraryButton != null)
            {
                modelLibraryButton.Text = UiLanguage.T("模型库", "Models");
                modelLibraryButton.AccessibleName = modelLibraryButton.Text;
                if (historyTip != null) historyTip.SetToolTip(modelLibraryButton,
                    UiLanguage.T("已安装与可下载模型", "Installed and downloadable models"));
            }
            if (gpuButton != null)
            {
                gpuButton.Text = UiLanguage.T("多卡配置", "Multi-GPU");
                gpuButton.AccessibleName = gpuButton.Text;
            }
            if (agentButton != null)
            {
                agentButton.Text = UiLanguage.T("Agent 配置", "Agents");
                agentButton.AccessibleName = agentButton.Text;
            }
            if (tuningButton != null)
            {
                tuningButton.Text = UiLanguage.T("性能调优", "Tuning");
                tuningButton.AccessibleName = tuningButton.Text;
            }
            if (setupButton != null)
            {
                setupButton.Text = UiLanguage.T("配置向导", "Setup wizard");
                setupButton.AccessibleName = setupButton.Text;
            }
            if (settingsButton != null)
            {
                settingsButton.Text = UiLanguage.T("设置", "Settings");
                settingsButton.AccessibleName = settingsButton.Text;
            }
            if (modeLabel != null) modeLabel.Text = UiLanguage.T("本地推理", "Local inference");
            if (resourcesTitleLabel != null) resourcesTitleLabel.Text = UiLanguage.T("资源监控", "Resources");
            if (openButton != null) openButton.Text = UiLanguage.T("打开 Web UI", "Open Web UI");
            if (gpuTempMetric != null) gpuTempMetric.Text = UiLanguage.T("GPU 温度", "GPU Temp");
            if (gpuPowerMetric != null) gpuPowerMetric.Text = UiLanguage.T("GPU 功耗", "GPU Power");
            if (cpuMetric != null) cpuMetric.Text = UiLanguage.T("CPU 占用", "CPU");
            if (gpuMetric != null) gpuMetric.Text = UiLanguage.T("GPU 占用", "GPU");
            if (ramMetric != null) ramMetric.Text = UiLanguage.T("内存", "RAM");
            if (vramMetric != null) vramMetric.Text = UiLanguage.T("显存", "VRAM");
            if (backgroundMetric != null) backgroundMetric.Text = UiLanguage.T("上下文占用", "Context used");
            if (expertMetric != null) expertMetric.Text = UiLanguage.T("专家", "Experts");
            if (launcherUpdateButton != null)
            {
                launcherUpdateButton.LeftLabel = UiLanguage.T("控制台", "Console");
                if (!launcherUpdateButtonActive && !launcherUpdateInProgress && !launcherUpdateCheckRunning)
                {
                    launcherUpdateButton.Text = LauncherUpdateLabel();
                }
                launcherUpdateButton.Invalidate();
            }
            if (updateButton != null)
            {
                updateButton.LeftLabel = UiLanguage.T("引擎", "Engine");
                updateButton.Invalidate();
            }
            if (statusLabel != null && !busy)
            {
                if (showingStartup) statusLabel.Text = UiLanguage.T("启动中", "Starting");
                else if (!running)
                {
                    bool standby = IsStandbySleeping();
                    statusLabel.Text = standby
                        ? UiLanguage.T("休眠待命", "Standby")
                        : UiLanguage.T("已停止", "Stopped");
                    if (detailLabel != null)
                    {
                        int standbyIdleSec = EffectiveAutoStopSeconds();
                        detailLabel.Text = standby
                            ? (standbyIdleSec > 0
                                ? UiLanguage.T(
                                    "休眠待命 · 端口 " + ServerEndpoint.Port + " · 收到请求自动唤醒 · 空闲 " +
                                        EngineTuning.FormatAutoStopDuration(standbyIdleSec, false) + "休眠",
                                    "Standby · Port " + ServerEndpoint.Port + " · Wake on request · Sleep after " +
                                        EngineTuning.FormatAutoStopShort(standbyIdleSec, true))
                                : UiLanguage.T(
                                    "休眠待命 · 端口 " + ServerEndpoint.Port + " · 收到请求自动唤醒",
                                    "Standby · Port " + ServerEndpoint.Port + " · Wake on request"))
                            : UiLanguage.T("已停止 · " + ServerEndpoint.Port + " 未监听",
                                "Stopped · " + ServerEndpoint.Port + " idle");
                    }
                    if (prefillNoteLabel != null)
                        prefillNoteLabel.Text = UiLanguage.T("等待首次请求", "Waiting for first request");
                }
                else if (loaded)
                {
                    statusLabel.Text = UiLanguage.T("运行中", "Running");
                    if (lastState != null)
                    {
                        double dec = DisplayedDecodeRate(lastState);
                        string dTag = lastState.DecodeLive ? UiLanguage.T("实时", "Live")
                            : (dec > 0 ? UiLanguage.T("上次请求", "Last request") : "");
                        string pTag = lastState.PrefillLive ? UiLanguage.T("实时", "Live")
                            : (lastState.PrefillAvailable ? UiLanguage.T("上次请求", "Last request") : "");
                        phaseReadout.SetB3Readout(
                            dec > 0 ? dec.ToString("N1", CultureInfo.InvariantCulture) : "—",
                            lastState.PrefillAvailable ? Math.Round(lastState.PrefillTokS).ToString("N0", CultureInfo.InvariantCulture) : "—",
                            dTag, pTag, lastState.DecodeLive, lastState.PrefillLive, loaded);
                        if (detailLabel != null)
                            detailLabel.Text = FormatRunningDetailText();
                        if (prefillNoteLabel != null)
                        {
                            int cp = lastState.LastPromptTokens > 0
                                ? (int)Math.Round(100.0 * lastState.LastPromptReused / lastState.LastPromptTokens) : -1;
                            prefillNoteLabel.Text = lastState.LastPromptTokens > 0
                                ? string.Format(
                                    UiLanguage.T("{0} token · {1}s", "{0} tok · {1}s"),
                                    lastState.LastPromptTokens.ToString("N0"),
                                    (lastState.LastPromptMs / 1000.0).ToString("F2"))
                                    + (cp >= 0 ? UiLanguage.T(" · " + cp + "% 缓存", " · " + cp + "% cache") : "")
                                : UiLanguage.T("等待首次请求", "Waiting for first request");
                        }
                    }
                }
            }
            if (activePageEntry != null && pageTitleLabel != null)
            {
                pageTitleLabel.Text = BuildBreadcrumb(ActiveBranch, activePageEntry);
                UpdatePageHeaderStatus();
            }
            UpdateEndpointText();
            UpdateAutoStopButton();
            UpdateLanShareButton();
            UpdateSidebarToggleText();
            UpdateStaticToolTips();
            UpdateDeviceSummary();
            RefreshModelHeaderText();
            if (startButton != null && !busy)
            {
                bool active = running || IsStandbySleeping();
                ApplyServiceButton(active, startButton.Enabled, active
                    ? UiLanguage.T("停止服务", "Stop service")
                    : UiLanguage.T("启动服务", "Start service"));
            }
            ApplyBasaltVersionLabel();
            if (phaseReadout != null) phaseReadout.Invalidate();
            if (contextChip != null) contextChip.Invalidate();
            if (mainLayoutReady && IsHandleCreated) ApplyResponsiveLayout();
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
                Func<string> handler = openBrowserUrlHandler;
                if (handler != null && ReferenceEquals(Program.OpenBrowserUrlProvider, handler))
                {
                    Program.OpenBrowserUrlProvider = null;
                }
                WebUiLocalProxy proxy;
                lock (webUiProxyGate)
                {
                    proxy = webUiProxy;
                    webUiProxy = null;
                }
                if (proxy != null)
                {
                    try { proxy.Dispose(); } catch { }
                }
                StopOnDemandProxy();
                if (proxyEngineJob != null)
                {
                    try { proxyEngineJob.Dispose(); } catch { }
                    proxyEngineJob = null;
                }
                LanCompanionService companion;
                lock (lanCompanionGate)
                {
                    companion = lanCompanion;
                    lanCompanion = null;
                }
                if (companion != null)
                {
                    try { companion.Dispose(); } catch { }
                }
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
            int leftInset = (int)Math.Round(gap * 0.5f);
            Point point = new Point(anchor.Left + leftInset, anchor.Bottom + gap);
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
            get { return DashboardPalette.CardBack; }
        }
        public override Color ImageMarginGradientBegin
        {
            get { return DashboardPalette.CardBack; }
        }
        public override Color ImageMarginGradientMiddle
        {
            get { return DashboardPalette.CardBack; }
        }
        public override Color ImageMarginGradientEnd
        {
            get { return DashboardPalette.CardBack; }
        }
        public override Color MenuBorder
        {
            get { return DashboardPalette.Line; }
        }
        public override Color MenuItemBorder
        {
            get { return DashboardPalette.Line; }
        }
        public override Color MenuItemSelected
        {
            get { return DashboardPalette.SelectionBack; }
        }
        public override Color MenuItemSelectedGradientBegin
        {
            get { return DashboardPalette.SelectionBack; }
        }
        public override Color MenuItemSelectedGradientEnd
        {
            get { return DashboardPalette.SelectionBack; }
        }
        public override Color SeparatorDark
        {
            get { return DashboardPalette.Line; }
        }
        public override Color SeparatorLight
        {
            get { return DashboardPalette.Line; }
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
        private readonly bool footerInHeader;
        private readonly int headerHeightBase;
        private readonly Control anchorControl;
        private readonly float scale;
        private readonly Font titleFont;
        private readonly Font subFont;
        private readonly Font itemFont;
        private readonly Font itemBoldFont;
        private readonly Font footFont;
        private int hoverIndex = -1;
        private int activeIndex = -1;
        private bool readyToClose;
        private bool cloakedForFirstFrame;
        private bool windowShown;
        private bool layeredEntrance;
        private Point targetLocation;

        // Slim single-column vertical flyout without redundant title (the anchor
        // chip already reads "上下文"). 104x258 logical for 8 tiers with short
        // limit header (26 header + 4 top gap + 8x28 rows + 4 bottom gap).
        private const int BaseWidth = 104;
        private const int MaxHeaderWidth = 136;
        private const int MaxBaseWidth = 196;
        private const int BaseHeader = 26;
        private const int BaseListTop = 4;
        private const int BaseRow = 28;
        private const int BaseBottom = 4;
        private const int BaseFooter = 24;

        internal static int NaturalHeight(int itemCount, float dpiScale)
        {
            int baseHeight = BaseHeader + BaseListTop + BaseRow * Math.Max(1, itemCount) + BaseBottom;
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
            int probeHeight = BaseHeader + BaseListTop + BaseRow * Math.Max(1, items.Count) + BaseBottom;
            float fittedScale = dpiScale;
            if (maxHeight > 0 && probeHeight * fittedScale > maxHeight)
            {
                fittedScale = Math.Min(fittedScale,
                    Math.Max(0.75f, maxHeight / (float)probeHeight));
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

            titleFont = B3Fonts.ScaledTextPx(11.5f, FontStyle.Regular, scale);
            subFont = B3Fonts.ScaledTextPx(11f, FontStyle.Regular, scale);
            itemFont = B3Fonts.ScaledTextPx(13f, FontStyle.Regular, scale);
            itemBoldFont = B3Fonts.ScaledTextPx(13f, FontStyle.Bold, scale);
            footFont = B3Fonts.ScaledTextPx(11f, FontStyle.Regular, scale);
            footerInHeader = FitsInHeader(footerText);
            headerHeightBase = footerInHeader ? BaseHeader : 0;

            activeIndex = CurrentItemIndex();
            if (activeIndex < 0 && items.Count > 0)
            {
                activeIndex = 0;
            }

            int baseHeight = headerHeightBase + BaseListTop + BaseRow * Math.Max(1, items.Count) + BaseBottom;
            bool hasBottomFooter = !footerInHeader && !string.IsNullOrWhiteSpace(footerText);
            int popupWidth = ComputePopupWidth();
            ClientSize = new Size(
                popupWidth,
                S(baseHeight + (hasBottomFooter ? BaseFooter : 0)));
            UpdateRegion();

            Shown += delegate
            {
                readyToClose = true;
                Activate();
                Focus();
            };
        }

        private bool FitsInHeader(string footer)
        {
            if (string.IsNullOrWhiteSpace(footer))
            {
                return false;
            }
            int footW = MeasureText(footer, subFont);
            int needed = S(10) + footW + S(10);
            return needed <= S(MaxHeaderWidth);
        }

        private static int MeasureText(string text, Font font)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }
            // Measure through a 96-DPI bitmap DC: pixel-unit fonts paint at 1:1
            // physical size there, while the desktop DC on 200% DPI inflates
            // text widths ~16% and would widen the 164 logical flyout.
            using (var probe = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(probe))
            {
                return TextRenderer.MeasureText(g, text, font,
                    new Size(10000, 1000),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
            }
        }

        private int ComputePopupWidth()
        {
            int width = S(BaseWidth);
            int maxWidth = Math.Max(width, S(MaxBaseWidth));

            if (footerInHeader)
            {
                int footW = MeasureText(footerText, subFont);
                width = Math.Max(width, S(10) + footW + S(10));
            }
            else if (!string.IsNullOrWhiteSpace(footerText))
            {
                int footW = MeasureText(footerText, footFont);
                width = Math.Max(width, S(12) + footW + S(12));
            }

            // Row bounds inset S(4); label starts S(10) in; checkmark column S(22)
            // and right inset S(4) are reserved so labels never clip.
            int labelPadding = S(4 + 10 + 10 + 22 + 4);
            for (int i = 0; i < items.Count; i++)
            {
                string label = items[i].Label;
                if (string.IsNullOrEmpty(label))
                {
                    continue;
                }
                int labelW = Math.Max(MeasureText(label, itemFont),
                    MeasureText(label, itemBoldFont)) + labelPadding;
                if (labelW > width)
                {
                    width = labelW;
                }
            }

            return Math.Min(maxWidth, width);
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

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Fully self-painted rounded surface; never clear a flat rectangle
            // behind the rounded corners.
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Color popBack = DashboardPalette.ButtonBack;
            float penW = Math.Max(1f, 0.75f * scale);
            using (GraphicsPath fillPath = CardPanel.RoundRectF(
                       new RectangleF(0f, 0f, Math.Max(1f, Width), Math.Max(1f, Height)), Sf(6f)))
            using (var fill = new SolidBrush(popBack))
            {
                g.FillPath(fill, fillPath);
            }
            RectangleF frame = new RectangleF(penW / 2f, penW / 2f,
                Math.Max(1f, Width - penW), Math.Max(1f, Height - penW));
            using (GraphicsPath strokePath = CardPanel.RoundRectF(frame, Math.Max(1f, Sf(6f) - penW / 2f)))
            using (var pen = new Pen(DashboardPalette.Stroke, penW))
            {
                g.DrawPath(pen, strokePath);
            }

            if (footerInHeader && !string.IsNullOrWhiteSpace(footerText))
            {
                TextRenderer.DrawText(g, footerText, subFont,
                    new Rectangle(S(10), 0, Width - S(20), S(headerHeightBase)), DashboardPalette.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                float divY = Sf(headerHeightBase) - 0.5f * scale;
                using (var divider = new Pen(
                           DashboardPalette.Mix(DashboardPalette.Line, popBack, 0.65f),
                           Math.Max(1f, 0.5f * scale)))
                {
                    g.DrawLine(divider, S(10), divY, Width - S(10), divY);
                }
            }

            Color selFill = DashboardPalette.Mix(DashboardPalette.PrimaryFill, popBack, 0.18f);
            Color selEdge = Color.FromArgb(UiTheme.IsLight ? 84 : 74, DashboardPalette.PrimaryFill);
            Color hoverFill = DashboardPalette.Mix(DashboardPalette.Ink, popBack, 0.085f);
            int current = CurrentItemIndex();
            for (int i = 0; i < items.Count; i++)
            {
                Rectangle row = RowBounds(i);
                Rectangle paintRow = new Rectangle(row.X, row.Y + S(1),
                    row.Width, Math.Max(1, row.Height - S(2)));
                bool hover = i == hoverIndex;
                bool active = i == activeIndex;
                bool selected = i == current;

                if (selected || hover || active)
                {
                    using (GraphicsPath rp = CardPanel.RoundRectF(paintRow, Sf(4f)))
                    using (var rb = new SolidBrush(selected ? selFill : hoverFill))
                    {
                        g.FillPath(rb, rp);
                        if (selected)
                        {
                            using (var sp = new Pen(selEdge, Math.Max(1f, 0.85f * scale)))
                                g.DrawPath(sp, rp);
                        }
                    }
                }

                Color itemInk = selected
                    ? DashboardPalette.Accent
                    : ((hover || active) ? DashboardPalette.Ink : DashboardPalette.Text);
                int padL = S(10);
                int checkSpace = selected ? S(22) : S(8);
                int textX = row.X + padL;
                int textW = Math.Max(1, row.Width - padL - checkSpace);
                TextRenderer.DrawText(g, items[i].Label, selected ? itemBoldFont : itemFont,
                    new Rectangle(textX, row.Y, textW, row.Height), itemInk,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

                if (selected)
                {
                    float cx = row.Right - 13f * scale;
                    float cy = row.Top + row.Height / 2f;
                    using (var check = new Pen(DashboardPalette.Accent, Math.Max(1.2f, scale * 1.15f)))
                    {
                        check.StartCap = LineCap.Round;
                        check.EndCap = LineCap.Round;
                        check.LineJoin = LineJoin.Round;
                        g.DrawLines(check, new[]
                        {
                            new PointF(cx - 3.8f * scale, cy),
                            new PointF(cx - 1.0f * scale, cy + 2.8f * scale),
                            new PointF(cx + 3.8f * scale, cy - 3.6f * scale)
                        });
                    }
                }
            }

            if (!footerInHeader && !string.IsNullOrWhiteSpace(footerText))
            {
                int footerTop = S(headerHeightBase + BaseListTop + BaseRow * Math.Max(1, items.Count) + BaseBottom);
                TextRenderer.DrawText(g, footerText, footFont,
                    new Rectangle(S(10), footerTop, Width - S(20), S(BaseFooter)), DashboardPalette.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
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
            return new Rectangle(S(4), S(headerHeightBase + BaseListTop) + S(BaseRow * index),
                Width - S(8), S(BaseRow));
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
            using (GraphicsPath path = CardPanel.RoundRect(new Rectangle(0, 0, Width, Height), S(6)))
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

        private float Sf(float value)
        {
            return value * scale;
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
                itemBoldFont.Dispose();
                footFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class AgentConfigForm : B3PageControl
    {
        private readonly Label copyStatus;
        private readonly string currentModel;
        private readonly string currentArchitecture;
        private readonly long currentContext;
        private readonly string apiKey;
        private readonly Dictionary<AgentPresetKind, Label> presetStates =
            new Dictionary<AgentPresetKind, Label>();

        public AgentConfigForm(string baseUrl, string apiKey, string model, long contextTokens)
            : this(baseUrl, apiKey, model, contextTokens, null)
        {
        }

        public AgentConfigForm(string baseUrl, string apiKey, string model,
            long contextTokens, string architecture)
        {
            currentModel = model;
            currentArchitecture = architecture;
            currentContext = contextTokens;
            this.apiKey = string.IsNullOrWhiteSpace(apiKey) ? "local" : apiKey.Trim();
            Text = UiLanguage.T("Agent 配置", "Agent settings");
            ClientSize = new Size(480, 360);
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

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(20, 10);
            title.Size = new Size(330, 32);
            title.Font = new Font("Microsoft YaHei UI", 15.5F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = DashboardPalette.Ink;
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("Agent 配置", "Agent settings");
            Controls.Add(title);

            var card = new CardPanel();
            card.Location = new Point(20, 50);
            card.Size = new Size(440, 116);
            card.BackColor = DashboardPalette.CardBack;
            card.B3Style = true;
            card.Radius = 9;
            Controls.Add(card);

            AddField(card, UiLanguage.T("接口地址", "Base URL"), baseUrl, 6, true);
            AddField(card, "API Key", apiKey, 42, true);
            AddField(card, UiLanguage.T("当前模型", "Model"), model, 78, true);

            var presetTitle = new Label();
            presetTitle.AutoSize = false;
            presetTitle.Location = new Point(20, 180);
            presetTitle.Size = new Size(220, 18);
            presetTitle.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold, GraphicsUnit.Point);
            presetTitle.ForeColor = DashboardPalette.Ink;
            presetTitle.BackColor = Color.Transparent;
            presetTitle.Text = UiLanguage.T("一键接入", "Connect an app");
            Controls.Add(presetTitle);

            AddPresetCard(AgentPresetKind.DeepSeekHarness, "DeepSeek Harness", 20, 212);
            AddPresetCard(AgentPresetKind.WorkBuddy, "WorkBuddy", 248, 212);

            var close = new FlatButton();
            close.Text = UiLanguage.T("关闭", "Close");
            close.Location = new Point(384, 318);
            close.Size = new Size(76, 28);
            close.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
            close.B3Variant = B3ButtonVariant.Secondary;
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
            copyStatus.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
            copyStatus.ForeColor = DashboardPalette.Green;
            copyStatus.BackColor = Color.Transparent;
            copyStatus.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(copyStatus);
            WorkspaceLayout = delegate(int width, int height)
            {
                title.Visible = false;
                int w = width - 2;
                int spacing = height >= 470 ? 54 : 44;
                int fieldHeight = spacing * 3 + 12;
                PlaceInPage(card, 1, 4, w, fieldHeight);
                foreach (Control child in card.Controls)
                {
                    Rectangle b = OriginalBounds(child);
                    int row = b.Y / 36;
                    if (b.Height == 1)
                        PlaceInPage(child, 18, (row + 1) * spacing + 5, w - 36, 1);
                    else
                    {
                        int y = row * spacing + (spacing - 28) / 2 + 6;
                        if (child is FlatButton) PlaceInPage(child, w - 94, y, 76, 28);
                        else if (b.X == 14) PlaceInPage(child, 18, y, 94, 28);
                        else PlaceInPage(child, 118, y, w - 228, 28);
                    }
                }
                int presetsY = fieldHeight + 58;
                PlaceInPage(presetTitle, 2, presetsY - 32, w, 24);
                int tileWidth = (w - 14) / 2;
                foreach (Control tile in Controls)
                {
                    if (!(tile is CardPanel) || tile == card) continue;
                    bool right = OriginalBounds(tile).X > 100;
                    PlaceInPage(tile, right ? width - tileWidth - 1 : 1, presetsY, tileWidth, 116);
                    foreach (Control child in tile.Controls)
                    {
                        Rectangle b = OriginalBounds(child);
                        if (child is FlatButton)
                            PlaceInPage(child, b.X == 10 ? 16 : tileWidth / 2 + 4, 68, (tileWidth - 40) / 2, 30);
                        else PlaceInPage(child, 16, b.Y == 9 ? 13 : 36, tileWidth - 32, 20);
                    }
                }
                int minFooterY = presetsY + 132;
                int footerY = Math.Max(minFooterY, height - 36);
                PlaceInPage(copyStatus, 2, footerY, w - 108, 32);
                PlaceInPage(close, width - 91, footerY, 90, 32);
            };

            // Populate preset states before the window appears so cards do
            // not first paint UiLanguage.T("检测中", "Checking") and then change a frame later.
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
            card.BackColor = DashboardPalette.CardBack;
            card.B3Style = true;
            card.Radius = 9;
            Controls.Add(card);

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(12, 9);
            title.Size = new Size(width - 24, 16);
            title.Font = new Font("Microsoft YaHei UI", 8.1F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = DashboardPalette.Ink;
            title.BackColor = Color.Transparent;
            title.Text = titleText;
            title.AutoEllipsis = true;
            card.Controls.Add(title);

            var state = new Label();
            state.AutoSize = false;
            state.Location = new Point(12, 27);
            state.Size = new Size(width - 24, 14);
            state.Font = new Font("Microsoft YaHei UI", 6.9F, FontStyle.Regular, GraphicsUnit.Point);
            state.ForeColor = DashboardPalette.Muted;
            state.BackColor = Color.Transparent;
            state.Text = UiLanguage.T("检测中", "Checking");
            state.AutoEllipsis = true;
            card.Controls.Add(state);
            presetStates[kind] = state;

            var configure = new FlatButton();
            configure.Text = UiLanguage.T("一键配置", "Connect");
            configure.Location = new Point(10, 55);
            configure.Size = new Size((width - 28) / 2, 25);
            configure.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Bold, GraphicsUnit.Point);
            configure.B3Variant = B3ButtonVariant.Tonal;
            configure.BackColor = Color.Transparent;
            configure.Cursor = Cursors.Hand;
            configure.Click += delegate
            {
                RunPreset(kind, state);
            };
            card.Controls.Add(configure);

            var undo = new FlatButton();
            undo.Text = UiLanguage.T("取消接入", "Disconnect");
            undo.Location = new Point(configure.Right + 8, 55);
            undo.Size = new Size((width - 28) / 2, 25);
            undo.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            undo.B3Variant = B3ButtonVariant.Secondary;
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
                pair.Value.Text = UiLanguage.T(info.State, info.Ready ? "Connected" :
                    (info.HasBasalt ? "Update needed" : "Not connected"));
                pair.Value.ForeColor = info.Ready
                    ? DashboardPalette.Green
                    : DashboardPalette.Warning;
            }
        }

        private void RunPreset(AgentPresetKind kind, Label state)
        {
            string name = AgentPresets.DisplayName(kind);
            var info = AgentPresets.Inspect(kind);
            if (!info.Installed)
            {
                copyStatus.ForeColor = DashboardPalette.Warning;
                copyStatus.Text = "未检测到 " + name + "，请先安装软件后再试。";
                return;
            }

            copyStatus.ForeColor = DashboardPalette.Muted;
            copyStatus.Text = "正在配置 " + name + "…";
            Application.DoEvents();

            var outcome = AgentPresets.Configure(kind,
                ServerEndpoint.ApiBaseUrl, apiKey,
                GetPresetModelName(), GetPresetContextTokens(), currentArchitecture);

            if (outcome.Applied && !AgentPresets.IsBasaltServiceReachable())
            {
                copyStatus.ForeColor = DashboardPalette.Warning;
                copyStatus.Text = name + " 配置已写入；Basalt 服务未启动，请先启动服务再测试连接。";
            }
            else
            {
                copyStatus.ForeColor = outcome.Applied
                    ? DashboardPalette.Green
                    : DashboardPalette.Warning;
                copyStatus.Text = outcome.Message;
            }

            if (outcome.Applied)
            {
                state.Text = UiLanguage.T("已配置", "Connected");
                state.ForeColor = DashboardPalette.Green;
            }
        }

        private void UndoPreset(AgentPresetKind kind, Label state)
        {
            string name = AgentPresets.DisplayName(kind);
            var info = AgentPresets.Inspect(kind);
            if (!info.HasBasalt)
            {
                copyStatus.ForeColor = DashboardPalette.Warning;
                copyStatus.Text = "当前没有可取消的 " + name + " Basalt 配置。";
                return;
            }

            copyStatus.ForeColor = DashboardPalette.Muted;
            copyStatus.Text = "正在取消 " + name + " 接入…";
            Application.DoEvents();

            var outcome = AgentPresets.Undo(kind);
            copyStatus.ForeColor = outcome.Applied
                ? DashboardPalette.Green
                : DashboardPalette.Warning;
            copyStatus.Text = outcome.Message;
            RefreshPresetStates();
            if (outcome.Applied)
            {
                state.Text = UiLanguage.T("未配置", "Not connected");
                state.ForeColor = DashboardPalette.Warning;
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
            copy.Text = UiLanguage.T("复制", "Copy");
            copy.Location = new Point(370, y - 1);
            copy.Size = new Size(54, 26);
            copy.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            copy.B3Variant = B3ButtonVariant.SubtleCard;
            copy.BackColor = Color.Transparent;
            copy.Cursor = Cursors.Hand;
            copy.Click += delegate
            {
                try
                {
                    Clipboard.SetText(value ?? "");
                    copyStatus.Text = UiLanguage.T("已复制：", "Copied: ") + label;
                }
                catch
                {
                    copyStatus.Text = UiLanguage.T("复制失败", "Copy failed");
                }
            };
            card.Controls.Add(copy);

            if (y < 78)
            {
                var line = new Panel();
                line.Location = new Point(14, y + 26);
                line.Size = new Size(412, 1);
                line.BackColor = DashboardPalette.InnerLine;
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
        internal bool B3Style;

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
            if (B3Style)
            {
                float d = Math.Max(4f, Math.Min(unit, 7f * UiScale.For(this)));
                using (var core = new SolidBrush(shownColor))
                {
                    e.Graphics.FillEllipse(core, cx - d / 2f, cy - d / 2f, d, d);
                }
                return;
            }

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
        private bool viewActive = true;
        private bool terminal;
        private double advanceStart = -1;
        private double readyStart = -1;
        private const double ReadyDuration = 0.52;
        private readonly System.Windows.Forms.Timer pulseTimer = new System.Windows.Forms.Timer { Interval = 16 };
        private readonly System.Diagnostics.Stopwatch pulseClock = System.Diagnostics.Stopwatch.StartNew();
        internal bool B3Style;
        private bool wakeStyle;

        internal bool WakeStyle
        {
            get { return wakeStyle; }
            set
            {
                if (wakeStyle == value) return;
                wakeStyle = value;
                Invalidate();
            }
        }

        internal bool IsTerminal
        {
            get { return terminal; }
            set
            {
                if (terminal == value) return;
                terminal = value;
                SyncPulse();
            }
        }

        private bool HasPulse
        {
            get
            {
                return viewActive && Visible && !terminal && UiMotion.Enabled &&
                    (readyStart < 0 || pulseClock.Elapsed.TotalSeconds - readyStart < ReadyDuration);
            }
        }

        private void SyncPulse()
        {
            bool active = HasPulse;
            if (pulseTimer.Enabled != active) pulseTimer.Enabled = active;
            if (active && !pulseClock.IsRunning) pulseClock.Start();
            Invalidate();
        }

        internal void SetActive(bool active)
        {
            viewActive = active;
            SyncPulse();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Disposing && !IsDisposed) SyncPulse();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                pulseTimer.Dispose();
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
            pulseTimer.Tick += delegate
            {
                if (!HasPulse)
                {
                    pulseTimer.Enabled = false;
                    Invalidate();
                    return;
                }
                Invalidate();
            };
            BackColor = Color.Transparent;
        }

        public int Value
        {
            get { return value; }
            set
            {
                int next = Math.Max(0, Math.Min(100, value));
                if (next == this.value) return;
                bool surge = next - this.value >= 5;
                this.value = next;
                readyStart = -1;
                if (next == 0 || terminal || !UiMotion.Enabled)
                {
                    UiMotion.Stop(this);
                    displayValue = next;
                    advanceStart = -1;
                    SyncPulse();
                    return;
                }
                if (surge) advanceStart = pulseClock.Elapsed.TotalSeconds;
                // Finishing at 100% responds slightly faster so the completed
                // frame lands promptly instead of trailing the readout.
                float response = next >= 100 ? 0.24f : 0.34f;
                UiMotion.Spring(this, "startup-progress", displayValue, next, response, 1.0f,
                    delegate(float progress)
                    {
                        displayValue = Math.Max(0f, Math.Min(100f, progress));
                        if (IsDisplayComplete && readyStart < 0)
                            readyStart = pulseClock.Elapsed.TotalSeconds;
                        Invalidate();
                    }, 0.04f);
                SyncPulse();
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

        private static Color WithAlpha(Color color, int alpha)
        {
            return Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), color.R, color.G, color.B);
        }

        // Both edges fade out, even when the band is clipped by the advancing fill.
        private static void DrawSheen(Graphics g, RectangleF rail, float center, float width, int alpha)
        {
            if (alpha <= 0 || width < 2f) return;
            var rect = new RectangleF(center - width * 0.72f, rail.Y, width, rail.Height);
            Color tint = Color.FromArgb(255, 247, 197);
            using (var brush = new LinearGradientBrush(rect, WithAlpha(tint, 0), WithAlpha(tint, 0), 0f))
            {
                brush.InterpolationColors = new ColorBlend
                {
                    Positions = new[] { 0f, 0.36f, 0.72f, 1f },
                    Colors = new[] { WithAlpha(tint, 0), WithAlpha(tint, alpha / 4),
                        WithAlpha(tint, alpha), WithAlpha(tint, 0) }
                };
                g.FillRectangle(brush, rect);
            }
        }

        // On-demand wake lifts the ribbon with a soft warm glow that fades out
        // just before the leading edge. No dark tick grooves: they read as black
        // scale marks inside the bar. The leading edge stays pixel-identical so
        // milestone alignment is unchanged.
        private static void DrawWakeLift(Graphics g, RectangleF rail, float end, bool light)
        {
            float bodyEnd = end - rail.Height * 0.45f;
            if (bodyEnd <= 2f) return;
            float fadeW = Math.Max(6f, rail.Height * 0.9f);
            float fadeStart = bodyEnd > fadeW * 2f ? 1f - fadeW / bodyEnd : 0.06f;
            var rect = new RectangleF(0f, rail.Y, bodyEnd, rail.Height);
            Color tint = Color.FromArgb(255, 238, 190);
            int alpha = light ? 30 : 42;
            using (var brush = new LinearGradientBrush(rect, WithAlpha(tint, alpha), WithAlpha(tint, 0), 0f))
            {
                brush.InterpolationColors = new ColorBlend
                {
                    Positions = new[] { 0f, fadeStart, 1f },
                    Colors = new[] { WithAlpha(tint, alpha * 7 / 10),
                        WithAlpha(tint, alpha), WithAlpha(tint, 0) }
                };
                g.FillRectangle(brush, rect);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 0 || Height <= 0) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            bool light = UiTheme.IsLight;
            bool animate = viewActive && !terminal && UiMotion.Enabled;
            float w = Width;
            float railH = Math.Max(1f, (float)Math.Round(Height * 0.50f));
            var rail = new RectangleF(0, (float)Math.Floor((Height - railH) / 2f), w, railH);
            double seconds = pulseClock.Elapsed.TotalSeconds;
            float end = w * displayValue / 100f;
            using (var trackPath = CardPanel.RoundRectF(rail, railH / 2f))
            {
                using (var track = new SolidBrush(light ? Color.FromArgb(221, 226, 233)
                    : Color.FromArgb(49, 61, 76)))
                    g.FillPath(track, trackPath);
                if (end < 0.8f)
                {
                    if (animate)
                    {
                        GraphicsState state = g.Save();
                        try
                        {
                            g.SetClip(trackPath, CombineMode.Intersect);
                            float cycle = (float)(seconds % 1.6 / 1.6);
                            DrawSheen(g, rail, w * (1.45f * cycle - 0.15f), w * 0.40f, 135);
                        }
                        finally { g.Restore(state); }
                    }
                    return;
                }
            }

            var bounds = new RectangleF(0, rail.Y, Math.Max(railH, end), railH);
            using (var path = CardPanel.RoundRectF(bounds, railH / 2f))
            {
                if (B3Style)
                {
                    // A single satin ribbon. Keep contrast along the direction of
                    // travel so the leading edge never reads as a slider thumb.
                    Color copper = light ? Color.FromArgb(185, 85, 21) : Color.FromArgb(213, 99, 32);
                    Color amber = light ? Color.FromArgb(229, 135, 18) : Color.FromArgb(248, 156, 41);
                    Color gold = light ? Color.FromArgb(247, 177, 41) : Color.FromArgb(255, 204, 89);
                    using (var fill = new LinearGradientBrush(bounds, copper, gold, 0f))
                    {
                        fill.InterpolationColors = new ColorBlend
                        {
                            Positions = new[] { 0f, 0.58f, 1f },
                            Colors = new[] { copper, amber, gold }
                        };
                        g.FillPath(fill, path);
                    }
                    if (wakeStyle)
                    {
                        GraphicsState slotState = g.Save();
                        try
                        {
                            g.SetClip(path, CombineMode.Intersect);
                            DrawWakeLift(g, rail, end, light);
                        }
                        finally { g.Restore(slotState); }
                    }
                    if (!animate) return;
                    GraphicsState state = g.Save();
                    try
                    {
                        g.SetClip(path, CombineMode.Intersect);
                        if (readyStart >= 0)
                        {
                            float t = (float)Math.Min(1, (seconds - readyStart) / ReadyDuration);
                            DrawSheen(g, rail, w * (1.6f * t - 0.18f), w * 0.55f, 142);
                        }
                        else
                        {
                            float cycle = (float)(seconds % 2.35 / 2.35);
                            float band = Math.Min(end * 0.76f, railH * 24f);
                            float x = (end + band) * cycle - band * 0.28f;
                            DrawSheen(g, rail, x, band, 79);
                            // Reserve the stronger accent for real stage jumps.
                            double age = seconds - advanceStart;
                            if (age < 0.48)
                            {
                                float fade = 1f - (float)(age / 0.48);
                                DrawSheen(g, rail, end, Math.Min(end, railH * 19f), (int)(135 * fade));
                            }
                        }
                    }
                    finally { g.Restore(state); }
                    return;
                }
                using (var fill = new LinearGradientBrush(bounds, Color.Black, Color.Black, 0f))
                {
                    fill.InterpolationColors = new ColorBlend
                    {
                        Positions = new[] { 0f, 0.56f, 0.94f, 1f },
                        Colors = light
                            ? new[] { Color.FromArgb(53, 85, 128), Color.FromArgb(44, 118, 161),
                                Color.FromArgb(24, 150, 177), Color.FromArgb(25, 109, 151) }
                            : new[] { Color.FromArgb(198, 88, 40), Color.FromArgb(244, 133, 41),
                                Color.FromArgb(255, 186, 70), Color.FromArgb(255, 218, 140) }
                    };
                    g.FillPath(fill, path);
                }
            }
        }
    }

    /// <summary>
    /// Four real startup milestones: environment checks, engine launch, model
    /// loading and readiness. Only the current node breathes; completed nodes
    /// turn into amber checks and failed/cancelled attempts stop all motion.
    /// </summary>
    internal sealed class StartupMilestoneBar : Control
    {
        private readonly System.Windows.Forms.Timer pulseTimer = new System.Windows.Forms.Timer { Interval = 55 };
        private readonly System.Diagnostics.Stopwatch pulseClock = System.Diagnostics.Stopwatch.StartNew();
        private Font labelFont;
        private Font labelBoldFont;
        private float uiScale = 1f;
        private int completedCount;
        private int activeIndex = -1;
        private StartupPhase phase = StartupPhase.None;
        private bool viewActive;
        private bool wakeMode;

        internal bool WakeMode
        {
            get { return wakeMode; }
            set
            {
                if (wakeMode == value) return;
                wakeMode = value;
                Invalidate();
            }
        }

        internal StartupMilestoneBar()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            pulseTimer.Tick += delegate
            {
                if (!AnimationNeeded)
                {
                    pulseTimer.Stop();
                    Invalidate();
                    return;
                }
                InvalidateActiveNode();
            };
            RebuildFonts();
        }

        private bool AnimationNeeded
        {
            get
            {
                return viewActive && Visible && UiMotion.Enabled && activeIndex >= 0 &&
                    phase != StartupPhase.None && phase != StartupPhase.Ready &&
                    phase != StartupPhase.Cancelled && phase != StartupPhase.Failed;
            }
        }

        internal void SetUiScale(float scale)
        {
            float next = Math.Max(0.5f, scale);
            if (Math.Abs(next - uiScale) < 0.001f) return;
            uiScale = next;
            RebuildFonts();
            Invalidate();
        }

        private void RebuildFonts()
        {
            Font oldLabel = labelFont;
            Font oldBold = labelBoldFont;
            labelFont = B3Fonts.ScaledTextPx(11.2f, FontStyle.Regular, uiScale);
            labelBoldFont = B3Fonts.ScaledTextPx(11.2f, FontStyle.Bold, uiScale);
            if (oldLabel != null) oldLabel.Dispose();
            if (oldBold != null) oldBold.Dispose();
        }

        internal void ApplyPalette()
        {
            Invalidate();
        }

        internal void SetViewActive(bool active)
        {
            viewActive = active;
            SyncPulse();
        }

        internal void Reset()
        {
            completedCount = 0;
            activeIndex = -1;
            phase = StartupPhase.None;
            pulseTimer.Stop();
            Invalidate();
        }

        internal void SetProgress(StartupPhase nextPhase, bool failedOrCancelled, string unusedInfo)
        {
            switch (nextPhase)
            {
                case StartupPhase.Preflight:
                    completedCount = 0;
                    activeIndex = 0;
                    break;
                case StartupPhase.Launch:
                    completedCount = 1;
                    activeIndex = 1;
                    break;
                case StartupPhase.Load:
                    completedCount = 2;
                    activeIndex = 2;
                    break;
                case StartupPhase.Ready:
                    completedCount = 4;
                    activeIndex = -1;
                    break;
                default:
                    activeIndex = -1;
                    break;
            }
            phase = nextPhase;
            SyncPulse();
            Invalidate();
        }

        private void SyncPulse()
        {
            bool active = AnimationNeeded;
            if (pulseTimer.Enabled != active) pulseTimer.Enabled = active;
            if (active && !pulseClock.IsRunning) pulseClock.Start();
        }

        private static float NodeFraction(int index)
        {
            switch (index)
            {
                case 1: return 1f / 3f;
                case 2: return 2f / 3f;
                case 3: return 1f;
                default: return 0f;
            }
        }

        private static float NodeCenterX(float width, float radius, int index)
        {
            float span = Math.Max(0f, width - radius * 2f);
            return radius + span * NodeFraction(index);
        }

        private Rectangle ActiveNodeBounds()
        {
            if (activeIndex < 0) return ClientRectangle;
            float r = Math.Max(4.5f, Math.Min(7f, Height * 0.29f));
            float x = NodeCenterX(Width, r, activeIndex);
            int left = Math.Max(0, (int)Math.Floor(x - r - 10f));
            int right = Math.Min(Width, (int)Math.Ceiling(x + r + 10f));
            return new Rectangle(left, 0, Math.Max(0, right - left), Height);
        }

        private void InvalidateActiveNode()
        {
            Rectangle r = ActiveNodeBounds();
            if (r.Width > 0 && r.Height > 0) Invalidate(r);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Disposing && !IsDisposed) SyncPulse();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                pulseTimer.Dispose();
                if (labelFont != null) labelFont.Dispose();
                if (labelBoldFont != null) labelBoldFont.Dispose();
            }
            base.Dispose(disposing);
        }

        private string[] Labels()
        {
            // Wake labels keep the exact same character counts as manual start so
            // node spacing, connector lines and the right-aligned end never shift.
            return wakeMode
                ? new[]
                {
                    UiLanguage.T("唤醒预检", "Checks"),
                    UiLanguage.T("唤醒引擎", "Engine"),
                    UiLanguage.T("唤醒模型", "Model"),
                    UiLanguage.T("就绪", "Ready")
                }
                : new[]
                {
                    UiLanguage.T("环境检查", "Checks"),
                    UiLanguage.T("启动引擎", "Engine"),
                    UiLanguage.T("加载模型", "Load model"),
                    UiLanguage.T("就绪", "Ready")
                };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 0 || Height <= 0) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            string[] labels = Labels();
            float w = Width;
            float cy = Height / 2f;
            float r = Math.Max(4.5f, Math.Min(7f, Height * 0.29f));
            float[] cx = new float[4];
            float[] labelX = new float[4];
            float[] labelW = new float[4];
            float[] textW = new float[4];
            bool[] doneFlags = new bool[4];
            bool[] currentFlags = new bool[4];
            for (int i = 0; i < 4; i++)
            {
                cx[i] = NodeCenterX(w, r, i);
                doneFlags[i] = i < completedCount;
                currentFlags[i] = i == activeIndex && !doneFlags[i];
                Font measureFont = currentFlags[i] ? labelBoldFont : labelFont;
                textW[i] = TextRenderer.MeasureText(
                    g, labels[i], measureFont, new Size(10000, Height),
                    TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
            }
            // The ready label sits to the left of the final node so the node
            // itself can align with the right edge of the progress bar.
            labelW[3] = textW[3] + 2f;
            labelX[3] = Math.Max(r + 4f, cx[3] - r - 6f - labelW[3]);
            for (int i = 0; i < 3; i++)
            {
                labelX[i] = cx[i] + r + 6f;
                float nextLimit = i == 2 ? labelX[3] - 8f : cx[i + 1] - r - 4f;
                labelW[i] = Math.Max(10f, nextLimit - labelX[i]);
                textW[i] = Math.Min(labelW[i], textW[i]);
            }

            using (var penLine = new Pen(DashboardPalette.Line, 1.4f))
            using (var penDone = new Pen(DashboardPalette.PrimaryFill, 1.6f))
            {
                for (int i = 0; i < 3; i++)
                {
                    // Connector starts after this step's label and stops before the
                    // next label/node, so the line never crosses milestone text.
                    float x1 = labelX[i] + textW[i] + 10f;
                    float x2 = i == 2 ? labelX[3] - 10f : cx[i + 1] - r - 3f;
                    if (x2 <= x1) continue;
                    Pen pen = i < completedCount ? penDone : penLine;
                    g.DrawLine(pen, x1, cy, x2, cy);
                }
            }

            double pulse = AnimationNeeded
                ? (0.5 + 0.5 * Math.Sin((pulseClock.Elapsed.TotalSeconds / 1.8) * Math.PI * 2.0))
                : 0.5;
            for (int i = 0; i < 4; i++)
            {
                float x = cx[i];
                RectangleF labelRect = new RectangleF(labelX[i], 0, labelW[i], Height);
                bool done = doneFlags[i];
                bool current = currentFlags[i];
                if (done)
                {
                    using (var fill = new SolidBrush(DashboardPalette.PrimaryFill))
                        g.FillEllipse(fill, x - r, cy - r, r * 2f, r * 2f);
                    using (var check = new Pen(DashboardPalette.OnPrimary, Math.Max(1.5f, r * 0.30f)))
                    {
                        check.StartCap = LineCap.Round;
                        check.EndCap = LineCap.Round;
                        g.DrawLines(check, new[]
                        {
                            new PointF(x - r * 0.42f, cy + r * 0.02f),
                            new PointF(x - r * 0.10f, cy + r * 0.34f),
                            new PointF(x + r * 0.46f, cy - r * 0.30f)
                        });
                    }
                }
                else if (current)
                {
                    double ripple = AnimationNeeded
                        ? (pulseClock.Elapsed.TotalSeconds / 1.65) % 1.0
                        : 0.6;
                    float rippleR = r + 1.2f + (float)ripple * 4.4f;
                    int rippleAlpha = (int)(76 * (1.0 - ripple));
                    if (rippleAlpha > 0)
                    {
                        using (var ripplePen = new Pen(Color.FromArgb(rippleAlpha, DashboardPalette.Accent), 1.2f))
                            g.DrawEllipse(ripplePen, x - rippleR, cy - rippleR, rippleR * 2f, rippleR * 2f);
                    }
                    int haloAlpha = (int)(38 + 52 * pulse);
                    using (var halo = new SolidBrush(Color.FromArgb(haloAlpha, DashboardPalette.Accent)))
                        g.FillEllipse(halo, x - r - 3.2f, cy - r - 3.2f,
                            (r + 3.2f) * 2f, (r + 3.2f) * 2f);
                    using (var ring = new Pen(DashboardPalette.Accent, 1.7f))
                        g.DrawEllipse(ring, x - r, cy - r, r * 2f, r * 2f);
                    using (var dot = new SolidBrush(DashboardPalette.Accent))
                    {
                        float dr = Math.Max(2.2f, r * 0.46f);
                        g.FillEllipse(dot, x - dr, cy - dr, dr * 2f, dr * 2f);
                    }
                }
                else
                {
                    using (var ring = new Pen(DashboardPalette.Stroke, 1.5f))
                        g.DrawEllipse(ring, x - r, cy - r, r * 2f, r * 2f);
                }

                Color labelColor = done || current ? DashboardPalette.Ink : DashboardPalette.Muted;
                TextFormatFlags labelAlign = i == 3 ? TextFormatFlags.Right : TextFormatFlags.Left;
                TextRenderer.DrawText(g, labels[i], current ? labelBoldFont : labelFont,
                    Rectangle.Round(labelRect), labelColor,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                    labelAlign);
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
        private string decodeMeta = "";
        private string prefillMeta = "";
        private bool decodeLive;
        private bool prefillLive;
        private bool b3Loaded;
        private Color decodeLabelColor = Color.FromArgb(142, 154, 168);
        private Color prefillLabelColor = Color.FromArgb(142, 154, 168);
        private Color decodeValueColor = Color.FromArgb(235, 240, 246);
        private Color prefillValueColor = Color.FromArgb(235, 240, 246);
        internal bool B3Style;
        internal float LayoutInterpolation;

        public PhaseReadout()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
        }

        public void SetB3Readout(string decode, string prefill, string decodeTag, string prefillTag,
            bool isDecodeLive, bool isPrefillLive, bool isLoaded)
        {
            decodeValue = string.IsNullOrEmpty(decode) ? "—" : decode;
            prefillValue = string.IsNullOrEmpty(prefill) ? "—" : prefill;
            decodeMeta = decodeTag ?? "";
            prefillMeta = prefillTag ?? "";
            decodeLive = isDecodeLive;
            prefillLive = isPrefillLive;
            b3Loaded = isLoaded;
            Invalidate();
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
            decodeMeta = "";
            prefillMeta = "";
            decodeLive = false;
            prefillLive = false;
            b3Loaded = false;
            decodeValueColor = Color.FromArgb(125, 138, 153);
            prefillValueColor = Color.FromArgb(125, 138, 153);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            if (B3Style)
            {
                float scale = UiScale.For(this);
                int midX = Width / 2;
                int padX = (int)Math.Round(20f * scale);
                DrawB3Half(e.Graphics, scale, padX, midX - padX,
                    UiLanguage.T("解码速度", "Decode speed"), decodeValue, decodeMeta, decodeLive);
                DrawB3Half(e.Graphics, scale, midX + padX, Width - padX,
                    UiLanguage.T("预填充速度", "Prefill speed"), prefillValue, prefillMeta, prefillLive);
                return;
            }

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

        private void DrawB3Half(Graphics g, float scale, int left, int right,
            string title, string value, string meta, bool isLive)
        {
            int w = Math.Max(1, right - left);
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            Font titleFont = B3Fonts.ScaledTextPx(13f + 0.5f * LayoutInterpolation, FontStyle.Bold, scale);
            Font numFont = B3Fonts.ScaledNumericPx(30f + 3f * LayoutInterpolation, FontStyle.Bold, scale);
            Font unitFont = B3Fonts.ScaledNumericPx(12.5f + 0.5f * LayoutInterpolation, FontStyle.Regular, scale);
            Font metaFont = B3Fonts.ScaledTextPx(11f + 0.5f * LayoutInterpolation, FontStyle.Regular, scale);
            try
            {
                int dotD = (int)Math.Round(7f * scale);
                int titleY = (int)Math.Round(2f * scale);
                int titleH = (int)Math.Round(18f * scale);
                // Stage-aware small status dot: gold while generating, quiet
                // neutral when idle. No permanent blue/teal decoration dots.
                Color dotColor = isLive
                    ? DashboardPalette.SpeedLiveLine
                    : DashboardPalette.Mix(DashboardPalette.Muted, DashboardPalette.CardBack, 0.42f);
                using (var dotBrush = new SolidBrush(dotColor))
                {
                    g.FillEllipse(dotBrush, left, titleY + (titleH - dotD) / 2f, dotD, dotD);
                }
                int titleX = left + dotD + (int)Math.Round(7f * scale);
                TextRenderer.DrawText(g, title, titleFont,
                    new Rectangle(titleX, titleY, Math.Max(1, w - (titleX - left) - (int)Math.Round(56f * scale)), titleH),
                    DashboardPalette.Ink,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | flags);

                if (!string.IsNullOrEmpty(meta))
                {
                    TextRenderer.DrawText(g, meta, metaFont,
                        new Rectangle(left, titleY, w, titleH),
                        DashboardPalette.Muted,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | flags);
                }

                string numberText = string.IsNullOrEmpty(value) ? "—" : value.Trim();
                if (numberText.EndsWith(" tok/s", StringComparison.OrdinalIgnoreCase))
                {
                    numberText = numberText.Substring(0, numberText.Length - 6).Trim();
                }
                else if (numberText.EndsWith("tok/s", StringComparison.OrdinalIgnoreCase))
                {
                    numberText = numberText.Substring(0, numberText.Length - 5).Trim();
                }
                if (string.IsNullOrEmpty(numberText)) numberText = "—";
                bool hasValue = b3Loaded && numberText != "—" && numberText != "–";
                // B3-III: idle valid value is graphite in Light / near-white in
                // Dark; live decode/prefill turns gold; unit and meta stay neutral.
                Color valueInk = hasValue
                    ? (isLive ? DashboardPalette.SpeedLive : DashboardPalette.SpeedIdle)
                    : DashboardPalette.Muted;
                int numTop = (int)Math.Round(24f * scale);
                int numH = Math.Max(20, Height - numTop);
                Size numSize = TextRenderer.MeasureText(g, numberText, numFont, new Size(w, numH), flags);
                TextRenderer.DrawText(g, numberText, numFont,
                    new Rectangle(left, numTop, Math.Min(w, numSize.Width + 2), numH),
                    valueInk,
                    TextFormatFlags.Left | TextFormatFlags.Bottom | flags);
                int unitX = left + numSize.Width + (int)Math.Round(5f * scale);
                if (unitX < right - 16)
                {
                    TextRenderer.DrawText(g, "tok/s", unitFont,
                        new Rectangle(unitX, numTop, Math.Max(1, right - unitX), numH - (int)Math.Round(5f * scale)),
                        DashboardPalette.Muted,
                        TextFormatFlags.Left | TextFormatFlags.Bottom | flags);
                }
            }
            finally
            {
                titleFont.Dispose();
                numFont.Dispose();
                unitFont.Dispose();
                metaFont.Dispose();
            }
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
        private readonly Color activeLine = DashboardPalette.Warning;
        private readonly Color idleLine = Color.FromArgb(196, 205, 216);
        private readonly Font axisFont = new Font("Consolas", 7.2F,
            FontStyle.Regular, GraphicsUnit.Point);
        private long lastSampleTick;
        private bool decodeActive;
        private bool prefillActive;
        private double shownDecode;
        private double shownPrefill;
        internal bool B3Style;
        private bool serviceRunning;
        private int hoverSide = -1;
        private int hoverIndex = -1;
        private Point hoverPoint;

        internal bool ServiceRunning
        {
            get { return serviceRunning; }
            set
            {
                if (serviceRunning == value) return;
                serviceRunning = value;
                if (!value)
                {
                    hoverSide = -1;
                    hoverIndex = -1;
                }
                Invalidate();
            }
        }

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
            hoverSide = -1;
            hoverIndex = -1;
            if (hadHistory)
            {
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (B3Style)
            {
                UpdateHover(e.Location);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (hoverSide != -1 || hoverIndex != -1)
            {
                hoverSide = -1;
                hoverIndex = -1;
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        private void UpdateHover(Point pt)
        {
            if (!serviceRunning)
            {
                if (hoverSide != -1)
                {
                    hoverSide = -1;
                    hoverIndex = -1;
                    Invalidate();
                }
                return;
            }
            float scale = UiScale.For(this);
            int midX = Width / 2;
            int padX = (int)Math.Round(18f * scale);
            int side = pt.X < midX ? 0 : 1;
            List<float> samples = side == 0 ? decodeHistory : prefillHistory;
            if (samples.Count == 0)
            {
                if (hoverSide != -1) { hoverSide = -1; hoverIndex = -1; Invalidate(); }
                return;
            }
            float left = (side == 0 ? padX : midX + padX);
            float right = (side == 0 ? midX - padX : Width - padX);
            float plotW = Math.Max(1f, right - left);
            if (pt.X < left || pt.X > right)
            {
                if (hoverSide != -1) { hoverSide = -1; hoverIndex = -1; Invalidate(); }
                return;
            }
            int offset = Capacity - samples.Count;
            float norm = (pt.X - left) / plotW;
            int slot = (int)Math.Round(norm * (Capacity - 1));
            int idx = slot - offset;
            if (idx < 0 || idx >= samples.Count)
            {
                if (hoverSide != -1) { hoverSide = -1; hoverIndex = -1; Invalidate(); }
                return;
            }
            if (hoverSide != side || hoverIndex != idx || hoverPoint != pt)
            {
                hoverSide = side;
                hoverIndex = idx;
                hoverPoint = pt;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (B3Style)
            {
                float scale = UiScale.For(this);
                int midX = Width / 2;
                int padX = (int)Math.Round(20f * scale);
                int b3ChartTop = (int)Math.Round(2f * scale);
                int b3ChartH = Math.Max(16, Height - (int)Math.Round(4f * scale));
                DrawB3Chart(e.Graphics, scale, 0,
                    new Rectangle(padX, b3ChartTop, Math.Max(30, midX - padX * 2), b3ChartH),
                    decodeHistory, decodeActive);
                DrawB3Chart(e.Graphics, scale, 1,
                    new Rectangle(midX + padX, b3ChartTop, Math.Max(30, Width - midX - padX * 2), b3ChartH),
                    prefillHistory, prefillActive);
                return;
            }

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

        private void DrawB3Chart(Graphics g, float scale, int side, Rectangle bounds,
            List<float> samples, bool live)
        {
            if (bounds.Width < 20 || bounds.Height < 14) return;
            float left = bounds.Left;
            float right = bounds.Right;
            float top = bounds.Top + bounds.Height * 0.05f;
            float mid = bounds.Top + bounds.Height * 0.52f;
            float bottom = bounds.Top + bounds.Height * 0.98f;

            // Quiet dashed grid: never competes with the curve.
            using (var gridPen = new Pen(Color.FromArgb(UiTheme.IsLight ? 105 : 85, DashboardPalette.Stroke), 1f))
            {
                gridPen.DashStyle = DashStyle.Custom;
                gridPen.DashPattern = new[] { 2f, 4f };
                g.DrawLine(gridPen, left, top, right, top);
                g.DrawLine(gridPen, left, mid, right, mid);
                g.DrawLine(gridPen, left, bottom, right, bottom);
            }

            if (!serviceRunning || samples.Count == 0)
            {
                return;
            }
            // B3-III: one palette source for number, curve, end dot, legend dot
            // and the low-alpha fill under the curve; idle keeps the historical
            // curve in graphite/near-white instead of a faded blue-green.
            Color accent = DashboardPalette.SpeedLine(live);

            float max = 40f;
            for (int i = 0; i < samples.Count; i++)
            {
                float v = samples[i];
                if (!float.IsNaN(v) && v > max) max = v;
            }
            max = TightMaximum(max);

            float plotW = Math.Max(1f, right - left);
            float plotH = Math.Max(1f, bottom - top);
            int offset = Capacity - samples.Count;
            var pts = new List<PointF>(samples.Count);
            for (int i = 0; i < samples.Count; i++)
            {
                float v = samples[i];
                if (float.IsNaN(v)) continue;
                float x = left + plotW * (offset + i) / (Capacity - 1f);
                float y = bottom - plotH * Math.Min(v, max) / max;
                pts.Add(new PointF(x, y));
            }
            if (pts.Count == 0) return;

            if (pts.Count >= 2)
            {
                using (var curve = BuildSmoothPath(pts))
                {
                    using (var area = (GraphicsPath)curve.Clone())
                    {
                        area.AddLine(pts[pts.Count - 1].X, bottom, pts[0].X, bottom);
                        area.CloseFigure();
                        using (var fill = new LinearGradientBrush(
                            new RectangleF(left, top, plotW, plotH + 1f),
                            Color.FromArgb(live ? 42 : (UiTheme.IsLight ? 16 : 24), accent),
                            Color.FromArgb(0, accent), 90f))
                        {
                            g.FillPath(fill, area);
                        }
                    }
                    using (var pen = new Pen(accent, Math.Max(1.4f, 1.8f * scale)))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        pen.LineJoin = LineJoin.Round;
                        g.DrawPath(pen, curve);
                    }
                }
            }
            else
            {
                using (var pen = new Pen(accent, Math.Max(1.4f, 1.8f * scale)))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawLine(pen, Math.Max(left, pts[0].X - 2f), pts[0].Y, pts[0].X, pts[0].Y);
                }
            }

            {
                PointF last = pts[pts.Count - 1];
                float haloR = 5.5f * scale;
                float dotR = 3f * scale;
                using (var halo = new SolidBrush(Color.FromArgb(live ? 46 : 28, accent)))
                using (var dot = new SolidBrush(accent))
                {
                    g.FillEllipse(halo, last.X - haloR, last.Y - haloR, haloR * 2f, haloR * 2f);
                    g.FillEllipse(dot, last.X - dotR, last.Y - dotR, dotR * 2f, dotR * 2f);
                }
            }

            if (hoverSide == side && hoverIndex >= 0 && hoverIndex < samples.Count)
            {
                float hv = samples[hoverIndex];
                if (!float.IsNaN(hv))
                {
                    float hx = left + plotW * (offset + hoverIndex) / (Capacity - 1f);
                    float hy = bottom - plotH * Math.Min(hv, max) / max;
                    using (var guide = new Pen(DashboardPalette.Stroke, 1f))
                    {
                        g.DrawLine(guide, hx, top, hx, bottom);
                    }
                    using (var dot = new SolidBrush(accent))
                    using (var ring = new Pen(DashboardPalette.CardBack, Math.Max(1.2f, 1.5f * scale)))
                    {
                        float r = 3.5f * scale;
                        g.FillEllipse(dot, hx - r, hy - r, r * 2f, r * 2f);
                        g.DrawEllipse(ring, hx - r, hy - r, r * 2f, r * 2f);
                    }
                    string tip = hv.ToString("0.#") + " tok/s";
                    Font tf = B3Fonts.ScaledNumericPx(10.5f, FontStyle.Bold, scale);
                    try
                    {
                        Size sz = TextRenderer.MeasureText(g, tip, tf,
                            new Size(200, 24), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                        int tw = sz.Width + (int)Math.Round(10f * scale);
                        int th = (int)Math.Round(18f * scale);
                        float tx = hx + 8f * scale;
                        if (tx + tw > right) tx = hx - tw - 8f * scale;
                        float ty = Math.Max(bounds.Top, Math.Min(bounds.Bottom - th, hy - th / 2f));
                        RectangleF tipRect = new RectangleF(tx, ty, tw, th);
                        using (GraphicsPath tp = CardPanel.RoundRectF(tipRect, 4f * scale))
                        using (var tfb = new SolidBrush(DashboardPalette.CardBack))
                        using (var tpen = new Pen(DashboardPalette.Stroke, 1f))
                        {
                            g.FillPath(tfb, tp);
                            g.DrawPath(tpen, tp);
                        }
                        TextRenderer.DrawText(g, tip, tf, Rectangle.Round(tipRect), DashboardPalette.Ink,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                    }
                    finally
                    {
                        tf.Dispose();
                    }
                }
            }
        }

        private static GraphicsPath BuildSmoothPath(List<PointF> pts)
        {
            var path = new GraphicsPath();
            if (pts.Count == 2)
            {
                path.AddLine(pts[0], pts[1]);
                return path;
            }
            for (int i = 0; i < pts.Count - 1; i++)
            {
                PointF p0 = i > 0 ? pts[i - 1] : pts[i];
                PointF p1 = pts[i];
                PointF p2 = pts[i + 1];
                PointF p3 = i + 2 < pts.Count ? pts[i + 2] : p2;
                float cp1x = p1.X + (p2.X - p0.X) / 6f;
                float cp1y = p1.Y + (p2.Y - p0.Y) / 6f;
                float cp2x = p2.X - (p3.X - p1.X) / 6f;
                float cp2y = p2.Y - (p3.Y - p1.Y) / 6f;
                float minY = Math.Min(p1.Y, p2.Y);
                float maxY = Math.Max(p1.Y, p2.Y);
                cp1y = Math.Max(minY, Math.Min(maxY, cp1y));
                cp2y = Math.Max(minY, Math.Min(maxY, cp2y));
                path.AddBezier(p1, new PointF(cp1x, cp1y), new PointF(cp2x, cp2y), p2);
            }
            return path;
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

            int trackW = S(30);
            int trackH = S(17);
            int gap = S(9);
            float clampedT = UiMotion.Clamp01(toggleT);
            using (var font = UiScale.CreateFont("Microsoft YaHei UI", 7.8F, FontStyle.Regular, UiScale.For(this)))
            {
                int textWidth = TextRenderer.MeasureText(e.Graphics, Text, font,
                    new Size(10000, Height), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                int contentWidth = S(1) + trackW + gap + textWidth;
                int trackLeft = alignContentRight
                    ? Math.Max(S(1), Width - S(1) - contentWidth)
                    : S(1);
                int y = (Height - trackH) / 2;
                RectangleF track = new RectangleF(trackLeft, y, trackW, trackH);
                Color offTrack = Enabled ? DashboardPalette.ToggleOffTrack : DashboardPalette.DisabledTrack;
                Color trackColor = UiMotion.Blend(offTrack, Enabled ? DashboardPalette.PrimaryFill : DashboardPalette.DisabledAccent, clampedT);
                using (GraphicsPath path = CardPanel.RoundRectF(track, trackH / 2f))
                using (var fill = new SolidBrush(trackColor))
                {
                    e.Graphics.FillPath(fill, path);
                }

                float inset = Math.Max(2f, 3f * UiScale.For(this));
                float thumbD = Math.Max(4f, trackH - inset * 2f);
                float thumbLeft = track.Left + inset;
                float thumbRight = track.Right - thumbD - inset;
                float thumbX = thumbLeft + (thumbRight - thumbLeft) * toggleT;
                thumbX = Math.Max(track.Left + inset * 0.6f, Math.Min(track.Right - thumbD - inset * 0.6f, thumbX));
                // Off knob uses the card tone on dark (matches B3ToggleSwitch), white on light.
                Color knobColor = Enabled
                    ? UiMotion.Blend(UiTheme.IsLight ? DashboardPalette.ButtonBack : DashboardPalette.CardBack,
                        DashboardPalette.OnAccent, clampedT)
                    : DashboardPalette.DisabledFore;
                RectangleF knobRect = new RectangleF(thumbX, y + inset, thumbD, thumbD);
                using (var knob = new SolidBrush(knobColor))
                    e.Graphics.FillEllipse(knob, knobRect);

                Color textColor = !Enabled
                    ? DashboardPalette.DisabledFore
                    : UiMotion.Blend(DashboardPalette.Muted, DashboardPalette.Ink, Math.Max(hoverT, clampedT));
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
        /// <summary>True for 0-100 fixed-axis metrics (CPU/GPU utilization); false for nominal-range metrics that expand safely on peaks.</summary>
        public bool SparkFixedScale;
        internal bool B3Style;
        internal float LayoutInterpolation;
        internal B3Icon Icon = B3Icon.None;
        internal bool ServiceRunning;
        private string primaryText;
        private string secondaryText;
        private string unitText;

        internal void SetStructuredValue(string primary, string secondary, string unit)
        {
            string p = primary ?? "—";
            string s = secondary ?? "";
            string u = unit ?? "";
            if (string.Equals(primaryText, p, StringComparison.Ordinal) &&
                string.Equals(secondaryText, s, StringComparison.Ordinal) &&
                string.Equals(unitText, u, StringComparison.Ordinal) &&
                string.Equals(value, p + u + s, StringComparison.Ordinal))
            {
                return;
            }
            primaryText = p;
            secondaryText = s;
            unitText = u;
            value = p + u + s;
            Invalidate();
        }

        internal void ClearStructuredValue()
        {
            primaryText = null;
            secondaryText = null;
            unitText = null;
        }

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

        public void PushGap()
        {
            // Missing reading: record a discontinuity, never a fabricated zero.
            if (history.Count == 0 || double.IsNaN(history[history.Count - 1]))
            {
                return;
            }
            history.Add(double.NaN);
            if (history.Count > MaxHistory)
            {
                history.RemoveAt(0);
            }
            Invalidate();
        }

        internal List<double> HistorySnapshot()
        {
            return new List<double>(history);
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
            if (B3Style)
            {
                PaintB3(e.Graphics);
                return;
            }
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
            Size needed = TextRenderer.MeasureText(e.Graphics, value, face, new Size(10000, Math.Max(1, valueRect.Height)),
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

        private void PaintB3(Graphics g)
        {
            float scale = UiScale.For(this);
            int padX = (int)Math.Round(16f * scale);
            int topY = (int)Math.Round(11f * scale);
            int capH = (int)Math.Round(15f * scale);
            int textX = padX;
            if (Icon != B3Icon.None)
            {
                float iconSize = 13f * scale;
                B3Icons.Draw(g, Icon, new RectangleF(padX, topY + (capH - iconSize) / 2f, iconSize, iconSize), DashboardPalette.Muted);
                textX += (int)Math.Round(iconSize + 5f * scale);
            }
            Font capF = B3Fonts.ScaledTextPx(12f + 1f * LayoutInterpolation, FontStyle.Regular, scale);
            Font numF = B3Fonts.ScaledNumericPx(17f + 2f * LayoutInterpolation, FontStyle.Bold, scale);
            Font secF = B3Fonts.ScaledNumericPx(11.5f + 0.5f * LayoutInterpolation, FontStyle.Regular, scale);
            try
            {
                const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
                TextRenderer.DrawText(g, Text, capF,
                    new Rectangle(textX, topY, Math.Max(1, Width - textX - padX), capH),
                    DashboardPalette.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | flags);

                int valTop = (int)Math.Round(27f * scale);
                int valH = (int)Math.Round(24f * scale);
                int maxValW = Math.Max(10, Width - padX * 2);
                string mainText = primaryText != null ? primaryText : value;
                string subText = primaryText != null ? secondaryText : "";
                string uText = primaryText != null ? unitText : "";
                if (string.IsNullOrEmpty(mainText)) mainText = "—";
                bool hasValue = mainText != "—" && mainText != "–";

                if (primaryText == null)
                {
                    int slash = mainText.IndexOf('/');
                    if (slash > 0)
                    {
                        subText = " " + mainText.Substring(slash).Trim();
                        mainText = mainText.Substring(0, slash).Trim();
                    }
                    else if (mainText.EndsWith("%") && mainText.Length > 1)
                    {
                        uText = "%";
                        mainText = mainText.Substring(0, mainText.Length - 1);
                    }
                    else if (mainText.EndsWith("°C") && mainText.Length > 2)
                    {
                        uText = "°C";
                        mainText = mainText.Substring(0, mainText.Length - 2);
                    }
                    else if (mainText.EndsWith(" W") && mainText.Length > 2)
                    {
                        uText = " W";
                        mainText = mainText.Substring(0, mainText.Length - 2);
                    }
                }

                Size mainSz = TextRenderer.MeasureText(g, mainText, numF, new Size(maxValW, valH), flags);
                Color mainInk = hasValue ? DashboardPalette.Ink : DashboardPalette.Muted;
                TextRenderer.DrawText(g, mainText, numF,
                    new Rectangle(padX, valTop, Math.Min(maxValW, mainSz.Width + 2), valH),
                    mainInk, TextFormatFlags.Left | TextFormatFlags.Bottom | flags);

                int cursorX = padX + mainSz.Width;
                if (!string.IsNullOrEmpty(uText) && cursorX < Width - padX)
                {
                    Size uSz = TextRenderer.MeasureText(g, uText, secF, new Size(maxValW, valH), flags);
                    TextRenderer.DrawText(g, uText, secF,
                        new Rectangle(cursorX + 1, valTop, Math.Max(1, Width - padX - cursorX - 1), valH - (int)Math.Round(3f * scale)),
                        DashboardPalette.Muted, TextFormatFlags.Left | TextFormatFlags.Bottom | flags);
                    cursorX += uSz.Width + 2;
                }
                if (!string.IsNullOrEmpty(subText) && cursorX + 4 < Width - padX)
                {
                    TextRenderer.DrawText(g, subText, secF,
                        new Rectangle(cursorX + 2, valTop, Math.Max(1, Width - padX - cursorX - 2), valH - (int)Math.Round(3f * scale)),
                        DashboardPalette.Muted, TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis | flags);
                }

                int bottomY = Height - (int)Math.Round(10f * scale);
                int barW = Math.Max(10, Width - padX * 2);
                if (ShowSparkline)
                {
                    // B3-III: trend metrics always reserve the chart region and
                    // draw real sampled data only. No capsule-bar fallback.
                    int chartTop = valTop + valH + (int)Math.Round(2f * scale);
                    int available = bottomY - chartTop;
                    int maxH = (int)Math.Round((20f + 2f * LayoutInterpolation) * scale);
                    int chartH = Math.Min(maxH, available);
                    if (chartH >= Math.Max(6, (int)Math.Round(8f * scale)))
                    {
                        double axisMax = B3Trend.ResolveAxisMax(history, SparkMax, SparkFixedScale);
                        B3Trend.Draw(g, history, MaxHistory,
                            new RectangleF(padX, bottomY - chartH, barW, chartH),
                            axisMax, DashboardPalette.ResourceTrend, scale);
                    }
                }
                else
                {
                    float barH = Math.Max(3f, 3f * scale);
                    RectangleF track = new RectangleF(padX, bottomY - barH - (int)Math.Round(2f * scale), barW, barH);
                    using (GraphicsPath tp = CardPanel.RoundRectF(track, barH / 2f))
                    using (var tb = new SolidBrush(DashboardPalette.Track))
                    {
                        g.FillPath(tb, tp);
                    }
                    bool showFill = ShowRatio && shownRatio > 0.004f;
                    if (showFill)
                    {
                        float fw = Math.Max(barH, barW * shownRatio);
                        RectangleF fillRect = new RectangleF(padX, bottomY - barH - (int)Math.Round(2f * scale), Math.Min(barW, fw), barH);
                        using (GraphicsPath fp = CardPanel.RoundRectF(fillRect, barH / 2f))
                        using (var fb = new LinearGradientBrush(
                            new RectangleF(fillRect.X - 0.5f, fillRect.Y, Math.Max(2f, fillRect.Width + 1f), Math.Max(1f, fillRect.Height)),
                            DashboardPalette.ProgressStart, DashboardPalette.ProgressEnd, LinearGradientMode.Horizontal))
                        {
                            g.FillPath(fb, fp);
                        }
                    }
                }
            }
            finally
            {
                capF.Dispose();
                numF.Dispose();
                secF.Dispose();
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
                        Color.FromArgb(33, DashboardPalette.PrimaryFill),
                        Color.FromArgb(2, DashboardPalette.PrimaryFill),
                        90f))
                    {
                        g.FillPath(fill, area);
                    }
                }
                Color sparkPen = Color.FromArgb(228, DashboardPalette.PrimaryFill);
                using (var pen = new Pen(sparkPen,
                           Math.Max(1f, UiScale.For(this) * 0.85f)))
                {
                    g.DrawPath(pen, line);
                }
                float dotRadius = Math.Max(1.5f, UiScale.For(this) * 1.2f);
                using (var dot = new SolidBrush(DashboardPalette.PrimaryFill))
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
        internal bool B3Style;
        private bool expanded;
        private bool pressed;
        private float hoverT;
        private float pressT;
        private readonly Font captionFont;
        private readonly Font valueFont;

        internal bool Expanded
        {
            get { return expanded; }
            set
            {
                if (expanded == value) return;
                expanded = value;
                Invalidate();
            }
        }

        internal int MeasureB3Width(float scale)
        {
            string label = (Yarn ? "YaRN · " : UiLanguage.T("上下文 ", "Context ")) + (Text ?? "");
            Font f = B3Fonts.ScaledNumericPx(11.5f, FontStyle.Regular, scale);
            try
            {
                Size sz = UiText.Measure(label, f, new Size(500, 24),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                return sz.Width + (int)Math.Round(24f * scale);
            }
            finally
            {
                f.Dispose();
            }
        }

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
            if (B3Style)
            {
                float b3Scale = UiScale.For(this);
                RectangleF br = new RectangleF(0f, 0f, Math.Max(1f, Width - 0.5f), Math.Max(1f, Height - 0.5f));
                float hoverLook = expanded ? 1f : hoverT;
                if (Enabled && (hoverLook > 0.01f || pressT > 0.01f))
                {
                    Color hbg = UiMotion.Blend(DashboardPalette.WorkspaceBack, DashboardPalette.GhostHoverBack, hoverLook);
                    if (pressT > 0.01f) hbg = UiMotion.Blend(hbg, DashboardPalette.GhostPressedBack, pressT);
                    using (GraphicsPath hp = CardPanel.RoundRectF(br, 4f * b3Scale))
                    using (var hb = new SolidBrush(hbg))
                    {
                        e.Graphics.FillPath(hb, hp);
                    }
                }

                string label = (Yarn ? "YaRN · " : UiLanguage.T("上下文 ", "Context ")) + (Text ?? "");
                Color fg = !Enabled
                    ? DashboardPalette.DisabledFore
                    : (Yarn ? DashboardPalette.Accent
                        : UiMotion.Blend(DashboardPalette.Muted, DashboardPalette.Ink, hoverLook * 0.7f));
                Font bf = B3Fonts.ScaledNumericPx(11.5f, FontStyle.Regular, b3Scale);
                try
                {
                    int iconS = (int)Math.Round(12f * b3Scale);
                    int textPad = (int)Math.Round(4f * b3Scale);
                    int maxTW = Math.Max(1, Width - iconS - textPad * 2 - 2);
                    Size tsz = TextRenderer.MeasureText(e.Graphics, label, bf, new Size(maxTW, Height),
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    int tw = Math.Min(maxTW, tsz.Width + 2);
                    TextRenderer.DrawText(e.Graphics, label, bf,
                        new Rectangle(textPad, 0, tw, Height), fg,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    float ix = textPad + tw + (int)Math.Round(3f * b3Scale);
                    B3Icons.Draw(e.Graphics, expanded ? B3Icon.Up : B3Icon.Down,
                        new RectangleF(ix, (Height - iconS) / 2f + 0.5f, iconS, iconS), fg);
                }
                finally
                {
                    bf.Dispose();
                }
                return;
            }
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
        internal static Func<CancellationToken, BasaltReleaseInfo>
            LatestReleaseFetcherOverrideForTests { get; set; }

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
            if (LatestReleaseFetcherOverrideForTests != null)
            {
                return LatestReleaseFetcherOverrideForTests(cancel);
            }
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
            if (WindowsArchitecture.CurrentOs != WindowsArchitectureKind.X64)
                throw new EngineChannelRejectedException("社区引擎在线更新仅支持 Windows x64。");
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
            Color idleFill = DashboardPalette.CardBack;
            Color selectedFill = DashboardPalette.SelectionBack;
            Color rowFill = UiMotion.Blend(idleFill, selectedFill, selectT);
            Color idleBorder = DashboardPalette.Line;
            Color selectedBorder = DashboardPalette.SelectionEdge;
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
                using (var accent = new SolidBrush(Color.FromArgb((int)Math.Round(255 * selectT), DashboardPalette.PrimaryFill)))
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
                DashboardPalette.Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, SizeText + "   ·   " + FormatText, UiScale.FontFor(this, detailFont),
                new Rectangle(pad, (int)Math.Round(27 * scale), Width - pad * 2 - (int)Math.Round(52 * scale), (int)Math.Round(15 * scale)),
                DashboardPalette.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            int cx = Width - (int)Math.Round(28 * scale);
            int cy = Height / 2;
            int radius = (int)Math.Round(9 * scale);
            Color circleColor = UiMotion.Blend(DashboardPalette.Track, DashboardPalette.PrimaryFill, selectT);
            Color ringColor = UiMotion.Blend(DashboardPalette.Stroke, DashboardPalette.Accent, selectT);
            using (var circle = new SolidBrush(circleColor))
            using (var ring = new Pen(ringColor, Math.Max(1f, scale * 0.9f)))
            {
                e.Graphics.FillEllipse(circle, cx - radius, cy - radius, radius * 2, radius * 2);
                e.Graphics.DrawEllipse(ring, cx - radius, cy - radius, radius * 2, radius * 2);
            }
            if (selectT > 0.02f)
            {
                using (var check = new Pen(Color.FromArgb((int)Math.Round(255 * selectT), DashboardPalette.OnAccent), Math.Max(1.5f, scale * 1.35f)))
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

    internal sealed class ModelPickerForm : B3PageControl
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
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            var listCard = new CardPanel();
            listCard.Location = new Point(20, 16);
            listCard.Size = new Size(480, 292);
            listCard.BackColor = DashboardPalette.CardBack;
            listCard.B3Style = true;
            listCard.Radius = 9;
            Controls.Add(listCard);

            var listCaption = new Label();
            listCaption.AutoSize = false;
            listCaption.Location = new Point(14, 8);
            listCaption.Size = new Size(120, 15);
            listCaption.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Bold, GraphicsUnit.Point);
            listCaption.ForeColor = Color.FromArgb(126, 139, 153);
            listCaption.BackColor = Color.Transparent;
            listCaption.Text = UiLanguage.T("通过文件校验", "Valid headers");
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
            changeFolderLink.ForeColor = DashboardPalette.Accent;
            changeFolderLink.BackColor = Color.Transparent;
            changeFolderLink.TextAlign = ContentAlignment.MiddleRight;
            changeFolderLink.Cursor = Cursors.Hand;
            changeFolderLink.Text = UiLanguage.T("更换目录", "Change folder");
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
            listPanel.Size = new Size(446, 236);
            listPanel.AutoScroll = false;
            listPanel.BackColor = DashboardPalette.CardBack;
            listPanel.Padding = new Padding(0);
            listPanel.Margin = new Padding(0);
            listPanel.MouseWheel += ListMouseWheel;
            listCard.Controls.Add(listPanel);

            // The native AutoScroll bar is painted light grey by Windows and
            // broke the dark theme, so the list scrolls through the same slim
            // thumb the model library and the run log use.
            listScroll = new DarkScrollBar();
            listScroll.Location = new Point(460, 46);
            listScroll.Size = new Size(10, 236);
            listScroll.ValueChanged += delegate { ApplyListScroll(listScroll.Value); };
            listCard.Controls.Add(listScroll);

            emptyLabel = new Label();
            emptyLabel.AutoSize = false;
            emptyLabel.Location = new Point(20, 62);
            emptyLabel.Size = new Size(440, 218);
            emptyLabel.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Regular, GraphicsUnit.Point);
            emptyLabel.ForeColor = Color.FromArgb(100, 114, 129);
            emptyLabel.BackColor = Color.Transparent;
            emptyLabel.TextAlign = ContentAlignment.MiddleCenter;
            emptyLabel.Text = UiLanguage.T("没有找到可用的 .basalt 模型\n请把模型放到 models 文件夹", "No usable .basalt models found. Add models to the models folder.");
            emptyLabel.Visible = false;
            listCard.Controls.Add(emptyLabel);
            emptyLabel.BringToFront();

            var cancel = new FlatButton();
            cancel.Text = UiLanguage.T("取消", "Cancel");
            cancel.Location = new Point(324, 322);
            cancel.Size = new Size(76, 30);
            cancel.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Regular, GraphicsUnit.Point);
            cancel.B3Variant = B3ButtonVariant.Secondary;
            cancel.BackColor = Color.Transparent;
            cancel.Cursor = Cursors.Hand;
            cancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(cancel);

            loadButton = new FlatButton();
            loadButton.Text = UiLanguage.T("加载模型", "Load model");
            loadButton.Location = new Point(408, 322);
            loadButton.Size = new Size(92, 30);
            loadButton.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Bold, GraphicsUnit.Point);
            loadButton.B3Variant = B3ButtonVariant.Primary;
            loadButton.BackColor = Color.Transparent;
            loadButton.Cursor = Cursors.Hand;
            loadButton.Enabled = false;
            loadButton.Icon = FlatIcon.Play;
            loadButton.Click += delegate { AcceptSelection(); };
            Controls.Add(loadButton);
            AcceptButton = loadButton;
            CancelButton = cancel;
            WorkspaceLayout = delegate(int width, int height)
            {
                int w = width - 2, h = Math.Max(200, height - 76);
                PlaceInPage(listCard, 1, 16, w, h);
                PlaceInPage(folderLabel, 16, 28, w - 154, 20);
                PlaceInPage(changeFolderLink, w - 122, 28, 106, 20);
                PlaceInPage(statusLabel, w - 248, 8, 232, 18);
                PlaceInPage(listPanel, 12, 46, w - 38, h - 56);
                PlaceInPage(listScroll, w - 20, 46, 8, h - 56);
                PlaceInPage(emptyLabel, 20, 54, w - 40, h - 64);
                PlaceInPage(cancel, width - 199, height - 46, 76, 30);
                PlaceInPage(loadButton, width - 115, height - 46, 92, 30);
                var visibleRows = new List<ModelRow>();
                foreach (Control child in listPanel.Controls)
                    if (child is ModelRow) visibleRows.Add((ModelRow)child);
                FitModelRows(visibleRows);
            };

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
            loadButton.Text = UiLanguage.T("加载模型", "Load model");
            statusLabel.Text = "";

            while (listPanel.Controls.Count > 0)
            {
                Control child = listPanel.Controls[0];
                listPanel.Controls.RemoveAt(0);
                child.Dispose();
            }

            emptyLabel.Visible = false;
            listPanel.Visible = false;
            listScroll.Configure(0, listPanel.ClientSize.Height, 0);
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                emptyLabel.Text = UiLanguage.T("模型目录不存在，请先创建目录并放入 .basalt 模型。",
                    "Create the missing folder and add .basalt models.");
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

            listPanel.Visible = rows.Count > 0;
            statusLabel.Text = UiLanguage.T(rows.Count + " 个通过", rows.Count + " valid");
            if (rows.Count == 0)
            {
                emptyLabel.Text = hadBasaltFile
                    ? UiLanguage.T("没有通过校验的模型\n请检查 BASALTMF v2/v3 格式和分片完整性。",
                        "No valid models. Check BASALTMF v2/v3 format and include all parts.")
                    : UiLanguage.T("还没有可用的模型\n在当前目录放入 .basalt 文件，或切换模型目录。",
                        "Add .basalt files here or choose another model folder.");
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

        protected override void OnUiScaleApplied()
        {
            base.OnUiScaleApplied();
            if (listPanel == null) return;
            var visibleRows = new List<ModelRow>();
            foreach (Control child in listPanel.Controls)
                if (child is ModelRow) visibleRows.Add((ModelRow)child);
            if (visibleRows.Count > 0) FitModelRows(visibleRows);
        }

        private void FitModelRows(List<ModelRow> rows)
        {
            if (rows == null || rows.Count == 0)
            {
                listScrollOffset = 0;
                listScroll.Configure(0, listPanel.ClientSize.Height, 0);
                return;
            }

            float scale = UiScale.For(this);
            if (scale <= 0.05f) scale = 1f;
            int rowHeight = Math.Max(1, (int)Math.Round(52 * scale));
            int marginBottom = Math.Max(0, (int)Math.Round(6 * scale));
            int pitch = rowHeight + marginBottom;
            int content = rows.Count * pitch;
            int viewport = Math.Max(1, listPanel.ClientSize.Height);

            int width = Math.Max(100, listPanel.ClientSize.Width);
            foreach (ModelRow row in rows)
            {
                row.Height = rowHeight;
                row.Margin = new Padding(0, 0, 0, marginBottom);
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
                loadButton.Text = isCurrent ? "当前模型" : UiLanguage.T("加载模型", "Load model");
            }
            else
            {
                loadButton.Enabled = false;
                loadButton.Text = UiLanguage.T("加载模型", "Load model");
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
        internal bool B3Style = true;
        internal readonly CardEdgeLight Edge = new CardEdgeLight();
        CardEdgeLight ICardLightTarget.Edge { get { return Edge; } }
        private int radius = 9;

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
            return (B3Style && FillColor.IsEmpty) ? DashboardPalette.CardBack : UiTheme.Surface(FillColor);
        }

        protected virtual Color ResolveBorderColor()
        {
            return (B3Style && (BorderColor.IsEmpty || BorderColor == Color.FromArgb(42, 52, 64) || BorderColor == Color.FromArgb(40, 51, 63)))
                ? DashboardPalette.Line
                : UiTheme.Border(BorderColor);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            // Scale the corner radius and border stroke with the effective DPI
            // (and UI zoom) so cards stay smoothly rounded and crisp on high-DPI
            // displays instead of keeping pixel-sized hairlines and tight corners.
            float scale = UiScale.For(this);
            if (scale <= 0.01f) scale = 1f;
            float stroke = Math.Max(1f, scale);
            float radius = Math.Max(4f, Radius * scale);
            float inset = stroke * 0.5f;
            RectangleF rect = new RectangleF(inset, inset,
                Math.Max(1f, Width - stroke), Math.Max(1f, Height - stroke));
            Rectangle legacyRect = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            bool tinted = !FillColor.IsEmpty || B3Style;
            Color fillColor = ResolveFillColor();
            Color borderColor = ResolveBorderColor();
            using (GraphicsPath path = RoundRectF(rect, radius))
            using (Brush brush = tinted
                       ? (Brush)new SolidBrush(fillColor)
                       : UiTheme.CardBrush(this, legacyRect))
            using (var pen = new Pen(borderColor, stroke))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
                Edge.Paint(g, path, e.ClipRectangle);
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
        internal B3ButtonVariant B3Variant = B3ButtonVariant.None;
        internal B3Icon B3VectorIcon = B3Icon.None;
        private bool pressed;
        private bool pointerDown;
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
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false);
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
                pointerDown = true;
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
            bool trigger = mevent.Button == MouseButtons.Left && Enabled && pointerDown &&
                ClientRectangle.Contains(mevent.Location);
            pointerDown = false;
            if (mevent.Button == MouseButtons.Left)
            {
                SetPressed(false);
            }
            Capture = false;
            if (trigger) OnClick(EventArgs.Empty);
            base.OnMouseUp(mevent);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture)
            {
                pointerDown = false;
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
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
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
                pointerDown = false;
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
            if (B3Variant != B3ButtonVariant.None)
            {
                PaintB3(g, scale);
                return;
            }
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
                back = UiMotion.Blend(baseBack, effHover, hoverT * (1f - selectT));
                if (pressT > 0f)
                {
                    back = UiMotion.Blend(back, effPressed, pressT);
                }
                fore = baseFore;
            }
            else
            {
                back = DashboardPalette.DisabledBack;
                fore = DashboardPalette.DisabledFore;
            }
            float inset = Enabled ? 0.5f * scale * pressT : 0f;
            RectangleF rect = new RectangleF(inset, inset,
                Math.Max(1f, (Width - 1f) - inset * 2f),
                Math.Max(1f, (Height - 1f) - inset * 2f));

            float radius = Math.Min(S(5), Math.Max(S(3), Height / 4));
            using (GraphicsPath path = CardPanel.RoundRectF(rect, radius))
            using (Brush brush = new SolidBrush(back))
            {
                g.FillPath(brush, path);
                if (baseBorder.A > 0 || !Enabled)
                {
                    Color effectiveBorder = Enabled
                        ? baseBorder
                        : DashboardPalette.DisabledBorder;
                    using (var pen = new Pen(effectiveBorder, Math.Max(1f, scale * 0.8f)))
                    {
                        g.DrawPath(pen, path);
                    }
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
            Size textSize = TextRenderer.MeasureText(g, Text, Font,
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

        private void PaintB3(Graphics g, float scale)
        {
            Color bg, hv, pr, fg, bd;
            switch (B3Variant)
            {
                case B3ButtonVariant.Primary:
                    bg = DashboardPalette.PrimaryFill;
                    hv = DashboardPalette.PrimaryHoverBack;
                    pr = DashboardPalette.PrimaryPressedBack;
                    fg = DashboardPalette.OnPrimary;
                    bd = Color.Transparent;
                    break;
                case B3ButtonVariant.Tonal:
                    bg = DashboardPalette.ActionTint;
                    hv = DashboardPalette.SelectionBack;
                    pr = DashboardPalette.SelectionEdge;
                    fg = DashboardPalette.Accent;
                    bd = DashboardPalette.SelectionEdge;
                    break;
                case B3ButtonVariant.Stop:
                    bg = DashboardPalette.StopBack;
                    hv = DashboardPalette.StopHoverBack;
                    pr = DashboardPalette.StopPressedBack;
                    fg = DashboardPalette.Red;
                    bd = DashboardPalette.StopBorder;
                    break;
                case B3ButtonVariant.Danger:
                    bg = DashboardPalette.ButtonBack;
                    hv = DashboardPalette.DangerTint;
                    pr = DashboardPalette.StopPressedBack;
                    fg = DashboardPalette.Red;
                    bd = DashboardPalette.FieldEdge;
                    break;
                case B3ButtonVariant.Link:
                    bg = Color.Transparent;
                    hv = Color.Transparent;
                    pr = Color.Transparent;
                    fg = DashboardPalette.Accent;
                    bd = Color.Transparent;
                    break;
                case B3ButtonVariant.SubtleCard:
                    bg = DashboardPalette.Mix(DashboardPalette.ButtonBack, DashboardPalette.CardBack, 0.52f);
                    hv = DashboardPalette.ButtonHoverBack;
                    pr = DashboardPalette.ButtonPressedBack;
                    fg = DashboardPalette.Text;
                    bd = DashboardPalette.Mix(DashboardPalette.Stroke, DashboardPalette.CardBack, 0.45f);
                    break;
                case B3ButtonVariant.Ghost:
                    bg = Color.Transparent;
                    hv = DashboardPalette.GhostHoverBack;
                    pr = DashboardPalette.GhostPressedBack;
                    fg = DashboardPalette.Text;
                    bd = Color.Transparent;
                    break;
                default:
                    bg = DashboardPalette.ButtonBack;
                    hv = DashboardPalette.SelectionBack;
                    pr = DashboardPalette.ButtonPressedBack;
                    fg = DashboardPalette.Ink;
                    bd = DashboardPalette.FieldEdge;
                    break;
            }

            if (!Enabled)
            {
                if (B3Variant == B3ButtonVariant.Primary)
                {
                    bg = DashboardPalette.DisabledPrimaryBack;
                    fg = DashboardPalette.DisabledPrimaryFore;
                    bd = DashboardPalette.DisabledBorder;
                }
                else if (B3Variant == B3ButtonVariant.Link || B3Variant == B3ButtonVariant.Ghost)
                {
                    bg = Color.Transparent;
                    fg = DashboardPalette.DisabledFore;
                    bd = Color.Transparent;
                }
                else
                {
                    bg = DashboardPalette.DisabledBack;
                    fg = DashboardPalette.DisabledFore;
                    bd = DashboardPalette.DisabledBorder;
                }
            }
            else
            {
                if (hoverT > 0.01f)
                {
                    bg = UiMotion.Blend(bg, hv, hoverT);
                }
                if (pressT > 0.01f) bg = UiMotion.Blend(bg, pr, pressT);
            }

            float stroke = Math.Max(1f, scale * 0.95f);
            float press = (Enabled && B3Variant != B3ButtonVariant.Link) ? 0.35f * scale * pressT : 0f;
            float margin = stroke * 0.5f + press;
            RectangleF rect = new RectangleF(margin, margin,
                Math.Max(1f, Width - margin * 2f),
                Math.Max(1f, Height - margin * 2f));
            float radius = (Height >= (int)Math.Round(35f * scale) ? 7f : 6f) * scale;

            using (GraphicsPath path = CardPanel.RoundRectF(rect, radius))
            {
                // The amber action has a broad, directional reflection. Keep
                // secondary surfaces uniform, including along the top edge.
                if (Enabled && !SystemInformation.HighContrast && B3Variant == B3ButtonVariant.Primary)
                {
                    float intensity = (1f - pressT) * (0.14f + 0.09f * hoverT);
                    Color sun = UiMotion.Blend(bg, Color.FromArgb(255, 206, 118), intensity);
                    Color honey = UiMotion.Blend(bg, Color.FromArgb(196, 102, 14), intensity);
                    using (var fill = new LinearGradientBrush(
                        new PointF(rect.Left - 1f, rect.Top), new PointF(rect.Right + 1f, rect.Bottom), sun, honey))
                        g.FillPath(fill, path);
                    int rimAlpha = (int)Math.Round((UiTheme.IsLight ? 44f : 56f) * (1f - pressT * 0.65f));
                    if (rimAlpha > 0)
                    {
                        using (var rim = new Pen(Color.FromArgb(rimAlpha, 255, 222, 158), stroke))
                            g.DrawPath(rim, path);
                    }
                }
                else if (bg.A > 0)
                {
                    using (var fill = new SolidBrush(bg)) g.FillPath(fill, path);
                }
                if (bd.A > 0)
                {
                    using (var pen = new Pen(bd, stroke))
                    {
                        g.DrawPath(pen, path);
                    }
                }
            }



            B3Icon vec = B3VectorIcon;
            if (vec == B3Icon.None)
            {
                if (Icon == FlatIcon.Play) vec = B3Icon.Play;
                else if (Icon == FlatIcon.Stop) vec = B3Icon.Stop;
                else if (Icon == FlatIcon.Globe) vec = B3Icon.Globe;
            }

            float fontPx = Height >= (int)Math.Round(35f * scale) ? 13.5f : 12.5f;
            FontStyle fs = (B3Variant == B3ButtonVariant.Primary || B3Variant == B3ButtonVariant.Stop) ? FontStyle.Bold : FontStyle.Regular;
            if (B3Variant == B3ButtonVariant.Link && Enabled && hoverT > 0.25f) fs |= FontStyle.Underline;
            Font font = B3Fonts.ScaledTextPx(fontPx, fs, scale);
            try
            {
                const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
                Size textSize = TextRenderer.MeasureText(g, Text, font, new Size(Math.Max(10, Width - 12), Height), flags);
                if (vec == B3Icon.None)
                {
                    TextRenderer.DrawText(g, Text, font, new Rectangle(S(4), 0, Math.Max(1, Width - S(8)), Height), fg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | flags);
                    return;
                }
                float iconSize = (vec == B3Icon.Play || vec == B3Icon.Stop ? 13f : 15f) * scale;
                if (string.IsNullOrEmpty(Text))
                {
                    iconSize = 19f * scale;
                    B3Icons.Draw(g, vec, new RectangleF((Width - iconSize) / 2f,
                        (Height - iconSize) / 2f, iconSize, iconSize), fg);
                    return;
                }
                int gap = (int)Math.Round(7f * scale);
                int total = (int)Math.Round(iconSize) + gap + textSize.Width;
                int startX = Math.Max((int)Math.Round(8f * scale), (Width - total) / 2);
                B3Icons.Draw(g, vec, new RectangleF(startX, (Height - iconSize) / 2f, iconSize, iconSize), fg);
                int tx = startX + (int)Math.Round(iconSize) + gap;
                TextRenderer.DrawText(g, Text, font, new Rectangle(tx, 0, Math.Max(1, Width - tx - S(6)), Height), fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | flags);
            }
            finally
            {
                font.Dispose();
            }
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













