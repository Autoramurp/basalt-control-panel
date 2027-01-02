using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class EngineTuning
    {
        public string Kv = "int8";
        public int VramReserveMib = 1024;
        public int RamReserveMib = 2048;
        public int Spec = 8;
        public int SuffixDraft = 3;
        public string Prefill = "auto";
        public int MaxRunning = 1;
        public int PrefillCpuSharePercent;
        public bool SupportsPrefillCpuShare;
        public bool KvResidentAuto = true;
        public int KvResidentTokens = -1;
        public string MuseKvResident = "";
        public string Drafter = "";
        public bool SupportsDrafterChoice;
        public int DraftExperts;
        public int DefaultDraftExperts;
        public bool SupportsDraftExperts;
        public int MtpMaxT;
        public bool SupportsMtpMaxT;
        public int MtpWindow = 32768;
        public bool SupportsMtpWindow;
        public bool SupportsExpertCache;
        public bool ResidentExperts = true;
        public int AdaptSwaps = 96;
        public int ResidentBudgetGib;
        public bool SupportsPleIo;
        public string PleIo = "direct";
        public bool SupportsPleInflight;
        public int PleInflight = 256;
        public int PoolWorkers = -1;
        public int ConversationSlots = -1;
        public int ConversationMinFreeMib = -1;
        public int ConversationCacheMib;
        public int ConversationCacheDiskMib;
        public bool SupportsConversationCache;
        public double RelaxedDrafting;
        public string RoutePrior = "";
        public string RouteTailSkip = "";
        public bool SupportsRelaxedDrafting;
        public bool SupportsLossyRouting;
        public BasaltModelInfo ModelInfo;
        // Input for automatic recommendations only. Never persist this as a context override.
        internal long TuningContext = 524288;
        public string ModelAlias;
        public int MaxRunningLimit = 64;
        public int DefaultSpecValue;
        public int DefaultSuffixValue;
        public int DefaultVramReserveMib = 1024;
        public int MinKvResidentTokens;

        internal EngineTuning Copy()
        {
            return (EngineTuning)MemberwiseClone();
        }

        internal bool SameSettings(EngineTuning other)
        {
            return other != null && Kv == other.Kv && MuseKvResident == other.MuseKvResident &&
                VramReserveMib == other.VramReserveMib &&
                RamReserveMib == other.RamReserveMib && Spec == other.Spec &&
                SuffixDraft == other.SuffixDraft && Prefill == other.Prefill &&
                MaxRunning == other.MaxRunning && PrefillCpuSharePercent == other.PrefillCpuSharePercent &&
                KvResidentAuto == other.KvResidentAuto && KvResidentTokens == other.KvResidentTokens &&
                Drafter == other.Drafter && DraftExperts == other.DraftExperts &&
                MtpMaxT == other.MtpMaxT && MtpWindow == other.MtpWindow &&
                ResidentExperts == other.ResidentExperts && AdaptSwaps == other.AdaptSwaps &&
                ResidentBudgetGib == other.ResidentBudgetGib && PleIo == other.PleIo &&
                PleInflight == other.PleInflight && PoolWorkers == other.PoolWorkers &&
                ConversationSlots == other.ConversationSlots &&
                ConversationMinFreeMib == other.ConversationMinFreeMib &&
                ConversationCacheMib == other.ConversationCacheMib &&
                ConversationCacheDiskMib == other.ConversationCacheDiskMib &&
                Math.Abs(RelaxedDrafting - other.RelaxedDrafting) < 0.001 &&
                string.Equals(RoutePrior ?? "", other.RoutePrior ?? "", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(RouteTailSkip ?? "", other.RouteTailSkip ?? "", StringComparison.OrdinalIgnoreCase);
        }

        internal bool SameAutoTunedSettings(EngineTuning other)
        {
            return other != null &&
                string.Equals(MuseKvResident ?? "", other.MuseKvResident ?? "", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Kv ?? "", other.Kv ?? "", StringComparison.OrdinalIgnoreCase) &&
                VramReserveMib == other.VramReserveMib &&
                RamReserveMib == other.RamReserveMib &&
                Spec == other.Spec &&
                SuffixDraft == other.SuffixDraft &&
                string.Equals(Prefill ?? "auto", other.Prefill ?? "auto", StringComparison.OrdinalIgnoreCase) &&
                MaxRunning == other.MaxRunning &&
                PrefillCpuSharePercent == other.PrefillCpuSharePercent &&
                KvResidentAuto == other.KvResidentAuto &&
                KvResidentTokens == other.KvResidentTokens &&
                ResidentExperts == other.ResidentExperts &&
                AdaptSwaps == other.AdaptSwaps &&
                ResidentBudgetGib == other.ResidentBudgetGib &&
                string.Equals(PleIo ?? "direct", other.PleIo ?? "direct", StringComparison.OrdinalIgnoreCase) &&
                PleInflight == other.PleInflight &&
                string.Equals(Drafter ?? "", other.Drafter ?? "", StringComparison.OrdinalIgnoreCase) &&
                DraftExperts == other.DraftExperts &&
                MtpMaxT == other.MtpMaxT && MtpWindow == other.MtpWindow &&
                PoolWorkers == other.PoolWorkers &&
                ConversationSlots == other.ConversationSlots &&
                ConversationMinFreeMib == other.ConversationMinFreeMib &&
                ConversationCacheMib == other.ConversationCacheMib &&
                ConversationCacheDiskMib == other.ConversationCacheDiskMib &&
                Math.Abs(RelaxedDrafting - other.RelaxedDrafting) < 0.001 &&
                string.Equals(RoutePrior ?? "", other.RoutePrior ?? "", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(RouteTailSkip ?? "", other.RouteTailSkip ?? "", StringComparison.OrdinalIgnoreCase);
        }

        internal string ExportJson()
        {
            var modelSection = new Dictionary<string, object>();
            modelSection["name"] = ModelInfo != null ? (ModelInfo.Name ?? "") : "";
            modelSection["alias"] = ModelAlias ?? "";
            modelSection["architecture"] = ModelInfo != null ? (ModelInfo.Architecture ?? "") : "";

            var tuningSection = new Dictionary<string, object>();
            tuningSection["kv"] = Kv ?? "int8";
            tuningSection["kv_resident_auto"] = KvResidentAuto;
            tuningSection["kv_resident_tokens"] = KvResidentAuto ? -1 : Math.Max(0, KvResidentTokens);
            tuningSection["muse_kv_resident"] = MuseKvResident ?? "";
            tuningSection["vram_reserve_mib"] = VramReserveMib;
            tuningSection["ram_reserve_mib"] = RamReserveMib;
            tuningSection["spec"] = Spec;
            tuningSection["suffix_draft"] = SuffixDraft;
            tuningSection["prefill"] = string.IsNullOrWhiteSpace(Prefill) ? "auto" : Prefill;
            tuningSection["prefill_cpu_share_percent"] = PrefillCpuSharePercent;
            tuningSection["max_running"] = MaxRunning;
            tuningSection["drafter"] = Drafter ?? "";
            tuningSection["draft_experts"] = DraftExperts;
            tuningSection["mtp_max_t"] = MtpMaxT;
            tuningSection["mtp_window"] = MtpWindow;
            tuningSection["resident_experts"] = ResidentExperts;
            tuningSection["adapt_swaps"] = AdaptSwaps;
            tuningSection["resident_budget_gib"] = ResidentBudgetGib;
            tuningSection["ple_io"] = string.IsNullOrWhiteSpace(PleIo) ? "direct" : PleIo;
            tuningSection["ple_inflight"] = PleInflight;
            tuningSection["pool_workers"] = PoolWorkers;
            tuningSection["conversation_cache_mib"] = ConversationCacheMib;
            tuningSection["conversation_cache_disk_mib"] = ConversationCacheDiskMib;
            tuningSection["conversation_cache_slots"] = ConversationSlots;
            tuningSection["conversation_cache_min_free_mib"] = ConversationMinFreeMib;
            tuningSection["relaxed_drafting"] = NormalizeRelaxedDrafting(RelaxedDrafting);
            tuningSection["route_prior"] = NormalizeRoutePrior(RoutePrior);
            tuningSection["route_tail_skip"] = NormalizeRouteTailSkip(ModelInfo, RouteTailSkip);

            var doc = new Dictionary<string, object>();
            doc["schema"] = "basalt-tuning-v1";
            doc["exported_at"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            doc["model"] = modelSection;
            doc["tuning"] = tuningSection;
            return FormatJson(LauncherConfig.Serialize(doc));
        }

        internal static bool ImportJson(string json, EngineTuning baseline,
            out EngineTuning imported, out int adaptedCount, out string error)
        {
            imported = null;
            adaptedCount = 0;
            error = null;
            if (baseline == null)
            {
                error = UiLanguage.T("没有可用的基线配置。", "No baseline configuration available.");
                return false;
            }
            if (string.IsNullOrWhiteSpace(json))
            {
                error = UiLanguage.T("JSON 内容为空。", "JSON content is empty.");
                return false;
            }
            json = json.TrimStart('\uFEFF');

            Dictionary<string, object> root;
            try
            {
                var serializer = new JavaScriptSerializer();
                root = serializer.DeserializeObject(json) as Dictionary<string, object>;
            }
            catch (Exception ex)
            {
                error = UiLanguage.T("JSON 解析失败：", "Failed to parse JSON: ") + ex.Message;
                return false;
            }
            if (root == null)
            {
                error = UiLanguage.T("JSON 根节点必须是对象。", "JSON root must be an object.");
                return false;
            }

            Dictionary<string, object> sourceMap = null;
            object nested;
            if (root.TryGetValue("tuning", out nested) && nested is Dictionary<string, object>)
            {
                sourceMap = (Dictionary<string, object>)nested;
            }
            else if (root.TryGetValue("engine", out nested) && nested is Dictionary<string, object>)
            {
                sourceMap = (Dictionary<string, object>)nested;
            }
            else
            {
                sourceMap = root;
            }

            var normalized = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in sourceMap)
            {
                if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                string key = pair.Key.Trim().Replace('-', '_').ToLowerInvariant();
                normalized[key] = pair.Value;
            }

            string[] recognizedKeys =
            {
                "kv", "kv_resident_auto", "kv_resident_tokens", "kv_resident", "muse_kv_resident",
                "vram_reserve_mib", "ram_reserve_mib", "spec", "suffix_draft",
                "prefill", "prefill_cpu_share_percent", "prefill_cpu_share",
                "max_running", "drafter", "draft_experts", "mtp_max_t", "mtp_window",
                "resident_experts", "mmap_experts", "adapt_swaps", "resident_budget_gib",
                "ple_io", "ple_inflight", "pool_workers", "conversation_cache_mib",
                "conversation_cache_disk_mib", "conversation_cache_slots",
                "conversation_cache_min_free_mib",
                "relaxed_drafting", "route_prior", "route_tail_skip"
            };
            int recognized = 0;
            foreach (string key in recognizedKeys)
            {
                if (normalized.ContainsKey(key)) recognized++;
            }
            if (recognized == 0)
            {
                error = UiLanguage.T("JSON 中未包含可识别的性能调优参数。",
                    "No recognizable performance tuning fields were found in the JSON.");
                return false;
            }

            EngineTuning next = baseline.Copy();
            BasaltModelInfo info = baseline.ModelInfo;
            bool known = info != null && info.Valid;

            object museResidentRaw;
            if (normalized.TryGetValue("muse_kv_resident", out museResidentRaw))
            {
                string museResident = Convert.ToString(museResidentRaw, CultureInfo.InvariantCulture);
                if (string.Equals(museResident, "host", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(museResident, "auto", StringComparison.OrdinalIgnoreCase))
                    next.MuseKvResident = museResident.ToLowerInvariant();
                else if (string.IsNullOrWhiteSpace(museResident)) next.MuseKvResident = "";
                else adaptedCount++;
            }
            if (normalized.TryGetValue("kv_resident", out museResidentRaw))
            {
                string museResident = Convert.ToString(museResidentRaw, CultureInfo.InvariantCulture);
                if (string.Equals(museResident, "host", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(museResident, "auto", StringComparison.OrdinalIgnoreCase))
                    next.MuseKvResident = museResident.ToLowerInvariant();
            }

            object raw;
            if (normalized.TryGetValue("kv", out raw))
            {
                string kv = Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "";
                kv = kv.Trim().ToLowerInvariant();
                string[] supported = BasaltModelInspector.SupportedKvValues(info);
                if (kv.Length > 0 && Array.FindIndex(supported, x =>
                        string.Equals(x, kv, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    next.Kv = kv;
                }
                else
                {
                    adaptedCount++;
                }
            }

            bool hasResidentAutoKey = normalized.TryGetValue("kv_resident_auto", out raw);
            if (hasResidentAutoKey)
            {
                next.KvResidentAuto = ReadBool(raw, next.KvResidentAuto);
                if (next.KvResidentAuto) next.KvResidentTokens = -1;
            }
            object rawResTokens;
            if (normalized.TryGetValue("kv_resident_tokens", out rawResTokens) ||
                normalized.TryGetValue("kv_resident", out rawResTokens))
            {
                int tokens;
                if (TryParseInt(rawResTokens, out tokens))
                {
                    if (tokens < 0)
                    {
                        next.KvResidentAuto = true;
                        next.KvResidentTokens = -1;
                    }
                    else if (!hasResidentAutoKey || !next.KvResidentAuto)
                    {
                        next.KvResidentAuto = false;
                        next.KvResidentTokens = tokens;
                    }
                }
            }
            if (!BasaltModelInspector.CanUseKvResident(info, next.Kv))
            {
                if (next.KvResidentAuto || next.KvResidentTokens > 0) adaptedCount++;
                next.KvResidentAuto = false;
                next.KvResidentTokens = 0;
            }
            else if (!next.KvResidentAuto && next.KvResidentTokens > 0)
            {
                int minRes = BasaltModelInspector.MinKvResident(info);
                if (minRes > 0 && next.KvResidentTokens < minRes)
                {
                    next.KvResidentTokens = minRes;
                    adaptedCount++;
                }
            }

            if (normalized.TryGetValue("vram_reserve_mib", out raw))
            {
                int vram;
                if (TryParseInt(raw, out vram))
                {
                    int clamped = Math.Max(0, Math.Min(4096, vram));
                    if (clamped != vram) adaptedCount++;
                    next.VramReserveMib = clamped;
                }
            }

            if (normalized.TryGetValue("ram_reserve_mib", out raw))
            {
                int ram;
                if (TryParseInt(raw, out ram))
                {
                    int clamped = Math.Max(0, Math.Min(32768, ram));
                    if (clamped != ram) adaptedCount++;
                    next.RamReserveMib = clamped;
                }
            }

            if (normalized.TryGetValue("spec", out raw))
            {
                int spec;
                if (TryParseInt(raw, out spec))
                {
                    if (!known || !info.HasDrafter)
                    {
                        if (spec != 0) adaptedCount++;
                        next.Spec = 0;
                        next.SuffixDraft = 0;
                    }
                    else if (spec < 0)
                    {
                        next.Spec = -1;
                        next.SuffixDraft = 0;
                    }
                    else
                    {
                        int maxSpec = BasaltModelInspector.MaxSpec(info);
                        int clamped = maxSpec > 0 ? Math.Max(0, Math.Min(maxSpec, spec)) : 0;
                        if (clamped != spec) adaptedCount++;
                        next.Spec = clamped;
                    }
                }
            }

            if (normalized.TryGetValue("suffix_draft", out raw))
            {
                int suffix;
                if (TryParseInt(raw, out suffix))
                {
                    if (next.Spec <= 0 || !BasaltModelInspector.SupportsSuffixDraft(info))
                    {
                        if (suffix > 0) adaptedCount++;
                        next.SuffixDraft = 0;
                    }
                    else
                    {
                        int clamped = Math.Max(0, Math.Min(16, suffix));
                        if (clamped != suffix) adaptedCount++;
                        next.SuffixDraft = clamped;
                    }
                }
            }

            if (normalized.TryGetValue("prefill", out raw))
            {
                string prefill = NormalizePrefillValue(Convert.ToString(raw, CultureInfo.InvariantCulture));
                if (BasaltModelInspector.SupportsPrefill(info))
                {
                    next.Prefill = prefill;
                }
                else
                {
                    if (!string.Equals(prefill, "auto", StringComparison.OrdinalIgnoreCase)) adaptedCount++;
                    next.Prefill = "auto";
                }
            }

            object rawShare;
            bool hasSharePercent = normalized.TryGetValue("prefill_cpu_share_percent", out rawShare);
            bool hasShareRatio = !hasSharePercent && normalized.TryGetValue("prefill_cpu_share", out rawShare);
            if (hasSharePercent || hasShareRatio)
            {
                double share;
                if (rawShare != null && double.TryParse(Convert.ToString(rawShare, CultureInfo.InvariantCulture),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out share))
                {
                    int percent = hasShareRatio && share > 0 && share <= 1.0001
                        ? (int)Math.Round(share * 100.0)
                        : (int)Math.Round(share);
                    if (!baseline.SupportsPrefillCpuShare)
                    {
                        if (percent > 0) adaptedCount++;
                        next.PrefillCpuSharePercent = 0;
                    }
                    else
                    {
                        int clamped = Math.Max(0, Math.Min(100, percent));
                        if (clamped != percent) adaptedCount++;
                        next.PrefillCpuSharePercent = clamped;
                    }
                }
            }

            if (normalized.TryGetValue("max_running", out raw))
            {
                int maxRunning;
                if (TryParseInt(raw, out maxRunning))
                {
                    int limit = Math.Max(1, baseline.MaxRunningLimit);
                    int clamped = Math.Max(1, Math.Min(limit, maxRunning));
                    if (clamped != maxRunning) adaptedCount++;
                    next.MaxRunning = clamped;
                }
            }

            if (normalized.TryGetValue("drafter", out raw))
            {
                string drafter = (Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant();
                if (drafter.Length == 0)
                {
                    next.Drafter = "";
                }
                else if (baseline.SupportsDrafterChoice && IsDrafterChoice(drafter) &&
                         BasaltModelInspector.HasDrafter(info, drafter))
                {
                    next.Drafter = drafter;
                }
                else
                {
                    adaptedCount++;
                    next.Drafter = "";
                }
            }

            if (normalized.TryGetValue("draft_experts", out raw))
            {
                int draftExperts;
                if (TryParseInt(raw, out draftExperts))
                {
                    if (!baseline.SupportsDraftExperts)
                    {
                        if (draftExperts != 0) adaptedCount++;
                        next.DraftExperts = 0;
                    }
                    else if (IsDraftExpertsChoice(draftExperts))
                    {
                        next.DraftExperts = draftExperts;
                    }
                    else
                    {
                        adaptedCount++;
                    }
                }
            }

            if (normalized.TryGetValue("mtp_max_t", out raw))
            {
                int mtpMaxT;
                if (TryParseInt(raw, out mtpMaxT))
                {
                    if (!baseline.SupportsMtpMaxT)
                    {
                        if (mtpMaxT != 0) adaptedCount++;
                        next.MtpMaxT = 0;
                    }
                    else
                    {
                        int clamped = Math.Max(0, Math.Min(BasaltModelInspector.MaxMtpWindowTokens(info), mtpMaxT));
                        if (clamped != mtpMaxT) adaptedCount++;
                        next.MtpMaxT = clamped;
                    }
                }
            }

            if (normalized.TryGetValue("mtp_window", out raw))
            {
                int mtpWindow;
                if (TryParseInt(raw, out mtpWindow))
                {
                    if (!baseline.SupportsMtpWindow)
                    {
                        adaptedCount++;
                    }
                    else
                    {
                        int clamped = Math.Max(0, Math.Min(1048576, mtpWindow));
                        if (clamped != mtpWindow) adaptedCount++;
                        next.MtpWindow = clamped;
                    }
                }
            }

            bool hasResidentExperts = normalized.TryGetValue("resident_experts", out raw);
            object rawMmap = null;
            bool hasMmapExperts = !hasResidentExperts && normalized.TryGetValue("mmap_experts", out rawMmap);
            if (hasResidentExperts || hasMmapExperts)
            {
                bool residentVal = hasResidentExperts
                    ? ReadBool(raw, next.ResidentExperts)
                    : !ReadBool(rawMmap, false);
                if (!baseline.SupportsExpertCache)
                {
                    if (residentVal) adaptedCount++;
                    next.ResidentExperts = false;
                }
                else
                {
                    next.ResidentExperts = residentVal;
                }
            }

            if (normalized.TryGetValue("adapt_swaps", out raw))
            {
                int adaptSwaps;
                if (TryParseInt(raw, out adaptSwaps))
                {
                    if (!baseline.SupportsExpertCache)
                    {
                        if (adaptSwaps != 0) adaptedCount++;
                        next.AdaptSwaps = 0;
                    }
                    else
                    {
                        int clamped = Math.Max(0, Math.Min(4096, adaptSwaps));
                        if (clamped != adaptSwaps) adaptedCount++;
                        next.AdaptSwaps = clamped;
                    }
                }
            }

            if (normalized.TryGetValue("resident_budget_gib", out raw))
            {
                int budgetGib;
                if (TryParseInt(raw, out budgetGib))
                {
                    if (!baseline.SupportsExpertCache)
                    {
                        if (budgetGib != 0) adaptedCount++;
                        next.ResidentBudgetGib = 0;
                    }
                    else
                    {
                        int clamped = Math.Max(0, Math.Min(1024, budgetGib));
                        if (clamped != budgetGib) adaptedCount++;
                        next.ResidentBudgetGib = clamped;
                    }
                }
            }

            if (normalized.TryGetValue("ple_io", out raw))
            {
                string pleIo = (Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant();
                if (!baseline.SupportsPleIo)
                {
                    if (pleIo == "ram") adaptedCount++;
                    next.PleIo = "direct";
                }
                else if (pleIo == "ram" || pleIo == "direct")
                {
                    next.PleIo = pleIo;
                }
                else if (pleIo.Length > 0)
                {
                    adaptedCount++;
                }
            }

            if (normalized.TryGetValue("ple_inflight", out raw))
            {
                int inflight;
                if (TryParseInt(raw, out inflight))
                {
                    if (!baseline.SupportsPleInflight)
                    {
                        if (inflight != 0) adaptedCount++;
                        next.PleInflight = 0;
                    }
                    else
                    {
                        int clamped = Math.Max(1, Math.Min(4096, inflight));
                        if (clamped != inflight) adaptedCount++;
                        next.PleInflight = clamped;
                    }
                }
            }

            if (normalized.TryGetValue("pool_workers", out raw))
            {
                int workers;
                if (TryParseInt(raw, out workers))
                {
                    next.PoolWorkers = workers <= 0 ? -1 : workers;
                }
            }

            if (normalized.TryGetValue("conversation_cache_mib", out raw))
            {
                int mib;
                if (TryParseInt(raw, out mib))
                {
                    int clamped = Math.Max(0, Math.Min(1048576, mib));
                    if (clamped != mib) adaptedCount++;
                    next.ConversationCacheMib = clamped;
                }
            }

            if (normalized.TryGetValue("conversation_cache_disk_mib", out raw))
            {
                int mib;
                if (TryParseInt(raw, out mib))
                {
                    int clamped = Math.Max(0, Math.Min(1048576, mib));
                    if (clamped != mib) adaptedCount++;
                    next.ConversationCacheDiskMib = clamped;
                }
            }

            if (normalized.TryGetValue("conversation_cache_slots", out raw))
            {
                int slots;
                if (TryParseInt(raw, out slots))
                {
                    next.ConversationSlots = slots < 0 ? -1 : slots;
                }
            }

            if (normalized.TryGetValue("conversation_cache_min_free_mib", out raw))
            {
                int minFree;
                if (TryParseInt(raw, out minFree))
                {
                    next.ConversationMinFreeMib = minFree < 0 ? -1 : minFree;
                }
            }

            if (normalized.TryGetValue("relaxed_drafting", out raw))
            {
                double parsedRelaxed;
                if (TryParseRelaxedDrafting(raw, out parsedRelaxed))
                {
                    double clampedRelaxed = NormalizeRelaxedDrafting(parsedRelaxed);
                    if (!BasaltModelInspector.SupportsRelaxedDrafting(info) || next.Spec == 0)
                    {
                        if (clampedRelaxed > 0) adaptedCount++;
                        next.RelaxedDrafting = 0;
                    }
                    else
                    {
                        if (Math.Abs(clampedRelaxed - parsedRelaxed) > 0.001 && parsedRelaxed > 0)
                            adaptedCount++;
                        next.RelaxedDrafting = clampedRelaxed;
                    }
                }
            }

            if (normalized.TryGetValue("route_prior", out raw))
            {
                string rawText = FormatRoutingRaw(raw);
                string normalizedPrior = NormalizeRoutePrior(rawText);
                if (!BasaltModelInspector.SupportsLossyRouting(info))
                {
                    if (normalizedPrior.Length > 0) adaptedCount++;
                    next.RoutePrior = "";
                }
                else
                {
                    if (rawText.Length > 0 && normalizedPrior.Length == 0 &&
                        !IsExplicitOffToken(rawText))
                    {
                        adaptedCount++;
                    }
                    next.RoutePrior = normalizedPrior;
                }
            }

            if (normalized.TryGetValue("route_tail_skip", out raw))
            {
                string rawText = FormatRoutingRaw(raw);
                string normalizedSkip = NormalizeRouteTailSkip(info, rawText);
                if (!BasaltModelInspector.SupportsLossyRouting(info))
                {
                    if (normalizedSkip.Length > 0) adaptedCount++;
                    next.RouteTailSkip = "";
                }
                else
                {
                    int parsedSkip;
                    int maxSkip = BasaltModelInspector.MaxRouteTailSkip(info);
                    if (rawText.Length > 0 && normalizedSkip.Length == 0 &&
                        !IsExplicitOffToken(rawText))
                    {
                        adaptedCount++;
                    }
                    else if (int.TryParse(rawText, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedSkip) &&
                             parsedSkip >= 1 && maxSkip > 0 && parsedSkip > maxSkip)
                    {
                        adaptedCount++;
                    }
                    next.RouteTailSkip = normalizedSkip;
                }
            }

            imported = next;
            return true;
        }

        private static bool IsExplicitOffToken(string text)
        {
            string lower = (text ?? "").Trim().ToLowerInvariant();
            return lower == "0" || lower == "off" || lower == "false" || lower == "no" || lower == "none";
        }

        private static string FormatRoutingRaw(object raw)
        {
            if (raw == null) return "";
            if (raw is bool) return ((bool)raw) ? "auto" : "";
            return (Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "").Trim();
        }

        internal static bool TryParseRelaxedDrafting(object raw, out double value)
        {
            value = 0;
            if (raw == null) { value = 0; return true; }
            if (raw is bool) { value = ((bool)raw) ? 0.5 : 0; return true; }
            string text = (Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant();
            if (text.Length == 0 || text == "off" || text == "false" || text == "no" || text == "none")
            {
                value = 0;
                return true;
            }
            if (text == "true" || text == "auto" || text == "on" || text == "yes")
            {
                value = 0.5;
                return true;
            }
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        internal static double NormalizeRelaxedDrafting(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) return 0;
            double clamped = Math.Max(0.05, Math.Min(1.0, value));
            return Math.Round(clamped, 2, MidpointRounding.AwayFromZero);
        }

        internal static string NormalizeRoutePrior(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            string text = value.Trim().ToLowerInvariant();
            if (text == "off" || text == "false" || text == "0" || text == "no" || text == "none") return "";
            if (text == "auto" || text == "true" || text == "on" || text == "yes") return "auto";
            double parsed;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) &&
                !double.IsNaN(parsed) && !double.IsInfinity(parsed) && parsed > 0 && parsed <= 16.0)
            {
                return Math.Round(parsed, 3, MidpointRounding.AwayFromZero)
                    .ToString("0.###", CultureInfo.InvariantCulture);
            }
            return "";
        }

        internal static string NormalizeRouteTailSkip(BasaltModelInfo info, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            string text = value.Trim().ToLowerInvariant();
            if (text == "off" || text == "false" || text == "0" || text == "no" || text == "none") return "";
            if (text == "auto" || text == "true" || text == "on" || text == "yes") return "auto";
            int parsed;
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed >= 1)
            {
                int maxSkip = BasaltModelInspector.MaxRouteTailSkip(info);
                if (maxSkip <= 0) return "";
                return Math.Min(maxSkip, parsed).ToString(CultureInfo.InvariantCulture);
            }
            return "";
        }

        internal static bool SupportsRelaxedDraftingFlag(BasaltModelInfo info, string root)
        {
            if (!BasaltModelInspector.SupportsRelaxedDrafting(info)) return false;
            return EngineCapabilities.ReadHelpText(root) == null ||
                EngineCapabilities.SupportsFlag(root, "relaxed-drafting");
        }

        internal static bool SupportsLossyRoutingFlags(BasaltModelInfo info, string root)
        {
            if (!BasaltModelInspector.SupportsLossyRouting(info)) return false;
            return EngineCapabilities.ReadHelpText(root) == null ||
                (EngineCapabilities.SupportsFlag(root, "route-prior") &&
                 EngineCapabilities.SupportsFlag(root, "route-tail-skip"));
        }

        private static bool TryParseInt(object raw, out int value)
        {
            value = 0;
            if (raw == null) return false;
            return int.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static string FormatJson(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "{}";
            var sb = new StringBuilder(raw.Length * 2);
            int indent = 0;
            bool inString = false;
            bool escaped = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (inString)
                {
                    sb.Append(ch);
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (ch == '\\')
                    {
                        escaped = true;
                    }
                    else if (ch == '"')
                    {
                        inString = false;
                    }
                    continue;
                }
                if (char.IsWhiteSpace(ch)) continue;
                switch (ch)
                {
                    case '"':
                        inString = true;
                        sb.Append(ch);
                        break;
                    case '{':
                    case '[':
                        sb.Append(ch);
                        if (i + 1 < raw.Length && raw[i + 1] != '}' && raw[i + 1] != ']')
                        {
                            indent++;
                            sb.Append(Environment.NewLine);
                            sb.Append(' ', indent * 2);
                        }
                        break;
                    case '}':
                    case ']':
                        if (sb.Length > 0 && sb[sb.Length - 1] != '{' && sb[sb.Length - 1] != '[')
                        {
                            indent = Math.Max(0, indent - 1);
                            sb.Append(Environment.NewLine);
                            sb.Append(' ', indent * 2);
                        }
                        sb.Append(ch);
                        break;
                    case ',':
                        sb.Append(ch);
                        sb.Append(Environment.NewLine);
                        sb.Append(' ', indent * 2);
                        break;
                    case ':':
                        sb.Append(": ");
                        break;
                    default:
                        sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }

        public bool SupportsAdvancedSpec
        {
            get
            {
                return SupportsDrafterChoice || SupportsDraftExperts ||
                    SupportsMtpMaxT || SupportsMtpWindow;
            }
        }

        public bool SupportsAdvancedTuning
        {
            get
            {
                return SupportsAdvancedSpec || SupportsExpertCache || SupportsPleIo ||
                    SupportsConversationCache || SupportsRelaxedDrafting || SupportsLossyRouting;
            }
        }

        internal static bool IsDrafterChoice(string value)
        {
            return string.Equals(value, "dflash2", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "mtp", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "dmtp", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsDraftExpertsChoice(int value)
        {
            // 16-expert steps cover 8-128, so 8/12/16/24/32GB drafter tiers can
            // use matching draft-expert budgets instead of only 32-step values.
            return value >= 0 && value <= 128 && value % 16 == 0;
        }

        public const int MaxAutoStopMinutes = 10080;
        public const int MaxAutoStopSeconds = MaxAutoStopMinutes * 60;

        public static int LoadAutoStopMinutes()
        {
            string raw = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, "auto_stop_minutes");
            int minutes;
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes))
            {
                return 0;
            }
            return Math.Max(0, Math.Min(MaxAutoStopMinutes, minutes));
        }

        public static int LoadAutoStopSeconds()
        {
            string rawSec = (LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, "auto_stop_seconds") ?? "").Trim();
            int seconds;
            if (rawSec.Length > 0 &&
                int.TryParse(rawSec, NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds))
            {
                return Math.Max(0, Math.Min(MaxAutoStopSeconds, seconds));
            }
            return LoadAutoStopMinutes() * 60;
        }

        public static bool TryParseAutoStopMinutes(string text, out int minutes)
        {
            minutes = 0;
            string raw = (text ?? "").Trim();
            if (raw.Length == 0) return false;
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] < '0' || raw[i] > '9') return false;
            }
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out minutes))
                return false;
            return minutes >= 1 && minutes <= MaxAutoStopMinutes;
        }

        public static bool TryParseAutoStopValue(string text, bool inSeconds, out int totalSeconds)
        {
            totalSeconds = 0;
            string raw = (text ?? "").Trim();
            if (raw.Length == 0) return false;
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] < '0' || raw[i] > '9') return false;
            }
            int value;
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value))
                return false;
            if (inSeconds)
            {
                if (value < 1 || value > MaxAutoStopSeconds) return false;
                totalSeconds = value;
                return true;
            }
            if (value < 1 || value > MaxAutoStopMinutes) return false;
            totalSeconds = value * 60;
            return true;
        }

        public static string FormatAutoStopDuration(int totalSeconds, bool english)
        {
            if (totalSeconds <= 0) return english ? "Off" : "关闭";
            if (totalSeconds >= 60 && totalSeconds % 60 == 0)
            {
                int mins = totalSeconds / 60;
                return english
                    ? mins.ToString(CultureInfo.InvariantCulture) + " min"
                    : mins.ToString(CultureInfo.InvariantCulture) + " 分钟";
            }
            return english
                ? totalSeconds.ToString(CultureInfo.InvariantCulture) + " s"
                : totalSeconds.ToString(CultureInfo.InvariantCulture) + " 秒";
        }

        public static string FormatAutoStopShort(int totalSeconds, bool english)
        {
            if (totalSeconds <= 0) return "";
            if (totalSeconds >= 60 && totalSeconds % 60 == 0)
            {
                int mins = totalSeconds / 60;
                return mins.ToString(CultureInfo.InvariantCulture) + (english ? "m" : " 分钟");
            }
            return totalSeconds.ToString(CultureInfo.InvariantCulture) + (english ? "s" : " 秒");
        }

        public static void SaveAutoStopMinutes(int minutes)
        {
            int value = Math.Max(0, Math.Min(MaxAutoStopMinutes, minutes));
            var updates = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("auto_stop_minutes", value.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("auto_stop_seconds", (value * 60).ToString(CultureInfo.InvariantCulture))
            };
            if (value == 0) updates.Add(new KeyValuePair<string, string>("on_demand_wake", "0"));
            if (!LauncherStorage.UpdateValues(LauncherStorage.PrefsWritePath, updates))
            {
                throw new IOException("无法保存自动停止设置，请检查控制台目录写入权限。");
            }
        }

        public static bool LoadOnDemandWake()
        {
            if (LoadAutoStopSeconds() <= 0) return false;
            string raw = (LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, "on_demand_wake") ?? "").Trim();
            return raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        public static void SaveOnDemandWake(bool enabled)
        {
            if (!LauncherStorage.WriteValue(LauncherStorage.PrefsWritePath,
                    "on_demand_wake", enabled && LoadAutoStopSeconds() > 0 ? "1" : "0"))
            {
                throw new IOException("无法保存请求自动唤醒设置，请检查控制台目录写入权限。");
            }
        }

        public static void SaveKvResidentMode(bool auto)
        {
            if (!LauncherStorage.WriteValue(LauncherStorage.PrefsWritePath,
                    "kv_resident_mode", auto ? "auto" : "fixed"))
            {
                throw new IOException("无法保存 KV 驻留设置，请检查控制台目录写入权限。");
            }
        }

        // The fixed token count cannot be inferred from a capped preset (the
        // 512K default and the 1M preset intentionally hold different values),
        // so keep the user's selected maximum beside the mode. The key is
        // scoped to the runtime folder, model and effective alias: the same
        // file under two aliases is a different tuning identity.
        private static string EffectiveAlias(string root, BasaltModelInfo info, string alias)
        {
            string text = (alias ?? "").Trim();
            if (text.Length > 0) return text;
            string modelPath = info != null && !string.IsNullOrWhiteSpace(info.Path)
                ? Path.GetFullPath(info.Path) : "";
            try
            {
                string config = FindConfigForModel(root, modelPath, null);
                if (config != null)
                {
                    var doc = LauncherConfig.Read(config);
                    var model = SelectModel(root, doc["models"] as IList, modelPath, null);
                    if (model != null)
                    {
                        string found = ModelIdentity.AliasOf(model, root);
                        if (!string.IsNullOrWhiteSpace(found)) return found;
                    }
                }
            }
            catch
            {
            }
            return modelPath.Length > 0 ? Path.GetFileNameWithoutExtension(modelPath) : "";
        }

        internal static string KvResidentScope(string root, BasaltModelInfo info, string alias)
        {
            string model = info != null && !string.IsNullOrWhiteSpace(info.Path)
                ? Path.GetFullPath(info.Path) : "";
            string rootPath = "";
            try
            {
                rootPath = string.IsNullOrWhiteSpace(root)
                    ? "" : Path.GetFullPath(root).TrimEnd('\\');
            }
            catch
            {
            }
            string scope = rootPath.ToLowerInvariant() + "|" +
                model.ToLowerInvariant() + "|" +
                EffectiveAlias(root, info, alias).ToLowerInvariant() +
                EngineRootIdentitySuffix(root);
            return HashScope(scope);
        }

        internal static string LegacyKvResidentScope(string root, BasaltModelInfo info)
        {
            string model = info != null && !string.IsNullOrWhiteSpace(info.Path)
                ? Path.GetFullPath(info.Path) : "";
            string rootPath = "";
            try
            {
                rootPath = string.IsNullOrWhiteSpace(root)
                    ? "" : Path.GetFullPath(root).TrimEnd('\\');
            }
            catch
            {
            }
            return HashScope(rootPath.ToLowerInvariant() + "|" + model.ToLowerInvariant());
        }

        private static string HashScope(string scope)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(scope));
                var text = new StringBuilder(16);
                for (int i = 0; i < 8; i++) text.Append(hash[i].ToString("x2"));
                return text.ToString();
            }
        }

        public static void SaveKvResidentSelection(string root, BasaltModelInfo info,
            bool auto, int tokens)
        {
            SaveKvResidentSelection(root, info, null, auto, tokens);
        }

        public static void SaveKvResidentSelection(string root, BasaltModelInfo info,
            string alias, bool auto, int tokens)
        {
            string scope = KvResidentScope(root, info, alias);
            var updates = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("kv_resident_mode_" + scope,
                    auto ? "auto" : "fixed"),
                new KeyValuePair<string, string>("kv_resident_fixed_tokens_" + scope,
                    (auto ? -1 : Math.Max(0, tokens)).ToString(CultureInfo.InvariantCulture)),
                // Keep the old global value for builds that predate the scoped key.
                new KeyValuePair<string, string>("kv_resident_mode", auto ? "auto" : "fixed")
            };
            if (!LauncherStorage.UpdateValues(LauncherStorage.PrefsWritePath, updates))
            {
                throw new IOException("无法保存 KV 驻留设置，请检查控制台目录写入权限。");
            }
        }

        internal static bool ReadSavedKvResident(string root, BasaltModelInfo info,
            string alias, out bool auto, out int tokens, bool migrateLegacy = true)
        {
            auto = true;
            tokens = -1;
            string scope = KvResidentScope(root, info, alias);
            string mode = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath,
                "kv_resident_mode_" + scope).Trim();
            if (string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (string.Equals(mode, "fixed", StringComparison.OrdinalIgnoreCase))
            {
                string raw = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath,
                    "kv_resident_fixed_tokens_" + scope).Trim();
                int parsed;
                if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out parsed) || parsed < 0)
                {
                    // The mode is scoped but the value is missing (for example a
                    // hand-edited prefs file); fall back to the preset's value.
                    return false;
                }
                auto = false;
                tokens = parsed;
                return true;
            }

            // One-time compatibility with the path-only key written by older
            // builds. The old value can be adopted only when every preset that
            // mentions this file uses the same alias; with two aliases there is
            // no way to tell which one owned the old value.
            if (!CanAdoptLegacyKvResident(root, info, alias))
            {
                return false;
            }
            string legacyScope = LegacyKvResidentScope(root, info);
            string legacyMode = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath,
                "kv_resident_mode_" + legacyScope).Trim();
            if (string.Equals(legacyMode, "auto", StringComparison.OrdinalIgnoreCase))
            {
                if (migrateLegacy) MigrateLegacyKvResident(root, info, alias, true, -1);
                return true;
            }
            if (!string.Equals(legacyMode, "fixed", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            string legacyRaw = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath,
                "kv_resident_fixed_tokens_" + legacyScope).Trim();
            int legacyTokens;
            if (!int.TryParse(legacyRaw, NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out legacyTokens) || legacyTokens < 0)
            {
                return false;
            }
            auto = false;
            tokens = legacyTokens;
            if (migrateLegacy) MigrateLegacyKvResident(root, info, alias, false, legacyTokens);
            return true;
        }

        internal static void SaveAutoProfileSelection(string root, BasaltModelInfo info,
            string alias, string profile, EngineTuning tuning)
        {
            if (tuning == null || string.IsNullOrWhiteSpace(profile))
            {
                return;
            }
            string scope = KvResidentScope(root, info, alias);
            LauncherStorage.UpdateValues(LauncherStorage.PrefsWritePath,
                new[]
                {
                    new KeyValuePair<string, string>("auto_profile_" + scope,
                        profile.Trim().ToLowerInvariant()),
                    new KeyValuePair<string, string>("auto_profile_sig_" + scope,
                        AutoProfileSignature(tuning))
                });
        }

        internal static string ReadSavedAutoProfileLabel(string root, BasaltModelInfo info,
            string alias)
        {
            if (info == null || !info.Valid)
            {
                return "";
            }
            string scope = KvResidentScope(root, info, alias);
            string value = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath,
                "auto_profile_" + scope).Trim().ToLowerInvariant();
            if (value != "quality" && value != "balanced" && value != "speed")
            {
                return "";
            }
            return value;
        }

        internal static EngineTuning ApplyAutoPlan(EngineTuning baseline,
            AutoTuningPlan plan, string root)
        {
            if (baseline == null || plan == null) return baseline;
            BasaltModelInfo info = baseline.ModelInfo;
            bool supportsPrefill = BasaltModelInspector.SupportsPrefill(info);
            int maxRunningLimit = BasaltModelInspector.MaxRunning(info);
            EngineTuning copy = baseline.Copy();
            copy.Kv = plan.Kv;
            copy.KvResidentAuto = plan.KvResidentAuto;
            copy.KvResidentTokens = plan.KvResidentTokens;
            copy.VramReserveMib = plan.VramReserveMib;
            copy.RamReserveMib = plan.RamReserveMib;
            copy.Spec = plan.Spec;
            copy.SuffixDraft = plan.SuffixDraft;
            copy.Prefill = supportsPrefill ? plan.Prefill : "auto";
            copy.PrefillCpuSharePercent = baseline.SupportsPrefillCpuShare ? plan.PrefillCpuSharePercent : 0;
            copy.MaxRunning = Math.Min(maxRunningLimit, plan.MaxRunning);
            copy.ResidentExperts = baseline.SupportsExpertCache && plan.ResidentExperts;
            copy.AdaptSwaps = baseline.SupportsExpertCache ? plan.AdaptSwaps : 0;
            copy.ResidentBudgetGib = baseline.SupportsExpertCache ? plan.ResidentBudgetGib : 0;
            copy.PleIo = baseline.SupportsPleIo ? plan.PleIo : "direct";
            copy.PleInflight = baseline.SupportsPleInflight ? plan.PleInflight : 0;
            copy.Drafter = baseline.SupportsDrafterChoice ? (plan.Drafter ?? "") : "";
            copy.DraftExperts = baseline.SupportsDraftExperts ? plan.DraftExperts : 0;
            copy.MtpMaxT = baseline.SupportsMtpMaxT ? plan.MtpMaxT : 0;
            copy.MtpWindow = baseline.SupportsMtpWindow ? plan.MtpWindow : 32768;
            copy.PoolWorkers = SupportsPoolWorkers(info, root)
                ? plan.PoolWorkers : baseline.PoolWorkers;
            // A previous manual parking limit must not override the new cache policy.
            copy.ConversationSlots = -1;
            copy.ConversationMinFreeMib = -1;
            copy.ConversationCacheMib = baseline.SupportsConversationCache
                ? plan.ConversationCacheMib : 0;
            copy.ConversationCacheDiskMib = baseline.SupportsConversationCache
                ? plan.ConversationCacheDiskMib : 0;
            copy.RelaxedDrafting = baseline.SupportsRelaxedDrafting ? plan.RelaxedDrafting : 0;
            copy.RoutePrior = baseline.SupportsLossyRouting ? (plan.RoutePrior ?? "") : "";
            copy.RouteTailSkip = baseline.SupportsLossyRouting ? (plan.RouteTailSkip ?? "") : "";
            return copy;
        }

        internal static string ReadSavedAutoProfile(string root, BasaltModelInfo info,
            string alias, EngineTuning tuning)
        {
            if (info == null || !info.Valid || tuning == null)
            {
                return "";
            }
            string scope = KvResidentScope(root, info, alias);
            string value = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath,
                "auto_profile_" + scope).Trim().ToLowerInvariant();
            if (value != "quality" && value != "balanced" && value != "speed" &&
                value != "custom")
            {
                return "";
            }
            // Only trust the stored label when the settings on disk are the
            // ones that were saved with it. A hand-edited preset, a discarded
            // wizard run or a rule change makes the signature differ and the
            // page falls back to comparing the actual values.
            string signature = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath,
                "auto_profile_sig_" + scope).Trim();
            if (signature.Length == 0 ||
                !string.Equals(signature, AutoProfileSignature(tuning),
                    StringComparison.OrdinalIgnoreCase))
            {
                return "";
            }
            return value;
        }

        private static string AutoProfileSignature(EngineTuning tuning)
        {
            string raw = string.Join("|", new[]
            {
                (tuning.Kv ?? "").ToLowerInvariant(),
                tuning.VramReserveMib.ToString(CultureInfo.InvariantCulture),
                tuning.RamReserveMib.ToString(CultureInfo.InvariantCulture),
                tuning.Spec.ToString(CultureInfo.InvariantCulture),
                tuning.SuffixDraft.ToString(CultureInfo.InvariantCulture),
                (tuning.Prefill ?? "auto").ToLowerInvariant(),
                tuning.MaxRunning.ToString(CultureInfo.InvariantCulture),
                tuning.PrefillCpuSharePercent.ToString(CultureInfo.InvariantCulture),
                tuning.KvResidentAuto ? "1" : "0",
                tuning.KvResidentTokens.ToString(CultureInfo.InvariantCulture),
                tuning.ResidentExperts ? "1" : "0",
                tuning.AdaptSwaps.ToString(CultureInfo.InvariantCulture),
                tuning.ResidentBudgetGib.ToString(CultureInfo.InvariantCulture),
                (tuning.PleIo ?? "direct").ToLowerInvariant(),
                tuning.PleInflight.ToString(CultureInfo.InvariantCulture),
                (tuning.Drafter ?? "").ToLowerInvariant(),
                tuning.DraftExperts.ToString(CultureInfo.InvariantCulture),
                tuning.MtpMaxT.ToString(CultureInfo.InvariantCulture),
                tuning.MtpWindow.ToString(CultureInfo.InvariantCulture),
                tuning.PoolWorkers.ToString(CultureInfo.InvariantCulture),
                tuning.ConversationCacheMib.ToString(CultureInfo.InvariantCulture),
                tuning.ConversationCacheDiskMib.ToString(CultureInfo.InvariantCulture)
            });
            // Preserve existing signatures when both options follow the engine.
            if (tuning.ConversationSlots >= 0 || tuning.ConversationMinFreeMib >= 0)
                raw += "|" + tuning.ConversationSlots.ToString(CultureInfo.InvariantCulture) +
                    "|" + tuning.ConversationMinFreeMib.ToString(CultureInfo.InvariantCulture);
            // Preserve existing Quality/Balanced signatures when speed acceleration is off.
            double relaxed = NormalizeRelaxedDrafting(tuning.RelaxedDrafting);
            string prior = NormalizeRoutePrior(tuning.RoutePrior);
            string skip = NormalizeRouteTailSkip(tuning.ModelInfo, tuning.RouteTailSkip);
            if (relaxed > 0 || prior.Length > 0 || skip.Length > 0)
                raw += "|sa:" + relaxed.ToString("0.##", CultureInfo.InvariantCulture) +
                    "|" + prior + "|" + skip;
            return HashScope(raw);
        }

        private static void MigrateLegacyKvResident(string root, BasaltModelInfo info,
            string alias, bool auto, int tokens)
        {
            string scope = KvResidentScope(root, info, alias);
            try
            {
                LauncherStorage.UpdateValues(LauncherStorage.PrefsWritePath,
                    new[]
                    {
                        new KeyValuePair<string, string>("kv_resident_mode_" + scope,
                            auto ? "auto" : "fixed"),
                        new KeyValuePair<string, string>(
                            "kv_resident_fixed_tokens_" + scope,
                            (auto ? -1 : Math.Max(0, tokens)).ToString(
                                CultureInfo.InvariantCulture))
                    });
            }
            catch
            {
                // Reading the old value still works for this session; the next
                // explicit save writes the alias-scoped key.
            }
        }

        private static bool CanAdoptLegacyKvResident(string root, BasaltModelInfo info,
            string alias)
        {
            string target = info != null && !string.IsNullOrWhiteSpace(info.Path)
                ? Path.GetFullPath(info.Path) : "";
            if (target.Length == 0) return false;
            var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in SetupWizardForm.ContextConfigs)
            {
                string path = Path.Combine(root, name);
                if (!File.Exists(path)) continue;
                try
                {
                    var doc = LauncherConfig.Read(path);
                    var models = doc["models"] as IList;
                    if (models == null) continue;
                    foreach (object item in models)
                    {
                        var entry = item as Dictionary<string, object>;
                        if (entry == null) continue;
                        object configured;
                        if (!entry.TryGetValue("model", out configured)) continue;
                        string full = Path.GetFullPath(Path.Combine(root,
                            Convert.ToString(configured).Replace('/', '\\')));
                        if (!string.Equals(full, target, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        aliases.Add(ModelIdentity.AliasOf(entry, root));
                    }
                }
                catch
                {
                    // A malformed preset cannot prove ownership of the old key.
                }
            }
            if (aliases.Count == 0)
            {
                // No preset can prove that the old path-level value belongs to
                // this alias; leave it unread rather than guess.
                return false;
            }
            if (aliases.Count > 1)
            {
                return false;
            }
            foreach (string found in aliases)
            {
                if (!string.Equals(found, EffectiveAlias(root, info, alias),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool CanAdoptLegacyGlobalKvResident(string root, BasaltModelInfo info,
            string alias)
        {
            // The old global mode has no model identity. Adopt it only when the
            // presets contain exactly one model under exactly one alias.
            string target = info != null && !string.IsNullOrWhiteSpace(info.Path)
                ? Path.GetFullPath(info.Path) : "";
            if (target.Length == 0) return false;
            var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var models = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in SetupWizardForm.ContextConfigs)
            {
                string path = Path.Combine(root, name);
                if (!File.Exists(path)) continue;
                try
                {
                    var doc = LauncherConfig.Read(path);
                    var list = doc["models"] as IList;
                    if (list == null) continue;
                    foreach (object item in list)
                    {
                        var entry = item as Dictionary<string, object>;
                        if (entry == null) continue;
                        object configured;
                        if (!entry.TryGetValue("model", out configured)) continue;
                        string full = Path.GetFullPath(Path.Combine(root,
                            Convert.ToString(configured).Replace('/', '\\')));
                        models.Add(full);
                        aliases.Add(ModelIdentity.AliasOf(entry, root));
                    }
                }
                catch
                {
                    return false;
                }
            }
            return models.Count == 1 && aliases.Count == 1 &&
                models.Contains(target) &&
                aliases.Contains(EffectiveAlias(root, info, alias));
        }

        private static void ApplySavedKvResident(EngineTuning tuning, string root)
        {
            if (tuning == null)
            {
                return;
            }
            bool auto;
            int tokens;
            if (!ReadSavedKvResident(root, tuning.ModelInfo, tuning.ModelAlias,
                    out auto, out tokens))
            {
                return;
            }
            tuning.KvResidentAuto = auto;
            tuning.KvResidentTokens = auto ? -1 : Math.Max(0, tokens);
            if (!auto && tuning.KvResidentTokens > 0 &&
                tuning.MinKvResidentTokens > 0 &&
                tuning.KvResidentTokens < tuning.MinKvResidentTokens)
            {
                tuning.KvResidentTokens = tuning.MinKvResidentTokens;
            }
            // This is the user's fixed upper bound, not the value written to a
            // particular capped preset. Keep it even when it is longer than the
            // selected preset's context; Save applies the per-preset cap.
        }

        public int ResolveKvResidentTokens(string kv)
        {
            if (KvResidentAuto)
            {
                return GpuMemory.RecommendKvResidentTokens(kv, ModelInfo);
            }
            return Math.Max(0, KvResidentTokens);
        }

        public static EngineTuning Load(string root, string modelPath = null)
        {
            return Load(root, modelPath, null);
        }

        public static EngineTuning Load(string root, string modelPath, string alias)
        {
            string path = FindConfigForModel(root, modelPath, alias);
            EngineTuning tuning = LoadFromPath(root, modelPath, alias, path, true);
            return tuning;
        }

        /// <summary>
        /// Reads the installation-source record channel without hashing the exe.
        /// Only community roots get conservative Spec limits and identity-aware
        /// cache scopes; official paths stay byte-for-byte compatible.
        /// </summary>
        internal static EngineChannelKind RootCommunityKind(string root)
        {
            try
            {
                EngineChannelSnapshot snapshot = EngineChannelDetector.Detect(root, false);
                return snapshot.State == EngineChannelState.Confirmed && snapshot.IsCommunity
                    ? snapshot.Kind : EngineChannelKind.Unknown;
            }
            catch
            {
                return EngineChannelKind.Unknown;
            }
        }

        internal static string EngineRootIdentitySuffix(string root)
        {
            if (RootCommunityKind(root) == EngineChannelKind.Unknown) return "";
            try
            {
                string exe = RuntimeLayout.Engine(root);
                if (!File.Exists(exe)) return "";
                string sha = EngineFileIdentity.HashFile(exe);
                if (string.IsNullOrWhiteSpace(sha)) return "";
                return "|" + sha.ToLowerInvariant();
            }
            catch
            {
                return "";
            }
        }

        internal static EngineTuning LoadForLaunchEvidence(string root, string modelPath,
            string alias, string path)
        {
            return LoadFromPath(root, modelPath, alias, path, false);
        }

        private static EngineTuning LoadFromPath(string root, string modelPath, string alias,
            string path, bool applySavedKvResident)
        {
            var tuning = new EngineTuning();
            tuning.ModelAlias = alias;
            if (path == null)
            {
                // No preset for this model yet. Use its own capabilities and
                // defaults without creating or replacing any config: the
                // dialog may still be cancelled.
                var defaults = CreateDefaults(root, modelPath, alias);
                if (applySavedKvResident) ApplySavedKvResident(defaults, root);
                return defaults;
            }
            var doc = LauncherConfig.Read(path);
            var engine = LauncherConfig.Section(doc, "engine");
            IList modelList = doc["models"] as IList;
            var model = SelectModel(root, modelList, modelPath, alias);
            if (model == null)
            {
                var defaults = CreateDefaults(root, modelPath, alias);
                if (applySavedKvResident) ApplySavedKvResident(defaults, root);
                return defaults;
            }
            BasaltModelInfo modelInfo = BasaltModelInspector.Inspect(
                string.IsNullOrWhiteSpace(modelPath)
                    ? ResolveModel(root, Convert.ToString(model["model"]))
                    : ResolveModel(root, modelPath));
            if (string.IsNullOrWhiteSpace(tuning.ModelAlias))
            {
                tuning.ModelAlias = ModelIdentity.AliasOf(model, root);
            }
            tuning.ModelAlias = EffectiveAlias(root, modelInfo, tuning.ModelAlias);
            tuning.ModelInfo = modelInfo;
            tuning.MaxRunningLimit = BasaltModelInspector.MaxRunning(modelInfo);
            tuning.DefaultSpecValue = BasaltModelInspector.DefaultSpec(modelInfo);
            tuning.DefaultSuffixValue = BasaltModelInspector.DefaultSuffix(modelInfo);
            tuning.DefaultVramReserveMib = BasaltModelInspector.DefaultVramReserve(modelInfo);
            tuning.MinKvResidentTokens = BasaltModelInspector.MinKvResident(modelInfo);
            tuning.SupportsPrefillCpuShare = BasaltModelInspector.SupportsPrefillCpuShare(modelInfo);
            tuning.SupportsDrafterChoice = BasaltModelInspector.SupportsDrafterChoice(modelInfo);
            tuning.SupportsDraftExperts = BasaltModelInspector.SupportsDraftExperts(modelInfo);
            tuning.DefaultDraftExperts = BasaltModelInspector.DefaultDraftExperts(modelInfo);
            tuning.DraftExperts = tuning.DefaultDraftExperts;
            tuning.SupportsMtpMaxT = BasaltModelInspector.SupportsMtpMaxT(modelInfo);
            tuning.SupportsMtpWindow = BasaltModelInspector.SupportsMtpWindow(modelInfo);
            tuning.MtpWindow = 32768;
            tuning.SupportsExpertCache = BasaltModelInspector.SupportsExpertResidency(modelInfo);
            tuning.SupportsPleIo = BasaltModelInspector.SupportsPleIo(modelInfo);
            tuning.SupportsPleInflight = BasaltModelInspector.SupportsPleInflight(modelInfo);
            tuning.SupportsConversationCache = modelInfo != null && modelInfo.Valid;
            tuning.SupportsRelaxedDrafting = SupportsRelaxedDraftingFlag(modelInfo, root);
            tuning.SupportsLossyRouting = SupportsLossyRoutingFlags(modelInfo, root);
            var effective = new Dictionary<string, object>(engine);
            foreach (var pair in model) effective[pair.Key] = pair.Value;
            bool muse = IsMuse(modelInfo);
            if (muse) applySavedKvResident = false;
            bool savedAuto = false;
            int savedTokens = 0;
            bool hasSavedMode = applySavedKvResident && ReadSavedKvResident(root, modelInfo,
                tuning.ModelAlias, out savedAuto, out savedTokens);
            string residentMode = hasSavedMode
                ? (savedAuto ? "auto" : "fixed")
                : "";
            if (!hasSavedMode && applySavedKvResident)
            {
                // Global mode is the pre-scope format. It has no model or alias
                // identity, so adopt it only while the presets contain exactly
                // one model under one alias. Otherwise a second alias would
                // inherit the first alias's choice.
                string legacyGlobal = LauncherStorage.ReadValue(
                    LauncherStorage.PrefsReadPath, "kv_resident_mode").Trim();
                if (legacyGlobal.Length > 0 &&
                    CanAdoptLegacyGlobalKvResident(root, modelInfo, tuning.ModelAlias))
                {
                    residentMode = legacyGlobal;
                }
            }
            object residentValue;
            bool hasResident = effective.TryGetValue("kv-resident", out residentValue);
            if (muse)
            {
                tuning.MuseKvResident = NormalizeMuseResident(residentValue);
                tuning.KvResidentAuto = false;
                tuning.KvResidentTokens = 0;
            }
            else if (string.Equals(residentMode, "auto", StringComparison.OrdinalIgnoreCase))
            {
                tuning.KvResidentAuto = true;
                tuning.KvResidentTokens = -1;
            }
            else if (string.Equals(residentMode, "fixed", StringComparison.OrdinalIgnoreCase))
            {
                tuning.KvResidentAuto = false;
                if (hasSavedMode)
                {
                    // The scoped value is the user's selected maximum. Do not
                    // replace it with the default preset's already-capped one.
                    tuning.KvResidentTokens = Math.Max(0, savedTokens);
                }
                else
                {
                    // Older builds only recorded the mode. Recover the
                    // largest value written across this model's presets so a
                    // previously saved 1M choice is not read back as 512K.
                    int inferred = InferResidentTokens(root, modelPath, alias);
                    if (inferred > 0)
                    {
                        tuning.KvResidentTokens = inferred;
                    }
                    else if (hasResident)
                    {
                        tuning.KvResidentTokens = ReadInt(effective, "kv-resident",
                            0, 0, int.MaxValue);
                    }
                    else
                    {
                        tuning.KvResidentTokens = 0;
                    }
                }
            }
            else
            {
                // No saved mode: leave the config exactly as the engine would
                // read it. A missing kv-resident means the engine default, 0.
                tuning.KvResidentAuto = false;
                tuning.KvResidentTokens = hasResident
                    ? ReadInt(effective, "kv-resident", 0, 0, int.MaxValue) : 0;
            }
            if (tuning.KvResidentTokens > 0 && tuning.MinKvResidentTokens > 0 &&
                tuning.KvResidentTokens < tuning.MinKvResidentTokens)
            {
                tuning.KvResidentTokens = tuning.MinKvResidentTokens;
            }
            if (!hasSavedMode && tuning.KvResidentTokens > 0 && modelInfo != null &&
                modelInfo.ContextLength > 0 &&
                tuning.KvResidentTokens > modelInfo.ContextLength)
            {
                // Only a value inferred from an existing preset is capped here;
                // the explicit fixed preference remains the user's ceiling and
                // is capped separately for each preset when saved.
                tuning.KvResidentTokens = (int)Math.Min(int.MaxValue,
                    modelInfo.ContextLength);
            }
            object value;
            if (effective.TryGetValue("kv", out value))
            {
                tuning.Kv = Convert.ToString(value);
            }
            else
            {
                string configuredModelPath = ResolveModel(root,
                    Convert.ToString(((IDictionary)model)["model"]));
                string fallback = BasaltModelInspector.DefaultKv(
                    BasaltModelInspector.Inspect(configuredModelPath));
                if (!string.IsNullOrWhiteSpace(fallback)) tuning.Kv = fallback;
            }
            string[] supportedKv = BasaltModelInspector.SupportedKvValues(modelInfo);
            if (string.IsNullOrWhiteSpace(tuning.Kv) ||
                Array.FindIndex(supportedKv, x => string.Equals(x, tuning.Kv,
                    StringComparison.OrdinalIgnoreCase)) < 0)
            {
                string fallback = BasaltModelInspector.DefaultKv(modelInfo);
                tuning.Kv = !string.IsNullOrWhiteSpace(fallback) &&
                    Array.FindIndex(supportedKv, x => string.Equals(x, fallback,
                        StringComparison.OrdinalIgnoreCase)) >= 0
                    ? fallback
                    : supportedKv[0];
            }
            if (effective.TryGetValue("prefill", out value) &&
                BasaltModelInspector.SupportsPrefill(modelInfo))
            {
                tuning.Prefill = Convert.ToString(value);
            }
            if (effective.TryGetValue("vram-reserve-mib", out value))
            {
                tuning.VramReserveMib = Convert.ToInt32(value);
            }
            else
            {
                tuning.VramReserveMib = tuning.DefaultVramReserveMib;
            }
            if (effective.TryGetValue("ram-reserve-mib", out value)) tuning.RamReserveMib = Convert.ToInt32(value);
            else tuning.RamReserveMib = BasaltModelInspector.DefaultRamReserve(modelInfo);
            if (effective.TryGetValue("spec", out value) && modelInfo != null && modelInfo.HasDrafter)
            {
                tuning.Spec = Convert.ToInt32(value);
            }
            else
            {
                // No explicit spec means the engine chooses its own drafter
                // plan. Keep this distinct from an explicit user "off" (0).
                tuning.Spec = modelInfo != null && modelInfo.HasDrafter ? -1 : tuning.DefaultSpecValue;
            }
            int maxSpec = BasaltModelInspector.MaxSpec(modelInfo);
            if (tuning.Spec >= 0)
            {
                tuning.Spec = maxSpec > 0 ? Math.Max(0, Math.Min(maxSpec, tuning.Spec)) : 0;
            }
            if (effective.TryGetValue("suffix-draft", out value) &&
                BasaltModelInspector.SupportsSuffixDraft(modelInfo))
            {
                tuning.SuffixDraft = Convert.ToInt32(value);
            }
            else
            {
                tuning.SuffixDraft = tuning.DefaultSuffixValue;
            }
            if (tuning.Spec < 0)
            {
                // Following the engine means not sending a suffix override.
                tuning.SuffixDraft = 0;
            }
            if (tuning.SupportsDrafterChoice && effective.TryGetValue("drafter", out value))
            {
                string drafter = Convert.ToString(value);
                if (IsDrafterChoice(drafter)) tuning.Drafter = drafter;
            }
            if (tuning.SupportsDraftExperts &&
                effective.TryGetValue("draft-experts", out value))
            {
                int experts;
                if (int.TryParse(Convert.ToString(value), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out experts) &&
                    IsDraftExpertsChoice(experts))
                {
                    tuning.DraftExperts = experts;
                }
            }
            if (tuning.SupportsMtpMaxT &&
                effective.TryGetValue("mtp-max-t", out value))
            {
                int maxT;
                if (int.TryParse(Convert.ToString(value), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out maxT))
                {
                    tuning.MtpMaxT = Math.Max(0, Math.Min(BasaltModelInspector.MaxMtpWindowTokens(modelInfo), maxT));
                }
            }
            if (tuning.SupportsMtpWindow &&
                effective.TryGetValue("mtp-window", out value))
            {
                int window;
                if (int.TryParse(Convert.ToString(value), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out window) && window >= 0)
                {
                    tuning.MtpWindow = Math.Min(1048576, window);
                }
            }
            if (tuning.SupportsExpertCache)
            {
                object expertResidentValue;
                bool hasExpertResident = effective.TryGetValue("resident-experts",
                    out expertResidentValue);
                object cpuValue;
                bool residentCpu = effective.TryGetValue("resident-cpu-experts", out cpuValue) &&
                    ReadBool(cpuValue, false);
                object mmapValue;
                bool mmap = effective.TryGetValue("mmap-experts", out mmapValue) &&
                    ReadBool(mmapValue, false);
                if (hasExpertResident)
                {
                    // An explicit true is the strongest signal: a resident
                    // config may also carry mmap-experts=true because the
                    // resident mode itself maps the file first.
                    tuning.ResidentExperts = ReadBool(expertResidentValue, true);
                }
                else if (residentCpu)
                {
                    tuning.ResidentExperts = true;
                }
                else
                {
                    // Missing resident-experts is the engine default only when
                    // no explicit file-mapping opt-out is present.
                    tuning.ResidentExperts = !mmap;
                }
                tuning.AdaptSwaps = ReadInt(effective, "adapt-swaps", 96, 0, 4096);
                tuning.ResidentBudgetGib = ReadInt(effective, "resident-budget-gib", 0, 0, 1024);
            }
            else
            {
                tuning.ResidentExperts = false;
                tuning.AdaptSwaps = 0;
                tuning.ResidentBudgetGib = 0;
            }
            if (tuning.SupportsPleIo)
            {
                tuning.PleIo = "direct";
                if (effective.TryGetValue("ple-io", out value))
                {
                    string text = Convert.ToString(value).Trim().ToLowerInvariant();
                    if (text == "ram") tuning.PleIo = "ram";
                    else if (text == "direct") tuning.PleIo = "direct";
                }
            }
            else
            {
                tuning.PleIo = "direct";
            }
            tuning.PleInflight = tuning.SupportsPleInflight
                ? ReadInt(effective, "ple-inflight", 256, 1, 4096)
                : 0;
            tuning.PoolWorkers = ReadInt(effective, "pool-workers", -1, -1, int.MaxValue);
            tuning.ConversationSlots = ReadInt(effective, "conversation-cache-slots", -1, -1, int.MaxValue);
            tuning.ConversationMinFreeMib = ReadInt(effective, "conversation-cache-min-free-mib", -1, -1, int.MaxValue);
            tuning.ConversationCacheMib = tuning.SupportsConversationCache
                ? ReadInt(effective, "conversation-cache-mib", 0, 0, 1048576)
                : 0;
            tuning.ConversationCacheDiskMib = tuning.SupportsConversationCache
                ? ReadInt(effective, "conversation-cache-disk-mib", 0, 0, 1048576)
                : 0;
            if (BasaltModelInspector.SupportsRelaxedDrafting(modelInfo) &&
                effective.TryGetValue("relaxed-drafting", out value))
            {
                double relaxed;
                tuning.RelaxedDrafting = TryParseRelaxedDrafting(value, out relaxed)
                    ? NormalizeRelaxedDrafting(relaxed) : 0;
            }
            else
            {
                tuning.RelaxedDrafting = 0;
            }
            if (BasaltModelInspector.SupportsLossyRouting(modelInfo) &&
                effective.TryGetValue("route-prior", out value))
            {
                tuning.RoutePrior = NormalizeRoutePrior(FormatRoutingRaw(value));
            }
            else
            {
                tuning.RoutePrior = "";
            }
            if (BasaltModelInspector.SupportsLossyRouting(modelInfo) &&
                effective.TryGetValue("route-tail-skip", out value))
            {
                tuning.RouteTailSkip = NormalizeRouteTailSkip(modelInfo, FormatRoutingRaw(value));
            }
            else
            {
                tuning.RouteTailSkip = "";
            }
            if (model.TryGetValue("max-running", out value))
            {
                int maxRunning;
                if (int.TryParse(Convert.ToString(value), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out maxRunning))
                {
                    tuning.MaxRunning = Math.Max(1, Math.Min(tuning.MaxRunningLimit, maxRunning));
                }
            }
            if (effective.TryGetValue("prefill-cpu-share", out value) &&
                tuning.SupportsPrefillCpuShare)
            {
                double share;
                if (double.TryParse(Convert.ToString(value), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out share))
                {
                    // The engine uses 0..1. Older hand-written configs may use
                    // a percentage; accepting both avoids turning 0.6 into 60.
                    double percent = share <= 1.0001 ? share * 100.0 : share;
                    tuning.PrefillCpuSharePercent = Math.Max(0,
                        Math.Min(100, (int)Math.Round(percent)));
                }
            }
            else if (tuning.SupportsPrefillCpuShare)
            {
                // The engine's own default: CPU computes 60% of the streamed
                // prompt experts. A missing field must not silently mean 0.
                tuning.PrefillCpuSharePercent = 60;
            }
            else
            {
                tuning.PrefillCpuSharePercent = 0;
            }
            return tuning;
        }

        private static string NormalizePrefillValue(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "auto";
            }
            string text = value.Trim();
            if (string.Equals(text, "auto", StringComparison.OrdinalIgnoreCase))
            {
                return "auto";
            }
            if (text.StartsWith("auto:", StringComparison.OrdinalIgnoreCase))
            {
                int ceiling;
                if (int.TryParse(text.Substring(5).Trim(), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out ceiling) && ceiling > 0)
                {
                    return "auto:" + ceiling.ToString(CultureInfo.InvariantCulture);
                }
            }
            int fixedValue;
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out fixedValue) && fixedValue > 0)
            {
                return fixedValue.ToString(CultureInfo.InvariantCulture);
            }
            return "auto";
        }

        private static int ReadInt(Dictionary<string, object> values, string key,
            int fallback, int minimum, int maximum)
        {
            object value;
            if (values == null || !values.TryGetValue(key, out value))
            {
                return fallback;
            }
            int parsed;
            if (!int.TryParse(Convert.ToString(value), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out parsed))
            {
                return fallback;
            }
            return Math.Max(minimum, Math.Min(maximum, parsed));
        }

        private static bool ReadBool(object value, bool fallback)
        {            if (value == null)
            {
                return fallback;
            }
            string text = Convert.ToString(value).Trim();
            bool parsed;
            if (bool.TryParse(text, out parsed))
            {
                return parsed;
            }
            if (text == "1" ||
                string.Equals(text, "yes", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "on", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (text == "0" ||
                string.Equals(text, "no", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "off", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return fallback;
        }

        public static EngineTuning CreateDefaults(string root, string modelPath = null)
        {
            return CreateDefaults(root, modelPath, null);
        }

        public static EngineTuning CreateDefaults(string root, string modelPath, string alias)
        {
            var tuning = new EngineTuning();
            tuning.ModelAlias = alias;
            if (string.IsNullOrWhiteSpace(modelPath))
            {
                string path = FindConfig(root);
                if (path == null)
                {
                    return tuning;
                }
                var doc = LauncherConfig.Read(path);
                var models = (IList)doc["models"];
                if (models == null || models.Count == 0)
                {
                    return tuning;
                }
                var model = (Dictionary<string, object>)models[0];
                modelPath = ResolveModel(root, Convert.ToString(model["model"]));
                if (string.IsNullOrWhiteSpace(alias))
                {
                    tuning.ModelAlias = ModelIdentity.AliasOf(model, root);
                }
            }
            if (string.IsNullOrWhiteSpace(modelPath))
            {
                return tuning;
            }
            BasaltModelInfo info = BasaltModelInspector.Inspect(modelPath);
            tuning.ModelAlias = EffectiveAlias(root, info, tuning.ModelAlias);
            tuning.ModelInfo = info;
            tuning.MaxRunningLimit = BasaltModelInspector.MaxRunning(info);
            tuning.DefaultSpecValue = BasaltModelInspector.DefaultSpec(info);
            tuning.DefaultSuffixValue = BasaltModelInspector.DefaultSuffix(info);
            tuning.DefaultVramReserveMib = BasaltModelInspector.DefaultVramReserve(info);
            tuning.MinKvResidentTokens = BasaltModelInspector.MinKvResident(info);
            tuning.VramReserveMib = tuning.DefaultVramReserveMib;
            tuning.RamReserveMib = BasaltModelInspector.DefaultRamReserve(info);
            tuning.Spec = info != null && info.Valid && info.HasDrafter ? -1 : 0;
            tuning.SuffixDraft = tuning.Spec < 0 ? 0 : tuning.DefaultSuffixValue;
            tuning.SupportsDrafterChoice = BasaltModelInspector.SupportsDrafterChoice(info);
            tuning.SupportsDraftExperts = BasaltModelInspector.SupportsDraftExperts(info);
            tuning.DefaultDraftExperts = BasaltModelInspector.DefaultDraftExperts(info);
            tuning.DraftExperts = tuning.DefaultDraftExperts;
            tuning.SupportsMtpMaxT = BasaltModelInspector.SupportsMtpMaxT(info);
            tuning.SupportsMtpWindow = BasaltModelInspector.SupportsMtpWindow(info);
            tuning.Drafter = "";
            tuning.MtpMaxT = 0;
            tuning.MtpWindow = 32768;
            tuning.SupportsExpertCache = BasaltModelInspector.SupportsExpertResidency(info);
            tuning.ResidentExperts = tuning.SupportsExpertCache;
            tuning.AdaptSwaps = tuning.SupportsExpertCache ? 96 : 0;
            tuning.ResidentBudgetGib = 0;
            tuning.SupportsPleIo = BasaltModelInspector.SupportsPleIo(info);
            tuning.PleIo = "direct";
            tuning.SupportsPleInflight = BasaltModelInspector.SupportsPleInflight(info);
            tuning.PleInflight = tuning.SupportsPleInflight ? 256 : 0;
            tuning.SupportsConversationCache = info != null && info.Valid;
            tuning.ConversationCacheMib = 0;
            tuning.ConversationCacheDiskMib = 0;
            tuning.SupportsRelaxedDrafting = SupportsRelaxedDraftingFlag(info, root);
            tuning.SupportsLossyRouting = SupportsLossyRoutingFlags(info, root);
            tuning.RelaxedDrafting = 0;
            tuning.RoutePrior = "";
            tuning.RouteTailSkip = "";
            if (info != null && info.Valid)
            {
                string kv = BasaltModelInspector.DefaultKv(info);
                string[] supportedKv = BasaltModelInspector.SupportedKvValues(info);
                if (string.IsNullOrWhiteSpace(kv) ||
                    Array.FindIndex(supportedKv, x => string.Equals(x, kv,
                        StringComparison.OrdinalIgnoreCase)) < 0)
                {
                    kv = supportedKv[0];
                }
                tuning.Kv = kv;
                tuning.MaxRunning = 1;
                tuning.SupportsPrefillCpuShare = BasaltModelInspector.SupportsPrefillCpuShare(info);
                tuning.PrefillCpuSharePercent = tuning.SupportsPrefillCpuShare ? 60 : 0;
            }
            // Reset should return to the recommended adaptive KV window, not
            // disable streaming and force every KV page into VRAM.
            tuning.KvResidentAuto = true;
            tuning.KvResidentTokens = -1;
            return tuning;
        }

        internal static bool PresetMatchesAutoProfile(string root, string preset,
            string modelPath, string alias, BasaltModelInfo info, EngineTuning expected,
            long contextCap)
        {
            if (expected == null || info == null || !info.Valid) return false;
            string path = ResolvePresetPath(root, preset);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            try
            {
                // A model row missing from the target preset has no manually
                // edited values to protect: DocumentForLaunch creates a fresh
                // entry and may apply the auto plan there.
                var doc = LauncherConfig.Read(path);
                IList models = doc.ContainsKey("models") ? doc["models"] as IList : null;
                if (ModelIdentity.Find(models, root, Path.GetFullPath(modelPath), alias) == null)
                {
                    return true;
                }
                EngineTuning actual = LoadFromPath(root, modelPath, alias, path, false);
                int expectedResident = 0;
                bool canResident = BasaltModelInspector.CanUseKvResident(info, expected.Kv);
                if (canResident)
                {
                    expectedResident = expected.KvResidentAuto
                        ? expected.ResolveKvResidentTokens(expected.Kv)
                        : Math.Max(0, expected.KvResidentTokens);
                    int minimumResident = BasaltModelInspector.MinKvResident(info);
                    if (expectedResident > 0 && minimumResident > 0)
                        expectedResident = Math.Max(expectedResident, minimumResident);
                    if (expectedResident > 0 && contextCap > 0)
                        expectedResident = (int)Math.Min((long)expectedResident, contextCap);
                    if (expectedResident > 0 && minimumResident > 0 &&
                        expectedResident < minimumResident)
                        expectedResident = 0;
                }
                if (expectedResident <= 0) expectedResident = 0;
                if (actual.KvResidentTokens != expectedResident)
                {
                    return false;
                }
                EngineTuning normalizedExpected = expected.Copy();
                EngineTuning normalizedActual = actual.Copy();
                normalizedActual.KvResidentAuto = expected.KvResidentAuto;
                if (expected.KvResidentAuto)
                {
                    normalizedExpected.KvResidentTokens = -1;
                    normalizedActual.KvResidentTokens = -1;
                }
                else
                {
                    normalizedExpected.KvResidentTokens = expectedResident;
                    normalizedActual.KvResidentTokens = expectedResident;
                }
                return normalizedActual.SameAutoTunedSettings(normalizedExpected);
            }
            catch
            {
                return false;
            }
        }

        private static string ResolvePresetPath(string root, string preset)
        {
            string name = (preset ?? "").Trim();
            if (name.Length == 0) return null;
            try
            {
                return Path.GetFullPath(Path.IsPathRooted(name)
                    ? name : Path.Combine(root ?? "", name));
            }
            catch
            {
                return null;
            }
        }

        internal static bool IsMuse(BasaltModelInfo info)
        {
            return info != null && info.Valid && string.Equals((info.Architecture ?? "").Trim(),
                "museglimmer", StringComparison.OrdinalIgnoreCase);
        }

        internal static string NormalizeMuseResident(object raw)
        {
            string value = (raw as string ?? "").Trim().ToLowerInvariant();
            return value == "host" || value == "auto" ? value : "";
        }

        internal static bool SupportsMuseResident(string root)
        {
            // Older engines advertise the same flag with a numeric argument only.
            string help = EngineCapabilities.ReadHelpText(root) ?? "";
            return Regex.IsMatch(help, @"(?im)(?<!\S)--kv-resident(?=[\s=:])(?:(?![ \t]--)[^\r\n]|\r?\n[ \t]+(?![ \t-]))*?\bhost\b") &&
                Regex.IsMatch(help, @"(?im)(?<!\S)--kv-resident(?=[\s=:])(?:(?![ \t]--)[^\r\n]|\r?\n[ \t]+(?![ \t-]))*?\bauto\b");
        }

        internal static bool SupportsPoolWorkers(BasaltModelInfo info, string root)
        {
            return BasaltModelInspector.IsKnownArchitecture(info) && info.HasExperts &&
                EngineCapabilities.SupportsFlag(root, "pool-workers");
        }

        public int Save(string root)
        {
            return Save(root, null, ModelAlias);
        }

        public int Save(string root, string modelPath)
        {
            return Save(root, modelPath, null);
        }

        public int Save(string root, string modelPath, string alias)
        {
            return SaveCore(root, modelPath, alias);
        }

        private object ResolvePrefillObject()
        {
            string prefillText = NormalizePrefillValue(Prefill);
            int prefillValue;
            return prefillText.StartsWith("auto", StringComparison.OrdinalIgnoreCase)
                ? (object)prefillText
                : int.TryParse(prefillText, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out prefillValue)
                    ? (object)prefillValue
                    : "auto";
        }

        internal string ApplyToPresetText(string root, string configName, string jsonText,
            string modelPath, string alias)
        {
            if (string.IsNullOrWhiteSpace(jsonText)) return jsonText;
            var doc = LauncherConfig.Parse(jsonText, configName);
            string targetPath = string.IsNullOrWhiteSpace(modelPath)
                ? null
                : Path.GetFullPath(modelPath);
            if (!ApplyToDocument(root, configName, doc, targetPath, alias,
                    ResolvePrefillObject(), Kv))
            {
                return jsonText;
            }
            return LauncherConfig.Serialize(doc);
        }

        private int SaveCore(string root, string modelPath, string alias)
        {
            object prefill = ResolvePrefillObject();
            string precision = Kv;
            var previous = new Dictionary<string, string>();
            var pending = new Dictionary<string, string>();
            string targetPath = string.IsNullOrWhiteSpace(modelPath)
                ? null
                : Path.GetFullPath(modelPath);

            foreach (string name in SetupWizardForm.ContextConfigs)
            {
                string path = Path.Combine(root, name);
                if (!File.Exists(path)) continue;
                var doc = LauncherConfig.Read(path);
                if (!ApplyToDocument(root, name, doc, targetPath, alias, prefill, precision))
                {
                    continue;
                }
                pending[path] = LauncherConfig.Serialize(doc);
                previous[path] = File.ReadAllText(path);
            }

            var written = new List<string>();
            try
            {
                foreach (var pair in pending)
                {
                    // Include the file before writing: a failed WriteAllText
                    // may already have truncated it, and that file needs the
                    // same byte-for-byte rollback as the earlier ones.
                    written.Add(pair.Key);
                    LauncherConfig.Write(pair.Key, pair.Value);
                }
            }
            catch
            {
                foreach (string path in written) LauncherConfig.Write(path, previous[path]);
                throw;
            }
            if (written.Count > 0)
            {
                try
                {
                    if (ModelInfo != null && ModelInfo.Valid && !IsMuse(ModelInfo))
                    {
                        SaveKvResidentSelection(root, ModelInfo,
                            EffectiveAlias(root, ModelInfo, ModelAlias),
                            KvResidentAuto, KvResidentTokens);
                    }
                    else if (ModelInfo == null || !ModelInfo.Valid)
                    {
                        SaveKvResidentMode(KvResidentAuto);
                    }
                }
                catch
                {
                    // Preferences and presets are two stores. If the scoped
                    // preference cannot be written, put the presets back so a
                    // failed save does not leave half of the change active.
                    foreach (string path in written) LauncherConfig.Write(path, previous[path]);
                    throw;
                }
            }
            return written.Count;
        }

        private bool ApplyToDocument(string root, string configName, Dictionary<string, object> doc,
            string targetPath, string alias, object prefill, string precision)
        {
            var models = doc["models"] as IList;
            if (models == null || models.Count == 0) return false;
            var selected = targetPath == null
                ? (models.Count == 1 ? models[0] as Dictionary<string, object> : null)
                : ModelIdentity.Find(models, root, targetPath, alias);
            if (selected == null)
            {
                // This preset has no entry for the selected model. Skip it
                // instead of falling back to the first, unrelated model.
                return false;
            }

            string entryModelPath = ResolveModel(root, Convert.ToString(selected["model"]));
            BasaltModelInfo info = BasaltModelInspector.Inspect(entryModelPath);
            bool known = BasaltModelInspector.IsKnownArchitecture(info);
            var engine = LauncherConfig.Section(doc, "engine");
            var target = new TuningTarget(engine, selected, models);

            target.Set("vram-reserve-mib", VramReserveMib);
            target.Set("ram-reserve-mib", RamReserveMib);
            target.SetOptional("conversation-cache-mib", ConversationCacheMib);
            target.SetOptional("conversation-cache-disk-mib", ConversationCacheDiskMib);
            if (SupportsPoolWorkers(info, root))
                target.Set("pool-workers", PoolWorkers > 0 ? (object)PoolWorkers : null);
            if (info != null && info.Valid && EngineCapabilities.SupportsFlag(root, "conversation-cache-slots"))
                target.Set("conversation-cache-slots", ConversationSlots >= 0 ? (object)ConversationSlots : null);
            if (info != null && info.Valid && EngineCapabilities.SupportsFlag(root, "conversation-cache-min-free-mib"))
                target.Set("conversation-cache-min-free-mib", ConversationMinFreeMib >= 0 ? (object)ConversationMinFreeMib : null);

            string modelKv = precision;
            if (known && !BasaltModelInspector.SupportsKv(info, modelKv))
            {
                modelKv = BasaltModelInspector.DefaultKv(info);
            }
            bool prefillSupported = known && BasaltModelInspector.SupportsPrefill(info);
            if (known)
            {
                if (!info.HasExperts)
                {
                    target.Set("mmap-experts", null);
                    RemoveExpertCacheKeys(target);
                }
                if (!prefillSupported)
                {
                    target.Set("prefill", null);
                    target.Set("prefill-cpu-share", null);
                }
                if (!BasaltModelInspector.SupportsPleIo(info))
                {
                    target.Set("ple-io", null);
                    target.Set("ple-inflight", null);
                }
            }
            if (known && string.IsNullOrWhiteSpace(BasaltModelInspector.DefaultKv(info)))
            {
                // This dialect has no KV selector (GLM-5.3): remove it
                // rather than writing a value the engine will not use.
                target.SetEntryOnly("kv", null);
                modelKv = null;
            }
            else if (!string.IsNullOrWhiteSpace(modelKv))
            {
                // Keep the entry-level value authoritative; an old
                // top-level kv must not survive and mask it.
                target.SetEntryOnly("kv", modelKv);
            }

            if (info != null && info.Valid && info.HasDrafter)
            {
                int maxSpec = BasaltModelInspector.MaxSpec(info);
                int spec = Spec < 0 ? -1 :
                    (maxSpec > 0 ? Math.Max(0, Math.Min(maxSpec, Spec)) : 0);
                if (spec < 0)
                {
                    // Follow the engine: omit both keys instead of
                    // writing an explicit zero, which means "off".
                    target.Set("spec", null);
                    target.Set("suffix-draft", null);
                }
                else
                {
                    target.Set("spec", spec);
                    if (BasaltModelInspector.SupportsSuffixDraft(info))
                    {
                        target.Set("suffix-draft", Math.Max(0, SuffixDraft));
                    }
                    else
                    {
                        target.Set("suffix-draft", null);
                    }
                }
            }
            else
            {
                target.Set("spec", null);
                target.Set("suffix-draft", null);
            }

            if (known)
            {
                if (BasaltModelInspector.SupportsDrafterChoice(info) &&
                    !string.IsNullOrWhiteSpace(Drafter) &&
                    IsDrafterChoice(Drafter) &&
                    BasaltModelInspector.HasDrafter(info, Drafter))
                {
                    target.Set("drafter", Drafter.Trim().ToLowerInvariant());
                }
                else
                {
                    target.Set("drafter", null);
                }
                if (BasaltModelInspector.SupportsDraftExperts(info))
                {
                    int draftExperts = IsDraftExpertsChoice(DraftExperts)
                        ? DraftExperts
                        : BasaltModelInspector.DefaultDraftExperts(info);
                    target.Set("draft-experts", draftExperts);
                }
                else
                {
                    target.Set("draft-experts", null);
                }
                if (BasaltModelInspector.SupportsMtpMaxT(info))
                {
                    // 0 is a legal value ("follow --spec"), not "unset":
                    // keep the key so a later save does not erase it.
                    target.Set("mtp-max-t", Math.Max(0, Math.Min(BasaltModelInspector.MaxMtpWindowTokens(info), MtpMaxT)));
                }
                else
                {
                    target.Set("mtp-max-t", null);
                }
                if (BasaltModelInspector.SupportsMtpWindow(info))
                {
                    target.Set("mtp-window", Math.Max(0, Math.Min(1048576, MtpWindow)));
                }
                else
                {
                    target.Set("mtp-window", null);
                }
                if (BasaltModelInspector.SupportsExpertResidency(info))
                {
                    if (ResidentExperts)
                    {
                        target.Set("resident-experts", true);
                        target.Set("mmap-experts", null);
                        target.Set("adapt-swaps", Math.Max(0, Math.Min(4096, AdaptSwaps)));
                        if (ResidentBudgetGib > 0)
                        {
                            target.Set("resident-budget-gib",
                                Math.Max(0, Math.Min(1024, ResidentBudgetGib)));
                        }
                        else
                        {
                            target.Set("resident-budget-gib", null);
                        }
                    }
                    else
                    {
                        // resident-experts=false alone is parsed as "no
                        // flag"; mmap-experts is the explicit opt-out.
                        target.Set("resident-experts", false);
                        target.Set("mmap-experts", true);
                        target.Set("resident-cpu-experts", null);
                        target.Set("adapt-swaps", null);
                        target.Set("resident-budget-gib", null);
                    }
                }
                else
                {
                    RemoveExpertCacheKeys(target);
                }
                if (BasaltModelInspector.SupportsPleIo(info))
                {
                    target.Set("ple-io", string.Equals(PleIo, "ram",
                        StringComparison.OrdinalIgnoreCase) ? "ram" : "direct");
                    if (!string.Equals(PleIo, "ram", StringComparison.OrdinalIgnoreCase) &&
                        BasaltModelInspector.SupportsPleInflight(info))
                    {
                        target.Set("ple-inflight", Math.Max(1, Math.Min(4096, PleInflight)));
                    }
                    else
                    {
                        target.Set("ple-inflight", null);
                    }
                }
                else
                {
                    target.Set("ple-io", null);
                    target.Set("ple-inflight", null);
                }
                double relaxedDraft = NormalizeRelaxedDrafting(RelaxedDrafting);
                if (relaxedDraft > 0 && Spec != 0 && SupportsRelaxedDraftingFlag(info, root))
                {
                    target.Set("relaxed-drafting", relaxedDraft);
                }
                else
                {
                    target.Set("relaxed-drafting", null);
                }
                bool allowRouting = SupportsLossyRoutingFlags(info, root) &&
                    (!BasaltModelInspector.SupportsExpertResidency(info) || ResidentExperts);
                string routePrior = NormalizeRoutePrior(RoutePrior);
                if (allowRouting && routePrior.Length > 0)
                {
                    double priorVal;
                    target.Set("route-prior", routePrior == "auto"
                        ? (object)true
                        : double.TryParse(routePrior, NumberStyles.Float, CultureInfo.InvariantCulture, out priorVal)
                            ? (object)priorVal
                            : (object)null);
                }
                else
                {
                    target.Set("route-prior", null);
                }
                string routeSkip = NormalizeRouteTailSkip(info, RouteTailSkip);
                if (allowRouting && routeSkip.Length > 0)
                {
                    int skipVal;
                    target.Set("route-tail-skip", routeSkip == "auto"
                        ? (object)true
                        : int.TryParse(routeSkip, NumberStyles.Integer, CultureInfo.InvariantCulture, out skipVal)
                            ? (object)skipVal
                            : (object)null);
                }
                else
                {
                    target.Set("route-tail-skip", null);
                }
            }

            bool canResident = BasaltModelInspector.CanUseKvResident(info, modelKv);
            int resident = canResident ? ResolveKvResidentTokens(modelKv) : 0;
            int minimum = BasaltModelInspector.MinKvResident(info);
            if (resident > 0 && minimum > 0) resident = Math.Max(resident, minimum);
            long cap = ContextCap(configName, selected);
            if (resident > 0 && cap > 0)
            {
                resident = (int)Math.Min((long)resident, cap);
            }
            if (IsMuse(info))
            {
                string mode = NormalizeMuseResident(MuseKvResident);
                target.Set("kv-resident", mode.Length > 0 ? mode : null);
            }
            else if (canResident && resident > 0 && (minimum <= 0 || resident >= minimum))
            {
                target.Set("kv-resident", resident);
            }
            else
            {
                target.Set("kv-resident", null);
            }

            if (prefillSupported)
            {
                target.Set("prefill", prefill);
                if (BasaltModelInspector.SupportsPrefillCpuShare(info))
                {
                    object share = PrefillCpuSharePercent <= 0
                        ? (object)0
                        : Math.Round(PrefillCpuSharePercent / 100.0, 2);
                    target.Set("prefill-cpu-share", share);
                }
                else
                {
                    target.Set("prefill-cpu-share", null);
                }
            }
            else if (known)
            {
                target.Set("prefill", null);
                target.Set("prefill-cpu-share", null);
            }

            int limit = BasaltModelInspector.MaxRunning(info);
            if (limit <= 1)
            {
                target.Set("max-running", null);
            }
            else
            {
                target.Set("max-running", Math.Max(1, Math.Min(limit, MaxRunning)));
            }

            target.Verify();
            return true;
        }

        private static void RemoveExpertCacheKeys(TuningTarget target)
        {
            target.Set("mmap-experts", null);
            target.Set("resident-experts", null);
            target.Set("resident-cpu-experts", null);
            target.Set("adapt-swaps", null);
            target.Set("peer-adapt-swaps", null);
            target.Set("resident-budget-gib", null);
        }

        /// <summary>
        /// Applies one tuning value to one model entry. A single-model preset
        /// keeps the flat "engine" shape older builds wrote. A preset that
        /// holds several models gets an entry-level override, and removing a
        /// value pushes the inherited engine value down into the other entries
        /// first, so their effective settings stay byte-for-byte the same.
        /// </summary>
        private sealed class TuningTarget
        {
            internal readonly Dictionary<string, object> Engine;
            private readonly Dictionary<string, object> selected;
            private readonly List<Dictionary<string, object>> others =
                new List<Dictionary<string, object>>();
            private readonly List<string> touched = new List<string>();
            private readonly Dictionary<string, List<object>> before =
                new Dictionary<string, List<object>>(StringComparer.OrdinalIgnoreCase);

            internal bool IsMulti { get; private set; }

            internal TuningTarget(Dictionary<string, object> engine,
                Dictionary<string, object> selected, IList models)
            {
                Engine = engine;
                this.selected = selected;
                IsMulti = models != null && models.Count > 1;
                if (models != null)
                {
                    foreach (object item in models)
                    {
                        var entry = item as Dictionary<string, object>;
                        if (entry != null && !ReferenceEquals(entry, selected))
                        {
                            others.Add(entry);
                        }
                    }
                }
            }

            internal void Set(string key, object value)
            {
                Snapshot(key);
                if (!IsMulti)
                {
                    if (value == null)
                    {
                        Engine.Remove(key);
                        selected.Remove(key);
                    }
                    else
                    {
                        Engine[key] = value;
                        if (selected.ContainsKey(key))
                        {
                            selected[key] = value;
                        }
                    }
                    return;
                }
                if (value == null)
                {
                    object inherited;
                    if (Engine.TryGetValue(key, out inherited))
                    {
                        foreach (Dictionary<string, object> other in others)
                        {
                            if (!other.ContainsKey(key)) other[key] = inherited;
                        }
                        Engine.Remove(key);
                    }
                    selected.Remove(key);
                }
                else
                {
                    selected[key] = value;
                }
            }

            internal void SetOptional(string key, int value)
            {
                Set(key, value > 0 ? (object)value : null);
            }

            internal void SetEntryOnly(string key, object value)
            {
                Snapshot(key);
                object inherited;
                if (Engine.TryGetValue(key, out inherited))
                {
                    foreach (Dictionary<string, object> other in others)
                    {
                        if (!other.ContainsKey(key)) other[key] = inherited;
                    }
                    Engine.Remove(key);
                }
                if (value == null) selected.Remove(key);
                else selected[key] = value;
            }

            internal void Verify()
            {
                if (!IsMulti) return;
                foreach (string key in touched)
                {
                    List<object> snapshots = before[key];
                    for (int i = 0; i < others.Count && i < snapshots.Count; i++)
                    {
                        object current = Effective(others[i], key);
                        if (!SameValue(snapshots[i], current))
                        {
                            throw new InvalidOperationException(
                                "保存会改变其它模型的 " + key + "，已取消本次保存。");
                        }
                    }
                }
            }

            private void Snapshot(string key)
            {
                if (string.IsNullOrEmpty(key) || before.ContainsKey(key)) return;
                touched.Add(key);
                var values = new List<object>();
                foreach (Dictionary<string, object> other in others)
                {
                    values.Add(Effective(other, key));
                }
                before[key] = values;
            }

            private object Effective(Dictionary<string, object> entry, string key)
            {
                object value;
                if (entry.TryGetValue(key, out value)) return value;
                if (Engine.TryGetValue(key, out value)) return value;
                return null;
            }
        }

        private static bool SameValue(object left, object right)
        {
            if (left == null && right == null) return true;
            if (left == null || right == null) return false;
            return string.Equals(
                Convert.ToString(left, CultureInfo.InvariantCulture),
                Convert.ToString(right, CultureInfo.InvariantCulture),
                StringComparison.OrdinalIgnoreCase);
        }

        private static string ResolveModel(string root, string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return null;
            try
            {
                return Path.GetFullPath(Path.Combine(root, model));
            }
            catch
            {
                return model;
            }
        }

        private static long ContextCap(string configName, Dictionary<string, object> model)
        {
            object value;
            if (model != null && model.TryGetValue("max-context", out value))
            {
                long parsed;
                if (long.TryParse(Convert.ToString(value), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out parsed) && parsed > 0)
                {
                    return parsed;
                }
            }
            return SetupWizardForm.ContextTokensForConfig(configName);
        }

        private static int InferResidentTokens(string root, string modelPath, string alias)
        {
            int maximum = 0;
            if (string.IsNullOrWhiteSpace(root))
            {
                return maximum;
            }
            for (int i = 0; i < SetupWizardForm.ContextConfigs.Length; i++)
            {
                string path = Path.Combine(root, SetupWizardForm.ContextConfigs[i]);
                if (!File.Exists(path))
                {
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(modelPath) &&
                    !ConfigUsesModel(root, path, modelPath, alias))
                {
                    continue;
                }
                try
                {
                    var doc = LauncherConfig.Read(path);
                    var engine = LauncherConfig.Section(doc, "engine");
                    var model = SelectModel(root, doc["models"] as IList, modelPath, alias);
                    var effective = new Dictionary<string, object>(engine);
                    if (model != null)
                    {
                        foreach (var pair in model) effective[pair.Key] = pair.Value;
                    }
                    int value = ReadInt(effective, "kv-resident", 0, 0, int.MaxValue);
                    if (value > maximum) maximum = value;
                }
                catch
                {
                }
            }
            return maximum;
        }

        private static string FindConfigForModel(string root, string modelPath, string alias)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return null;
            }
            if (string.IsNullOrWhiteSpace(modelPath))
            {
                return FindConfig(root);
            }
            string preferred = Path.Combine(root, "basalt_config.json");
            if (File.Exists(preferred) && ConfigUsesModel(root, preferred, modelPath, alias))
            {
                return preferred;
            }
            for (int i = 0; i < SetupWizardForm.ContextConfigs.Length; i++)
            {
                string path = Path.Combine(root, SetupWizardForm.ContextConfigs[i]);
                if (File.Exists(path) && ConfigUsesModel(root, path, modelPath, alias))
                {
                    return path;
                }
            }
            string saved = SetupWizardForm.SavedPreset(root, modelPath, alias, SetupWizardForm.DefaultContextIndex);
            if (saved != null) return saved;
            for (int i = 0; i < SetupWizardForm.ContextConfigs.Length; i++)
            {
                saved = SetupWizardForm.SavedPreset(root, modelPath, alias, i);
                if (saved != null) return saved;
            }
            return null;
        }

        private static Dictionary<string, object> SelectModel(string root, IList models,
            string modelPath, string alias)
        {
            if (models == null || models.Count == 0)
            {
                return null;
            }
            if (string.IsNullOrWhiteSpace(modelPath))
            {
                return models[0] as Dictionary<string, object>;
            }
            var found = ModelIdentity.Find(models, root, modelPath, alias);
            // Without an alias, legacy configs without alias fields still
            // match by path. ModelIdentity handles the per-entry alias check.
            return found;
        }

        private static bool ConfigUsesModel(string root, string configPath, string modelPath,
            string alias)
        {
            try
            {
                var doc = LauncherConfig.Read(configPath);
                var models = doc["models"] as IList;
                if (models == null)
                {
                    return false;
                }
                return ModelIdentity.Find(models, root, modelPath, alias) != null;
            }
            catch
            {
            }
            return false;
        }

        private static string FindConfig(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return null;
            }
            string preferred = Path.Combine(root, "basalt_config.json");
            if (File.Exists(preferred))
            {
                return preferred;
            }
            for (int i = 0; i < SetupWizardForm.ContextConfigs.Length; i++)
            {
                string path = Path.Combine(root, SetupWizardForm.ContextConfigs[i]);
                if (File.Exists(path))
                {
                    return path;
                }
            }
            return null;
        }

    }

    internal sealed class EngineTuningForm : B3PageControl
    {
        private static readonly string[] KvOrder =
            { "int8", "fp16", "fp8", "nvfp4", "q4_0", "k8v4", "k8v5" };
        private static readonly int[] ResidentFixed =
            { 16384, 20480, 32768, 65536, 131072, 262144, 524288, 1048576 };
        private static readonly string[] PrefillBaseValues =
            { "auto", "auto:8192", "auto:16384", "auto:32768",
              "8192", "16384", "32768" };

        private readonly string root;
        private readonly string modelPath;
        private readonly string modelAlias;
        private readonly EngineTuning source;
        internal EngineTuning InitialValues { get; private set; }
        internal EngineTuning EditedValues { get; private set; }
        internal string StagedAutoProfile { get; private set; }
        internal EngineTuning StagedAutoProfileTuning { get; private set; }
        // Test seam only; production leaves this null and plans against live hardware.
        internal AutoTuningEnvironment TuningEnvironmentForTests;
        private string EvidenceModelPath
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(modelPath)) return modelPath;
                return modelInfo != null ? modelInfo.Path : null;
            }
        }
        private readonly BasaltModelInfo modelInfo;
        private readonly bool supportsSpec;
        private readonly bool supportsPrefill;
        private readonly bool supportsPrefillCpuShare;
        private readonly bool supportsAdvancedSpec;
        private readonly bool supportsExpertCache;
        private readonly bool supportsPleIo;
        private readonly bool supportsPleInflight;
        private readonly bool supportsConversationCache;
        private readonly bool supportsRelaxedDrafting;
        private readonly bool supportsLossyRouting;
        private readonly int maxRunningLimit;
        private readonly string[] kvLabels;
        private readonly string[] kvValues;
        private string[] prefillValues;
        private string[] residentLabels;
        private int[] residentValues;
        private string[] specLabels;
        private int[] specValues;
        private int[] suffixValues;
        private readonly SetupSelect kvSelect;
        private readonly SetupSelect residentSelect;
        private readonly Label residentDetailLabel;
        private readonly SetupInput vramInput;
        private readonly SetupInput ramInput;
        private readonly SetupSelect expertCacheSelect;
        private readonly SetupSelect specSelect;
        private readonly FlatButton autoButton;
        private readonly FlatButton advancedButton;
        private readonly CardPanel autoMenu;
        private readonly Label tuningTitleLabel;
        private readonly CardPanel memoryCard;
        private readonly CardPanel speedCard;
        private readonly Panel memoryHeaderDivider;
        private readonly Panel speedHeaderDivider;
        private readonly Label memoryHeaderTag;
        private readonly Label speedHeaderTag;
        private readonly FlatButton resetButton;
        private readonly FlatButton importButton;
        private readonly FlatButton exportButton;
        private readonly FlatButton cancelButton;
        private readonly FlatButton saveButton;
        private readonly Dictionary<Control, Rectangle> tuningBaseBounds =
            new Dictionary<Control, Rectangle>();
        private bool tuningLayoutBusy;
        private readonly FlatButton[] autoProfileButtons;
        private AutoTuningProfile autoProfile = AutoTuningProfile.Balanced;
        private bool suppressProfileTracking;
        private readonly SetupSelect prefillSelect;
        private readonly Label prefillDetailLabel;
        private readonly SetupInput prefillCpuShareInput;
        private readonly SetupSelect adaptSwapsSelect;
        private int[] adaptSwapValues;
        private string[] adaptSwapLabels;
        private int adaptSwapIndex;
        private int poolWorkers;
        private int conversationSlots;
        private int conversationMinFreeMib;
        private readonly SetupInput maxRunningInput;
        private readonly Label statusLabel;
        private int kvIndex;
        private int residentIndex;
        private readonly bool museResident;
        private readonly string[] museModes = { "", "host", "auto" };
        private readonly string[] museLabels = { UiLanguage.T("默认（不传）", "Default (omit)"), "host", "auto" };
        private readonly string[] museDetails = { UiLanguage.T("使用引擎默认值", "Engine default"),
            UiLanguage.T("驻留主机内存", "Host memory"), UiLanguage.T("由引擎自动选择", "Engine selects") };
        private int autoResidentTokens;
        private int specIndex;
        private int prefillIndex;
        private string drafter = "";
        private int draftExperts;
        private int mtpMaxT;
        private int mtpWindow = 32768;
        private bool residentExperts = true;
        private int adaptSwaps = 96;
        private int residentBudgetGib;
        private string pleIo = "direct";
        private int pleInflight = 256;
        private int conversationCacheMib;
        private int conversationCacheDiskMib;
        private double relaxedDrafting;
        private string routePrior = "";
        private string routeTailSkip = "";
        private OptionPopup activePopup;

        public EngineTuningForm(string root, string modelPath = null,
            EngineTuning draft = null, string modelAlias = null)
        {
            this.root = root;
            this.modelPath = modelPath;
            this.modelAlias = modelAlias;

            Text = UiLanguage.T("性能调优", "Performance tuning");
            ClientSize = new Size(680, 412);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            AutoScroll = true;

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            tuningTitleLabel = AddLabel(this, UiLanguage.T("性能调优", "Performance tuning"),
                18, 8, 400, 30, 15.5F, Color.FromArgb(232, 237, 243), true);

            memoryCard = new CardPanel();
            memoryCard.Location = new Point(18, 44);
            memoryCard.Size = new Size(314, 282);
            memoryCard.BackColor = DashboardPalette.CardBack;
            memoryCard.B3Style = true;
            memoryCard.Radius = 9;
            Controls.Add(memoryCard);

            speedCard = new CardPanel();
            speedCard.Location = new Point(344, 44);
            speedCard.Size = new Size(314, 282);
            speedCard.BackColor = DashboardPalette.CardBack;
            speedCard.B3Style = true;
            speedCard.Radius = 9;
            Controls.Add(speedCard);

            AddLabel(memoryCard, UiLanguage.T("显存与精度", "Memory & precision"),
                14, 6, 286, 20, 9.4F, Color.FromArgb(232, 237, 243), true);
            AddLabel(speedCard, UiLanguage.T("速度与并发", "Speed & concurrency"),
                14, 6, 286, 20, 9.4F, Color.FromArgb(232, 237, 243), true);

            memoryHeaderTag = AddLabel(memoryCard, "VRAM / RAM",
                180, 6, 118, 20, 7.4F, Color.FromArgb(119, 132, 147), false);
            memoryHeaderTag.Font = new Font("Consolas", 7.4F, FontStyle.Regular, GraphicsUnit.Point);
            memoryHeaderTag.TextAlign = ContentAlignment.MiddleRight;
            memoryHeaderTag.Visible = false;

            speedHeaderTag = AddLabel(speedCard, "Decode / Prefill",
                180, 6, 118, 20, 7.4F, Color.FromArgb(119, 132, 147), false);
            speedHeaderTag.Font = new Font("Consolas", 7.4F, FontStyle.Regular, GraphicsUnit.Point);
            speedHeaderTag.TextAlign = ContentAlignment.MiddleRight;
            speedHeaderTag.Visible = false;

            memoryHeaderDivider = new Panel();
            memoryHeaderDivider.BackColor = DashboardPalette.InnerLine;
            memoryHeaderDivider.Size = new Size(280, 1);
            memoryHeaderDivider.Visible = false;
            memoryCard.Controls.Add(memoryHeaderDivider);

            speedHeaderDivider = new Panel();
            speedHeaderDivider.BackColor = DashboardPalette.InnerLine;
            speedHeaderDivider.Size = new Size(280, 1);
            speedHeaderDivider.Visible = false;
            speedCard.Controls.Add(speedHeaderDivider);

            var tuning = source = draft ?? EngineTuning.Load(root, modelPath, modelAlias);
            modelInfo = tuning.ModelInfo;
            supportsSpec = modelInfo != null && modelInfo.Valid && modelInfo.HasDrafter;
            supportsPrefill = BasaltModelInspector.SupportsPrefill(modelInfo);
            supportsPrefillCpuShare = BasaltModelInspector.SupportsPrefillCpuShare(modelInfo);
            supportsAdvancedSpec = tuning.SupportsAdvancedSpec;
            supportsExpertCache = tuning.SupportsExpertCache;
            supportsPleIo = tuning.SupportsPleIo;
            supportsPleInflight = tuning.SupportsPleInflight;
            supportsConversationCache = tuning.SupportsConversationCache;
            supportsRelaxedDrafting = tuning.SupportsRelaxedDrafting;
            supportsLossyRouting = tuning.SupportsLossyRouting;
            maxRunningLimit = BasaltModelInspector.MaxRunning(modelInfo);
            kvValues = BuildKvValues(modelInfo);
            kvLabels = BuildKvLabels(kvValues);
            prefillValues = BuildPrefillValues(tuning.Prefill);
            residentValues = BuildResidentValues(modelInfo);
            residentValues = WithSelectedResident(residentValues, tuning);
            residentLabels = BuildResidentLabels(residentValues);
            var specValuesList = new List<int>();
            var suffixValuesList = new List<int>();
            var specLabelsList = new List<string>();
            BuildSpecOptions(tuning, modelInfo, specValuesList, suffixValuesList, specLabelsList);
            specValues = specValuesList.ToArray();
            suffixValues = suffixValuesList.ToArray();
            specLabels = specLabelsList.ToArray();
            kvIndex = IndexOf(kvValues, tuning.Kv);
            museResident = EngineTuning.IsMuse(modelInfo);
            residentIndex = museResident ? Math.Max(0, Array.IndexOf(museModes, tuning.MuseKvResident))
                : IndexOfResident(tuning.KvResidentTokens, tuning.KvResidentAuto);
            specIndex = IndexOfSpec(tuning.Spec, tuning.SuffixDraft);
            prefillIndex = IndexOfPrefill(tuning.Prefill);
            drafter = tuning.Drafter ?? "";
            draftExperts = tuning.DraftExperts;
            mtpMaxT = tuning.MtpMaxT;
            mtpWindow = tuning.MtpWindow;
            residentExperts = tuning.ResidentExperts;
            adaptSwaps = tuning.AdaptSwaps;
            residentBudgetGib = tuning.ResidentBudgetGib;
            pleIo = tuning.PleIo ?? "direct";
            pleInflight = tuning.PleInflight;
            conversationCacheMib = tuning.ConversationCacheMib;
            conversationCacheDiskMib = tuning.ConversationCacheDiskMib;
            relaxedDrafting = tuning.RelaxedDrafting;
            routePrior = tuning.RoutePrior ?? "";
            routeTailSkip = tuning.RouteTailSkip ?? "";
            poolWorkers = tuning.PoolWorkers;
            conversationSlots = tuning.ConversationSlots;
            conversationMinFreeMib = tuning.ConversationMinFreeMib;

            var adaptValuesList = new List<int> { 0, 32, 64, 96, 128, 192 };
            if (!adaptValuesList.Contains(adaptSwaps))
            {
                adaptValuesList.Add(adaptSwaps);
            }
            adaptValuesList.Sort();
            adaptSwapValues = adaptValuesList.ToArray();
            adaptSwapLabels = new string[adaptSwapValues.Length];
            for (int i = 0; i < adaptSwapValues.Length; i++)
            {
                adaptSwapLabels[i] = adaptSwapValues[i] == 0
                    ? UiLanguage.T("关闭", "Off")
                    : adaptSwapValues[i].ToString(CultureInfo.InvariantCulture);
            }
            adaptSwapIndex = Math.Max(0,
                Array.IndexOf(adaptSwapValues, adaptSwaps));

            AddLabel(memoryCard, UiLanguage.T("KV 精度", "KV precision"),
                14, 40, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            kvSelect = new SetupSelect();
            kvSelect.Location = new Point(14, 62);
            kvSelect.Size = new Size(132, 30);
            kvSelect.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular, GraphicsUnit.Point);
            kvSelect.Text = KvLabel(kvIndex);
            kvSelect.Enabled = kvValues.Length > 1;
            kvSelect.Cursor = kvSelect.Enabled ? Cursors.Hand : Cursors.Default;
            kvSelect.Click += delegate
            {
                if (kvSelect.Enabled)
                {
                    ShowChoiceMenu(kvSelect, kvLabels,
                        delegate(int i)
                        {
                            kvIndex = i;
                            autoResidentTokens = 0;
                            kvSelect.Text = KvLabel(i);
                            UpdateKvResidentUi();
                        });
                }
            };
            memoryCard.Controls.Add(kvSelect);
            AddLabel(memoryCard, UiLanguage.T("精度与显存占用权衡", "Precision vs VRAM"),
                154, 63, 146, 30, 6.8F, DashboardPalette.Muted, false);

            AddLabel(memoryCard, UiLanguage.T("KV 驻留", "KV resident"),
                14, 100, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            residentSelect = new SetupSelect();
            residentSelect.Location = new Point(14, 122);
            residentSelect.Size = new Size(132, 30);
            residentSelect.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular, GraphicsUnit.Point);
            residentSelect.Text = ResidentDisplayLabel(residentIndex);
            residentSelect.Click += delegate
            {
                if (!residentSelect.Enabled)
                {
                    return;
                }
                ShowChoiceMenu(residentSelect, museResident ? museLabels : ResidentLabelsForMenu(),
                    delegate(int i)
                    {
                        residentIndex = i;
                        autoResidentTokens = 0;
                        residentSelect.Text = ResidentDisplayLabel(i);
                        UpdateResidentDetail();
                    });
            };
            memoryCard.Controls.Add(residentSelect);
            residentDetailLabel = AddLabel(memoryCard, "", 154, 123, 146, 30, 6.8F,
                DashboardPalette.Muted, false);

            AddLabel(memoryCard, UiLanguage.T("显存预留 (MiB)", "VRAM reserve (MiB)"),
                14, 160, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            vramInput = new SetupInput();
            vramInput.Location = new Point(14, 182);
            vramInput.Size = new Size(132, 30);
            vramInput.Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular, GraphicsUnit.Point);
            vramInput.Text = tuning.VramReserveMib.ToString(CultureInfo.InvariantCulture);
            memoryCard.Controls.Add(vramInput);
            AddLabel(memoryCard, UiLanguage.T("降低可留更多显存给专家", "Lower frees VRAM for experts"),
                154, 183, 146, 30, 6.8F, DashboardPalette.Muted, false);

            AddLabel(memoryCard, UiLanguage.T("内存预留 (MiB)", "RAM reserve (MiB)"),
                14, 220, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            ramInput = new SetupInput();
            ramInput.Location = new Point(14, 242);
            ramInput.Size = new Size(132, 30);
            ramInput.Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular, GraphicsUnit.Point);
            ramInput.Text = tuning.RamReserveMib.ToString(CultureInfo.InvariantCulture);
            memoryCard.Controls.Add(ramInput);
            AddLabel(memoryCard, UiLanguage.T("为系统与前台应用留余量", "Reserve for OS & apps"),
                154, 243, 146, 30, 6.8F, DashboardPalette.Muted, false);

            string cacheTitle = UiLanguage.T("专家缓存", "Expert cache");
            var cacheTitleLabel = AddLabel(memoryCard, cacheTitle, 14, 256, 214, 16, 9.2F,
                Color.FromArgb(226, 233, 241), true);
            cacheTitleLabel.Visible = false;
            expertCacheSelect = new SetupSelect();
            expertCacheSelect.Location = new Point(14, 278);
            expertCacheSelect.Size = new Size(132, 30);
            expertCacheSelect.Font = new Font("Microsoft YaHei UI", 8.6F,
                FontStyle.Regular, GraphicsUnit.Point);
            expertCacheSelect.AccessibleName = cacheTitle;
            expertCacheSelect.Text = residentExperts
                ? UiLanguage.T("常驻内存", "Resident RAM")
                : UiLanguage.T("文件映射", "File mapping");
            expertCacheSelect.Enabled = supportsExpertCache;
            expertCacheSelect.Cursor = supportsExpertCache ? Cursors.Hand : Cursors.Default;
            expertCacheSelect.Click += delegate
            {
                if (!expertCacheSelect.Enabled)
                {
                    return;
                }
                ShowChoiceMenu(expertCacheSelect,
                    new[]
                    {
                        UiLanguage.T("常驻内存", "Resident RAM"),
                        UiLanguage.T("文件映射", "File mapping")
                    },
                    delegate(int index)
                    {
                        residentExperts = index == 0;
                        expertCacheSelect.Text = residentExperts
                            ? UiLanguage.T("常驻内存", "Resident RAM")
                            : UiLanguage.T("文件映射", "File mapping");
                    });
            };
            memoryCard.Controls.Add(expertCacheSelect);
            expertCacheSelect.Visible = false;
            var cacheDetailLabel = AddLabel(memoryCard, supportsExpertCache
                    ? UiLanguage.T("常驻更快 / 映射更省内存", "Resident faster / mapping saves RAM")
                    : UiLanguage.T("当前模型不支持", "Unsupported by this model"),
                154, 279, 146, 30, 6.8F, DashboardPalette.Muted, false);
            cacheDetailLabel.Visible = false;

            AddLabel(speedCard, UiLanguage.T("投机解码", "Speculative decoding"),
                14, 40, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            specSelect = new SetupSelect();
            specSelect.Location = new Point(14, 62);
            specSelect.Size = new Size(132, 30);
            specSelect.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular, GraphicsUnit.Point);
            specSelect.Text = SpecLabel(specIndex);
            specSelect.Enabled = supportsSpec;
            specSelect.Cursor = supportsSpec ? Cursors.Hand : Cursors.Default;
            specSelect.Click += delegate
            {
                if (specSelect.Enabled)
                {
                    ShowChoiceMenu(specSelect, specLabels,
                        delegate(int i)
                        {
                            specIndex = i;
                            specSelect.Text = SpecLabel(i);
                        });
                }
            };
            speedCard.Controls.Add(specSelect);
            AddLabel(speedCard, UiLanguage.T("草稿步长；提升解码吞吐", "Draft depth; boosts decode"),
                154, 63, 146, 30, 6.8F, DashboardPalette.Muted, false);
            autoButton = MakeButton("", 462, 10, 106, 26, true);
            autoButton.Font = new Font("Microsoft YaHei UI", 8.2F,
                FontStyle.Bold, GraphicsUnit.Point);
            autoButton.AccessibleName = UiLanguage.T("自动调优方案", "Auto tune profile");
            autoButton.Click += delegate { ToggleAutoMenu(); };
            Controls.Add(autoButton);

            autoMenu = new CardPanel();
            autoMenu.Location = new Point(422, 38);
            autoMenu.Size = new Size(240, 164);
            autoMenu.FillColor = DashboardPalette.CardBack;
            autoMenu.BorderColor = DashboardPalette.Line;
            autoMenu.B3Style = true;
            autoMenu.Radius = 9;
            autoMenu.Visible = false;
            autoMenu.TabStop = false;
            Controls.Add(autoMenu);

            autoProfileButtons = new FlatButton[4];
            AutoTuningProfile[] profiles =
            {
                AutoTuningProfile.Quality,
                AutoTuningProfile.Balanced,
                AutoTuningProfile.Speed,
                AutoTuningProfile.Custom
            };
            string[] profileText =
            {
                UiLanguage.T("质量 · 质量优先", "Quality · quality first"),
                UiLanguage.T("平衡 · 推荐", "Balanced · recommended"),
                UiLanguage.T("速度 · 吞吐优先", "Speed · throughput first"),
                UiLanguage.T("自定义 · 当前参数", "Custom · current values")
            };
            for (int i = 0; i < profiles.Length; i++)
            {
                AutoTuningProfile captured = profiles[i];
                var row = new FlatButton();
                row.Text = profileText[i];
                row.Location = new Point(8, 8 + i * 39);
                row.Size = new Size(224, 34);
                row.Font = new Font("Microsoft YaHei UI", 8.0F,
                    FontStyle.Regular, GraphicsUnit.Point);
                row.NormalBack = DashboardPalette.ButtonBack;
                row.HoverBack = DashboardPalette.ButtonHoverBack;
                row.PressedBack = DashboardPalette.ButtonPressedBack;
                row.ForeColor = DashboardPalette.Text;
                row.SelectedBack = DashboardPalette.SelectionBack;
                row.SelectedFore = DashboardPalette.Accent;
                row.BorderColor = DashboardPalette.Stroke;
                row.AccessibleName = profileText[i];
                row.Click += delegate { ChooseAutoProfile(captured); };
                autoMenu.Controls.Add(row);
                autoProfileButtons[i] = row;
            }
            SetAutoProfile(AutoTuningProfile.Balanced);

            advancedButton = MakeButton(UiLanguage.T("高级 ›", "Advanced ›"),
                576, 10, 84, 26, false);
            advancedButton.Font = new Font("Microsoft YaHei UI", 8.4F,
                FontStyle.Regular, GraphicsUnit.Point);
            advancedButton.B3Variant = B3ButtonVariant.Secondary;
            advancedButton.Visible = modelInfo != null && modelInfo.Valid &&
                tuning.SupportsAdvancedTuning;
            advancedButton.Cursor = Cursors.Hand;
            advancedButton.Click += delegate
            {
                OpenAdvanced();
            };
            Controls.Add(advancedButton);

            AddLabel(speedCard, UiLanguage.T("Prefill 分块", "Prefill chunk"),
                14, 100, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            prefillSelect = new SetupSelect();
            prefillSelect.Location = new Point(14, 122);
            prefillSelect.Size = new Size(132, 30);
            prefillSelect.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular, GraphicsUnit.Point);
            prefillSelect.Text = PrefillLabel(prefillIndex);
            prefillSelect.Enabled = supportsPrefill;
            prefillSelect.Cursor = supportsPrefill ? Cursors.Hand : Cursors.Default;
            prefillSelect.Click += delegate
            {
                if (prefillSelect.Enabled)
                {
                    ShowChoiceMenu(prefillSelect, PrefillLabelsForMenu(),
                        delegate(int i)
                        {
                            prefillIndex = i;
                            prefillSelect.Text = PrefillLabel(i);
                            UpdatePrefillDetail();
                        });
                }
            };
            speedCard.Controls.Add(prefillSelect);
            prefillDetailLabel = AddLabel(speedCard, "", 154, 123, 146, 30, 6.8F,
                DashboardPalette.Muted, false);
            UpdatePrefillDetail();

            string shareTitle = UiLanguage.T("预填充 CPU 分担 (%)", "Prefill CPU share (%)");
            AddLabel(speedCard, shareTitle, 14, 160, 214, 16,
                9.2F, Color.FromArgb(226, 233, 241), true);
            prefillCpuShareInput = new SetupInput
            {
                Location = new Point(14, 182),
                Size = new Size(132, 30),
                Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular, GraphicsUnit.Point),
                AccessibleName = shareTitle,
                Enabled = supportsPrefillCpuShare,
                Text = supportsPrefillCpuShare
                    ? tuning.PrefillCpuSharePercent.ToString(CultureInfo.InvariantCulture) : ""
            };
            speedCard.Controls.Add(prefillCpuShareInput);
            AddLabel(speedCard, supportsPrefillCpuShare
                    ? UiLanguage.T("0 = 全 GPU；范围 0–100", "0 = GPU only; 0–100")
                    : UiLanguage.T("当前模型不支持", "Unsupported by this model"),
                154, 183, 146, 30, 6.8F, DashboardPalette.Muted, false);

            AddLabel(speedCard, UiLanguage.T("最大并发", "Max running"),
                14, 220, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            maxRunningInput = new SetupInput();
            maxRunningInput.Location = new Point(14, 242);
            maxRunningInput.Size = new Size(132, 30);
            maxRunningInput.Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular, GraphicsUnit.Point);
            maxRunningInput.Text = tuning.MaxRunning.ToString(CultureInfo.InvariantCulture);
            maxRunningInput.Enabled = maxRunningLimit > 1;
            speedCard.Controls.Add(maxRunningInput);
            AddLabel(speedCard, maxRunningLimit <= 1
                    ? UiLanguage.T("仅支持单序列", "Single slot only")
                    : UiLanguage.T("1–" + maxRunningLimit + " 并发请求槽位", "1–" + maxRunningLimit + " concurrent slots"),
                154, 243, 146, 30, 6.8F, DashboardPalette.Muted, false);

            string swapTitle = UiLanguage.T("换入批量", "Swap batch");
            var swapTitleLabel = AddLabel(speedCard, swapTitle, 14, 256, 214, 16, 9.2F,
                Color.FromArgb(226, 233, 241), true);
            swapTitleLabel.Visible = false;
            adaptSwapsSelect = new SetupSelect();
            adaptSwapsSelect.Location = new Point(14, 278);
            adaptSwapsSelect.Size = new Size(132, 30);
            adaptSwapsSelect.Font = new Font("Microsoft YaHei UI", 8.6F,
                FontStyle.Regular, GraphicsUnit.Point);
            adaptSwapsSelect.AccessibleName = swapTitle;
            adaptSwapsSelect.Text = adaptSwapLabels[adaptSwapIndex];
            adaptSwapsSelect.Enabled = supportsExpertCache;
            adaptSwapsSelect.Cursor = supportsExpertCache ? Cursors.Hand : Cursors.Default;
            adaptSwapsSelect.Click += delegate
            {
                if (!adaptSwapsSelect.Enabled)
                {
                    return;
                }
                ShowChoiceMenu(adaptSwapsSelect, adaptSwapLabels,
                    delegate(int index)
                    {
                        adaptSwapIndex = Math.Max(0,
                            Math.Min(adaptSwapValues.Length - 1, index));
                        adaptSwaps = adaptSwapValues[adaptSwapIndex];
                        adaptSwapsSelect.Text = adaptSwapLabels[adaptSwapIndex];
                    });
            };
            speedCard.Controls.Add(adaptSwapsSelect);
            adaptSwapsSelect.Visible = false;
            var swapDetailLabel = AddLabel(speedCard, supportsExpertCache
                    ? UiLanguage.T("0 = 关闭；默认 96", "0 = off; default 96")
                    : UiLanguage.T("当前模型不支持", "Unsupported by this model"),
                154, 279, 146, 30, 6.8F, DashboardPalette.Muted, false);
            swapDetailLabel.Visible = false;

            UpdateKvResidentUi();
            statusLabel = AddLabel(this, "", 18, 330, 644, 34,
                7.4F, Color.FromArgb(126, 139, 153), false);
            statusLabel.Visible = true;
            statusLabel.AutoEllipsis = true;
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;

            resetButton = MakeButton(UiLanguage.T("恢复默认", "Reset"), 18, 370, 88, 30, false);
            resetButton.Click += delegate { ResetDefaults(); };
            Controls.Add(resetButton);

            importButton = MakeButton(UiLanguage.T("导入 JSON", "Import JSON"), 114, 370, 86, 30, false);
            importButton.Click += delegate { ImportTuningJson(); };
            Controls.Add(importButton);

            exportButton = MakeButton(UiLanguage.T("导出 JSON", "Export JSON"), 208, 370, 86, 30, false);
            exportButton.Click += delegate { ExportTuningJson(); };
            Controls.Add(exportButton);

            cancelButton = MakeButton(UiLanguage.T("取消", "Cancel"), 492, 370, 80, 30, false);
            cancelButton.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(cancelButton);

            saveButton = MakeButton(UiLanguage.T("应用并返回", "Apply & back"), 582, 370, 80, 30, true);
            InitialValues = ReadValues(tuning.VramReserveMib, tuning.RamReserveMib,
                tuning.MaxRunning, tuning.PrefillCpuSharePercent);
            saveButton.Click += delegate { SaveAndClose(); };
            Controls.Add(saveButton);
            AcceptButton = saveButton;
            CancelButton = cancelButton;

            SetAutoProfile(LoadInitialAutoProfile(tuning));
            SyncButtonBackgrounds(this);
            UiLanguage.Apply(this);
            WireProfileTracking();
            WireAutoMenuDismiss(this);
            Shown += delegate { ApplyResponsiveTuningLayout(); };
            CaptureTuningBaseBounds();
            ApplyResponsiveTuningLayout();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyResponsiveTuningLayout();
        }

        protected override void OnUiScaleApplied()
        {
            base.OnUiScaleApplied();
            ApplyResponsiveTuningLayout();
        }

        private void CaptureTuningBaseBounds()
        {
            tuningBaseBounds.Clear();
            CaptureTuningBaseBounds(this);
        }

        private void CaptureTuningBaseBounds(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                tuningBaseBounds[child] = child.Bounds;
                if (child.HasChildren) CaptureTuningBaseBounds(child);
            }
        }

        private static void PlaceTuningControl(Control control, int x, int y,
            int width, int height, float scale)
        {
            control.Bounds = new Rectangle(
                (int)Math.Round(x * scale),
                (int)Math.Round(y * scale),
                (int)Math.Round(width * scale),
                (int)Math.Round(height * scale));
        }

        private static int TuningLogicalTextWidth(Control control, float scale)
        {
            if (control == null || control.Font == null) return 0;
            int pixels = UiText.Measure(control.Text ?? "", control.Font,
                new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix).Width;
            if (scale <= 0.01f) scale = 1f;
            return (int)Math.Ceiling(pixels / scale);
        }

        private void SetTuningScrollHeight(int logicalBottom, float scale)
        {
            int needed = (int)Math.Ceiling(logicalBottom * scale);
            AutoScrollMinSize = needed > ClientSize.Height
                ? new Size(0, needed) : Size.Empty;
        }

        private void ApplyResponsiveTuningLayout()
        {
            if (tuningLayoutBusy || tuningBaseBounds.Count == 0 ||
                memoryCard == null || speedCard == null || saveButton == null)
            {
                return;
            }
            tuningLayoutBusy = true;
            try
            {
                float scale = EffectiveScale;
                if (scale <= 0.01f) scale = 1f;
                int hostClientW = IsHostedInWindow && Parent != null && Parent.ClientSize.Width > 0
                    ? Parent.ClientSize.Width : ClientSize.Width;
                int hostClientH = IsHostedInWindow && Parent != null && Parent.ClientSize.Height > 0
                    ? Parent.ClientSize.Height : ClientSize.Height;
                int rawLogicalWidth = Math.Max(280,
                    (int)Math.Floor(hostClientW / scale));
                int layoutWidth = hostClientW;
                bool verticalScrollPending = rawLogicalWidth < 520 &&
                    !VerticalScroll.Visible && hostClientH < (int)Math.Ceiling(712 * scale);
                if (verticalScrollPending) layoutWidth -= SystemInformation.VerticalScrollBarWidth;
                int logicalWidth = Math.Max(280, (int)Math.Floor(layoutWidth / scale));
                if (!IsHostedInWindow && logicalWidth >= 676)
                {
                    memoryHeaderDivider.Visible = false;
                    speedHeaderDivider.Visible = false;
                    memoryHeaderTag.Visible = false;
                    speedHeaderTag.Visible = false;
                    tuningTitleLabel.Visible = true;
                    foreach (KeyValuePair<Control, Rectangle> pair in tuningBaseBounds)
                    {
                        if (pair.Key == memoryHeaderDivider || pair.Key == speedHeaderDivider ||
                            pair.Key == memoryHeaderTag || pair.Key == speedHeaderTag)
                            continue;
                        Rectangle b = pair.Value;
                        PlaceTuningControl(pair.Key, b.X, b.Y, b.Width, b.Height, scale);
                    }
                    SetTuningScrollHeight(410, scale);
                    PerformLayout();
                    return;
                }

                int pad = IsHostedInWindow ? 1 : 18;
                int contentWidth = Math.Max(260, logicalWidth - pad * 2);
                int autoWidth = Math.Max(106,
                    TuningLogicalTextWidth(autoButton, scale) + 24);
                int advancedWidth = advancedButton.Visible
                    ? Math.Max(84, TuningLogicalTextWidth(advancedButton, scale) + 22)
                    : 0;
                int logicalHeight = (int)Math.Floor(hostClientH / scale);

                int advancedX = pad + contentWidth - advancedWidth;
                int autoX = advancedWidth > 0
                    ? advancedX - 8 - autoWidth : advancedX - autoWidth;
                int topBtnH = IsHostedInWindow ? 30 : 26;
                int topBtnY = IsHostedInWindow ? 4 : 10;
                if (IsHostedInWindow)
                {
                    tuningTitleLabel.Visible = true;
                    tuningTitleLabel.Text = UiLanguage.T("调优方案", "Tuning profile");
                    if (!ReferenceEquals(tuningTitleLabel.Font, Font)) tuningTitleLabel.Font = Font;
                    PlaceTuningControl(tuningTitleLabel, pad + 2, topBtnY, Math.Max(80, autoX - pad - 12), topBtnH, scale);
                }
                else
                {
                    tuningTitleLabel.Visible = true;
                    PlaceTuningControl(tuningTitleLabel, pad, 8, Math.Max(120, autoX - pad - 8), 30, scale);
                }
                PlaceTuningControl(autoButton, autoX, topBtnY, autoWidth, topBtnH, scale);
                if (advancedButton.Visible)
                {
                    PlaceTuningControl(advancedButton, advancedX, topBtnY, advancedWidth, topBtnH, scale);
                }
                int autoScreenRight = autoX + autoWidth;
                int cardTop = IsHostedInWindow ? (topBtnY + topBtnH + 10) : 48;

                bool columns = contentWidth >= 520;
                int colGap = 14;
                int columnWidth = columns ? (contentWidth - colGap) / 2 : contentWidth;
                int btnH = IsHostedInWindow ? 32 : 30;
                int statusH = IsHostedInWindow ? (logicalHeight >= 460 ? 22 : 18) : 26;
                int statusGap = IsHostedInWindow ? (logicalHeight >= 460 ? 6 : 4) : 6;
                int bottomMargin = 4;
                int cardHeight;
                int bottomY;
                int statusY;
                int scrollNeeded;
                if (IsHostedInWindow)
                {
                    int minCardH = 276;
                    int maxFitBottom = logicalHeight - btnH - bottomMargin;
                    int fitCardH = maxFitBottom - statusH - 2 - statusGap - cardTop;
                    cardHeight = columns
                        ? Math.Min(326, Math.Max(minCardH, fitCardH))
                        : minCardH;
                    int secondTop = columns ? cardTop : cardTop + cardHeight + 10;
                    int minStatus = secondTop + cardHeight + statusGap;
                    int minBot = minStatus + statusH + 2;
                    bottomY = Math.Max(minBot, maxFitBottom);
                    statusY = Math.Max(minStatus, bottomY - statusH - 2);
                    scrollNeeded = (!columns || bottomY + btnH + 2 > logicalHeight)
                        ? (bottomY + btnH + 4)
                        : 0;
                }
                else
                {
                    int rowSpace = columns ? Math.Min(32, Math.Max(0,
                        (logicalHeight - 422) / 4)) : 0;
                    cardHeight = 282 + 4 * rowSpace;
                    int secondTop = columns ? cardTop : cardTop + cardHeight + 12;
                    statusY = secondTop + cardHeight + 6;
                    bottomY = statusY + 30;
                    scrollNeeded = bottomY + btnH + 8;
                }
                int secondCardTop = columns ? cardTop : cardTop + cardHeight + 10;
                PlaceTuningControl(memoryCard, pad, cardTop, columnWidth, cardHeight, scale);
                PlaceTuningControl(speedCard, columns ? pad + columnWidth + colGap : pad, secondCardTop,
                    columnWidth, cardHeight, scale);

                memoryHeaderDivider.Visible = IsHostedInWindow;
                speedHeaderDivider.Visible = IsHostedInWindow;
                memoryHeaderTag.Visible = false;
                speedHeaderTag.Visible = false;
                if (IsHostedInWindow)
                {
                    int divY = cardHeight >= 306 ? 40 : 36;
                    int hdrY = cardHeight >= 306 ? 12 : 10;
                    PlaceTuningControl(memoryHeaderDivider, 18, divY, columnWidth - 36, 1, scale);
                    PlaceTuningControl(speedHeaderDivider, 18, divY, columnWidth - 36, 1, scale);
                    if (memoryHeaderTag.Visible)
                        PlaceTuningControl(memoryHeaderTag, columnWidth - 134, hdrY + 1, 116, 20, scale);
                    if (speedHeaderTag.Visible)
                        PlaceTuningControl(speedHeaderTag, columnWidth - 134, hdrY + 1, 116, 20, scale);
                    LayoutHostedTuningCard(memoryCard, columnWidth, cardHeight, scale);
                    LayoutHostedTuningCard(speedCard, columnWidth, cardHeight, scale);
                }
                else
                {
                    int rowSpace = columns ? Math.Min(32, Math.Max(0,
                        (logicalHeight - 422) / 4)) : 0;
                    WidenTuningCard(memoryCard, columnWidth, rowSpace, scale);
                    WidenTuningCard(speedCard, columnWidth, rowSpace, scale);
                }

                Rectangle menuBase;
                if (tuningBaseBounds.TryGetValue(autoMenu, out menuBase))
                {
                    int menuWidth = menuBase.Width;
                    int menuX = autoScreenRight - menuWidth;
                    menuX = Math.Max(pad, Math.Min(menuX, pad + contentWidth - menuWidth));
                    int menuY = IsHostedInWindow ? (cardTop - 4) : 38;
                    PlaceTuningControl(autoMenu, menuX, menuY, menuWidth,
                        menuBase.Height, scale);
                }

                PlaceTuningControl(statusLabel, pad, statusY, contentWidth, statusH, scale);
                int resetWidth = Math.Max(88,
                    TuningLogicalTextWidth(resetButton, scale) + 22);
                int importWidth = Math.Max(86,
                    TuningLogicalTextWidth(importButton, scale) + 22);
                int exportWidth = Math.Max(86,
                    TuningLogicalTextWidth(exportButton, scale) + 22);
                PlaceTuningControl(resetButton, pad, bottomY, resetWidth, btnH, scale);
                PlaceTuningControl(importButton, pad + resetWidth + 8, bottomY,
                    importWidth, btnH, scale);
                PlaceTuningControl(exportButton, pad + resetWidth + importWidth + 16,
                    bottomY, exportWidth, btnH, scale);

                int cancelWidth = Math.Max(80,
                    TuningLogicalTextWidth(cancelButton, scale) + 22);
                int saveWidth = Math.Max(UiLanguage.English ? 124 : 86,
                    TuningLogicalTextWidth(saveButton, scale) + 24);
                int saveX = pad + contentWidth - saveWidth;
                int cancelX = saveX - 8 - cancelWidth;
                PlaceTuningControl(cancelButton, cancelX, bottomY,
                    cancelWidth, btnH, scale);
                PlaceTuningControl(saveButton, saveX, bottomY,
                    saveWidth, btnH, scale);
                if (scrollNeeded <= 0)
                {
                    if (AutoScrollMinSize != Size.Empty) AutoScrollMinSize = Size.Empty;
                    if (IsHostedInWindow && AutoScroll) AutoScroll = false;
                }
                else
                {
                    if (!AutoScroll) AutoScroll = true;
                    SetTuningScrollHeight(scrollNeeded, scale);
                }
                PerformLayout();
            }
            finally
            {
                tuningLayoutBusy = false;
            }
        }

        private void LayoutHostedTuningCard(CardPanel card, int cardW, int cardH, float scale)
        {
            int padX = 18;
            int innerW = Math.Max(160, cardW - padX * 2);
            int fieldW = Math.Max(112, Math.Min(166, (int)Math.Round(innerW * 0.44)));
            int hintX = padX + fieldW + 10;
            int hintW = Math.Max(56, cardW - hintX - padX);

            bool compact = cardH < 306;
            int hdrY = compact ? 10 : 12;
            int innerTop = compact ? 44 : 52;
            int innerBottom = cardH - (compact ? 10 : 14);
            int labelH = compact ? 16 : 17;
            int ctrlGap = compact ? 3 : 4;
            int ctrlH = compact ? 28 : 29;
            int rowBlockH = labelH + ctrlGap + ctrlH;
            int pitch = Math.Max(rowBlockH + 8, Math.Min(64, (innerBottom - innerTop - rowBlockH) / 3));
            int startY = innerTop;

            foreach (Control child in card.Controls)
            {
                if (child == memoryHeaderDivider || child == speedHeaderDivider ||
                    child == memoryHeaderTag || child == speedHeaderTag)
                    continue;
                Rectangle b;
                if (!tuningBaseBounds.TryGetValue(child, out b)) continue;
                if (b.Top < 20)
                {
                    PlaceTuningControl(child, padX, hdrY, Math.Max(100, cardW - 156), 22, scale);
                    continue;
                }
                if (b.Top >= 255) continue; // hidden legacy rows

                int rowIdx = b.Top < 95 ? 0 : b.Top < 155 ? 1 : b.Top < 215 ? 2 : 3;
                int rowY = startY + rowIdx * pitch;
                if (child is SetupInput || child is SetupSelect)
                {
                    PlaceTuningControl(child, padX, rowY + labelH + ctrlGap, fieldW, ctrlH, scale);
                }
                else if (b.Left >= 150)
                {
                    var lbl = child as Label;
                    if (lbl != null) lbl.TextAlign = ContentAlignment.MiddleLeft;
                    PlaceTuningControl(child, hintX, rowY + labelH + ctrlGap, hintW, ctrlH, scale);
                }
                else
                {
                    PlaceTuningControl(child, padX, rowY, innerW, labelH, scale);
                }
            }
        }

        private void WidenTuningCard(CardPanel card, int cardLogicalWidth, int rowSpace, float scale)
        {
            foreach (Control child in card.Controls)
            {
                Rectangle b;
                if (!tuningBaseBounds.TryGetValue(child, out b)) continue;
                int fieldWidth = Math.Max(120, Math.Min(226, (cardLogicalWidth - 40) / 2));
                int y = b.Top;
                if (b.Top >= 40) y += rowSpace / 2 + (b.Top - 40) / 60 * rowSpace;
                if (b.Left >= 150)
                    PlaceTuningControl(child, fieldWidth + 26, y, cardLogicalWidth - fieldWidth - 40, b.Height, scale);
                else if (child is SetupInput || child is SetupSelect)
                    PlaceTuningControl(child, 14, y, fieldWidth, b.Height, scale);
                else if (child is Label)
                    PlaceTuningControl(child, 14, y, cardLogicalWidth - 28, b.Height, scale);
            }
        }

        private AutoTuningProfile LoadInitialAutoProfile(EngineTuning tuning)
        {
            // Prefer the profile the user last saved for this model. Re-running
            // detection here would flip to Custom whenever the service holds
            // most of the RAM, because several tuned values follow live memory.
            string saved = EngineTuning.ReadSavedAutoProfile(root, modelInfo, modelAlias, tuning);
            if (saved == "quality") return AutoTuningProfile.Quality;
            if (saved == "balanced") return AutoTuningProfile.Balanced;
            if (saved == "speed") return AutoTuningProfile.Speed;
            if (saved == "custom") return AutoTuningProfile.Custom;
            return DetectInitialAutoProfile(tuning);
        }

        private AutoTuningProfile DetectInitialAutoProfile(EngineTuning tuning)
        {
            if (tuning == null) return AutoTuningProfile.Custom;
            AutoTuningProfile[] candidates =
            {
                AutoTuningProfile.Balanced,
                AutoTuningProfile.Quality,
                AutoTuningProfile.Speed
            };
            // Read the channel and hardware snapshot once instead of once per
            // candidate profile. Each Detect used to re-hash the engine
            // executable, making the tuning dialog slow to open.
            EngineChannelSnapshot channel = EngineChannelDetector.Detect(root, false);
            AutoTuningEnvironment environment = TuningEnvironmentForTests ?? AutoTuningEnvironment.ReadLive(channel);
            foreach (AutoTuningProfile candidate in candidates)
            {
                AutoTuningPlan plan = AutoTuning.Recommend(tuning, candidate, root,
                    EvidenceModelPath, environment, channel);
                if (!plan.CanApply) continue;
                EngineTuning probe = ApplyPlanToCopy(tuning, plan);
                if (tuning.SameAutoTunedSettings(probe))
                {
                    return candidate;
                }
                if (tuning.PoolWorkers < 0 && probe.PoolWorkers > 0)
                {
                    EngineTuning withoutEvidence = probe.Copy();
                    withoutEvidence.PoolWorkers = -1;
                    if (tuning.SameAutoTunedSettings(withoutEvidence))
                    {
                        return candidate;
                    }
                }
            }
            return AutoTuningProfile.Custom;
        }

        private EngineTuning ApplyPlanToCopy(EngineTuning baseline, AutoTuningPlan plan)
        {
            return EngineTuning.ApplyAutoPlan(baseline, plan, root);
        }

        private void WireAutoMenuDismiss(Control rootControl)
        {
            foreach (Control child in rootControl.Controls)
            {
                if (child == autoMenu || child == autoButton) continue;
                child.MouseDown += delegate { HideAutoMenu(); };
                if (child.HasChildren) WireAutoMenuDismiss(child);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            HideAutoMenu();
            base.OnMouseDown(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape && autoMenu != null && autoMenu.Visible)
            {
                HideAutoMenu();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ToggleAutoMenu()
        {
            if (autoMenu == null)
            {
                return;
            }
            autoMenu.Visible = !autoMenu.Visible;
            if (autoMenu.Visible)
            {
                autoMenu.BringToFront();
            }
            UpdateAutoButtonText();
        }

        private void HideAutoMenu()
        {
            if (autoMenu != null)
            {
                autoMenu.Visible = false;
            }
            UpdateAutoButtonText();
        }

        private void ChooseAutoProfile(AutoTuningProfile profile)
        {
            if (profile == AutoTuningProfile.Custom)
            {
                SetAutoProfile(AutoTuningProfile.Custom);
                HideAutoMenu();
                statusLabel.Text = "";
                return;
            }
            AutoTune(profile);
        }

        private void SetAutoProfile(AutoTuningProfile profile)
        {
            autoProfile = profile;
            if (autoProfileButtons != null)
            {
                for (int i = 0; i < autoProfileButtons.Length; i++)
                {
                    FlatButton row = autoProfileButtons[i];
                    if (row == null) continue;
                    AutoTuningProfile rowProfile = i == 0 ? AutoTuningProfile.Quality
                        : i == 1 ? AutoTuningProfile.Balanced
                        : i == 2 ? AutoTuningProfile.Speed
                        : AutoTuningProfile.Custom;
                    row.Selected = rowProfile == profile;
                }
            }
            UpdateAutoButtonText();
        }

        private void UpdateAutoButtonText()
        {
            if (autoButton == null)
            {
                return;
            }
            bool open = autoMenu != null && autoMenu.Visible;
            autoButton.Text = AutoTuning.ProfileLabel(autoProfile) + (open ? " ▴" : " ▾");
        }

        private void MarkCustom()
        {
            if (suppressProfileTracking ||
                autoProfile == AutoTuningProfile.Custom)
            {
                return;
            }
            SetAutoProfile(AutoTuningProfile.Custom);
            HideAutoMenu();
        }

        private void WireProfileTracking()
        {
            EventHandler edited = delegate { MarkCustom(); };
            kvSelect.TextChanged += edited;
            residentSelect.TextChanged += edited;
            specSelect.TextChanged += edited;
            prefillSelect.TextChanged += edited;
            vramInput.TextChanged += edited;
            ramInput.TextChanged += edited;
            expertCacheSelect.TextChanged += edited;
            prefillCpuShareInput.TextChanged += edited;
            adaptSwapsSelect.TextChanged += edited;
            maxRunningInput.TextChanged += edited;
        }

        private void AutoTune(AutoTuningProfile profile)
        {
            AutoTuningPlan plan = AutoTuning.Recommend(source, profile, root,
                EvidenceModelPath, TuningEnvironmentForTests,
                EngineChannelDetector.Detect(root, false));
            if (!plan.CanApply)
            {
                ShowAutoStatus(plan);
                HideAutoMenu();
                return;
            }

            EngineTuning planned = ApplyPlanToCopy(source, plan);
            ApplyTuningToControls(planned, plan.KvResidentTokens);
            SetAutoProfile(profile);
            HideAutoMenu();
            statusLabel.Text = "";
        }

        private void ApplyTuningToControls(EngineTuning target, int autoResTokens = 0)
        {
            suppressProfileTracking = true;
            try
            {
                kvIndex = IndexOf(kvValues, target.Kv);
                EnsureResidentOption(target.KvResidentAuto ? -1 : target.KvResidentTokens);
                residentIndex = museResident ? Math.Max(0, Array.IndexOf(museModes, target.MuseKvResident))
                    : IndexOfResidentForPlan(target.KvResidentTokens, target.KvResidentAuto);
                autoResidentTokens = autoResTokens;

                EnsureSpecOption(target.Spec, target.SuffixDraft);
                specIndex = IndexOfSpec(target.Spec, target.SuffixDraft);

                EnsurePrefillOption(target.Prefill);
                prefillIndex = IndexOfPrefill(target.Prefill);

                drafter = target.Drafter ?? "";
                draftExperts = target.DraftExperts;
                mtpMaxT = target.MtpMaxT;
                mtpWindow = target.MtpWindow;
                residentExperts = supportsExpertCache && target.ResidentExperts;
                adaptSwaps = supportsExpertCache ? target.AdaptSwaps : 0;
                residentBudgetGib = supportsExpertCache ? target.ResidentBudgetGib : 0;
                pleIo = supportsPleIo ? (target.PleIo ?? "direct") : "direct";
                pleInflight = supportsPleInflight ? target.PleInflight : 0;
                conversationCacheMib = target.ConversationCacheMib;
                conversationCacheDiskMib = target.ConversationCacheDiskMib;
                relaxedDrafting = supportsRelaxedDrafting ? target.RelaxedDrafting : 0;
                routePrior = supportsLossyRouting ? (target.RoutePrior ?? "") : "";
                routeTailSkip = supportsLossyRouting ? (target.RouteTailSkip ?? "") : "";
                poolWorkers = target.PoolWorkers;
                conversationSlots = target.ConversationSlots;
                conversationMinFreeMib = target.ConversationMinFreeMib;

                if (expertCacheSelect != null && supportsExpertCache)
                {
                    expertCacheSelect.Text = residentExperts
                        ? UiLanguage.T("常驻内存", "Resident RAM")
                        : UiLanguage.T("文件映射", "File mapping");
                }
                if (adaptSwapsSelect != null && supportsExpertCache)
                {
                    EnsureAdaptSwapOption(adaptSwaps);
                    adaptSwapIndex = Math.Max(0,
                        Array.IndexOf(adaptSwapValues, adaptSwaps));
                    adaptSwapsSelect.Text = adaptSwapLabels[adaptSwapIndex];
                }

                kvSelect.Text = KvLabel(kvIndex);
                residentSelect.Text = ResidentDisplayLabel(residentIndex);
                specSelect.Text = SpecLabel(specIndex);
                prefillSelect.Text = PrefillLabel(prefillIndex);
                vramInput.Text = target.VramReserveMib.ToString(CultureInfo.InvariantCulture);
                ramInput.Text = target.RamReserveMib.ToString(CultureInfo.InvariantCulture);
                maxRunningInput.Text = Math.Max(1, Math.Min(maxRunningLimit, target.MaxRunning))
                    .ToString(CultureInfo.InvariantCulture);
                if (supportsPrefillCpuShare)
                {
                    prefillCpuShareInput.Text = target.PrefillCpuSharePercent
                        .ToString(CultureInfo.InvariantCulture);
                }

                UpdateKvResidentUi();
                UpdatePrefillDetail();
            }
            finally
            {
                suppressProfileTracking = false;
            }
        }

        private void EnsureSpecOption(int spec, int suffix)
        {
            for (int i = 0; i < specValues.Length; i++)
            {
                if (specValues[i] == spec && suffixValues[i] == suffix) return;
            }
            var sList = new List<int>(specValues);
            var sufList = new List<int>(suffixValues);
            var lList = new List<string>(specLabels);
            string prefix = spec < 0 ? UiLanguage.T("跟随引擎", "Follow engine")
                : spec == 0 ? UiLanguage.T("关闭", "Off")
                : UiLanguage.T("自定义 ", "Custom ") + spec + " / " + (suffix > 0 ? suffix.ToString(CultureInfo.InvariantCulture) : "—");
            sList.Add(spec);
            sufList.Add(suffix);
            lList.Add(prefix);
            specValues = sList.ToArray();
            suffixValues = sufList.ToArray();
            specLabels = lList.ToArray();
        }

        private void EnsurePrefillOption(string value)
        {
            string normalized = NormalizePrefill(value);
            for (int i = 0; i < prefillValues.Length; i++)
            {
                if (string.Equals(prefillValues[i], normalized, StringComparison.OrdinalIgnoreCase)) return;
            }
            var list = new List<string>(prefillValues);
            list.Add(normalized);
            prefillValues = list.ToArray();
        }

        private void EnsureResidentOption(int tokens)
        {
            if (tokens <= 0) return;
            if (Array.IndexOf(residentValues, tokens) >= 0) return;
            var list = new List<int>(residentValues);
            list.Add(tokens);
            list.Sort(delegate(int left, int right)
            {
                if (left < 0) return right < 0 ? right.CompareTo(left) : -1;
                if (right < 0) return 1;
                if (left == 0) return right == 0 ? 0 : -1;
                if (right == 0) return 1;
                return left.CompareTo(right);
            });
            residentValues = list.ToArray();
            residentLabels = BuildResidentLabels(residentValues);
        }

        private void EnsureAdaptSwapOption(int swaps)
        {
            if (Array.IndexOf(adaptSwapValues, swaps) >= 0) return;
            var list = new List<int>(adaptSwapValues);
            list.Add(swaps);
            list.Sort();
            adaptSwapValues = list.ToArray();
            adaptSwapLabels = new string[adaptSwapValues.Length];
            for (int i = 0; i < adaptSwapValues.Length; i++)
            {
                adaptSwapLabels[i] = adaptSwapValues[i] == 0
                    ? UiLanguage.T("关闭", "Off")
                    : adaptSwapValues[i].ToString(CultureInfo.InvariantCulture);
            }
        }

        private int IndexOfResidentForPlan(int tokens, bool auto)
        {
            if (auto) return 0;
            if (tokens <= 0) return Math.Min(1, Math.Max(0, residentValues.Length - 1));
            int exact = IndexOfResident(tokens, false);
            if (exact != 0) return exact;

            // The page normally contains every fixed choice; if a model adds a
            // minimum that is not in the list, stay at the closest safe lower
            // ceiling instead of silently switching to "auto".
            int best = 1;
            int bestValue = 0;
            for (int i = 2; i < residentValues.Length; i++)
            {
                if (residentValues[i] > 0 && residentValues[i] <= tokens &&
                    residentValues[i] > bestValue)
                {
                    best = i;
                    bestValue = residentValues[i];
                }
            }
            return best;
        }

        private void ShowAutoStatus(AutoTuningPlan plan)
        {
            if (plan == null)
            {
                ShowStatus(UiLanguage.T("自动调优失败。", "Auto tuning failed."), true);
                return;
            }
            statusLabel.Text = !string.IsNullOrEmpty(plan.Warning)
                ? plan.Warning
                : (plan.Summary ?? "");
            if (plan.Severity == AutoTuningSeverity.Error)
            {
                statusLabel.ForeColor = DashboardPalette.Red;
            }
            else if (plan.Severity == AutoTuningSeverity.Notice)
            {
                statusLabel.ForeColor = DashboardPalette.Warning;
            }
            else
            {
                statusLabel.ForeColor = DashboardPalette.Green;
            }
        }

        private void ResetDefaults()
        {
            EngineTuning defaults = EngineTuning.CreateDefaults(root, modelPath, modelAlias);
            ApplyTuningToControls(defaults, 0);
            SetAutoProfile(DetectInitialAutoProfile(defaults));
            HideAutoMenu();
            ShowStatus(UiLanguage.T("已恢复默认值，点击“应用并返回”暂存修改。",
                "Defaults restored. Click Apply & back to stage changes."), false);
        }

        private void ShowStatus(string text, bool error)
        {
            statusLabel.Text = text;
            statusLabel.ForeColor = error
                ? DashboardPalette.Red
                : Color.FromArgb(126, 139, 153);
        }

        private bool TryReadNumericInputs(out int vram, out int ram,
            out int maxRunning, out int prefillCpuShare)
        {
            vram = 0;
            ram = 0;
            maxRunning = 1;
            prefillCpuShare = 0;
            if (!int.TryParse(vramInput.Text.Trim(), out vram) || vram < 0 || vram > 4096)
            {
                ShowStatus(UiLanguage.T("显存预留请输入 0–4096 MiB。",
                    "VRAM reserve must be 0–4096 MiB."), true);
                return false;
            }
            if (!int.TryParse(ramInput.Text.Trim(), out ram) || ram < 0 || ram > 32768)
            {
                ShowStatus(UiLanguage.T("内存预留请输入 0–32768 MiB。",
                    "RAM reserve must be 0–32768 MiB."), true);
                return false;
            }
            if (!int.TryParse(maxRunningInput.Text.Trim(), out maxRunning) ||
                maxRunning < 1 || maxRunning > maxRunningLimit)
            {
                ShowStatus(UiLanguage.T("最大并发请输入 1–" + maxRunningLimit + "。",
                    "Max running must be 1–" + maxRunningLimit + "."), true);
                return false;
            }
            if (supportsPrefillCpuShare &&
                (!int.TryParse(prefillCpuShareInput.Text.Trim(), out prefillCpuShare) ||
                    prefillCpuShare < 0 || prefillCpuShare > 100))
            {
                ShowStatus(UiLanguage.T("预填充 CPU 分担请输入 0–100。", "Prefill CPU share must be 0–100."), true);
                prefillCpuShareInput.Focus();
                return false;
            }
            return true;
        }

        private void ExportTuningJson()
        {
            int vram, ram, maxRunning, prefillCpuShare;
            if (!TryReadNumericInputs(out vram, out ram, out maxRunning, out prefillCpuShare))
            {
                return;
            }
            EngineTuning current = ReadValues(vram, ram, maxRunning, prefillCpuShare);
            string baseName = string.IsNullOrWhiteSpace(modelAlias)
                ? (modelInfo != null && !string.IsNullOrWhiteSpace(modelInfo.Name) ? modelInfo.Name : "tuning")
                : modelAlias;
            foreach (char invalid in Path.GetInvalidFileNameChars())
            {
                baseName = baseName.Replace(invalid, '-');
            }
            using (var dialog = new SaveFileDialog())
            {
                dialog.Title = UiLanguage.T("导出性能参数 (JSON)", "Export performance tuning (JSON)");
                dialog.Filter = UiLanguage.T("JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                    "JSON files (*.json)|*.json|All files (*.*)|*.*");
                dialog.DefaultExt = "json";
                dialog.AddExtension = true;
                dialog.FileName = "basalt-tuning-" + baseName + ".json";
                if (dialog.ShowDialog(UiPrompt.TopOwner(this)) != DialogResult.OK) return;
                try
                {
                    File.WriteAllText(dialog.FileName, current.ExportJson(), new UTF8Encoding(false));
                    statusLabel.Text = UiLanguage.T(
                        "已导出全部性能参数至：" + Path.GetFileName(dialog.FileName),
                        "Exported tuning parameters to: " + Path.GetFileName(dialog.FileName));
                    statusLabel.ForeColor = DashboardPalette.Green;
                }
                catch (Exception ex)
                {
                    ShowStatus(UiLanguage.T("导出失败：", "Export failed: ") + ex.Message, true);
                }
            }
        }

        private void ImportTuningJson()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = UiLanguage.T("导入性能参数 (JSON)", "Import performance tuning (JSON)");
                dialog.Filter = UiLanguage.T("JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                    "JSON files (*.json)|*.json|All files (*.*)|*.*");
                dialog.CheckFileExists = true;
                if (dialog.ShowDialog(UiPrompt.TopOwner(this)) != DialogResult.OK) return;
                try
                {
                    string json = File.ReadAllText(dialog.FileName, Encoding.UTF8);
                    int vram, ram, maxRunning, prefillCpuShare;
                    EngineTuning baseline = TryReadNumericInputs(out vram, out ram, out maxRunning, out prefillCpuShare)
                        ? ReadValues(vram, ram, maxRunning, prefillCpuShare)
                        : source.Copy();
                    EngineTuning imported;
                    int adaptedCount;
                    string error;
                    if (!EngineTuning.ImportJson(json, baseline, out imported, out adaptedCount, out error))
                    {
                        ShowStatus(error, true);
                        return;
                    }
                    ApplyTuningToControls(imported, 0);
                    SetAutoProfile(DetectInitialAutoProfile(imported));
                    HideAutoMenu();
                    if (adaptedCount > 0)
                    {
                        statusLabel.Text = string.Format(
                            UiLanguage.T("已导入参数（{0} 项按当前模型边界自动适配），点击“应用并返回”生效。",
                                "Imported ({0} items adapted to this model); click Apply & back."),
                            adaptedCount.ToString(CultureInfo.InvariantCulture));
                        statusLabel.ForeColor = DashboardPalette.Warning;
                    }
                    else
                    {
                        statusLabel.Text = UiLanguage.T(
                            "已导入全部性能参数，点击“应用并返回”暂存修改。",
                            "Imported all tuning parameters; click Apply & back to stage.");
                        statusLabel.ForeColor = DashboardPalette.Green;
                    }
                }
                catch (Exception ex)
                {
                    ShowStatus(UiLanguage.T("导入失败：", "Import failed: ") + ex.Message, true);
                }
            }
        }

        private void SaveAndClose()
        {
            int vram, ram, maxRunning, prefillCpuShare;
            if (!TryReadNumericInputs(out vram, out ram, out maxRunning, out prefillCpuShare))
            {
                return;
            }
            EditedValues = ReadValues(vram, ram, maxRunning, prefillCpuShare);
            // C3: only stage the profile label here. The wizard commits it in
            // ApplyConfiguration after the edited tuning has been saved, so
            // cancelling or rolling back the outer wizard leaves preferences
            // untouched.
            StagedAutoProfile = ProfileKey(autoProfile);
            StagedAutoProfileTuning = EditedValues.Copy();
            DialogResult = DialogResult.OK;
            Close();
        }

        private static string ProfileKey(AutoTuningProfile profile)
        {
            if (profile == AutoTuningProfile.Quality) return "quality";
            if (profile == AutoTuningProfile.Speed) return "speed";
            if (profile == AutoTuningProfile.Custom) return "custom";
            return "balanced";
        }

        private EngineTuning ReadValues(int vram, int ram, int maxRunning, int prefillCpuShare)
        {
            var tuning = source.Copy();
            tuning.ModelAlias = modelAlias;
            tuning.ModelInfo = modelInfo;
            tuning.Kv = kvValues[Math.Max(0, Math.Min(kvValues.Length - 1, kvIndex))];
            tuning.VramReserveMib = vram;
            tuning.RamReserveMib = ram;
            tuning.Spec = specValues[Math.Max(0, Math.Min(specValues.Length - 1, specIndex))];
            tuning.SuffixDraft = suffixValues[Math.Max(0, Math.Min(suffixValues.Length - 1, specIndex))];
            tuning.Prefill = supportsPrefill
                ? prefillValues[Math.Max(0, Math.Min(prefillValues.Length - 1, prefillIndex))]
                : "auto";
            tuning.MaxRunning = maxRunning;
            tuning.PrefillCpuSharePercent = supportsPrefillCpuShare ? prefillCpuShare : 0;
            tuning.SupportsPrefillCpuShare = supportsPrefillCpuShare;
            if (museResident) tuning.MuseKvResident = museModes[residentIndex];
            tuning.KvResidentAuto = !museResident && residentIndex == 0;
            tuning.KvResidentTokens = museResident ? 0 : residentIndex == 0
                ? -1
                : residentValues[Math.Max(0, Math.Min(residentValues.Length - 1, residentIndex))];
            tuning.Drafter = drafter;
            tuning.DraftExperts = draftExperts;
            tuning.MtpMaxT = mtpMaxT;
            tuning.MtpWindow = mtpWindow;
            tuning.ResidentExperts = residentExperts;
            tuning.AdaptSwaps = adaptSwaps;
            tuning.ResidentBudgetGib = residentBudgetGib;
            tuning.PleIo = pleIo;
            tuning.PleInflight = pleInflight;
            tuning.ConversationCacheMib = conversationCacheMib;
            tuning.ConversationCacheDiskMib = conversationCacheDiskMib;
            tuning.RelaxedDrafting = supportsRelaxedDrafting ? relaxedDrafting : 0;
            tuning.RoutePrior = supportsLossyRouting ? (routePrior ?? "") : "";
            tuning.RouteTailSkip = supportsLossyRouting ? (routeTailSkip ?? "") : "";
            tuning.PoolWorkers = poolWorkers;
            tuning.ConversationSlots = conversationSlots;
            tuning.ConversationMinFreeMib = conversationMinFreeMib;
            tuning.SupportsExpertCache = supportsExpertCache;
            tuning.SupportsPleIo = supportsPleIo;
            tuning.SupportsPleInflight = supportsPleInflight;
            tuning.SupportsConversationCache = supportsConversationCache;
            tuning.SupportsRelaxedDrafting = supportsRelaxedDrafting;
            tuning.SupportsLossyRouting = supportsLossyRouting;

            return tuning;
        }

        private static string NormalizePrefill(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "auto";
            }
            string text = value.Trim();
            if (string.Equals(text, "auto", StringComparison.OrdinalIgnoreCase))
            {
                return "auto";
            }
            if (text.StartsWith("auto:", StringComparison.OrdinalIgnoreCase))
            {
                string suffix = text.Substring(5).Trim();
                int tokens;
                if (int.TryParse(suffix, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out tokens) && tokens > 0)
                {
                    return "auto:" + tokens.ToString(CultureInfo.InvariantCulture);
                }
            }
            int fixedValue;
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out fixedValue) && fixedValue > 0)
            {
                return fixedValue.ToString(CultureInfo.InvariantCulture);
            }
            return "auto";
        }

        private static int IndexOf(string[] values, string value)
        {
            for (int i = 0; i < values.Length; i++)
            {
                if (string.Equals(values[i], value, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return 0;
        }

        /// <summary>
        /// The built-in prefill choices plus the value already stored in the
        /// preset. A fixed 12288 (hand-edited or from an older build) must stay
        /// visible and be saved back unchanged instead of turning into
        /// "dynamic" merely because it is not one of the seven defaults.
        /// </summary>
        private static string[] BuildPrefillValues(string current)
        {
            var list = new List<string>(PrefillBaseValues);
            string normalized = NormalizePrefill(current);
            int existing = list.FindIndex(x => string.Equals(x, normalized,
                StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                return list.ToArray();
            }
            if (normalized.StartsWith("auto:", StringComparison.OrdinalIgnoreCase))
            {
                int insertAt = 1;
                for (int i = 1; i < list.Count; i++)
                {
                    if (!list[i].StartsWith("auto:", StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                    insertAt = i + 1;
                }
                list.Insert(insertAt, normalized);
            }
            else
            {
                int value;
                int insertAt = list.Count;
                if (int.TryParse(normalized, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out value))
                {
                    for (int i = 4; i < list.Count; i++)
                    {
                        int candidate;
                        if (int.TryParse(list[i], NumberStyles.Integer,
                                CultureInfo.InvariantCulture, out candidate) && candidate > value)
                        {
                            insertAt = i;
                            break;
                        }
                    }
                }
                list.Insert(insertAt, normalized);
            }
            return list.ToArray();
        }

        private int IndexOfPrefill(string value)
        {
            string normalized = NormalizePrefill(value);
            for (int i = 0; i < prefillValues.Length; i++)
            {
                if (string.Equals(prefillValues[i], normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return 0;
        }

        private int IndexOfSpec(int spec, int suffix)
        {
            for (int i = 0; i < specValues.Length; i++)
            {
                if (specValues[i] == spec && suffixValues[i] == suffix)
                {
                    return i;
                }
            }
            return 0;
        }

        private string KvLabel(int index)
        {
            int normalized = Math.Max(0, Math.Min(kvLabels.Length - 1, index));
            return kvLabels[normalized];
        }

        private string SpecLabel(int index)
        {
            return specLabels[Math.Max(0, Math.Min(specLabels.Length - 1, index))];
        }

        private string PrefillLabel(int index)
        {
            if (!supportsPrefill)
            {
                return UiLanguage.T("不可用", "Unavailable");
            }
            int normalized = Math.Max(0, Math.Min(prefillValues.Length - 1, index));
            string value = prefillValues[normalized];
            if (string.Equals(value, "auto", StringComparison.OrdinalIgnoreCase))
            {
                return UiLanguage.English ? "Dynamic" : "动态分配";
            }
            if (value.StartsWith("auto:", StringComparison.OrdinalIgnoreCase))
            {
                string tokens = TokenLabel(int.Parse(value.Substring(5),
                    CultureInfo.InvariantCulture));
                return UiLanguage.English
                    ? "Auto ≤ " + tokens
                    : "自动上限 " + tokens;
            }
            string fixedTokens = TokenLabel(int.Parse(value,
                CultureInfo.InvariantCulture));
            return UiLanguage.English
                ? "Fixed " + fixedTokens
                : "固定 " + fixedTokens;
        }

        private string[] PrefillLabelsForMenu()
        {
            var labels = new string[prefillValues.Length];
            for (int i = 0; i < labels.Length; i++)
            {
                labels[i] = PrefillLabel(i);
            }
            return labels;
        }

        private void UpdatePrefillDetail()
        {
            if (prefillDetailLabel == null)
            {
                return;
            }
            if (!supportsPrefill)
            {
                prefillDetailLabel.Text = UiLanguage.T("仅 Qwen4 / Flash-Next 支持",
                    "Qwen4 / Flash-Next only");
                return;
            }
            string value = prefillValues[Math.Max(0, Math.Min(
                prefillValues.Length - 1, prefillIndex))];
            if (string.Equals(value, "auto", StringComparison.OrdinalIgnoreCase))
            {
                prefillDetailLabel.Text = UiLanguage.T("按长度/显存动态分配",
                    "Dynamic by length/VRAM");
            }
            else if (value.StartsWith("auto:", StringComparison.OrdinalIgnoreCase))
            {
                prefillDetailLabel.Text = UiLanguage.T("自动分块，限制单块上限",
                    "Auto chunks, capped");
            }
            else
            {
                prefillDetailLabel.Text = UiLanguage.T("固定分块，方便对比",
                    "Fixed chunk");
            }
        }

        private async void OpenAdvanced()
        {
            if (advancedButton == null || !advancedButton.Enabled)
            {
                return;
            }
            using (var dialog = new AdvancedTuningForm(modelInfo, drafter,
                draftExperts, mtpMaxT, mtpWindow, residentExperts, adaptSwaps,
                residentBudgetGib, pleIo, pleInflight, conversationCacheMib,
                conversationCacheDiskMib, modelInfo != null && modelInfo.HasDmtp &&
                    EngineCapabilities.SupportsDmtp(root), root,
                poolWorkers, conversationSlots, conversationMinFreeMib,
                specValues[Math.Max(0, Math.Min(specValues.Length - 1, specIndex))],
                relaxedDrafting, routePrior, routeTailSkip))
            {
                DialogResult advancedResult;
                ControlForm host = WindowHost;
                if (host != null && !host.IsDisposed)
                    advancedResult = await host.ShowTransientPageForResultAsync(dialog,
                        UiLanguage.T("高级参数", "Advanced tuning"));
                else
                    advancedResult = dialog.ShowDialog(UiPrompt.TopOwner(this));
                if (advancedResult == DialogResult.OK)
                {
                    int nextAdaptSwaps = supportsExpertCache ? dialog.AdaptSwapsValue : 0;
                    bool changed =
                        !string.Equals(drafter ?? "", dialog.DrafterValue ?? "", StringComparison.OrdinalIgnoreCase) ||
                        draftExperts != dialog.DraftExpertsValue ||
                        mtpMaxT != dialog.MtpMaxTValue ||
                        mtpWindow != dialog.MtpWindowValue ||
                        residentExperts != dialog.ResidentExpertsValue ||
                        adaptSwaps != nextAdaptSwaps ||
                        residentBudgetGib != dialog.ResidentBudgetGibValue ||
                        !string.Equals(pleIo ?? "direct", dialog.PleIoValue ?? "direct", StringComparison.OrdinalIgnoreCase) ||
                        pleInflight != dialog.PleInflightValue ||
                        conversationCacheMib != dialog.ConversationCacheMibValue ||
                        conversationCacheDiskMib != dialog.ConversationCacheDiskMibValue ||
                        poolWorkers != dialog.PoolWorkersValue ||
                        conversationSlots != dialog.ConversationSlotsValue ||
                        conversationMinFreeMib != dialog.ConversationMinFreeMibValue ||
                        Math.Abs(relaxedDrafting - dialog.RelaxedDraftingValue) >= 0.001 ||
                        !string.Equals(routePrior ?? "", dialog.RoutePriorValue ?? "", StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(routeTailSkip ?? "", dialog.RouteTailSkipValue ?? "", StringComparison.OrdinalIgnoreCase);

                    drafter = dialog.DrafterValue;
                    draftExperts = dialog.DraftExpertsValue;
                    mtpMaxT = dialog.MtpMaxTValue;
                    mtpWindow = dialog.MtpWindowValue;
                    residentExperts = dialog.ResidentExpertsValue;
                    adaptSwaps = nextAdaptSwaps;
                    residentBudgetGib = dialog.ResidentBudgetGibValue;
                    pleIo = dialog.PleIoValue;
                    pleInflight = dialog.PleInflightValue;
                    conversationCacheMib = dialog.ConversationCacheMibValue;
                    conversationCacheDiskMib = dialog.ConversationCacheDiskMibValue;
                    poolWorkers = dialog.PoolWorkersValue;
                    conversationSlots = dialog.ConversationSlotsValue;
                    conversationMinFreeMib = dialog.ConversationMinFreeMibValue;
                    relaxedDrafting = dialog.RelaxedDraftingValue;
                    routePrior = dialog.RoutePriorValue ?? "";
                    routeTailSkip = dialog.RouteTailSkipValue ?? "";

                    suppressProfileTracking = true;
                    try
                    {
                        expertCacheSelect.Text = residentExperts
                            ? UiLanguage.T("常驻内存", "Resident RAM")
                            : UiLanguage.T("文件映射", "File mapping");
                        EnsureAdaptSwapOption(adaptSwaps);
                        adaptSwapIndex = Math.Max(0,
                            Array.IndexOf(adaptSwapValues, adaptSwaps));
                        adaptSwapsSelect.Text = adaptSwapLabels[adaptSwapIndex];
                    }
                    finally
                    {
                        suppressProfileTracking = false;
                    }
                    if (changed)
                    {
                        MarkCustom();
                    }
                }
            }
        }

        private string ResidentDisplayLabel(int index)
        {
            if (museResident) return museLabels[index];
            int normalized = Math.Max(0, Math.Min(residentLabels.Length - 1, index));
            if (normalized == 0)
            {
                return UiLanguage.English ? "Dynamic" : "动态分配";
            }
            return ResidentLabel(normalized);
        }

        private string ResidentLabel(int index)
        {
            int normalized = Math.Max(0, Math.Min(residentLabels.Length - 1, index));
            if (normalized == 0)
            {
                return UiLanguage.English ? "Dynamic" : "动态分配";
            }
            if (normalized == 1)
            {
                return UiLanguage.T("关闭", "Off");
            }
            return TokenLabel(residentValues[normalized]);
        }

        private string[] ResidentLabelsForMenu()
        {
            var labels = new string[residentLabels.Length];
            for (int i = 0; i < labels.Length; i++)
            {
                labels[i] = ResidentLabel(i);
            }
            return labels;
        }

        private string[] ResidentDetails()
        {
            int precisionIndex = Math.Max(0, Math.Min(kvValues.Length - 1, kvIndex));
            string precision = kvValues[precisionIndex];
            string vram = GpuMemory.FormatVram(GpuMemory.TotalMib(modelInfo));
            var details = new string[residentValues.Length];
            for (int i = 0; i < details.Length; i++)
            {
                if (i == 0)
                {
                    details[i] = UiLanguage.English
                        ? vram + "; single-item suggestion from main-card VRAM tier"
                        : vram + "，按主显卡档位的单项建议上限";
                }
                else if (i == 1)
                {
                    details[i] = UiLanguage.T("不预留 KV 驻留", "No resident KV");
                }
                else
                {
                    int mib = GpuMemory.EstimatedKvResidentMib(residentValues[i],
                        precision, modelInfo);
                    details[i] = mib > 0
                        ? (UiLanguage.English ? "~" : "约 ") + mib + " MiB main-model KV (" +
                            precision + ")"
                        : UiLanguage.English
                            ? TokenLabel(residentValues[i]) + " positions (no layer count)"
                            : TokenLabel(residentValues[i]) + " 个位置（缺少模型层数）";
                }
            }
            return details;
        }

        private int EffectiveResidentTokens()
        {
            if (residentIndex <= 0)
            {
                return GpuMemory.RecommendKvResidentTokens(
                    kvValues[Math.Max(0, Math.Min(kvValues.Length - 1, kvIndex))], modelInfo);
            }
            return residentValues[Math.Max(0, Math.Min(residentValues.Length - 1, residentIndex))];
        }

        private bool ResidentUsable()
        {
            string precision = kvValues[Math.Max(0, Math.Min(kvValues.Length - 1, kvIndex))];
            return modelInfo != null && modelInfo.Valid &&
                BasaltModelInspector.CanUseKvResident(modelInfo, precision);
        }

        private void UpdateKvResidentUi()
        {
            if (residentSelect == null)
            {
                return;
            }
            string precision = kvValues[Math.Max(0, Math.Min(kvValues.Length - 1, kvIndex))];
            bool packed = BasaltModelInspector.IsPackedKv(precision);
            bool usable = museResident ? EngineTuning.SupportsMuseResident(root) : ResidentUsable();
            residentSelect.Enabled = usable;
            residentSelect.Cursor = usable ? Cursors.Hand : Cursors.Default;
            residentSelect.Text = usable
                ? ResidentDisplayLabel(residentIndex)
                : packed
                    ? UiLanguage.T("此精度不支持驻留", "Not with this KV layout")
                    : UiLanguage.T("该模型不支持", "Not supported");
            UpdateResidentDetail();
        }

        private void UpdateResidentDetail()
        {
            if (residentDetailLabel == null)
            {
                return;
            }
            string precision = kvValues[Math.Max(0, Math.Min(kvValues.Length - 1, kvIndex))];
            if (museResident)
            {
                residentDetailLabel.Text = residentSelect.Enabled ? museDetails[residentIndex]
                    : UiLanguage.T("引擎未声明支持", "Engine support unknown");
                residentDetailLabel.ForeColor = DashboardPalette.Muted;
                return;
            }
            if (!ResidentUsable())
            {
                residentDetailLabel.Text = BasaltModelInspector.IsPackedKv(precision)
                    ? UiLanguage.T("该模型此精度不支持 KV 驻留", "This model cannot pin this KV layout")
                    : UiLanguage.T("该模型不支持 KV 驻留", "KV resident not supported");
                residentDetailLabel.ForeColor = DashboardPalette.Muted;
                return;
            }
            int tokens = EffectiveResidentTokens();
            if (tokens <= 0)
            {
                residentDetailLabel.Text = UiLanguage.T("不预留 KV 驻留", "No resident KV");
                residentDetailLabel.ForeColor = DashboardPalette.Muted;
                return;
            }
            int normalized = Math.Max(0, Math.Min(residentLabels.Length - 1, residentIndex));
            if (normalized == 1)
            {
                residentDetailLabel.Text = UiLanguage.T("不预留 KV 驻留",
                    "No resident KV");
                return;
            }
            int mib = GpuMemory.EstimatedKvResidentMib(tokens, precision, modelInfo);
            string amount = mib > 0
                ? (UiLanguage.English ? "~" : "约 ") + mib + " MiB"
                : UiLanguage.English
                    ? tokens + " positions"
                    : tokens + " 个位置";
            if (normalized == 0)
            {
                residentDetailLabel.Text = GpuMemory.FormatVram(GpuMemory.TotalMib(modelInfo)) +
                    UiLanguage.T(" · 按主显卡档位推荐上限", " · main-card tier suggestion");
                return;
            }
            bool autoSelected = autoResidentTokens > 0 && tokens == autoResidentTokens;
            int recommendedFloor = GpuMemory.RecommendKvResidentTokens(precision, modelInfo);
            double totalRamMib = 0;
            double freeRamMib = 0;
            SystemMemory.TryRead(out totalRamMib, out freeRamMib);
            int safeCeiling = ResidentSafeCeiling(source, precision, recommendedFloor,
                GpuMemory.CachedReadings(), totalRamMib);
            bool aboveRecommended = !autoSelected && safeCeiling > 0 && tokens > safeCeiling;
            string text = amount + (mib > 0
                ? UiLanguage.T(" 主模型 KV", " KV")
                : "");
            if (modelInfo != null && modelInfo.Valid &&
                string.Equals((modelInfo.Architecture ?? "").Trim(), "qwen35",
                    StringComparison.OrdinalIgnoreCase) &&
                GpuCardPreferenceCount() >= 2)
            {
                // Qwen3.8-27B refuses a partial residency on a peer pair; the
                // launcher drops the flag at start when it is below the
                // preset's context, so say why before the user saves it.
                text += UiLanguage.T(" · 多卡需整段", " · full 2 cards");
            }
            else if (modelInfo != null && modelInfo.Valid &&
                string.Equals((modelInfo.Architecture ?? "").Trim(), "qwen4exp",
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals((precision ?? "").Trim(), "k8v4",
                    StringComparison.OrdinalIgnoreCase))
            {
                // k8v4 streams from pinned RAM but has no shared-window
                // kernel; the slots take turns (official model guide).
                text += UiLanguage.T(" · 槽位轮流，速度略降", " · slots take turns");
            }
            else if (aboveRecommended)
            {
                text += UiLanguage.T(" · 偏高", " · high");
            }
            residentDetailLabel.Text = text;
            residentDetailLabel.ForeColor = aboveRecommended
                ? DashboardPalette.Red
                : DashboardPalette.Muted;
        }

        /// <summary>
        /// Highest KV residency that auto tuning recommends for the selected
        /// precision. Balanced can recommend a larger window than the legacy
        /// VRAM-tier table (for example 128K int8 on a 16GB card with 48GB RAM),
        /// so a saved auto recommendation must not be flagged as high.
        /// </summary>
        internal static int ResidentSafeCeiling(EngineTuning baseline, string precision,
            int fallback, IList<GpuReading> gpus, double totalRamMib)
        {
            int ceiling = fallback;
            if (baseline == null)
            {
                return ceiling;
            }
            AutoTuningProfile[] profiles =
            {
                AutoTuningProfile.Quality,
                AutoTuningProfile.Balanced,
                AutoTuningProfile.Speed
            };
            foreach (AutoTuningProfile profile in profiles)
            {
                try
                {
                    AutoTuningPlan plan = gpus != null
                        ? AutoTuning.Recommend(baseline, gpus, totalRamMib, profile)
                        : AutoTuning.Recommend(baseline, profile);
                    if (plan != null && plan.CanApply &&
                        string.Equals(plan.Kv, precision, StringComparison.OrdinalIgnoreCase) &&
                        plan.KvResidentTokens > ceiling)
                    {
                        ceiling = plan.KvResidentTokens;
                    }
                }
                catch
                {
                }
            }
            return ceiling;
        }

        private static int GpuCardPreferenceCount()
        {
            string raw = LauncherStorage.ReadValue(
                LauncherStorage.PrefsReadPath, "gpu_cards");
            if (string.IsNullOrWhiteSpace(raw)) return 0;
            int count = 0;
            foreach (string part in raw.Split(new[] { ',', ' ', ';' },
                         StringSplitOptions.RemoveEmptyEntries))
            {
                int card;
                if (int.TryParse(part.Trim(), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out card) && card >= 0)
                {
                    count++;
                }
            }
            return count;
        }

        private static int[] WithSelectedResident(int[] values, EngineTuning tuning)
        {
            if (tuning == null || tuning.KvResidentAuto || tuning.KvResidentTokens <= 0 ||
                Array.IndexOf(values, tuning.KvResidentTokens) >= 0)
            {
                return values;
            }
            // Keep a value that is not one of the presets visible, rather than
            // silently falling back to "dynamic" on the next open.
            var list = new List<int>(values);
            list.Add(tuning.KvResidentTokens);
            list.Sort(delegate(int left, int right)
            {
                if (left < 0) return right < 0 ? right.CompareTo(left) : -1;
                if (right < 0) return 1;
                if (left == 0) return right == 0 ? 0 : -1;
                if (right == 0) return 1;
                return right.CompareTo(left);
            });
            return list.ToArray();
        }

        private int IndexOfResident(int tokens, bool auto)
        {
            if (auto)
            {
                return 0;
            }
            if (tokens <= 0)
            {
                return 1;
            }
            for (int i = 2; i < residentValues.Length; i++)
            {
                if (residentValues[i] == tokens)
                {
                    return i;
                }
            }
            return 0;
        }

        private static string TokenLabel(int tokens)
        {
            if (tokens <= 0) return UiLanguage.T("关闭", "Off");
            if (tokens >= 1048576) return "1M";
            if (tokens % 1024 != 0) return tokens.ToString(CultureInfo.InvariantCulture);
            return (tokens / 1024) + "K";
        }

        private static string[] BuildKvValues(BasaltModelInfo info)
        {
            string[] supported = BasaltModelInspector.SupportedKvValues(info);
            var ordered = new List<string>();
            foreach (string candidate in KvOrder)
            {
                if (Array.FindIndex(supported, x => string.Equals(x, candidate,
                        StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    ordered.Add(candidate);
                }
            }
            foreach (string candidate in supported)
            {
                if (ordered.FindIndex(x => string.Equals(x, candidate,
                        StringComparison.OrdinalIgnoreCase)) < 0)
                {
                    ordered.Add(candidate);
                }
            }
            return ordered.ToArray();
        }

        private static string[] BuildKvLabels(string[] values)
        {
            var labels = new string[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                labels[i] = KvLabelFor(values[i]);
            }
            return labels;
        }

        private static string KvLabelFor(string value)
        {
            bool en = UiLanguage.English;
            switch ((value ?? "").Trim().ToLowerInvariant())
            {
                case "int8": return en ? "int8" : "int8 推荐";
                case "fp16": return en ? "fp16" : "fp16 更高质量";
                case "fp8": return en ? "fp8" : "fp8 省显存";
                case "nvfp4": return en ? "nvfp4" : "nvfp4 更省显存";
                case "q4_0": return en ? "q4_0" : "q4_0 更省显存";
                case "k8v4": return en ? "k8v4" : "k8v4 实验";
                case "k8v5": return en ? "k8v5" : "k8v5 实验";
                default: return value ?? "";
            }
        }

        private static string KvDetail(string value)
        {
            switch ((value ?? "").Trim().ToLowerInvariant())
            {
                case "int8": return UiLanguage.T("质量与显存平衡", "Balanced quality and VRAM");
                case "fp16": return UiLanguage.T("质量更高，显存占用更多", "Higher quality, more VRAM");
                case "fp8": return UiLanguage.T("8-bit 浮点，更省显存", "8-bit float, less VRAM");
                case "nvfp4": return UiLanguage.T("4-bit 打包，显著省显存", "4-bit packed, much less VRAM");
                case "q4_0": return UiLanguage.T("4-bit 旋转量化，更省显存", "4-bit rotated, less VRAM");
                case "k8v4": return UiLanguage.T("K int8 + V 4-bit，实验项", "K int8 + V 4-bit, experimental");
                case "k8v5": return UiLanguage.T("K/V 混合量化，实验项", "K/V hybrid quantization, experimental");
                default: return "";
            }
        }

        private static int[] BuildResidentValues(BasaltModelInfo info)
        {
            var values = new List<int> { -1, 0 };
            if (info == null || !info.Valid || !BasaltModelInspector.SupportsKvResident(info))
            {
                return values.ToArray();
            }
            int minimum = BasaltModelInspector.MinKvResident(info);
            foreach (int candidate in ResidentFixed)
            {
                if (candidate < minimum) continue;
                if (!values.Contains(candidate)) values.Add(candidate);
            }
            if (minimum > 0 && !values.Contains(minimum))
            {
                values.Insert(2, minimum);
            }
            return values.ToArray();
        }

        private static string[] BuildResidentLabels(int[] values)
        {
            var labels = new string[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] < 0)
                {
                    labels[i] = UiLanguage.English ? "Dynamic" : "动态分配";
                }
                else if (values[i] == 0)
                {
                    labels[i] = UiLanguage.T("关闭", "Off");
                }
                else
                {
                    labels[i] = TokenLabel(values[i]);
                }
            }
            return labels;
        }

        internal static void BuildSpecOptions(EngineTuning tuning, BasaltModelInfo info,
            List<int> specs, List<int> suffixes, List<string> labels)
        {
            bool hasDrafter = info != null && info.Valid && info.HasDrafter;
            if (!hasDrafter)
            {
                specs.Add(0);
                suffixes.Add(0);
                // Matches the sibling "Prefill 分块" placeholder when a model has no
                // drafter, and fits the narrow select without ellipsis.
                labels.Add(UiLanguage.T("不可用", "Unavailable"));
                return;
            }
            specs.Add(0);
            suffixes.Add(0);
            labels.Add(UiLanguage.T("关闭", "Off"));

            AddSpecOption(specs, suffixes, labels, -1, 0,
                UiLanguage.T("跟随引擎 ", "Follow engine "));
            labels[labels.Count - 1] = UiLanguage.T("跟随引擎", "Follow engine");

            int defaultSpec = BasaltModelInspector.DefaultSpec(info);
            int defaultSuffix = BasaltModelInspector.DefaultSuffix(info);
            if (defaultSpec > 0)
            {
                // The console's suggested window is a fixed value and can
                // differ from the engine's own default (e.g. Gemma 4 vs 7).
                // Name it "fixed window" so it is not mistaken for "auto".
                AddSpecOption(specs, suffixes, labels, defaultSpec, defaultSuffix,
                    UiLanguage.T("固定窗口 ", "Fixed "));
            }
            else
            {
                // GLM's next-n block is off by default; make the opt-in clear.
                int optIn = string.Equals((info.Architecture ?? "").Trim(), "glm5next",
                    StringComparison.OrdinalIgnoreCase) ? 5 : 6;
                AddSpecOption(specs, suffixes, labels, optIn, 0,
                    UiLanguage.T("开启 ", "On "));
            }

            if (defaultSpec > 0)
            {
                int speedSuffix = BasaltModelInspector.SupportsSuffixDraft(info)
                    ? Math.Max(defaultSuffix, 4)
                    : defaultSuffix;
                if (speedSuffix > defaultSuffix)
                {
                    AddSpecOption(specs, suffixes, labels, defaultSpec, speedSuffix,
                        UiLanguage.T("速度 ", "Speed "));
                }
                if (defaultSpec > 8)
                {
                    AddSpecOption(specs, suffixes, labels, 8, defaultSuffix,
                        UiLanguage.T("主流 ", "Mainstream "));
                    if (speedSuffix > defaultSuffix)
                    {
                        AddSpecOption(specs, suffixes, labels, 8, speedSuffix,
                            UiLanguage.T("速度 ", "Speed "));
                    }
                }
                if (defaultSpec > 4)
                {
                    AddSpecOption(specs, suffixes, labels, 4, defaultSuffix,
                        UiLanguage.T("平衡 ", "Balanced "));
                    if (speedSuffix > defaultSuffix)
                    {
                        AddSpecOption(specs, suffixes, labels, 4, speedSuffix,
                            UiLanguage.T("速度 ", "Speed "));
                    }
                }
                if (defaultSpec > 2)
                {
                    AddSpecOption(specs, suffixes, labels, 2, defaultSuffix,
                        UiLanguage.T("质量 ", "Quality "));
                }
            }

            int ceiling = BasaltModelInspector.MaxSpec(info);
            int aggressive = defaultSpec > 0 && ceiling > defaultSpec
                ? Math.Min(ceiling, defaultSpec + 4)
                : 0;
            if (defaultSpec > 0 && aggressive > defaultSpec)
            {
                int aggressiveSuffix = BasaltModelInspector.SupportsSuffixDraft(info) ? 4 : 0;
                AddSpecOption(specs, suffixes, labels, aggressive, aggressiveSuffix,
                    UiLanguage.T("激进 ", "Aggressive "));
            }

            if (!ContainsSpec(specs, suffixes, tuning.Spec, tuning.SuffixDraft))
            {
                AddSpecOption(specs, suffixes, labels, tuning.Spec, tuning.SuffixDraft,
                    UiLanguage.T("当前 ", "Current "));
            }
        }

        private static void AddSpecOption(List<int> specs, List<int> suffixes,
            List<string> labels, int spec, int suffix, string prefix)
        {
            if (ContainsSpec(specs, suffixes, spec, suffix)) return;
            specs.Add(spec);
            suffixes.Add(suffix);
            labels.Add(prefix + spec + " / " + (suffix > 0 ? suffix.ToString() : "—"));
        }

        private static bool ContainsSpec(List<int> specs, List<int> suffixes, int spec, int suffix)
        {
            for (int i = 0; i < specs.Count; i++)
            {
                if (specs[i] == spec && suffixes[i] == suffix) return true;
            }
            return false;
        }

        internal static string SpecDetail(int spec, int suffix)
        {
            if (spec < 0) return UiLanguage.T("不写入 spec，由引擎按模型自动决定", "Omit spec; the engine picks its own default");
            if (spec <= 0) return UiLanguage.T("关闭投机解码", "Disable speculative decoding");
            string suffixText = suffix > 0 ? suffix.ToString() : "—";
            return UiLanguage.T("固定验证窗口 " + spec + "（不随引擎默认变化），suffix " + suffixText,
                "Fixed verify window " + spec + " (not the engine default), suffix " + suffixText);
        }

        private void ShowChoiceMenu(SetupSelect anchor, string[] labels, Action<int> chosen)
        {

            int selected = anchor == kvSelect
                ? kvIndex
                : (anchor == residentSelect
                    ? residentIndex
                    : (anchor == specSelect
                        ? specIndex
                        : (anchor == expertCacheSelect
                            ? (residentExperts ? 0 : 1)
                            : (anchor == adaptSwapsSelect ? adaptSwapIndex : prefillIndex))));
            string[] details;
            if (anchor == kvSelect)
            {
                details = new string[labels.Length];
                bool peerSaved = GpuCardPreferenceCount() >= 2;
                for (int i = 0; i < details.Length; i++)
                {
                    details[i] = KvDetail(kvValues[i]);
                    if (peerSaved && modelInfo != null && modelInfo.Valid &&
                        !BasaltModelInspector.SupportsKvOnSecondCard(modelInfo, kvValues[i]))
                    {
                        // One-card layout on a saved peer pair: the launch
                        // copy falls back to the model default precision.
                        string fallback = BasaltModelInspector.DefaultKv(modelInfo);
                        details[i] += UiLanguage.T(
                            " · 仅单卡；双卡启动回退 " + fallback,
                            " · one card only; peer falls back to " + fallback);
                    }
                }
            }
            else if (anchor == residentSelect)
            {
                details = museResident ? museDetails : ResidentDetails();
            }
            else if (anchor == specSelect)
            {
                details = new string[labels.Length];
                for (int i = 0; i < details.Length; i++)
                {
                    details[i] = SpecDetail(specValues[i], suffixValues[i]);
                }
            }
            else if (anchor == expertCacheSelect)
            {
                details = new[]
                {
                    UiLanguage.T("常驻内存，换入更快", "Resident RAM, faster swaps"),
                    UiLanguage.T("文件映射，更省内存", "File mapping, less RAM")
                };
            }
            else if (anchor == adaptSwapsSelect)
            {
                details = new string[labels.Length];
                for (int i = 0; i < details.Length; i++)
                {
                    details[i] = adaptSwapValues[i] == 0
                        ? UiLanguage.T("关闭批量换入", "Disable batched swap-in")
                        : UiLanguage.T("专家换入批量，越大越平稳",
                            "Expert swap batch; larger is smoother");
                }
            }
            else
            {
                details = new string[labels.Length];
                for (int i = 0; i < details.Length; i++)
                {
                    string value = prefillValues[Math.Max(0, Math.Min(
                        prefillValues.Length - 1, i))];
                    if (string.Equals(value, "auto", StringComparison.OrdinalIgnoreCase))
                    {
                        details[i] = UiLanguage.T("按长度/显存动态分配",
                            "Dynamic by length and VRAM");
                    }
                    else if (value.StartsWith("auto:", StringComparison.OrdinalIgnoreCase))
                    {
                        details[i] = UiLanguage.T("自动分块，限制单块上限",
                            "Automatic chunks, capped per chunk");
                    }
                    else
                    {
                        details[i] = UiLanguage.T("固定分块，方便对比",
                            "Fixed chunk for comparison");
                    }
                }
            }

            Form owner = anchor.FindForm() ?? Form.ActiveForm ?? ControlForm.ActiveInstance;
            activePopup = OptionPopup.ShowToggle(anchor, labels, details, selected, delegate(int index)
            {
                chosen(index);
            }, owner);
            if (activePopup != null)
            {
                OptionPopup opened = activePopup;
                opened.FormClosed += delegate { if (activePopup == opened) activePopup = null; };
            }
        }

        private Label AddLabel(Control parent, string text, int x, int y, int w, int h,
            float size, Color color, bool bold)
        {
            var label = new Label();
            label.AutoSize = false;
            label.Location = new Point(x, y);
            label.Size = new Size(w, h);
            label.Font = new Font("Microsoft YaHei UI", size,
                bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            label.ForeColor = color;
            label.BackColor = Color.Transparent;
            label.Text = text;
            label.UseMnemonic = false;
            label.AutoEllipsis = true;
            label.TextAlign = ContentAlignment.MiddleLeft;
            parent.Controls.Add(label);
            return label;
        }

        private FlatButton MakeButton(string text, int x, int y, int w, int h, bool accent)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(w, h);
            button.B3Variant = accent ? B3ButtonVariant.Primary : B3ButtonVariant.Secondary;
            button.Font = new Font("Microsoft YaHei UI", 8.1F,
                accent ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            button.BackColor = Color.Transparent;
            button.Cursor = Cursors.Hand;
            return button;
        }

        private static void SyncButtonBackgrounds(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                var button = child as FlatButton;
                if (button != null && button.Parent != null)
                {
                    button.BackColor = button.Parent.BackColor;
                }
                SyncButtonBackgrounds(child);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Hosted pages must continue the window-anchored glow; a flat
            // fill plus dialog-centered glow leaves a visible rectangular
            // page block cutting into the backdrop. PaintSurface keeps the
            // glow aligned to the root window and falls back to dialog glow
            // when this page is shown standalone.
            B3Backdrop.PaintSurface(e.Graphics, this, DashboardPalette.WorkspaceBack);
        }
    }

internal static class GpuMemory
    {
        private const int CacheMs = 30000;
        private static readonly object Sync = new object();
        private static List<GpuReading> cachedReadings = new List<GpuReading>();
        private static string cachedKey = "";
        private static DateTime cachedAt = DateTime.MinValue;
        private static int lastKnownMib;

        private static List<GpuReading> ReadSnapshot(bool force)
        {
            string key = CurrentSelectionKey();
            lock (Sync)
            {
                bool fresh = cachedReadings.Count > 0 && string.Equals(key, cachedKey, StringComparison.Ordinal);
                if (!force && fresh && (DateTime.UtcNow - cachedAt).TotalMilliseconds < CacheMs)
                {
                    return cachedReadings;
                }
            }
            List<GpuReading> readings = null;
            try { readings = GpuInfo.Read(); }
            catch { readings = null; }
            lock (Sync)
            {
                if (readings != null && readings.Count > 0)
                {
                    cachedReadings = readings;
                    cachedKey = key;
                    cachedAt = DateTime.UtcNow;
                }
                // Keep the last good snapshot if the driver query fails. A
                // transient failure must not flatten the recommendation to 0.
                return cachedReadings;
            }
        }

        private static string CurrentSelectionKey()
        {
            try
            {
                string path = LauncherStorage.PrefsReadPath;
                string preferred = LauncherStorage.ReadValue(path, "gpu_preferred_index");
                if (string.IsNullOrWhiteSpace(preferred))
                    preferred = LauncherStorage.ReadValue(path, "gpu_preferred_uuid");
                return (preferred ?? "").Trim();
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// Picks the main GPU for tuning: explicit preference first (UUID or
        /// index), otherwise GpuInfo's automatic primary card. Keeping the
        /// selection in one place lets the visible card and the plan agree.
        /// </summary>
        internal static GpuReading SelectPrimary(List<GpuReading> readings)
        {
            if (readings == null || readings.Count == 0)
            {
                return null;
            }
            try
            {
                IList<GpuReading> list = readings;
                var preferred = GpuInfo.ReadPreferredCardIndices(list);
                if (preferred != null && preferred.Count > 0)
                {
                    int index = preferred[0];
                    for (int i = 0; i < readings.Count; i++)
                    {
                        if (readings[i] != null && readings[i].Index == index)
                        {
                            return readings[i];
                        }
                    }
                }
            }
            catch
            {
            }
            return readings[0];
        }

        internal static List<GpuReading> CachedReadings()
        {
            lock (Sync)
            {
                return cachedReadings.Count > 0 ? cachedReadings : null;
            }
        }

        internal static void Prewarm()
        {
            try { ReadSnapshot(false); } catch { }
        }

        internal static int TotalMib(BasaltModelInfo info)
        {
            int total = 0;
            try
            {
                List<GpuReading> readings = ReadSnapshot(false);
                GpuReading primary = SelectPrimary(readings);
                if (primary != null && primary.MemoryTotalMib > 0)
                {
                    total = (int)Math.Round(primary.MemoryTotalMib, MidpointRounding.AwayFromZero);
                }
            }
            catch
            {
                total = 0;
            }
            lock (Sync)
            {
                if (total > 0)
                {
                    lastKnownMib = total;
                }
                else if (lastKnownMib > 0)
                {
                    total = lastKnownMib;
                }
            }
            return total;
        }

        internal static int TotalMib()
        {
            return TotalMib(null);
        }

        /// <summary>Nominal VRAM tier, tolerating driver-reserved MiB.</summary>
        internal static int NominalVramGiB(int reportedMib)
        {
            if (reportedMib <= 0) return 0;
            double gib = reportedMib / 1024.0;
            if (gib <= 5.5) return 4;
            if (gib <= 9.0) return 8;
            if (gib <= 14.0) return 12;
            if (gib <= 20.5) return 16;
            if (gib <= 26.0) return 24;
            if (gib <= 34.0) return 32;
            if (gib <= 44.0) return 40;
            if (gib <= 56.0) return 48;
            if (gib <= 72.0) return 64;
            return 80;
        }

        internal static int RecommendKvResidentTokens(string kv)
        {
            return RecommendKvResidentTokens(kv, null);
        }

        internal static int RecommendKvResidentTokens(string kv, BasaltModelInfo info)
        {
            bool k8v5 = string.Equals((kv ?? "").Trim(), "k8v5",
                StringComparison.OrdinalIgnoreCase);
            string format = (kv ?? "").Trim().ToLowerInvariant();
            // Qwen4 / Flash-Next stream every layout from pinned RAM, so the
            // packed formats get a suggestion there too; on Qwen3.8/3.6 the
            // packed layouts cannot be resident at all.
            bool qwen4 = info != null && info.Valid &&
                string.Equals((info.Architecture ?? "").Trim(), "qwen4exp",
                    StringComparison.OrdinalIgnoreCase);
            if (BasaltModelInspector.IsPackedKv(kv) && !k8v5 && !qwen4)
            {
                return 0;
            }
            int mib = TotalMib(info);
            int tokens;
            if (mib <= 0)
            {
                tokens = 32768;
            }
            else if (NominalVramGiB(mib) < 9)
            {
                tokens = 16384;
            }
            else if (NominalVramGiB(mib) < 12)
            {
                tokens = 32768;
            }
            else if (NominalVramGiB(mib) < 16)
            {
                tokens = 65536;
            }
            else if (NominalVramGiB(mib) < 24)
            {
                tokens = 131072;
            }
            else if (NominalVramGiB(mib) < 32)
            {
                tokens = 262144;
            }
            else if (NominalVramGiB(mib) < 48)
            {
                tokens = 524288;
            }
            else
            {
                tokens = 1048576;
            }
            if (IsFp16(kv))
            {
                tokens /= 2;
            }
            else if (k8v5)
            {
                tokens = (int)Math.Round(tokens * 0.88);
            }
            else if (qwen4 && (format == "nvfp4" || format == "q4_0"))
            {
                // 528 vs 1056 bytes per cell against the int8 baseline.
                tokens *= 2;
            }
            else if (qwen4 && format == "k8v4")
            {
                // 816 vs 1056 bytes per cell against the int8 baseline.
                tokens = (int)Math.Round(tokens * 1.29);
            }
            return tokens;
        }

        internal static int EstimatedKvResidentMib(int tokens, string kv,
            BasaltModelInfo info)
        {
            if (tokens <= 0)
            {
                return 0;
            }
            long bytes = KvBytesPerPosition(info, kv);
            if (bytes <= 0)
            {
                return -1;
            }
            double variableMib = tokens * (double)bytes / (1024.0 * 1024.0);
            int fixedMib = FixedKvMib(info);
            if (fixedMib > 0) return fixedMib + (int)Math.Ceiling(variableMib);
            return Math.Max(1, (int)Math.Round(variableMib));
        }

        /// <summary>
        /// KV bytes per position for the main model (one copy) for the
        /// architectures whose guides state them. A return value of 0 means the
        /// model/format has no reliable public coefficient, or the pack does
        /// not expose its KV-bearing layer count, so the UI should show
        /// positions instead of a made-up MiB figure.
        /// </summary>
        internal static int FixedKvMib(BasaltModelInfo info)
        {
            // Per slot: window rings (conservative fp16 bound) or DeltaProduct state.
            if (info == null || !info.Valid) return 0;
            switch ((info.Architecture ?? "").Trim().ToLowerInvariant())
            {
                case "museglimmer": return 156;
                case "mistral5": return 201;
                default: return 0;
            }
        }

        internal static long KvBytesPerPosition(BasaltModelInfo info, string kv)
        {
            if (info == null || !info.Valid)
            {
                return 0;
            }
            string format = (kv ?? "").Trim().ToLowerInvariant();
            switch ((info.Architecture ?? "").Trim().ToLowerInvariant())
            {
                case "museglimmer":
                    // 13 global layers, one key and one value per layer.
                    switch (format)
                    {
                        case "fp16": return 26 * 512;
                        case "int8": return 26 * 272;
                        case "fp8": return 26 * 256;
                        case "nvfp4": return 26 * 144;
                    }
                    break;
                case "mistral5":
                    if (format == "fp8" || format == "int8") return 10 * (528 + 132);
                    break;
                case "qwen4exp":
                    {
                        // Qwen4-35B-A3B / Flash-Next keep KV on their
                        // full-attention (QSA) layers only; the figures below
                        // are per cell, so multiply by the layer count parsed
                        // from the pack's meta. Without that count the page
                        // shows positions instead of a made-up MiB figure.
                        long perLayer;
                        switch (format)
                        {
                            case "fp16": perLayer = 2048; break;
                            case "int8": perLayer = 1056; break;
                            case "nvfp4": perLayer = 528; break;
                            case "q4_0": perLayer = 528; break;
                            case "k8v4": perLayer = 816; break;
                            case "k8v5": perLayer = 928; break;
                            default: return 0;
                        }
                        if (info.KvAttentionLayers <= 0) return 0;
                        return perLayer * info.KvAttentionLayers;
                    }
                case "qwen35":
                    // Qwen3.8-27B: 64 KiB fp16, 33 KiB int8, 18 KiB nvfp4,
                    // 29 KiB k8v5 over 16 attention layers.
                    switch (format)
                    {
                        case "fp16": return 65536;
                        case "int8": return 33792;
                        case "nvfp4": return 18432;
                        case "k8v5": return 29696;
                    }
                    break;
                case "qwen35moe":
                    // Qwen3.6-35B-A3B: 10 attention layers; 20 KiB fp16,
                    // 10.3 KiB int8, 9.1 KiB k8v5, ~5.2 KiB nvfp4.
                    switch (format)
                    {
                        case "fp16": return 20480;
                        case "int8": return 10547;
                        case "k8v5": return 9318;
                        case "nvfp4": return 5280;
                    }
                    break;
                case "gemma4":
                    // Gemma 4 sliding layers use a fixed ring; full-attention
                    // layers scale with context (5 layers on 26B A4B, 8 on 12B,
                    // 10 on 31B).
                    if (info.HasExperts)
                    {
                        switch (format)
                        {
                            case "fp16": return 22528;
                            case "fp8": return 11264;
                        }
                    }
                    else if (info.Length > 20L * 1024L * 1024L * 1024L)
                    {
                        switch (format)
                        {
                            case "fp16": return 79872;
                            case "fp8": return 40960;
                        }
                    }
                    else
                    {
                        switch (format)
                        {
                            case "fp16": return 32768;
                            case "fp8": return 16384;
                        }
                    }
                    break;
                case "deepseek41":
                    switch (format)
                    {
                        case "fp8": return 920;
                        case "fp16": return 3200;
                    }
                    break;
                case "hy4flash":
                    switch (format)
                    {
                        case "fp16": return 14950;
                        case "fp8": return 8806;
                    }
                    break;
                case "inkling2":
                    switch (format)
                    {
                        case "fp16": return 32768;
                        case "fp8": return 16384;
                        case "int8": return 18432;
                        case "nvfp4": return 10240;
                    }
                    break;
                case "ernie55":
                    switch (format)
                    {
                        case "fp8": return 4608;
                        case "fp16": return 8908;
                    }
                    break;
            }
            return 0;
        }

        internal static string FormatVram(int mib)
        {
            if (mib <= 0)
            {
                return UiLanguage.T("显存未知", "VRAM unknown");
            }
            if (mib >= 1024)
            {
                return ((int)Math.Round(mib / 1024.0)) + "GB";
            }
            return mib + "MiB";
        }

        private static bool IsFp16(string kv)
        {
            return string.Equals((kv ?? "").Trim(), "fp16", StringComparison.OrdinalIgnoreCase);
        }

    }

    internal sealed class OptionPopup : Form
    {
        private readonly string[] labels;
        private readonly string[] details;
        private readonly int selected;
        private readonly Action<int> chosen;
        private readonly Control anchorControl;

        internal Control AnchorControl
        {
            get { return anchorControl; }
        }

        private static readonly List<OptionPopup> openPopups = new List<OptionPopup>();

        /// <summary>
        /// Shared dropdown toggle for all option-list popups:
        /// click a closed trigger to expand, click the same trigger again to collapse,
        /// or click another trigger to switch directly to its menu. Always closes
        /// other open option popups so overlapping dropdowns can never stack up or
        /// leave orphaned zombies behind. Returns the newly opened popup, or null
        /// when this click collapsed an already-open popup.
        /// </summary>
        internal static OptionPopup ShowToggle(Control anchor, string[] labels, string[] details,
            int selected, Action<int> chosen, IWin32Window owner)
        {
            bool sameAnchorOpen = false;
            for (int i = openPopups.Count - 1; i >= 0; i--)
            {
                OptionPopup open = openPopups[i];
                if (open == null || open.IsDisposed || !open.Visible)
                {
                    openPopups.RemoveAt(i);
                    continue;
                }
                if (ReferenceEquals(open.AnchorControl, anchor)) sameAnchorOpen = true;
            }

            if (openPopups.Count > 0)
            {
                OptionPopup[] toClose = openPopups.ToArray();
                openPopups.Clear();
                foreach (OptionPopup open in toClose)
                {
                    try { if (!open.IsDisposed) open.Close(); } catch { }
                }
            }

            if (sameAnchorOpen) return null;

            var popup = new OptionPopup(anchor, labels, details, selected, chosen);
            popup.FormClosed += delegate { UnregisterOpen(popup); };
            IWin32Window showOwner = owner;
            if (showOwner == null && anchor != null) showOwner = anchor.FindForm();
            if (showOwner != null) popup.Show(showOwner);
            else popup.Show();
            popup.BringToFront();
            popup.Activate();
            return popup;
        }

        private static void RegisterOpen(OptionPopup popup)
        {
            if (popup == null) return;
            if (!openPopups.Contains(popup)) openPopups.Add(popup);
        }

        private static void UnregisterOpen(OptionPopup popup)
        {
            openPopups.Remove(popup);
        }

        internal static int OpenPopupCountForTests
        {
            get
            {
                for (int i = openPopups.Count - 1; i >= 0; i--)
                {
                    OptionPopup open = openPopups[i];
                    if (open == null || open.IsDisposed || !open.Visible) openPopups.RemoveAt(i);
                }
                return openPopups.Count;
            }
        }
        private readonly float scale;
        private readonly Font itemFont;
        private readonly Font detailFont;
        private int rowHeight;
        private int hover = -1;
        private int keyboardIndex;
        private bool readyToClose;
        private bool cloakedForFirstFrame;
        private bool windowShown;
        private bool layeredEntrance;
        private bool openedAbove;
        private bool dwmRoundedCorners;
        private Point targetLocation;
        private int topRow;
        private int visibleRows;
        private bool canScroll;
        private int minAnimationY;

        public OptionPopup(Control anchor, string[] labels, string[] details,
            int selected, Action<int> chosen)
        {
            this.labels = labels ?? new string[0];
            this.details = details ?? new string[0];
            this.selected = selected;
            keyboardIndex = Math.Max(0, Math.Min(labels == null ? 0 : labels.Length - 1, selected));
            this.chosen = chosen;
            this.anchorControl = anchor;
            scale = UiScale.For(anchor);

            Text = "选择";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = UiTheme.WindowBack;
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw, true);

            itemFont = UiScale.CreateFont("Microsoft YaHei UI", 8.6F, FontStyle.Bold, scale);
            detailFont = UiScale.CreateFont("Microsoft YaHei UI", 6.7F, FontStyle.Regular, scale);

            // Size the popup to its longest label/detail so hints like the
            // one-card KV conflict or the fixed-window note are not cut off
            // by the single-line ellipsis.
            Rectangle work = Screen.FromControl(anchor).WorkingArea;
            // Popups may extend past the app window border; only the monitor
            // working area limits them.
            Rectangle bounds = work;
            int margin = S(4);
            bounds.Inflate(-margin, -margin);

            int contentWidth = Math.Max(S(190), anchor.Width);
            bool hasDetails = false;
            using (Graphics measure = anchor.CreateGraphics())
            {
                for (int i = 0; i < this.labels.Length; i++)
                {
                    Size labelSize = TextRenderer.MeasureText(measure, this.labels[i], itemFont);
                    contentWidth = Math.Max(contentWidth, labelSize.Width + S(64));
                    if (i < this.details.Length && !string.IsNullOrEmpty(this.details[i]))
                    {
                        hasDetails = true;
                        Size detailSize = TextRenderer.MeasureText(measure, this.details[i], detailFont);
                        contentWidth = Math.Max(contentWidth, detailSize.Width + S(64));
                    }
                }
            }
            // Long single-line lists (finer-grained advanced options) use
            // tighter rows so the popup stays on a 1080p screen at 200% DPI.
            rowHeight = S(this.labels.Length > 7 && !hasDetails ? 32 : 44);
            int popupWidth = Math.Max(1, Math.Min(Math.Min(contentWidth, S(420)), bounds.Width));
            int rowCount = Math.Max(1, this.labels.Length);
            int paddingY = S(8);
            int gap = S(4);
            Point below = anchor.PointToScreen(new Point(0, anchor.Height + gap));
            int anchorTop = anchor.PointToScreen(Point.Empty).Y;
            int belowAvailable = bounds.Bottom - below.Y;
            int aboveAvailable = anchorTop - gap - bounds.Top;

            // Prefer a natural drop-down below the trigger even if that passes
            // the app window border (only the monitor working area matters).
            // Tighten rows slightly before dropping any option into a scroll
            // area; never remove list content.
            int minRowHeight = S(hasDetails ? 38 : 30);
            int chromeHeight = paddingY * 2;
            int bestSide = Math.Max(belowAvailable, aboveAvailable);
            int desiredHeight = chromeHeight + rowHeight * rowCount;
            if (desiredHeight > bestSide && bestSide > chromeHeight)
            {
                int fitted = (bestSide - chromeHeight) / Math.Max(1, rowCount);
                if (fitted >= minRowHeight) rowHeight = fitted;
            }
            if (rowCount * rowHeight + chromeHeight > bounds.Height)
            {
                int fitted = (bounds.Height - chromeHeight) / Math.Max(1, rowCount);
                if (fitted >= minRowHeight) rowHeight = fitted;
            }
            int fullHeight = chromeHeight + rowHeight * rowCount;
            bool showAllRows = fullHeight <= bounds.Height;
            if (showAllRows)
            {
                visibleRows = rowCount;
                canScroll = false;
                topRow = 0;
                ClientSize = new Size(popupWidth, fullHeight);
                UpdateRegion();

                int allX = Math.Max(bounds.Left,
                    Math.Min(below.X, bounds.Right - Width));
                int allY;
                if (belowAvailable >= fullHeight)
                {
                    allY = below.Y;
                    openedAbove = false;
                }
                else if (aboveAvailable >= fullHeight)
                {
                    allY = anchorTop - gap - Height;
                    openedAbove = true;
                }
                else
                {
                    allY = Math.Max(bounds.Top, Math.Min(bounds.Bottom - Height, below.Y));
                    openedAbove = allY + Height <= anchorTop;
                }
                minAnimationY = bounds.Top;
                Location = new Point(allX, allY);
            }
            else
            {
                int capacityRows = Math.Max(1, (bounds.Height - paddingY * 2) / rowHeight);
                int rowsBelow = Math.Min(rowCount, Math.Max(0,
                    (belowAvailable - paddingY * 2) / rowHeight));
                int rowsAbove = Math.Min(rowCount, Math.Max(0,
                    (aboveAvailable - paddingY * 2) / rowHeight));
                bool placeBelow;
                if (rowsBelow >= rowCount) placeBelow = true;
                else if (rowsAbove >= rowCount) placeBelow = false;
                else placeBelow = rowsBelow >= rowsAbove;
                int chosenRows = placeBelow ? rowsBelow : rowsAbove;
                if (chosenRows <= 0)
                {
                    placeBelow = true;
                    chosenRows = Math.Max(1, Math.Min(capacityRows, rowCount));
                }
                visibleRows = Math.Max(1, Math.Min(capacityRows, Math.Min(rowCount, chosenRows)));
                canScroll = visibleRows < rowCount;
                if (canScroll)
                {
                    int centered = selected - visibleRows / 2;
                    topRow = Math.Max(0, Math.Min(rowCount - visibleRows, centered));
                }
                ClientSize = new Size(popupWidth, paddingY * 2 + rowHeight * visibleRows);
                UpdateRegion();

                int x = Math.Max(bounds.Left,
                    Math.Min(below.X, bounds.Right - Width));
                openedAbove = !placeBelow;
                int y = placeBelow ? below.Y : anchorTop - gap - Height;
                y = Math.Max(bounds.Top, Math.Min(bounds.Bottom - Height, y));
                minAnimationY = bounds.Top;
                Location = new Point(x, y);
            }

            Shown += delegate
            {
                readyToClose = true;
                Activate();
            };
        }

        private int S(int value)
        {
            return Math.Max(1, (int)Math.Round(value * scale));
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000;
                if (UiMotion.Enabled)
                {
                    cp.ExStyle |= 0x00080000; // WS_EX_LAYERED for smooth flyout fade
                    layeredEntrance = true;
                }
                return cp;
            }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (readyToClose && !IsCursorOverAnchor())
            {
                Close();
            }
        }

        // Optional test hook for non-interactive desktops where Win32 forbids SetCursorPos.
        internal static Func<Point> CursorPositionOverrideForTests;

        private static Point CurrentCursorPosition()
        {
            return CursorPositionOverrideForTests != null ? CursorPositionOverrideForTests() : Cursor.Position;
        }

        private bool IsCursorOverAnchor()
        {
            if (anchorControl == null || anchorControl.IsDisposed)
            {
                return false;
            }
            try
            {
                return anchorControl.RectangleToScreen(anchorControl.ClientRectangle)
                    .Contains(CurrentCursorPosition());
            }
            catch
            {
                return false;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UiMotion.DisableWindowTransitions(Handle);
            dwmRoundedCorners = UiMotion.ApplyRoundedCorners(Handle, false);
            if (dwmRoundedCorners && Region != null)
            {
                Region old = Region;
                Region = null;
                old.Dispose();
            }
            if (layeredEntrance)
            {
                UiMotion.SetWindowAlpha(Handle, 0);
                cloakedForFirstFrame = false;
            }
            else if (!windowShown)
            {
                cloakedForFirstFrame = UiMotion.SetWindowCloaked(Handle, true);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            windowShown = true;
            RegisterOpen(this);
            if (layeredEntrance)
            {
                targetLocation = Location;
                int dropOffset = Math.Max(2, (int)Math.Round(6f * scale));
                Rectangle work = Screen.FromControl(this).WorkingArea;
                int startY = openedAbove
                    ? Math.Min(work.Bottom - Height, targetLocation.Y + dropOffset)
                    : Math.Max(Math.Max(work.Top, minAnimationY), targetLocation.Y - dropOffset);
                Location = new Point(targetLocation.X, startY);
                UiMotion.PaintWindowSynchronously(this);
                UiMotion.Animate(this, "popup-entrance", 0f, 1f, UiMotion.PopupEntranceMs,
                    delegate(float t)
                    {
                        if (IsDisposed || !IsHandleCreated) return;
                        byte alpha = (byte)Math.Round(255f * t);
                        int y = (int)Math.Round(startY + (targetLocation.Y - startY) * t);
                        if (Location.Y != y) Location = new Point(targetLocation.X, y);
                        UiMotion.SetWindowAlpha(Handle, alpha);
                    }, UiMotionCurve.Windows11Decelerate, true);
            }
            else
            {
                UiMotion.PaintAndRevealCloakedWindow(this, ref cloakedForFirstFrame);
            }
            base.OnShown(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            UnregisterOpen(this);
            UiMotion.Stop(this, "popup-entrance");
            UiMotion.ClearCloakIfNeeded(this, ref cloakedForFirstFrame);
            base.OnFormClosing(e);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            cloakedForFirstFrame = false;
            base.OnHandleDestroyed(e);
        }

        protected override void Dispose(bool disposing)
        {
            UnregisterOpen(this);
            if (disposing)
            {
                UiMotion.Stop(this, "popup-entrance");
                UiMotion.ClearCloakIfNeeded(this, ref cloakedForFirstFrame);
            }
            base.Dispose(disposing);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateRegion();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                Close();
                return true;
            }
            if (labels.Length > 0 && keyData == Keys.Up)
            {
                keyboardIndex = (keyboardIndex - 1 + labels.Length) % labels.Length;
                EnsureIndexVisible(keyboardIndex);
                Invalidate();
                return true;
            }
            if (labels.Length > 0 && keyData == Keys.Down)
            {
                keyboardIndex = (keyboardIndex + 1) % labels.Length;
                EnsureIndexVisible(keyboardIndex);
                Invalidate();
                return true;
            }
            if (labels.Length > 0 && keyData == Keys.Home)
            {
                keyboardIndex = 0;
                EnsureIndexVisible(keyboardIndex);
                Invalidate();
                return true;
            }
            if (labels.Length > 0 && keyData == Keys.End)
            {
                keyboardIndex = labels.Length - 1;
                EnsureIndexVisible(keyboardIndex);
                Invalidate();
                return true;
            }
            if (labels.Length > 0 && (keyData == Keys.Enter || keyData == Keys.Space))
            {
                Choose(keyboardIndex);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void UpdateRegion()
        {
            if (dwmRoundedCorners || Width <= 0 || Height <= 0)
            {
                return;
            }
            using (GraphicsPath path = CardPanel.RoundRect(
                       new Rectangle(0, 0, Width, Height), S(8)))
            {
                Region old = Region;
                Region = new Region(path);
                if (old != null)
                {
                    old.Dispose();
                }
            }
        }

        private void EnsureIndexVisible(int index)
        {
            if (!canScroll || index < 0) return;
            if (index < topRow) topRow = index;
            else if (index >= topRow + visibleRows) topRow = index - visibleRows + 1;
            topRow = Math.Max(0, Math.Min(labels.Length - visibleRows, topRow));
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!canScroll || labels.Length <= visibleRows) return;
            int step = Math.Max(1, Math.Abs(e.Delta) / 120);
            int next = topRow + (e.Delta > 0 ? -step : step);
            next = Math.Max(0, Math.Min(labels.Length - visibleRows, next));
            if (next != topRow)
            {
                topRow = next;
                hover = -1;
                Invalidate();
            }
        }

        private int RowAt(Point point)
        {
            int top = S(8);
            int bottom = Height - S(8);
            if (point.Y < top || point.Y >= bottom) return -1;
            if (point.X < S(5) || point.X > Width - S(5) - (canScroll ? S(10) : 0))
            {
                return -1;
            }
            int index = topRow + (point.Y - top) / rowHeight;
            if (index < topRow || index >= topRow + visibleRows || index >= labels.Length)
            {
                return -1;
            }
            return index;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int next = RowAt(e.Location);
            if (next >= 0) keyboardIndex = next;
            if (next != hover)
            {
                hover = next;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != -1)
            {
                hover = -1;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left)
            {
                return;
            }
            int index = RowAt(e.Location);
            if (index < 0)
            {
                return;
            }
            Choose(index);
        }

        private void Choose(int index)
        {
            if (index < 0 || index >= labels.Length)
            {
                return;
            }
            Close();
            if (chosen != null)
            {
                chosen(index);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            e.Graphics.Clear(DashboardPalette.CardBack);

            UiTheme.PaintMenu(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), S(6));
            int top = S(8);
            int bottomPadding = S(8);
            Rectangle viewport = new Rectangle(0, top, Width, Math.Max(1, Height - top - bottomPadding));
            int scrollGutter = canScroll ? S(10) : 0;
            int rowWidth = Math.Max(1, Width - S(10) - scrollGutter);
            int first = Math.Max(0, topRow);
            int last = Math.Min(labels.Length, first + visibleRows);

            GraphicsState saved = e.Graphics.Save();
            e.Graphics.SetClip(viewport);
            try
            {
                for (int i = first; i < last; i++)
                {
                    int rowY = top + (i - first) * rowHeight;
                    Rectangle row = new Rectangle(S(5), rowY, rowWidth, rowHeight - S(2));
                    bool active = i == hover || i == keyboardIndex;
                    bool isSelected = i == selected;

                    if (active || isSelected)
                    {
                        // Only the actual selection uses the strong amber fill
                        // and left accent bar. Hovering another row stays a
                        // quiet tint so two rows never read as selected.
                        UiTheme.PaintMenuSelection(e.Graphics, row, S(7), isSelected);
                        if (isSelected)
                        {
                            using (var accent = new SolidBrush(DashboardPalette.PrimaryFill))
                            {
                                e.Graphics.FillRectangle(accent, row.X + S(1), row.Y + S(9),
                                    Math.Max(2, S(2)), Math.Max(4, row.Height - S(18)));
                            }
                        }
                    }

                    int textX = row.X + S(14);
                    int textWidth = row.Width - S(46);
                    string detail = i < details.Length ? details[i] : null;
                    Color primaryColor = isSelected
                        ? DashboardPalette.Accent
                        : (active ? DashboardPalette.Ink : DashboardPalette.Text);
                    Color detailColor = active || isSelected
                        ? DashboardPalette.Text
                        : DashboardPalette.Muted;
                    if (!string.IsNullOrEmpty(detail))
                    {
                        TextRenderer.DrawText(e.Graphics, labels[i], itemFont,
                            new Rectangle(textX, row.Y + S(5), textWidth, S(20)),
                            primaryColor,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                        TextRenderer.DrawText(e.Graphics, detail, detailFont,
                            new Rectangle(textX, row.Y + S(23), textWidth, S(15)),
                            detailColor,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    }
                    else
                    {
                        TextRenderer.DrawText(e.Graphics, labels[i], itemFont,
                            new Rectangle(textX, row.Y, textWidth, row.Height),
                            primaryColor,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    }

                    if (isSelected)
                    {
                        int cx = row.Right - S(16);
                        int cy = row.Top + row.Height / 2;
                        using (var check = new Pen(DashboardPalette.Accent, Math.Max(1.6f, scale * 1.4f)))
                        {
                            check.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                            check.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                            e.Graphics.DrawLine(check, cx - S(5), cy, cx - S(1), cy + S(4));
                            e.Graphics.DrawLine(check, cx - S(1), cy + S(4), cx + S(5), cy - S(4));
                        }
                    }

                    if (i < labels.Length - 1 && !(canScroll && i == last - 1))
                    {
                        using (var sep = new Pen(DashboardPalette.InnerLine, Math.Max(1f, scale)))
                        {
                            e.Graphics.DrawLine(sep, row.X + S(12), row.Bottom + S(1),
                                row.Right - S(12), row.Bottom + S(1));
                        }
                    }
                }
            }
            finally
            {
                e.Graphics.Restore(saved);
            }

            if (canScroll)
            {
                float thumbW = Math.Max(2f, 3.2f * scale);
                float trackX = Width - thumbW - 3.5f * scale;
                float trackY = top + 3f * scale;
                float trackHeight = Math.Max(1f, viewport.Height - 6f * scale);
                float thumbHeight = Math.Max(18f * scale,
                    trackHeight * (visibleRows / (float)labels.Length));
                thumbHeight = Math.Min(trackHeight, thumbHeight);
                int maxTop = Math.Max(1, labels.Length - visibleRows);
                float thumbTravel = Math.Max(0f, trackHeight - thumbHeight);
                float thumbY = trackY + thumbTravel * (topRow / (float)maxTop);
                RectangleF thumbRect = new RectangleF(trackX, thumbY, thumbW, thumbHeight);
                using (var thumbBrush = new SolidBrush(DashboardPalette.ScrollThumbIdle))
                using (GraphicsPath thumbPath = CardPanel.RoundRectF(thumbRect, thumbW * 0.5f))
                {
                    e.Graphics.FillPath(thumbBrush, thumbPath);
                }
            }
        }
    }
}
