using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    internal sealed class PublicProxyUpstreamTarget
    {
        internal bool Available;
        internal int Port;
        internal string UpstreamApiKey;
        internal bool IsStandby;
        internal string UnavailableReason;
    }

    /// <summary>
    /// Restricted IPv4 loopback-only HTTP proxy sitting between cloudflared and the
    /// local Basalt service (ServerEndpoint.Port).
    /// Enforces:
    /// - Cloudflare binds 127.0.0.1 exclusively. Only the non-forwarding idle LAN factory
    ///   binds a private interface. The fixed port for Custom Domain
    ///   never silently drifts if occupied.
    /// - Forward ONLY GET /v1/models and POST /v1/chat/completions.
    /// - Handle Kaelo pairing and presence locally, without invoking the upstream.
    /// - Rejects query strings, ambiguous encoding, absolute URLs, upgrades, bad framing.
    /// - Constant-time Bearer auth with independent Public API Key BEFORE reading large
    ///   bodies, touching upstream, or triggering standby wake.
    /// - Concurrency limit (default 2) and request body limit (default 8 MiB).
    /// - Header sanitization: strips external auth/cookie/forwarded headers, injects
    ///   internal LAN key only when upstream requires it, never leaks LAN key or sends
    ///   the public key to the engine.
    /// - Quick Tunnel mode rejects stream:true with a clear 400 OpenAI error instead of
    ///   silently rewriting to non-streaming.
    /// - Custom Domain mode streams SSE chunk-by-chunk with immediate Flush and aborts
    ///   upstream immediately on client disconnect or tunnel stop.
    /// - Short-lived one-time verification probe on GET /v1/models without exposing models
    ///   or waking a sleeping engine.
    /// </summary>
    internal sealed class PublicApiProxy : IDisposable
    {
        internal const string ProbeRequestHeader = "X-Basalt-Tunnel-Probe";
        internal const string ProbeResponseHeader = "X-Basalt-Tunnel-Verify";

        internal const int DefaultMaxConcurrentInference = 2;
        internal const long DefaultMaxRequestBodyBytes = 8L * 1024L * 1024L;
        private const int HeaderLimitBytes = 32768;

        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly byte[] HeaderTerminator = { 13, 10, 13, 10 };

        private readonly TcpListener listener;
        private readonly Func<string> publicKeyProvider;
        private readonly Func<PublicProxyUpstreamTarget> upstreamProvider;
        private readonly object sync = new object();
        private readonly HashSet<TcpClient> openSockets = new HashSet<TcpClient>();
        private readonly object probeSync = new object();

        private string probeToken;
        private string probeNonce;
        private DateTime probeExpiresUtc = DateTime.MinValue;

        private volatile bool stopped;
        private volatile bool paused;
        private int activeInferenceCount;
        private long totalRejectedRequests;
        private long totalForwardedRequests;
        private long totalProbeHits;

        internal int ListenPort { get; private set; }
        internal KaeloTunnelDevices Kaelo;
        internal Func<bool> KaeloReady;
        internal bool AllowStreaming { get; set; }
        internal int MaxConcurrentInference { get; set; }
        internal long MaxRequestBodyBytes { get; set; }

        internal bool IsRunning { get { return !stopped; } }
        internal bool IsPaused { get { return paused; } }
        internal int ActiveInferenceCount { get { return Volatile.Read(ref activeInferenceCount); } }
        internal long TotalRejectedRequests { get { return Interlocked.Read(ref totalRejectedRequests); } }
        internal long TotalForwardedRequests { get { return Interlocked.Read(ref totalForwardedRequests); } }
        internal long TotalProbeHits { get { return Interlocked.Read(ref totalProbeHits); } }

        internal string OriginUrl
        {
            get { return "http://127.0.0.1:" + ListenPort; }
        }

        internal PublicApiProxy(
            int bindPort,
            bool allowStreaming,
            Func<string> publicKeyProvider,
            Func<PublicProxyUpstreamTarget> upstreamProvider)
            : this(bindPort, allowStreaming, publicKeyProvider, upstreamProvider, IPAddress.Loopback) { }

        // The LAN placeholder cannot forward to any engine. It yields its port on model startup.
        internal static PublicApiProxy CreateIdleLan(IPAddress address, int port, string key)
        {
            if (!LanShareNetwork.IsLanAddress(address) || LanShareNetwork.KeyProblem(key) != null)
                throw new ArgumentException("A private LAN address and a valid key are required.");
            return new PublicApiProxy(port, true, () => key, () => new PublicProxyUpstreamTarget
            {
                Available = false, UnavailableReason = "Start the model in Basalt before sending inference requests."
            }, address);
        }

        private PublicApiProxy(int bindPort, bool allowStreaming, Func<string> publicKeyProvider,
            Func<PublicProxyUpstreamTarget> upstreamProvider, IPAddress address)
        {
            if (bindPort < 0 || bindPort > 65535)
                throw new ArgumentOutOfRangeException("bindPort");
            if (publicKeyProvider == null)
                throw new ArgumentNullException("publicKeyProvider");
            if (upstreamProvider == null)
                throw new ArgumentNullException("upstreamProvider");

            AllowStreaming = allowStreaming;
            MaxConcurrentInference = DefaultMaxConcurrentInference;
            MaxRequestBodyBytes = DefaultMaxRequestBodyBytes;
            this.publicKeyProvider = publicKeyProvider;
            this.upstreamProvider = upstreamProvider;

            // Cloudflare origins are always loopback-only. Never bind the wildcard address.
            // When bindPort > 0 (custom domain), failure throws directly so callers
            // report port conflict and never silently change origin ports.
            listener = new TcpListener(address, bindPort);
            listener.ExclusiveAddressUse = true;
            listener.Start(32);
            ListenPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task.Run(new Func<Task>(AcceptLoopAsync));
        }

        internal void ArmVerificationProbe(string token, string nonce, int ttlSeconds = 30)
        {
            lock (probeSync)
            {
                probeToken = (token ?? "").Trim();
                probeNonce = (nonce ?? "").Trim();
                probeExpiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(5, ttlSeconds));
            }
        }

        internal void ClearVerificationProbe()
        {
            lock (probeSync)
            {
                probeToken = null;
                probeNonce = null;
                probeExpiresUtc = DateTime.MinValue;
            }
        }

        private bool TryMatchVerificationProbe(string headerToken, out string expectedNonce)
        {
            expectedNonce = null;
            if (string.IsNullOrWhiteSpace(headerToken)) return false;
            lock (probeSync)
            {
                if (string.IsNullOrEmpty(probeToken) || string.IsNullOrEmpty(probeNonce))
                    return false;
                if (DateTime.UtcNow > probeExpiresUtc)
                {
                    probeToken = null;
                    probeNonce = null;
                    probeExpiresUtc = DateTime.MinValue;
                    return false;
                }
                if (!PublicShareCredentials.FixedTimeEquals(headerToken.Trim(), probeToken))
                    return false;
                expectedNonce = probeNonce;
                return true;
            }
        }

        internal void Pause()
        {
            paused = true;
            AbortAllActiveSockets();
        }

        internal void Resume()
        {
            if (!stopped) paused = false;
        }

        internal void AbortAllActiveSockets()
        {
            List<TcpClient> snapshot;
            lock (sync)
            {
                snapshot = new List<TcpClient>(openSockets);
                openSockets.Clear();
            }
            for (int i = 0; i < snapshot.Count; i++) SafeClose(snapshot[i]);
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
                else openSockets.Add(client);
            }
            if (closeNow) SafeClose(client);
        }

        private void Untrack(TcpClient client)
        {
            if (client == null) return;
            lock (sync)
            {
                openSockets.Remove(client);
            }
            SafeClose(client);
        }

        private static void SafeClose(TcpClient client)
        {
            if (client == null) return;
            try { client.Close(); } catch { }
        }

        private async Task HandleAsync(TcpClient client)
        {
            TcpClient upstream = null;
            KaeloTunnelDevices.Device phone = null;
            bool inferenceSlotAcquired = false;
            try
            {
                client.ReceiveTimeout = 30000;
                client.SendTimeout = 30000;
                NetworkStream clientStream = client.GetStream();
                var reader = new ProxyReader(clientStream);

                byte[] headBytes = await reader.ReadHeadAsync(HeaderLimitBytes).ConfigureAwait(false);
                if (headBytes == null) return;

                string headText = Latin1.GetString(headBytes);
                string[] lines = headText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Length == 0) return;

                string[] requestLine = lines[0].Split(' ');
                if (requestLine.Length != 3 ||
                    (requestLine[2] != "HTTP/1.1" && requestLine[2] != "HTTP/1.0"))
                {
                    await WriteErrorAsync(clientStream, "400 Bad Request",
                        "Malformed HTTP request line.", "invalid_request_error").ConfigureAwait(false);
                    return;
                }

                string method = requestLine[0];
                string target = requestLine[1];

                // Reject absolute URLs, query parameters, fragments, percent-encoding,
                // backslashes, control chars, or ambiguous paths before anything else.
                if (!IsStrictlyNormalizedTarget(target))
                {
                    await WriteErrorAsync(clientStream, "400 Bad Request",
                        "Ambiguous or unsupported request target.", "invalid_request_error").ConfigureAwait(false);
                    return;
                }

                // Parse and validate headers (reject malformed framing or duplicate sensitive headers).
                var headers = new List<KeyValuePair<string, string>>();
                int authHeaderCount = 0;
                int contentLengthCount = 0;
                int transferEncodingCount = 0;
                string authValue = null;
                string contentLengthRaw = null;
                string transferEncodingRaw = null;
                string probeHeaderValue = null;
                string upgradeValue = null;
                string connectionValue = null;
                string contentTypeValue = null;
                string acceptValue = null;
                string expectValue = null;

                for (int i = 1; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (line.Length == 0) continue;
                    // Reject obsolete line folding (starts with SP/HTAB)
                    if (line[0] == ' ' || line[0] == '\t')
                    {
                        await WriteErrorAsync(clientStream, "400 Bad Request",
                            "Obs-fold headers are not allowed.", "invalid_request_error").ConfigureAwait(false);
                        return;
                    }
                    int colon = line.IndexOf(':');
                    if (colon <= 0)
                    {
                        await WriteErrorAsync(clientStream, "400 Bad Request",
                            "Malformed header.", "invalid_request_error").ConfigureAwait(false);
                        return;
                    }
                    string name = line.Substring(0, colon);
                    if (!IsValidHeaderName(name))
                    {
                        await WriteErrorAsync(clientStream, "400 Bad Request",
                            "Invalid header name.", "invalid_request_error").ConfigureAwait(false);
                        return;
                    }
                    string val = line.Substring(colon + 1).Trim();
                    headers.Add(new KeyValuePair<string, string>(name, val));

                    if (string.Equals(name, "Authorization", StringComparison.OrdinalIgnoreCase))
                    {
                        authHeaderCount++;
                        authValue = val;
                    }
                    else if (string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
                    {
                        contentLengthCount++;
                        contentLengthRaw = val;
                    }
                    else if (string.Equals(name, "Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                    {
                        transferEncodingCount++;
                        transferEncodingRaw = val;
                    }
                    else if (string.Equals(name, ProbeRequestHeader, StringComparison.OrdinalIgnoreCase))
                    {
                        probeHeaderValue = val;
                    }
                    else if (string.Equals(name, "Upgrade", StringComparison.OrdinalIgnoreCase))
                    {
                        upgradeValue = val;
                    }
                    else if (string.Equals(name, "Connection", StringComparison.OrdinalIgnoreCase))
                    {
                        connectionValue = val;
                    }
                    else if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
                    {
                        contentTypeValue = val;
                    }
                    else if (string.Equals(name, "Accept", StringComparison.OrdinalIgnoreCase))
                    {
                        acceptValue = val;
                    }
                    else if (string.Equals(name, "Expect", StringComparison.OrdinalIgnoreCase))
                    {
                        expectValue = val;
                    }
                }

                // Reject protocol upgrades (WebSocket, h2c, etc.)
                if (!string.IsNullOrWhiteSpace(upgradeValue) ||
                    (connectionValue != null &&
                     connectionValue.IndexOf("upgrade", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    await WriteErrorAsync(clientStream, "400 Bad Request",
                        "Protocol upgrade is not supported.", "invalid_request_error").ConfigureAwait(false);
                    return;
                }

                // Reject smuggling / invalid framing headers
                bool chunked = transferEncodingRaw != null &&
                    string.Equals(transferEncodingRaw.Trim(), "chunked", StringComparison.OrdinalIgnoreCase);
                if (transferEncodingCount > 1 ||
                    (transferEncodingCount > 0 && !chunked) ||
                    contentLengthCount > 1 ||
                    (chunked && contentLengthCount > 0))
                {
                    await WriteErrorAsync(clientStream, "400 Bad Request",
                        "Invalid request framing headers.", "invalid_request_error").ConfigureAwait(false);
                    return;
                }

                long contentLength = 0;
                if (!chunked && contentLengthCount == 1)
                {
                    if (!long.TryParse(contentLengthRaw, NumberStyles.None,
                            CultureInfo.InvariantCulture, out contentLength) || contentLength < 0)
                    {
                        await WriteErrorAsync(clientStream, "400 Bad Request",
                            "Invalid Content-Length header.", "invalid_request_error").ConfigureAwait(false);
                        return;
                    }
                }

                // Local control messages never read a body, reach the model or trigger wake.
                bool pair = target == KaeloTunnelDevices.PairPath;
                if (Kaelo != null && (pair || target == KaeloTunnelDevices.PresencePath))
                {
                    if (method != "POST" || chunked || contentLength != 0)
                    {
                        await WriteJsonAsync(clientStream, "400 Bad Request", "{\"error\":\"empty_post_required\"}").ConfigureAwait(false);
                        return;
                    }
                    string json = "{\"error\":\"unauthorized\"}";
                    string result = "401 Unauthorized";
                    if (authHeaderCount == 1 && KaeloReady != null)
                    {
                        if (paused || stopped || !KaeloReady())
                        {
                            await WriteTunnelPendingAsync(clientStream).ConfigureAwait(false);
                            return;
                        }
                        result = Kaelo.Control(pair, authValue, out json);
                        if (!pair && result == "401 Unauthorized" && IsDeviceBearer(authValue))
                        {
                            await WriteDeviceUnauthorizedAsync(clientStream).ConfigureAwait(false);
                            return;
                        }
                    }
                    await WriteJsonAsync(clientStream, result, json).ConfigureAwait(false);
                    return;
                }

                // Only these two inference routes may be forwarded.
                bool isModels = string.Equals(target, "/v1/models", StringComparison.Ordinal);
                bool isChat = string.Equals(target, "/v1/chat/completions", StringComparison.Ordinal);
                if (!isModels && !isChat)
                {
                    await WriteErrorAsync(clientStream, "404 Not Found",
                        "Endpoint not exposed on public tunnel. Only GET /v1/models and POST /v1/chat/completions are allowed.",
                        "invalid_request_error").ConfigureAwait(false);
                    return;
                }
                if ((isModels && method != "GET") || (isChat && method != "POST"))
                {
                    await WriteErrorAsync(clientStream, "405 Method Not Allowed",
                        "Method not allowed for this endpoint.",
                        "invalid_request_error",
                        isModels ? "Allow: GET\r\n" : "Allow: POST\r\n").ConfigureAwait(false);
                    return;
                }

                // Short-lived one-time connectivity verification challenge on GET /v1/models:
                // responds locally with the single-use nonce, never leaks model info, never wakes engine.
                if (isModels && !string.IsNullOrWhiteSpace(probeHeaderValue))
                {
                    string expectedNonce;
                    if (TryMatchVerificationProbe(probeHeaderValue, out expectedNonce))
                    {
                        Interlocked.Increment(ref totalProbeHits);
                        string body = "{\"basalt_tunnel_verify\":\"" + EscapeJson(expectedNonce) + "\"}";
                        await WriteJsonAsync(clientStream, "200 OK", body,
                            ProbeResponseHeader + ": " + expectedNonce + "\r\n").ConfigureAwait(false);
                        return;
                    }
                }

                // Mandatory single public or paired-device Bearer authentication BEFORE reading body,
                // contacting upstream, or waking a sleeping model.
                string expectedKey = SafeGetPublicKey();
                if (authHeaderCount == 1 && !string.IsNullOrEmpty(expectedKey) && Kaelo != null &&
                    KaeloReady != null && IsDeviceBearer(authValue))
                {
                    if (paused || stopped || !KaeloReady())
                    {
                        await WriteTunnelPendingAsync(clientStream).ConfigureAwait(false);
                        return;
                    }
                    phone = Kaelo.Enter(authValue, client, isChat);
                    if (phone == null)
                    {
                        await WriteDeviceUnauthorizedAsync(clientStream).ConfigureAwait(false);
                        return;
                    }
                }
                if (string.IsNullOrEmpty(expectedKey) || authHeaderCount != 1 ||
                    (phone == null && !HasValidBearer(authValue, expectedKey)))
                {
                    await WriteErrorAsync(clientStream, "401 Unauthorized",
                        "Invalid or missing public API key.",
                        "authentication_error",
                        "WWW-Authenticate: Bearer\r\n").ConfigureAwait(false);
                    return;
                }

                if (stopped || paused)
                {
                    await WriteErrorAsync(clientStream, "503 Service Unavailable",
                        "Public tunnel forwarding is temporarily paused.",
                        "service_unavailable",
                        "Retry-After: 3\r\n").ConfigureAwait(false);
                    return;
                }

                // Check body size limit before reading payload.
                long maxBody = MaxRequestBodyBytes > 0 ? MaxRequestBodyBytes : DefaultMaxRequestBodyBytes;
                if (isModels && (chunked || contentLength > 0))
                {
                    await WriteErrorAsync(clientStream, "400 Bad Request",
                        "GET /v1/models must not include a request body.",
                        "invalid_request_error").ConfigureAwait(false);
                    return;
                }
                if (!chunked && contentLength > maxBody)
                {
                    await WriteErrorAsync(clientStream, "413 Payload Too Large",
                        "Request payload exceeds the maximum allowed size (" + (maxBody / (1024 * 1024)) + " MiB).",
                        "invalid_request_error").ConfigureAwait(false);
                    return;
                }

                // Read and validate request body for POST /v1/chat/completions.
                byte[] bodyBytes = new byte[0];
                if (isChat)
                {
                    if (expectValue != null &&
                        expectValue.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        byte[] cont = Latin1.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                        await clientStream.WriteAsync(cont, 0, cont.Length).ConfigureAwait(false);
                        await clientStream.FlushAsync().ConfigureAwait(false);
                    }
                    bool bodyTooLarge = false;
                    bool bodyReadError = false;
                    try
                    {
                        bodyBytes = chunked
                            ? await reader.ReadChunkedBodyAsync(maxBody).ConfigureAwait(false)
                            : await reader.ReadFixedBodyAsync(contentLength, maxBody).ConfigureAwait(false);
                    }
                    catch (PayloadTooLargeException)
                    {
                        bodyTooLarge = true;
                    }
                    catch (IOException)
                    {
                        bodyReadError = true;
                    }
                    if (bodyTooLarge)
                    {
                        await WriteErrorAsync(clientStream, "413 Payload Too Large",
                            "Request payload exceeds the maximum allowed size (" + (maxBody / (1024 * 1024)) + " MiB).",
                            "invalid_request_error").ConfigureAwait(false);
                        return;
                    }
                    if (bodyReadError)
                    {
                        await WriteErrorAsync(clientStream, "400 Bad Request",
                            "Incomplete or malformed request body.",
                            "invalid_request_error").ConfigureAwait(false);
                        return;
                    }

                    // In Quick Tunnel mode, explicitly reject stream:true with a clear 400 error.
                    if (!AllowStreaming)
                    {
                        bool streamRequested;
                        if (TryCheckStreamRequested(bodyBytes, out streamRequested) && streamRequested)
                        {
                            await WriteErrorAsync(clientStream, "400 Bad Request",
                                "Cloudflare Quick Tunnel does not support SSE streaming (stream: true). Disable streaming in your client or switch to a custom domain tunnel.",
                                "invalid_request_error",
                                null,
                                "streaming_not_supported_in_quick_tunnel").ConfigureAwait(false);
                            return;
                        }
                    }

                    // Enforce concurrency limit for inference requests.
                    if (!TryAcquireInferenceSlot())
                    {
                        await WriteErrorAsync(clientStream, "429 Too Many Requests",
                            "Too many concurrent public inference requests. Please retry shortly.",
                            "rate_limit_error",
                            "Retry-After: 2\r\n").ConfigureAwait(false);
                        return;
                    }
                    inferenceSlotAcquired = true;
                }

                // Resolve verified upstream target from console runtime state.
                PublicProxyUpstreamTarget upstreamTarget = SafeGetUpstreamTarget();
                if (upstreamTarget == null || !upstreamTarget.Available || upstreamTarget.Port <= 0)
                {
                    if (isModels && upstreamTarget != null && !upstreamTarget.Available)
                    {
                        await WriteJsonAsync(clientStream, "200 OK", "{\"object\":\"list\",\"data\":[]}", "").ConfigureAwait(false);
                        return;
                    }
                    string reason = upstreamTarget != null && !string.IsNullOrWhiteSpace(upstreamTarget.UnavailableReason)
                        ? upstreamTarget.UnavailableReason
                        : "Basalt local service is not running.";
                    await WriteErrorAsync(clientStream, "503 Service Unavailable",
                        reason, "service_unavailable", "Retry-After: 3\r\n").ConfigureAwait(false);
                    return;
                }

                // Lift socket timeouts for potentially long standby wake + prefill + SSE streaming.
                client.ReceiveTimeout = 0;
                client.SendTimeout = 0;

                upstream = new TcpClient();
                try { upstream.NoDelay = true; } catch { }
                bool connected = true;
                try
                {
                    await upstream.ConnectAsync(IPAddress.Loopback, upstreamTarget.Port).ConfigureAwait(false);
                }
                catch
                {
                    connected = false;
                }
                if (!connected || stopped || paused)
                {
                    string msg = upstreamTarget.IsStandby
                        ? "Basalt model is on standby and could not be reached. Wake the model on this PC and retry."
                        : "Could not connect to local Basalt service.";
                    await WriteErrorAsync(clientStream, "502 Bad Gateway",
                        msg, "bad_gateway").ConfigureAwait(false);
                    return;
                }
                Track(upstream);
                if (phone != null && !Kaelo.BindUpstream(phone, client, upstream)) return;
                upstream.ReceiveTimeout = 0;
                upstream.SendTimeout = 0;
                NetworkStream upstreamStream = upstream.GetStream();

                // Construct sanitized upstream HTTP/1.1 request:
                // Never forward external Authorization, Cookie, Host, Forwarded, or CF-* headers.
                // Never send the public API key to the engine; inject internal LAN key only if active.
                var req = new StringBuilder(256);
                req.Append(method).Append(' ').Append(target).Append(" HTTP/1.1\r\n");
                req.Append("Host: 127.0.0.1:").Append(upstreamTarget.Port.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                if (isChat)
                {
                    string ct = string.IsNullOrWhiteSpace(contentTypeValue)
                        ? "application/json"
                        : SanitizeSingleHeaderValue(contentTypeValue);
                    req.Append("Content-Type: ").Append(ct).Append("\r\n");
                    req.Append("Content-Length: ").Append(bodyBytes.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                }
                if (!string.IsNullOrWhiteSpace(acceptValue))
                {
                    req.Append("Accept: ").Append(SanitizeSingleHeaderValue(acceptValue)).Append("\r\n");
                }
                string internalKey = (upstreamTarget.UpstreamApiKey ?? "").Trim();
                if (internalKey.Length > 0)
                {
                    req.Append("Authorization: Bearer ").Append(internalKey).Append("\r\n");
                }
                req.Append("Connection: close\r\n\r\n");

                byte[] reqHeaderBytes = Latin1.GetBytes(req.ToString());
                await upstreamStream.WriteAsync(reqHeaderBytes, 0, reqHeaderBytes.Length).ConfigureAwait(false);
                if (bodyBytes.Length > 0)
                {
                    await upstreamStream.WriteAsync(bodyBytes, 0, bodyBytes.Length).ConfigureAwait(false);
                }
                await upstreamStream.FlushAsync().ConfigureAwait(false);
                Interlocked.Increment(ref totalForwardedRequests);

                // Stream upstream response back chunk-by-chunk, inspecting the response status
                // line to block unexpected 3xx redirects, and flushing every chunk immediately
                // so SSE events arrive live. Abort upstream immediately if client disconnects.
                using (var relayDone = new CancellationTokenSource())
                {
                    Task disconnectWatch = WatchClientDisconnectAsync(client, upstream, relayDone.Token);
                    try
                    {
                        var upstreamReader = new ProxyReader(upstreamStream);
                        byte[] respHeadBytes = await upstreamReader.ReadHeadAsync(HeaderLimitBytes).ConfigureAwait(false);
                        if (respHeadBytes == null)
                        {
                            string msg = upstreamTarget.IsStandby
                                ? "Local model timed out while waking from standby. Wake it on this PC and retry."
                                : "Upstream Basalt service closed connection without a response.";
                            await WriteErrorAsync(clientStream, "502 Bad Gateway", msg, "bad_gateway").ConfigureAwait(false);
                            return;
                        }

                        string respHeadText = Latin1.GetString(respHeadBytes);
                        int firstCrlf = respHeadText.IndexOf("\r\n", StringComparison.Ordinal);
                        string statusLine = firstCrlf > 0 ? respHeadText.Substring(0, firstCrlf) : respHeadText;
                        if (IsRedirectStatusLine(statusLine))
                        {
                            await WriteErrorAsync(clientStream, "502 Bad Gateway",
                                "Unexpected redirect from local upstream.", "bad_gateway").ConfigureAwait(false);
                            return;
                        }

                        // Sanitize response headers (drop Set-Cookie / Location if any, enforce no-store).
                        byte[] safeHead = RebuildSafeResponseHead(respHeadText);
                        await clientStream.WriteAsync(safeHead, 0, safeHead.Length).ConfigureAwait(false);

                        // Flush any already-buffered body bytes immediately (crucial for first SSE chunk).
                        await upstreamReader.FlushBufferedToAsync(clientStream).ConfigureAwait(false);
                        await clientStream.FlushAsync().ConfigureAwait(false);

                        byte[] relay = new byte[4096];
                        while (!stopped && !paused)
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
            catch
            {
            }
            finally
            {
                if (inferenceSlotAcquired)
                {
                    Interlocked.Decrement(ref activeInferenceCount);
                }
                if (phone != null) Kaelo.Leave(phone, client);
                if (upstream != null) Untrack(upstream);
                Untrack(client);
            }
        }

        private bool TryAcquireInferenceSlot()
        {
            int limit = Math.Max(1, MaxConcurrentInference);
            while (true)
            {
                int current = Volatile.Read(ref activeInferenceCount);
                if (current >= limit) return false;
                if (Interlocked.CompareExchange(ref activeInferenceCount, current + 1, current) == current)
                    return true;
            }
        }

        private string SafeGetPublicKey()
        {
            try { return (publicKeyProvider() ?? "").Trim(); }
            catch { return ""; }
        }

        private PublicProxyUpstreamTarget SafeGetUpstreamTarget()
        {
            try { return upstreamProvider(); }
            catch { return null; }
        }

        private static bool HasValidBearer(string authHeader, string expectedKey)
        {
            if (string.IsNullOrWhiteSpace(authHeader) || string.IsNullOrEmpty(expectedKey))
                return false;
            const string prefix = "Bearer ";
            if (!authHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return false;
            string token = authHeader.Substring(prefix.Length).Trim();
            if (token.Length == 0 || token.IndexOf(' ') >= 0) return false;
            return PublicShareCredentials.FixedTimeEquals(token, expectedKey);
        }

        internal static bool IsStrictlyNormalizedTarget(string target)
        {
            if (string.IsNullOrEmpty(target) || target[0] != '/') return false;
            if (target.Length > 256) return false;
            if (target.IndexOf('?') >= 0 || target.IndexOf('#') >= 0 ||
                target.IndexOf('%') >= 0 || target.IndexOf('\\') >= 0 ||
                target.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                target.IndexOf("//", StringComparison.Ordinal) >= 0)
            {
                return false;
            }
            for (int i = 0; i < target.Length; i++)
            {
                char c = target[i];
                if (c <= 0x20 || c >= 0x7f) return false;
            }
            return true;
        }

        private static bool IsValidHeaderName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c <= 0x20 || c >= 0x7f || c == ':') return false;
            }
            return true;
        }

        private static string SanitizeSingleHeaderValue(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\r' || c == '\n' || c < 0x20 || c == 0x7f) continue;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        internal static bool TryCheckStreamRequested(byte[] bodyBytes, out bool streamRequested)
        {
            streamRequested = false;
            if (bodyBytes == null || bodyBytes.Length == 0) return false;
            try
            {
                string json = Utf8NoBom.GetString(bodyBytes);
                var serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = Math.Max(bodyBytes.Length + 1024, 4 * 1024 * 1024);
                object parsed = serializer.DeserializeObject(json);
                var dict = parsed as Dictionary<string, object>;
                if (dict == null) return false;
                object rawStream;
                if (!dict.TryGetValue("stream", out rawStream) || rawStream == null)
                    return true;
                if (rawStream is bool)
                {
                    streamRequested = (bool)rawStream;
                    return true;
                }
                if (rawStream is string)
                {
                    streamRequested = string.Equals(((string)rawStream).Trim(), "true",
                        StringComparison.OrdinalIgnoreCase);
                    return true;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsRedirectStatusLine(string statusLine)
        {
            if (string.IsNullOrWhiteSpace(statusLine)) return false;
            string[] parts = statusLine.Split(' ');
            if (parts.Length < 2) return false;
            int code;
            return int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out code) &&
                code >= 300 && code <= 399;
        }

        private static byte[] RebuildSafeResponseHead(string rawHead)
        {
            string[] lines = rawHead.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return Latin1.GetBytes(rawHead);
            var sb = new StringBuilder(rawHead.Length + 64);
            sb.Append(lines[0]).Append("\r\n");
            bool hasCacheControl = false;
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0) continue;
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string name = line.Substring(0, colon).Trim();
                if (string.Equals(name, "Set-Cookie", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "Location", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "Connection", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "Keep-Alive", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (string.Equals(name, "Cache-Control", StringComparison.OrdinalIgnoreCase))
                {
                    hasCacheControl = true;
                }
                sb.Append(line).Append("\r\n");
            }
            if (!hasCacheControl)
            {
                sb.Append("Cache-Control: no-store\r\n");
            }
            sb.Append("X-Accel-Buffering: no\r\n");
            sb.Append("Connection: close\r\n\r\n");
            return Latin1.GetBytes(sb.ToString());
        }

        private static async Task WatchClientDisconnectAsync(TcpClient client, TcpClient upstream,
            CancellationToken done)
        {
            try
            {
                while (!done.IsCancellationRequested)
                {
                    await Task.Delay(250, done).ConfigureAwait(false);
                    Socket sock = client.Client;
                    if (sock == null || !sock.Connected)
                    {
                        SafeClose(upstream);
                        return;
                    }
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

        private static bool IsDeviceBearer(string auth)
        {
            return auth != null && auth.StartsWith("Bearer bkd-", StringComparison.Ordinal);
        }

        private Task WriteTunnelPendingAsync(NetworkStream stream)
        {
            return WriteErrorAsync(stream, "503 Service Unavailable", "Tunnel not ready.",
                "service_unavailable", "Retry-After: 3\r\n", "tunnel_not_ready");
        }

        private Task WriteDeviceUnauthorizedAsync(NetworkStream stream)
        {
            return WriteErrorAsync(stream, "401 Unauthorized", "Invalid device credential.",
                "authentication_error", "WWW-Authenticate: Bearer\r\n", "device_unauthorized");
        }

        private async Task WriteErrorAsync(NetworkStream stream, string status, string message,
            string type, string extraHeaders = null, string code = null)
        {
            Interlocked.Increment(ref totalRejectedRequests);
            string json = "{\"error\":{\"message\":\"" + EscapeJson(message) +
                "\",\"type\":\"" + EscapeJson(type) + "\"" +
                (string.IsNullOrEmpty(code) ? "" : ",\"code\":\"" + EscapeJson(code) + "\"") +
                "}}";
            await WriteJsonAsync(stream, status, json, extraHeaders).ConfigureAwait(false);
        }

        private static async Task WriteJsonAsync(NetworkStream stream, string status, string json,
            string extraHeaders = null)
        {
            try
            {
                byte[] bodyBytes = Utf8NoBom.GetBytes(json ?? "");
                string head = "HTTP/1.1 " + status + "\r\n" +
                    "Content-Type: application/json; charset=utf-8\r\n" +
                    "Content-Length: " + bodyBytes.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" +
                    "Cache-Control: no-store\r\n" +
                    "Connection: close\r\n" +
                    (extraHeaders ?? "") +
                    "\r\n";
                byte[] headBytes = Latin1.GetBytes(head);
                await stream.WriteAsync(headBytes, 0, headBytes.Length).ConfigureAwait(false);
                if (bodyBytes.Length > 0)
                {
                    await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length).ConfigureAwait(false);
                }
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch
            {
            }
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

        public void Dispose()
        {
            if (stopped) return;
            stopped = true;
            paused = true;
            ClearVerificationProbe();
            try { listener.Stop(); } catch { }
            AbortAllActiveSockets();
        }

        private sealed class PayloadTooLargeException : IOException
        {
            internal PayloadTooLargeException() : base("Payload too large") { }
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

            internal async Task FlushBufferedToAsync(Stream destination)
            {
                if (start < end)
                {
                    await destination.WriteAsync(buffer, start, end - start).ConfigureAwait(false);
                    start = end = 0;
                }
            }

            internal async Task<byte[]> ReadFixedBodyAsync(long length, long maxAllowed)
            {
                if (length > maxAllowed) throw new PayloadTooLargeException();
                if (length <= 0) return new byte[0];
                var ms = new MemoryStream((int)Math.Min(length, 65536));
                long remaining = length;
                while (remaining > 0)
                {
                    if (!await FillAsync().ConfigureAwait(false))
                        throw new IOException("Unexpected EOF in request body");
                    int take = (int)Math.Min(remaining, end - start);
                    ms.Write(buffer, start, take);
                    start += take;
                    remaining -= take;
                }
                return ms.ToArray();
            }

            internal async Task<byte[]> ReadChunkedBodyAsync(long maxAllowed)
            {
                var ms = new MemoryStream(1024);
                long total = 0;
                while (true)
                {
                    string sizeLine = await ReadLineAsync(1024).ConfigureAwait(false);
                    if (sizeLine == null) throw new IOException("Unexpected EOF in chunked body");
                    int semi = sizeLine.IndexOf(';');
                    string hex = (semi >= 0 ? sizeLine.Substring(0, semi) : sizeLine).Trim();
                    int size;
                    if (!int.TryParse(hex, NumberStyles.AllowHexSpecifier,
                            CultureInfo.InvariantCulture, out size) || size < 0)
                    {
                        throw new IOException("Invalid chunk size");
                    }
                    if (size == 0)
                    {
                        while (true)
                        {
                            string trailer = await ReadLineAsync(4096).ConfigureAwait(false);
                            if (trailer == null) throw new IOException("Unexpected EOF in chunked trailer");
                            if (trailer.Length == 0) break;
                        }
                        break;
                    }
                    total += size;
                    if (total > maxAllowed) throw new PayloadTooLargeException();
                    int remaining = size;
                    while (remaining > 0)
                    {
                        if (!await FillAsync().ConfigureAwait(false))
                            throw new IOException("Unexpected EOF inside chunk");
                        int take = Math.Min(remaining, end - start);
                        ms.Write(buffer, start, take);
                        start += take;
                        remaining -= take;
                    }
                    string crlf = await ReadLineAsync(16).ConfigureAwait(false);
                    if (crlf == null || crlf.Length != 0)
                        throw new IOException("Invalid chunk terminator");
                }
                return ms.ToArray();
            }

            private async Task<string> ReadLineAsync(int limit)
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
        }
    }
}
