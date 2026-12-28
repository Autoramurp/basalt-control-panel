using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BasaltLauncher
{
    /// <summary>
    /// Clock-injectable startup waiting state machine. It watches real loading
    /// progress (stage/shard/layer high-water values, or sustained I/O read
    /// growth owned by this service's process tree), ignores heartbeats,
    /// elapsed/retry telemetry, repeated or regressing values, and periodic
    /// small reads, extends the wait a bounded number of times while progress
    /// continues, and still enforces silence/maximum-wait limits.
    /// </summary>
    internal sealed class StartupWatchdog
    {
        internal enum TimeoutKind
        {
            None,
            NoProgress,
            WaitLimit
        }

        // Small periodic reads (heartbeat/log/metadata polling) must not keep a
        // stalled startup alive forever. Real model loading reads far more than
        // this between progress events.
        internal const long MinimumIoProgressBytes = 1024 * 1024;

        private static readonly Regex TimestampPrefix = new Regex(
            @"^(?:\d{4}-\d{2}-\d{2}[ T]|\d{2}-\d{2}\s+)\d{2}:\d{2}:\d{2}(?:[.,]\d+)?\s*",
            RegexOptions.CultureInvariant);
        private static readonly Regex SourcePrefix = new Regex(
            @"^\[(?:server|engine|launcher|basalt|stdout|stderr|error|warning|info)\]\s*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Heartbeat = new Regex(
            @"\b(?:heartbeat|keepalive|keep-alive|still\s+(?:loading|starting|booting|running|waiting|alive|working|initializing)|waiting\s+for\s+(?:the\s+)?(?:server|engine|model)|idle\s+tick|tick)\b|心跳|仍在加载|仍在启动|仍在等待|存活",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex TelemetryField = new Regex(
            @"\b(?:elapsed(?:_?s|_?sec|_?secs|_?seconds)?|eta|time|took|duration|wall(?:_?time)?|retry|retries|attempt|attempts|speed|rate|throughput|tps|tok/s|token/s|tokens/s|mb/s|mib/s|gb/s|gib/s)\b\s*(?:=|:|#)?\s*[-+]?\d+(?:\.\d+)?\s*(?:%|s|ms|sec(?:ond)?s?|min|tok/s|token/s|tokens/s|mb/s|mib/s|gb/s|gib/s)?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex TelemetryUnit = new Regex(
            @"(?<![\w.])\d+(?:\.\d+)?\s*(?:seconds?|secs?|ms|tokens?/s|tok/s|mb/s|mib/s|gb/s|gib/s)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex RetryWord = new Regex(
            @"\b(?:retry|retries|attempt|attempts|try)\s*(?:=|:|#)?\s*\d+(?:\s*/\s*\d+)?\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ChineseTelemetry = new Regex(
            @"(?:耗时|用时|已用时|耗时约|重试|速度|速率)\s*[:：=]?\s*\d+(?:\.\d+)?\s*(?:%|秒|s|次|ms|tok/s|tokens/s)?",
            RegexOptions.CultureInvariant);

        private static readonly Regex[] StagePatterns =
        {
            new Regex(@"\bweights?\b|权重", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\blayers?\b|层", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\b(?:shards?|parts?)\b|分片", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\btensors?\b|张量", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\bexperts?\b|专家", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\btokeniz(?:er|ing)\b|分词器", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\bkv\s*cache\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\bprefill(?:ing)?\b|预填充", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\bwarm(?:ing)?\s*up\b|预热", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\b(?:read(?:ing)?|open(?:ing)?|map(?:ping|ped)?|mmap)\b|读取|映射", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\bload(?:ing|ed)?\b|加载", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\b(?:compil(?:e|ing)|build(?:ing)?)\b|编译|构建", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\binitializ(?:e|ing|ation)\b|初始化", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\bverif(?:y|ying)\b|校验", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\b(?:start(?:ing|ed)?|ready|listening)\b|就绪|监听|启动", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\b(?:progress|percent)\b|进度|已加载", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
        };
        private static readonly string[] StageNames =
        {
            "weights", "layer", "shard", "tensor", "experts", "tokenizer", "kv", "prefill",
            "warmup", "read", "loading", "compile", "init", "verify", "stage", "progress"
        };

        private static readonly Regex ShardToken = new Regex(
            @"(?:\bshards?\b|\bparts?\b|分片)\s*#?\s*(\d+)(?:\s*/\s*\d+)?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex LayerFraction = new Regex(
            @"(?:\blayers?\b|层)\s*#?\s*(\d+)\s*/\s*(\d+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PercentValue = new Regex(
            @"(?<![\w.])(\d+(?:\.\d+)?)\s*%", RegexOptions.CultureInvariant);
        private static readonly Regex ProgressWordValue = new Regex(
            @"\b(?:progress|percent)\b\s*[:=]?\s*(\d+(?:\.\d+)?)|进度\s*[:：=]?\s*(\d+(?:\.\d+)?)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ByteValue = new Regex(
            @"(?<![\w.])(\d+(?:\.\d+)?)\s*(TiB|GiB|MiB|KiB|TB|GB|MB|KB|bytes?|B)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex FractionValue = new Regex(
            @"(?<![\w.])(\d+)\s*/\s*(\d+)\b", RegexOptions.CultureInvariant);
        private static readonly Regex LayerIndex = new Regex(
            @"(?:\blayers?\b|层)\s*#?\s*(\d+)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ExplicitProgress = new Regex(
            @"\b(?:progress|percent)\b|进度|已加载",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private readonly double totalSeconds;
        private readonly double silenceSeconds;
        private readonly double extendSeconds;
        private readonly int maxExtensions;
        private readonly double maxTotalSeconds;

        private readonly double startTime;
        private double lastProgressTime;
        private double deadline;
        private readonly Dictionary<string, double> progressHighWater =
            new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> seenStageOnly =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private long? lastServiceReadBytes;

        internal string LastStage { get; private set; }
        internal string LastStageLine { get; private set; }
        internal double? LastStageFraction { get; private set; }
        internal int ProgressEvents { get; private set; }
        internal int ExtensionsUsed { get; private set; }
        internal bool IsTimedOut { get; private set; }
        internal TimeoutKind Timeout { get; private set; }
        internal bool IsCancelled { get; private set; }
        internal bool IsFinished { get; private set; }
        internal double CurrentTime { get; private set; }

        internal StartupWatchdog(double startTime, double totalSeconds = 300,
            double silenceSeconds = 120, double extendSeconds = 180,
            int maxExtensions = 2, double maxTotalSeconds = 900)
        {
            this.startTime = startTime;
            this.totalSeconds = Math.Max(1, totalSeconds);
            this.silenceSeconds = Math.Max(1, silenceSeconds);
            this.extendSeconds = Math.Max(1, extendSeconds);
            this.maxExtensions = Math.Max(0, maxExtensions);
            this.maxTotalSeconds = Math.Max(this.totalSeconds, maxTotalSeconds);
            lastProgressTime = startTime;
            deadline = startTime + this.totalSeconds;
            CurrentTime = startTime;
            LastStage = "等待服务启动";
        }

        internal double ElapsedSeconds
        {
            get { return Math.Max(0, CurrentTime - startTime); }
        }

        internal double SecondsSinceProgress
        {
            get { return Math.Max(0, CurrentTime - lastProgressTime); }
        }

        internal double SecondsUntilDeadline
        {
            get { return Math.Max(0, deadline - CurrentTime); }
        }

        internal bool IsActive
        {
            get { return !IsFinished && !IsTimedOut && !IsCancelled; }
        }

        /// <summary>
        /// Feed the current observation. logSlice may be the cumulative text for
        /// this startup attempt; progress is compared per stage/shard/layer using
        /// a high-water value, so elapsed/retry changes, repeated percentages and
        /// small regressions do not invent progress. serviceReadBytes is the
        /// cumulative I/O read counter for this service's process tree, or null
        /// when unavailable (other processes' I/O must never be passed here).
        /// Returns true while still waiting.
        /// </summary>
        internal bool Observe(double now, string logSlice, long? serviceReadBytes = null)
        {
            if (IsFinished || IsTimedOut || IsCancelled) return false;
            if (now < CurrentTime) now = CurrentTime;
            CurrentTime = now;
            bool progressed = false;

            if (!string.IsNullOrEmpty(logSlice))
            {
                string[] lines = logSlice.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                foreach (string raw in lines)
                {
                    string line = NormalizeLine(raw);
                    if (line.Length == 0) continue;
                    if (Heartbeat.IsMatch(line)) continue;
                    string key;
                    double? value;
                    if (!TryReadProgress(line, out key, out value)) continue;
                    bool lineProgressed = false;
                    if (value.HasValue)
                    {
                        double previous;
                        if (!progressHighWater.TryGetValue(key, out previous))
                        {
                            progressHighWater[key] = value.Value;
                            lineProgressed = true;
                        }
                        else if (value.Value > previous + 1e-9)
                        {
                            progressHighWater[key] = value.Value;
                            lineProgressed = true;
                        }
                    }
                    else if (!progressHighWater.ContainsKey(key) && seenStageOnly.Add(key))
                    {
                        lineProgressed = true;
                    }
                    if (!lineProgressed) continue;
                    progressed = true;
                    LastStage = line.Length > 110 ? line.Substring(0, 110) : line;
                    LastStageLine = line;
                    LastStageFraction = ReadStageFraction(line);
                }
            }

            if (serviceReadBytes.HasValue)
            {
                long value = Math.Max(0, serviceReadBytes.Value);
                if (lastServiceReadBytes.HasValue)
                {
                    long growth = value - lastServiceReadBytes.Value;
                    if (growth >= MinimumIoProgressBytes)
                        progressed = true;
                }
                lastServiceReadBytes = value;
            }

            if (progressed)
            {
                lastProgressTime = now;
                ProgressEvents++;
            }

            // No real progress for the silence window: stall/timeout protection.
            if (now - lastProgressTime >= silenceSeconds &&
                now - startTime >= Math.Min(silenceSeconds, totalSeconds))
            {
                IsTimedOut = true;
                Timeout = TimeoutKind.NoProgress;
                return false;
            }

            if (now >= deadline)
            {
                bool recentlyProgressed = now - lastProgressTime < silenceSeconds;
                if (recentlyProgressed && ExtensionsUsed < maxExtensions &&
                    deadline < startTime + maxTotalSeconds)
                {
                    double next = Math.Min(startTime + maxTotalSeconds, deadline + extendSeconds);
                    if (next > deadline)
                    {
                        deadline = next;
                        ExtensionsUsed++;
                    }
                }
                if (now >= deadline)
                {
                    IsTimedOut = true;
                    Timeout = TimeoutKind.WaitLimit;
                    return false;
                }
            }
            return true;
        }

        internal void Complete()
        {
            IsFinished = true;
        }

        internal void Cancel()
        {
            IsCancelled = true;
        }

        /// <summary>Current wait state for timeout diagnostics/UI.</summary>
        internal string DescribeState()
        {
            string waited = ((int)Math.Round(ElapsedSeconds)).ToString(CultureInfo.InvariantCulture) + " 秒";
            return "等待 " + waited + " · 最后阶段：" + LastStage;
        }

        private static string NormalizeLine(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string line = raw.Trim();
            line = TimestampPrefix.Replace(line, "");
            line = SourcePrefix.Replace(line, "");
            line = Regex.Replace(line, @"\s+", " ").Trim();
            return line;
        }

        private static string StripTelemetry(string line)
        {
            string cleaned = TelemetryField.Replace(line, " ");
            cleaned = TelemetryUnit.Replace(cleaned, " ");
            cleaned = RetryWord.Replace(cleaned, " ");
            cleaned = ChineseTelemetry.Replace(cleaned, " ");
            cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
            return cleaned;
        }

        private static double? ReadStageFraction(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            string cleaned = StripTelemetry(line);
            if (cleaned.Length == 0) return null;
            Match layer = LayerFraction.Match(cleaned);
            if (layer.Success)
            {
                int index, total;
                if (int.TryParse(layer.Groups[1].Value, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out index) &&
                    int.TryParse(layer.Groups[2].Value, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out total) && total > 0)
                    return Math.Max(0, Math.Min(1, (double)index / total));
            }
            Match percent = PercentValue.Match(cleaned);
            if (percent.Success)
            {
                double parsed;
                if (double.TryParse(percent.Groups[1].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out parsed))
                    return Math.Max(0, Math.Min(1, parsed / 100.0));
            }
            Match word = ProgressWordValue.Match(cleaned);
            if (word.Success)
            {
                string captured = word.Groups[1].Success ? word.Groups[1].Value : word.Groups[2].Value;
                double parsed;
                if (double.TryParse(captured, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out parsed))
                    return Math.Max(0, Math.Min(1, parsed / 100.0));
            }
            Match fraction = FractionValue.Match(cleaned);
            if (fraction.Success)
            {
                double numerator, denominator;
                if (double.TryParse(fraction.Groups[1].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out numerator) &&
                    double.TryParse(fraction.Groups[2].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out denominator) && denominator > 0)
                    return Math.Max(0, Math.Min(1, numerator / denominator));
            }
            return null;
        }

        private static bool TryReadProgress(string line, out string key, out double? value)
        {
            key = null;
            value = null;
            string cleaned = StripTelemetry(line);
            if (cleaned.Length == 0) return false;

            string stage = null;
            for (int i = 0; i < StagePatterns.Length; i++)
            {
                if (StagePatterns[i].IsMatch(cleaned))
                {
                    stage = StageNames[i];
                    break;
                }
            }
            bool explicitProgress = ExplicitProgress.IsMatch(cleaned);
            if (stage == null)
            {
                if (!explicitProgress) return false;
                stage = "progress";
            }

            string shard = "";
            Match shardMatch = ShardToken.Match(cleaned);
            if (shardMatch.Success) shard = "shard" + shardMatch.Groups[1].Value;
            string prefix = stage + "|" + shard + "|";

            // Layer position (e.g. "loading layer 123/1000") is a high-water
            // integer; it must be parsed before generic fractions.
            Match layer = LayerFraction.Match(cleaned);
            if (layer.Success)
            {
                int index;
                int total;
                if (int.TryParse(layer.Groups[1].Value, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out index) &&
                    int.TryParse(layer.Groups[2].Value, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out total) && total > 0)
                {
                    key = prefix + "layer";
                    value = index;
                    return true;
                }
            }

            Match percent = PercentValue.Match(cleaned);
            if (percent.Success)
            {
                double parsed;
                if (double.TryParse(percent.Groups[1].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out parsed))
                {
                    key = prefix + "percent";
                    value = parsed;
                    return true;
                }
            }

            Match word = ProgressWordValue.Match(cleaned);
            if (word.Success)
            {
                string captured = word.Groups[1].Success ? word.Groups[1].Value : word.Groups[2].Value;
                double parsed;
                if (double.TryParse(captured, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out parsed))
                {
                    key = prefix + "percent";
                    value = parsed;
                    return true;
                }
            }

            Match bytes = ByteValue.Match(cleaned);
            if (bytes.Success)
            {
                double amount;
                if (double.TryParse(bytes.Groups[1].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out amount))
                {
                    double factor = ByteFactor(bytes.Groups[2].Value);
                    key = prefix + "bytes";
                    value = amount * factor;
                    return true;
                }
            }

            Match layerOnly = LayerIndex.Match(cleaned);
            if (layerOnly.Success)
            {
                int index;
                if (int.TryParse(layerOnly.Groups[1].Value, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out index))
                {
                    key = prefix + "layer";
                    value = index;
                    return true;
                }
            }

            Match fraction = FractionValue.Match(cleaned);
            if (fraction.Success)
            {
                double numerator;
                double denominator;
                if (double.TryParse(fraction.Groups[1].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out numerator) &&
                    double.TryParse(fraction.Groups[2].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out denominator) && denominator > 0)
                {
                    key = prefix + "fraction";
                    value = numerator / denominator;
                    return true;
                }
            }

            if (!explicitProgress) return false;
            key = prefix + "stage";
            value = null;
            return true;
        }

        private static double ByteFactor(string unit)
        {
            switch ((unit ?? "").ToUpperInvariant())
            {
                case "TIB": return 1024.0 * 1024 * 1024 * 1024;
                case "GIB": return 1024.0 * 1024 * 1024;
                case "MIB": return 1024.0 * 1024;
                case "KIB": return 1024.0;
                case "TB": return 1000.0 * 1000 * 1000 * 1000;
                case "GB": return 1000.0 * 1000 * 1000;
                case "MB": return 1000.0 * 1000;
                case "KB": return 1000.0;
                default: return 1;
            }
        }
    }
}