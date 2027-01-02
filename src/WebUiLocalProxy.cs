using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace BasaltLauncher
{
    /// <summary>
    /// Loopback-only HTTP relay behind the console's "open Web UI" action.
    /// Once LAN sharing is on, the engine asks every request for the API key,
    /// including requests from this PC, so a browser opened on
    /// http://127.0.0.1:8081/ lands on the key screen. This relay listens on
    /// 127.0.0.1 only, rejects cross-site traffic, and adds the current LAN key
    /// to same-origin requests before passing them to the running service.
    /// The engine's own authentication is unchanged: other devices and a
    /// directly opened page still need the key.
    /// </summary>
    internal sealed class WebUiLocalProxy : IDisposable
    {
        // Stable loopback port so Web UI bookmarks and tabs keep working while
        // the console runs; an ephemeral port is used if it is already taken.
        internal const int PreferredPort = 18081;
        private const int HeaderLimit = 65536;

        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        private static readonly byte[] HeaderTerminator = { 13, 10, 13, 10 };

        private readonly TcpListener listener;
        private readonly Func<string> keyProvider;
        private readonly object sync = new object();
        private readonly HashSet<TcpClient> sockets = new HashSet<TcpClient>();
        private volatile bool stopped;

        internal int Port { get; private set; }

        internal string Url
        {
            get { return "http://127.0.0.1:" + Port + "/"; }
        }

        internal WebUiLocalProxy(Func<string> keyProvider)
        {
            if (keyProvider == null) throw new ArgumentNullException("keyProvider");
            this.keyProvider = keyProvider;
            listener = StartListener();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task.Run(new Func<Task>(AcceptLoopAsync));
        }

        private static TcpListener StartListener()
        {
            try
            {
                var fixedListener = new TcpListener(IPAddress.Loopback, PreferredPort);
                fixedListener.ExclusiveAddressUse = true;
                fixedListener.Start(32);
                return fixedListener;
            }
            catch (SocketException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.ExclusiveAddressUse = true;
            listener.Start(32);
            return listener;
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

        private async Task HandleAsync(TcpClient client)
        {
            TcpClient upstream = null;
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
                    await RejectAsync(clientStream, "400 Bad Request").ConfigureAwait(false);
                    return;
                }
                string method = requestLine[0];
                string target = requestLine[1];

                var headers = new List<string>();
                for (int i = 1; i < lines.Length; i++)
                {
                    if (lines[i].Length == 0) continue;
                    if (lines[i][0] == ' ' || lines[i][0] == '\t')
                    {
                        await RejectAsync(clientStream, "400 Bad Request").ConfigureAwait(false);
                        return;
                    }
                    headers.Add(lines[i]);
                }

                if (HeaderCount(headers, "Host") != 1 ||
                    HeaderCount(headers, "Origin") > 1 ||
                    HeaderCount(headers, "Sec-Fetch-Site") > 1 ||
                    HeaderCount(headers, "Content-Length") > 1 ||
                    HeaderCount(headers, "Transfer-Encoding") > 1)
                {
                    await RejectAsync(clientStream, "400 Bad Request").ConfigureAwait(false);
                    return;
                }

                // Only this relay's own page may talk to it. The Host header
                // pins the loopback authority (blocks DNS rebinding) and the
                // Origin / Sec-Fetch-Site checks keep other websites and other
                // local dev ports (same-site) from borrowing the injected key.
                string host = HeaderValue(headers, "Host");
                if (host == null || !IsRelayHost(host)) 
                {
                    await RejectAsync(clientStream, "403 Forbidden").ConfigureAwait(false);
                    return;
                }
                string fetchSite = HeaderValue(headers, "Sec-Fetch-Site");
                if (fetchSite != null &&
                    !string.Equals(fetchSite, "same-origin", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(fetchSite, "none", StringComparison.OrdinalIgnoreCase))
                {
                    await RejectAsync(clientStream, "403 Forbidden").ConfigureAwait(false);
                    return;
                }
                string origin = HeaderValue(headers, "Origin");
                if (origin != null)
                {
                    string originHost = HostOfOrigin(origin);
                    if (originHost == null || !IsRelayHost(originHost))
                    {
                        await RejectAsync(clientStream, "403 Forbidden").ConfigureAwait(false);
                        return;
                    }
                }
                if (HeaderValue(headers, "Upgrade") != null)
                {
                    await RejectAsync(clientStream, "400 Bad Request").ConfigureAwait(false);
                    return;
                }

                string transferEncoding = HeaderValue(headers, "Transfer-Encoding");
                string contentLengthHeader = HeaderValue(headers, "Content-Length");
                bool chunked = transferEncoding != null &&
                    transferEncoding.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0;
                if ((transferEncoding != null && !chunked) || (chunked && contentLengthHeader != null))
                {
                    await RejectAsync(clientStream, "400 Bad Request").ConfigureAwait(false);
                    return;
                }
                long contentLength = 0;
                if (!chunked && contentLengthHeader != null &&
                    (!long.TryParse(contentLengthHeader, NumberStyles.None,
                        CultureInfo.InvariantCulture, out contentLength) || contentLength < 0))
                {
                    await RejectAsync(clientStream, "400 Bad Request").ConfigureAwait(false);
                    return;
                }
                string expect = HeaderValue(headers, "Expect");
                if (expect != null &&
                    expect.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    byte[] cont = Latin1.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    await clientStream.WriteAsync(cont, 0, cont.Length).ConfigureAwait(false);
                    await clientStream.FlushAsync().ConfigureAwait(false);
                }

                upstream = new TcpClient();
                try { upstream.NoDelay = true; } catch { }
                bool connected = true;
                try
                {
                    await upstream.ConnectAsync(IPAddress.Loopback, ServerEndpoint.Port)
                        .ConfigureAwait(false);
                }
                catch
                {
                    connected = false;
                }
                if (!connected)
                {
                    await RejectAsync(clientStream, "502 Bad Gateway").ConfigureAwait(false);
                    return;
                }
                Track(upstream);
                NetworkStream upstreamStream = upstream.GetStream();

                var request = new StringBuilder();
                request.Append(method).Append(' ').Append(target).Append(" HTTP/1.1\r\n");
                string key = (keyProvider() ?? "").Trim();
                for (int i = 0; i < headers.Count; i++)
                {
                    int colon = headers[i].IndexOf(':');
                    string name = colon > 0 ? headers[i].Substring(0, colon).Trim() : "";
                    if (SkipRequestHeader(name)) continue;
                    request.Append(headers[i]).Append("\r\n");
                }
                if (key.Length > 0)
                {
                    request.Append("Authorization: Bearer ").Append(key).Append("\r\n");
                }
                request.Append("Connection: close\r\n\r\n");
                byte[] requestBytes = Latin1.GetBytes(request.ToString());
                await upstreamStream.WriteAsync(requestBytes, 0, requestBytes.Length)
                    .ConfigureAwait(false);
                if (chunked)
                {
                    await reader.CopyChunkedAsync(upstreamStream).ConfigureAwait(false);
                }
                else if (contentLength > 0)
                {
                    await reader.CopyBytesAsync(contentLength, upstreamStream).ConfigureAwait(false);
                }
                await upstreamStream.FlushAsync().ConfigureAwait(false);

                byte[] relay = new byte[16384];
                while (true)
                {
                    int read;
                    try
                    {
                        read = await upstreamStream.ReadAsync(relay, 0, relay.Length)
                            .ConfigureAwait(false);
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
            catch
            {
            }
            finally
            {
                if (upstream != null) Untrack(upstream);
                Untrack(client);
            }
        }

        private bool IsRelayHost(string host)
        {
            string value = (host ?? "").Trim();
            return string.Equals(value, "127.0.0.1:" + Port, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "localhost:" + Port, StringComparison.OrdinalIgnoreCase);
        }

        private static string HostOfOrigin(string origin)
        {
            string value = (origin ?? "").Trim();
            int scheme = value.IndexOf("://", StringComparison.Ordinal);
            if (scheme <= 0) return null;
            if (!string.Equals(value.Substring(0, scheme), "http", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            string rest = value.Substring(scheme + 3);
            int slash = rest.IndexOf('/');
            if (slash >= 0) rest = rest.Substring(0, slash);
            return rest.Length == 0 ? null : rest;
        }

        private static bool IsSupportedMethod(string method)
        {
            return method == "GET" || method == "POST" || method == "HEAD" ||
                method == "OPTIONS" || method == "PUT" || method == "DELETE";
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

        private static bool SkipRequestHeader(string name)
        {
            return string.Equals(name, "Connection", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Keep-Alive", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Proxy-Connection", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Proxy-Authorization", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Upgrade", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Expect", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Authorization", StringComparison.OrdinalIgnoreCase);
        }

        private static int HeaderCount(List<string> headers, string name)
        {
            int count = 0;
            for (int i = 0; i < headers.Count; i++)
            {
                int colon = headers[i].IndexOf(':');
                if (colon <= 0) continue;
                if (string.Equals(headers[i].Substring(0, colon).Trim(), name,
                        StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                }
            }
            return count;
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

        private static async Task RejectAsync(NetworkStream stream, string status)
        {
            try
            {
                byte[] response = Latin1.GetBytes("HTTP/1.1 " + status +
                    "\r\nContent-Length: 0\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
                await stream.WriteAsync(response, 0, response.Length).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch
            {
            }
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

            internal async Task CopyBytesAsync(long count, Stream destination)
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
                }
            }

            internal async Task CopyChunkedAsync(Stream destination)
            {
                while (true)
                {
                    string line = await ReadLineAsync(8192).ConfigureAwait(false);
                    if (line == null) throw new IOException("Unexpected end of chunked body");
                    await WriteLatin1Async(destination, line + "\r\n").ConfigureAwait(false);
                    int semi = line.IndexOf(';');
                    string hex = (semi >= 0 ? line.Substring(0, semi) : line).Trim();
                    int size;
                    if (string.IsNullOrEmpty(hex) ||
                        !int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out size) ||
                        size < 0)
                    {
                        throw new IOException("Invalid chunk size");
                    }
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
                    await CopyBytesAsync(size, destination).ConfigureAwait(false);
                    string crlf = await ReadLineAsync(16).ConfigureAwait(false);
                    if (crlf == null || crlf.Length != 0)
                    {
                        throw new IOException("Invalid chunk terminator");
                    }
                    await WriteLatin1Async(destination, "\r\n").ConfigureAwait(false);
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