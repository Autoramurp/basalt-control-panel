using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    internal sealed class BenchRowResult
    {
        internal string Id = "";
        internal string Label = "";
        internal double TokS;
        internal long Tokens;
        internal bool HasDraftStats;
        internal double DraftAcceptPct;
        internal double DraftLen;
        internal bool Estimated;
    }

    internal sealed class BenchTimings
    {
        internal long OutputTokens;
        internal double DecodeTokS;
        internal long PromptTokens;
        internal double PromptTokS;
        internal long DraftOffered;
        internal long DraftAccepted;
        internal bool HasSpec;
        internal double DraftAcceptPct;
        internal double DraftLen;
        internal bool Estimated;
    }

    internal sealed class BenchProgress
    {
        internal int Step;
        internal int Total;
        internal string Id = "";
        internal string Label = "";
        internal bool Completed;
        internal BenchRowResult Row;
    }

    internal sealed class BenchPreflightResult
    {
        internal bool Ready;
        internal string ModelId = "";
        internal string ErrorMessage = "";
    }

    internal sealed class BenchRunResult
    {
        internal bool Success;
        internal bool Cancelled;
        internal string ErrorMessage = "";
        internal string ModelId = "";
        internal readonly List<BenchRowResult> Rows = new List<BenchRowResult>();
    }

    /// <summary>
    /// Runs the 4-fixture sequential benchmark suite matching Basalt Web UI's bench.js:
    /// conv -> struct -> prose -> prefill (order matters because drafter width carries across requests).
    /// </summary>
    internal static class BasaltBenchmarkRunner
    {
        internal const int PrefillFillerChars = 32700;

        internal static readonly string[] Order = { "conv", "struct", "prose", "prefill" };

        private static readonly string[] Labels = { "Conversation", "Structured JSON", "Prose", "Prefill (16K)" };

        private static readonly string[] Prompts =
        {
            "Explain how a B-tree differs from an LSM tree, with a worked example of each. About 600 words.",
            "Output a JSON array of 200 objects, no prose, no fence. Keys in order: \"id\" (1..200), \"name\" (\"item_\"+id), \"category\" (cycle alpha,beta,gamma,delta), \"value\" (id*7), \"active\" (true if id even), \"tags\" ([\"t1\",\"t2\"]). Start with [ end with ].",
            "Write an essay on the Odyssey."
        };

        private static readonly int[] MaxTokens = { 1200, 8192, 1200, 32 };
        private static readonly double[] Temperatures = { 0.6, 0.0, 0.6, 0.0 };

        private static readonly string[] FillerSyllables =
        {
            "ba", "ko", "ne", "tri", "su", "mx", "dh", "ra", "qu", "li",
            "vo", "ze", "pro", "net", "sync", "dat", "mon", "gw", "ssl", "rpc",
            "ftp", "smt", "ldap", "ntp", "x11"
        };

        private static readonly string[] FillerWords =
        {
            "service", "gateway", "remote", "control", "protocol", "server", "agent", "daemon",
            "transfer", "session", "monitor", "relay", "name", "mail", "port", "bridge",
            "access", "message", "registry", "channel"
        };

        internal static string LabelFor(string id)
        {
            for (int i = 0; i < Order.Length; i++)
            {
                if (string.Equals(Order[i], id, StringComparison.Ordinal))
                    return Labels[i];
            }
            return id ?? "";
        }

        /// <summary>
        /// Port of bench.js benchFiller() using exact 32-bit Mulberry32 PRNG.
        /// </summary>
        internal static string BenchFiller(int chars = PrefillFillerChars)
        {
            if (chars <= 0) return "";
            uint a = 20260910u;
            Func<double> rnd = delegate
            {
                unchecked
                {
                    a = a + 0x6D2B79F5u;
                    uint t = (a ^ (a >> 15)) * (1u | a);
                    t = ((t ^ (t >> 7)) * (61u | t)) ^ t;
                    return (t ^ (t >> 14)) / 4294967296.0;
                }
            };
            var sb = new StringBuilder(chars + 128);
            while (sb.Length < chars)
            {
                int n = 3 + (int)Math.Floor(rnd() * 3.0);
                for (int i = 0; i < n; i++)
                {
                    int idx = (int)Math.Floor(rnd() * FillerSyllables.Length);
                    sb.Append(FillerSyllables[idx]);
                }
                int port = 1 + (int)Math.Floor(rnd() * 65535.0);
                string proto = rnd() < 0.5 ? "tcp" : "udp";
                string w1 = FillerWords[(int)Math.Floor(rnd() * FillerWords.Length)];
                sb.Append("\t\t").Append(port).Append('/').Append(proto).Append("\t\t# ").Append(w1);
                if (rnd() < 0.5)
                {
                    string w2 = FillerWords[(int)Math.Floor(rnd() * FillerWords.Length)];
                    sb.Append(' ').Append(w2);
                }
                sb.Append('\n');
            }
            if (sb.Length > chars) sb.Length = chars;
            return sb.ToString();
        }

        internal static Dictionary<string, object> BuildPayload(int index, string model, long nonce)
        {
            string content = index == 3
                ? "Document " + nonce + ":\n" + BenchFiller(PrefillFillerChars) + "\n\nIn one sentence, what is this document?"
                : Prompts[index];
            var payload = new Dictionary<string, object>();
            payload["model"] = string.IsNullOrEmpty(model) ? "default" : model;
            payload["messages"] = new object[]
            {
                new Dictionary<string, object>
                {
                    { "role", "user" },
                    { "content", content }
                }
            };
            payload["max_tokens"] = MaxTokens[index];
            payload["temperature"] = Temperatures[index];
            payload["chat_template_kwargs"] = new Dictionary<string, object>
            {
                { "enable_thinking", false }
            };
            return payload;
        }

        internal static BenchTimings ParseTimings(Dictionary<string, object> resp, double wallMs)
        {
            if (resp == null) return null;
            Dictionary<string, object> t = AsDict(resp, "timings");
            Dictionary<string, object> u = AsDict(resp, "usage");
            bool estimated = t == null;
            double s = wallMs / 1000.0;

            double predN = ReadPositive(t, "predicted_n");
            if (predN <= 0) predN = ReadPositive(u, "completion_tokens");
            double promptN = ReadPositive(t, "prompt_n");
            if (promptN <= 0) promptN = ReadPositive(u, "prompt_tokens");
            if (predN <= 0 && promptN <= 0) return null;

            double tps = ReadPositive(t, "predicted_per_second");
            if (tps <= 0)
            {
                estimated = true;
                tps = (predN > 0 && s > 0) ? predN / s : 0;
            }
            double promptTps = ReadPositive(t, "prompt_per_second");
            if (promptTps <= 0)
            {
                estimated = true;
                promptTps = (promptN > 0 && s > 0) ? promptN / s : 0;
            }

            long draftN = (long)Math.Round(ReadPositive(t, "draft_n"));
            long accepted = (long)Math.Round(ReadNonNegative(t, "draft_n_accepted"));
            var result = new BenchTimings
            {
                OutputTokens = (long)Math.Round(predN),
                DecodeTokS = tps,
                PromptTokens = (long)Math.Round(promptN),
                PromptTokS = promptTps,
                DraftOffered = draftN,
                DraftAccepted = accepted,
                Estimated = estimated
            };
            if (draftN > 0 && predN > accepted)
            {
                result.HasSpec = true;
                result.DraftAcceptPct = 100.0 * accepted / draftN;
                result.DraftLen = predN / (predN - accepted);
            }
            return result;
        }

        internal static BenchRowResult BuildRow(string id, BenchTimings timings)
        {
            bool isPrefill = string.Equals(id, "prefill", StringComparison.Ordinal);
            return new BenchRowResult
            {
                Id = id,
                Label = LabelFor(id),
                TokS = isPrefill ? timings.PromptTokS : timings.DecodeTokS,
                Tokens = isPrefill ? timings.PromptTokens : timings.OutputTokens,
                HasDraftStats = !isPrefill && timings.HasSpec,
                DraftAcceptPct = !isPrefill && timings.HasSpec ? timings.DraftAcceptPct : 0,
                DraftLen = !isPrefill && timings.HasSpec ? timings.DraftLen : 0,
                Estimated = timings.Estimated
            };
        }

        internal static BenchPreflightResult CheckReady(string baseUrl, string apiKey, CancellationToken ct)
        {
            string root = (baseUrl ?? "").TrimEnd('/');
            JavaScriptSerializer serializer = CreateSerializer();
            string status = "";
            bool asleep = false;
            string modelId = "";
            bool gotModels = false;

            // 1) Read model load status from /v1/models (same authority as ControlForm.FetchState).
            try
            {
                string modelsRaw = HttpGet(root + "/v1/models", apiKey, 3000, ct);
                Dictionary<string, object> modelsDict = serializer.Deserialize<Dictionary<string, object>>(modelsRaw);
                System.Collections.IList data = AsList(modelsDict, "data");
                if (data != null && data.Count > 0)
                {
                    Dictionary<string, object> chosen = null;
                    for (int i = 0; i < data.Count; i++)
                    {
                        var item = data[i] as Dictionary<string, object>;
                        if (item == null) continue;
                        string itemStatus = ReadModelStatus(item);
                        bool itemAsleep = ReadBool(item, "asleep");
                        if (chosen == null) chosen = item;
                        if (itemStatus == "loaded" && !itemAsleep)
                        {
                            chosen = item;
                            break;
                        }
                    }
                    if (chosen != null)
                    {
                        modelId = ReadString(chosen, "id");
                        status = ReadModelStatus(chosen);
                        asleep = ReadBool(chosen, "asleep");
                        gotModels = true;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return new BenchPreflightResult { ErrorMessage = UiLanguage.T("已取消基准测试。", "Benchmark cancelled.") };
            }
            catch (WebException ex)
            {
                var http = ex.Response as HttpWebResponse;
                if (http == null || http.StatusCode != HttpStatusCode.NotFound)
                {
                    return new BenchPreflightResult
                    {
                        ErrorMessage = UiLanguage.T(
                            "无法连接 Basalt 服务，请先启动并加载模型。(" + ex.Message + ")",
                            "Cannot reach Basalt service. Start the service and load a model first. (" + ex.Message + ")")
                    };
                }
            }
            catch (Exception ex)
            {
                return new BenchPreflightResult
                {
                    ErrorMessage = UiLanguage.T(
                        "无法连接 Basalt 服务，请先启动并加载模型。(" + ex.Message + ")",
                        "Cannot reach Basalt service. Start the service and load a model first. (" + ex.Message + ")")
                };
            }

            // 2) Read live busy/queue state from /metrics.
            string raw;
            try
            {
                raw = HttpGet(root + "/metrics", apiKey, 3000, ct);
            }
            catch (OperationCanceledException)
            {
                return new BenchPreflightResult { ErrorMessage = UiLanguage.T("已取消基准测试。", "Benchmark cancelled.") };
            }
            catch (Exception ex)
            {
                return new BenchPreflightResult
                {
                    ErrorMessage = UiLanguage.T(
                        "无法连接 Basalt 服务，请先启动并加载模型。(" + ex.Message + ")",
                        "Cannot reach Basalt service. Start the service and load a model first. (" + ex.Message + ")")
                };
            }

            Dictionary<string, object> dict;
            try
            {
                dict = serializer.Deserialize<Dictionary<string, object>>(raw);
            }
            catch
            {
                dict = null;
            }
            if (dict == null)
            {
                return new BenchPreflightResult
                {
                    ErrorMessage = UiLanguage.T("服务返回的状态无法解析。", "Service metrics could not be parsed.")
                };
            }

            Dictionary<string, object> live = AsDict(dict, "live");
            string liveState = ReadString(live, "state").ToLowerInvariant();
            double queued = ReadNonNegative(live, "queued");
            Dictionary<string, object> liveSlots = AsDict(live, "slots");
            double activeSlots = ReadNonNegative(liveSlots, "active");
            double active = ReadNonNegative(dict, "active_requests");

            if (!gotModels)
            {
                status = ReadString(dict, "status").ToLowerInvariant();
                if (string.IsNullOrEmpty(status))
                {
                    Dictionary<string, object> mObj = AsDict(dict, "model");
                    status = ReadModelStatus(mObj);
                }
                asleep = ReadBool(dict, "asleep");
                if (string.IsNullOrEmpty(status) && liveState == "idle")
                    status = "loaded";
            }

            if (status != "loaded" || asleep)
            {
                return new BenchPreflightResult
                {
                    ErrorMessage = UiLanguage.T(
                        "模型尚未就绪（当前状态：" + (string.IsNullOrEmpty(status) ? "未加载" : status) + "），请等待加载完成后再测。",
                        "Model is not ready (status: " + (string.IsNullOrEmpty(status) ? "unloaded" : status) + "). Wait until it is loaded.")
                };
            }

            if (liveState == "reading" || liveState == "generating" || queued > 0 || activeSlots > 0 || active > 0)
            {
                return new BenchPreflightResult
                {
                    ErrorMessage = UiLanguage.T(
                        "当前有正在进行的请求，请等待服务空闲后再运行基准测试。",
                        "The service is busy with another request. Wait until idle before running the benchmark.")
                };
            }

            if (string.IsNullOrEmpty(modelId))
            {
                Dictionary<string, object> modelObj = AsDict(dict, "model");
                if (modelObj != null)
                {
                    modelId = ReadString(modelObj, "id");
                    if (string.IsNullOrEmpty(modelId)) modelId = ReadString(modelObj, "name");
                }
            }
            if (string.IsNullOrEmpty(modelId)) modelId = ReadString(dict, "model_id");
            if (string.IsNullOrEmpty(modelId)) modelId = "default";

            return new BenchPreflightResult { Ready = true, ModelId = modelId };
        }

        private static string ReadModelStatus(Dictionary<string, object> modelEntry)
        {
            if (modelEntry == null) return "";
            object raw;
            if (!modelEntry.TryGetValue("status", out raw) || raw == null) return "";
            var dict = raw as Dictionary<string, object>;
            if (dict != null) return ReadString(dict, "value").ToLowerInvariant();
            return Convert.ToString(raw).Trim().ToLowerInvariant();
        }

        private static System.Collections.IList AsList(Dictionary<string, object> dict, string key)
        {
            if (dict == null || string.IsNullOrEmpty(key)) return null;
            object raw;
            if (!dict.TryGetValue(key, out raw)) return null;
            return raw as System.Collections.IList;
        }

        internal static Task<BenchRunResult> RunAsync(
            string baseUrl, string apiKey, Action<BenchProgress> onProgress, CancellationToken ct)
        {
            return Task.Run(delegate
            {
                var outcome = new BenchRunResult();
                try
                {
                    ct.ThrowIfCancellationRequested();
                    BenchPreflightResult pre = CheckReady(baseUrl, apiKey, ct);
                    if (!pre.Ready)
                    {
                        outcome.Cancelled = ct.IsCancellationRequested;
                        outcome.ErrorMessage = pre.ErrorMessage;
                        return outcome;
                    }
                    outcome.ModelId = pre.ModelId;
                    string endpoint = (baseUrl ?? "").TrimEnd('/') + "/v1/chat/completions";
                    long nonce = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                    JavaScriptSerializer serializer = CreateSerializer();

                    for (int i = 0; i < Order.Length; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        string id = Order[i];
                        string label = Labels[i];
                        if (onProgress != null)
                        {
                            onProgress(new BenchProgress
                            {
                                Step = i + 1,
                                Total = Order.Length,
                                Id = id,
                                Label = label,
                                Completed = false
                            });
                        }

                        string body = serializer.Serialize(BuildPayload(i, pre.ModelId, nonce));
                        var watch = Stopwatch.StartNew();
                        string responseJson = HttpPostJson(endpoint, apiKey, body, 300000, ct);
                        watch.Stop();

                        Dictionary<string, object> parsed = serializer.Deserialize<Dictionary<string, object>>(responseJson);
                        BenchTimings timings = ParseTimings(parsed, watch.Elapsed.TotalMilliseconds);
                        if (timings == null)
                            throw new InvalidDataException("Empty benchmark response for " + label + ".");

                        BenchRowResult row = BuildRow(id, timings);
                        outcome.Rows.Add(row);
                        if (onProgress != null)
                        {
                            onProgress(new BenchProgress
                            {
                                Step = i + 1,
                                Total = Order.Length,
                                Id = id,
                                Label = label,
                                Completed = true,
                                Row = row
                            });
                        }
                    }

                    outcome.Success = true;
                    return outcome;
                }
                catch (OperationCanceledException)
                {
                    outcome.Cancelled = true;
                    return outcome;
                }
                catch (WebException ex)
                {
                    if (ct.IsCancellationRequested || ex.Status == WebExceptionStatus.RequestCanceled)
                    {
                        outcome.Cancelled = true;
                        return outcome;
                    }
                    outcome.ErrorMessage = ReadWebError(ex);
                    return outcome;
                }
                catch (Exception ex)
                {
                    outcome.ErrorMessage = ex.Message ?? ex.GetType().Name;
                    return outcome;
                }
            }, ct);
        }

        private static JavaScriptSerializer CreateSerializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        }

        private static string HttpGet(string url, string apiKey, int timeoutMs, CancellationToken ct)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Proxy = null;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            if (!string.IsNullOrWhiteSpace(apiKey))
                req.Headers["Authorization"] = "Bearer " + apiKey.Trim();
            using (ct.Register(delegate { try { req.Abort(); } catch { } }))
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        private static string HttpPostJson(string url, string apiKey, string jsonBody, int timeoutMs, CancellationToken ct)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(jsonBody);
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json";
            req.ContentLength = bytes.Length;
            req.Proxy = null;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            if (!string.IsNullOrWhiteSpace(apiKey))
                req.Headers["Authorization"] = "Bearer " + apiKey.Trim();
            using (ct.Register(delegate { try { req.Abort(); } catch { } }))
            {
                using (Stream reqStream = req.GetRequestStream())
                {
                    reqStream.Write(bytes, 0, bytes.Length);
                }
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
        }

        private static string ReadWebError(WebException ex)
        {
            try
            {
                var http = ex.Response as HttpWebResponse;
                if (http != null)
                {
                    using (var reader = new StreamReader(http.GetResponseStream(), Encoding.UTF8))
                    {
                        string text = reader.ReadToEnd();
                        var dict = CreateSerializer().Deserialize<Dictionary<string, object>>(text);
                        Dictionary<string, object> err = AsDict(dict, "error");
                        string msg = ReadString(err, "message");
                        if (!string.IsNullOrEmpty(msg))
                            return "HTTP " + (int)http.StatusCode + ": " + msg;
                    }
                    return "HTTP " + (int)http.StatusCode;
                }
            }
            catch { }
            return ex.Message ?? "HTTP error";
        }

        private static Dictionary<string, object> AsDict(Dictionary<string, object> dict, string key)
        {
            if (dict == null || string.IsNullOrEmpty(key)) return null;
            object raw;
            if (!dict.TryGetValue(key, out raw)) return null;
            return raw as Dictionary<string, object>;
        }

        private static string ReadString(Dictionary<string, object> dict, string key)
        {
            if (dict == null || string.IsNullOrEmpty(key)) return "";
            object raw;
            if (!dict.TryGetValue(key, out raw) || raw == null) return "";
            return Convert.ToString(raw);
        }

        private static bool ReadBool(Dictionary<string, object> dict, string key)
        {
            if (dict == null || string.IsNullOrEmpty(key)) return false;
            object raw;
            if (!dict.TryGetValue(key, out raw) || raw == null) return false;
            if (raw is bool) return (bool)raw;
            bool parsed;
            return bool.TryParse(Convert.ToString(raw), out parsed) && parsed;
        }

        private static double ReadPositive(Dictionary<string, object> dict, string key)
        {
            double value = ReadNonNegative(dict, key);
            return value > 0 ? value : 0;
        }

        private static double ReadNonNegative(Dictionary<string, object> dict, string key)
        {
            if (dict == null || string.IsNullOrEmpty(key)) return 0;
            object raw;
            if (!dict.TryGetValue(key, out raw) || raw == null) return 0;
            try
            {
                double v = Convert.ToDouble(raw, System.Globalization.CultureInfo.InvariantCulture);
                if (double.IsNaN(v) || double.IsInfinity(v) || v < 0) return 0;
                return v;
            }
            catch
            {
                return 0;
            }
        }
    }
}
