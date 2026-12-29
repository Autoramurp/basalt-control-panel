using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace BasaltLauncher
{
    internal enum DownloadSlowState
    {
        Unknown,
        Measuring,
        Normal,
        Slow
    }

    /// <summary>
    /// Shared speed sample used by every download entry point (environment,
    /// model library, engine update and console update). A reminder is only
    /// raised after the current task has been downloading slowly for several
    /// seconds; a short dip, a pause, verification or unpacking never raises
    /// it. The reminder is withdrawn as soon as the speed recovers.
    /// </summary>
    internal sealed class DownloadSpeedMonitor
    {
        internal const double SlowBytesPerSecond = 200 * 1024;
        internal const double RecoverBytesPerSecond = 340 * 1024;
        private const double WindowSeconds = 10;
        private const double MinimumSeconds = 6;
        private const double SampleIntervalMs = 250;

        private readonly Queue<Sample> samples = new Queue<Sample>();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long baseline = -1;
        private long lastMs;
        private bool slowLatched;
        private bool paused;

        internal double BytesPerSecond { get; private set; }
        internal double ObservedSeconds { get; private set; }
        internal string SourceName { get; set; }

        internal void Reset(long startBytes)
        {
            lock (samples)
            {
                samples.Clear();
                clock.Restart();
                baseline = Math.Max(0, startBytes);
                lastMs = 0;
                BytesPerSecond = 0;
                ObservedSeconds = 0;
                slowLatched = false;
                paused = false;
            }
        }

        internal void Pause()
        {
            lock (samples)
            {
                paused = true;
                samples.Clear();
                baseline = -1;
                BytesPerSecond = 0;
                ObservedSeconds = 0;
                lastMs = clock.ElapsedMilliseconds;
            }
        }

        internal void Resume(long currentBytes)
        {
            lock (samples)
            {
                paused = false;
                samples.Clear();
                baseline = Math.Max(0, currentBytes);
                BytesPerSecond = 0;
                ObservedSeconds = 0;
                lastMs = clock.ElapsedMilliseconds;
            }
        }

        internal void Report(long bytesReceived)
        {
            lock (samples)
            {
                if (paused) return;
                long now = clock.ElapsedMilliseconds;
                if (baseline < 0)
                {
                    baseline = Math.Max(0, bytesReceived);
                    lastMs = now;
                    samples.Enqueue(new Sample(now, baseline));
                    return;
                }
                if (now - lastMs < SampleIntervalMs) return;
                lastMs = now;
                samples.Enqueue(new Sample(now, bytesReceived));
                while (samples.Count > 2)
                {
                    Sample oldest = samples.Peek();
                    if (now - oldest.Milliseconds > WindowSeconds * 1000) samples.Dequeue();
                    else break;
                }
                Sample first = samples.Peek();
                double seconds = (now - first.Milliseconds) / 1000.0;
                if (seconds <= 0.05) return;
                ObservedSeconds = seconds;
                BytesPerSecond = Math.Max(0, (bytesReceived - first.Bytes) / seconds);
            }
        }

        internal DownloadSlowState Evaluate(bool downloading, bool hasByteProgress)
        {
            lock (samples)
            {
                if (!downloading || paused || !hasByteProgress) return DownloadSlowState.Unknown;
                if (ObservedSeconds < MinimumSeconds) return DownloadSlowState.Measuring;
                if (slowLatched)
                {
                    if (BytesPerSecond >= RecoverBytesPerSecond)
                    {
                        slowLatched = false;
                        return DownloadSlowState.Normal;
                    }
                    return DownloadSlowState.Slow;
                }
                if (BytesPerSecond < SlowBytesPerSecond)
                {
                    slowLatched = true;
                    return DownloadSlowState.Slow;
                }
                return DownloadSlowState.Normal;
            }
        }

        private struct Sample
        {
            internal readonly long Milliseconds;
            internal readonly long Bytes;

            internal Sample(long milliseconds, long bytes)
            {
                Milliseconds = milliseconds;
                Bytes = bytes;
            }
        }
    }

    internal sealed class DownloadEndpoint
    {
        internal string Name;
        internal string Url;
        internal bool Mirror;

        internal DownloadEndpoint(string name, string url, bool mirror)
        {
            Name = name;
            Url = url;
            Mirror = mirror;
        }
    }

    /// <summary>
    /// Verified domestic mirrors are preferred; the official host stays
    /// available as a fallback and as an explicit user choice. A mirror is
    /// only accepted when the downloaded file matches the same hash as the
    /// official one, so a stale or partial mirror copy can never be installed.
    /// </summary>
    internal static class DownloadMirrors
    {
        internal const string TunaPypiIndex = "https://mirrors.tuna.tsinghua.edu.cn/pypi/web/simple";
        internal const string UstcPypiIndex = "https://mirrors.ustc.edu.cn/pypi/simple";
        internal const string AliyunPypiIndex = "https://mirrors.aliyun.com/pypi/simple";
        internal const string TencentPypiIndex = "https://mirrors.cloud.tencent.com/pypi/simple";
        internal const string HuaweiPypiIndex = "https://repo.huaweicloud.com/repository/pypi/simple";
        internal const string NvidiaPypiIndex = "https://pypi.nvidia.com";
        internal const string OfficialPypiIndex = "https://pypi.org/simple";
        internal const string HfMirror = "https://hf-mirror.com/";
        internal const string HfOfficial = "https://huggingface.co/";
        internal const string ModelScope = "https://modelscope.cn/models/";
        internal const string PythonStandaloneMirror =
            "https://registry.npmmirror.com/-/binary/python-build-standalone/";

        private const string PrefsKey = "download_source";

        // Test seam: production leaves this null so real model downloads use
        // the fixed source order above.
        internal static Func<ModelCatalogEntry, string, List<DownloadEndpoint>> ModelEndpointOverride;

        private static bool? preferOfficial;

        internal static bool PreferOfficial
        {
            get
            {
                if (!preferOfficial.HasValue) preferOfficial = LoadPreference();
                return preferOfficial.Value;
            }
            set
            {
                preferOfficial = value;
                SavePreference(value);
            }
        }

        internal static void UseAutomatic()
        {
            preferOfficial = false;
            SavePreference(false);
        }

        private static bool LoadPreference()
        {
            try
            {
                string value = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, PrefsKey);
                return string.Equals(value, "official", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static void SavePreference(bool official)
        {
            try
            {
                LauncherStorage.WriteValue(LauncherStorage.PrefsWritePath, PrefsKey,
                    official ? "official" : "auto");
            }
            catch
            {
            }
        }

        internal static List<DownloadEndpoint> PypiIndexes()
        {
            var list = new List<DownloadEndpoint>();
            if (!PreferOfficial)
            {
                list.Add(new DownloadEndpoint("清华 PyPI 镜像", TunaPypiIndex, true));
                list.Add(new DownloadEndpoint("中科大 PyPI 镜像", UstcPypiIndex, true));
            }
            list.Add(new DownloadEndpoint("PyPI 源", OfficialPypiIndex, false));
            return list;
        }

        /// <summary>
        /// CUDA wheels are large. USTC currently serves the NVIDIA Windows
        /// wheels reliably; TUNA may reject the same wheel with HTTP 403, so
        /// it is intentionally not used here. Aliyun, Tencent Cloud, Huawei
        /// Cloud and NVIDIA's own index were checked against the exact
        /// 13.0.96 / 13.0.2.14 Windows wheels and expose the same SHA-256.
        /// </summary>
        internal static List<DownloadEndpoint> CudaPypiIndexes()
        {
            var list = new List<DownloadEndpoint>();
            if (!PreferOfficial)
            {
                list.Add(new DownloadEndpoint("中科大 PyPI 镜像", UstcPypiIndex, true));
                list.Add(new DownloadEndpoint("阿里云 PyPI 镜像", AliyunPypiIndex, true));
                list.Add(new DownloadEndpoint("腾讯云 PyPI 镜像", TencentPypiIndex, true));
                list.Add(new DownloadEndpoint("华为云 PyPI 镜像", HuaweiPypiIndex, true));
                list.Add(new DownloadEndpoint("NVIDIA 索引", NvidiaPypiIndex, false));
            }
            list.Add(new DownloadEndpoint("PyPI 源", OfficialPypiIndex, false));
            return list;
        }

        internal static List<DownloadEndpoint> UvWheel(string mirrorRelativePath,
            string officialUrl)
        {
            var list = new List<DownloadEndpoint>();
            if (!PreferOfficial)
            {
                list.Add(new DownloadEndpoint("清华 PyPI 镜像",
                    "https://mirrors.tuna.tsinghua.edu.cn/pypi/web/" + mirrorRelativePath, true));
            }
            list.Add(new DownloadEndpoint("PyPI 源", officialUrl, false));
            return list;
        }

        internal static List<DownloadEndpoint> Model(ModelCatalogEntry entry)
        {
            return Model(entry, entry.FileName);
        }

        internal static List<DownloadEndpoint> Model(ModelCatalogEntry entry, string fileName)
        {
            if (ModelEndpointOverride != null)
            {
                return ModelEndpointOverride(entry, fileName);
            }
            var list = new List<DownloadEndpoint>();
            string relative = entry.Repository + "/resolve/" + entry.Revision + "/" + fileName;
            if (!PreferOfficial)
            {
                if (entry.ModelScopeMaster)
                {
                    list.Add(new DownloadEndpoint("魔搭模型镜像",
                        ModelScope + entry.Repository + "/resolve/master/" + fileName, true));
                }
                list.Add(new DownloadEndpoint("国内模型镜像", HfMirror + relative, true));
            }
            list.Add(new DownloadEndpoint("Hugging Face", HfOfficial + relative, false));
            return list;
        }

        internal const string VcRedistPrimary =
            "https://aka.ms/vs/17/release/vc_redist.x64.exe";
        internal const string VcRedistFallback =
            "https://aka.ms/vc14/vc_redist.x64.exe";
        internal const string VcRedistPrimaryArm64 =
            "https://aka.ms/vs/17/release/vc_redist.arm64.exe";
        internal const string VcRedistFallbackArm64 =
            "https://aka.ms/vc14/vc_redist.arm64.exe";

        /// <summary>
        /// Both entries are Microsoft-owned aka.ms links. There is no verified
        /// domestic HTTP mirror for the signed VC++ redistributable; third-party
        /// repacks are intentionally not used here.
        /// </summary>
        internal static List<DownloadEndpoint> VcRedist()
        {
            return VcRedist(RuntimeEnvironment.TargetArchitecture);
        }

        internal static List<DownloadEndpoint> VcRedist(WindowsArchitectureKind architecture)
        {
            bool arm64 = architecture == WindowsArchitectureKind.Arm64;
            return new List<DownloadEndpoint>
            {
                new DownloadEndpoint("Microsoft VC++",
                    arm64 ? VcRedistPrimaryArm64 : VcRedistPrimary, false),
                new DownloadEndpoint("Microsoft 备用",
                    arm64 ? VcRedistFallbackArm64 : VcRedistFallback, false)
            };
        }

        /// <summary>
        /// Engine and console update packages still come from the official
        /// GitHub release. No domestic mirror has been verified to serve the
        /// exact release asset, so none is offered as a silent substitute.
        /// </summary>
        internal static List<DownloadEndpoint> GitHub(string url, string label)
        {
            return SingleEndpoint(url, string.IsNullOrWhiteSpace(label) ? "GitHub" : label);
        }

        internal static List<DownloadEndpoint> SingleEndpoint(string url, string label)
        {
            return new List<DownloadEndpoint>
            {
                new DownloadEndpoint(string.IsNullOrWhiteSpace(label) ? "原始源" : label, url, false)
            };
        }

        internal static string Describe(IList<DownloadEndpoint> endpoints)
        {
            if (endpoints == null || endpoints.Count == 0) return "";
            return endpoints[0].Name;
        }
    }

    internal sealed class DownloadTick
    {
        internal long Received;
        internal long Total;
        internal double BytesPerSecond;
        internal DownloadSlowState Slow;
        internal string SourceName = "";
        internal bool SourceSwitched;
    }

    internal sealed class DownloadOutcome
    {
        internal string Path = "";
        internal string SourceName = "";
        internal bool Mirror;
        internal string SwitchedReason = "";
        internal long Bytes;
        internal readonly List<string> Attempts = new List<string>();
    }

    internal sealed class DownloadFailedException : Exception
    {
        internal readonly List<string> Attempts;
        internal readonly string Domain;
        internal readonly int HttpStatus;
        internal readonly bool AnyMirrorAttempted;

        internal DownloadFailedException(string message, List<string> attempts, Exception inner,
            string domain, int httpStatus)
            : base(message, inner)
        {
            Attempts = attempts ?? new List<string>();
            Domain = domain ?? "";
            HttpStatus = httpStatus;
            AnyMirrorAttempted = false;
            for (int i = 0; i < Attempts.Count; i++)
            {
                if (Attempts[i].IndexOf("镜像", StringComparison.Ordinal) >= 0)
                {
                    AnyMirrorAttempted = true;
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Shared transient-network policy for downloads and the metadata requests
    /// that precede them: a timeout or dropped connection is attempted up to
    /// MaxAttempts times in total before the caller reports failure. Ordinary
    /// HTTP errors (404/403/...), integrity failures and disk errors never
    /// trigger retries.
    /// </summary>
    internal static class DownloadRetry
    {
        internal const int MaxAttempts = 5;
        internal static int RetryDelayMs = 600;

        internal static bool IsTransient(Exception error)
        {
            if (error == null) return false;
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
            if (error is TimeoutException || error is EndOfStreamException) return true;
            if (error is IOException)
            {
                int hr = ((IOException)error).HResult & 0xFFFF;
                string text = error.Message ?? "";
                // Disk problems must be reported, not retried as if the link dropped.
                if (hr == 0x27 || hr == 0x70 || hr == 0x20 || hr == 0x21 ||
                    text.IndexOf("空间不足", StringComparison.Ordinal) >= 0 ||
                    text.IndexOf("disk full", StringComparison.OrdinalIgnoreCase) >= 0)
                    return false;
                return true;
            }
            return false;
        }

        internal static T Run<T>(Func<T> attempt, CancellationToken cancel)
        {
            Exception last = null;
            for (int index = 1; index <= MaxAttempts; index++)
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    return attempt();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!IsTransient(ex) || index >= MaxAttempts) throw;
                    last = ex;
                    DiagnosticsLog.Info(DiagnosticsArea.Download, "网络重试", "连接失败",
                        "第 " + index + " / " + MaxAttempts + " 次尝试失败（" +
                        FileDownloader.ShortReason(ex) + "），准备重连");
                    if (cancel.CanBeCanceled &&
                        cancel.WaitHandle.WaitOne(RetryDelayMs * index))
                    {
                        cancel.ThrowIfCancellationRequested();
                    }
                }
            }
            throw last ?? new IOException("下载重试失败。");
        }
    }

    /// <summary>
    /// Resumable HTTP file download with mirror fallback and hash
    /// verification. Each candidate is attempted up to
    /// DownloadRetry.MaxAttempts times on timeout or a dropped connection;
    /// other failures fall through to the next source immediately.
    /// </summary>
    internal static class FileDownloader
    {
        internal static DownloadOutcome Download(
            IList<DownloadEndpoint> endpoints,
            string targetPath,
            string expectedSha256,
            long expectedLength,
            CancellationToken cancel,
            Action<DownloadTick> tick)
        {
            return Download(endpoints, targetPath, expectedSha256, expectedLength, cancel, tick,
                null);
        }

        internal static DownloadOutcome Download(
            IList<DownloadEndpoint> endpoints,
            string targetPath,
            string expectedSha256,
            long expectedLength,
            CancellationToken cancel,
            Action<DownloadTick> tick,
            Func<string, bool> validate)
        {
            OfflineMode.AssertOutboundAllowed("文件下载",
                endpoints != null && endpoints.Count > 0 ? endpoints[0].Url : targetPath);
            if (endpoints == null || endpoints.Count == 0)
            {
                throw new InvalidOperationException("没有可用的下载来源。");
            }
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                throw new ArgumentException("下载目标路径为空。", "targetPath");
            }

            string folder = Path.GetDirectoryName(Path.GetFullPath(targetPath));
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            string partial = targetPath + ".part";
            string meta = targetPath + ".part.meta";

            var attempts = new List<string>();
            Exception lastError = null;
            string lastDomain = "";
            int lastStatus = 0;
            bool switched = false;
            string switchReason = "";

            for (int index = 0; index < endpoints.Count; index++)
            {
                cancel.ThrowIfCancellationRequested();
                DownloadEndpoint endpoint = endpoints[index];
                if (index > 0 && !switched)
                {
                    switched = true;
                    switchReason = endpoint.Mirror
                        ? "前一个来源未完成，正在切换到" + endpoint.Name
                        : "正在切换到" + endpoint.Name + "（原始源）";
                }
                for (int attempt = 1; attempt <= DownloadRetry.MaxAttempts; attempt++)
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        DownloadOutcome outcome = DownloadOne(endpoint, targetPath, partial, meta,
                            expectedSha256, expectedLength, cancel, tick, attempts);
                        if (validate != null && !validate(outcome.Path))
                        {
                            DeleteQuiet(outcome.Path);
                            throw new InvalidDataException("下载文件未通过完整性或签名校验。");
                        }
                        outcome.Attempts.AddRange(attempts);
                        outcome.SwitchedReason = switched ? switchReason : "";
                        return outcome;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (IsDiskFull(ex)) throw;
                        if (DownloadRetry.IsTransient(ex) && attempt < DownloadRetry.MaxAttempts)
                        {
                            DiagnosticsLog.Info(DiagnosticsArea.Download, "下载重试", endpoint.Name,
                                "第 " + attempt + " / " + DownloadRetry.MaxAttempts +
                                " 次尝试失败（" + ShortReason(ex) + "），准备重连");
                            if (cancel.CanBeCanceled &&
                                cancel.WaitHandle.WaitOne(DownloadRetry.RetryDelayMs * attempt))
                            {
                                cancel.ThrowIfCancellationRequested();
                            }
                            continue;
                        }
                        lastError = ex;
                        var web = ex as WebException;
                        if (web != null && web.Response is HttpWebResponse)
                        {
                            lastStatus = (int)((HttpWebResponse)web.Response).StatusCode;
                        }
                        lastDomain = HostOf(endpoint.Url);
                        string reason = ShortReason(ex);
                        if (attempt > 1) reason += "（已尝试 " + attempt + " 次）";
                        attempts.Add(endpoint.Name + ": " + reason);
                        break;
                    }
                }
            }

            var message = new StringBuilder("所有下载来源都未完成。");
            for (int i = 0; i < attempts.Count; i++)
            {
                message.Append(" ").Append(attempts[i]).Append('；');
            }
            throw new DownloadFailedException(message.ToString(), attempts, lastError, lastDomain,
                lastStatus);
        }

        // .NET Framework does not follow HTTP 308. Reapply Range on every hop,
        // including a mirror redirect to the hub and its signed CDN URL.
        private static HttpWebResponse OpenDownload(string url, long offset, CancellationToken cancel,
            out HttpWebRequest request)
        {
            Uri current = new Uri(url);
            OfflineMode.AssertOutboundAllowed("文件下载", url);
            for (int hop = 0; hop <= 10; hop++)
            {
                cancel.ThrowIfCancellationRequested();
                request = (HttpWebRequest)WebRequest.Create(current);
                request.UserAgent = "Basalt-Control-Panel/" + LauncherUpdateChecker.CurrentVersion;
                request.AllowAutoRedirect = false;
                request.UseDefaultCredentials = false;
                request.Credentials = null;
                request.Timeout = 15000;
                request.ReadWriteTimeout = 20000;
                if (offset > 0) request.AddRange(offset);
                HttpWebResponse response;
                try
                {
                    using (cancel.Register(request.Abort))
                        response = (HttpWebResponse)request.GetResponse();
                }
                catch (WebException ex)
                {
                    var redirect = ex.Response as HttpWebResponse;
                    if (redirect == null || (int)redirect.StatusCode != 308)
                    {
                        if (redirect != null) redirect.Close();
                        throw;
                    }
                    response = redirect;
                }
                int status = (int)response.StatusCode;
                if (status == 200 || status == 206) return response;
                using (response)
                {
                    string location = response.Headers["Location"];
                    Uri next;
                    if ((status != 301 && status != 302 && status != 303 && status != 307 && status != 308) ||
                        string.IsNullOrWhiteSpace(location) || !Uri.TryCreate(current, location, out next) ||
                        (next.Scheme != Uri.UriSchemeHttps &&
                            !(current.Scheme == Uri.UriSchemeHttp && next.Scheme == Uri.UriSchemeHttp)) ||
                        !string.IsNullOrEmpty(next.UserInfo))
                        throw new InvalidDataException("下载跳转无效（HTTP " + status + "）。");
                    current = next;
                }
            }
            throw new InvalidDataException("下载跳转次数过多。");
        }

        private static DownloadOutcome DownloadOne(DownloadEndpoint endpoint, string targetPath,
            string partial, string meta, string expectedSha256, long expectedLength,
            CancellationToken cancel, Action<DownloadTick> tick, List<string> attempts)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            long offset = PreparePartial(partial, meta, expectedSha256, expectedLength);
            if (offset > expectedLength && expectedLength > 0)
            {
                QuarantinePartial(partial, meta);
                offset = 0;
            }
            bool verifyHash = !string.IsNullOrWhiteSpace(expectedSha256);
            bool complete = expectedLength > 0 && offset == expectedLength;
            if (complete && verifyHash)
            {
                if (!string.Equals(RuntimeEnvironment.Hash(partial), expectedSha256,
                    StringComparison.OrdinalIgnoreCase))
                {
                    QuarantinePartial(partial, meta);
                    offset = 0;
                    complete = false;
                }
            }

            if (!complete)
            {
                HttpWebRequest request;
                using (var response = OpenDownload(endpoint.Url, offset, cancel, out request))
                using (cancel.Register(request.Abort))
                {
                    string host = response.ResponseUri.Host;
                    if (endpoint.Mirror && endpoint.Url.StartsWith(DownloadMirrors.HfMirror, StringComparison.OrdinalIgnoreCase) &&
                        (host == "huggingface.co" || host.EndsWith(".huggingface.co", StringComparison.OrdinalIgnoreCase) ||
                         host == "hf.co" || host.EndsWith(".hf.co", StringComparison.OrdinalIgnoreCase)))
                    {
                        endpoint = new DownloadEndpoint("Hugging Face CDN", endpoint.Url, false);
                    }
                    if (response.StatusCode == HttpStatusCode.PartialContent)
                    {
                        long start, end, total;
                        string range = response.Headers["Content-Range"] ?? "";
                        if (!TryParseContentRange(range, out start, out end, out total) ||
                            start != offset || end < start || total <= 0 || end >= total ||
                            (expectedLength > 0 && total != expectedLength) ||
                            (response.ContentLength >= 0 && response.ContentLength != end - start + 1))
                        {
                            QuarantinePartial(partial, meta);
                            throw new InvalidDataException("服务器返回了不一致的续传位置。");
                        }
                    }
                    else
                    {
                        offset = 0;
                    }

                    if (expectedLength > 0 && response.ContentLength >= 0 &&
                        response.ContentLength != expectedLength - offset)
                        throw new InvalidDataException("下载源返回的文件长度与预期不符。");
                    long total2 = expectedLength > 0 ? expectedLength : response.ContentLength + offset;
                    if (offset == 0)
                    {
                        WriteMeta(meta, expectedSha256, expectedLength);
                    }
                    using (var input = response.GetResponseStream())
                    using (var output = new FileStream(partial, offset == 0 ? FileMode.Create : FileMode.Append,
                               FileAccess.Write, FileShare.Read))
                    using (var hasher = verifyHash ? System.Security.Cryptography.SHA256.Create() : null)
                    {
                        if (hasher != null && offset > 0)
                        {
                            long remaining = offset;
                            using (var existing = new FileStream(partial, FileMode.Open, FileAccess.Read,
                                FileShare.ReadWrite))
                            {
                                var prefix = new byte[256 * 1024];
                                while (remaining > 0)
                                {
                                    int got = existing.Read(prefix, 0,
                                        (int)Math.Min(prefix.Length, remaining));
                                    if (got <= 0)
                                    {
                                        QuarantinePartial(partial, meta);
                                        throw new InvalidDataException("续传临时文件长度发生变化。");
                                    }
                                    hasher.TransformBlock(prefix, 0, got, null, 0);
                                    remaining -= got;
                                }
                            }
                        }
                        var buffer = new byte[256 * 1024];
                        long received = offset;
                        int lastPercent = -1;
                        var clock = Stopwatch.StartNew();
                        long lastReport = -1;
                        if (tick != null)
                        {
                            tick(new DownloadTick
                            {
                                Received = received,
                                Total = total2,
                                SourceName = endpoint.Name
                            });
                        }
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancel.ThrowIfCancellationRequested();
                            output.Write(buffer, 0, read);
                            if (hasher != null) hasher.TransformBlock(buffer, 0, read, null, 0);
                            received += read;
                            if (expectedLength > 0 && received > expectedLength)
                            {
                                throw new InvalidDataException("下载长度超过预期。");
                            }
                            long now = clock.ElapsedMilliseconds;
                            int percent = total2 > 0 ? (int)(received * 100 / total2) : -1;
                            if (tick != null && (percent != lastPercent || now - lastReport >= 400))
                            {
                                lastPercent = percent;
                                lastReport = now;
                                tick(new DownloadTick
                                {
                                    Received = received,
                                    Total = total2,
                                    SourceName = endpoint.Name
                                });
                            }
                        }
                        if (hasher != null)
                        {
                            hasher.TransformFinalBlock(buffer, 0, 0);
                            string actual = ToHex(hasher.Hash);
                            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                            {
                                // Dispose output before quarantining the partial.
                                output.Close();
                                QuarantinePartial(partial, meta);
                                throw new InvalidDataException("下载文件校验不通过（SHA-256 不一致）。");
                            }
                        }
                    }
                }
            }

            long length = new FileInfo(partial).Length;
            if (expectedLength > 0 && length != expectedLength)
            {
                throw new EndOfStreamException("下载的文件长度不一致。");
            }

            cancel.ThrowIfCancellationRequested();
            if (File.Exists(targetPath)) File.Delete(targetPath);
            File.Move(partial, targetPath);
            DeleteQuiet(meta);
            return new DownloadOutcome
            {
                Path = targetPath,
                SourceName = endpoint.Name,
                Mirror = endpoint.Mirror,
                Bytes = length
            };
        }

        private static string ToHex(byte[] bytes)
        {
            var builder = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++) builder.Append(bytes[i].ToString("x2"));
            return builder.ToString();
        }

        private static void QuarantinePartial(string partial, string meta)
        {
            try
            {
                if (File.Exists(partial))
                {
                    string rejected = partial + ".rejected-" + Guid.NewGuid().ToString("N");
                    File.Move(partial, rejected);
                }
            }
            catch
            {
                DeleteQuiet(partial);
            }
            DeleteQuiet(meta);
        }

        internal static bool IsDiskFull(Exception error)
        {
            for (Exception current = error; current != null; current = current.InnerException)
            {
                int code = current.HResult;
                if (code == unchecked((int)0x80070070) || code == unchecked((int)0x80070027) ||
                    code == unchecked((int)0x8007006F))
                {
                    return true;
                }
                string message = current.Message ?? "";
                if (message.IndexOf("磁盘空间不足", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("not enough space", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    message.IndexOf("disk full", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        internal static long PreparePartial(string partial, string meta, string expectedSha256,
            long expectedLength, bool clean = true)
        {
            try
            {
                if (!File.Exists(partial)) return 0;
                if (!File.Exists(meta))
                {
                    if (clean) DeleteQuiet(partial);
                    return 0;
                }
                string[] lines = File.ReadAllLines(meta);
                string sha = "";
                long length = -1;
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i] ?? "";
                    int split = line.IndexOf('=');
                    if (split <= 0) continue;
                    string key = line.Substring(0, split).Trim();
                    string value = line.Substring(split + 1).Trim();
                    if (string.Equals(key, "sha256", StringComparison.OrdinalIgnoreCase)) sha = value;
                    else if (string.Equals(key, "length", StringComparison.OrdinalIgnoreCase))
                        long.TryParse(value, out length);
                }
                if (!string.Equals(sha, expectedSha256 ?? "", StringComparison.OrdinalIgnoreCase) ||
                    (expectedLength > 0 && length != expectedLength))
                {
                    if (clean) DeleteQuiet(partial);
                    if (clean) DeleteQuiet(meta);
                    return 0;
                }
                return new FileInfo(partial).Length;
            }
            catch
            {
                return 0;
            }
        }

        private static void WriteMeta(string meta, string expectedSha256, long expectedLength)
        {
            try
            {
                File.WriteAllText(meta, "sha256=" + (expectedSha256 ?? "") + Environment.NewLine +
                    "length=" + expectedLength + Environment.NewLine, new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        private static void DeleteQuiet(string path)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }

        internal static bool TryParseContentRange(string value, out long start, out long end,
            out long total)
        {
            start = end = total = -1;
            if (string.IsNullOrWhiteSpace(value)) return false;
            string text = value.Trim();
            if (!text.StartsWith("bytes ", StringComparison.OrdinalIgnoreCase)) return false;
            text = text.Substring(6).Trim();
            int dash = text.IndexOf('-');
            int slash = text.IndexOf('/');
            if (dash <= 0 || slash <= dash) return false;
            return long.TryParse(text.Substring(0, dash), out start) &&
                long.TryParse(text.Substring(dash + 1, slash - dash - 1), out end) &&
                long.TryParse(text.Substring(slash + 1), out total);
        }

        internal static string HostOf(string url)
        {
            try
            {
                return new Uri(url).Host;
            }
            catch
            {
                return "";
            }
        }

        internal static string ShortReason(Exception error)
        {
            if (error == null) return "未知错误";
            var web = error as WebException;
            if (web != null)
            {
                if (web.Status == WebExceptionStatus.Timeout) return "连接超时";
                if (web.Status == WebExceptionStatus.NameResolutionFailure ||
                    web.Status == WebExceptionStatus.ProxyNameResolutionFailure)
                    return "域名无法解析";
                if (web.Status == WebExceptionStatus.TrustFailure ||
                    web.Status == WebExceptionStatus.SecureChannelFailure)
                    return "证书验证失败";
                var response = web.Response as HttpWebResponse;
                if (response != null)
                {
                    int status = (int)response.StatusCode;
                    if (status == 407) return "代理认证失败";
                    if (status == 403) return "请求被拒绝（HTTP 403）";
                    if (status == 429) return "请求被限流（HTTP 429）";
                    if (status == 404) return "镜像暂无此文件（HTTP 404）";
                    if (status >= 500) return "服务器错误（HTTP " + status + "）";
                    return "HTTP " + status;
                }
                return "网络连接失败";
            }
            if (error is EndOfStreamException) return "下载中断";
            if (error is InvalidDataException) return error.Message;
            if (error is IOException) return "读写失败";
            return error.Message;
        }
    }
}
