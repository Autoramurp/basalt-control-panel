using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Cache;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BasaltLauncher
{
    internal enum CloudflareTunnelState
    {
        Disconnected = 0,
        Preparing = 1,
        Connecting = 2,
        Verifying = 3,
        Connected = 4,
        Reconnecting = 5,
        Disconnecting = 6,
        Failed = 7
    }

    internal sealed class CloudflareTunnelStatusSnapshot
    {
        internal CloudflareTunnelState State = CloudflareTunnelState.Disconnected;
        internal PublicTunnelMode ActiveMode = PublicTunnelMode.Quick;
        internal string PublicHost = "";
        internal string PublicApiUrl = "";
        internal int ProxyPort;
        internal bool Registered;
        internal bool BackgroundChecking;
        internal bool Verified;
        internal bool ModelStandby;
        internal bool PausedForRestart;
        internal string StageDetail = "";
        internal string LastError = "";
        internal bool UrlRebuiltNotice;
    }

    internal sealed class CloudflareConnectRequest
    {
        internal PublicTunnelMode Mode = PublicTunnelMode.Quick;
        internal string CustomDomain = "";
        internal int CustomOriginPort = PublicShareCredentials.DefaultOriginPort;
        internal string TunnelToken = "";
        internal bool RememberToken;
    }

    internal interface ICloudflareConnectorProcess : IDisposable
    {
        int Id { get; }
        bool HasExited { get; }
        int ExitCode { get; }
        event Action<string> OutputLine;
        event Action<int> Exited;
        void KillTree();
    }

    internal sealed class CloudflareVerifyResult
    {
        internal bool Ok;
        internal int StatusCode;
        internal string Detail = "";
    }

    /// <summary>
    /// Serialized owner of Cloudflare Tunnel and Tailscale Funnel sessions:
    /// - Holds the dedicated PublicApiProxy and managed cloudflared child process
    ///   attached to an isolated Windows Job Object (never kills unrelated tunnels).
    /// - Assigns a monotonic session ID & CancellationTokenSource per connect attempt
    ///   so late stdout/stderr/exit events from older sessions are completely ignored.
    /// - Performs real end-to-end HTTPS verification via a short-lived one-time probe
    ///   header without ever sending the real Public API Key or waking a sleeping model.
    /// - Handles built-in cloudflared reconnects without spawning duplicate processes
    ///   and bounded backoff retries on unexpected exits (stopped immediately on user cancel).
    /// </summary>
    internal sealed class CloudflareTunnelManager : IDisposable
    {
        private static readonly Regex QuickUrlRegex = new Regex(
            @"https://[a-zA-Z0-9](?:[a-zA-Z0-9\-]{0,61}[a-zA-Z0-9])?\.trycloudflare\.com\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly string[] ConflictingEnvVars =
        {
            "TUNNEL_TOKEN",
            "TUNNEL_TOKEN_FILE",
            "TUNNEL_ORIGIN_CERT",
            "TUNNEL_CRED_FILE",
            "TUNNEL_METRICS",
            "TUNNEL_URL",
            "CLOUDFLARE_TUNNEL_TOKEN"
        };

        private const int MaxLogLines = 200;
        private const int MaxUnexpectedRetries = 2;

        private readonly object sync = new object();
        private readonly Func<PublicProxyUpstreamTarget> upstreamProvider;
        private readonly Func<string> prefsReadPathProvider;
        private readonly Func<string> prefsWritePathProvider;
        private readonly Queue<string> recentLogs = new Queue<string>();

        private PublicShareSettingsSnapshot settings;
        private CloudflareTunnelState state = CloudflareTunnelState.Disconnected;
        private PublicTunnelMode activeMode = PublicTunnelMode.Quick;
        private string activePublicHost = "";
        private int activeProxyPort;
        private bool registered;
        private bool verified;
        private bool modelStandby;
        private bool pausedForRestart;
        private string stageDetail = "";
        private string lastError = "";
        private bool urlRebuiltNotice;

        private long activeSessionId;
        private long activeAttemptSeq;
        private bool backgroundChecking;
        private bool userCancelled;
        private CancellationTokenSource sessionCts;
        private PublicApiProxy activeProxy;
        private ICloudflareConnectorProcess activeProcess;
        private EngineProcessJob activeJob;
        private string activeSessionToken = "";
        private int activeRetryCount;
        private CloudflareConnectRequest activeRequest;
        private bool disposed;

        internal static readonly string FunnelPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");
        private static readonly Regex FunnelUrl = new Regex(
            @"^https://([a-z0-9][a-z0-9-]{0,62}\.[a-z0-9][a-z0-9-]{0,62}\.ts\.net)/?$", RegexOptions.CultureInvariant);
        private static readonly Regex FunnelApproval = new Regex(
            @"https://(?:login|controlplane)\.tailscale\.com/[^\s]+", RegexOptions.CultureInvariant);
        private string funnelApprovalUrl = "";
        internal string FunnelApprovalUrl
        {
            get { lock (sync) return activeMode == PublicTunnelMode.Funnel &&
                (state == CloudflareTunnelState.Connecting || state == CloudflareTunnelState.Reconnecting) ? funnelApprovalUrl : ""; }
        }
        private static string FunnelHelp
        {
            get { return UiLanguage.T("请确认 Tailscale 已登录，已允许 Funnel，且 443 端口未用于其他 Serve 或 Funnel 服务。",
                "Check Tailscale sign-in, Funnel permission and existing Serve or Funnel services on port 443."); }
        }

        // Test seams (always null in production)
        internal Func<string, string, IDictionary<string, string>, EngineProcessJob, ICloudflareConnectorProcess> ProcessStarterOverrideForTests;
        internal Func<string, string, string, CancellationToken, Task<CloudflareVerifyResult>> HttpVerifierOverrideForTests;
        internal int RegistrationTimeoutMs = 35000;
        internal Func<string, CancellationToken, Task<bool>> DnsMissingOverrideForTests;
        internal int QuickForegroundMs = 30000;
        internal int QuickBackgroundDelayMs = 30000;
        internal int VerificationAttempts = 16;
        internal int VerificationBudgetMs = 60000;
        internal int VerificationRequestMs = 10000;
        internal int VerificationRetryDelayMs = 750;
        internal int UnexpectedRetryBaseDelayMs = 2000;

        internal readonly KaeloTunnelDevices Kaelo = new KaeloTunnelDevices();

        internal bool CanPairKaelo()
        {
            lock (sync) return !disposed && activeProxy != null && state == CloudflareTunnelState.Connected &&
                verified && !pausedForRestart && !string.IsNullOrEmpty(activePublicHost);
        }

        internal string KaeloRoute(string id, string nonce)
        {
            lock (sync) return CanPairKaelo() ? Kaelo.Route(id, nonce, activePublicHost.ToLowerInvariant(),
                activeMode != PublicTunnelMode.Quick) : null;
        }

        internal string InviteKaelo()
        {
            lock (sync) return CanPairKaelo() ? Kaelo.Invite(activePublicHost.ToLowerInvariant(),
                activeMode != PublicTunnelMode.Quick) : null;
        }

        internal event Action<CloudflareTunnelStatusSnapshot> StateChanged;

        internal CloudflareTunnelManager(
            Func<PublicProxyUpstreamTarget> upstreamProvider,
            Func<string> prefsReadPathProvider = null,
            Func<string> prefsWritePathProvider = null)
        {
            if (upstreamProvider == null) throw new ArgumentNullException("upstreamProvider");
            this.upstreamProvider = upstreamProvider;
            this.prefsReadPathProvider = prefsReadPathProvider ?? (() => LauncherStorage.PrefsReadPath);
            this.prefsWritePathProvider = prefsWritePathProvider ?? (() => LauncherStorage.PrefsWritePath);
            settings = PublicShareCredentials.Load(
                this.prefsReadPathProvider(), this.prefsWritePathProvider());
            Kaelo.Load(this.prefsWritePathProvider(), GetActivePublicApiKey());
            OfflineMode.ModeChanged += OnOfflineModeChanged;
        }

        internal PublicShareSettingsSnapshot SettingsSnapshot()
        {
            lock (sync)
            {
                return new PublicShareSettingsSnapshot
                {
                    Mode = settings.Mode,
                    CustomDomain = settings.CustomDomain,
                    CustomOriginPort = settings.CustomOriginPort,
                    PublicApiKey = settings.PublicApiKey,
                    ApiKeyDecryptFailed = settings.ApiKeyDecryptFailed,
                    ApiKeyWarning = settings.ApiKeyWarning,
                    RememberTunnelToken = settings.RememberTunnelToken,
                    SavedTunnelToken = settings.SavedTunnelToken,
                    HasSavedTunnelToken = settings.HasSavedTunnelToken,
                    TokenDecryptFailed = settings.TokenDecryptFailed,
                    TokenWarning = settings.TokenWarning,
                    ConsentAcknowledged = settings.ConsentAcknowledged
                };
            }
        }

        internal CloudflareTunnelStatusSnapshot StatusSnapshot()
        {
            lock (sync)
            {
                return BuildStatusSnapshotLocked();
            }
        }

        internal bool IsBusyOrActive
        {
            get
            {
                lock (sync)
                {
                    return state == CloudflareTunnelState.Preparing ||
                        state == CloudflareTunnelState.Connecting ||
                        state == CloudflareTunnelState.Verifying ||
                        state == CloudflareTunnelState.Connected ||
                        state == CloudflareTunnelState.Reconnecting ||
                        state == CloudflareTunnelState.Disconnecting;
                }
            }
        }

        internal bool IsConnected
        {
            get
            {
                lock (sync)
                {
                    return state == CloudflareTunnelState.Connected;
                }
            }
        }

        internal bool IsTransitioning
        {
            get
            {
                lock (sync)
                {
                    return state == CloudflareTunnelState.Preparing ||
                        state == CloudflareTunnelState.Connecting ||
                        state == CloudflareTunnelState.Verifying ||
                        state == CloudflareTunnelState.Reconnecting ||
                        state == CloudflareTunnelState.Disconnecting;
                }
            }
        }

        internal void ReloadSettings()
        {
            PublicShareSettingsSnapshot loaded = PublicShareCredentials.Load(
                prefsReadPathProvider(), prefsWritePathProvider());
            lock (sync)
            {
                if (settings.PublicApiKey != loaded.PublicApiKey)
                    Kaelo.Load(prefsWritePathProvider(), loaded.PublicApiKey);
                settings = loaded;
            }
            EmitStateChanged();
        }

        internal void SaveModeAndDomain(PublicTunnelMode mode, string customDomain)
        {
            string trimmed = (customDomain ?? "").Trim();
            int originPort;
            if (mode == PublicTunnelMode.CustomDomain)
            {
                originPort = PublicShareCredentials.LoadOrInitializeOriginPort(
                    prefsReadPathProvider(), prefsWritePathProvider());
            }
            else
            {
                lock (sync) { originPort = settings.CustomOriginPort; }
            }
            lock (sync)
            {
                settings.Mode = mode;
                settings.CustomDomain = trimmed;
                settings.CustomOriginPort = originPort;
            }
            PublicShareCredentials.SaveModeAndDomain(prefsWritePathProvider(), mode, trimmed, originPort);
            EmitStateChanged();
        }

        internal void MarkConsentAcknowledged()
        {
            lock (sync)
            {
                settings.ConsentAcknowledged = true;
            }
            PublicShareCredentials.SaveConsentAcknowledged(prefsWritePathProvider(), true);
        }

        internal bool EnsurePublicApiKey(out string key, out string error)
        {
            key = "";
            error = "";
            lock (sync)
            {
                if (settings.ApiKeyDecryptFailed)
                {
                    error = string.IsNullOrWhiteSpace(settings.ApiKeyWarning)
                        ? UiLanguage.T("公网 API Key 解密失败，请先点击“重置”生成新密钥。",
                            "Public API key could not be decrypted. Click Reset to generate a new key.")
                        : settings.ApiKeyWarning;
                    return false;
                }
                if (!string.IsNullOrWhiteSpace(settings.PublicApiKey))
                {
                    key = settings.PublicApiKey;
                    return true;
                }
            }

            string generated = PublicShareCredentials.NewPublicApiKey();
            if (!PublicShareCredentials.SavePublicApiKey(prefsWritePathProvider(), generated, out error))
            {
                return false;
            }
            lock (sync)
            {
                settings.PublicApiKey = generated;
                settings.ApiKeyDecryptFailed = false;
                settings.ApiKeyWarning = "";
                Kaelo.Load(prefsWritePathProvider(), generated);
                key = generated;
            }
            EmitStateChanged();
            return true;
        }

        internal bool RotatePublicApiKey(out string newKey, out string error)
        {
            newKey = "";
            error = "";
            string generated = PublicShareCredentials.NewPublicApiKey();
            if (!PublicShareCredentials.SavePublicApiKey(prefsWritePathProvider(), generated, out error))
            {
                return false;
            }
            lock (sync)
            {
                settings.PublicApiKey = generated;
                settings.ApiKeyDecryptFailed = false;
                settings.ApiKeyWarning = "";
                Kaelo.Load(prefsWritePathProvider(), generated);
                newKey = generated;
            }
            AppendLog("Public API key rotated (old key invalidated immediately).");
            DiagnosticsLog.Info(DiagnosticsArea.Service, "公网隧道", "重置密钥",
                "已重置公网 API Key，旧密钥立即失效。");
            EmitStateChanged();
            return true;
        }

        internal void ClearRememberedToken()
        {
            PublicShareCredentials.ClearRememberedToken(prefsWritePathProvider());
            lock (sync)
            {
                settings.RememberTunnelToken = false;
                settings.SavedTunnelToken = "";
                settings.HasSavedTunnelToken = false;
                settings.TokenDecryptFailed = false;
                settings.TokenWarning = "";
            }
            EmitStateChanged();
        }

        internal void UpdateModelStandby(bool standby)
        {
            bool changed = false;
            lock (sync)
            {
                if (modelStandby != standby)
                {
                    modelStandby = standby;
                    changed = true;
                }
            }
            if (changed) EmitStateChanged();
        }

        internal void PauseForServiceRestart()
        {
            PublicApiProxy proxy;
            bool changed = false;
            lock (sync)
            {
                proxy = activeProxy;
                if (state == CloudflareTunnelState.Connected ||
                    state == CloudflareTunnelState.Reconnecting ||
                    state == CloudflareTunnelState.Verifying)
                {
                    pausedForRestart = true;
                    changed = true;
                }
            }
            if (proxy != null) proxy.Pause();
            if (changed)
            {
                AppendLog("Paused public forwarding during local service restart.");
                EmitStateChanged();
            }
        }

        internal void ResumeAfterServiceRestart(bool restartSucceeded)
        {
            if (!restartSucceeded) AppendLog("Model restart failed. Keeping the registered tunnel available.");
            PublicApiProxy proxy;
            bool changed = false;
            lock (sync)
            {
                proxy = activeProxy;
                if (pausedForRestart)
                {
                    pausedForRestart = false;
                    changed = true;
                }
            }
            lock (sync) if (proxy != null && proxy == activeProxy && verified && !pausedForRestart) proxy.Resume();
            if (changed)
            {
                AppendLog("Resumed public forwarding after local service restart verified.");
                EmitStateChanged();
            }
        }

        private void OnOfflineModeChanged(bool offline)
        {
            if (offline && IsBusyOrActive)
            {
                DisconnectAsync("offline_mode", true);
            }
        }

        private bool installingConnector;

        internal bool CanInstallConnector
        {
            get
            {
                lock (sync) return !disposed && !installingConnector &&
                    (state == CloudflareTunnelState.Disconnected || state == CloudflareTunnelState.Failed);
            }
        }

        internal async Task<CloudflareConnectorStatus> InstallConnectorAsync(Action<int, string> progress, CancellationToken ct, bool reinstall = true)
        {
            lock (sync)
            {
                if (!CanInstallConnector) throw new InvalidOperationException(
                    UiLanguage.T("请先断开隧道。", "Disconnect the tunnel first."));
                installingConnector = true;
            }
            try
            {
                return await Task.Run(() => CloudflareConnectorInstaller.EnsureInstalledAsync(progress, ct, reinstall), ct)
                    .ConfigureAwait(false);
            }
            finally { lock (sync) installingConnector = false; }
        }

        internal async Task<bool> ConnectAsync(CloudflareConnectRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            lock (sync) if (installingConnector) return false;

            long sessionId;
            CancellationTokenSource cts;
            string effectiveToken = "";
            string normalizedDomain = "";
            int originPort = request.CustomOriginPort;

            // Validate platform, offline mode and credentials BEFORE starting.
            CloudflarePlatformSupport platform = CloudflareConnectorInstaller.CheckPlatformSupport();
            if (!platform.Supported && request.Mode != PublicTunnelMode.Funnel)
            {
                SetFailed(platform.Reason);
                return false;
            }
            if (OfflineMode.IsEnabled)
            {
                SetFailed(UiLanguage.T(
                    "已开启离线模式，无法下载组件或连接公网隧道。",
                    "Offline mode is enabled; cannot download components or connect a public tunnel."));
                return false;
            }

            string publicKey;
            string keyErr;
            if (!EnsurePublicApiKey(out publicKey, out keyErr))
            {
                SetFailed(keyErr);
                return false;
            }

            if (request.Mode == PublicTunnelMode.CustomDomain)
            {
                string domainErr;
                if (!PublicShareCredentials.ValidateCustomDomain(request.CustomDomain,
                        out normalizedDomain, out domainErr))
                {
                    SetFailed(domainErr);
                    return false;
                }

                string rawToken = (request.TunnelToken ?? "").Trim();
                if (rawToken.Length == 0)
                {
                    lock (sync)
                    {
                        if (settings.TokenDecryptFailed)
                        {
                            SetFailedLocked(settings.TokenWarning);
                            return false;
                        }
                        if (settings.HasSavedTunnelToken && !string.IsNullOrWhiteSpace(settings.SavedTunnelToken))
                        {
                            rawToken = settings.SavedTunnelToken;
                        }
                    }
                }
                string tokenErr;
                if (!PublicShareCredentials.ValidateTunnelToken(rawToken, out effectiveToken, out tokenErr))
                {
                    SetFailed(tokenErr);
                    return false;
                }

                if (originPort < 1024 || originPort > 65535)
                {
                    lock (sync) { originPort = settings.CustomOriginPort; }
                }

                SaveModeAndDomain(PublicTunnelMode.CustomDomain, normalizedDomain);
                string tokenSaveErr;
                if (request.RememberToken)
                {
                    if (!PublicShareCredentials.SaveRememberedToken(prefsWritePathProvider(), true, effectiveToken, out tokenSaveErr))
                    {
                        SetFailed(tokenSaveErr);
                        return false;
                    }
                    lock (sync)
                    {
                        settings.RememberTunnelToken = true;
                        settings.SavedTunnelToken = effectiveToken;
                        settings.HasSavedTunnelToken = true;
                        settings.TokenDecryptFailed = false;
                        settings.TokenWarning = "";
                    }
                }
                else
                {
                    PublicShareCredentials.SaveRememberedToken(prefsWritePathProvider(), false, "", out tokenSaveErr);
                    lock (sync)
                    {
                        settings.RememberTunnelToken = false;
                        settings.SavedTunnelToken = "";
                        settings.HasSavedTunnelToken = false;
                    }
                }
            }
            else
            {
                SaveModeAndDomain(request.Mode, SettingsSnapshot().CustomDomain);
            }

            // Serialize: only one startup or active connection at a time.
            lock (sync)
            {
                if (disposed || installingConnector) return false;
                if (state == CloudflareTunnelState.Preparing ||
                    state == CloudflareTunnelState.Connecting ||
                    state == CloudflareTunnelState.Verifying ||
                    state == CloudflareTunnelState.Connected ||
                    state == CloudflareTunnelState.Reconnecting ||
                    state == CloudflareTunnelState.Disconnecting)
                {
                    return false;
                }

                sessionId = ++activeSessionId;
                userCancelled = false;
                activeRetryCount = 0;
                backgroundChecking = false;
                activeMode = request.Mode;
                activePublicHost = request.Mode == PublicTunnelMode.CustomDomain ? normalizedDomain : "";
                activeProxyPort = 0;
                registered = false;
                verified = false;
                pausedForRestart = false;
                urlRebuiltNotice = false;
                lastError = "";
                stageDetail = UiLanguage.T("正在检查组件…", "Checking connector…");
                state = CloudflareTunnelState.Preparing;
                activeSessionToken = effectiveToken;
                activeRequest = new CloudflareConnectRequest
                {
                    Mode = request.Mode,
                    CustomDomain = normalizedDomain,
                    CustomOriginPort = originPort,
                    TunnelToken = effectiveToken,
                    RememberToken = request.RememberToken
                };
                cts = new CancellationTokenSource();
                sessionCts = cts;
            }
            EmitStateChanged();

            return await RunSessionAttemptAsync(sessionId, cts, false).ConfigureAwait(false);
        }

        private async Task<bool> RunSessionAttemptAsync(long sessionId,
            CancellationTokenSource cts, bool isRetry)
        {
            CancellationToken ct = cts.Token;
            PublicApiProxy proxy = null;
            EngineProcessJob job = null;
            ICloudflareConnectorProcess proc = null;

            try
            {
                CloudflareConnectRequest req;
                lock (sync)
                {
                    if (!IsSessionCurrentLocked(sessionId)) return false;
                    req = activeRequest;
                }

                bool funnel = req.Mode == PublicTunnelMode.Funnel;
                CloudflareConnectorStatus connector = funnel ? null : await Task.Run(() => CloudflareConnectorInstaller
                    .EnsureInstalledAsync(delegate(int pct, string msg)
                    {
                        lock (sync)
                        {
                            if (!IsSessionCurrentLocked(sessionId)) return;
                            stageDetail = msg;
                        }
                        EmitStateChanged();
                    }, ct)).ConfigureAwait(false);

                ct.ThrowIfCancellationRequested();
                if (funnel && ProcessStarterOverrideForTests == null && !File.Exists(FunnelPath))
                    throw new InvalidOperationException(UiLanguage.T("请先在电脑上安装并登录 Tailscale。", "Install Tailscale on this PC and sign in first."));

                // Step 2: Exclusively bind loopback PublicApiProxy BEFORE launching cloudflared.
                int bindPort = req.Mode == PublicTunnelMode.CustomDomain ? req.CustomOriginPort : 0;
                bool allowStreaming = req.Mode != PublicTunnelMode.Quick;
                try
                {
                    proxy = new PublicApiProxy(bindPort, allowStreaming, GetActivePublicApiKey, SafeUpstream);
                    // Challenge responses remain available while ordinary forwarding is paused.
                    proxy.Pause();
                    proxy.Kaelo = Kaelo;
                    proxy.KaeloReady = () => { lock (sync) return activeProxy == proxy && CanPairKaelo(); };
                }
                catch (Exception ex)
                {
                    string msg = req.Mode == PublicTunnelMode.CustomDomain
                        ? UiLanguage.T(
                            "本机回源端口 127.0.0.1:" + bindPort + " 已被其他程序占用，请释放该端口后重试（固定域名模式不会静默更换端口）。",
                            "Local origin port 127.0.0.1:" + bindPort + " is already in use. Free this port and retry (custom domain mode never changes ports silently).")
                        : UiLanguage.T("无法绑定本地回环代理端口：" + ex.Message,
                            "Failed to bind local loopback proxy port: " + ex.Message);
                    FailSession(sessionId, msg, false);
                    return false;
                }

                lock (sync)
                {
                    if (!IsSessionCurrentLocked(sessionId))
                    {
                        proxy.Dispose();
                        return false;
                    }
                    activeProxy = proxy;
                    activeProxyPort = proxy.ListenPort;
                    state = isRetry ? CloudflareTunnelState.Reconnecting : CloudflareTunnelState.Connecting;
                    stageDetail = funnel ? UiLanguage.T("正在启动 Tailscale Funnel…", "Starting Tailscale Funnel…") : req.Mode == PublicTunnelMode.Quick
                        ? UiLanguage.T("正在建立临时隧道…", "Opening temporary tunnel…")
                        : UiLanguage.T("正在连接自有域名隧道…", "Connecting custom domain tunnel…");
                }
                EmitStateChanged();

                // Step 3: Launch cloudflared in an isolated Job Object (never via shell).
                job = new EngineProcessJob();
                // Foreground only. Closing this CLI ends its own Funnel session.
                string args = funnel ? "funnel --https=443 http://127.0.0.1:" + proxy.ListenPort.ToString(CultureInfo.InvariantCulture)
                    : req.Mode == PublicTunnelMode.Quick
                    ? "tunnel --no-autoupdate --loglevel info --url http://127.0.0.1:" + proxy.ListenPort.ToString(CultureInfo.InvariantCulture)
                    : "tunnel --no-autoupdate --loglevel info run";

                var envOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (req.Mode == PublicTunnelMode.CustomDomain)
                {
                    envOverrides["TUNNEL_TOKEN"] = req.TunnelToken;
                }

                var readyTcs = new TaskCompletionSource<bool>();
                var exitTcs = new TaskCompletionSource<int>();

                AppendLog(funnel ? "Starting Tailscale Funnel" : "Starting cloudflared (" + (req.Mode == PublicTunnelMode.Quick ? "quick" : "custom") +
                    ", origin=127.0.0.1:" + proxy.ListenPort + ")");

                proc = StartConnectorProcess(funnel ? FunnelPath : connector.ExecutablePath, args, envOverrides, job);
                long attemptSeq;
                lock (sync)
                {
                    if (!IsSessionCurrentLocked(sessionId))
                    {
                        SafeStopProcessAndJob(proc, job);
                        proxy.Dispose();
                        return false;
                    }
                    activeJob = job;
                    activeProcess = proc;
                    // Late output/exit from a replaced connector process must never touch the new attempt.
                    funnelApprovalUrl = "";
                    attemptSeq = ++activeAttemptSeq;
                }

                string startupHint = "";
                bool publicHeader = false;
                proc.OutputLine += delegate(string rawLine)
                {
                    if (funnel)
                    {
                        // Never retain CLI output: it may include a private authorization link.
                        string line = (rawLine ?? "").Trim();
                        if (line == "Available on the internet:") publicHeader = true;
                        Match host = FunnelUrl.Match(line);
                        Match auth = FunnelApproval.Match(line);
                        bool ready = false;
                        lock (sync)
                        {
                            if (!IsSessionCurrentLocked(sessionId) || attemptSeq != activeAttemptSeq || registered) return;
                            if (publicHeader && host.Success)
                            {
                                activePublicHost = host.Groups[1].Value;
                                registered = ready = true;
                                funnelApprovalUrl = "";
                            }
                            else if (auth.Success)
                            {
                                funnelApprovalUrl = auth.Value;
                                stageDetail = UiLanguage.T("请点击「授权 Funnel」在浏览器中完成授权。", "Click Authorize to enable Funnel in your browser.");
                            }
                        }
                        if (ready) readyTcs.TrySetResult(true);
                        else if (auth.Success) EmitStateChanged();
                        return;
                    }
                    string hint = ConnectorFailureHint(rawLine);
                    if (hint.Length > 0) Interlocked.Exchange(ref startupHint, hint);
                    HandleConnectorOutput(sessionId, attemptSeq, rawLine, readyTcs);
                };
                proc.Exited += delegate(int exitCode)
                {
                    exitTcs.TrySetResult(exitCode);
                    HandleConnectorExited(sessionId, attemptSeq, exitCode);
                };

                var real = proc as RealCloudflareConnectorProcess;
                if (real != null) real.BeginMonitoring();
                else if (proc.HasExited) exitTcs.TrySetResult(proc.ExitCode);
                // Wait for connector registration (+ valid quick URL if quick mode), or early exit/cancel/timeout.
                using (ct.Register(delegate { readyTcs.TrySetCanceled(); }))
                {
                    Task timeoutTask = Task.Delay(funnel ? 180000 : Math.Max(5000, RegistrationTimeoutMs), ct);
                    Task winner = await Task.WhenAny(readyTcs.Task, exitTcs.Task, timeoutTask).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();

                    if (ReferenceEquals(winner, exitTcs.Task))
                    {
                        int code = exitTcs.Task.Result;
                        string err = funnel ? FunnelHelp + " (" + code + ")" : req.Mode == PublicTunnelMode.CustomDomain
                            ? UiLanguage.T(
                                "隧道连接器提前退出（退出码 " + code + "），请检查 Tunnel Token 是否有效以及网络能否访问 Cloudflare（TCP/UDP 7844）。",
                                "Tunnel connector exited early (code " + code + "). Check your Tunnel Token and Cloudflare connectivity (TCP/UDP 7844).")
                            : UiLanguage.T("临时隧道注册前退出（" + code + "）。", "Quick tunnel exited before registration (" + code + "). ") +
                                (startupHint.Length > 0 ? startupHint : UiLanguage.T("请打开「连接诊断」查看连接器日志。", "Open Diagnostics for connector logs."));
                        FailSession(sessionId, err, false);
                        return false;
                    }
                    if (!ReferenceEquals(winner, readyTcs.Task) || !readyTcs.Task.Result)
                    {
                        FailSession(sessionId, funnel ? FunnelHelp : UiLanguage.T(
                            "连接 Cloudflare 隧道超时，请检查网络环境（需允许访问 Cloudflare 及 TCP/UDP 7844）后重试。",
                            "Timed out connecting to Cloudflare Tunnel. Verify network access (including TCP/UDP 7844) and retry."),
                            false);
                        return false;
                    }
                }

                // Step 4: Verify end-to-end HTTPS reachability via one-time local probe challenge
                // (never sends real Public API Key, never wakes sleeping model).
                string targetHost;
                lock (sync)
                {
                    if (!IsSessionCurrentLocked(sessionId)) return false;
                    registered = true;
                    targetHost = activePublicHost;
                    backgroundChecking = false;
                    state = CloudflareTunnelState.Verifying;
                    stageDetail = req.Mode == PublicTunnelMode.Quick
                        ? UiLanguage.T("隧道已连接，正在验证公网访问…", "Tunnel connected. Checking public access…")
                        : UiLanguage.T("隧道已注册，正在验证公网访问…", "Registered. Checking public access…");
                }
                EmitStateChanged();

                CloudflareVerifyResult verifyResult;
                using (var verifyCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    Action<int> cancelOnExit = delegate
                    {
                        try { verifyCts.Cancel(); } catch { }
                    };
                    proc.Exited += cancelOnExit;
                    try
                    {
                        if (proc.HasExited)
                        {
                            FailSession(sessionId, UiLanguage.T(
                                "隧道连接器在验证前意外退出（退出码 " + proc.ExitCode + "）。",
                                "Tunnel connector exited before verification completed (code " + proc.ExitCode + ")."),
                                false);
                            return false;
                        }
                        verifyResult = await VerifyEndpointAsync(
                            sessionId, proxy, targetHost, req.Mode == PublicTunnelMode.Quick, verifyCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (!ct.IsCancellationRequested && proc.HasExited)
                        {
                            FailSession(sessionId, UiLanguage.T(
                                "隧道连接器在验证期间意外退出（退出码 " + proc.ExitCode + "）。",
                                "Tunnel connector exited during verification (code " + proc.ExitCode + ")."),
                                false);
                            return false;
                        }
                        throw;
                    }
                    finally
                    {
                        proc.Exited -= cancelOnExit;
                    }
                }
                ct.ThrowIfCancellationRequested();

                if (!verifyResult.Ok)
                {
                    string unverifiedMsg = UiLanguage.T(
                        "隧道已注册，公网地址未验证：" + verifyResult.Detail,
                        "Tunnel registered, but public address could not be verified: " + verifyResult.Detail);
                    FailSession(sessionId, unverifiedMsg, true);
                    return false;
                }

                bool standbyNow = false;
                PublicProxyUpstreamTarget up = SafeUpstream();
                if (up != null) standbyNow = up.IsStandby;

                lock (sync)
                {
                    if (!IsSessionCurrentLocked(sessionId)) return false;
                    verified = true;
                    if (!pausedForRestart) proxy.Resume();
                    modelStandby = standbyNow;
                    activeRetryCount = 0;
                    state = CloudflareTunnelState.Connected;
                    stageDetail = standbyNow
                        ? UiLanguage.T("已连接 · 模型待命", "Connected · Model standby")
                        : UiLanguage.T("已连接", "Connected");
                    lastError = "";
                }
                AppendLog("Tunnel verified and ready: https://" + targetHost + "/v1");
                DiagnosticsLog.Info(DiagnosticsArea.Service, "公网隧道", "连接成功",
                    (funnel ? "Tailscale Funnel" : req.Mode == PublicTunnelMode.Quick ? "临时地址" : "自有域名") + " -> https://" + targetHost + "/v1");
                EmitStateChanged();
                return true;
            }
            catch (OperationCanceledException)
            {
                TeardownSessionResources(sessionId, CloudflareTunnelState.Disconnected, "");
                return false;
            }
            catch (Exception ex)
            {
                FailSession(sessionId, ex.Message, false);
                return false;
            }
        }

        internal static string ConnectorFailureHint(string line)
        {
            string t = (line ?? "").ToLowerInvariant();
            if (t.Contains("no such host") || t.Contains("lookup ") || t.Contains("dns resolution"))
                return UiLanguage.T("DNS 解析失败，请检查本机 DNS 和代理分流。", "DNS lookup failed. Check DNS and proxy routing.");
            if (t.Contains("x509:") || t.Contains("tls handshake"))
                return UiLanguage.T("TLS 握手失败，请检查系统时间、证书和代理。", "TLS failed. Check clock, certificates and proxy.");
            if (Regex.IsMatch(t, @"\b(?:(?:http(?:/\d(?:\.\d)?)?|status(?:[ _-]?code)?)\s*[:=]?\s*429\b|429\s+too many requests\b)"))
                return UiLanguage.T(
                    "申请临时地址受到限流（HTTP 429）。已停止申请，请稍后再试或改用自有域名。",
                    "Temporary URL requests are rate limited (HTTP 429). Requests stopped. Try again later or use a custom domain.");
            if (t.Contains("api.trycloudflare.com") && (t.Contains("error") || t.Contains("failed") || t.Contains("timeout") || t.Contains("eof")))
                return UiLanguage.T("无法向 api.trycloudflare.com 申请地址，请检查 HTTPS 网络或代理。", "Cannot request a URL from api.trycloudflare.com. Check HTTPS or proxy.");
            if (t.Contains("failed to dial") || t.Contains("failed to connect to edge"))
                return UiLanguage.T("无法连接 Cloudflare 边缘节点，请检查 TCP/UDP 7844。", "Cannot reach Cloudflare edge. Check TCP/UDP 7844.");
            return "";
        }


        private void HandleConnectorOutput(long sessionId, long attemptSeq, string rawLine, TaskCompletionSource<bool> readyTcs)
        {
            if (string.IsNullOrEmpty(rawLine)) return;
            string sanitized = RedactLine(rawLine);
            AppendLog(sanitized);

            bool shouldNotify = false;
            lock (sync)
            {
                if (!IsSessionCurrentLocked(sessionId) || attemptSeq != activeAttemptSeq) return;

                // Never replace the verified destination with a URL from later process output.
                if (activeMode == PublicTunnelMode.Quick && !verified && state != CloudflareTunnelState.Verifying)
                {
                    Match m = QuickUrlRegex.Match(rawLine);
                    if (m.Success)
                    {
                        string normalizedHost;
                        if (PublicShareCredentials.IsValidQuickTunnelUrl(m.Value, out normalizedHost))
                        {
                            if (!string.IsNullOrEmpty(activePublicHost) &&
                                !string.Equals(activePublicHost, normalizedHost, StringComparison.OrdinalIgnoreCase))
                            {
                                urlRebuiltNotice = activeMode == PublicTunnelMode.Quick;
                            }
                            activePublicHost = normalizedHost;
                            shouldNotify = true;
                        }
                    }
                }

                bool sawRegistered =
                    rawLine.IndexOf("Registered tunnel connection", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (rawLine.IndexOf("Connection ", StringComparison.OrdinalIgnoreCase) >= 0 &&
                     rawLine.IndexOf("registered", StringComparison.OrdinalIgnoreCase) >= 0);
                if (sawRegistered)
                {
                    registered = true;
                    if (state == CloudflareTunnelState.Reconnecting && verified)
                    {
                        state = CloudflareTunnelState.Connected;
                        stageDetail = modelStandby
                            ? UiLanguage.T("已连接 · 模型待命", "Connected · Model standby")
                            : UiLanguage.T("已连接", "Connected");
                        shouldNotify = true;
                    }
                }

                bool sawInternalReconnect =
                    rawLine.IndexOf("Retrying connection", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    rawLine.IndexOf("Unregistered tunnel connection", StringComparison.OrdinalIgnoreCase) >= 0;
                if (sawInternalReconnect && state == CloudflareTunnelState.Connected)
                {
                    // Built-in cloudflared recovery: reflect state without spawning a second process.
                    state = CloudflareTunnelState.Reconnecting;
                    stageDetail = UiLanguage.T("连接器正在自动重连…", "Connector is reconnecting…");
                    shouldNotify = true;
                }

                bool readyNow = registered && !string.IsNullOrEmpty(activePublicHost);
                if (readyNow)
                {
                    readyTcs.TrySetResult(true);
                }
            }
            if (shouldNotify) EmitStateChanged();
        }

        private void HandleConnectorExited(long sessionId, long attemptSeq, int exitCode)
        {
            bool shouldRetry = false;
            int retryAttempt = 0;
            CancellationTokenSource retryCts = null;

            lock (sync)
            {
                if (!IsSessionCurrentLocked(sessionId) || attemptSeq != activeAttemptSeq) return;
                if (userCancelled || disposed || state == CloudflareTunnelState.Disconnecting ||
                    state == CloudflareTunnelState.Disconnected || state == CloudflareTunnelState.Failed)
                {
                    return;
                }

                // Only auto-retry after a previously verified connection drops unexpectedly.
                if (verified && activeRetryCount < MaxUnexpectedRetries && !OfflineMode.IsEnabled)
                {
                    activeRetryCount++;
                    retryAttempt = activeRetryCount;
                    shouldRetry = true;
                    registered = false;
                    verified = false;
                    if (activeMode != PublicTunnelMode.CustomDomain)
                    {
                        // Clear old quick URL on rebuild so user knows to re-copy.
                        activePublicHost = "";
                        urlRebuiltNotice = activeMode == PublicTunnelMode.Quick;
                    }
                    state = CloudflareTunnelState.Reconnecting;
                    stageDetail = UiLanguage.T(
                        "连接器意外退出，正在第 " + retryAttempt + " 次重连…",
                        "Connector exited unexpectedly; reconnecting (attempt " + retryAttempt + ")…");
                    CleanupResourcesLocked();
                    retryCts = sessionCts;
                }
            }

            if (shouldRetry && retryCts != null)
            {
                EmitStateChanged();
                Task ignored = Task.Run(async delegate
                {
                    try
                    {
                        int delay = Math.Max(100, UnexpectedRetryBaseDelayMs * retryAttempt);
                        await Task.Delay(delay, retryCts.Token).ConfigureAwait(false);
                        await RunSessionAttemptAsync(sessionId, retryCts, true).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        TeardownSessionResources(sessionId, CloudflareTunnelState.Disconnected, "");
                    }
                });
                return;
            }

            if (verified)
            {
                FailSession(sessionId, UiLanguage.T(
                    "隧道连接器异常退出（退出码 " + exitCode + "），重试已耗尽，请检查网络后重新连接。",
                    "Tunnel connector exited unexpectedly (code " + exitCode + ") after retries. Check your network and reconnect."),
                    false);
            }
        }

        private async Task<CloudflareVerifyResult> VerifyEndpointAsync(long sessionId,
            PublicApiProxy proxy, string host, bool quick, CancellationToken ct)
        {
            var elapsed = Stopwatch.StartNew();
            var last = VerificationTimeout();
            int budget = quick ? QuickForegroundMs : VerificationBudgetMs;
            bool background = false;
            bool missing = false;
            for (int i = 0; quick || i < Math.Max(1, VerificationAttempts); i++)
            {
                ct.ThrowIfCancellationRequested();
                int remaining = budget - (int)elapsed.ElapsedMilliseconds;
                if (remaining <= 0 || background)
                {
                    if (!quick) break;
                    background = true;
                    lock (sync)
                    {
                        if (!IsSessionCurrentLocked(sessionId)) return last;
                        backgroundChecking = true;
                        stageDetail = UiLanguage.T(
                            "隧道已连接，公网暂不可用。每 30 秒自动复查，也可手动更换地址。",
                            "Tunnel connected. Public access pending. Retrying every 30s, or request a new URL.") +
                            (missing ? " (DNS: NXDOMAIN)" : " " + last.Detail);
                    }
                    EmitStateChanged();
                    await Task.Delay(QuickBackgroundDelayMs, ct).ConfigureAwait(false);
                    remaining = VerificationRequestMs;
                }
                lock (sync)
                {
                    if (!IsSessionCurrentLocked(sessionId)) return last;
                }

                int limit = Math.Min(remaining, VerificationRequestMs);
                string token = RandomHex(16);
                string nonce = RandomHex(16);
                using (var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    // HttpWebRequest.Timeout does not bound async reads. Cancellation aborts the request.
                    attempt.CancelAfter(limit);
                    // DNS is diagnostic only. Never gate the HTTPS challenge on a resolver.
                    Task<bool?> dns = quick ? CheckQuickDnsAsync(host, attempt.Token) : null;
                    proxy.ArmVerificationProbe(token, nonce, (limit + 999) / 1000 + 1);
                    try
                    {
                        last = await RunSingleHttpsVerifyAsync(host, token, nonce, attempt.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (!attempt.IsCancellationRequested) throw;
                        last = VerificationTimeout();
                    }
                    finally
                    {
                        if (attempt.IsCancellationRequested) last = VerificationTimeout();
                        proxy.ClearVerificationProbe();
                        if (dns != null)
                        {
                            missing = dns.Status == TaskStatus.RanToCompletion && dns.Result == true;
                            attempt.Cancel();
                        }
                    }
                    ct.ThrowIfCancellationRequested();
                    if (!background && elapsed.ElapsedMilliseconds >= budget)
                        last = VerificationTimeout();
                }
                if (last.Ok) break;
                if (background) continue;
                if (!quick && i + 1 >= VerificationAttempts) break;
                remaining = budget - (int)elapsed.ElapsedMilliseconds;
                int delay = Math.Min(5000, Math.Max(150, VerificationRetryDelayMs * (i + 1)));
                if (remaining <= delay && !quick) break;
                if (remaining <= 0) continue;
                delay = Math.Min(remaining, delay);
                lock (sync)
                {
                    if (!IsSessionCurrentLocked(sessionId)) return last;
                    stageDetail = quick
                        ? (missing ? UiLanguage.T("隧道已连接，等待临时域名生效（NXDOMAIN）…",
                            "Tunnel connected. Waiting for DNS (NXDOMAIN)…")
                            : UiLanguage.T("隧道已连接，正在重试公网验证…", "Tunnel connected. Retrying public check…"))
                        : UiLanguage.T("已注册，公网验证第 " + (i + 1) + " 次未通过，重试中 · ",
                            "Registered. Public check " + (i + 1) + " failed, retrying · ") + last.Detail;
                }
                EmitStateChanged();
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            return last;
        }

        private async Task<bool?> CheckQuickDnsAsync(string host, CancellationToken ct)
        {
            var lookup = DnsMissingOverrideForTests;
            if (lookup != null) return await lookup(host, ct).ConfigureAwait(false);
            if (HttpVerifierOverrideForTests != null) return null;
            return await QuickNameMissingAsync(host, ct).ConfigureAwait(false);
        }

        private static async Task<bool?> QuickNameMissingAsync(string host, CancellationToken ct)
        {
            if (!QuickUrlRegex.IsMatch("https://" + host)) return false;
            using (var timer = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timer.CancelAfter(2500);
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    var request = (HttpWebRequest)WebRequest.Create("https://cloudflare-dns.com/dns-query?type=A&name=" + Uri.EscapeDataString(host));
                    request.Accept = "application/dns-json";
                    request.AllowAutoRedirect = false;
                    request.CachePolicy = new HttpRequestCachePolicy(HttpRequestCacheLevel.NoCacheNoStore);
                    using (timer.Token.Register(delegate { try { request.Abort(); } catch { } }))
                    using (var response = await request.GetResponseAsync().ConfigureAwait(false))
                    using (var reader = new StreamReader(response.GetResponseStream()))
                    {
                        string json = await reader.ReadToEndAsync().ConfigureAwait(false);
                        return ParseDnsMissing(json);
                    }
                }
                catch (Exception) { ct.ThrowIfCancellationRequested(); return null; }
            }
        }

        internal static bool? ParseDnsMissing(string json)
        {
            var result = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            object status;
            if (result == null || !result.TryGetValue("Status", out status)) return null;
            if (object.Equals(status, 3)) return true;
            if (object.Equals(status, 0)) return false;
            return null;
        }

        private static CloudflareVerifyResult VerificationTimeout()
        {
            return VerificationFailure(WebExceptionStatus.Timeout, 0);
        }

        internal static CloudflareVerifyResult VerificationFailure(WebExceptionStatus status, int code)
        {
            string detail;
            if (code == 407 || status == WebExceptionStatus.ProxyNameResolutionFailure)
                detail = UiLanguage.T("代理解析或认证失败，请检查系统代理地址和登录状态。",
                    "Proxy lookup or authentication failed. Check system proxy settings and sign-in.");
            else if (code >= 300 && code < 400 || code == 401 || code == 403)
                detail = UiLanguage.T("验证请求被拦截或重定向，请检查访问控制和代理规则。",
                    "Probe blocked or redirected. Check access controls and proxy rules.");
            else if (code == 429)
                detail = UiLanguage.T("请求受限，请稍后再连接。", "Rate limited. Try connecting later.");
            else if (code >= 500)
                detail = UiLanguage.T("网关或回源异常，请检查 隧道状态和回源端口。",
                    "Gateway or origin error. Check tunnel status and origin port.");
            else if (code != 0)
                detail = UiLanguage.T("请检查域名路由和本机回源端口。", "Check hostname routing and local origin port.");
            else if (status == WebExceptionStatus.NameResolutionFailure)
                detail = UiLanguage.T("DNS 尚未解析到公网地址，请检查 DNS 或代理分流。",
                    "DNS lookup failed. Check DNS or proxy routing.");
            else if (status == WebExceptionStatus.TrustFailure)
                detail = UiLanguage.T("HTTPS 证书不受信任，请检查系统时间和代理证书。",
                    "Untrusted HTTPS certificate. Check system time and proxy certificates.");
            else if (status == WebExceptionStatus.SecureChannelFailure)
                detail = UiLanguage.T("TLS 握手失败，请检查证书和代理分流，或切换网络。",
                    "TLS handshake failed. Check certificates and proxy routing or switch networks.");
            else if (status == WebExceptionStatus.Timeout)
                detail = UiLanguage.T("公网验证超时，请检查网络或切换代理节点。",
                    "Public verification timed out. Check connectivity or switch proxy nodes.");
            else
                detail = UiLanguage.T("HTTPS 连接失败，请检查代理或 TUN 分流，或切换网络。",
                    "HTTPS connection failed. Check proxy or TUN routing or switch networks.");
            return new CloudflareVerifyResult { StatusCode = code,
                Detail = (code > 0 ? "HTTP " + code : status.ToString()) + " · " + detail };
        }

        private async Task<CloudflareVerifyResult> RunSingleHttpsVerifyAsync(string host,
            string probeToken, string expectedNonce, CancellationToken ct)
        {
            Func<string, string, string, CancellationToken, Task<CloudflareVerifyResult>> customVerifier =
                HttpVerifierOverrideForTests;
            if (customVerifier != null)
            {
                return await customVerifier(host, probeToken, expectedNonce, ct).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(host) || host.IndexOf('/') >= 0 || host.IndexOf(':') >= 0)
            {
                return new CloudflareVerifyResult
                {
                    Ok = false,
                    Detail = UiLanguage.T("主机名无效。", "Invalid hostname.")
                };
            }

            string url = "https://" + host + "/v1/models";
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.AllowAutoRedirect = false;
                req.CachePolicy = new HttpRequestCachePolicy(HttpRequestCacheLevel.NoCacheNoStore);
                req.Timeout = VerificationRequestMs;
                req.ReadWriteTimeout = VerificationRequestMs;
                req.UserAgent = "BasaltControlPanel-TunnelVerify";
                req.Headers[PublicApiProxy.ProbeRequestHeader] = probeToken;
                // Strictly NO Authorization header — never transmit the real Public API Key!

                using (ct.Register(delegate { try { req.Abort(); } catch { } }))
                using (var resp = (HttpWebResponse)await req.GetResponseAsync().ConfigureAwait(false))
                {
                    int code = (int)resp.StatusCode;
                    if (code != 200) return VerificationFailure(WebExceptionStatus.ProtocolError, code);
                    string headerNonce = (resp.Headers[PublicApiProxy.ProbeResponseHeader] ?? "").Trim();
                    string body = "";
                    using (Stream s = resp.GetResponseStream())
                    {
                        if (s != null)
                        {
                            using (var sr = new StreamReader(s, Encoding.UTF8))
                            {
                                body = await sr.ReadToEndAsync().ConfigureAwait(false);
                            }
                        }
                    }
                    if (PublicShareCredentials.FixedTimeEquals(headerNonce, expectedNonce) &&
                        body.IndexOf(expectedNonce, StringComparison.Ordinal) >= 0)
                    {
                        return new CloudflareVerifyResult { Ok = true, StatusCode = 200 };
                    }
                    return new CloudflareVerifyResult
                    {
                        Ok = false,
                        StatusCode = code,
                        Detail = UiLanguage.T(
                            "HTTPS 响应未匹配本机回源代理（HTTP " + code + "），请检查 路由目标与本机回源端口。",
                            "HTTPS response did not match this PC's origin proxy (HTTP " + code + "). Check your route target and local origin port.")
                    };
                }
            }
            catch (WebException wex)
            {
                var httpResp = wex.Response as HttpWebResponse;
                int code = httpResp == null ? 0 : (int)httpResp.StatusCode;
                if (httpResp != null) httpResp.Dispose();
                return VerificationFailure(wex.Status, code);
            }
            catch (IOException)
            {
                return VerificationFailure(WebExceptionStatus.ReceiveFailure, 0);
            }
            catch (Exception ex)
            {
                ct.ThrowIfCancellationRequested();
                return new CloudflareVerifyResult { Detail = ex.Message };
            }
        }

        internal async Task<bool> ReplaceQuickAddressAsync()
        {
            long stopped = await DisconnectCoreAsync("change_address", true, true).ConfigureAwait(false);
            lock (sync)
            {
                if (stopped < 0 || disposed || activeSessionId != stopped || state != CloudflareTunnelState.Disconnected)
                    return false;
            }
            return await ConnectAsync(new CloudflareConnectRequest { Mode = PublicTunnelMode.Quick }).ConfigureAwait(false);
        }

        private bool CanReplaceQuickAddressLocked()
        {
            return !disposed && activeMode == PublicTunnelMode.Quick && backgroundChecking &&
                state == CloudflareTunnelState.Verifying && registered && !verified;
        }

        internal Task DisconnectAsync(string reason = null, bool clearError = true)
        {
            return DisconnectCoreAsync(reason, clearError, false);
        }

        private Task<long> DisconnectCoreAsync(string reason, bool clearError, bool replacing)
        {
            long targetSession;
            CancellationTokenSource ctsToCancel;
            PublicApiProxy proxyToStop;
            ICloudflareConnectorProcess procToStop;
            EngineProcessJob jobToStop;

            lock (sync)
            {
                if (replacing && !CanReplaceQuickAddressLocked())
                    return Task.FromResult(-1L);
                if (state == CloudflareTunnelState.Disconnected && activeProcess == null && activeProxy == null)
                {
                    return Task.FromResult(-1L);
                }
                userCancelled = true;
                targetSession = ++activeSessionId;
                activeAttemptSeq++;
                state = CloudflareTunnelState.Disconnecting;
                stageDetail = UiLanguage.T("正在断开隧道…", "Disconnecting tunnel…");
                ctsToCancel = sessionCts;
                sessionCts = null;
                proxyToStop = activeProxy;
                activeProxy = null;
                procToStop = activeProcess;
                activeProcess = null;
                jobToStop = activeJob;
                activeJob = null;
                funnelApprovalUrl = "";
                activeSessionToken = "";
            }
            EmitStateChanged();

            return Task.Run(delegate
            {
                try
                {
                    if (ctsToCancel != null)
                    {
                        try { ctsToCancel.Cancel(); } catch { }
                        try { ctsToCancel.Dispose(); } catch { }
                    }
                    // Order required by Section 4.3:
                    // 1) Refuse new requests & cancel in-flight inference first
                    if (proxyToStop != null)
                    {
                        try { proxyToStop.Pause(); } catch { }
                    }
                    // 2) Stop only our connector process & isolated Job Object
                    SafeStopProcessAndJob(procToStop, jobToStop);
                    // 3) Release dedicated proxy port
                    if (proxyToStop != null)
                    {
                        try { proxyToStop.Dispose(); } catch { }
                    }
                }
                finally
                {
                    lock (sync)
                    {
                        if (activeSessionId == targetSession)
                        {
                            state = CloudflareTunnelState.Disconnected;
                            registered = false;
                            verified = false;
                            pausedForRestart = false;
                            activeProxyPort = 0;
                            if (activeMode != PublicTunnelMode.CustomDomain)
                            {
                                // Quick tunnel URL must be cleared after disconnect.
                                activePublicHost = "";
                            }
                            stageDetail = "";
                            if (clearError) lastError = "";
                        }
                    }
                    AppendLog("Tunnel disconnected" + (string.IsNullOrWhiteSpace(reason) ? "." : " (" + reason + ")."));
                    EmitStateChanged();
                }
                return targetSession;
            });
        }

        private void FailSession(long sessionId, string message, bool keepRegisteredFlag)
        {
            PublicApiProxy proxyToStop = null;
            ICloudflareConnectorProcess procToStop = null;
            EngineProcessJob jobToStop = null;
            CancellationTokenSource ctsToStop = null;

            lock (sync)
            {
                if (!IsSessionCurrentLocked(sessionId)) return;
                ctsToStop = sessionCts;
                sessionCts = null;
                activeAttemptSeq++;
                proxyToStop = activeProxy;
                activeProxy = null;
                procToStop = activeProcess;
                activeProcess = null;
                jobToStop = activeJob;
                activeJob = null;
                activeSessionToken = "";

                state = CloudflareTunnelState.Failed;
                registered = keepRegisteredFlag;
                verified = false;
                pausedForRestart = false;
                activeProxyPort = 0;
                if (activeMode != PublicTunnelMode.CustomDomain) activePublicHost = "";
                lastError = message ?? "";
                stageDetail = UiLanguage.T("连接失败", "Connection failed");
            }

            if (ctsToStop != null)
            {
                try { ctsToStop.Cancel(); } catch { }
                try { ctsToStop.Dispose(); } catch { }
            }
            if (proxyToStop != null)
            {
                try { proxyToStop.Pause(); } catch { }
            }
            SafeStopProcessAndJob(procToStop, jobToStop);
            if (proxyToStop != null)
            {
                try { proxyToStop.Dispose(); } catch { }
            }

            AppendLog("Tunnel failed: " + RedactLine(message ?? ""));
            DiagnosticsLog.Warn(DiagnosticsArea.Service, "公网隧道", "连接失败",
                RedactLine(message ?? ""), "");
            EmitStateChanged();
        }

        private void SetFailed(string message)
        {
            lock (sync)
            {
                SetFailedLocked(message);
            }
            EmitStateChanged();
        }

        private void SetFailedLocked(string message)
        {
            state = CloudflareTunnelState.Failed;
            registered = false;
            verified = false;
            lastError = message ?? "";
            stageDetail = UiLanguage.T("连接失败", "Connection failed");
        }

        private void TeardownSessionResources(long sessionId, CloudflareTunnelState nextState, string error)
        {
            PublicApiProxy proxyToStop = null;
            ICloudflareConnectorProcess procToStop = null;
            EngineProcessJob jobToStop = null;
            CancellationTokenSource ctsToStop = null;

            lock (sync)
            {
                if (!IsSessionCurrentLocked(sessionId)) return;
                ctsToStop = sessionCts;
                sessionCts = null;
                activeAttemptSeq++;
                proxyToStop = activeProxy;
                activeProxy = null;
                procToStop = activeProcess;
                activeProcess = null;
                jobToStop = activeJob;
                activeJob = null;
                activeSessionToken = "";
                state = nextState;
                registered = false;
                verified = false;
                pausedForRestart = false;
                activeProxyPort = 0;
                if (activeMode != PublicTunnelMode.CustomDomain) activePublicHost = "";
                stageDetail = "";
                lastError = error ?? "";
            }
            if (ctsToStop != null) { try { ctsToStop.Dispose(); } catch { } }
            if (proxyToStop != null) { try { proxyToStop.Pause(); } catch { } }
            SafeStopProcessAndJob(procToStop, jobToStop);
            if (proxyToStop != null) { try { proxyToStop.Dispose(); } catch { } }
            EmitStateChanged();
        }

        private void CleanupResourcesLocked()
        {
            PublicApiProxy proxy = activeProxy;
            activeProxy = null;
            ICloudflareConnectorProcess proc = activeProcess;
            activeProcess = null;
            EngineProcessJob job = activeJob;
            activeJob = null;
            Task.Run(delegate
            {
                if (proxy != null) { try { proxy.Pause(); } catch { } }
                SafeStopProcessAndJob(proc, job);
                if (proxy != null) { try { proxy.Dispose(); } catch { } }
            });
        }

        private bool IsSessionCurrentLocked(long sessionId)
        {
            return !disposed && activeSessionId == sessionId && !userCancelled;
        }

        private string GetActivePublicApiKey()
        {
            lock (sync)
            {
                return settings != null && !settings.ApiKeyDecryptFailed
                    ? (settings.PublicApiKey ?? "").Trim()
                    : "";
            }
        }

        private PublicProxyUpstreamTarget SafeUpstream()
        {
            try { return upstreamProvider(); }
            catch { return null; }
        }

        private ICloudflareConnectorProcess StartConnectorProcess(string exePath, string arguments,
            IDictionary<string, string> envOverrides, EngineProcessJob job)
        {
            Func<string, string, IDictionary<string, string>, EngineProcessJob, ICloudflareConnectorProcess> custom =
                ProcessStarterOverrideForTests;
            if (custom != null)
            {
                return custom(exePath, arguments, envOverrides, job);
            }
            return new RealCloudflareConnectorProcess(exePath, arguments, envOverrides, job);
        }

        private static void SafeStopProcessAndJob(ICloudflareConnectorProcess proc, EngineProcessJob job)
        {
            if (proc != null)
            {
                try { proc.KillTree(); } catch { }
                try { proc.Dispose(); } catch { }
            }
            if (job != null)
            {
                try { job.Dispose(); } catch { }
            }
        }

        internal string BuildDiagnosticsText()
        {
            var sb = new StringBuilder();
            sb.AppendLine(UiLanguage.T("公网隧道连接诊断（已自动脱敏）", "Public Tunnel Diagnostics (Redacted)"));
            foreach (var row in BuildDiagnosticsLines()) sb.AppendLine(row.Text);
            return sb.ToString();
        }

        internal static NoticeRole StateRole(CloudflareTunnelState state)
        {
            switch (state)
            {
                case CloudflareTunnelState.Connected: return NoticeRole.Success;
                case CloudflareTunnelState.Disconnected: return NoticeRole.Muted;
                case CloudflareTunnelState.Reconnecting: return NoticeRole.Warning;
                case CloudflareTunnelState.Failed: return NoticeRole.Error;
                default: return NoticeRole.Normal;
            }
        }

        internal static NoticeRole VerificationRole(CloudflareConnectorStatus status)
        {
            if (!status.PlatformSupported) return NoticeRole.Error;
            if (status.Trusted) return NoticeRole.Success;
            return status.Installed ? NoticeRole.Error : NoticeRole.Warning;
        }

        internal static NoticeRole LogRole(string line)
        {
            // Match only the connector's level field, never keywords inside messages or paths.
            var match = Regex.Match(line, @"^\[\d{2}:\d{2}:\d{2}\] (?:\d{4}-\d\d-\d\dT\S+\s+)?(ERR|ERROR|FTL|FATAL|WRN|WARN|Tunnel failed:)\s");
            if (!match.Success) return NoticeRole.Normal;
            string level = match.Groups[1].Value;
            return level == "WRN" || level == "WARN" ? NoticeRole.Warning : NoticeRole.Error;
        }

        internal List<NoticeLine> BuildDiagnosticsLines()
        {
            
            CloudflareTunnelStatusSnapshot snap = StatusSnapshot();
            PublicShareSettingsSnapshot cfg = SettingsSnapshot();

            var rows = new List<NoticeLine>();
            rows.Add(new NoticeLine(UiLanguage.T("当前状态：", "State: ") + StateLabel(snap.State, snap.ModelStandby), StateRole(snap.State)));
            if (cfg.Mode == PublicTunnelMode.Funnel)
            {
                rows.Add(new NoticeLine("Tailscale Funnel · HTTPS 443"));
                rows.Add(new NoticeLine(FunnelPath, File.Exists(FunnelPath) ? NoticeRole.Normal : NoticeRole.Warning));
            }
            else
            {
                CloudflareConnectorStatus conn = CloudflareConnectorInstaller.InspectInstalled();
                rows.Add(new NoticeLine(UiLanguage.T("隧道模式：", "Mode: ") +
                    (cfg.Mode == PublicTunnelMode.CustomDomain
                        ? UiLanguage.T("自有域名", "Custom domain")
                        : UiLanguage.T("临时地址", "Temporary URL"))));
                rows.Add(new NoticeLine(UiLanguage.T("系统架构：", "Platform: ") +
                    WindowsArchitecture.WindowsLabel(CloudflareConnectorInstaller.CurrentOsArchitecture()) +
                    (conn.PlatformSupported ? " " + UiLanguage.T("（支持）", "(Supported)") : " " + UiLanguage.T("（不支持）", "(Unsupported)")),
                    conn.PlatformSupported ? NoticeRole.Normal : NoticeRole.Error));
                rows.Add(new NoticeLine(UiLanguage.T("组件版本：", "Connector version: ") + conn.Version + " (" + conn.License + ")"));
                rows.Add(new NoticeLine(UiLanguage.T("组件来源：", "Official release: ") + conn.ReleaseUrl));
                rows.Add(new NoticeLine(UiLanguage.T("组件路径：", "Connector path: ") + conn.ExecutablePath));
                rows.Add(new NoticeLine(UiLanguage.T("组件校验：", "Verification: ") + conn.VerificationDetail, VerificationRole(conn)));
                rows.Add(new NoticeLine(UiLanguage.T("自有域名回源地址：", "Custom origin address: ") +
                    "http://127.0.0.1:" + cfg.CustomOriginPort.ToString(CultureInfo.InvariantCulture)));
            }
            if (snap.ProxyPort > 0)
            {
                rows.Add(new NoticeLine(UiLanguage.T("当前代理端口：", "Active proxy port: ") +
                    "127.0.0.1:" + snap.ProxyPort.ToString(CultureInfo.InvariantCulture)));
            }
            if (snap.State == CloudflareTunnelState.Verifying) rows.Add(new NoticeLine(snap.StageDetail));
            if (!string.IsNullOrWhiteSpace(snap.PublicApiUrl))
            {
                rows.Add(new NoticeLine(UiLanguage.T("当前公网 API：", "Public API URL: ") + snap.PublicApiUrl));
            }
            if (!string.IsNullOrWhiteSpace(snap.LastError))
            {
                rows.Add(new NoticeLine(UiLanguage.T("最近错误：", "Last error: ") + RedactLine(snap.LastError), NoticeRole.Error));
            }
            rows.Add(new NoticeLine(UiLanguage.T("最近连接器日志：", "Recent connector output:"), NoticeRole.Section));
            string[] logs;
            lock (sync)
            {
                logs = recentLogs.ToArray();
            }
            if (logs.Length == 0)
            {
                rows.Add(new NoticeLine(UiLanguage.T("（暂无日志）", "(No connector logs yet)"), NoticeRole.Muted));
            }
            else
            {
                for (int i = 0; i < logs.Length; i++) rows.Add(new NoticeLine(logs[i], LogRole(logs[i])));
            }
            return rows;
        }

        internal static string StateLabel(CloudflareTunnelState state, bool modelStandby)
        {
            switch (state)
            {
                case CloudflareTunnelState.Preparing: return UiLanguage.T("准备组件", "Preparing");
                case CloudflareTunnelState.Connecting: return UiLanguage.T("正在连接", "Connecting");
                case CloudflareTunnelState.Verifying: return UiLanguage.T("已注册 · 验证中", "Registered · Checking");
                case CloudflareTunnelState.Connected:
                    return modelStandby
                        ? UiLanguage.T("已连接 · 模型待命", "Connected · Standby")
                        : UiLanguage.T("已连接", "Connected");
                case CloudflareTunnelState.Reconnecting: return UiLanguage.T("正在重连", "Reconnecting");
                case CloudflareTunnelState.Disconnecting: return UiLanguage.T("正在断开", "Disconnecting");
                case CloudflareTunnelState.Failed: return UiLanguage.T("连接失败", "Failed");
                default: return UiLanguage.T("未连接", "Disconnected");
            }
        }

        private CloudflareTunnelStatusSnapshot BuildStatusSnapshotLocked()
        {
            string host = activePublicHost ?? "";
            string apiUrl = "";
            if (activeMode != PublicTunnelMode.CustomDomain)
            {
                if (state == CloudflareTunnelState.Connected && !string.IsNullOrWhiteSpace(host))
                {
                    apiUrl = "https://" + host + "/v1";
                }
            }
            else
            {
                string domain = !string.IsNullOrWhiteSpace(host) ? host : (settings != null ? settings.CustomDomain : "");
                if (!string.IsNullOrWhiteSpace(domain))
                {
                    apiUrl = "https://" + domain + "/v1";
                }
            }
            return new CloudflareTunnelStatusSnapshot
            {
                State = state,
                ActiveMode = activeMode,
                PublicHost = host,
                PublicApiUrl = apiUrl,
                ProxyPort = activeProxyPort,
                Registered = registered,
                BackgroundChecking = state == CloudflareTunnelState.Verifying && backgroundChecking,
                Verified = verified,
                ModelStandby = modelStandby,
                PausedForRestart = pausedForRestart,
                StageDetail = stageDetail ?? "",
                LastError = lastError ?? "",
                UrlRebuiltNotice = urlRebuiltNotice
            };
        }

        private void EmitStateChanged()
        {
            if (!CanPairKaelo()) Kaelo.Cancel();
            Action<CloudflareTunnelStatusSnapshot> handler = StateChanged;
            if (handler == null) return;
            CloudflareTunnelStatusSnapshot snap = StatusSnapshot();
            try { handler(snap); } catch { }
        }

        private void AppendLog(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            string stamped = "[" + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "] " + line.Trim();
            lock (sync)
            {
                recentLogs.Enqueue(stamped);
                while (recentLogs.Count > MaxLogLines) recentLogs.Dequeue();
            }
        }

        private string RedactLine(string text)
        {
            string apiKey;
            string token;
            string savedToken;
            lock (sync)
            {
                apiKey = settings != null ? settings.PublicApiKey : "";
                savedToken = settings != null ? settings.SavedTunnelToken : "";
                token = activeSessionToken;
            }
            return PublicShareCredentials.RedactSecrets(text, apiKey, token, savedToken);
        }

        private static string RandomHex(int byteCount)
        {
            byte[] bytes = new byte[byteCount];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Kaelo.Cancel();
            OfflineMode.ModeChanged -= OnOfflineModeChanged;
            PublicApiProxy proxyToStop;
            ICloudflareConnectorProcess procToStop;
            EngineProcessJob jobToStop;
            CancellationTokenSource ctsToStop;
            lock (sync)
            {
                userCancelled = true;
                activeSessionId++;
                ctsToStop = sessionCts;
                sessionCts = null;
                proxyToStop = activeProxy;
                activeProxy = null;
                procToStop = activeProcess;
                activeProcess = null;
                jobToStop = activeJob;
                activeJob = null;
                activeSessionToken = "";
                state = CloudflareTunnelState.Disconnected;
            }
            if (ctsToStop != null)
            {
                try { ctsToStop.Cancel(); } catch { }
                try { ctsToStop.Dispose(); } catch { }
            }
            if (proxyToStop != null) { try { proxyToStop.Pause(); } catch { } }
            SafeStopProcessAndJob(procToStop, jobToStop);
            if (proxyToStop != null) { try { proxyToStop.Dispose(); } catch { } }
        }

        private sealed class RealCloudflareConnectorProcess : ICloudflareConnectorProcess
        {
            private readonly Process process;
            private int exitNotified;

            public int Id { get { try { return process.Id; } catch { return 0; } } }
            public bool HasExited { get { try { return process.HasExited; } catch { return true; } } }
            public int ExitCode { get { try { return process.ExitCode; } catch { return -1; } } }
            public event Action<string> OutputLine;
            public event Action<int> Exited;

            internal RealCloudflareConnectorProcess(string exePath, string arguments,
                IDictionary<string, string> envOverrides, EngineProcessJob job)
            {
                var psi = new ProcessStartInfo(exePath, arguments);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
                psi.WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory;

                for (int i = 0; i < ConflictingEnvVars.Length; i++)
                {
                    if (psi.EnvironmentVariables.ContainsKey(ConflictingEnvVars[i]))
                    {
                        psi.EnvironmentVariables.Remove(ConflictingEnvVars[i]);
                    }
                }
                if (envOverrides != null)
                {
                    foreach (KeyValuePair<string, string> kv in envOverrides)
                    {
                        psi.EnvironmentVariables[kv.Key] = kv.Value ?? "";
                    }
                }

                process = new Process();
                process.StartInfo = psi;
                process.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (!string.IsNullOrEmpty(e.Data)) RaiseOutput(e.Data);
                };
                process.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (!string.IsNullOrEmpty(e.Data)) RaiseOutput(e.Data);
                };
                process.Exited += delegate
                {
                    // Drain stderr before classifying a fast registration failure.
                    try { process.WaitForExit(); } catch { }
                    if (Interlocked.Exchange(ref exitNotified, 1) == 0)
                    {
                        Action<int> h = Exited;
                        if (h != null)
                        {
                            try { h(ExitCode); } catch { }
                        }
                    }
                };
                if (!process.Start())
                {
                    throw new InvalidOperationException("Failed to start tunnel connector process.");
                }
                if (job != null)
                {
                    job.Assign(process);
                }
            }

            internal void BeginMonitoring()
            {
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.EnableRaisingEvents = true;
            }

            private void RaiseOutput(string line)
            {
                Action<string> h = OutputLine;
                if (h != null)
                {
                    try { h(line); } catch { }
                }
            }

            public void KillTree()
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill();
                        try { process.WaitForExit(3000); } catch { }
                    }
                }
                catch
                {
                }
            }

            public void Dispose()
            {
                try { process.Dispose(); } catch { }
            }
        }
    }
}
