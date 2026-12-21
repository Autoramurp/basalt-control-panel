using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class MetricStats
    {
        public int Count { get; set; }
        public double Mean { get; set; }
        public double P95 { get; set; }
        public double Min { get; set; }
        public double Max { get; set; }

        internal static MetricStats From(List<double> values)
        {
            var stats = new MetricStats();
            if (values == null || values.Count == 0) return stats;
            var sorted = new List<double>(values);
            sorted.Sort();
            double sum = 0;
            for (int i = 0; i < sorted.Count; i++) sum += sorted[i];
            stats.Count = sorted.Count;
            stats.Mean = sum / sorted.Count;
            stats.Min = sorted[0];
            stats.Max = sorted[sorted.Count - 1];
            int rank = (int)Math.Ceiling(sorted.Count * 0.95) - 1;
            stats.P95 = sorted[Math.Max(0, Math.Min(sorted.Count - 1, rank))];
            return stats;
        }
    }

    internal sealed class RunPhaseStats
    {
        public int Samples { get; set; }
        public double Seconds { get; set; }
        public Dictionary<string, MetricStats> Values { get; set; }

        public RunPhaseStats()
        {
            Values = new Dictionary<string, MetricStats>();
        }
    }

    internal sealed class RunRuntimeRateStats
    {
        public int Samples { get; set; }
        public double MeanTokS { get; set; }
        public double MinTokS { get; set; }
        public double MaxTokS { get; set; }
        public double CoveredSeconds { get; set; }
        public bool MeanTimeWeighted { get; set; }
        public int MixedConcurrencySkipped { get; set; }
    }

    internal sealed class RunRuntimeSamplingSummary
    {
        public int Version { get; set; }
        public RunRuntimeRateStats Decode { get; set; }
        public RunRuntimeRateStats Prefill { get; set; }

        public RunRuntimeSamplingSummary()
        {
            Version = 1;
            Decode = new RunRuntimeRateStats();
            Prefill = new RunRuntimeRateStats();
        }
    }

    internal sealed class RunRequestEntry
    {
        public string Id { get; set; }
        public string Slot { get; set; }
        public string Path { get; set; }
        public string Finish { get; set; }
        public double StartTimeSec { get; set; }
        public double DurationS { get; set; }
        public long PromptTokens { get; set; }
        public long ReusedTokens { get; set; }
        public double PromptMs { get; set; }
        public long OutputTokens { get; set; }
        public double DecodeTokS { get; set; }
        public double TtftS { get; set; }
        public long DraftsOffered { get; set; }
        public long DraftsAccepted { get; set; }
        public double DraftLen { get; set; }
        public bool HasHitRate { get; set; }
        public double HitRate { get; set; }
        public bool HasPcieShare { get; set; }
        public double PcieShare { get; set; }
        public bool HasSsdShare { get; set; }
        public double SsdShare { get; set; }
    }

    internal sealed class RunBenchSummary
    {
        internal int ConvIndex = -1;
        internal int StructIndex = -1;
        internal int ProseIndex = -1;
        internal int PrefillIndex = -1;
        internal double ConversationTokS;
        internal double StructuredJsonTokS;
        internal double ProseTokS;
        internal double Prefill16kTokS;
        internal string PrefillLabel = "Prefill (16K)";
        internal long PrefillPromptTokens;
        internal double PrefillPromptMs;
        internal bool IsPureBenchRun;
    }

    internal sealed class RunConversationStats
    {
        public long Parked { get; set; }
        public long Bytes { get; set; }
        public long Evictions { get; set; }
        public long Refused { get; set; }
        public long Restored { get; set; }
        public double RestoredMs { get; set; }
    }

    internal sealed class RunRequestSummary
    {
        // 0 = legacy record (natural-complete/stop only, no runtime samples).
        // 2 = actual-request scope and runtime sampling.
        // 3 = official-parity prefill (>=512 new read), best/peak fusion,
        //     draft/expert aggregates, per-request details, no min display.
        public int ScopeVersion { get; set; }
        public int CompletedCount { get; set; }
        public int LengthCount { get; set; }
        public int CancelledCount { get; set; }
        public int ErrorCount { get; set; }
        public int OtherCount { get; set; }
        public int TotalRequests { get; set; }
        public long PromptTokens { get; set; }
        public long ReusedTokens { get; set; }
        public long OutputTokens { get; set; }
        public double DecodeSeconds { get; set; }
        public double PrefillSeconds { get; set; }
        public double DecodeTokS { get; set; }
        public double DecodeMinTokS { get; set; }
        public double DecodeMaxTokS { get; set; }
        public double PrefillTokS { get; set; }
        public double PrefillMinTokS { get; set; }
        public double PrefillMaxTokS { get; set; }
        public int DecodeSamples { get; set; }
        public int DecodeMissingCount { get; set; }
        public int PrefillSamples { get; set; }
        public int PrefillMissingCount { get; set; }
        public double FirstTokenMeanS { get; set; }
        public double FirstTokenMinS { get; set; }
        public double FirstTokenMaxS { get; set; }
        public int FirstTokenSamples { get; set; }
        public double MaxConcurrent { get; set; }
        public bool MaxConcurrentAvailable { get; set; }
        public double WallThroughputTokS { get; set; }
        public bool WallThroughputAvailable { get; set; }
        public int WallTimingSamples { get; set; }
        public int WallTimingMissingCount { get; set; }
        public bool RequestsWindowOverflow { get; set; }
        public string FirstTokenNote { get; set; }

        // Actual-request scope: stop + length + cancelled requests that
        // produced output (error/unknown states are counted separately and
        // excluded from rate numerators/denominators).
        public int ActualRequestCount { get; set; }
        public int ActualValidRequests { get; set; }
        public long ActualOutputTokens { get; set; }
        public long ActualNewReadTokens { get; set; }
        public double ActualDecodeSeconds { get; set; }
        public double ActualDecodeTokS { get; set; }
        public double ActualDecodeMaxTokS { get; set; }
        public int ActualDecodeSamples { get; set; }
        public int ActualDecodeMissingCount { get; set; }
        public double ActualPrefillSeconds { get; set; }
        public double ActualPrefillTokS { get; set; }
        public double ActualPrefillMaxTokS { get; set; }
        public int ActualPrefillSamples { get; set; }
        public int ActualPrefillMissingCount { get; set; }
        public int ActualPrefillShortSkippedCount { get; set; }
        public double ActualFirstTokenMeanS { get; set; }
        public double ActualFirstTokenMinS { get; set; }
        public double ActualFirstTokenMaxS { get; set; }
        public int ActualFirstTokenSamples { get; set; }
        public double ActualWallThroughputTokS { get; set; }
        public bool ActualWallThroughputAvailable { get; set; }
        public long ActualWallOutputTokens { get; set; }
        public double ActualWallSeconds { get; set; }
        public int ActualWallTimingSamples { get; set; }
        public int ActualWallTimingMissingCount { get; set; }
        public double ActualMaxConcurrent { get; set; }
        public bool ActualMaxConcurrentAvailable { get; set; }
        // Official-parity fields.
        public double BestDecodeTokS { get; set; }
        public double BestPrefillTokS { get; set; }
        public double TotalPromptMs { get; set; }
        public double TotalDecodeMs { get; set; }
        public long DraftsOffered { get; set; }
        public long DraftsAccepted { get; set; }
        public double DraftLenMean { get; set; }
        public int DraftSamples { get; set; }
        public double ExpertHitRate { get; set; }
        public double ExpertPcieShare { get; set; }
        public double ExpertSsdShare { get; set; }
        public int ExpertHitSamples { get; set; }
        public List<RunRequestEntry> RecentRequests { get; set; }
        // Null on legacy JSON records: do not invent a 0 tok/s sample set.
        public RunRuntimeSamplingSummary RuntimeRates { get; set; }
    }

    internal sealed class RunGpuSnapshot
    {
        public string Name { get; set; }
        public double MemoryTotalMiB { get; set; }
        public string PcieLink { get; set; }
        public double H2dGbps { get; set; }
        public double PowerLimitW { get; set; }
        public double VramExpertsMiB { get; set; }
        public double VramKvMiB { get; set; }
        public string Throttle { get; set; }
    }

    internal sealed class RunRecord
    {
        public string Id { get; set; }
        public string StartedAt { get; set; }
        public string EndedAt { get; set; }
        public string Status { get; set; }
        public string StopReason { get; set; }
        public bool Partial { get; set; }
        public bool ConsoleExitWhileRunning { get; set; }
        public string LaunchId { get; set; }
        public int Pid { get; set; }
        public int ExitCode { get; set; }
        public string ModelAlias { get; set; }
        public string Profile { get; set; }
        public string ContextLabel { get; set; }
        public long ContextTokens { get; set; }
        public string Note { get; set; }
        public string EngineVersion { get; set; }
        public string EngineCommit { get; set; }
        public string DriverVersion { get; set; }
        public string CudaVersion { get; set; }
        public long ExpertSlots { get; set; }
        public long ExpertTotal { get; set; }
        public long SpillExperts { get; set; }
        public long SpillBytes { get; set; }
        public RunConversationStats Conversation { get; set; }
        public Dictionary<string, string> Effective { get; set; }
        public Dictionary<string, string> Hardware { get; set; }
        public List<RunGpuSnapshot> Gpus { get; set; }
        public Dictionary<string, RunPhaseStats> Phases { get; set; }
        public RunRequestSummary Requests { get; set; }

        public RunRecord()
        {
            Effective = new Dictionary<string, string>();
            Hardware = new Dictionary<string, string>();
            Gpus = new List<RunGpuSnapshot>();
            Phases = new Dictionary<string, RunPhaseStats>();
            Requests = new RunRequestSummary();
            Status = "running";
            ExitCode = -2147483648;
        }
    }

    internal sealed class RunHistoryFile
    {
        public int Schema { get; set; }
        public List<RunRecord> Runs { get; set; }
        public RunHistoryFile()
        {
            Schema = 2;
            Runs = new List<RunRecord>();
        }
    }

    /// <summary>
    /// Independent JSON store for the last 30 runs. Only summaries and
    /// hardware/tuning metadata are persisted; prompts, replies, reasoning,
    /// paths, IPs and UUIDs are never stored. Writes go through a temp file
    /// and atomic replace; a corrupt file is quarantined instead of crashing.
    /// </summary>
    internal sealed class RunHistoryStore
    {
        private readonly string path;
        private readonly object gate = new object();
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        private string lastError = "";

        internal const int MaxRecords = 30;

        internal RunHistoryStore(string filePath)
        {
            path = filePath;
        }

        internal string FilePath { get { return path; } }
        internal string LastError { get { lock (gate) return lastError; } }

        private string QuarantineLocked()
        {
            try
            {
                if (!File.Exists(path)) return "";
                string bad = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json";
                int suffix = 1;
                while (File.Exists(bad))
                {
                    bad = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + suffix + ".json";
                    suffix++;
                }
                File.Move(path, bad);
                return bad;
            }
            catch
            {
                return "";
            }
        }

        internal RunHistoryFile Load()
        {
            lock (gate)
            {
                return LoadLocked();
            }
        }

        /// <summary>
        /// Read-only schema check used before migrating a history file. Unlike
        /// Load() this never quarantines or rewrites the source file.
        /// </summary>
        internal static bool ValidateSerializedHistory(string raw)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(raw)) return false;
                var serializer = new JavaScriptSerializer();
                RunHistoryFile file = serializer.Deserialize<RunHistoryFile>(raw);
                if (file == null) return false;
                if (file.Schema <= 0 || file.Schema > 2) return false;
                if (file.Runs == null) return true;
                foreach (RunRecord run in file.Runs)
                {
                    if (run != null && string.IsNullOrEmpty(run.Id)) return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private RunHistoryFile LoadLocked()
        {
            lastError = "";
            try
            {
                if (!File.Exists(path)) return new RunHistoryFile();
                string raw = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(raw)) return new RunHistoryFile();
                var file = serializer.Deserialize<RunHistoryFile>(raw);
                if (file == null) throw new InvalidDataException("empty history");
                if (file.Schema <= 0 || file.Schema > 2)
                {
                    throw new InvalidDataException("unsupported schema");
                }
                if (file.Runs == null) file.Runs = new List<RunRecord>();
                file.Runs.RemoveAll(delegate(RunRecord r) { return r == null || string.IsNullOrEmpty(r.Id); });
                foreach (RunRecord run in file.Runs) Normalize(run);
                Sort(file.Runs);
                return file;
            }
            catch (Exception ex)
            {
                lastError = ex.GetType().Name + ": " + ex.Message;
                QuarantineLocked();
                return new RunHistoryFile();
            }
        }

        private static void Normalize(RunRecord run)
        {
            if (run.Effective == null) run.Effective = new Dictionary<string, string>();
            if (run.Hardware == null) run.Hardware = new Dictionary<string, string>();
            if (run.Gpus == null) run.Gpus = new List<RunGpuSnapshot>();
            if (run.Phases == null) run.Phases = new Dictionary<string, RunPhaseStats>();
            if (run.Requests == null) run.Requests = new RunRequestSummary();
            if (run.Requests.RecentRequests == null) run.Requests.RecentRequests = new List<RunRequestEntry>();
            // Records saved when the console exited while the service kept
            // running were historically left as "running". They are no longer
            // observed by any console session, so normalize legacy entries too.
            if (run.ConsoleExitWhileRunning &&
                string.Equals(run.Status, "running", StringComparison.OrdinalIgnoreCase))
                run.Status = "console_exit";
            foreach (var pair in run.Phases)
            {
                if (pair.Value == null) run.Phases[pair.Key] = new RunPhaseStats();
                else if (pair.Value.Values == null) pair.Value.Values = new Dictionary<string, MetricStats>();
            }
        }

        private static DateTime ParseTime(string text)
        {
            DateTime parsed;
            if (!string.IsNullOrEmpty(text) &&
                DateTime.TryParse(text, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out parsed))
            {
                return parsed;
            }
            return DateTime.MinValue;
        }

        private static void Sort(List<RunRecord> runs)
        {
            // Ended runs first, newest end time first; a run still in
            // progress (no end time) sorts by its start time.
            runs.Sort(delegate(RunRecord a, RunRecord b)
            {
                DateTime ta = ParseTime(string.IsNullOrEmpty(a.EndedAt) ? a.StartedAt : a.EndedAt);
                DateTime tb = ParseTime(string.IsNullOrEmpty(b.EndedAt) ? b.StartedAt : b.EndedAt);
                int cmp = tb.CompareTo(ta);
                if (cmp != 0) return cmp;
                return string.CompareOrdinal(b.StartedAt ?? "", a.StartedAt ?? "");
            });
        }

        private bool WriteLocked(RunHistoryFile file)
        {
            try
            {
                Sort(file.Runs);
                while (file.Runs.Count > MaxRecords)
                {
                    file.Runs.RemoveAt(file.Runs.Count - 1);
                }
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                file.Schema = 2;
                string json = serializer.Serialize(file);
                string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(tmp, json, new UTF8Encoding(false));
                    if (File.Exists(path))
                    {
                        try { File.Replace(tmp, path, null); }
                        catch (PlatformNotSupportedException) { File.Copy(tmp, path, true); File.Delete(tmp); }
                        catch (IOException) { File.Copy(tmp, path, true); File.Delete(tmp); }
                    }
                    else File.Move(tmp, path);
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
                lastError = "";
                return true;
            }
            catch (Exception ex)
            {
                lastError = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        internal bool Save(RunRecord record)
        {
            if (record == null || string.IsNullOrEmpty(record.Id)) return false;
            lock (gate)
            {
                RunHistoryFile file = LoadLocked();
                Normalize(record);
                int index = file.Runs.FindIndex(delegate(RunRecord r)
                {
                    return string.Equals(r.Id, record.Id, StringComparison.Ordinal);
                });
                if (index >= 0) file.Runs[index] = record;
                else file.Runs.Add(record);
                if (!WriteLocked(file))
                {
                    return false;
                }
                return true;
            }
        }

        internal bool Delete(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            lock (gate)
            {
                RunHistoryFile file = LoadLocked();
                int removed = file.Runs.RemoveAll(delegate(RunRecord r)
                {
                    return string.Equals(r.Id, id, StringComparison.Ordinal);
                });
                if (removed == 0) return true;
                return WriteLocked(file);
            }
        }

        internal bool Clear()
        {
            lock (gate)
            {
                return WriteLocked(new RunHistoryFile());
            }
        }

        private static bool ValidPositive(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && value > 0;
        }

        /// <summary>
        /// Best observed peak rate for display and CSV export. Fuses runtime
        /// samples with completed-request maxima and /metrics.best so brief
        /// bursts missed between 1 Hz polls still show accurate peak speed.
        /// For legacy schema-2 records where stale batch-mode prefill carried
        /// a small value below the average, clamps up to the known request peak.
        /// </summary>
        internal static double EffectivePeakRate(RunRequestSummary q, bool decode)
        {
            if (q == null) return 0;
            RunRuntimeRateStats stats = q.RuntimeRates == null
                ? null : (decode ? q.RuntimeRates.Decode : q.RuntimeRates.Prefill);
            double peak = (stats != null && stats.Samples > 0 && ValidPositive(stats.MaxTokS))
                ? stats.MaxTokS : 0;
            if (q.ScopeVersion < 2) return peak;
            double actualMax = decode ? q.ActualDecodeMaxTokS : q.ActualPrefillMaxTokS;
            double best = decode ? q.BestDecodeTokS : q.BestPrefillTokS;
            if (ValidPositive(actualMax) && actualMax > peak) peak = actualMax;
            if (ValidPositive(best) && best > peak) peak = best;
            if (!decode && q.ScopeVersion == 2 && ValidPositive(q.ActualPrefillTokS) && peak < q.ActualPrefillTokS)
            {
                if (ValidPositive(q.PrefillMaxTokS) && q.PrefillMaxTokS > peak) peak = q.PrefillMaxTokS;
                if (q.ActualPrefillTokS > peak) peak = q.ActualPrefillTokS;
            }
            return peak;
        }

        internal static RunBenchSummary TryExtractBenchSummary(RunRequestSummary q)
        {
            if (q == null || q.RecentRequests == null || q.RecentRequests.Count < 4) return null;
            List<RunRequestEntry> list = q.RecentRequests;
            for (int i = list.Count - 4; i >= 0; i--)
            {
                RunRequestEntry r0 = list[i];
                RunRequestEntry r1 = list[i + 1];
                RunRequestEntry r2 = list[i + 2];
                RunRequestEntry r3 = list[i + 3];
                if (r0 == null || r1 == null || r2 == null || r3 == null) continue;
                if (!IsBenchChatCandidate(r0) || !IsBenchChatCandidate(r1) ||
                    !IsBenchChatCandidate(r2) || !IsBenchChatCandidate(r3)) continue;

                // Official Basalt bench.js order: conv, struct, prose, prefill.
                if (r0.PromptTokens < 20 || r0.PromptTokens > 150 ||
                    r0.OutputTokens <= 0 || !ValidPositive(r0.DecodeTokS)) continue;
                if (r1.PromptTokens < 55 || r1.PromptTokens > 260 ||
                    r1.PromptTokens <= r0.PromptTokens ||
                    r1.OutputTokens < 800 || !ValidPositive(r1.DecodeTokS)) continue;
                if (r2.PromptTokens < 10 || r2.PromptTokens > 120 ||
                    r2.PromptTokens >= r1.PromptTokens ||
                    r2.OutputTokens <= 0 || !ValidPositive(r2.DecodeTokS)) continue;
                if (r3.PromptTokens < 8000 ||
                    r3.OutputTokens <= 0 || r3.OutputTokens > 64 ||
                    r3.PromptMs <= 0) continue;

                double prefillRate = r3.PromptTokens / (r3.PromptMs / 1000.0);
                if (!ValidPositive(prefillRate) || prefillRate > RunAggregator.MaxPlausiblePrefillTokS)
                    continue;

                string prefillLabel = (r3.PromptTokens >= 12000 && r3.PromptTokens <= 20000)
                    ? "Prefill (16K)"
                    : "Prefill (" + ((long)Math.Round(r3.PromptTokens / 1000.0)).ToString(CultureInfo.InvariantCulture) + "K)";

                return new RunBenchSummary
                {
                    ConvIndex = i,
                    StructIndex = i + 1,
                    ProseIndex = i + 2,
                    PrefillIndex = i + 3,
                    ConversationTokS = r0.DecodeTokS,
                    StructuredJsonTokS = r1.DecodeTokS,
                    ProseTokS = r2.DecodeTokS,
                    Prefill16kTokS = prefillRate,
                    PrefillLabel = prefillLabel,
                    PrefillPromptTokens = r3.PromptTokens,
                    PrefillPromptMs = r3.PromptMs,
                    IsPureBenchRun = (q.TotalRequests == 4 && list.Count == 4)
                };
            }
            return null;
        }

        private static bool IsBenchChatCandidate(RunRequestEntry entry)
        {
            if (entry == null || entry.ReusedTokens != 0) return false;
            return string.IsNullOrEmpty(entry.Path) ||
                string.Equals(entry.Path, "/v1/chat/completions", StringComparison.OrdinalIgnoreCase);
        }

        internal static string CsvHeader()
        {
            return "id,started_at,ended_at,status,stop_reason,partial,model,profile,context_tokens," +
                "requests_completed,requests_length,requests_cancelled,requests_error,output_tokens,reused_tokens," +
                "decode_tok_s,decode_max_tok_s,prefill_tok_s,prefill_max_tok_s," +
                "first_token_s,first_token_max_s,wall_tok_s,cpu_mean_pct,gpu_mean_pct,gpu_temp_max_c," +
                "gpu_power_mean_w,ram_used_peak_mib,process_rss_peak_mib,vram_peak_mib,disk_read_peak_kibps," +
                "disk_write_peak_kibps,note,decode_missing,prefill_missing,wall_timing_missing," +
                "stats_version,actual_request_count,actual_valid_requests,actual_valid_output_tokens," +
                "actual_new_read_tokens,actual_decode_tok_s,actual_decode_seconds,actual_decode_samples," +
                "actual_decode_missing,actual_prefill_tok_s,actual_prefill_seconds,actual_prefill_samples," +
                "actual_prefill_missing,actual_first_token_mean_s,actual_first_token_max_s," +
                "actual_first_token_samples,actual_wall_tok_s,actual_wall_output_tokens,actual_wall_seconds," +
                "actual_wall_timing_samples,actual_wall_timing_missing,actual_max_concurrent," +
                "actual_max_concurrent_available,runtime_recorded,runtime_decode_mean_tok_s," +
                "runtime_decode_max_tok_s,runtime_decode_samples," +
                "runtime_decode_covered_s,runtime_decode_mean_method,runtime_decode_mixed_skipped," +
                "runtime_prefill_mean_tok_s,runtime_prefill_max_tok_s," +
                "runtime_prefill_samples,runtime_prefill_covered_s,runtime_prefill_mean_method," +
                "runtime_prefill_mixed_skipped," +
                "best_decode_tok_s,best_prefill_tok_s,actual_decode_max_tok_s,actual_prefill_max_tok_s," +
                "total_prompt_ms,total_decode_ms,draft_accepted,draft_offered,draft_accept_pct,draft_len_mean," +
                "expert_hit_pct,expert_pcie_pct,expert_ssd_pct,expert_slots,expert_total";
        }

        private static string CsvRate(double value, int samples, bool available, string format)
        {
            if (!available || samples <= 0 || double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
                return "";
            return value.ToString(format, CultureInfo.InvariantCulture);
        }

        private static string CsvRange(int samples, double value, string format)
        {
            // A range is only meaningful with at least two valid samples.
            if (samples < 2 || double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
                return "";
            return value.ToString(format, CultureInfo.InvariantCulture);
        }

        private static string CsvInt(long value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        private static string Csv(string value)
        {
            string text = value ?? "";
            if (text.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0)
            {
                return "\"" + text.Replace("\"", "\"\"") + "\"";
            }
            return text;
        }

        private static double StatMean(RunRecord run, string phase, string metric)
        {
            RunPhaseStats p;
            if (run.Phases != null && run.Phases.TryGetValue(phase, out p) && p != null && p.Values != null)
            {
                MetricStats s;
                if (p.Values.TryGetValue(metric, out s) && s != null && s.Count > 0) return s.Mean;
            }
            return 0;
        }

        private static double StatMax(RunRecord run, string phase, string metric)
        {
            RunPhaseStats p;
            if (run.Phases != null && run.Phases.TryGetValue(phase, out p) && p != null && p.Values != null)
            {
                MetricStats s;
                if (p.Values.TryGetValue(metric, out s) && s != null && s.Count > 0) return s.Max;
            }
            return 0;
        }

        private static double PeakAcross(RunRecord run, string metric, bool mean)
        {
            double best = 0;
            if (run.Phases == null) return 0;
            foreach (var pair in run.Phases)
            {
                double value = mean ? StatMean(run, pair.Key, metric) : StatMax(run, pair.Key, metric);
                if (value > best) best = value;
            }
            return best;
        }

        internal static string CsvRow(RunRecord run)
        {
            RunRequestSummary q = run.Requests ?? new RunRequestSummary();
            var parts = new List<string>
            {
                Csv(run.Id), Csv(run.StartedAt), Csv(run.EndedAt), Csv(run.Status), Csv(run.StopReason),
                run.Partial ? "1" : "0", Csv(run.ModelAlias), Csv(run.Profile),
                run.ContextTokens.ToString(CultureInfo.InvariantCulture),
                q.CompletedCount.ToString(CultureInfo.InvariantCulture),
                q.LengthCount.ToString(CultureInfo.InvariantCulture),
                q.CancelledCount.ToString(CultureInfo.InvariantCulture),
                q.ErrorCount.ToString(CultureInfo.InvariantCulture),
                q.OutputTokens.ToString(CultureInfo.InvariantCulture),
                q.ReusedTokens.ToString(CultureInfo.InvariantCulture),
                q.DecodeTokS.ToString("F2", CultureInfo.InvariantCulture),
                q.DecodeMaxTokS.ToString("F2", CultureInfo.InvariantCulture),
                q.PrefillTokS.ToString("F2", CultureInfo.InvariantCulture),
                q.PrefillMaxTokS.ToString("F2", CultureInfo.InvariantCulture),
                q.FirstTokenMeanS.ToString("F3", CultureInfo.InvariantCulture),
                q.FirstTokenMaxS.ToString("F3", CultureInfo.InvariantCulture),
                q.WallThroughputAvailable ? q.WallThroughputTokS.ToString("F2", CultureInfo.InvariantCulture) : "",
                PeakAcross(run, "cpuPct", true).ToString("F1", CultureInfo.InvariantCulture),
                PeakAcross(run, "gpuPct", true).ToString("F1", CultureInfo.InvariantCulture),
                PeakAcross(run, "gpuTempC", false).ToString("F1", CultureInfo.InvariantCulture),
                PeakAcross(run, "gpuPowerW", true).ToString("F1", CultureInfo.InvariantCulture),
                PeakAcross(run, "systemRamUsedMiB", false).ToString("F0", CultureInfo.InvariantCulture),
                PeakAcross(run, "processTreeRssMiB", false).ToString("F0", CultureInfo.InvariantCulture),
                PeakAcross(run, "vramUsedMiB", false).ToString("F0", CultureInfo.InvariantCulture),
                PeakAcross(run, "diskReadKiBps", false).ToString("F1", CultureInfo.InvariantCulture),
                PeakAcross(run, "diskWriteKiBps", false).ToString("F1", CultureInfo.InvariantCulture),
                Csv(run.Note),
                q.DecodeMissingCount.ToString(CultureInfo.InvariantCulture),
                q.PrefillMissingCount.ToString(CultureInfo.InvariantCulture),
                q.WallTimingMissingCount.ToString(CultureInfo.InvariantCulture)
            };
            bool hasActual = q.ScopeVersion >= 2;
            parts.Add(hasActual ? q.ScopeVersion.ToString(CultureInfo.InvariantCulture) : "0");
            if (hasActual)
            {
                parts.Add(CsvInt(q.ActualRequestCount));
                parts.Add(CsvInt(q.ActualValidRequests));
                parts.Add(CsvInt(q.ActualOutputTokens));
                parts.Add(CsvInt(q.ActualNewReadTokens));
                parts.Add(CsvRate(q.ActualDecodeTokS, q.ActualDecodeSamples, q.ActualDecodeSamples > 0, "F2"));
                parts.Add(q.ActualDecodeSamples > 0
                    ? q.ActualDecodeSeconds.ToString("F6", CultureInfo.InvariantCulture) : "");
                parts.Add(CsvInt(q.ActualDecodeSamples));
                parts.Add(CsvInt(q.ActualDecodeMissingCount));
                parts.Add(CsvRate(q.ActualPrefillTokS, q.ActualPrefillSamples, q.ActualPrefillSamples > 0, "F2"));
                parts.Add(q.ActualPrefillSamples > 0
                    ? q.ActualPrefillSeconds.ToString("F6", CultureInfo.InvariantCulture) : "");
                parts.Add(CsvInt(q.ActualPrefillSamples));
                parts.Add(CsvInt(q.ActualPrefillMissingCount));
                parts.Add(CsvRate(q.ActualFirstTokenMeanS, q.ActualFirstTokenSamples,
                    q.ActualFirstTokenSamples > 0, "F3"));
                parts.Add(CsvRange(q.ActualFirstTokenSamples, q.ActualFirstTokenMaxS, "F3"));
                parts.Add(CsvInt(q.ActualFirstTokenSamples));
                parts.Add(q.ActualWallThroughputAvailable
                    ? q.ActualWallThroughputTokS.ToString("F2", CultureInfo.InvariantCulture) : "");
                parts.Add(q.ActualWallThroughputAvailable ? CsvInt(q.ActualWallOutputTokens) : "");
                parts.Add(q.ActualWallThroughputAvailable
                    ? q.ActualWallSeconds.ToString("F6", CultureInfo.InvariantCulture) : "");
                parts.Add(CsvInt(q.ActualWallTimingSamples));
                parts.Add(CsvInt(q.ActualWallTimingMissingCount));
                parts.Add(q.ActualMaxConcurrentAvailable
                    ? q.ActualMaxConcurrent.ToString("F1", CultureInfo.InvariantCulture) : "");
                parts.Add(q.ActualMaxConcurrentAvailable ? "1" : "0");
            }
            else
            {
                // Legacy record: actual-request fields were never collected.
                for (int i = 0; i < 22; i++) parts.Add("");
            }
            bool runtimeRecorded = q.RuntimeRates != null;
            parts.Add(runtimeRecorded ? "1" : "0");
            AppendRuntimeCsv(parts, runtimeRecorded ? q.RuntimeRates.Decode : null, EffectivePeakRate(q, true));
            AppendRuntimeCsv(parts, runtimeRecorded ? q.RuntimeRates.Prefill : null, EffectivePeakRate(q, false));
            if (hasActual)
            {
                parts.Add(ValidPositive(q.BestDecodeTokS) ? q.BestDecodeTokS.ToString("F2", CultureInfo.InvariantCulture) : "");
                parts.Add(ValidPositive(q.BestPrefillTokS) ? q.BestPrefillTokS.ToString("F2", CultureInfo.InvariantCulture) : "");
                parts.Add(ValidPositive(q.ActualDecodeMaxTokS) ? q.ActualDecodeMaxTokS.ToString("F2", CultureInfo.InvariantCulture) : "");
                parts.Add(ValidPositive(q.ActualPrefillMaxTokS) ? q.ActualPrefillMaxTokS.ToString("F2", CultureInfo.InvariantCulture) : "");
                parts.Add(ValidPositive(q.TotalPromptMs) ? q.TotalPromptMs.ToString("F1", CultureInfo.InvariantCulture) : "");
                parts.Add(ValidPositive(q.TotalDecodeMs) ? q.TotalDecodeMs.ToString("F1", CultureInfo.InvariantCulture) : "");
                parts.Add(q.DraftsOffered > 0 ? CsvInt(q.DraftsAccepted) : "");
                parts.Add(q.DraftsOffered > 0 ? CsvInt(q.DraftsOffered) : "");
                parts.Add(q.DraftsOffered > 0
                    ? (100.0 * q.DraftsAccepted / q.DraftsOffered).ToString("F1", CultureInfo.InvariantCulture) : "");
                parts.Add(ValidPositive(q.DraftLenMean) ? q.DraftLenMean.ToString("F2", CultureInfo.InvariantCulture) : "");
                parts.Add(q.ExpertHitSamples > 0
                    ? (100.0 * q.ExpertHitRate).ToString("F1", CultureInfo.InvariantCulture) : "");
                parts.Add(q.ExpertHitSamples > 0
                    ? (100.0 * q.ExpertPcieShare).ToString("F1", CultureInfo.InvariantCulture) : "");
                parts.Add(q.ExpertHitSamples > 0
                    ? (100.0 * q.ExpertSsdShare).ToString("F1", CultureInfo.InvariantCulture) : "");
                parts.Add(run.ExpertTotal > 0 ? CsvInt(run.ExpertSlots) : "");
                parts.Add(run.ExpertTotal > 0 ? CsvInt(run.ExpertTotal) : "");
            }
            else
            {
                for (int i = 0; i < 15; i++) parts.Add("");
            }
            return string.Join(",", parts.ToArray());
        }

        private static void AppendRuntimeCsv(List<string> parts, RunRuntimeRateStats stats, double effectiveMax)
        {
            if (stats == null && !ValidPositive(effectiveMax))
            {
                // 6 columns per phase: mean, max, samples, covered, method, mixed-skipped.
                for (int i = 0; i < 6; i++) parts.Add("");
                return;
            }
            int samples = stats != null ? stats.Samples : 0;
            parts.Add(stats != null ? CsvRate(stats.MeanTokS, samples, samples > 0, "F2") : "");
            parts.Add(ValidPositive(effectiveMax)
                ? effectiveMax.ToString("F2", CultureInfo.InvariantCulture) : "");
            parts.Add(stats != null ? CsvInt(samples) : "");
            parts.Add(stats != null && samples > 0
                ? stats.CoveredSeconds.ToString("F2", CultureInfo.InvariantCulture) : "");
            parts.Add(stats != null && samples > 0 ? (stats.MeanTimeWeighted ? "time_weighted" : "arithmetic") : "");
            parts.Add(stats != null ? CsvInt(stats.MixedConcurrencySkipped) : "");
        }

        internal static bool ExportCsv(string target, IList<RunRecord> runs)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine(CsvHeader());
                if (runs != null)
                {
                    foreach (RunRecord run in runs)
                    {
                        if (run != null) sb.AppendLine(CsvRow(run));
                    }
                }
                File.WriteAllText(target, sb.ToString(), new UTF8Encoding(true));
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    internal sealed class RunRequestRow
    {
        internal string Id;
        internal string Key;
        internal long Sequence;
        internal string Slot;
        internal string Path;
        internal string Finish;
        internal long PromptTokens;
        internal long Reused;
        internal double PromptMs;
        internal long OutputTokens;
        internal double DecodeTokS;
        internal double DecodeMs;
        internal double TtftS;
        internal double StartTimeSec;
        internal double EndTimeSec;
        internal double DurationS;
        internal double DurationExactMs;
        internal long DraftsOffered;
        internal long DraftsAccepted;
        internal double DraftLen;
        internal bool HasHitRate;
        internal double HitRate;
        internal bool HasPcieShare;
        internal double PcieShare;
        internal bool HasSsdShare;
        internal double SsdShare;
    }

    internal sealed class RunSample
    {
        internal string Phase;
        internal DateTime TimeUtc;
        internal Dictionary<string, double> Values = new Dictionary<string, double>();
    }

    /// <summary>One successful /metrics status poll, recorded in the
    /// run-history runtime speed sampler (separate from hardware sampling).</summary>
    internal sealed class RunRuntimeRateSample
    {
        internal long PollId;
        internal string InstanceKey = "";
        internal string RequestKey = "";
        internal string Phase = ""; // "decode" or "prefill" (mapped from live.state)
        internal double Rate;
        internal double MonotonicSeconds;
        internal bool MixedConcurrency;
        internal double ElapsedSeconds;
        internal long GeneratedTokens;
        internal long PromptTokens;
        internal long ReusedTokens;
        internal long PrefillDone;
        internal bool HasSlotPrefillState;
    }

    internal static class RunMonotonicClock
    {
        internal static double NowSeconds()
        {
            try
            {
                return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            }
            catch
            {
                return 0;
            }
        }
    }

    /// <summary>Streaming per-run aggregation: phase metrics and request summary.</summary>
    internal sealed class RunAggregator
    {
        internal const long MinPrefillRateTokens = 512;
        internal const double MaxPlausiblePrefillTokS = 200000.0;
        internal const long BestMinDecodeTokens = 256;
        internal const long MinDecodeRateTokens = 16;
        private const int MaxStoredRequests = 50;
        private const int MaxValuesPerMetric = 20000;
        private readonly object gate = new object();
        private readonly Dictionary<string, PhaseAccumulator> phases = new Dictionary<string, PhaseAccumulator>();
        private string lastPhase = "load";
        private DateTime lastSampleUtc = DateTime.MinValue;

        private sealed class PhaseAccumulator
        {
            internal int Samples;
            internal double Seconds;
            internal Dictionary<string, List<double>> Values = new Dictionary<string, List<double>>();
        }

        private readonly HashSet<string> seenKeys = new HashSet<string>();
        private long lastSequence = -1;
        private bool windowOverflow;
        private int completed, length, cancelled, error, other, total;
        private long promptTokens, reusedTokens, outputTokens;
        private long decodeSampleTokens, prefillSampleTokens, wallOutputTokens;
        private double decodeSeconds, prefillSeconds;
        private int decodeSamples, decodeMissingCount, prefillSamples, prefillMissingCount;
        private double firstTokenSum;
        private double firstTokenMin = double.MaxValue, firstTokenMax;
        private double decodeMin = double.MaxValue, decodeMax;
        private double prefillMin = double.MaxValue, prefillMax;
        private int firstTokenSamples;
        private int concurrencyLimit;
        private sealed class RequestSpan
        {
            internal string Slot;
            internal double Start;
            internal double End;
        }
        private readonly List<RequestSpan> intervals = new List<RequestSpan>(2048);
        private double earliestStart = double.MaxValue, latestEnd = double.MinValue;
        private int wallTimingSamples, wallTimingMissingCount;

        // Actual-request scope (stop + length + cancelled, excluding error/unknown).
        private int actualRequestCount;
        private long actualOutputTokens, actualNewReadTokens;
        private double actualDecodeSeconds, actualPrefillSeconds;
        private double actualDecodeMax, actualDecodeBest256, actualDecodeBest16;
        private double actualPrefillMax;
        private int actualDecodeSamples, actualDecodeMissingCount;
        private int actualPrefillSamples, actualPrefillMissingCount, actualPrefillShortSkippedCount;
        private double totalPromptMs, totalDecodeMs;
        private double actualFirstTokenSum;
        private double actualFirstTokenMin = double.MaxValue, actualFirstTokenMax;
        private int actualFirstTokenSamples;
        private readonly List<RequestSpan> actualIntervals = new List<RequestSpan>(2048);
        private long actualWallOutputTokens;
        private double actualEarliestStart = double.MaxValue, actualLatestEnd = double.MinValue;
        private int actualWallTimingSamples, actualWallTimingMissingCount;

        // Official-parity /metrics.best, drafting, expert-hit and recent-request tracking.
        private double seedBestDecodeTime, seedBestPrefillTime;
        private double observedBestDecode, observedBestPrefill;
        private long draftsOffered, draftsAccepted;
        private double draftLenWeightSum, draftLenWeight;
        private int draftSamples;
        private double expertHitWeightSum, expertPcieWeightSum, expertSsdWeightSum;
        private double expertHitWeight, expertPcieWeight, expertSsdWeight;
        private int expertHitSamples;
        private sealed class StoredRequestItem
        {
            internal long Sequence;
            internal RunRequestEntry Entry;
        }
        private readonly List<StoredRequestItem> storedRequests = new List<StoredRequestItem>(64);

        // Runtime speed samples: constant-space per-phase statistics.
        private const double MaxRuntimeSampleGapSeconds = 5.0;
        private sealed class RuntimePhaseAccumulator
        {
            internal int Samples;
            internal int CoveredSamples;
            internal int MixedSkipped;
            internal double Sum;
            internal double Min = double.MaxValue;
            internal double Max;
            internal double WeightedArea;
            internal double CoveredSeconds;
        }
        private readonly RuntimePhaseAccumulator runtimeDecode = new RuntimePhaseAccumulator();
        private readonly RuntimePhaseAccumulator runtimePrefill = new RuntimePhaseAccumulator();
        private bool hasRuntimePrev;
        private string runtimePrevInstance = "";
        private string runtimePrevRequest = "";
        private string runtimePrevPhase = "";
        private double runtimePrevTime;
        private double runtimePrevRate;
        private bool runtimePrevCovered;
        private double runtimePrevElapsed;
        private long runtimePrevGenerated;
        private long lastRuntimePollId;

        internal void ObserveState(string state, long queued)
        {
            lock (gate)
            {
                // no-op marker: phases are driven by AddSample
            }
        }

        internal void SetConcurrencyLimit(int limit)
        {
            lock (gate)
            {
                concurrencyLimit = limit > 0 ? limit : 0;
            }
        }

        internal void SeedRequests(IEnumerable<RunRequestRow> rows)
        {
            if (rows == null) return;
            lock (gate)
            {
                foreach (RunRequestRow row in rows)
                {
                    if (row == null) continue;
                    seenKeys.Add(RowKey(row));
                    if (row.Sequence > 0 && row.Sequence > lastSequence)
                        lastSequence = row.Sequence;
                }
            }
        }

        private static string RuntimePhase(string phase)
        {
            string p = (phase ?? "").Trim().ToLowerInvariant();
            if (p == "decode" || p == "generating") return "decode";
            if (p == "prefill" || p == "reading") return "prefill";
            return null;
        }

        private void ResetRuntimeAdjacency()
        {
            hasRuntimePrev = false;
            runtimePrevInstance = "";
            runtimePrevRequest = "";
            runtimePrevPhase = "";
            runtimePrevElapsed = 0;
            runtimePrevGenerated = 0;
            runtimePrevCovered = false;
        }

        internal void ObserveRuntimeDisconnect()
        {
            lock (gate)
            {
                ResetRuntimeAdjacency();
            }
        }

        internal void SeedBestBaseline(double decodeTimeSec, double prefillTimeSec)
        {
            lock (gate)
            {
                if (FinitePositive(decodeTimeSec) && decodeTimeSec > seedBestDecodeTime)
                    seedBestDecodeTime = decodeTimeSec;
                if (FinitePositive(prefillTimeSec) && prefillTimeSec > seedBestPrefillTime)
                    seedBestPrefillTime = prefillTimeSec;
            }
        }

        internal void ObserveBest(double decodeTokS, double decodeTimeSec,
            double prefillTokS, double prefillTimeSec)
        {
            lock (gate)
            {
                if (FinitePositive(decodeTokS) &&
                    (seedBestDecodeTime <= 0 || decodeTimeSec > seedBestDecodeTime) &&
                    decodeTokS > observedBestDecode)
                {
                    observedBestDecode = decodeTokS;
                }
                if (FinitePositive(prefillTokS) && prefillTokS <= MaxPlausiblePrefillTokS &&
                    (seedBestPrefillTime <= 0 || prefillTimeSec > seedBestPrefillTime) &&
                    prefillTokS > observedBestPrefill)
                {
                    observedBestPrefill = prefillTokS;
                }
            }
        }

        internal void ObserveRuntimeRate(RunRuntimeRateSample sample)
        {
            if (sample == null) return;
            lock (gate)
            {
                if (sample.PollId > 0)
                {
                    // The same successful /metrics poll must only be recorded
                    // once; a later poll with the same numeric rate still counts.
                    if (sample.PollId == lastRuntimePollId) return;
                    lastRuntimePollId = sample.PollId;
                }
                string phase = RuntimePhase(sample.Phase);
                if (sample.MixedConcurrency)
                {
                    if (phase == "decode") runtimeDecode.MixedSkipped++;
                    else if (phase == "prefill") runtimePrefill.MixedSkipped++;
                    ResetRuntimeAdjacency();
                    return;
                }
                bool validTime = !double.IsNaN(sample.MonotonicSeconds) &&
                    !double.IsInfinity(sample.MonotonicSeconds) && sample.MonotonicSeconds > 0;
                if (phase == null || !validTime || !FinitePositive(sample.Rate))
                {
                    // Idle/loading/queued states, missing fields and invalid
                    // (zero/negative/NaN/Infinity) rates never enter the sample
                    // series and break adjacency for duration weighting.
                    ResetRuntimeAdjacency();
                    return;
                }
                if (phase == "prefill")
                {
                    if (sample.Rate > MaxPlausiblePrefillTokS)
                    {
                        ResetRuntimeAdjacency();
                        return;
                    }
                    long reused = Math.Max(0, sample.ReusedTokens);
                    if (sample.PromptTokens > 0 &&
                        Math.Max(0, sample.PromptTokens - reused) < MinPrefillRateTokens)
                    {
                        // Short prompts and cached-prefix continuations are
                        // dominated by fixed dispatch overhead (matches Basalt MIN_PP_RATE_TOKENS).
                        ResetRuntimeAdjacency();
                        return;
                    }
                    if (sample.HasSlotPrefillState && sample.PrefillDone <= reused)
                    {
                        // Batch mode does not clear engine.prefill_tok_s_mean at
                        // request start; reject stale carry-over before PP/PL advances.
                        ResetRuntimeAdjacency();
                        return;
                    }
                }
                RuntimePhaseAccumulator acc = phase == "decode" ? runtimeDecode : runtimePrefill;
                string instanceKey = sample.InstanceKey ?? "";
                string requestKey = sample.RequestKey ?? "";
                acc.Samples++;
                acc.Sum += sample.Rate;
                if (sample.Rate < acc.Min) acc.Min = sample.Rate;
                if (sample.Rate > acc.Max) acc.Max = sample.Rate;
                bool elapsedReset = hasRuntimePrev && runtimePrevElapsed > 0 && sample.ElapsedSeconds > 0 &&
                    sample.ElapsedSeconds + 0.05 < runtimePrevElapsed;
                bool generatedReset = hasRuntimePrev && runtimePrevGenerated > 0 &&
                    sample.GeneratedTokens > 0 && sample.GeneratedTokens + 1 < runtimePrevGenerated;
                bool sameContext = hasRuntimePrev && !elapsedReset && !generatedReset &&
                    string.Equals(instanceKey, runtimePrevInstance, StringComparison.Ordinal) &&
                    string.Equals(requestKey, runtimePrevRequest, StringComparison.Ordinal) &&
                    string.Equals(phase, runtimePrevPhase, StringComparison.Ordinal);
                double dt = sameContext ? sample.MonotonicSeconds - runtimePrevTime : 0;
                bool connects = sameContext && dt > 0 && dt <= MaxRuntimeSampleGapSeconds;
                if (connects)
                {
                    acc.WeightedArea += (runtimePrevRate + sample.Rate) * 0.5 * dt;
                    acc.CoveredSeconds += dt;
                    if (!runtimePrevCovered) acc.CoveredSamples++;
                    acc.CoveredSamples++;
                    runtimePrevCovered = true;
                }
                else
                {
                    runtimePrevCovered = false;
                }
                hasRuntimePrev = true;
                runtimePrevInstance = instanceKey;
                runtimePrevRequest = requestKey;
                runtimePrevPhase = phase;
                runtimePrevTime = sample.MonotonicSeconds;
                runtimePrevRate = sample.Rate;
                runtimePrevElapsed = sample.ElapsedSeconds;
                runtimePrevGenerated = sample.GeneratedTokens;
            }
        }

        internal void AddSample(string phase, DateTime utc, IDictionary<string, double> values)
        {
            if (string.IsNullOrEmpty(phase)) phase = "idle";
            if (utc == DateTime.MinValue) utc = DateTime.UtcNow;
            lock (gate)
            {
                var acc = GetPhase(phase);
                if (lastSampleUtc != DateTime.MinValue)
                {
                    double delta = (utc - lastSampleUtc).TotalSeconds;
                    if (delta > 0 && delta < 60)
                    {
                        // The interval since the previous poll belongs to the
                        // state observed during that interval.
                        GetPhase(lastPhase).Seconds += delta;
                    }
                }
                lastSampleUtc = utc;
                lastPhase = phase;
                acc.Samples++;
                if (values != null)
                {
                    foreach (var pair in values)
                    {
                        if (double.IsNaN(pair.Value) || double.IsInfinity(pair.Value) || pair.Value < 0) continue;
                        List<double> list;
                        if (!acc.Values.TryGetValue(pair.Key, out list))
                        {
                            list = new List<double>();
                            acc.Values[pair.Key] = list;
                        }
                        if (list.Count < MaxValuesPerMetric) list.Add(pair.Value);
                    }
                }
            }
        }

        private PhaseAccumulator GetPhase(string phase)
        {
            PhaseAccumulator acc;
            if (!phases.TryGetValue(phase, out acc) || acc == null)
            {
                acc = new PhaseAccumulator();
                phases[phase] = acc;
            }
            return acc;
        }

        private static string Category(string finish)
        {
            string f = (finish ?? "").Trim().ToLowerInvariant();
            if (f == "stop" || f == "eos" || f == "completed") return "stop";
            if (f == "length" || f == "max_tokens" || f == "max_length") return "length";
            if (f.IndexOf("cancel", StringComparison.Ordinal) >= 0 || f.IndexOf("abort", StringComparison.Ordinal) >= 0)
                return "cancel";
            if (f.IndexOf("error", StringComparison.Ordinal) >= 0 || f.IndexOf("fail", StringComparison.Ordinal) >= 0)
                return "error";
            if (f.Length == 0) return "error";
            return "other";
        }

        private static string RowKey(RunRequestRow row)
        {
            if (!string.IsNullOrEmpty(row.Key)) return row.Key;
            return row.Sequence.ToString(CultureInfo.InvariantCulture) + "|" +
                row.StartTimeSec.ToString("R", CultureInfo.InvariantCulture) + "|" +
                (row.Slot ?? "");
        }

        private static double ResolveEndTime(RunRequestRow row)
        {
            if (row.EndTimeSec > 0) return row.EndTimeSec;
            if (row.DurationExactMs > 0) return row.StartTimeSec + row.DurationExactMs / 1000.0;
            if (row.DurationS > 0) return row.StartTimeSec + row.DurationS;
            return 0;
        }

        private static bool FinitePositive(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && value > 0;
        }

        internal void ObserveRequests(IEnumerable<RunRequestRow> rows)
        {
            if (rows == null) return;
            lock (gate)
            {
                var unseenKeys = new List<string>();
                var batchKeys = new HashSet<string>();
                var unseen = new List<RunRequestRow>();
                foreach (RunRequestRow row in rows)
                {
                    if (row == null) continue;
                    string key = RowKey(row);
                    if (!batchKeys.Add(key)) continue;
                    if (seenKeys.Contains(key)) continue;
                    unseen.Add(row);
                    unseenKeys.Add(key);
                }
                if (unseen.Count == 0) return;

                var sequenceSet = new HashSet<long>();
                foreach (RunRequestRow row in unseen)
                {
                    if (row.Sequence > 0) sequenceSet.Add(row.Sequence);
                }
                if (sequenceSet.Count > 0)
                {
                    var sequences = new List<long>(sequenceSet);
                    sequences.Sort();
                    if (lastSequence >= 0 && sequences[0] > lastSequence + 1)
                        windowOverflow = true;
                    for (int i = 1; i < sequences.Count; i++)
                    {
                        if (sequences[i] > sequences[i - 1] + 1) windowOverflow = true;
                    }
                    if (sequences[sequences.Count - 1] > lastSequence)
                        lastSequence = sequences[sequences.Count - 1];
                }

                for (int i = 0; i < unseen.Count; i++)
                {
                    RunRequestRow row = unseen[i];
                    seenKeys.Add(unseenKeys[i]);
                    total++;
                    string cat = Category(row.Finish);
                    if (cat == "stop") completed++;
                    else if (cat == "length") length++;
                    else if (cat == "cancel") cancelled++;
                    else if (cat == "error") error++;
                    else other++;

                    long prompt = Math.Max(0, row.PromptTokens);
                    long reused = Math.Max(0, Math.Min(prompt, row.Reused));
                    long output = Math.Max(0, row.OutputTokens);
                    promptTokens += prompt;
                    reusedTokens += Math.Max(0, row.Reused);
                    outputTokens += output;

                    double decodeSec = row.DecodeMs > 0 ? row.DecodeMs / 1000.0
                        : (FinitePositive(row.DecodeTokS) && output > 0 ? output / row.DecodeTokS : 0);
                    long readTokens = Math.Max(0, prompt - Math.Min(prompt, reused));

                    // Actual-request scope: stopped, length-truncated and
                    // cancelled requests that actually produced output. Error
                    // and unknown states stay out of every rate ratio.
                    bool actualEligible = cat == "stop" || cat == "length" || cat == "cancel";
                    if (actualEligible)
                    {
                        actualRequestCount++;
                        if (FinitePositive(row.PromptMs)) totalPromptMs += row.PromptMs;
                        if (output > 0)
                        {
                            if (FinitePositive(decodeSec))
                            {
                                double reqDecodeRate = output / decodeSec;
                                actualOutputTokens += output;
                                actualDecodeSeconds += decodeSec;
                                totalDecodeMs += decodeSec * 1000.0;
                                actualDecodeSamples++;
                                if (reqDecodeRate > actualDecodeMax) actualDecodeMax = reqDecodeRate;
                                if (output >= BestMinDecodeTokens && reqDecodeRate > actualDecodeBest256)
                                    actualDecodeBest256 = reqDecodeRate;
                                if (output >= MinDecodeRateTokens && reqDecodeRate > actualDecodeBest16)
                                    actualDecodeBest16 = reqDecodeRate;
                            }
                            else
                            {
                                actualDecodeMissingCount++;
                            }
                        }
                        if (readTokens >= MinPrefillRateTokens)
                        {
                            if (FinitePositive(row.PromptMs))
                            {
                                double reqPrefillRate = readTokens / (row.PromptMs / 1000.0);
                                if (reqPrefillRate <= MaxPlausiblePrefillTokS)
                                {
                                    actualNewReadTokens += readTokens;
                                    actualPrefillSeconds += row.PromptMs / 1000.0;
                                    actualPrefillSamples++;
                                    if (reqPrefillRate > actualPrefillMax) actualPrefillMax = reqPrefillRate;
                                }
                            }
                            else
                            {
                                actualPrefillMissingCount++;
                            }
                        }
                        else if (readTokens > 0 && FinitePositive(row.PromptMs))
                        {
                            actualPrefillShortSkippedCount++;
                        }
                        // Speculative drafting and expert lookup distributions.
                        bool hasDraftSample = false;
                        if (row.DraftsOffered > 0)
                        {
                            long offered = row.DraftsOffered;
                            long accepted = Math.Max(0, Math.Min(offered, row.DraftsAccepted));
                            draftsOffered += offered;
                            draftsAccepted += accepted;
                            hasDraftSample = true;
                        }
                        if (FinitePositive(row.DraftLen))
                        {
                            double w = output > 0 ? output : 1.0;
                            draftLenWeightSum += row.DraftLen * w;
                            draftLenWeight += w;
                            hasDraftSample = true;
                        }
                        if (hasDraftSample) draftSamples++;
                        if (row.HasHitRate && !double.IsNaN(row.HitRate) &&
                            !double.IsInfinity(row.HitRate) && row.HitRate >= 0 && row.HitRate <= 1.0)
                        {
                            double w = output > 0 ? output : 1.0;
                            expertHitWeightSum += row.HitRate * w;
                            expertHitWeight += w;
                            expertHitSamples++;
                            if (row.HasPcieShare && !double.IsNaN(row.PcieShare) &&
                                !double.IsInfinity(row.PcieShare) && row.PcieShare >= 0 && row.PcieShare <= 1.0)
                            {
                                expertPcieWeightSum += row.PcieShare * w;
                                expertPcieWeight += w;
                            }
                            if (row.HasSsdShare && !double.IsNaN(row.SsdShare) &&
                                !double.IsInfinity(row.SsdShare) && row.SsdShare >= 0 && row.SsdShare <= 1.0)
                            {
                                expertSsdWeightSum += row.SsdShare * w;
                                expertSsdWeight += w;
                            }
                        }
                        if (FinitePositive(row.TtftS))
                        {
                            actualFirstTokenSum += row.TtftS;
                            actualFirstTokenSamples++;
                            if (row.TtftS < actualFirstTokenMin) actualFirstTokenMin = row.TtftS;
                            if (row.TtftS > actualFirstTokenMax) actualFirstTokenMax = row.TtftS;
                        }
                        double actualStart = row.StartTimeSec;
                        double actualEnd = FinitePositive(actualStart) ? ResolveEndTime(row) : 0;
                        if (FinitePositive(actualStart) && FinitePositive(actualEnd) && actualEnd > actualStart)
                        {
                            if (actualIntervals.Count < 4096)
                            {
                                actualIntervals.Add(new RequestSpan
                                {
                                    Slot = row.Slot,
                                    Start = actualStart,
                                    End = actualEnd
                                });
                            }
                            actualWallOutputTokens += output;
                            actualWallTimingSamples++;
                            if (actualStart < actualEarliestStart) actualEarliestStart = actualStart;
                            if (actualEnd > actualLatestEnd) actualLatestEnd = actualEnd;
                        }
                        else
                        {
                            actualWallTimingMissingCount++;
                        }
                    }

                    // Store compact per-request entry (no prompt/reply text).
                    double entryDuration = row.DurationS > 0 ? row.DurationS
                        : (row.DurationExactMs > 0 ? row.DurationExactMs / 1000.0 : 0);
                    double entryDecodeTokS = FinitePositive(row.DecodeTokS) ? row.DecodeTokS
                        : (output > 0 && FinitePositive(decodeSec) ? output / decodeSec : 0);
                    storedRequests.Add(new StoredRequestItem
                    {
                        Sequence = row.Sequence,
                        Entry = new RunRequestEntry
                        {
                            Id = string.IsNullOrEmpty(row.Id) ? ("#" + total.ToString(CultureInfo.InvariantCulture)) : row.Id,
                            Slot = row.Slot ?? "",
                            Path = row.Path ?? "",
                            Finish = row.Finish ?? "",
                            StartTimeSec = row.StartTimeSec,
                            DurationS = entryDuration,
                            PromptTokens = prompt,
                            ReusedTokens = reused,
                            PromptMs = Math.Max(0, row.PromptMs),
                            OutputTokens = output,
                            DecodeTokS = entryDecodeTokS,
                            TtftS = Math.Max(0, row.TtftS),
                            DraftsOffered = Math.Max(0, row.DraftsOffered),
                            DraftsAccepted = Math.Max(0, row.DraftsAccepted),
                            DraftLen = Math.Max(0, row.DraftLen),
                            HasHitRate = row.HasHitRate,
                            HitRate = row.HasHitRate ? Math.Max(0, Math.Min(1, row.HitRate)) : 0,
                            HasPcieShare = row.HasPcieShare,
                            PcieShare = row.HasPcieShare ? Math.Max(0, Math.Min(1, row.PcieShare)) : 0,
                            HasSsdShare = row.HasSsdShare,
                            SsdShare = row.HasSsdShare ? Math.Max(0, Math.Min(1, row.SsdShare)) : 0
                        }
                    });
                    if (storedRequests.Count > MaxStoredRequests)
                    {
                        storedRequests.Sort(delegate(StoredRequestItem a, StoredRequestItem b)
                        {
                            long sa = a.Sequence > 0 ? a.Sequence : long.MaxValue;
                            long sb = b.Sequence > 0 ? b.Sequence : long.MaxValue;
                            int cmp = sa.CompareTo(sb);
                            if (cmp != 0) return cmp;
                            return a.Entry.StartTimeSec.CompareTo(b.Entry.StartTimeSec);
                        });
                        storedRequests.RemoveRange(0, storedRequests.Count - MaxStoredRequests);
                    }

                    // Legacy / natural-complete scope (stop only): preserve
                    // existing DecodeTokS / PrefillTokS / FirstToken fields.
                    if (cat != "stop") continue;

                    if (output > 0 && FinitePositive(decodeSec))
                    {
                        double sampleRate = output / decodeSec;
                        decodeSampleTokens += output;
                        decodeSeconds += decodeSec;
                        decodeSamples++;
                        if (sampleRate < decodeMin) decodeMin = sampleRate;
                        if (sampleRate > decodeMax) decodeMax = sampleRate;
                    }
                    else if (output > 0)
                    {
                        decodeMissingCount++;
                    }

                    if (readTokens >= MinPrefillRateTokens)
                    {
                        if (FinitePositive(row.PromptMs))
                        {
                            double sampleRate = readTokens / (row.PromptMs / 1000.0);
                            if (sampleRate <= MaxPlausiblePrefillTokS)
                            {
                                prefillSampleTokens += readTokens;
                                prefillSeconds += row.PromptMs / 1000.0;
                                prefillSamples++;
                                if (sampleRate < prefillMin) prefillMin = sampleRate;
                                if (sampleRate > prefillMax) prefillMax = sampleRate;
                            }
                        }
                        else
                        {
                            prefillMissingCount++;
                        }
                    }

                    if (FinitePositive(row.TtftS))
                    {
                        firstTokenSum += row.TtftS;
                        firstTokenSamples++;
                        if (row.TtftS < firstTokenMin) firstTokenMin = row.TtftS;
                        if (row.TtftS > firstTokenMax) firstTokenMax = row.TtftS;
                    }

                    {
                        double start = row.StartTimeSec;
                        double end = FinitePositive(start) ? ResolveEndTime(row) : 0;
                        if (FinitePositive(start) && FinitePositive(end) && end > start)
                        {
                            if (intervals.Count < 4096)
                            {
                                intervals.Add(new RequestSpan
                                {
                                    Slot = row.Slot,
                                    Start = start,
                                    End = end
                                });
                            }
                            wallOutputTokens += output;
                            wallTimingSamples++;
                            if (start < earliestStart) earliestStart = start;
                            if (end > latestEnd) latestEnd = end;
                        }
                        else
                        {
                            wallTimingMissingCount++;
                        }
                    }
                }
            }
        }

        private double MaxConcurrency(List<RequestSpan> source)
        {
            if (source == null || source.Count == 0) return 0;
            var normalized = new List<RequestSpan>(source.Count);
            var bySlot = new Dictionary<string, List<RequestSpan>>();
            var unknown = new List<RequestSpan>();
            foreach (RequestSpan span in source)
            {
                if (string.IsNullOrEmpty(span.Slot))
                {
                    unknown.Add(new RequestSpan { Slot = "", Start = span.Start, End = span.End });
                    continue;
                }
                List<RequestSpan> group;
                if (!bySlot.TryGetValue(span.Slot, out group))
                {
                    group = new List<RequestSpan>();
                    bySlot[span.Slot] = group;
                }
                group.Add(new RequestSpan { Slot = span.Slot, Start = span.Start, End = span.End });
            }
            foreach (var pair in bySlot)
            {
                List<RequestSpan> group = pair.Value;
                group.Sort(delegate(RequestSpan a, RequestSpan b)
                {
                    int cmp = a.Start.CompareTo(b.Start);
                    if (cmp != 0) return cmp;
                    return a.End.CompareTo(b.End);
                });
                for (int i = 0; i < group.Count; i++)
                {
                    RequestSpan current = group[i];
                    // duration_s is rounded to 0.1 s; consecutive requests on
                    // one slot are serialized, so do not turn rounding into a
                    // phantom overlap.
                    if (i + 1 < group.Count && current.End > group[i + 1].Start)
                        current.End = group[i + 1].Start;
                    if (current.End > current.Start) normalized.Add(current);
                }
            }
            normalized.AddRange(unknown);
            if (normalized.Count == 0) return 0;
            var events = new List<KeyValuePair<double, int>>();
            foreach (RequestSpan span in normalized)
            {
                events.Add(new KeyValuePair<double, int>(span.Start, 1));
                events.Add(new KeyValuePair<double, int>(span.End, -1));
            }
            events.Sort(delegate(KeyValuePair<double, int> a, KeyValuePair<double, int> b)
            {
                int cmp = a.Key.CompareTo(b.Key);
                if (cmp != 0) return cmp;
                return a.Value.CompareTo(b.Value); // end (-1) before start (+1)
            });
            int cur = 0, best = 0;
            foreach (var e in events)
            {
                cur += e.Value;
                if (cur > best) best = cur;
            }
            if (concurrencyLimit > 0 && best > concurrencyLimit) best = concurrencyLimit;
            return best;
        }

        private static RunRuntimeRateStats BuildRuntimeStats(RuntimePhaseAccumulator acc)
        {
            var stats = new RunRuntimeRateStats();
            stats.Samples = acc.Samples;
            stats.MixedConcurrencySkipped = acc.MixedSkipped;
            stats.CoveredSeconds = acc.CoveredSeconds;
            if (acc.Samples <= 0) return stats;
            if (acc.CoveredSeconds > 0 && acc.CoveredSamples == acc.Samples)
            {
                // Trapezoidal time-weighted mean over valid adjacent samples
                // from the same service/request/phase.
                stats.MeanTokS = acc.WeightedArea / acc.CoveredSeconds;
                stats.MeanTimeWeighted = true;
            }
            else
            {
                // Never mix weighting modes: if any valid point cannot be
                // connected reliably, use the arithmetic mean of all points.
                stats.MeanTokS = acc.Sum / acc.Samples;
                stats.MeanTimeWeighted = false;
            }
            stats.MinTokS = acc.Min < double.MaxValue ? acc.Min : 0;
            stats.MaxTokS = acc.Max;
            return stats;
        }

        internal RunRecord Build(RunRecord baseRecord)
        {
            RunRecord record = baseRecord ?? new RunRecord();
            lock (gate)
            {
                record.Phases = new Dictionary<string, RunPhaseStats>();
                foreach (var pair in phases)
                {
                    var stats = new RunPhaseStats();
                    stats.Samples = pair.Value.Samples;
                    stats.Seconds = pair.Value.Seconds;
                    foreach (var metric in pair.Value.Values)
                    {
                        stats.Values[metric.Key] = MetricStats.From(metric.Value);
                    }
                    record.Phases[pair.Key] = stats;
                }
                var q = new RunRequestSummary();
                q.CompletedCount = completed;
                q.LengthCount = length;
                q.CancelledCount = cancelled;
                q.ErrorCount = error;
                q.OtherCount = other;
                q.TotalRequests = total;
                q.PromptTokens = promptTokens;
                q.ReusedTokens = reusedTokens;
                q.OutputTokens = outputTokens;
                q.DecodeSeconds = decodeSeconds;
                q.DecodeSamples = decodeSamples;
                q.DecodeMissingCount = decodeMissingCount;
                q.PrefillSeconds = prefillSeconds;
                q.PrefillSamples = prefillSamples;
                q.PrefillMissingCount = prefillMissingCount;
                if (decodeSeconds > 0 && decodeSampleTokens > 0)
                    q.DecodeTokS = decodeSampleTokens / decodeSeconds;
                if (decodeSamples > 0)
                {
                    q.DecodeMinTokS = decodeMin < double.MaxValue ? decodeMin : 0;
                    q.DecodeMaxTokS = decodeMax;
                }
                if (prefillSeconds > 0 && prefillSampleTokens > 0)
                    q.PrefillTokS = prefillSampleTokens / prefillSeconds;
                if (prefillSamples > 0)
                {
                    q.PrefillMinTokS = prefillMin < double.MaxValue ? prefillMin : 0;
                    q.PrefillMaxTokS = prefillMax;
                }
                if (firstTokenSamples > 0)
                {
                    q.FirstTokenMeanS = firstTokenSum / firstTokenSamples;
                    q.FirstTokenMinS = firstTokenMin < double.MaxValue ? firstTokenMin : 0;
                    q.FirstTokenMaxS = firstTokenMax;
                    q.FirstTokenSamples = firstTokenSamples;
                }
                bool allSlotsKnown = intervals.Count > 0;
                foreach (RequestSpan span in intervals)
                {
                    if (string.IsNullOrEmpty(span.Slot)) { allSlotsKnown = false; break; }
                }
                q.MaxConcurrentAvailable = intervals.Count > 0 &&
                    (concurrencyLimit > 0 || allSlotsKnown);
                q.MaxConcurrent = q.MaxConcurrentAvailable ? MaxConcurrency(intervals) : 0;
                q.RequestsWindowOverflow = windowOverflow;
                q.WallTimingSamples = wallTimingSamples;
                q.WallTimingMissingCount = wallTimingMissingCount;
                if (intervals.Count > 0 && earliestStart < double.MaxValue &&
                    latestEnd > earliestStart)
                {
                    q.WallThroughputAvailable = true;
                    q.WallThroughputTokS = wallOutputTokens /
                        Math.Max(0.001, latestEnd - earliestStart);
                }
                q.FirstTokenNote = "ttft_s；从请求开始计时，含排队，不含模型加载/缓存切换；仅自然完成(stop)样本";

                q.ScopeVersion = 3;
                q.ActualRequestCount = actualRequestCount;
                q.ActualValidRequests = actualDecodeSamples;
                q.ActualOutputTokens = actualOutputTokens;
                q.ActualNewReadTokens = actualNewReadTokens;
                q.ActualDecodeSeconds = actualDecodeSeconds;
                q.ActualDecodeSamples = actualDecodeSamples;
                q.ActualDecodeMissingCount = actualDecodeMissingCount;
                q.ActualDecodeMaxTokS = actualDecodeMax;
                if (actualDecodeSeconds > 0 && actualOutputTokens > 0)
                    q.ActualDecodeTokS = actualOutputTokens / actualDecodeSeconds;
                q.ActualPrefillSeconds = actualPrefillSeconds;
                q.ActualPrefillSamples = actualPrefillSamples;
                q.ActualPrefillMissingCount = actualPrefillMissingCount;
                q.ActualPrefillShortSkippedCount = actualPrefillShortSkippedCount;
                q.ActualPrefillMaxTokS = actualPrefillMax;
                if (actualPrefillSeconds > 0 && actualNewReadTokens > 0)
                    q.ActualPrefillTokS = actualNewReadTokens / actualPrefillSeconds;
                q.TotalPromptMs = totalPromptMs;
                q.TotalDecodeMs = totalDecodeMs;
                double localBestDecode = actualDecodeBest256 > 0 ? actualDecodeBest256
                    : (actualDecodeBest16 > 0 ? actualDecodeBest16 : actualDecodeMax);
                q.BestDecodeTokS = Math.Max(observedBestDecode, localBestDecode);
                q.BestPrefillTokS = Math.Max(observedBestPrefill, actualPrefillMax);
                q.DraftsOffered = draftsOffered;
                q.DraftsAccepted = draftsAccepted;
                q.DraftLenMean = draftLenWeight > 0 ? draftLenWeightSum / draftLenWeight : 0;
                q.DraftSamples = draftSamples;
                q.ExpertHitSamples = expertHitSamples;
                q.ExpertHitRate = expertHitWeight > 0 ? expertHitWeightSum / expertHitWeight : 0;
                q.ExpertPcieShare = expertPcieWeight > 0 ? expertPcieWeightSum / expertPcieWeight : 0;
                q.ExpertSsdShare = expertSsdWeight > 0 ? expertSsdWeightSum / expertSsdWeight : 0;
                var sortedReqs = new List<StoredRequestItem>(storedRequests);
                sortedReqs.Sort(delegate(StoredRequestItem a, StoredRequestItem b)
                {
                    long sa = a.Sequence > 0 ? a.Sequence : long.MaxValue;
                    long sb = b.Sequence > 0 ? b.Sequence : long.MaxValue;
                    int cmp = sa.CompareTo(sb);
                    if (cmp != 0) return cmp;
                    return a.Entry.StartTimeSec.CompareTo(b.Entry.StartTimeSec);
                });
                q.RecentRequests = new List<RunRequestEntry>(sortedReqs.Count);
                foreach (StoredRequestItem item in sortedReqs) q.RecentRequests.Add(item.Entry);
                if (actualFirstTokenSamples > 0)
                {
                    q.ActualFirstTokenMeanS = actualFirstTokenSum / actualFirstTokenSamples;
                    q.ActualFirstTokenMinS = actualFirstTokenMin < double.MaxValue ? actualFirstTokenMin : 0;
                    q.ActualFirstTokenMaxS = actualFirstTokenMax;
                    q.ActualFirstTokenSamples = actualFirstTokenSamples;
                }
                bool actualSlotsKnown = actualIntervals.Count > 0;
                foreach (RequestSpan span in actualIntervals)
                {
                    if (string.IsNullOrEmpty(span.Slot)) { actualSlotsKnown = false; break; }
                }
                q.ActualMaxConcurrentAvailable = actualIntervals.Count > 0 &&
                    (concurrencyLimit > 0 || actualSlotsKnown);
                q.ActualMaxConcurrent = q.ActualMaxConcurrentAvailable
                    ? MaxConcurrency(actualIntervals) : 0;
                q.ActualWallTimingSamples = actualWallTimingSamples;
                q.ActualWallTimingMissingCount = actualWallTimingMissingCount;
                if (actualIntervals.Count > 0 && actualEarliestStart < double.MaxValue &&
                    actualLatestEnd > actualEarliestStart)
                {
                    q.ActualWallThroughputAvailable = true;
                    q.ActualWallOutputTokens = actualWallOutputTokens;
                    q.ActualWallSeconds = actualLatestEnd - actualEarliestStart;
                    q.ActualWallThroughputTokS = actualWallOutputTokens /
                        Math.Max(0.001, q.ActualWallSeconds);
                }

                var runtime = new RunRuntimeSamplingSummary();
                runtime.Decode = BuildRuntimeStats(runtimeDecode);
                runtime.Prefill = BuildRuntimeStats(runtimePrefill);
                q.RuntimeRates = runtime;
                record.Requests = q;
            }
            return record;
        }
    }

    internal sealed class RunHardwareSnapshot
    {
        internal string ModelAlias = "";
        internal string Profile = "custom";
        internal string ContextLabel = "";
        internal long ContextTokens;
        internal Dictionary<string, string> Effective = new Dictionary<string, string>();
        internal Dictionary<string, string> Hardware = new Dictionary<string, string>();
        internal List<RunGpuSnapshot> Gpus = new List<RunGpuSnapshot>();
    }

    /// <summary>
    /// Records one service run. The timer writes a throttled snapshot while
    /// running; Close settles at most once so stop paths cannot double count.
    /// </summary>
    internal sealed class RunHistoryRecorder
    {
        private readonly object gate = new object();
        private readonly RunHistoryStore store;
        private readonly RunAggregator aggregator = new RunAggregator();
        private readonly RunHardwareSnapshot meta;
        private readonly DateTime startedAtUtc;
        private readonly DateTime startedLocal;
        private readonly System.Threading.Timer timer;
        private bool closed;
        private bool dirty;
        private string status = "running";
        private string stopReason = "";
        private string note = "";
        private int exitCode = -2147483648;
        private bool partial;
        private bool consoleExit;
        private string endedAt = "";
        private int pid;
        private string launchId;

        private string engineVersion = "";
        private string engineCommit = "";
        private string driverVersion = "";
        private string cudaVersion = "";
        private long expertSlots;
        private long expertTotal;
        private long spillExperts;
        private long spillBytes;
        private RunConversationStats conversation;
        private readonly HashSet<string> throttleReasons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal string Id { get; private set; }
        internal RunHistoryStore Store { get { return store; } }
        internal bool Closed { get { lock (gate) return closed; } }
        internal bool ManualStopSaved { get; private set; }

        internal RunHistoryRecorder(RunHistoryStore store, RunHardwareSnapshot meta,
            DateTime startedUtc, int pid, string launchId, bool partial, string note)
        {
            this.store = store;
            this.meta = meta ?? new RunHardwareSnapshot();
            this.startedAtUtc = startedUtc;
            startedLocal = startedUtc.ToLocalTime();
            this.pid = pid;
            this.launchId = launchId ?? "";
            this.partial = partial;
            this.note = note ?? "";
            Id = startedUtc.ToUniversalTime().ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture) +
                "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            timer = new System.Threading.Timer(delegate { FlushAsync(null); }, null, 5000, 5000);
        }

        internal void AddSample(RunSample sample)
        {
            if (sample == null) return;
            lock (gate)
            {
                if (closed) return;
                aggregator.AddSample(sample.Phase, sample.TimeUtc, sample.Values);
                dirty = true;
            }
        }

        internal void SeedRequests(IEnumerable<RunRequestRow> rows)
        {
            if (rows == null) return;
            lock (gate)
            {
                if (closed) return;
                aggregator.SeedRequests(rows);
            }
        }

        internal void SetConcurrencyLimit(int limit)
        {
            lock (gate)
            {
                if (closed) return;
                aggregator.SetConcurrencyLimit(limit);
                dirty = true;
            }
        }

        internal void ObserveRequests(IEnumerable<RunRequestRow> rows)
        {
            lock (gate)
            {
                if (closed) return;
                aggregator.ObserveRequests(rows);
                dirty = true;
            }
        }

        internal void ObserveRuntimeRate(RunRuntimeRateSample sample)
        {
            if (sample == null) return;
            lock (gate)
            {
                if (closed) return;
                aggregator.ObserveRuntimeRate(sample);
                dirty = true;
            }
        }

        internal void SeedBestBaseline(double decodeTimeSec, double prefillTimeSec)
        {
            lock (gate)
            {
                if (closed) return;
                aggregator.SeedBestBaseline(decodeTimeSec, prefillTimeSec);
            }
        }

        internal void ObserveBest(double decodeTokS, double decodeTimeSec,
            double prefillTokS, double prefillTimeSec)
        {
            lock (gate)
            {
                if (closed) return;
                aggregator.ObserveBest(decodeTokS, decodeTimeSec, prefillTokS, prefillTimeSec);
                dirty = true;
            }
        }

        internal void UpdateRuntimeMetadata(string engineVer, string engineCmt,
            string driverVer, string cudaVer, long expSlots, long expTotal,
            long spExperts, long spBytes, RunConversationStats conv,
            List<RunGpuSnapshot> gpuSnaps)
        {
            lock (gate)
            {
                if (closed) return;
                if (!string.IsNullOrEmpty(engineVer)) engineVersion = engineVer;
                if (!string.IsNullOrEmpty(engineCmt)) engineCommit = engineCmt;
                if (!string.IsNullOrEmpty(driverVer)) driverVersion = driverVer;
                if (!string.IsNullOrEmpty(cudaVer)) cudaVersion = cudaVer;
                if (expSlots > 0) expertSlots = expSlots;
                if (expTotal > 0) expertTotal = expTotal;
                if (spExperts > spillExperts) spillExperts = spExperts;
                if (spBytes > spillBytes) spillBytes = spBytes;
                if (conv != null)
                {
                    conversation = new RunConversationStats
                    {
                        Parked = conv.Parked,
                        Bytes = conv.Bytes,
                        Evictions = Math.Max(conversation != null ? conversation.Evictions : 0, conv.Evictions),
                        Refused = Math.Max(conversation != null ? conversation.Refused : 0, conv.Refused),
                        Restored = conv.Restored > 0 ? conv.Restored : (conversation != null ? conversation.Restored : 0),
                        RestoredMs = conv.RestoredMs > 0 ? conv.RestoredMs : (conversation != null ? conversation.RestoredMs : 0)
                    };
                }
                if (gpuSnaps != null && gpuSnaps.Count > 0)
                {
                    for (int i = 0; i < gpuSnaps.Count; i++)
                    {
                        RunGpuSnapshot src = gpuSnaps[i];
                        if (src == null) continue;
                        while (meta.Gpus.Count <= i) meta.Gpus.Add(new RunGpuSnapshot());
                        RunGpuSnapshot dst = meta.Gpus[i];
                        if (string.IsNullOrEmpty(dst.Name) && !string.IsNullOrEmpty(src.Name)) dst.Name = src.Name;
                        if (dst.MemoryTotalMiB <= 0 && src.MemoryTotalMiB > 0) dst.MemoryTotalMiB = src.MemoryTotalMiB;
                        if (!string.IsNullOrEmpty(src.PcieLink)) dst.PcieLink = src.PcieLink;
                        if (src.H2dGbps > 0) dst.H2dGbps = src.H2dGbps;
                        if (src.PowerLimitW > 0) dst.PowerLimitW = src.PowerLimitW;
                        if (src.VramExpertsMiB > dst.VramExpertsMiB) dst.VramExpertsMiB = src.VramExpertsMiB;
                        if (src.VramKvMiB > dst.VramKvMiB) dst.VramKvMiB = src.VramKvMiB;
                        if (!string.IsNullOrEmpty(src.Throttle))
                        {
                            foreach (string part in src.Throttle.Split(','))
                            {
                                string trimmed = part.Trim();
                                if (trimmed.Length > 0) throttleReasons.Add(trimmed);
                            }
                            var sorted = new List<string>(throttleReasons);
                            sorted.Sort(StringComparer.OrdinalIgnoreCase);
                            dst.Throttle = string.Join(", ", sorted.ToArray());
                        }
                    }
                }
                dirty = true;
            }
        }

        internal void ObserveRuntimeDisconnect()
        {
            lock (gate)
            {
                if (closed) return;
                aggregator.ObserveRuntimeDisconnect();
                dirty = true;
            }
        }

        internal RunRecord BuildRecord()
        {
            lock (gate)
            {
                var baseRecord = new RunRecord();
                baseRecord.Id = Id;
                baseRecord.StartedAt = startedLocal.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
                baseRecord.EndedAt = endedAt;
                baseRecord.Status = status;
                baseRecord.StopReason = stopReason;
                baseRecord.Partial = partial;
                baseRecord.ConsoleExitWhileRunning = consoleExit;
                baseRecord.LaunchId = launchId;
                baseRecord.Pid = pid;
                baseRecord.ExitCode = exitCode;
                baseRecord.ModelAlias = meta.ModelAlias ?? "";
                baseRecord.Profile = meta.Profile ?? "custom";
                baseRecord.ContextLabel = meta.ContextLabel ?? "";
                baseRecord.ContextTokens = meta.ContextTokens;
                baseRecord.Note = note ?? "";
                baseRecord.EngineVersion = engineVersion ?? "";
                baseRecord.EngineCommit = engineCommit ?? "";
                baseRecord.DriverVersion = driverVersion ?? "";
                baseRecord.CudaVersion = cudaVersion ?? "";
                baseRecord.ExpertSlots = expertSlots;
                baseRecord.ExpertTotal = expertTotal;
                baseRecord.SpillExperts = spillExperts;
                baseRecord.SpillBytes = spillBytes;
                baseRecord.Conversation = conversation == null ? null : new RunConversationStats
                {
                    Parked = conversation.Parked,
                    Bytes = conversation.Bytes,
                    Evictions = conversation.Evictions,
                    Refused = conversation.Refused,
                    Restored = conversation.Restored,
                    RestoredMs = conversation.RestoredMs
                };
                baseRecord.Effective = new Dictionary<string, string>(meta.Effective);
                baseRecord.Hardware = new Dictionary<string, string>(meta.Hardware);
                baseRecord.Gpus = new List<RunGpuSnapshot>(meta.Gpus);
                return aggregator.Build(baseRecord);
            }
        }

        internal bool SaveNow()
        {
            RunRecord record = BuildRecord();
            return store.Save(record);
        }

        private void FlushAsync(object state)
        {
            lock (gate)
            {
                if (closed || !dirty) return;
                dirty = false;
            }
            try
            {
                SaveNow();
            }
            catch
            {
            }
        }

        /// <summary>Settles the run exactly once. Returns true for the first call.</summary>
        internal bool Close(string reason, int exitCodeValue)
        {
            lock (gate)
            {
                if (closed || consoleExit) return false;
                closed = true;
                dirty = false;
                DateTime now = DateTime.UtcNow;
                if (now < startedAtUtc) now = startedAtUtc;
                endedAt = now.ToLocalTime().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
                status = string.IsNullOrEmpty(reason) ? "stopped" : reason;
                stopReason = reason ?? "";
                exitCode = exitCodeValue;
            }
            try { timer.Dispose(); } catch { }
            try
            {
                bool saved = SaveNow();
                ManualStopSaved = saved && reason == "manual_stop";
                return saved;
            }
            catch { return false; }
        }

        /// <summary>
        /// Console exits while the service keeps running: persist the partial
        /// observation without inventing an end time.
        /// </summary>
        internal void MarkConsoleExit()
        {
            lock (gate)
            {
                if (closed || consoleExit) return;
                consoleExit = true;
                status = "console_exit";
                partial = true;
                note = string.IsNullOrEmpty(note) ? "控制台退出时服务仍在运行，未写入结束时间"
                    : note + "；控制台退出时服务仍在运行，未写入结束时间";
                dirty = true;
            }
            try { SaveNow(); } catch { }
            try { timer.Dispose(); } catch { }
        }
    }

    /// <summary>System/process sampling helpers shared by the control panel.</summary>
    internal sealed class RunSystemSampler : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME { public uint Low; public uint High; }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32First(IntPtr snapshot, ref PROCESSENTRY32 entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32Next(IntPtr snapshot, ref PROCESSENTRY32 entry);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessIoCounters(IntPtr process, out IO_COUNTERS counters);

        private ulong lastIdle, lastKernel, lastUser;
        private bool haveCpu;
        private double lastCpuPct = -1;
        private int rootPid;
        private DateTime lastProcTime = DateTime.MinValue;
        private ulong lastProcRead, lastProcWrite;
        private PerformanceCounter diskRead;
        private PerformanceCounter diskWrite;
        private bool diskCountersInitialized;
        private bool disposedSampler;

        public void Dispose()
        {
            disposedSampler = true;
            try { if (diskRead != null) diskRead.Dispose(); } catch { }
            try { if (diskWrite != null) diskWrite.Dispose(); } catch { }
            diskRead = null;
            diskWrite = null;
        }

        internal RunSystemSampler(int rootPidValue)
        {
            rootPid = rootPidValue;
        }

        /// <summary>
        /// Creates the Windows performance counters lazily on the background
        /// sampling thread. The first PerformanceCounterCategory probe can
        /// take 0.5-1 s on a cold process; doing it in the constructor ran on
        /// the UI thread right when the startup view switched back to the
        /// main view and produced a visible freeze.
        /// </summary>
        private void EnsureDiskCounters()
        {
            if (diskCountersInitialized) return;
            diskCountersInitialized = true;
            try
            {
                if (!disposedSampler && PerformanceCounterCategory.Exists("PhysicalDisk"))
                {
                    diskRead = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total", true);
                    diskWrite = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total", true);
                }
            }
            catch
            {
                diskRead = null;
                diskWrite = null;
            }
        }

        private static ulong ToUInt(FILETIME ft)
        {
            return ((ulong)ft.High << 32) | ft.Low;
        }

        internal double SampleCpuPercent()
        {
            try
            {
                FILETIME idle, kernel, user;
                if (!GetSystemTimes(out idle, out kernel, out user)) return -1;
                ulong i = ToUInt(idle), k = ToUInt(kernel), u = ToUInt(user);
                if (haveCpu)
                {
                    ulong di = i - lastIdle, dk = k - lastKernel, du = u - lastUser;
                    ulong total = dk + du;
                    if (total > 0 && di <= total)
                    {
                        lastCpuPct = Math.Max(0, Math.Min(100, 100.0 * (double)(total - di) / total));
                    }
                }
                lastIdle = i; lastKernel = k; lastUser = u; haveCpu = true;
            }
            catch
            {
                lastCpuPct = -1;
            }
            return lastCpuPct;
        }

        private sealed class TreeSnapshot
        {
            internal double RssMiB;
            internal ulong ReadBytes;
            internal ulong WriteBytes;
        }

        private TreeSnapshot ReadTree()
        {
            var snap = new TreeSnapshot();
            IntPtr snapshot = CreateToolhelp32Snapshot(0x00000002, 0);
            if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return snap;
            try
            {
                var entries = new List<PROCESSENTRY32>();
                var entry = new PROCESSENTRY32();
                entry.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                if (Process32First(snapshot, ref entry))
                {
                    do
                    {
                        entries.Add(entry);
                        entry.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                    } while (Process32Next(snapshot, ref entry));
                }
                var selected = new HashSet<uint>();
                if (rootPid > 0) selected.Add((uint)rootPid);
                bool changed = true;
                while (changed)
                {
                    changed = false;
                    foreach (var e in entries)
                    {
                        if (selected.Contains(e.th32ParentProcessID) && !selected.Contains(e.th32ProcessID))
                        {
                            selected.Add(e.th32ProcessID);
                            changed = true;
                        }
                    }
                }
                foreach (var e in entries)
                {
                    if (!selected.Contains(e.th32ProcessID)) continue;
                    try
                    {
                        using (Process p = Process.GetProcessById((int)e.th32ProcessID))
                        {
                            snap.RssMiB += p.WorkingSet64 / (1024.0 * 1024.0);
                        }
                    }
                    catch { }
                    IntPtr handle = OpenProcess(0x1000, false, e.th32ProcessID);
                    if (handle != IntPtr.Zero)
                    {
                        try
                        {
                            IO_COUNTERS io;
                            if (GetProcessIoCounters(handle, out io))
                            {
                                snap.ReadBytes += io.ReadTransferCount;
                                snap.WriteBytes += io.WriteTransferCount;
                            }
                        }
                        finally { CloseHandle(handle); }
                    }
                }
            }
            catch { }
            finally { CloseHandle(snapshot); }
            return snap;
        }

        internal void SampleProcess(IDictionary<string, double> values, DateTime nowUtc)
        {
            try
            {
                TreeSnapshot tree = ReadTree();
                values["processTreeRssMiB"] = tree.RssMiB;
                if (lastProcTime != DateTime.MinValue)
                {
                    double sec = (nowUtc - lastProcTime).TotalSeconds;
                    if (sec > 0.05)
                    {
                        double r = tree.ReadBytes >= lastProcRead ? (tree.ReadBytes - lastProcRead) / 1024.0 / sec : 0;
                        double w = tree.WriteBytes >= lastProcWrite ? (tree.WriteBytes - lastProcWrite) / 1024.0 / sec : 0;
                        values["procReadKiBps"] = r;
                        values["procWriteKiBps"] = w;
                    }
                }
                lastProcRead = tree.ReadBytes;
                lastProcWrite = tree.WriteBytes;
                lastProcTime = nowUtc;
            }
            catch { }
        }

        internal void SampleDisk(IDictionary<string, double> values)
        {
            try
            {
                EnsureDiskCounters();
                PerformanceCounter read = diskRead;
                PerformanceCounter write = diskWrite;
                if (read != null && write != null)
                {
                    values["diskReadKiBps"] = Math.Max(0, read.NextValue() / 1024.0);
                    values["diskWriteKiBps"] = Math.Max(0, write.NextValue() / 1024.0);
                }
            }
            catch { }
        }
    }

    /// <summary>16 px wireframe clock/list icon with a >=28 px hit target.</summary>
    internal sealed class HistoryIconButton : Control
    {
        private bool hover;
        private bool pressed;

        internal HistoryIconButton()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            TabStop = true;
            Cursor = Cursors.Hand;
            Size = new Size(28, 28);
            AccessibleRole = AccessibleRole.PushButton;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { pressed = true; Focus(); Invalidate(); }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { if (!Capture) { pressed = false; Invalidate(); } base.OnMouseCaptureChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                e.Handled = true;
                OnClick(EventArgs.Empty);
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool light = UiTheme.IsLight;
            bool active = hover || pressed;
            Color secondary = light ? Color.FromArgb(86, 100, 118) : Color.FromArgb(146, 158, 172);
            Color accent = light ? Color.FromArgb(184, 108, 18) : Color.FromArgb(242, 176, 72);
            Color ink = active ? accent : secondary;
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            if (active)
            {
                // Soft circular highlight (never a rectangular box) so the icon
                // reads as a button on hover without leaving a permanent frame.
                int alpha = pressed ? 52 : 30;
                Color bg = light
                    ? Color.FromArgb(alpha, 184, 108, 18)
                    : Color.FromArgb(alpha, 242, 176, 72);
                using (var brush = new SolidBrush(bg))
                {
                    float inset = Math.Max(1.5f, Width / 18f);
                    g.FillEllipse(brush, inset, inset, Width - inset * 2f, Height - inset * 2f);
                }
            }

            float scale = Width / 28f * (active ? (pressed ? 0.94f : 1.06f) : 1f);
            float cx = Width / 2f, cy = Height / 2f;
            float r = 8f * scale;
            using (var pen = new Pen(ink, Math.Max(1.15f, 1.25f * Width / 28f)))
            {
                pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
                g.DrawLine(pen, cx, cy, cx, cy - r * 0.55f);
                g.DrawLine(pen, cx, cy, cx + r * 0.48f, cy + r * 0.18f);
                // small arrow head suggesting history
                g.DrawLine(pen, cx - r * 0.86f, cy - r * 0.15f, cx - r * 0.98f, cy - r * 0.72f);
                g.DrawLine(pen, cx - r * 0.98f, cy - r * 0.72f, cx - r * 0.44f, cy - r * 0.86f);
            }

            // Keyboard-only focus ring: a subtle circle, not a square frame,
            // and never shown for mouse focus or initial programmatic focus.
            if (Focused && ShowFocusCues && !active)
            {
                using (var focus = new Pen(accent, 1.1f))
                {
                    focus.DashStyle = System.Drawing.Drawing2D.DashStyle.Dot;
                    float inset = Math.Max(2f, Width / 14f);
                    g.DrawEllipse(focus, inset, inset, Width - inset * 2f, Height - inset * 2f);
                }
            }
        }
    }
}