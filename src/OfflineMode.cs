using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace BasaltLauncher
{
    internal sealed class OfflineModeBlockedException : InvalidOperationException
    {
        internal string Operation { get; private set; }
        internal string Target { get; private set; }

        internal OfflineModeBlockedException(string operation, string target)
            : base(BuildMessage(operation, target))
        {
            Operation = operation ?? "";
            Target = target ?? "";
        }

        private static string BuildMessage(string operation, string target)
        {
            string op = string.IsNullOrWhiteSpace(operation)
                ? UiLanguage.T("联网操作", "network operation")
                : operation.Trim();
            return UiLanguage.T(
                "已开启离线模式，已阻止外部联网（" + op + "）。本机推理、性能监控及已启用的局域网共享不受影响。",
                "Offline mode is enabled; outbound network access is blocked (" + op + "). Local inference, monitoring, and any enabled LAN sharing remain available.");
        }
    }

    internal sealed class OfflineStartupOptions
    {
        internal bool ForceOffline;
        internal bool LaunchedFromBundle;
        internal string AutoImportBundleDir = "";
        internal string ExplicitBundleDir = "";

        internal static OfflineStartupOptions Parse(string[] args, string executablePath)
        {
            var options = new OfflineStartupOptions();
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string arg = (args[i] ?? "").Trim();
                    if (arg.Length == 0) continue;
                    if (string.Equals(arg, "--offline", StringComparison.OrdinalIgnoreCase))
                    {
                        options.ForceOffline = true;
                        continue;
                    }
                    if (arg.StartsWith("--import-bundle=", StringComparison.OrdinalIgnoreCase))
                    {
                        string path = arg.Substring("--import-bundle=".Length).Trim().Trim('"');
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            options.ExplicitBundleDir = NormalizeDir(path);
                            options.AutoImportBundleDir = options.ExplicitBundleDir;
                            options.ForceOffline = true;
                        }
                        continue;
                    }
                    if (string.Equals(arg, "--import-bundle", StringComparison.OrdinalIgnoreCase) &&
                        i + 1 < args.Length)
                    {
                        string next = (args[++i] ?? "").Trim().Trim('"');
                        if (!string.IsNullOrWhiteSpace(next))
                        {
                            options.ExplicitBundleDir = NormalizeDir(next);
                            options.AutoImportBundleDir = options.ExplicitBundleDir;
                            options.ForceOffline = true;
                        }
                        continue;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(options.AutoImportBundleDir) &&
                !string.IsNullOrWhiteSpace(executablePath))
            {
                try
                {
                    string exeDir = Path.GetDirectoryName(Path.GetFullPath(executablePath));
                    if (!string.IsNullOrWhiteSpace(exeDir) &&
                        string.Equals(Path.GetFileName(exeDir.TrimEnd('\\', '/')),
                            "launcher", StringComparison.OrdinalIgnoreCase))
                    {
                        string parent = Path.GetDirectoryName(exeDir.TrimEnd('\\', '/'));
                        if (!string.IsNullOrWhiteSpace(parent) &&
                            File.Exists(Path.Combine(parent, "manifest.json")))
                        {
                            options.LaunchedFromBundle = true;
                            options.ForceOffline = true;
                            options.AutoImportBundleDir = Path.GetFullPath(parent);
                        }
                    }
                }
                catch
                {
                }
            }
            return options;
        }

        private static string NormalizeDir(string path)
        {
            try { return Path.GetFullPath(path); }
            catch { return path; }
        }
    }

    internal static class OfflineMode
    {
        internal const string PrefsKey = "offline_mode";

        private sealed class ActiveTaskEntry
        {
            internal int Id;
            internal string Name;
            internal CancellationTokenSource Cts;
            internal Task Task;
            internal bool PreservePartial;
        }

        private sealed class TaskRegistration : IDisposable
        {
            private readonly int id;
            private int disposed;

            internal TaskRegistration(int id)
            {
                this.id = id;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref disposed, 1) != 0) return;
                lock (Gate)
                {
                    ActiveTasks.Remove(id);
                }
            }
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<int, ActiveTaskEntry> ActiveTasks =
            new Dictionary<int, ActiveTaskEntry>();
        private static int nextTaskId;
        private static volatile bool enabled;
        private static volatile bool forcedByLaunch;
        private static volatile bool initialized;
        private static volatile bool prefsUnreadableFailClosed;
        private static long blockedCount;
        private static long lastWarnTicks;
        private static OfflineStartupOptions startupOptions = new OfflineStartupOptions();

        internal static event Action<bool> ModeChanged;

        // Test seam: invoked whenever an outbound operation is rejected by OfflineMode.
        internal static Action<string, string> OutboundBlockedHookForTests { get; set; }

