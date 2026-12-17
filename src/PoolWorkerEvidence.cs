using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    /// <summary>
    /// Hardware snapshot shared by the planner and the runtime evidence
    /// recorder. Production callers use ReadLive(); tests may supply the same
    /// 6P+8E / 16GB / 48GB envelope without touching the host.
    /// </summary>
    internal sealed class AutoTuningEnvironment
    {
        internal IList<GpuReading> Gpus = new List<GpuReading>();
        internal double TotalRamMib;
        internal double FreeRamMib = -1;
        internal double TotalCommitMib = -1;
        internal double AvailableCommitMib = -1;
        internal IList<int> PreferredCards = new List<int>();
        internal AutoTuning.CpuProfile Cpu;
        internal EngineChannelSnapshot Channel;

        internal static AutoTuningEnvironment ReadLive()
        {
            return ReadLive(null);
        }

        internal static AutoTuningEnvironment ReadLive(EngineChannelSnapshot channel)
        {
            var environment = new AutoTuningEnvironment();
            environment.Channel = channel;
            double totalMib;
            double freeMib;
            double totalCommitMib;
            double availCommitMib;
            if (!SystemMemory.TryReadDetailed(out totalMib, out freeMib,
                    out totalCommitMib, out availCommitMib))
            {
                totalMib = 0;
                freeMib = -1;
                totalCommitMib = -1;
                availCommitMib = -1;
            }
            environment.TotalRamMib = totalMib;
            environment.FreeRamMib = freeMib;
            environment.TotalCommitMib = totalCommitMib;
            environment.AvailableCommitMib = availCommitMib;
            try
            {
                environment.Gpus = GpuInfo.Read();
            }
            catch
            {
                environment.Gpus = new List<GpuReading>();
            }
            if (channel != null && channel.IsCommunity)
            {
                string noticeZh, noticeEn;
                environment.PreferredCards = GpuInfo.ReadPreferredCardIndices(
                    environment.Gpus, channel, out noticeZh, out noticeEn);
            }
            else
            {
                environment.PreferredCards = GpuInfo.ReadPreferredCardIndices(environment.Gpus);
            }
            environment.Cpu = AutoTuning.CpuInfo.Read();
            return environment;
        }
    }

    internal sealed class PoolWorkerEvidenceRecord
    {
        internal string CpuKey = "";
        internal string HardwareKey = "";
        internal string ModelKey = "";
        internal string EngineKey = "";
        internal string Profile = "";
        internal string SettingsKey = "";
        internal string ObservedUtc = "";
        internal int AutoWorkers = -1;
    }

    /// <summary>
    /// Persistent record of the engine's automatic final pool_workers value.
    /// The record is captured only from /metrics.engine.pool_workers after a
    /// launch that omitted pool-workers/pool-affinity, stayed on an automatic
    /// profile, and shown stable worker counts across independent decode samples. It is looked up only when
    /// every identity key matches and the observation is recent.
    /// </summary>
    internal static class PoolWorkerEvidence
    {
        internal const int SchemaVersion = 2;
        internal const int MaxAgeDays = 30;
        private const int MaxRecords = 24;
        private const string FileName = ".basalt-pool-workers.json";

        internal static string FilePath(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return "";
            try
            {
                return Path.Combine(Path.GetFullPath(root), FileName);
            }
            catch
            {
                return "";
            }
        }

        internal static string ProfileKey(AutoTuningProfile profile)
        {
            if (profile == AutoTuningProfile.Quality) return "quality";
            if (profile == AutoTuningProfile.Speed) return "speed";
            return profile == AutoTuningProfile.Balanced ? "balanced" : "";
        }

        internal static PoolWorkerEvidenceRecord CreateSnapshot(string root, string modelPath,
            AutoTuningProfile profile, EngineTuning tuning, IList<GpuReading> gpus,
            double totalRamMib, AutoTuning.CpuProfile cpu, int primary = -1)
        {
            string profileKey = ProfileKey(profile);
            if (string.IsNullOrWhiteSpace(root) || tuning == null ||
                string.IsNullOrWhiteSpace(profileKey))
            {
                return null;
            }
            var record = new PoolWorkerEvidenceRecord();
            record.CpuKey = BuildCpuKey(cpu);
            if (primary < 0 && gpus != null && gpus.Count == 1 && gpus[0] != null)
                primary = gpus[0].Index;
            record.HardwareKey = BuildHardwareKey(gpus, totalRamMib, primary);
            record.ModelKey = BuildModelKey(modelPath);
            record.EngineKey = BuildEngineKey(root);
            record.Profile = profileKey;
            record.SettingsKey = BuildSettingsKey(tuning);
            if (record.CpuKey.Length == 0 || record.HardwareKey.Length == 0 ||
                record.ModelKey.Length == 0 || record.EngineKey.Length == 0 ||
                record.SettingsKey.Length == 0)
            {
                return null;
            }
            return record;
        }

        /// <summary>
        /// Returns the matching, non-expired observation for the current
        /// hardware/model/engine/profile/configuration, or null. Unknown,
        /// stale, mismatched and malformed records are ignored.
        /// </summary>
        internal static PoolWorkerEvidenceRecord Find(string root, string modelPath,
            AutoTuningProfile profile, EngineTuning tuning, IList<GpuReading> gpus,
            double totalRamMib, AutoTuning.CpuProfile cpu, int primary = -1)
        {
            PoolWorkerEvidenceRecord expected = CreateSnapshot(root, modelPath, profile,
                tuning, gpus, totalRamMib, cpu, primary);
            if (expected == null) return null;
            List<PoolWorkerEvidenceRecord> records = ReadRecords(root);
            if (records.Count == 0) return null;
            DateTime now = DateTime.UtcNow;
            PoolWorkerEvidenceRecord best = null;
            DateTime bestTime = DateTime.MinValue;
            foreach (PoolWorkerEvidenceRecord record in records)
            {
                if (record == null || record.AutoWorkers <= 0) continue;
                if (!string.Equals(record.CpuKey, expected.CpuKey, StringComparison.Ordinal) ||
                    !string.Equals(record.HardwareKey, expected.HardwareKey, StringComparison.Ordinal) ||
                    !string.Equals(record.ModelKey, expected.ModelKey, StringComparison.Ordinal) ||
                    !string.Equals(record.EngineKey, expected.EngineKey, StringComparison.Ordinal) ||
                    !string.Equals(record.Profile, expected.Profile, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(record.SettingsKey, expected.SettingsKey, StringComparison.Ordinal))
                {
                    continue;
                }
                DateTime observed;
                if (!TryParseFreshUtc(record.ObservedUtc, now, out observed)) continue;
                if (best == null || observed > bestTime)
                {
                    best = record;
                    bestTime = observed;
                }
            }
            return best;
        }

        // Zero removes only this identity after contradictory observations.
        internal static bool Store(string root, PoolWorkerEvidenceRecord snapshot,
            int autoWorkers, DateTime observedUtc)
        {
            if (snapshot == null || autoWorkers < 0 ||
                snapshot.CpuKey.Length == 0 || snapshot.HardwareKey.Length == 0 ||
                snapshot.ModelKey.Length == 0 || snapshot.EngineKey.Length == 0 ||
                snapshot.SettingsKey.Length == 0 || string.IsNullOrWhiteSpace(snapshot.Profile))
            {
                return false;
            }
            string path = FilePath(root);
            if (path.Length == 0) return false;
            try
            {
                var kept = new List<PoolWorkerEvidenceRecord>();
                foreach (PoolWorkerEvidenceRecord existing in ReadRecords(root))
                {
                    if (existing == null) continue;
                    if (SameIdentity(existing, snapshot)) continue;
                    kept.Add(existing);
                }
                var stored = new PoolWorkerEvidenceRecord();
                stored.CpuKey = snapshot.CpuKey;
                stored.HardwareKey = snapshot.HardwareKey;
                stored.ModelKey = snapshot.ModelKey;
                stored.EngineKey = snapshot.EngineKey;
                stored.Profile = snapshot.Profile;
                stored.SettingsKey = snapshot.SettingsKey;
                stored.ObservedUtc = observedUtc.ToUniversalTime().ToString("o",
                    CultureInfo.InvariantCulture);
                stored.AutoWorkers = autoWorkers;
                if (autoWorkers > 0) kept.Insert(0, stored);
                while (kept.Count > MaxRecords) kept.RemoveAt(kept.Count - 1);
                var doc = new Dictionary<string, object>();
                doc["schema"] = SchemaVersion;
                var list = new List<Dictionary<string, object>>();
                foreach (PoolWorkerEvidenceRecord item in kept)
                {
                    var row = new Dictionary<string, object>();
                    row["cpu"] = item.CpuKey;
                    row["hardware"] = item.HardwareKey;
                    row["model"] = item.ModelKey;
                    row["engine"] = item.EngineKey;
                    row["profile"] = item.Profile;
                    row["settings"] = item.SettingsKey;
                    row["auto_workers"] = item.AutoWorkers;
                    row["observed_utc"] = item.ObservedUtc;
                    list.Add(row);
                }
                doc["records"] = list;
                LauncherConfig.Write(path, new JavaScriptSerializer().Serialize(doc));
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static string BuildCpuKey(AutoTuning.CpuProfile cpu)
        {
            string name = (cpu.ProcessorName ?? "").Trim();
            if (name.Length == 0 || cpu.PhysicalCores <= 0 || cpu.LogicalCores <= 0)
            {
                return "";
            }
            string canonical = string.Join("|", new[]
            {
                name.ToLowerInvariant(),
                cpu.PhysicalCores.ToString(CultureInfo.InvariantCulture),
                cpu.LogicalCores.ToString(CultureInfo.InvariantCulture),
                cpu.PerformanceCores.ToString(CultureInfo.InvariantCulture),
                cpu.EfficiencyCores.ToString(CultureInfo.InvariantCulture),
                cpu.HasAvx2 ? "avx2" : "noavx2",
                cpu.HasAvx512 ? "avx512" : "noavx512",
                cpu.Detected ? "detected" : "unknown",
                cpu.IsArm64 ? "arm64" : "x86"
            });
            return Hash(canonical);
        }

        internal static string BuildHardwareKey(IList<GpuReading> gpus, double totalRamMib, int primary)
        {
            if (gpus == null || gpus.Count == 0 || totalRamMib <= 0) return "";
            var cards = new List<string>();
            string selected = "";
            foreach (GpuReading gpu in gpus)
            {
                if (gpu == null) continue;
                double total = Math.Max(0, gpu.MemoryTotalMib);
                double compute = Math.Max(0, gpu.ComputeCapability);
                if (gpu.Index == primary)
                    selected = primary.ToString(CultureInfo.InvariantCulture) + ":" + (gpu.Uuid ?? "") + ":" + gpu.Name;
                cards.Add((gpu.Name ?? "").Trim().ToLowerInvariant() + "|" +
                    Math.Round(total).ToString("F0", CultureInfo.InvariantCulture) + "|" +
                    compute.ToString("0.0", CultureInfo.InvariantCulture) + "|" +
                    (gpu.UnifiedMemory ? "unified" : "discrete"));
            }
            if (selected.Length == 0) return "";
            cards.Sort(StringComparer.Ordinal);
            string canonical = selected + "#" + string.Join(";", cards.ToArray()) + "#" +
                Math.Round(totalRamMib).ToString("F0", CultureInfo.InvariantCulture);
            return Hash(canonical);
        }

        internal static string BuildModelKey(string modelPath)
        {
            if (string.IsNullOrWhiteSpace(modelPath)) return "";
            try
            {
                string full = Path.GetFullPath(modelPath).ToLowerInvariant();
                FileInfo info = new FileInfo(full);
                if (!info.Exists) return "";
                return Hash(full + "|" + info.Length.ToString(CultureInfo.InvariantCulture) +
                    "|" + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
            }
            catch
            {
                return "";
            }
        }

        internal static string BuildEngineKey(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return "";
            try
            {
                string engine = RuntimeLayout.Engine(Path.GetFullPath(root));
                FileInfo info = new FileInfo(engine);
                if (!info.Exists) return "";
                return Hash(info.FullName.ToLowerInvariant() + "|" +
                    info.Length.ToString(CultureInfo.InvariantCulture) + "|" +
                    info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
            }
            catch
            {
                return "";
            }
        }

        internal static string BuildSettingsKey(EngineTuning tuning)
        {
            if (tuning == null) return "";
            string canonical = string.Join("|", new[]
            {
                "pool-v2",
                tuning.TuningContext.ToString(CultureInfo.InvariantCulture),
                tuning.Kv ?? "",
                Math.Max(0, tuning.KvResidentTokens).ToString(CultureInfo.InvariantCulture),
                tuning.Spec.ToString(CultureInfo.InvariantCulture),
                tuning.Spec > 0 ? (tuning.Drafter ?? "").ToLowerInvariant() : "",
                (tuning.Spec > 0 ? tuning.SuffixDraft : 0).ToString(CultureInfo.InvariantCulture),
                (tuning.Spec > 0 && tuning.SupportsDraftExperts ? tuning.DraftExperts : 0).ToString(CultureInfo.InvariantCulture),
                (tuning.Spec > 0 && tuning.SupportsMtpMaxT ? tuning.MtpMaxT : 0).ToString(CultureInfo.InvariantCulture),
                (tuning.Spec > 0 && tuning.SupportsMtpWindow ? tuning.MtpWindow : 0).ToString(CultureInfo.InvariantCulture),
                tuning.VramReserveMib.ToString(CultureInfo.InvariantCulture),
                tuning.RamReserveMib.ToString(CultureInfo.InvariantCulture),
                tuning.ResidentExperts ? "resident" : "mmap",
                Math.Max(0, tuning.AdaptSwaps).ToString(CultureInfo.InvariantCulture),
                Math.Max(0, tuning.ResidentBudgetGib).ToString(CultureInfo.InvariantCulture),
                string.Equals(tuning.PleIo, "ram", StringComparison.OrdinalIgnoreCase) ? "ple-ram" : "ple-direct",
                Math.Max(0, tuning.PleInflight).ToString(CultureInfo.InvariantCulture),
                Math.Max(1, tuning.MaxRunning).ToString(CultureInfo.InvariantCulture)
            });
            return Hash(canonical);
        }

        private static bool SameIdentity(PoolWorkerEvidenceRecord a, PoolWorkerEvidenceRecord b)
        {
            return string.Equals(a.CpuKey, b.CpuKey, StringComparison.Ordinal) &&
                string.Equals(a.HardwareKey, b.HardwareKey, StringComparison.Ordinal) &&
                string.Equals(a.ModelKey, b.ModelKey, StringComparison.Ordinal) &&
                string.Equals(a.EngineKey, b.EngineKey, StringComparison.Ordinal) &&
                string.Equals(a.Profile, b.Profile, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(a.SettingsKey, b.SettingsKey, StringComparison.Ordinal);
        }

        private static bool TryParseFreshUtc(string text, DateTime nowUtc, out DateTime observedUtc)
        {
            observedUtc = DateTime.MinValue;
            if (string.IsNullOrWhiteSpace(text)) return false;
            DateTime parsed;
            if (!DateTime.TryParse(text, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out parsed))
            {
                return false;
            }
            observedUtc = parsed.Kind == DateTimeKind.Utc ? parsed : parsed.ToUniversalTime();
            TimeSpan age = nowUtc - observedUtc;
            if (age < TimeSpan.FromMinutes(-5)) return false;
            return age <= TimeSpan.FromDays(MaxAgeDays);
        }

        private static List<PoolWorkerEvidenceRecord> ReadRecords(string root)
        {
            var result = new List<PoolWorkerEvidenceRecord>();
            string path = FilePath(root);
            if (path.Length == 0 || !File.Exists(path)) return result;
            try
            {
                var doc = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
                    File.ReadAllText(path));
                if (doc == null) return result;
                object schema;
                if (!doc.TryGetValue("schema", out schema) ||
                    Convert.ToInt32(schema, CultureInfo.InvariantCulture) != SchemaVersion)
                {
                    return result;
                }
                object recordsValue;
                if (!doc.TryGetValue("records", out recordsValue)) return result;
                var records = recordsValue as IList;
                if (records == null) return result;
                foreach (object item in records)
                {
                    var row = item as Dictionary<string, object>;
                    if (row == null) continue;
                    var record = new PoolWorkerEvidenceRecord();
                    record.CpuKey = Text(row, "cpu");
                    record.HardwareKey = Text(row, "hardware");
                    record.ModelKey = Text(row, "model");
                    record.EngineKey = Text(row, "engine");
                    record.Profile = Text(row, "profile");
                    record.SettingsKey = Text(row, "settings");
                    record.ObservedUtc = Text(row, "observed_utc");
                    int autoWorkers;
                    if (!int.TryParse(Text(row, "auto_workers"), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out autoWorkers))
                    {
                        autoWorkers = -1;
                    }
                    record.AutoWorkers = autoWorkers;
                    result.Add(record);
                }
            }
            catch
            {
                return new List<PoolWorkerEvidenceRecord>();
            }
            return result;
        }

        private static string Text(Dictionary<string, object> row, string key)
        {
            object value;
            return row != null && row.TryGetValue(key, out value) && value != null
                ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }

        private static string Hash(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
                var builder = new StringBuilder(bytes.Length * 2);
                foreach (byte value in bytes)
                {
                    builder.Append(value.ToString("x2", CultureInfo.InvariantCulture));
                }
                return builder.ToString();
            }
        }
    }
}