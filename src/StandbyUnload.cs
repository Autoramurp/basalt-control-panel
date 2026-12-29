using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    internal enum UnloadResult { Unloaded, Busy, Fallback, Timeout }

    internal static class StandbyUnload
    {
        // Keep the entire operation below the proxy's 90-second wake wait.
        internal static async Task<UnloadResult> RequestAsync(int port, string key, int timeoutMs = 45000)
        {
            var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/unload");
            request.Method = "POST";
            request.ContentType = "application/json";
            request.ContentLength = 0;
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.KeepAlive = false;
            request.Timeout = request.ReadWriteTimeout = timeoutMs;
            if (!string.IsNullOrWhiteSpace(key))
                request.Headers["Authorization"] = "Bearer " + key.Trim();

            using (var deadline = new CancellationTokenSource(timeoutMs))
            using (deadline.Token.Register(request.Abort))
            {
                try
                {
                    using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
                    using (var reader = new StreamReader(response.GetResponseStream()))
                    {
                        if (response.StatusCode != HttpStatusCode.OK) return UnloadResult.Fallback;
                        var buffer = new char[1024];
                        int length = await reader.ReadBlockAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                        if (length == buffer.Length) return UnloadResult.Fallback;
                        var json = new JavaScriptSerializer().Deserialize<System.Collections.Generic.Dictionary<string, string>>(
                            new string(buffer, 0, length));
                        string status;
                        if (json != null && json.TryGetValue("status", out status))
                        {
                            if (status == "busy") return UnloadResult.Busy;
                            if (status == "unloaded" || status == "not loaded") return UnloadResult.Unloaded;
                        }
                    }
                }
                catch (WebException ex)
                {
                    using (var response = ex.Response as HttpWebResponse)
                        if (response != null && response.StatusCode == HttpStatusCode.Conflict)
                            return UnloadResult.Busy;
                }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                return deadline.IsCancellationRequested ? UnloadResult.Timeout : UnloadResult.Fallback;
            }
        }
    }
}
