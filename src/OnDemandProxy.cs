using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BasaltLauncher
{
    internal sealed class OnDemandWakeResult
    {
        internal bool Ready { get; set; }
        internal int UpstreamPort { get; set; }
        internal string ErrorMessage { get; set; }
        internal bool Cancelled { get; set; }
    }

    internal sealed class OnDemandWakeStatus
    {
        internal string State { get; set; }
        internal int Progress { get; set; }
        internal string Stage { get; set; }
        internal string Model { get; set; }
        internal string Error { get; set; }
        internal bool English { get; set; }
    }

    /// <summary>
    /// Transparent HTTP/SSE/WebSocket proxy that owns the public Basalt port
    /// while on-demand sleep/auto-wake mode is enabled. When the engine is
    /// asleep to release VRAM and RAM, incoming browser or API requests wake
    /// the engine (singleflight), then forward seamlessly to the internal
    /// loopback engine port.
    /// </summary>
    internal sealed class OnDemandProxy : IDisposable
    {
        internal const int InternalPortStart = 18181;
        internal const int InternalPortEnd = 18240;
        internal const string WakeStatusPath = "/_basalt_console/wake-status";

        private const int HeaderLimit = 65536;
        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly byte[] HeaderTerminator = { 13, 10, 13, 10 };

        private readonly TcpListener listener;
        private readonly Func<int> upstreamPortProvider;
        private readonly Func<Task<OnDemandWakeResult>> wakeHandler;
        private readonly Func<OnDemandWakeStatus> statusProvider;
        private readonly Func<string> lanApiKeyProvider;
        private readonly Action onActivity;

        private readonly object sync = new object();
        private readonly HashSet<TcpClient> sockets = new HashSet<TcpClient>();
        private readonly object wakeSync = new object();
        private Task<OnDemandWakeResult> activeWakeTask;
        private DateTime wakeCooldownUntilUtc = DateTime.MinValue;
        private string wakeCooldownError = "";
        private volatile bool stopped;
        private int activeConnections;
        private long lastActivityTicks;
        private long totalWakeRequests;
        private long totalForwardedRequests;
        internal int WakeFailureCooldownSeconds = 5;

        internal int ListenPort { get; private set; }
        internal bool ListenAnyAddress { get; private set; }
        internal bool IsRunning { get { return !stopped; } }
        internal int ActiveConnections { get { return Volatile.Read(ref activeConnections); } }
        internal long TotalWakeRequests { get { return Interlocked.Read(ref totalWakeRequests); } }
        internal long TotalForwardedRequests { get { return Interlocked.Read(ref totalForwardedRequests); } }

        internal DateTime LastActivityUtc
        {
            get
            {
                long ticks = Interlocked.Read(ref lastActivityTicks);
                return ticks <= 0 ? DateTime.MinValue : new DateTime(ticks, DateTimeKind.Utc);
            }
        }

        internal OnDemandProxy(
            int listenPort,
            bool listenAnyAddress,
            Func<int> upstreamPortProvider,
            Func<Task<OnDemandWakeResult>> wakeHandler,
            Func<OnDemandWakeStatus> statusProvider = null,
            Func<string> lanApiKeyProvider = null,
            Action onActivity = null)
        {
            if (listenPort < 0 || listenPort > 65535)
                throw new ArgumentOutOfRangeException("listenPort");
            if (upstreamPortProvider == null)
                throw new ArgumentNullException("upstreamPortProvider");
            if (wakeHandler == null)
                throw new ArgumentNullException("wakeHandler");

            this.upstreamPortProvider = upstreamPortProvider;
            this.wakeHandler = wakeHandler;
            this.statusProvider = statusProvider;
            this.lanApiKeyProvider = lanApiKeyProvider;
            this.onActivity = onActivity;
            ListenAnyAddress = listenAnyAddress;

            IPAddress bindAddr = listenAnyAddress ? IPAddress.Any : IPAddress.Loopback;
            listener = new TcpListener(bindAddr, listenPort);
            listener.ExclusiveAddressUse = true;
            listener.Start(64);
            ListenPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task.Run(new Func<Task>(AcceptLoopAsync));
        }

        internal static int FindFreeInternalPort(int preferred = 0)
        {
            if (preferred >= InternalPortStart && preferred <= InternalPortEnd &&
                ServerEndpoint.IsFree(preferred))
            {
                return preferred;
            }
            for (int candidate = InternalPortStart; candidate <= InternalPortEnd; candidate++)
            {
                if (candidate == preferred) continue;
                if (ServerEndpoint.IsFree(candidate)) return candidate;
            }
            // Fallback to an ephemeral loopback port if the dedicated range is full.
            TcpListener probe = null;
            try
            {
                probe = new TcpListener(IPAddress.Loopback, 0);
                probe.ExclusiveAddressUse = true;
                probe.Start();
                return ((IPEndPoint)probe.LocalEndpoint).Port;
            }
            catch
            {
                return 0;
            }
            finally
            {
                if (probe != null)
                {
                    try { probe.Stop(); } catch { }
                }
            }
        }

        private void TouchActivity()
        {
            Interlocked.Exchange(ref lastActivityTicks, DateTime.UtcNow.Ticks);
            Action cb = onActivity;
            if (cb != null)
            {
                try { cb(); } catch { }
            }
        }

        private async Task AcceptLoopAsync()
        {
            while (!stopped)
            {
                TcpClient client = null;
                try
                {
                    client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch
                {
                    client = null;
                }
                if (client == null)
                {
                    if (stopped) break;
                    await Task.Delay(50).ConfigureAwait(false);
                    continue;
                }
                try { client.NoDelay = true; } catch { }
                Track(client);
                Task ignored = Task.Run(delegate { return HandleAsync(client); });
            }
        }

        private void Track(TcpClient client)
        {
            bool closeNow = false;
            lock (sync)
            {
                if (stopped) closeNow = true;
                else sockets.Add(client);
            }
            if (closeNow) SafeClose(client);
        }

        private void Untrack(TcpClient client)
        {
            if (client == null) return;
            lock (sync)
            {
                sockets.Remove(client);
            }
            SafeClose(client);
        }

        private static void SafeClose(TcpClient client)
        {
            if (client == null) return;
            try { client.Close(); } catch { }
        }

        internal void ClearWakeFailureCooldown()
        {
            lock (wakeSync)
            {
                wakeCooldownUntilUtc = DateTime.MinValue;
                wakeCooldownError = "";
            }
        }

        private Task<OnDemandWakeResult> EnsureAwakeAsync(bool bypassCooldown = false)
        {
            lock (wakeSync)
            {
                if (activeWakeTask != null && !activeWakeTask.IsCompleted)
                {
                    return activeWakeTask;
                }
                if (!bypassCooldown && WakeFailureCooldownSeconds > 0 &&
                    DateTime.UtcNow < wakeCooldownUntilUtc)
                {
                    string cached = string.IsNullOrWhiteSpace(wakeCooldownError)
                        ? "Basalt engine recently failed to wake; retrying shortly."
                        : wakeCooldownError;
                    return Task.FromResult(new OnDemandWakeResult
                    {
                        Ready = false,
                        ErrorMessage = cached
                    });
                }
                Interlocked.Increment(ref totalWakeRequests);
                Task<OnDemandWakeResult> task = RunWakeCoreAsync();
                activeWakeTask = task;
                return task;
            }
        }

        private async Task<OnDemandWakeResult> RunWakeCoreAsync()
        {
            OnDemandWakeResult result = null;
            try
            {
                result = await wakeHandler().ConfigureAwait(false);
                if (result == null)
                {
                    result = new OnDemandWakeResult
                    {
                        Ready = false,
                        ErrorMessage = "Wake handler returned no result."
                    };
                }
                return result;
            }
            catch (Exception ex)
            {
                result = new OnDemandWakeResult
                {
                    Ready = false,
                    ErrorMessage = ex.Message
                };
                return result;
            }
            finally
            {
                lock (wakeSync)
                {
                    activeWakeTask = null;
                    if (result != null && result.Ready)
                    {
                        wakeCooldownUntilUtc = DateTime.MinValue;
                        wakeCooldownError = "";
                    }
                    else if (WakeFailureCooldownSeconds > 0 && !stopped)
                    {
                        wakeCooldownUntilUtc = DateTime.UtcNow.AddSeconds(WakeFailureCooldownSeconds);
                        wakeCooldownError = result != null ? (result.ErrorMessage ?? "") : "";
                    }
                }
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            TcpClient upstream = null;
            bool countedActive = false;
            try
            {
                client.ReceiveTimeout = 30000;
                client.SendTimeout = 30000;
                NetworkStream clientStream = client.GetStream();
                var reader = new ProxyReader(clientStream);
                byte[] headBytes = await reader.ReadHeadAsync(HeaderLimit).ConfigureAwait(false);
                if (headBytes == null) return;
                string headText = Latin1.GetString(headBytes);
                string[] lines = headText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Length == 0) return;
                string[] requestLine = lines[0].Split(' ');
                if (requestLine.Length != 3 ||
                    !IsSupportedMethod(requestLine[0]) ||
                    !IsSafeTarget(requestLine[1]) ||
                    (requestLine[2] != "HTTP/1.1" && requestLine[2] != "HTTP/1.0"))
                {
                    await WriteStatusAsync(clientStream, "400 Bad Request", "application/json; charset=utf-8",
                        "{\"error\":{\"message\":\"Bad request\",\"type\":\"invalid_request_error\"}}").ConfigureAwait(false);
                    return;
                }
                string method = requestLine[0];
                string target = requestLine[1];
                string pathOnly = StripQuery(target);

                var headers = new List<string>();
                for (int i = 1; i < lines.Length; i++)
                {
                    if (lines[i].Length > 0) headers.Add(lines[i]);
                }

                bool isLoopback = IsLoopbackClient(client);

                // Built-in wake status endpoint (never triggers wake, never refreshes idle timer).
                if (method == "GET" && string.Equals(pathOnly, WakeStatusPath, StringComparison.OrdinalIgnoreCase))
                {
                    string statusKey = SafeGetLanApiKey();
                    bool redactStatus = ListenAnyAddress && !isLoopback &&
                        !string.IsNullOrEmpty(statusKey) && !HasValidBearer(headers, statusKey);
                    await WriteWakeStatusJsonAsync(clientStream, redactStatus).ConfigureAwait(false);
                    return;
                }

                string transferEncoding = HeaderValue(headers, "Transfer-Encoding");
                string contentLengthHeader = HeaderValue(headers, "Content-Length");
                bool chunked = transferEncoding != null &&
                    transferEncoding.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0;
                if ((transferEncoding != null && !chunked) || (chunked && contentLengthHeader != null))
                {
                    await WriteStatusAsync(clientStream, "400 Bad Request", "application/json; charset=utf-8",
                        "{\"error\":{\"message\":\"Invalid framing headers\",\"type\":\"invalid_request_error\"}}").ConfigureAwait(false);
                    return;
                }
                long contentLength = 0;
                if (!chunked && contentLengthHeader != null &&
                    (!long.TryParse(contentLengthHeader, NumberStyles.None,
                        CultureInfo.InvariantCulture, out contentLength) || contentLength < 0))
                {
                    await WriteStatusAsync(clientStream, "400 Bad Request", "application/json; charset=utf-8",
                        "{\"error\":{\"message\":\"Invalid Content-Length\",\"type\":\"invalid_request_error\"}}").ConfigureAwait(false);
                    return;
                }

                string upgradeHeader = HeaderValue(headers, "Upgrade");
                bool isUpgrade = !string.IsNullOrWhiteSpace(upgradeHeader);

                // Register before reading readiness so standby cannot miss a request
                // that has already selected the running engine.
                Interlocked.Increment(ref activeConnections);
                countedActive = true;
                int upstreamPort = SafeGetUpstreamPort();
                if (upstreamPort <= 0)
                {
                    // Prevent passive browser probes/prefetches from waking a sleeping 30B+ model.
                    if (IsNoWakeStaticProbe(method, pathOnly))
                    {
                        await WriteNoContentAsync(clientStream).ConfigureAwait(false);
                        return;
                    }
                    if (IsPrefetchRequest(headers))
                    {
                        await WriteStatusAsync(clientStream, "503 Service Unavailable", "text/plain; charset=utf-8",
                            "Engine is asleep; prefetch ignored.", "Retry-After: 5\r\n").ConfigureAwait(false);
                        return;
                    }

                    // When LAN sharing is enabled with an API key, verify Bearer auth before waking
                    // so unauthenticated LAN scans on any route (including GET / or unknown paths)
                    // cannot wake VRAM. Loopback requests still allow local Web UI navigation.
                    if (RequiresPreWakeAuth(method, pathOnly, isLoopback))
                    {
                        string expectedKey = SafeGetLanApiKey();
                        if (!string.IsNullOrEmpty(expectedKey) && !HasValidBearer(headers, expectedKey))
                        {
                            await WriteStatusAsync(clientStream, "401 Unauthorized", "application/json; charset=utf-8",
                                "{\"error\":{\"message\":\"Invalid or missing API key\",\"type\":\"authentication_error\"}}",
                                "WWW-Authenticate: Bearer\r\n").ConfigureAwait(false);
                            return;
                        }
                    }

                    // For top-level browser HTML navigation to the Web UI root, kick off wake
                    // in the background and immediately serve a lightweight waking screen that
                    // polls wake-status and reloads once ready.
                    if (IsBrowserHtmlNavigation(method, pathOnly, headers))
                    {
                        bool explicitRetry = target.IndexOf("retry=1", StringComparison.OrdinalIgnoreCase) >= 0;
                        Task<OnDemandWakeResult> ignoredWake = EnsureAwakeAsync(explicitRetry);
                        string html = BuildWakingHtml(SafeGetStatus());
                        await WriteStatusAsync(clientStream, "200 OK", "text/html; charset=utf-8", html).ConfigureAwait(false);
                        return;
                    }

                    // All API / SDK / Agent / Kaelo / XHR requests wait transparently for wake.
                    TouchActivity();

                    // Lift socket timeouts while the engine loads a large model.
                    client.ReceiveTimeout = 0;
                    client.SendTimeout = 0;

                    OnDemandWakeResult wakeResult = await EnsureAwakeAsync().ConfigureAwait(false);
                    if (stopped) return;
                    upstreamPort = wakeResult != null && wakeResult.Ready && wakeResult.UpstreamPort > 0
                        ? wakeResult.UpstreamPort
                        : SafeGetUpstreamPort();
                    if (upstreamPort <= 0)
                    {
                        string err = wakeResult != null && !string.IsNullOrWhiteSpace(wakeResult.ErrorMessage)
                            ? wakeResult.ErrorMessage
                            : "Basalt engine failed to wake.";
                        string json = "{\"error\":{\"message\":\"" + EscapeJson(err) +
                            "\",\"type\":\"service_unavailable\"}}";
                        await WriteStatusAsync(clientStream, "503 Service Unavailable", "application/json; charset=utf-8",
                            json, "Retry-After: 5\r\n").ConfigureAwait(false);
                        return;
                    }
                }
                else
                {
                    TouchActivity();
                    client.ReceiveTimeout = 0;
                    client.SendTimeout = 0;
                }

                string expect = HeaderValue(headers, "Expect");
                if (expect != null &&
                    expect.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    byte[] cont = Latin1.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    await clientStream.WriteAsync(cont, 0, cont.Length).ConfigureAwait(false);
                    await clientStream.FlushAsync().ConfigureAwait(false);
                }

                upstream = await ConnectUpstreamWithRetryAsync(upstreamPort).ConfigureAwait(false);
                if (upstream == null)
                {
                    await WriteStatusAsync(clientStream, "502 Bad Gateway", "application/json; charset=utf-8",
                        "{\"error\":{\"message\":\"Could not reach Basalt engine\",\"type\":\"bad_gateway\"}}").ConfigureAwait(false);
                    return;
                }
                Track(upstream);
                upstream.ReceiveTimeout = 0;
                upstream.SendTimeout = 0;
                NetworkStream upstreamStream = upstream.GetStream();

                var request = new StringBuilder();
                request.Append(method).Append(' ').Append(target).Append(" HTTP/1.1\r\n");
                for (int i = 0; i < headers.Count; i++)
                {
                    int colon = headers[i].IndexOf(':');
                    string name = colon > 0 ? headers[i].Substring(0, colon).Trim() : "";
                    if (SkipRequestHeader(name, isUpgrade)) continue;
                    request.Append(headers[i]).Append("\r\n");
                }
                if (isUpgrade)
                {
                    request.Append("Connection: Upgrade\r\n\r\n");
                }
                else
                {
                    request.Append("Connection: close\r\n\r\n");
                }
                byte[] requestBytes = Latin1.GetBytes(request.ToString());
                await upstreamStream.WriteAsync(requestBytes, 0, requestBytes.Length).ConfigureAwait(false);
                if (chunked)
                {
                    await reader.CopyChunkedAsync(upstreamStream, TouchActivity).ConfigureAwait(false);
                }
                else if (contentLength > 0)
                {
                    await reader.CopyBytesAsync(contentLength, upstreamStream, TouchActivity).ConfigureAwait(false);
                }
                await upstreamStream.FlushAsync().ConfigureAwait(false);
                Interlocked.Increment(ref totalForwardedRequests);
                TouchActivity();

                if (isUpgrade)
                {
                    await reader.FlushBufferedToAsync(upstreamStream).ConfigureAwait(false);
                    Task up = CopyStreamAsync(clientStream, upstreamStream, TouchActivity);
                    Task down = CopyStreamAsync(upstreamStream, clientStream, TouchActivity);
                    await Task.WhenAny(up, down).ConfigureAwait(false);
                }
                else
                {
                    // Monitor client disconnect while waiting for long prefills or SSE streams:
                    // if the client aborts mid-generation, close upstream immediately so the
                    // engine stops burning GPU cycles on a discarded response.
                    using (var relayDone = new CancellationTokenSource())
                    {
                        Task clientDisconnectWatch = WatchClientDisconnectAsync(client, upstream, relayDone.Token);
                        try
                        {
                            byte[] relay = new byte[16384];
                            while (true)
                            {
                                int read;
                                try
                                {
                                    read = await upstreamStream.ReadAsync(relay, 0, relay.Length).ConfigureAwait(false);
                                }
                                catch
                                {
                                    break;
                                }
                                if (read <= 0) break;
                                TouchActivity();
                                await clientStream.WriteAsync(relay, 0, read).ConfigureAwait(false);
                                await clientStream.FlushAsync().ConfigureAwait(false);
                            }
                        }
                        finally
                        {
                            try { relayDone.Cancel(); } catch { }
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (countedActive)
                {
                    Interlocked.Decrement(ref activeConnections);
                    if (upstream != null) TouchActivity();
                }
                if (upstream != null) Untrack(upstream);
                Untrack(client);
            }
        }

        private static async Task WatchClientDisconnectAsync(TcpClient client, TcpClient upstream, CancellationToken done)
        {
            try
            {
                while (!done.IsCancellationRequested)
                {
                    await Task.Delay(350, done).ConfigureAwait(false);
                    Socket sock = client.Client;
                    if (sock == null || !sock.Connected)
                    {
                        SafeClose(upstream);
                        return;
                    }
                    // Poll(0, SelectRead) returns true when either data is queued or the peer closed cleanly.
                    // Peek 1 byte only when Available == 0 to distinguish EOF from pipelined bytes.
                    if (sock.Poll(0, SelectMode.SelectRead) && sock.Available == 0)
                    {
                        SafeClose(upstream);
                        return;
                    }
                }
            }
            catch
            {
            }
        }

        private async Task<TcpClient> ConnectUpstreamWithRetryAsync(int upstreamPort)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (stopped) return null;
                var candidate = new TcpClient();
                bool failed = false;
                try
                {
                    candidate.NoDelay = true;
                    await candidate.ConnectAsync(IPAddress.Loopback, upstreamPort).ConfigureAwait(false);
                    return candidate;
                }
                catch
                {
                    SafeClose(candidate);
                    failed = true;
                }
                if (failed && attempt < 3)
                {
                    await Task.Delay(120).ConfigureAwait(false);
                }
            }
            return null;
        }

        private static async Task CopyStreamAsync(Stream source, Stream destination, Action onBytes)
        {
            byte[] buffer = new byte[16384];
            try
            {
                while (true)
                {
                    int read = await source.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                    if (read <= 0) break;
                    if (onBytes != null) onBytes();
                    await destination.WriteAsync(buffer, 0, read).ConfigureAwait(false);
                    await destination.FlushAsync().ConfigureAwait(false);
                }
            }
            catch
            {
            }
        }

        private int SafeGetUpstreamPort()
        {
            try { return upstreamPortProvider(); }
            catch { return 0; }
        }

        private string SafeGetLanApiKey()
        {
            if (lanApiKeyProvider == null) return "";
            try { return (lanApiKeyProvider() ?? "").Trim(); }
            catch { return ""; }
        }

        private OnDemandWakeStatus SafeGetStatus()
        {
            if (statusProvider == null)
            {
                return new OnDemandWakeStatus
                {
                    State = SafeGetUpstreamPort() > 0 ? "ready" : "waking",
                    Progress = SafeGetUpstreamPort() > 0 ? 100 : 10,
                    Stage = "",
                    Model = "",
                    Error = "",
                    English = false
                };
            }
            try
            {
                OnDemandWakeStatus status = statusProvider();
                if (status != null) return status;
            }
            catch { }
            return new OnDemandWakeStatus { State = "sleeping", Progress = 0 };
        }

        private async Task WriteWakeStatusJsonAsync(NetworkStream stream, bool redactDetails)
        {
            OnDemandWakeStatus st = SafeGetStatus();
            string state = string.IsNullOrEmpty(st.State) ? "sleeping" : st.State;
            int progress = Math.Max(0, Math.Min(100, st.Progress));
            string stage = redactDetails ? "" : (st.Stage ?? "");
            string model = redactDetails ? "" : (st.Model ?? "");
            string error = redactDetails ? "" : (st.Error ?? "");
            string json = "{\"state\":\"" + EscapeJson(state) +
                "\",\"progress\":" + progress.ToString(CultureInfo.InvariantCulture) +
                ",\"stage\":\"" + EscapeJson(stage) +
                "\",\"model\":\"" + EscapeJson(model) +
                "\",\"error\":\"" + EscapeJson(error) + "\"}";
            await WriteStatusAsync(stream, "200 OK", "application/json; charset=utf-8", json).ConfigureAwait(false);
        }

        private static string BuildWakingHtml(OnDemandWakeStatus st)
        {
            bool en = st != null && st.English;
            string title = en ? "Waking Basalt..." : "正在唤醒 Basalt…";
            string sub = en
                ? "Engine was asleep to free VRAM and RAM. This page will open automatically once ready."
                : "引擎此前处于休眠待命以释放显存与内存，模型加载就绪后将自动进入页面。";
            string model = st != null && !string.IsNullOrWhiteSpace(st.Model) ? HtmlEscape(st.Model) : "Basalt";
            string retry = en ? "Retry wake" : "重试唤醒";
            string failedHeading = en ? "Failed to wake engine" : "自动唤醒失败";
            string initialStage = st != null && !string.IsNullOrWhiteSpace(st.Stage)
                ? HtmlEscape(st.Stage)
                : (en ? "Starting engine..." : "正在拉起引擎…");

            return "<!DOCTYPE html><html lang=\"" + (en ? "en" : "zh-CN") + "\"><head>" +
                "<meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
                "<title>" + title + "</title>" +
                "<style>" +
                ":root{--bg:#0d0f12;--card:#16191e;--line:#262b33;--ink:#f4f3ef;--muted:#9aa3b0;--accent:#ebaa4a;--accent2:#f4c26c;--err:#e07a7a;}" +
                "@media(prefers-color-scheme:light){:root{--bg:#f3f1ec;--card:#fcfbf8;--line:#e2ddd3;--ink:#23211d;--muted:#6c665c;--accent:#e0982a;--accent2:#c57b12;--err:#c94a4a;}}" +
                "*{box-sizing:border-box}body{margin:0;min-height:100vh;display:flex;align-items:center;justify-content:center;background:var(--bg);color:var(--ink);font-family:'Microsoft YaHei UI',system-ui,-apple-system,sans-serif;padding:24px;}" +
                ".card{width:100%;max-width:440px;background:var(--card);border:1px solid var(--line);border-radius:12px;padding:28px 26px;}" +
                ".head{display:flex;align-items:center;gap:10px;margin-bottom:14px;}.dot{position:relative;width:10px;height:10px;border-radius:50%;background:var(--accent);flex-shrink:0;}" +
                ".dot::after{content:'';position:absolute;inset:0;border-radius:50%;background:var(--accent);opacity:.55;transform:scale(1);animation:pulse 1.6s cubic-bezier(0.22,1,0.36,1) infinite;will-change:transform,opacity;}" +
                ".dot.failed{background:var(--err);}.dot.failed::after{animation:none;opacity:0;}" +
                "@keyframes pulse{0%{transform:scale(1);opacity:.55}70%{transform:scale(2.8);opacity:0}100%{transform:scale(2.8);opacity:0}}" +
                "h1{margin:0;font-size:18px;font-weight:700;}.model{font-size:13px;color:var(--accent2);margin:0 0 8px;font-weight:600;}" +
                ".sub{margin:0 0 20px;font-size:13px;line-height:1.55;color:var(--muted);}" +
                ".track{height:8px;border-radius:999px;background:var(--line);overflow:hidden;margin-bottom:10px;}" +
                ".bar{height:100%;width:100%;border-radius:999px;background:linear-gradient(90deg,var(--accent),var(--accent2));transform-origin:left center;transform:scaleX(.12);transition:transform .35s cubic-bezier(0.22,1,0.36,1);will-change:transform;}" +
                ".row{display:flex;justify-content:space-between;font-size:12px;color:var(--muted);}" +
                ".err{display:none;margin-top:14px;padding:10px 12px;border-radius:8px;border:1px solid var(--err);color:var(--err);font-size:12.5px;line-height:1.5;}" +
                ".btn{display:none;margin-top:14px;padding:8px 16px;border:none;border-radius:8px;background:var(--accent);color:#171410;font-weight:600;font-size:13px;cursor:pointer;transition:filter .15s ease,transform .12s ease;}" +
                ".btn:hover{filter:brightness(1.06);}.btn:active{transform:scale(.97);}.btn:focus-visible{outline:2px solid var(--accent2);outline-offset:2px;}" +
                "@media(prefers-reduced-motion:reduce){.dot::after{animation:none;opacity:0;}.bar,.btn{transition:none;}}" +
                "</style></head><body><main class=\"card\">" +
                "<div class=\"head\"><span class=\"dot\" id=\"dot\" aria-hidden=\"true\"></span><h1 id=\"ttl\">" + title + "</h1></div>" +
                "<div class=\"model\" id=\"mdl\">" + model + "</div>" +
                "<p class=\"sub\">" + sub + "</p>" +
                "<div class=\"track\" id=\"trk\" role=\"progressbar\" aria-valuemin=\"0\" aria-valuemax=\"100\" aria-valuenow=\"12\"><div class=\"bar\" id=\"bar\"></div></div>" +
                "<div class=\"row\"><span id=\"stg\" aria-live=\"polite\">" + initialStage + "</span><span id=\"pct\">12%</span></div>" +
                "<div class=\"err\" id=\"err\" role=\"alert\"></div>" +
                "<button type=\"button\" class=\"btn\" id=\"btn\" onclick=\"location.href='/?retry=1'\">" + retry + "</button>" +
                "</main><script>" +
                "var failHead=" + JsonString(failedHeading) + ";" +
                "function setPct(p){document.getElementById('bar').style.transform='scaleX('+(p/100)+')';document.getElementById('pct').textContent=p+'%';document.getElementById('trk').setAttribute('aria-valuenow',String(p));}" +
                "function poll(){fetch('" + WakeStatusPath + "',{cache:'no-store'}).then(function(r){return r.json();}).then(function(d){" +
                "if(d.model){document.getElementById('mdl').textContent=d.model;}" +
                "if(d.state==='ready'){setPct(100);setTimeout(function(){location.reload();},180);return;}" +
                "if(d.state==='failed'){document.getElementById('ttl').textContent=failHead;document.getElementById('dot').classList.add('failed');var e=document.getElementById('err');e.textContent=d.error||failHead;e.style.display='block';document.getElementById('btn').style.display='inline-block';return;}" +
                "var p=Math.max(8,Math.min(99,d.progress||12));setPct(p);" +
                "if(d.stage){document.getElementById('stg').textContent=d.stage;}" +
                "setTimeout(poll,750);}).catch(function(){setTimeout(poll,1200);});}" +
                "setTimeout(poll,450);" +
                "</script></body></html>";
        }

        private static string JsonString(string text)
        {
            return "\"" + EscapeJson(text ?? "") + "\"";
        }

        private static string HtmlEscape(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
                .Replace("\"", "&quot;");
        }

        private static string EscapeJson(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length + 8);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.AppendFormat("\\u{0:x4}", (int)c);
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private static bool IsNoWakeStaticProbe(string method, string pathOnly)
        {
            if (method != "GET" && method != "HEAD") return false;
            return string.Equals(pathOnly, "/favicon.ico", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(pathOnly, "/robots.txt", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(pathOnly, "/apple-touch-icon.png", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(pathOnly, "/apple-touch-icon-precomposed.png", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPrefetchRequest(List<string> headers)
        {
            string purpose = HeaderValue(headers, "Purpose") ?? HeaderValue(headers, "Sec-Purpose") ??
                HeaderValue(headers, "X-Purpose");
            if (string.IsNullOrWhiteSpace(purpose)) return false;
            return purpose.IndexOf("prefetch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                purpose.IndexOf("preview", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsLoopbackClient(TcpClient client)
        {
            try
            {
                var remote = client != null && client.Client != null
                    ? client.Client.RemoteEndPoint as IPEndPoint
                    : null;
                if (remote == null || remote.Address == null) return false;
                IPAddress addr = remote.Address;
                if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
                return IPAddress.IsLoopback(addr);
            }
            catch
            {
                return false;
            }
        }

        private bool RequiresPreWakeAuth(string method, string pathOnly, bool isLoopback)
        {
            if (!ListenAnyAddress) return false;
            if (method == "OPTIONS") return false;
            // Remote (non-loopback) LAN clients must authenticate before waking VRAM on any route.
            if (!isLoopback) return true;
            if (pathOnly.StartsWith("/v1/", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(pathOnly, "/v1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(pathOnly, "/metrics", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(pathOnly, "/slots", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return method != "GET" && method != "HEAD";
        }

        private static bool HasValidBearer(List<string> headers, string expectedKey)
        {
            string auth = HeaderValue(headers, "Authorization");
            if (string.IsNullOrWhiteSpace(auth)) return false;
            const string prefix = "Bearer ";
            if (!auth.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            string token = auth.Substring(prefix.Length).Trim();
            return FixedTimeEquals(token, expectedKey);
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null) return false;
            int diff = a.Length ^ b.Length;
            int len = Math.Min(a.Length, b.Length);
            for (int i = 0; i < len; i++)
            {
                diff |= a[i] ^ b[i];
            }
            return diff == 0;
        }

        private static bool IsBrowserHtmlNavigation(string method, string pathOnly, List<string> headers)
        {
            if (method != "GET") return false;
            if (!string.Equals(pathOnly, "/", StringComparison.Ordinal) &&
                !string.Equals(pathOnly, "/index.html", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            string accept = HeaderValue(headers, "Accept");
            if (string.IsNullOrWhiteSpace(accept) ||
                accept.IndexOf("text/html", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }
            string xhr = HeaderValue(headers, "X-Requested-With");
            if (!string.IsNullOrWhiteSpace(xhr)) return false;
            return true;
        }

        private static string StripQuery(string target)
        {
            int q = target.IndexOf('?');
            return q >= 0 ? target.Substring(0, q) : target;
        }

        private static bool IsSupportedMethod(string method)
        {
            return method == "GET" || method == "POST" || method == "HEAD" ||
                method == "OPTIONS" || method == "PUT" || method == "DELETE" || method == "PATCH";
        }

        private static bool IsSafeTarget(string target)
        {
            if (target.Length == 0 || target[0] != '/') return false;
            for (int i = 0; i < target.Length; i++)
            {
                char c = target[i];
                if (c < 0x20 || c == 0x7f) return false;
            }
            return true;
        }

        private static bool SkipRequestHeader(string name, bool keepUpgrade)
        {
            if (string.Equals(name, "Connection", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Keep-Alive", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Proxy-Connection", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Expect", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (!keepUpgrade && string.Equals(name, "Upgrade", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return false;
        }

        private static string HeaderValue(List<string> headers, string name)
        {
            for (int i = 0; i < headers.Count; i++)
            {
                int colon = headers[i].IndexOf(':');
                if (colon <= 0) continue;
                if (!string.Equals(headers[i].Substring(0, colon).Trim(), name,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                return headers[i].Substring(colon + 1).Trim();
            }
            return null;
        }

        private static async Task WriteNoContentAsync(NetworkStream stream)
        {
            try
            {
                byte[] response = Latin1.GetBytes(
                    "HTTP/1.1 204 No Content\r\nContent-Length: 0\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
                await stream.WriteAsync(response, 0, response.Length).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch { }
        }

        private static async Task WriteStatusAsync(NetworkStream stream, string status,
            string contentType, string body, string extraHeaders = "")
        {
            try
            {
                byte[] bodyBytes = string.IsNullOrEmpty(body) ? new byte[0] : Utf8NoBom.GetBytes(body);
                string header = "HTTP/1.1 " + status +
                    "\r\nContent-Type: " + contentType +
                    "\r\nContent-Length: " + bodyBytes.Length.ToString(CultureInfo.InvariantCulture) +
                    "\r\nConnection: close\r\nCache-Control: no-store\r\n" +
                    (extraHeaders ?? "") + "\r\n";
                byte[] headerBytes = Latin1.GetBytes(header);
                await stream.WriteAsync(headerBytes, 0, headerBytes.Length).ConfigureAwait(false);
                if (bodyBytes.Length > 0)
                {
                    await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length).ConfigureAwait(false);
                }
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch { }
        }

        public void Dispose()
        {
            List<TcpClient> open;
            lock (sync)
            {
                if (stopped) return;
                stopped = true;
                open = new List<TcpClient>(sockets);
                sockets.Clear();
            }
            try { listener.Stop(); } catch { }
            for (int i = 0; i < open.Count; i++) SafeClose(open[i]);
        }

        private sealed class ProxyReader
        {
            private readonly Stream stream;
            private readonly byte[] buffer = new byte[16384];
            private int start, end;

            internal ProxyReader(Stream stream)
            {
                this.stream = stream;
            }

            private async Task<bool> FillAsync()
            {
                if (start < end) return true;
                end = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                start = 0;
                return end > 0;
            }

            internal async Task FlushBufferedToAsync(Stream destination)
            {
                if (start < end)
                {
                    await destination.WriteAsync(buffer, start, end - start).ConfigureAwait(false);
                    start = end = 0;
                }
            }

            internal async Task<byte[]> ReadHeadAsync(int limit)
            {
                int matched = 0;
                var head = new MemoryStream(1024);
                while (true)
                {
                    if (!await FillAsync().ConfigureAwait(false)) return null;
                    while (start < end)
                    {
                        byte b = buffer[start++];
                        head.WriteByte(b);
                        if (b == HeaderTerminator[matched])
                        {
                            matched++;
                            if (matched == 4) return head.ToArray();
                        }
                        else
                        {
                            matched = b == 13 ? 1 : 0;
                        }
                        if (head.Length >= limit) return null;
                    }
                }
            }

            internal async Task<string> ReadLineAsync(int limit)
            {
                var line = new MemoryStream(64);
                while (true)
                {
                    if (!await FillAsync().ConfigureAwait(false)) return null;
                    while (start < end)
                    {
                        byte b = buffer[start++];
                        if (b == 10)
                        {
                            byte[] bytes = line.ToArray();
                            int length = bytes.Length;
                            if (length > 0 && bytes[length - 1] == 13) length--;
                            return Latin1.GetString(bytes, 0, length);
                        }
                        line.WriteByte(b);
                        if (line.Length > limit) return null;
                    }
                }
            }

            internal async Task CopyBytesAsync(long count, Stream destination, Action onBytes)
            {
                while (count > 0)
                {
                    if (!await FillAsync().ConfigureAwait(false))
                    {
                        throw new IOException("Unexpected end of request body");
                    }
                    int take = (int)Math.Min(count, end - start);
                    await destination.WriteAsync(buffer, start, take).ConfigureAwait(false);
                    start += take;
                    count -= take;
                    if (onBytes != null) onBytes();
                }
            }

            internal async Task CopyChunkedAsync(Stream destination, Action onBytes)
            {
                while (true)
                {
                    string line = await ReadLineAsync(8192).ConfigureAwait(false);
                    if (line == null) throw new IOException("Unexpected end of chunked body");
                    await WriteLatin1Async(destination, line + "\r\n").ConfigureAwait(false);
                    int semi = line.IndexOf(';');
                    string hex = (semi >= 0 ? line.Substring(0, semi) : line).Trim();
                    int size = Convert.ToInt32(hex, 16);
                    if (size < 0) throw new IOException("Invalid chunk size");
                    if (size == 0)
                    {
                        while (true)
                        {
                            string trailer = await ReadLineAsync(8192).ConfigureAwait(false);
                            if (trailer == null) throw new IOException("Unexpected end of chunked trailer");
                            await WriteLatin1Async(destination, trailer + "\r\n").ConfigureAwait(false);
                            if (trailer.Length == 0) break;
                        }
                        break;
                    }
                    await CopyBytesAsync(size, destination, onBytes).ConfigureAwait(false);
                    string crlf = await ReadLineAsync(16).ConfigureAwait(false);
                    if (crlf == null || crlf.Length != 0)
                    {
                        throw new IOException("Invalid chunk terminator");
                    }
                    await WriteLatin1Async(destination, "\r\n").ConfigureAwait(false);
                    if (onBytes != null) onBytes();
                }
            }

            private static async Task WriteLatin1Async(Stream destination, string text)
            {
                byte[] bytes = Latin1.GetBytes(text);
                await destination.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            }
        }
    }
}
