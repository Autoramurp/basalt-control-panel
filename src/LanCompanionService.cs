using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    internal enum LanDeviceType
    {
        Unknown = 0,
        Phone = 1,
        Tablet = 2,
        Desktop = 3
    }

    internal sealed class LanPeerInfo
    {
        internal string Ip;
        internal string ClientId;
        internal string App;
        internal string DisplayName;
        internal LanDeviceType DeviceType;
        internal string DeviceModel;
        internal string Os;
        internal string AppVersion;
        internal string Status;
        internal bool Identified;
        internal DateTime LastSeenUtc;

        internal bool IsGenerating
        {
            get { return string.Equals(Status, "generating", StringComparison.OrdinalIgnoreCase); }
        }

        internal LanPeerInfo Clone()
        {
            return new LanPeerInfo
            {
                Ip = Ip,
                ClientId = ClientId,
                App = App,
                DisplayName = DisplayName,
                DeviceType = DeviceType,
                DeviceModel = DeviceModel,
                Os = Os,
                AppVersion = AppVersion,
                Status = Status,
                Identified = Identified,
                LastSeenUtc = LastSeenUtc
            };
        }
    }

    internal sealed class LanCompanionState
    {
        internal int ApiPort;
        internal string ApiKey;
        internal string ModelName;
        internal long ModelContext;
        internal bool? SupportsVision, SupportsTools, SupportsReasoning;
        internal bool Running;
        internal bool LanActive;
        internal string HostName;
    }

    /// <summary>
    /// Lightweight LAN companion side-channel (HTTP presence/info/pairing + UDP discovery).
    /// Runs ONLY while LAN sharing is active so local-only launches never bind 0.0.0.0.
    /// Keeps inference directly on serve.server (8081..8089) with zero proxy overhead
    /// while letting clients such as kaelo:
    /// 1) discover the current live API port even when 8081 is occupied;
    /// 2) report app/device identity and status so the topology renders a phone icon + kaelo;
    /// 3) recover automatically if the API port or model changes;
    /// 4) pair without typing the API key: kaelo asks, the console shows a one-tap approval
    ///    dialog with a 6-digit code, and the approved client receives the live key once.
    /// </summary>
    internal sealed class LanCompanionService : IDisposable
    {
        internal Func<string, string, string> KaeloRoute;
        internal const int PreferredPresencePort = 18082;
        internal const int LastPresencePort = 18090;
        internal const int PreferredDiscoveryPort = 18082;
        internal const int LastDiscoveryPort = 18085;
        internal const int ProtocolVersion = 1;
        internal const int PairingProtocolVersion = 1;
        internal const double PeerTtlSeconds = 35.0;
        internal const double PairingPendingTtlSeconds = 60.0;
        internal const double PairingApprovedTtlSeconds = 45.0;

        private const int MaxHttpHeaderBytes = 16384;
        private const int MaxHttpBodyBytes = 4096;
        private const int MaxUdpPacketBytes = 1024;
        private const int MaxTrackedPeers = 64;
        private const int MaxTrackedPairRequests = 8;
        private const int PairingBodyLimitBytes = 4096;

        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly byte[] HeaderTerminator = { 13, 10, 13, 10 };

        private readonly Func<LanCompanionState> stateProvider;
        private readonly IPAddress bindAddress;
        private readonly TcpListener httpListener;
        private readonly UdpClient udpListener;
        private readonly object sync = new object();
        private readonly HashSet<TcpClient> openSockets = new HashSet<TcpClient>();
        private readonly Dictionary<string, LanPeerInfo> peers =
            new Dictionary<string, LanPeerInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, LanPairRequest> pairRequests =
            new Dictionary<string, LanPairRequest>(StringComparer.OrdinalIgnoreCase);
        private volatile bool stopped;

        internal int PresencePort { get; private set; }
        internal int DiscoveryPort { get; private set; }

        internal bool IsRunning
        {
            get { return !stopped && PresencePort > 0; }
        }

        internal LanCompanionService(Func<LanCompanionState> stateProvider,
            int? preferredPresencePort = null, int? preferredDiscoveryPort = null,
            IPAddress bindAddressOverride = null)
        {
            if (stateProvider == null) throw new ArgumentNullException("stateProvider");
            this.stateProvider = stateProvider;
            bindAddress = bindAddressOverride ?? IPAddress.Any;

            httpListener = StartHttpListener(bindAddress, preferredPresencePort);
            if (httpListener != null)
            {
                PresencePort = ((IPEndPoint)httpListener.LocalEndpoint).Port;
                Task.Run(new Func<Task>(AcceptHttpLoopAsync));
            }

            int udpPort;
            udpListener = StartUdpListener(bindAddress, preferredDiscoveryPort, out udpPort);
            DiscoveryPort = udpPort;
            if (udpListener != null)
            {
                Task.Run(new Func<Task>(ReceiveUdpLoopAsync));
            }
        }

        private static TcpListener StartHttpListener(IPAddress bind, int? preferredOverride)
        {
            if (preferredOverride.HasValue)
            {
                return TryBindTcp(bind, preferredOverride.Value);
            }
            for (int p = PreferredPresencePort; p <= LastPresencePort; p++)
            {
                TcpListener candidate = TryBindTcp(bind, p);
                if (candidate != null) return candidate;
            }
            return TryBindTcp(bind, 0);
        }

        private static TcpListener TryBindTcp(IPAddress bind, int port)
        {
            TcpListener listener = null;
            try
            {
                listener = new TcpListener(bind, port);
                listener.ExclusiveAddressUse = true;
                listener.Start(32);
                return listener;
            }
            catch
            {
                if (listener != null)
                {
                    try { listener.Stop(); } catch { }
                }
                return null;
            }
        }

        private static UdpClient StartUdpListener(IPAddress bind, int? preferredOverride, out int boundPort)
        {
            boundPort = 0;
            if (preferredOverride.HasValue)
            {
                if (preferredOverride.Value < 0) return null;
                UdpClient single = TryBindUdp(bind, preferredOverride.Value);
                if (single != null)
                {
                    boundPort = ((IPEndPoint)single.Client.LocalEndPoint).Port;
                }
                return single;
            }
            for (int p = PreferredDiscoveryPort; p <= LastDiscoveryPort; p++)
            {
                UdpClient candidate = TryBindUdp(bind, p);
                if (candidate != null)
                {
                    boundPort = ((IPEndPoint)candidate.Client.LocalEndPoint).Port;
                    return candidate;
                }
            }
            return null;
        }

        private static UdpClient TryBindUdp(IPAddress bind, int port)
        {
            UdpClient client = null;
            try
            {
                client = new UdpClient();
                client.ExclusiveAddressUse = true;
                client.Client.Bind(new IPEndPoint(bind, port));
                try { client.EnableBroadcast = true; } catch { }
                return client;
            }
            catch
            {
                if (client != null)
                {
                    try { client.Close(); } catch { }
                }
                return null;
            }
        }

        internal List<LanPeerInfo> ActivePeers()
        {
            DateTime now = DateTime.UtcNow;
            var result = new List<LanPeerInfo>();
            lock (sync)
            {
                var expired = new List<string>();
                foreach (var kv in peers)
                {
                    if ((now - kv.Value.LastSeenUtc).TotalSeconds > PeerTtlSeconds)
                    {
                        expired.Add(kv.Key);
                    }
                    else
                    {
                        result.Add(kv.Value.Clone());
                    }
                }
                for (int i = 0; i < expired.Count; i++) peers.Remove(expired[i]);
            }
            return result;
        }

        /// <summary>
        /// Returns the oldest pending pairing request that has not yet been shown in the UI,
        /// marking it prompted so the console only asks once per request.
        /// </summary>
        internal LanPairRequest NextPendingPairingPrompt()
        {
            DateTime now = DateTime.UtcNow;
            lock (sync)
            {
                PrunePairRequestsLocked(now);
                LanPairRequest oldest = null;
                foreach (var kv in pairRequests)
                {
                    LanPairRequest request = kv.Value;
                    if (request == null || request.Prompted) continue;
                    if (!string.Equals(request.Status, "pending", StringComparison.OrdinalIgnoreCase)) continue;
                    if (oldest == null || request.CreatedUtc < oldest.CreatedUtc) oldest = request;
                }
                if (oldest == null) return null;
                oldest.Prompted = true;
                return oldest.Clone();
            }
        }

        /// <summary>Applies the user's decision from the console pairing dialog.</summary>
        internal void ResolvePairing(string requestId, bool allow)
        {
            if (string.IsNullOrWhiteSpace(requestId)) return;
            DateTime now = DateTime.UtcNow;
            lock (sync)
            {
                LanPairRequest request;
                if (!pairRequests.TryGetValue(requestId.Trim(), out request) || request == null) return;
                if (!string.Equals(request.Status, "pending", StringComparison.OrdinalIgnoreCase)) return;
                request.Prompted = true;
                request.ApprovedUtc = now;
                request.Status = allow ? "approved" : "denied";
                request.ExpiresUtc = now.AddSeconds(allow
                    ? PairingApprovedTtlSeconds
                    : 15.0);
            }
        }

        internal static List<LanPeerInfo> MergePeers(IList<string> tcpIps, IList<LanPeerInfo> presencePeers)
        {
            var result = new List<LanPeerInfo>();
            var identifiedIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (presencePeers != null)
            {
                for (int i = 0; i < presencePeers.Count; i++)
                {
                    LanPeerInfo p = presencePeers[i];
                    if (p == null) continue;
                    LanPeerInfo copy = p.Clone();
                    copy.Identified = true;
                    if (!string.IsNullOrWhiteSpace(copy.Ip))
                    {
                        identifiedIps.Add(copy.Ip);
                    }
                    result.Add(copy);
                }
            }

            if (tcpIps != null)
            {
                var seenRaw = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < tcpIps.Count; i++)
                {
                    string ip = (tcpIps[i] ?? "").Trim();
                    if (ip.Length == 0 || identifiedIps.Contains(ip) || !seenRaw.Add(ip)) continue;
                    result.Add(new LanPeerInfo
                    {
                        Ip = ip,
                        DisplayName = ip,
                        DeviceType = LanDeviceType.Unknown,
                        Status = "connected",
                        Identified = false,
                        LastSeenUtc = DateTime.UtcNow
                    });
                }
            }

            result.Sort(delegate(LanPeerInfo left, LanPeerInfo right)
            {
                int byId = right.Identified.CompareTo(left.Identified);
                if (byId != 0) return byId;
                int byName = string.Compare(left.DisplayName ?? "", right.DisplayName ?? "",
                    StringComparison.OrdinalIgnoreCase);
                if (byName != 0) return byName;
                return string.Compare(left.Ip ?? "", right.Ip ?? "", StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }

        internal static string BuildConnectUri(string host, string apiKey, string model,
            int presencePort, int discoveryPort, string hostName)
        {
            string cleanHost = (host ?? "").Trim().TrimEnd('/');
            string cleanKey = (apiKey ?? "").Trim();
            string cleanModel = (model ?? "").Trim();
            string cleanName = (hostName ?? "").Trim();

            var sb = new StringBuilder();
            sb.Append("basalt://connect?v=").Append(ProtocolVersion);
            if (cleanHost.Length > 0)
            {
                sb.Append("&host=").Append(Uri.EscapeDataString(cleanHost));
            }
            if (cleanKey.Length > 0)
            {
                sb.Append("&key=").Append(Uri.EscapeDataString(cleanKey));
            }
            if (cleanModel.Length > 0)
            {
                sb.Append("&model=").Append(Uri.EscapeDataString(cleanModel));
            }
            if (presencePort > 0)
            {
                sb.Append("&pp=").Append(presencePort.ToString(CultureInfo.InvariantCulture));
            }
            if (discoveryPort > 0)
            {
                sb.Append("&dp=").Append(discoveryPort.ToString(CultureInfo.InvariantCulture));
            }
            if (cleanName.Length > 0)
            {
                sb.Append("&name=").Append(Uri.EscapeDataString(cleanName));
            }
            return sb.ToString();
        }

        internal static LanDeviceType NormalizeDeviceType(string rawDeviceType, string app, string os)
        {
            string dt = (rawDeviceType ?? "").Trim().ToLowerInvariant();
            if (dt == "phone" || dt == "mobile" || dt == "smartphone" || dt == "handset" ||
                dt == "android" || dt == "ios" || dt == "iphone")
            {
                return LanDeviceType.Phone;
            }
            if (dt == "tablet" || dt == "ipad" || dt == "pad")
            {
                return LanDeviceType.Tablet;
            }
            if (dt == "desktop" || dt == "pc" || dt == "laptop" || dt == "computer" ||
                dt == "windows" || dt == "mac" || dt == "macos" || dt == "linux")
            {
                return LanDeviceType.Desktop;
            }

            string cleanOs = (os ?? "").Trim().ToLowerInvariant();
            if (cleanOs == "android" || cleanOs == "ios" || cleanOs == "harmonyos")
            {
                return LanDeviceType.Phone;
            }
            if (cleanOs == "ipados")
            {
                return LanDeviceType.Tablet;
            }
            if (cleanOs == "windows" || cleanOs == "macos" || cleanOs == "linux")
            {
                return LanDeviceType.Desktop;
            }

            string cleanApp = (app ?? "").Trim().ToLowerInvariant();
            if (cleanApp == "kaelo")
            {
                return LanDeviceType.Phone;
            }
            return LanDeviceType.Unknown;
        }

        private async Task AcceptHttpLoopAsync()
        {
            while (!stopped)
            {
                TcpClient client = null;
                try
                {
                    client = await httpListener.AcceptTcpClientAsync().ConfigureAwait(false);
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
                TrackSocket(client);
                Task ignored = Task.Run(delegate { return HandleHttpClientAsync(client); });
            }
        }

        private void TrackSocket(TcpClient client)
        {
            bool closeNow = false;
            lock (sync)
            {
                if (stopped) closeNow = true;
                else openSockets.Add(client);
            }
            if (closeNow) SafeClose(client);
        }

        private void UntrackSocket(TcpClient client)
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

        private async Task HandleHttpClientAsync(TcpClient client)
        {
            try
            {
                client.ReceiveTimeout = 8000;
                client.SendTimeout = 8000;
                NetworkStream stream = client.GetStream();
                string remoteIp = ExtractRemoteIp(client.Client.RemoteEndPoint as IPEndPoint);

                Tuple<byte[], byte[]> parsedHead = await ReadHttpHeadAsync(stream, MaxHttpHeaderBytes).ConfigureAwait(false);
                if (parsedHead == null || parsedHead.Item1 == null)
                {
                    return;
                }
                byte[] headBytes = parsedHead.Item1;
                byte[] leftover = parsedHead.Item2;

                string headText = Latin1.GetString(headBytes);
                string[] lines = headText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Length == 0) return;
                string[] reqLine = lines[0].Split(' ');
                if (reqLine.Length != 3)
                {
                    await WriteJsonResponseAsync(stream, "400 Bad Request", "{\"error\":\"bad_request\"}").ConfigureAwait(false);
                    return;
                }

                string method = reqLine[0].ToUpperInvariant();
                string rawTarget = reqLine[1];
                string path = rawTarget;
                string query = "";
                int qIdx = rawTarget.IndexOf('?');
                if (qIdx >= 0)
                {
                    path = rawTarget.Substring(0, qIdx);
                    query = rawTarget.Substring(qIdx + 1);
                }
                path = path.TrimEnd('/');
                if (path.Length == 0) path = "/";

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0) continue;
                    string hName = lines[i].Substring(0, colon).Trim();
                    string hVal = lines[i].Substring(colon + 1).Trim();
                    headers[hName] = hVal;
                }

                if (method == "OPTIONS")
                {
                    // Never grant wildcard CORS to pairing endpoints; native Kaelo clients do not send browser preflights.
                    if (path.StartsWith("/v1/lan/pair", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteJsonResponseAsync(stream, "403 Forbidden",
                            "{\"ok\":false,\"error\":\"cors_disallowed\"}").ConfigureAwait(false);
                        return;
                    }
                    await WriteCorsPreflightAsync(stream).ConfigureAwait(false);
                    return;
                }

                LanCompanionState state = SafeState();
                // First-party pairing endpoints are reachable before the API key is known:
                // they never disclose the key until the console operator approves the request.
                if (path.StartsWith("/v1/lan/pair", StringComparison.OrdinalIgnoreCase) &&
                    IsBrowserCrossOriginRequest(headers))
                {
                    await WriteJsonResponseAsync(stream, "403 Forbidden",
                        "{\"ok\":false,\"error\":\"cross_origin_disallowed\"}").ConfigureAwait(false);
                    return;
                }
                if (method == "POST" && path == "/v1/lan/pair/request")
                {
                    await HandlePairRequestAsync(stream, remoteIp, state, headers, leftover).ConfigureAwait(false);
                    return;
                }
                if (method == "GET" && path == "/v1/lan/pair/status")
                {
                    await HandlePairStatusAsync(stream, remoteIp, state, query).ConfigureAwait(false);
                    return;
                }
                if (method == "DELETE" && path == "/v1/lan/pair/request")
                {
                    CancelPairing(remoteIp, ParseQueryParam(query, "request_id"),
                        ParseQueryParam(query, "client_id"));
                    await WriteJsonResponseAsync(stream, "200 OK", "{\"ok\":true}").ConfigureAwait(false);
                    return;
                }

                string authHeader;
                headers.TryGetValue("Authorization", out authHeader);
                if (!IsAuthorized(authHeader, state.ApiKey))
                {
                    await WriteJsonResponseAsync(stream, "401 Unauthorized", "{\"error\":\"unauthorized\"}").ConfigureAwait(false);
                    return;
                }

                if (method == "GET" && rawTarget == "/v1/lan/kaelo-route")
                {
                    string id, nonce;
                    headers.TryGetValue("X-Kaelo-Device", out id);
                    headers.TryGetValue("X-Kaelo-Nonce", out nonce);
                    var route = KaeloRoute;
                    string reply = route == null ? null : route(id, nonce);
                    await WriteJsonResponseAsync(stream, reply == null ? "404 Not Found" : "200 OK",
                        reply ?? "{\"error\":\"route_unavailable\"}").ConfigureAwait(false);
                    return;
                }
                if (method == "GET" && (path == "/v1/lan/info" || path == "/v1/info"))
                {
                    string json = BuildInfoJson(state, false, false);
                    await WriteJsonResponseAsync(stream, "200 OK", json).ConfigureAwait(false);
                    return;
                }

                if (method == "POST" && path == "/v1/lan/presence")
                {
                    int contentLen = 0;
                    string lenStr;
                    if (headers.TryGetValue("Content-Length", out lenStr))
                    {
                        if (!int.TryParse(lenStr, NumberStyles.None, CultureInfo.InvariantCulture, out contentLen) ||
                            contentLen < 0 || contentLen > MaxHttpBodyBytes)
                        {
                            await WriteJsonResponseAsync(stream, "413 Payload Too Large", "{\"error\":\"payload_too_large\"}").ConfigureAwait(false);
                            return;
                        }
                    }

                    byte[] bodyBytes = await ReadExactBodyAsync(stream, leftover, contentLen).ConfigureAwait(false);
                    if (bodyBytes == null)
                    {
                        await WriteJsonResponseAsync(stream, "400 Bad Request", "{\"error\":\"incomplete_body\"}").ConfigureAwait(false);
                        return;
                    }

                    string bodyText = Utf8NoBom.GetString(bodyBytes).Trim();
                    Dictionary<string, object> payload = ParseJsonObject(bodyText);
                    if (payload == null)
                    {
                        await WriteJsonResponseAsync(stream, "400 Bad Request", "{\"error\":\"invalid_json\"}").ConfigureAwait(false);
                        return;
                    }

                    RecordPresence(remoteIp, payload);
                    string json = BuildInfoJson(state, false, true);
                    await WriteJsonResponseAsync(stream, "200 OK", json).ConfigureAwait(false);
                    return;
                }

                if (method == "DELETE" && path == "/v1/lan/presence")
                {
                    string clientId = ParseQueryParam(query, "client_id");
                    RemovePresence(remoteIp, clientId);
                    await WriteJsonResponseAsync(stream, "200 OK", "{\"ok\":true}").ConfigureAwait(false);
                    return;
                }

                await WriteJsonResponseAsync(stream, "404 Not Found", "{\"error\":\"not_found\"}").ConfigureAwait(false);
            }
            catch
            {
            }
            finally
            {
                UntrackSocket(client);
            }
        }

        private static bool IsBrowserCrossOriginRequest(Dictionary<string, string> headers)
        {
            if (headers == null) return false;
            string origin;
            if (headers.TryGetValue("Origin", out origin) && !string.IsNullOrWhiteSpace(origin))
            {
                return true;
            }
            string fetchSite;
            if (headers.TryGetValue("Sec-Fetch-Site", out fetchSite) &&
                (string.Equals(fetchSite, "cross-site", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(fetchSite, "same-site", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
            return false;
        }

        private async Task HandlePairRequestAsync(NetworkStream stream, string remoteIp,
            LanCompanionState state, Dictionary<string, string> headers, byte[] leftover)
        {
            if (!state.LanActive || string.IsNullOrWhiteSpace(state.ApiKey))
            {
                await WriteJsonResponseAsync(stream, "403 Forbidden",
                    "{\"ok\":false,\"error\":\"pairing_inactive\"}").ConfigureAwait(false);
                return;
            }

            int contentLen = 0;
            string lenStr;
            if (headers.TryGetValue("Content-Length", out lenStr))
            {
                if (!int.TryParse(lenStr, NumberStyles.None, CultureInfo.InvariantCulture, out contentLen) ||
                    contentLen < 0 || contentLen > PairingBodyLimitBytes)
                {
                    await WriteJsonResponseAsync(stream, "413 Payload Too Large",
                        "{\"ok\":false,\"error\":\"payload_too_large\"}").ConfigureAwait(false);
                    return;
                }
            }
            byte[] bodyBytes = await ReadExactBodyAsync(stream, leftover, contentLen).ConfigureAwait(false);
            if (bodyBytes == null)
            {
                await WriteJsonResponseAsync(stream, "400 Bad Request",
                    "{\"ok\":false,\"error\":\"incomplete_body\"}").ConfigureAwait(false);
                return;
            }
            Dictionary<string, object> payload = ParseJsonObject(Utf8NoBom.GetString(bodyBytes).Trim());
            if (payload == null)
            {
                await WriteJsonResponseAsync(stream, "400 Bad Request",
                    "{\"ok\":false,\"error\":\"invalid_json\"}").ConfigureAwait(false);
                return;
            }

            string app = SanitizeText(ReadString(payload, "app", 24), 24);
            string clientId = SanitizeText(ReadString(payload, "client_id", 48), 48);
            if (app.Length == 0 || clientId.Length == 0)
            {
                await WriteJsonResponseAsync(stream, "400 Bad Request",
                    "{\"ok\":false,\"error\":\"bad_request\"}").ConfigureAwait(false);
                return;
            }
            string name = SanitizeText(ReadString(payload, "name", 32), 32);
            if (name.Length == 0) name = app;
            string deviceTypeRaw = SanitizeText(ReadString(payload, "device_type", 20), 20);
            string deviceModel = SanitizeText(ReadString(payload, "device_model", 40), 40);
            string os = SanitizeText(ReadString(payload, "os", 20), 20);
            string appVersion = SanitizeText(ReadString(payload, "app_version", 24), 24);

            // Pairing is a first-party kaelo <-> Basalt Console adaptation only.
            // Other computers/apps never trigger a prompt and must keep using address + API key.
            if (!IsKaeloPairingRequest(app, name, deviceTypeRaw, os, clientId,
                ReadPairingInt(payload, "protocol"), ReadPairingInt(payload, "pairing_version")))
            {
                await WriteJsonResponseAsync(stream, "403 Forbidden",
                    "{\"ok\":false,\"error\":\"pairing_only_kaelo\"}").ConfigureAwait(false);
                return;
            }

            DateTime now = DateTime.UtcNow;
            string responseJson = null;
            bool queueFull = false;
            lock (sync)
            {
                PrunePairRequestsLocked(now);
                LanPairRequest existing = null;
                foreach (var kv in pairRequests)
                {
                    LanPairRequest candidate = kv.Value;
                    if (candidate == null) continue;
                    if (!string.Equals(candidate.Status, "pending", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.Equals(candidate.RemoteIp, remoteIp, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.Equals(candidate.ClientId, clientId, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.Equals(candidate.App, app, StringComparison.OrdinalIgnoreCase)) continue;
                    existing = candidate;
                    break;
                }
                if (existing == null)
                {
                    if (pairRequests.Count >= MaxTrackedPairRequests && !RemoveOldestEvictablePairRequestLocked())
                    {
                        queueFull = true;
                    }
                    else
                    {
                        LanPairRequest request = new LanPairRequest
                        {
                            RequestId = NewPairToken(16),
                            RemoteIp = remoteIp ?? "",
                            App = app,
                            ClientId = clientId,
                            DisplayName = name,
                            DeviceModel = deviceModel,
                            Os = os,
                            AppVersion = appVersion,
                            VerifyCode = NewVerifyCode(),
                            Status = "pending",
                            Prompted = false,
                            CreatedUtc = now,
                            ExpiresUtc = now.AddSeconds(PairingPendingTtlSeconds)
                        };
                        pairRequests[request.RequestId] = request;
                        existing = request;
                    }
                }
                if (!queueFull) responseJson = BuildPairPendingJson(existing, state, now);
            }
            if (queueFull)
            {
                await WriteJsonResponseAsync(stream, "429 Too Many Requests",
                    "{\"ok\":false,\"error\":\"pairing_busy\"}").ConfigureAwait(false);
                return;
            }
            await WriteJsonResponseAsync(stream, "200 OK", responseJson).ConfigureAwait(false);
        }

        private async Task HandlePairStatusAsync(NetworkStream stream, string remoteIp,
            LanCompanionState state, string query)
        {
            string requestId = ParseQueryParam(query, "request_id");
            string clientId = ParseQueryParam(query, "client_id");
            DateTime now = DateTime.UtcNow;
            string json;
            lock (sync)
            {
                PrunePairRequestsLocked(now);
                LanPairRequest request = null;
                if (requestId.Length > 0 && clientId.Length > 0)
                {
                    pairRequests.TryGetValue(requestId, out request);
                    if (request != null &&
                        (!string.Equals(request.RemoteIp, remoteIp, StringComparison.OrdinalIgnoreCase) ||
                         !string.Equals(request.ClientId, clientId, StringComparison.OrdinalIgnoreCase)))
                    {
                        request = null;
                    }
                }
                if (request == null)
                {
                    json = BuildPairStatusOnlyJson("expired");
                }
                else if (string.Equals(request.Status, "pending", StringComparison.OrdinalIgnoreCase))
                {
                    json = BuildPairPendingJson(request, state, now);
                }
                else if (string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase))
                {
                    json = BuildPairApprovedJson(request, state, now);
                    // Single-use delivery: remove approved record immediately so plaintext API key cannot be re-fetched.
                    pairRequests.Remove(request.RequestId);
                }
                else if (string.Equals(request.Status, "denied", StringComparison.OrdinalIgnoreCase))
                {
                    json = BuildPairStatusOnlyJson("denied");
                }
                else
                {
                    json = BuildPairStatusOnlyJson("expired");
                }
            }
            await WriteJsonResponseAsync(stream, "200 OK", json).ConfigureAwait(false);
        }

        private void CancelPairing(string remoteIp, string requestId, string clientId)
        {
            if (string.IsNullOrWhiteSpace(requestId) || string.IsNullOrWhiteSpace(clientId)) return;
            lock (sync)
            {
                LanPairRequest request;
                if (!pairRequests.TryGetValue(requestId.Trim(), out request) || request == null) return;
                if (!string.Equals(request.RemoteIp, remoteIp, StringComparison.OrdinalIgnoreCase)) return;
                if (!string.Equals(request.ClientId, clientId.Trim(), StringComparison.OrdinalIgnoreCase)) return;
                pairRequests.Remove(request.RequestId);
            }
        }

        private void PrunePairRequestsLocked(DateTime now)
        {
            if (pairRequests.Count == 0) return;
            var expired = new List<string>();
            foreach (var kv in pairRequests)
            {
                LanPairRequest request = kv.Value;
                if (request == null || now > request.ExpiresUtc) expired.Add(kv.Key);
            }
            for (int i = 0; i < expired.Count; i++) pairRequests.Remove(expired[i]);
        }

        private bool RemoveOldestEvictablePairRequestLocked()
        {
            string oldestKey = null;
            DateTime oldestTime = DateTime.MaxValue;
            foreach (var kv in pairRequests)
            {
                LanPairRequest req = kv.Value;
                if (req == null) continue;
                // Never evict an active prompted dialog or an approved session awaiting pickup.
                if (req.Prompted || string.Equals(req.Status, "approved", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (req.CreatedUtc < oldestTime)
                {
                    oldestTime = req.CreatedUtc;
                    oldestKey = kv.Key;
                }
            }
            if (oldestKey == null) return false;
            pairRequests.Remove(oldestKey);
            return true;
        }

        private string BuildPairPendingJson(LanPairRequest request, LanCompanionState state, DateTime now)
        {
            var dict = new Dictionary<string, object>();
            dict["ok"] = true;
            dict["status"] = "pending";
            dict["request_id"] = request.RequestId ?? "";
            dict["verify_code"] = request.VerifyCode ?? "";
            dict["expires_in"] = Math.Max(0, (int)Math.Ceiling((request.ExpiresUtc - now).TotalSeconds));
            dict["pairing_version"] = PairingProtocolVersion;
            dict["protocol"] = ProtocolVersion;
            dict["api_port"] = state.ApiPort;
            dict["model"] = state.ModelName ?? "";
            dict["host_name"] = state.HostName ?? "";
            dict["presence_port"] = PresencePort;
            dict["discovery_port"] = DiscoveryPort;
            return new JavaScriptSerializer().Serialize(dict);
        }

        private string BuildPairApprovedJson(LanPairRequest request, LanCompanionState state, DateTime now)
        {
            var addresses = LanShareNetwork.Addresses();
            string primaryIp = addresses.Count > 0 ? addresses[0].Address : "";
            string apiHost = primaryIp.Length > 0 ? "http://" + primaryIp + ":" + state.ApiPort : "";
            string apiBase = apiHost.Length > 0 ? apiHost + "/v1" : "";
            var dict = new Dictionary<string, object>();
            dict["ok"] = true;
            dict["status"] = "approved";
            dict["request_id"] = request.RequestId ?? "";
            dict["expires_in"] = Math.Max(0, (int)Math.Ceiling((request.ExpiresUtc - now).TotalSeconds));
            dict["pairing_version"] = PairingProtocolVersion;
            dict["protocol"] = ProtocolVersion;
            dict["api_key"] = (state.ApiKey ?? "").Trim();
            dict["api_port"] = state.ApiPort;
            dict["api_host"] = apiHost;
            dict["api_base"] = apiBase;
            dict["model"] = state.ModelName ?? "";
            dict["host_name"] = state.HostName ?? "";
            dict["presence_port"] = PresencePort;
            dict["discovery_port"] = DiscoveryPort;
            return new JavaScriptSerializer().Serialize(dict);
        }

        private static string BuildPairStatusOnlyJson(string status)
        {
            var dict = new Dictionary<string, object>();
            dict["ok"] = status == "pending" || status == "approved";
            dict["status"] = status ?? "expired";
            dict["pairing_version"] = PairingProtocolVersion;
            return new JavaScriptSerializer().Serialize(dict);
        }

        private static string NewPairToken(int byteCount)
        {
            byte[] bytes = new byte[byteCount];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            var sb = new StringBuilder(byteCount * 2);
            for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private static string NewVerifyCode()
        {
            byte[] bytes = new byte[4];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            uint value = BitConverter.ToUInt32(bytes, 0);
            int code = 100000 + (int)(value % 900000u);
            return code.ToString(CultureInfo.InvariantCulture);
        }

        private async Task ReceiveUdpLoopAsync()
        {
            while (!stopped)
            {
                UdpReceiveResult received = default(UdpReceiveResult);
                bool failed = false;
                try
                {
                    received = await udpListener.ReceiveAsync().ConfigureAwait(false);
                }
                catch
                {
                    failed = true;
                }
                if (failed)
                {
                    if (stopped) break;
                    await Task.Delay(100).ConfigureAwait(false);
                    continue;
                }

                try
                {
                    byte[] data = received.Buffer;
                    if (data == null || data.Length == 0 || data.Length > MaxUdpPacketBytes) continue;
                    string text = Utf8NoBom.GetString(data).Trim();
                    if (!IsDiscoveryProbe(text)) continue;

                    LanCompanionState state = SafeState();
                    if (!state.LanActive) continue;

                    string replyJson = BuildInfoJson(state, true, false);
                    byte[] replyBytes = Utf8NoBom.GetBytes(replyJson);
                    await udpListener.SendAsync(replyBytes, replyBytes.Length, received.RemoteEndPoint)
                        .ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }

        private static bool IsDiscoveryProbe(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (text.StartsWith("BASALT_DISCOVER", StringComparison.OrdinalIgnoreCase)) return true;
            if (text[0] != '{') return false;
            Dictionary<string, object> obj = ParseJsonObject(text);
            if (obj == null) return false;
            string type = ReadString(obj, "type", 32);
            if (string.Equals(type, "basalt_discover", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(type, "discover", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            object disc;
            if (obj.TryGetValue("discover", out disc) && disc is bool && (bool)disc)
            {
                return true;
            }
            return false;
        }

        private void RecordPresence(string remoteIp, Dictionary<string, object> payload)
        {
            string app = SanitizeText(ReadString(payload, "app", 24), 24);
            string name = SanitizeText(ReadString(payload, "name", 32), 32);
            if (name.Length == 0) name = SanitizeText(ReadString(payload, "display_name", 32), 32);
            string clientId = SanitizeText(ReadString(payload, "client_id", 48), 48);
            string deviceTypeRaw = SanitizeText(ReadString(payload, "device_type", 20), 20);
            string deviceModel = SanitizeText(ReadString(payload, "device_model", 40), 40);
            string os = SanitizeText(ReadString(payload, "os", 20), 20);
            string appVersion = SanitizeText(ReadString(payload, "app_version", 24), 24);
            string status = SanitizeText(ReadString(payload, "status", 20), 20).ToLowerInvariant();
            if (status.Length == 0) status = "connected";

            string key = PeerKey(remoteIp, clientId, app);
            if (status == "offline" || status == "disconnected")
            {
                RemovePresence(remoteIp, clientId);
                return;
            }

            if (status != "connected" && status != "idle" && status != "generating")
            {
                status = "connected";
            }

            LanDeviceType deviceType = NormalizeDeviceType(deviceTypeRaw, app, os);
            string displayName = name.Length > 0 ? name : (app.Length > 0 ? app : remoteIp);

            var info = new LanPeerInfo
            {
                Ip = remoteIp,
                ClientId = clientId,
                App = app,
                DisplayName = displayName,
                DeviceType = deviceType,
                DeviceModel = deviceModel,
                Os = os,
                AppVersion = appVersion,
                Status = status,
                Identified = true,
                LastSeenUtc = DateTime.UtcNow
            };

            lock (sync)
            {
                PruneExpiredLocked(info.LastSeenUtc);
                if (!peers.ContainsKey(key) && peers.Count >= MaxTrackedPeers)
                {
                    RemoveOldestLocked();
                }
                peers[key] = info;
            }
        }

        private void RemovePresence(string remoteIp, string clientId)
        {
            string cleanClientId = SanitizeText(clientId ?? "", 48);
            lock (sync)
            {
                var toRemove = new List<string>();
                foreach (var kv in peers)
                {
                    if (!string.Equals(kv.Value.Ip, remoteIp, StringComparison.OrdinalIgnoreCase)) continue;
                    if (cleanClientId.Length == 0 ||
                        string.Equals(kv.Value.ClientId, cleanClientId, StringComparison.OrdinalIgnoreCase))
                    {
                        toRemove.Add(kv.Key);
                    }
                }
                for (int i = 0; i < toRemove.Count; i++) peers.Remove(toRemove[i]);
            }
        }

        private void PruneExpiredLocked(DateTime now)
        {
            var expired = new List<string>();
            foreach (var kv in peers)
            {
                if ((now - kv.Value.LastSeenUtc).TotalSeconds > PeerTtlSeconds)
                {
                    expired.Add(kv.Key);
                }
            }
            for (int i = 0; i < expired.Count; i++) peers.Remove(expired[i]);
        }

        private void RemoveOldestLocked()
        {
            string oldestKey = null;
            DateTime oldestTime = DateTime.MaxValue;
            foreach (var kv in peers)
            {
                if (kv.Value.LastSeenUtc < oldestTime)
                {
                    oldestTime = kv.Value.LastSeenUtc;
                    oldestKey = kv.Key;
                }
            }
            if (oldestKey != null) peers.Remove(oldestKey);
        }

        private static string PeerKey(string remoteIp, string clientId, string app)
        {
            string id = !string.IsNullOrWhiteSpace(clientId)
                ? clientId
                : (!string.IsNullOrWhiteSpace(app) ? app : "default");
            return (remoteIp ?? "") + "|" + id;
        }

        private LanCompanionState SafeState()
        {
            LanCompanionState s = null;
            try { s = stateProvider(); } catch { }
            if (s == null) s = new LanCompanionState();
            if (s.ApiPort <= 0) s.ApiPort = ServerEndpoint.Port;
            if (string.IsNullOrWhiteSpace(s.HostName))
            {
                try { s.HostName = Environment.MachineName; } catch { s.HostName = "Basalt-PC"; }
            }
            return s;
        }

        private string BuildInfoJson(LanCompanionState state, bool forUdpAnnounce, bool includeOk)
        {
            var addresses = LanShareNetwork.Addresses();
            string primaryIp = addresses.Count > 0 ? addresses[0].Address : "";
            var ips = new List<string>();
            for (int i = 0; i < addresses.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(addresses[i].Address))
                {
                    ips.Add(addresses[i].Address);
                }
            }
            string apiHost = primaryIp.Length > 0 ? "http://" + primaryIp + ":" + state.ApiPort : "";
            string apiBase = apiHost.Length > 0 ? apiHost + "/v1" : "";

            var dict = new Dictionary<string, object>();
            if (forUdpAnnounce) dict["type"] = "basalt_announce";
            if (includeOk)
            {
                dict["ok"] = true;
                dict["ttl_s"] = (int)PeerTtlSeconds;
            }
            dict["service"] = "basalt-console";
            dict["protocol"] = ProtocolVersion;
            dict["host_name"] = state.HostName ?? "";
            dict["ip"] = primaryIp;
            dict["ips"] = ips;
            dict["api_port"] = state.ApiPort;
            dict["api_host"] = apiHost;
            dict["api_base"] = apiBase;
            dict["chat_path"] = LanShareNetwork.ChatPath;
            dict["presence_port"] = PresencePort;
            dict["discovery_port"] = DiscoveryPort;
            dict["presence_path"] = "/v1/lan/presence";
            dict["info_path"] = "/v1/lan/info";
            dict["model"] = state.ModelName ?? "";
            dict["running"] = state.Running;
            if (state.Running && !string.IsNullOrWhiteSpace(state.ModelName))
            {
                if (state.ModelContext > 0) dict["model_context"] = state.ModelContext;
                if (state.SupportsVision.HasValue) dict["supports_vision"] = state.SupportsVision.Value;
                if (state.SupportsTools.HasValue) dict["supports_tools"] = state.SupportsTools.Value;
                if (state.SupportsReasoning.HasValue) dict["supports_reasoning"] = state.SupportsReasoning.Value;
            }
            dict["lan_active"] = state.LanActive;
            dict["auth_required"] = true;
            dict["pairing"] = true;
            dict["pairing_version"] = PairingProtocolVersion;

            var serializer = new JavaScriptSerializer();
            return serializer.Serialize(dict);
        }

        private static bool IsAuthorized(string authHeader, string expectedKey)
        {
            string key = (expectedKey ?? "").Trim();
            if (key.Length == 0 || string.IsNullOrWhiteSpace(authHeader)) return false;
            const string prefix = "Bearer ";
            if (!authHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            string token = authHeader.Substring(prefix.Length).Trim();
            return ConstantTimeEquals(token, key);
        }

        private static bool ConstantTimeEquals(string a, string b)
        {
            byte[] ba = Utf8NoBom.GetBytes(a ?? "");
            byte[] bb = Utf8NoBom.GetBytes(b ?? "");
            int diff = ba.Length ^ bb.Length;
            int minLen = Math.Min(ba.Length, bb.Length);
            for (int i = 0; i < minLen; i++)
            {
                diff |= ba[i] ^ bb[i];
            }
            return diff == 0 && ba.Length > 0;
        }

        private static string ExtractRemoteIp(IPEndPoint remote)
        {
            if (remote == null || remote.Address == null) return "unknown";
            IPAddress addr = remote.Address;
            if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
            return addr.ToString();
        }

        private static Dictionary<string, object> ParseJsonObject(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var serializer = new JavaScriptSerializer();
                return serializer.DeserializeObject(json) as Dictionary<string, object>;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsKaeloPairingRequest(string app, string name, string deviceType, string os,
            string clientId, int protocol, int pairingVersion)
        {
            if (protocol != ProtocolVersion || pairingVersion != PairingProtocolVersion) return false;
            if (!string.Equals((app ?? "").Trim(), "kaelo", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals((name ?? "").Trim(), "kaelo", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals((deviceType ?? "").Trim(), "phone", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals((os ?? "").Trim(), "android", StringComparison.OrdinalIgnoreCase)) return false;
            string id = (clientId ?? "").Trim();
            if (id.Length != 22 || !id.StartsWith("kaelo-", StringComparison.Ordinal)) return false;
            for (int i = 6; i < id.Length; i++)
            {
                char c = id[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            }
            return true;
        }

        private static int ReadPairingInt(Dictionary<string, object> obj, string key)
        {
            object val;
            if (obj == null || !obj.TryGetValue(key, out val) || val == null) return 0;
            int parsed;
            return int.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) ? parsed : 0;
        }

        private static string ReadString(Dictionary<string, object> obj, string key, int maxLen)
        {
            object val;
            if (obj == null || !obj.TryGetValue(key, out val) || val == null) return "";
            string s = Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
            return s.Length > maxLen ? s.Substring(0, maxLen) : s;
        }

        private static string SanitizeText(string text, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var sb = new StringBuilder(Math.Min(text.Length, maxLen));
            for (int i = 0; i < text.Length && sb.Length < maxLen; i++)
            {
                char c = text[i];
                if (char.IsControl(c)) continue;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        private static string ParseQueryParam(string query, string key)
        {
            if (string.IsNullOrWhiteSpace(query) || string.IsNullOrWhiteSpace(key)) return "";
            string[] parts = query.Split('&');
            for (int i = 0; i < parts.Length; i++)
            {
                int eq = parts[i].IndexOf('=');
                string k = eq >= 0 ? parts[i].Substring(0, eq) : parts[i];
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                {
                    string v = eq >= 0 ? parts[i].Substring(eq + 1) : "";
                    try { return Uri.UnescapeDataString(v.Replace('+', ' ')); } catch { return v; }
                }
            }
            return "";
        }

        private static async Task<Tuple<byte[], byte[]>> ReadHttpHeadAsync(Stream stream, int limit)
        {
            var head = new MemoryStream(1024);
            byte[] buf = new byte[4096];
            int matched = 0;
            while (true)
            {
                int read = await stream.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                if (read <= 0) return null;
                for (int i = 0; i < read; i++)
                {
                    byte b = buf[i];
                    head.WriteByte(b);
                    if (b == HeaderTerminator[matched])
                    {
                        matched++;
                        if (matched == 4)
                        {
                            int extraLen = read - i - 1;
                            byte[] extra = new byte[extraLen];
                            if (extraLen > 0) Buffer.BlockCopy(buf, i + 1, extra, 0, extraLen);
                            return Tuple.Create(head.ToArray(), extra);
                        }
                    }
                    else
                    {
                        matched = b == 13 ? 1 : 0;
                    }
                    if (head.Length >= limit) return null;
                }
            }
        }

        private static async Task<byte[]> ReadExactBodyAsync(Stream stream, byte[] leftover, int contentLength)
        {
            if (contentLength <= 0) return new byte[0];
            byte[] body = new byte[contentLength];
            int copied = 0;
            if (leftover != null && leftover.Length > 0)
            {
                int take = Math.Min(contentLength, leftover.Length);
                Buffer.BlockCopy(leftover, 0, body, 0, take);
                copied = take;
            }
            while (copied < contentLength)
            {
                int read = await stream.ReadAsync(body, copied, contentLength - copied).ConfigureAwait(false);
                if (read <= 0) return null;
                copied += read;
            }
            return body;
        }

        private static async Task WriteCorsPreflightAsync(NetworkStream stream)
        {
            string resp =
                "HTTP/1.1 204 No Content\r\n" +
                "Content-Length: 0\r\n" +
                "Connection: close\r\n\r\n";
            byte[] bytes = Latin1.GetBytes(resp);
            await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        private static async Task WriteJsonResponseAsync(NetworkStream stream, string status, string json)
        {
            byte[] body = Utf8NoBom.GetBytes(json ?? "{}");
            string head =
                "HTTP/1.1 " + status + "\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                "Cache-Control: no-store\r\n" +
                "Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" +
                "Connection: close\r\n\r\n";
            byte[] headBytes = Latin1.GetBytes(head);
            await stream.WriteAsync(headBytes, 0, headBytes.Length).ConfigureAwait(false);
            await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        public void Dispose()
        {
            List<TcpClient> sockets;
            lock (sync)
            {
                if (stopped) return;
                stopped = true;
                sockets = new List<TcpClient>(openSockets);
                openSockets.Clear();
                peers.Clear();
                pairRequests.Clear();
            }
            if (httpListener != null)
            {
                try { httpListener.Stop(); } catch { }
            }
            if (udpListener != null)
            {
                try { udpListener.Close(); } catch { }
            }
            for (int i = 0; i < sockets.Count; i++) SafeClose(sockets[i]);
        }
    }
}