#if ENABLE_OFFLINE_BUNDLE_BUILDER
        internal const bool OfflineBundleBuilderEnabled = true;
#else
        internal const bool OfflineBundleBuilderEnabled = false;
#endif

        internal static bool IsInitialized
        {
            get { return initialized; }
        }

        internal static bool IsEnabled
        {
            get { return enabled; }
        }

        internal static bool ForcedByLaunch
        {
            get { return forcedByLaunch; }
        }

        internal static bool PrefsFailClosed
        {
            get { return prefsUnreadableFailClosed; }
        }

        internal static OfflineStartupOptions StartupOptions
        {
            get { return startupOptions; }
        }

        internal static long BlockedOutboundCount
        {
            get { return Interlocked.Read(ref blockedCount); }
        }

        internal static int ActiveTaskCount
        {
            get
            {
                lock (Gate)
                {
                    return ActiveTasks.Count;
                }
            }
        }

        internal static void InitializeAtStartup(string[] args, string executablePath = null)
        {
            string exePath = executablePath;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                try { exePath = System.Windows.Forms.Application.ExecutablePath; }
                catch { exePath = ""; }
            }
            OfflineStartupOptions options = OfflineStartupOptions.Parse(args, exePath);
            bool savedOffline = false;
            bool readFailed = false;
            try
            {
                string prefsPath = LauncherStorage.PrefsReadPath;
                if (!string.IsNullOrWhiteSpace(prefsPath) && File.Exists(prefsPath))
                {
                    // Check readability explicitly so a corrupt/locked file fails closed
                    // when an offline entry or offline flag was requested.
                    string[] lines = File.ReadAllLines(prefsPath);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = (lines[i] ?? "").Trim();
                        if (line.StartsWith(PrefsKey + "=", StringComparison.OrdinalIgnoreCase))
                        {
                            string value = line.Substring(PrefsKey.Length + 1).Trim();
                            savedOffline = IsTruthy(value);
                        }
                    }
                }
            }
            catch
            {
                readFailed = true;
            }

            lock (Gate)
            {
                startupOptions = options;
                forcedByLaunch = options.ForceOffline;
                prefsUnreadableFailClosed = readFailed && (options.ForceOffline || HasOfflineMarkerFile(exePath));
                enabled = options.ForceOffline || prefsUnreadableFailClosed;
                initialized = true;
            }

            if (enabled)
            {
                string reason = options.LaunchedFromBundle
                    ? "bundle-launcher"
                    : (options.ForceOffline ? "cli-flag" : (prefsUnreadableFailClosed ? "prefs-fail-closed" : "prefs"));
                try
                {
                    DiagnosticsLog.Info(DiagnosticsArea.Config, "离线模式", "启动初始化",
                        "已启用离线模式（来源：" + reason + "），禁止主动访问外网。");
                }
                catch
                {
                }
            }
        }

        private static bool HasOfflineMarkerFile(string exePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(exePath)) return false;
                string dir = Path.GetDirectoryName(Path.GetFullPath(exePath));
                if (string.IsNullOrWhiteSpace(dir)) return false;
                return File.Exists(Path.Combine(dir, ".offline")) ||
                    File.Exists(Path.Combine(dir, "offline.flag"));
            }
            catch
            {
                return false;
            }
        }

        internal static bool ReadSavedPreference()
        {
            try
            {
                string value = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, PrefsKey);
                return IsTruthy(value);
            }
            catch
            {
                return forcedByLaunch || enabled;
            }
        }

        internal static bool PersistPreference(bool value)
        {
            try
            {
                return LauncherStorage.WriteValue(LauncherStorage.PrefsWritePath, PrefsKey,
                    value ? "1" : "0");
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsLoopbackUri(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return uri.IsLoopback;
        }

        internal static void AssertOutboundAllowed(string operation, string target = null)
        {
            if (!enabled) return;
            Interlocked.Increment(ref blockedCount);
            Action<string, string> hook = OutboundBlockedHookForTests;
            if (hook != null)
            {
                try { hook(operation ?? "", target ?? ""); }
                catch { }
            }
            LogBlockedThrottled(operation, target);
            throw new OfflineModeBlockedException(operation, target);
        }

        private static void LogBlockedThrottled(string operation, string target)
        {
            try
            {
                long now = DateTime.UtcNow.Ticks;
                long prev = Interlocked.Read(ref lastWarnTicks);
                if (prev != 0 && now - prev < TimeSpan.FromSeconds(2).Ticks) return;
                Interlocked.Exchange(ref lastWarnTicks, now);
                DiagnosticsLog.Warn(DiagnosticsArea.Config, "离线模式", "拦截外网请求",
                    "已阻止联网操作：" + (operation ?? "unknown"),
                    string.IsNullOrWhiteSpace(target) ? "" : target);
            }
            catch
            {
            }
        }

        internal static void ApplyChildProcessEnvironment(ProcessStartInfo psi)
        {
            if (psi == null || !enabled) return;
            try
            {
                psi.EnvironmentVariables["UV_OFFLINE"] = "1";
                psi.EnvironmentVariables["UV_NO_INDEX"] = "1";
                psi.EnvironmentVariables["UV_PYTHON_DOWNLOADS"] = "never";
                psi.EnvironmentVariables["UV_NO_CONFIG"] = "1";
                psi.EnvironmentVariables["PIP_NO_INDEX"] = "1";
                psi.EnvironmentVariables["PIP_DISABLE_PIP_VERSION_CHECK"] = "1";
                psi.EnvironmentVariables["HF_HUB_OFFLINE"] = "1";
                psi.EnvironmentVariables["TRANSFORMERS_OFFLINE"] = "1";
                psi.EnvironmentVariables["DO_NOT_TRACK"] = "1";
            }
            catch
            {
            }
        }

        internal static IDisposable RegisterActiveTask(string name, CancellationTokenSource cts,
            Task task = null, bool preservePartial = true)
        {
            int id = Interlocked.Increment(ref nextTaskId);
            lock (Gate)
            {
                ActiveTasks[id] = new ActiveTaskEntry
                {
                    Id = id,
                    Name = name ?? "",
                    Cts = cts,
                    Task = task,
                    PreservePartial = preservePartial
                };
            }
            return new TaskRegistration(id);
        }

        /// <summary>
        /// Immediately blocks new outbound operations, cancels registered active
        /// tasks (preserving resumable .part files), waits for them to settle
        /// up to waitTimeoutMs, optionally persists offline_mode=1, and notifies
        /// subscribers.
        /// </summary>
        internal static async Task<bool> EnterOfflineModeAsync(bool persist, int waitTimeoutMs = 8000)
        {
            bool changed;
            List<ActiveTaskEntry> snapshot;
            lock (Gate)
            {
                changed = !enabled;
                enabled = true;
                snapshot = new List<ActiveTaskEntry>(ActiveTasks.Values);
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                ActiveTaskEntry entry = snapshot[i];
                if (entry.Cts != null)
                {
                    try
                    {
                        if (!entry.Cts.IsCancellationRequested)
                        {
                            entry.Cts.Cancel();
                        }
                    }
                    catch
                    {
                    }
                }
            }

            bool allSettled = true;
            if (snapshot.Count > 0)
            {
                var tasks = new List<Task>();
                for (int i = 0; i < snapshot.Count; i++)
                {
                    if (snapshot[i].Task != null) tasks.Add(snapshot[i].Task);
                }
                if (tasks.Count > 0)
                {
                    try
                    {
                        Task combined = Task.WhenAll(tasks.ToArray());
                        Task timeout = Task.Delay(Math.Max(200, waitTimeoutMs));
                        Task finished = await Task.WhenAny(combined, timeout).ConfigureAwait(false);
                        allSettled = ReferenceEquals(finished, combined);
                    }
                    catch
                    {
                        allSettled = true;
                    }
                }
                else
                {
                    var sw = Stopwatch.StartNew();
                    while (ActiveTaskCount > 0 && sw.ElapsedMilliseconds < waitTimeoutMs)
                    {
                        await Task.Delay(50).ConfigureAwait(false);
                    }
                    allSettled = ActiveTaskCount == 0;
                }
            }

            if (persist) PersistPreference(true);

            try
            {
                DiagnosticsLog.Info(DiagnosticsArea.Config, "离线模式", "切换完成",
                    "已进入离线模式；取消活动联网任务=" + snapshot.Count +
                    "，已收敛=" + (allSettled ? "是" : "否") +
                    "（保留可续传临时文件）。");
            }
            catch
            {
            }

            if (changed) RaiseModeChanged(true);
            return allSettled;
        }

        /// <summary>
        /// Disables outbound blocking without automatically resuming any
        /// paused or cancelled downloads.
        /// </summary>
        internal static void ExitOfflineMode(bool persist)
        {
            bool changed;
            lock (Gate)
            {
                forcedByLaunch = false;
                prefsUnreadableFailClosed = false;
                changed = enabled;
                enabled = false;
            }
            if (persist) PersistPreference(false);
            try
            {
                DiagnosticsLog.Info(DiagnosticsArea.Config, "离线模式", "已关闭",
                    "已退出离线模式；此前暂停的下载不会自动恢复。");
            }
            catch
            {
            }
            if (changed) RaiseModeChanged(false);
        }

        internal static void SetEnabledForTests(bool value, bool forced = false)
        {
            lock (Gate)
            {
                enabled = value;
                forcedByLaunch = forced;
                initialized = true;
            }
        }

        internal static void ResetForTests()
        {
            lock (Gate)
            {
                enabled = false;
                forcedByLaunch = false;
                initialized = false;
                prefsUnreadableFailClosed = false;
                startupOptions = new OfflineStartupOptions();
                ActiveTasks.Clear();
            }
            Interlocked.Exchange(ref blockedCount, 0);
            Interlocked.Exchange(ref lastWarnTicks, 0);
            OutboundBlockedHookForTests = null;
        }

        private static void RaiseModeChanged(bool value)
        {
            Action<bool> handler = ModeChanged;
            if (handler == null) return;
            foreach (Action<bool> subscriber in handler.GetInvocationList())
            {
                try { subscriber(value); }
                catch { }
            }
        }

        private static bool IsTruthy(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string v = value.Trim();
            return v == "1" ||
                string.Equals(v, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(v, "yes", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(v, "on", StringComparison.OrdinalIgnoreCase);
        }

        internal static string DisabledNoticeText()
        {
            return UiLanguage.T(
                "已开启离线模式，已暂停在线检查与下载。",
                "Offline mode is enabled; online checks and downloads are paused.");
        }

        internal static string OfflineVersionStatusText(string currentVersion)
        {
            string ver = string.IsNullOrWhiteSpace(currentVersion) ? "" : currentVersion.Trim();
            if (ver.Length > 0)
            {
                return UiLanguage.T(
                    "已开启离线模式，已暂停在线检查与下载（当前版本 " + ver + "）",
                    "Offline mode enabled; online checks paused (current " + ver + ")");
            }
            return DisabledNoticeText();
        }
    }
}
