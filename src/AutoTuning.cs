using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace BasaltLauncher
{
    internal enum AutoTuningSeverity
    {
        Ok,
        Notice,
        Error
    }

    internal enum AutoTuningProfile
    {
        Quality,
        Balanced,
        Speed,
        Custom
    }

    /// <summary>
    /// One-click recommendation for the performance page. The values are
    /// derived through a pure five-stage pipeline from hardware that the
    /// engine can actually see (nvidia-smi VRAM/power/cap, GlobalMemoryStatusEx,
    /// user-selected GPUs, and the pack's meta/capabilities) plus hard
    /// invariant guards. Nothing here writes the config; the wizard still owns
    /// the save.
    /// </summary>
    internal sealed class AutoTuningPlan
    {
        internal string Kv = "int8";
        internal int VramReserveMib = 1024;
        internal int RamReserveMib = 2048;
        internal int Spec;
        internal int SuffixDraft;
        internal string Prefill = "auto";
        internal int MaxRunning = 1;
        internal int PrefillCpuSharePercent;
        internal bool KvResidentAuto;
        internal int KvResidentTokens;
        internal bool ResidentExperts;
        internal int AdaptSwaps = 96;
        internal int ResidentBudgetGib;
        internal string PleIo = "direct";
        internal int PleInflight = 256;
        internal string Drafter = "";
        internal int DraftExperts;
        internal int MtpMaxT;
        internal int MtpWindow = 32768;
        internal int PoolWorkers = -1;
        internal int ConversationCacheMib;
        internal int ConversationCacheDiskMib;
        internal double RelaxedDrafting;
        internal string RoutePrior = "";
        internal string RouteTailSkip = "";

        internal string Summary = "";
        internal string Warning = "";
        internal AutoTuningSeverity Severity = AutoTuningSeverity.Ok;
        internal AutoTuningProfile Profile = AutoTuningProfile.Balanced;
        internal bool CanApply;
        internal bool HasGpu;
        internal bool HasKnownModel;
    }

    internal static class AutoTuning
    {
        // The same ceilings the performance page exposes. Keeping one list here
        // means a recommendation can never be a value the selector cannot show.
        private static readonly int[] ResidentChoices =
        {
            16384, 20480, 32768, 65536, 131072, 262144, 524288, 1048576
        };

        private struct HardwareProfile
        {
            internal List<GpuReading> Cards;
            internal double TotalVramGib;
            internal double PrimaryVramGib;
            internal int ComputeScore;
            internal int BandwidthScore;
            internal bool HasUnsupportedMain;
            internal bool HasUnverified;
            internal bool IsPeerPair;
            internal bool UnifiedMemory;
            internal CpuProfile Cpu;
            internal string Label;
        }

        internal struct CpuProfile
        {
            internal string ProcessorName;
            internal int PhysicalCores;
            internal int LogicalCores;
            internal bool HasAvx2;
            internal bool HasAvx512;
            internal bool Detected;
            /// <summary>
            /// Physical core counts by Windows efficiency class. On a hybrid
            /// part PerformanceCores and EfficiencyCores are both positive;
            /// on a homogeneous part PerformanceCores equals PhysicalCores and
            /// EfficiencyCores is zero. Both stay zero when the topology could
            /// not be read reliably.
            /// </summary>
            internal int PerformanceCores;
            internal int EfficiencyCores;
            /// <summary>Arm64 kernels are NEON; missing x86 AVX2 is not a slowdown signal.</summary>
            internal bool IsArm64;
        }

        internal static class CpuInfo
        {
            private const uint PfAvx2InstructionsAvailable = 40;
            private const uint PfAvx512InstructionsAvailable = 41;
            private static bool read;
            private static CpuProfile profile;

            internal static CpuProfile Read()
            {
                if (read)
                {
                    return profile;
                }
                read = true;
                var result = new CpuProfile();
                result.IsArm64 = WindowsArchitecture.CurrentOs == WindowsArchitectureKind.Arm64;
                result.LogicalCores = Math.Max(1, Environment.ProcessorCount);
                result.PhysicalCores = result.LogicalCores;
                try
                {
                    // Physical cores, not logical threads: the engine's expert
                    // pool is sized by physical cores, and a 4c/8t part should
                    // count as four cores here as well.
                    string processorName = "";
                    using (var searcher = new ManagementObjectSearcher(
                        "SELECT NumberOfCores, Name FROM Win32_Processor"))
                    {
                        int cores = 0;
                        foreach (ManagementBaseObject item in searcher.Get())
                        {
                            using (item)
                            {
                                object value = item["NumberOfCores"];
                                if (value != null)
                                {
                                    cores += Convert.ToInt32(value, CultureInfo.InvariantCulture);
                                }
                                object nameValue = item["Name"];
                                if (nameValue != null && processorName.Length == 0)
                                {
                                    processorName = Convert.ToString(nameValue,
                                        CultureInfo.InvariantCulture).Trim();
                                }
                            }
                        }
                        if (cores > 0)
                        {
                            result.PhysicalCores = Math.Min(cores, result.LogicalCores);
                        }
                        result.ProcessorName = processorName;
                    }
                    // Windows reports one entry per physical core with an
                    // EfficiencyClass; the highest class is P-cores and the
                    // lower class is E-cores. This is topology, not thread count:
                    // a 14-core/20-thread hybrid must expose P=6, E=8, not 20.
                    int performance;
                    int efficiency;
                    int topologyCores;
                    if (TryReadEfficiencyClasses(out performance, out efficiency, out topologyCores) &&
                        topologyCores > 0 && topologyCores == result.PhysicalCores)
                    {
                        result.PerformanceCores = performance;
                        result.EfficiencyCores = efficiency;
                        result.Detected = true;
                    }
                }
                catch
                {
                    // Stripped-down systems may not expose WMI; the logical
                    // count keeps the caps on the safe side.
                }
                if (string.IsNullOrWhiteSpace(result.ProcessorName))
                {
                    result.ProcessorName = (Environment.GetEnvironmentVariable(
                        "PROCESSOR_IDENTIFIER") ?? "").Trim();
                }
                try
                {
                    result.HasAvx2 = IsProcessorFeaturePresent(PfAvx2InstructionsAvailable);
                    result.HasAvx512 = IsProcessorFeaturePresent(PfAvx512InstructionsAvailable);
                }
                catch
                {
                }
                profile = result;
                return result;
            }

            private static bool TryReadEfficiencyClasses(out int performance,
                out int efficiency, out int totalCores)
            {
                performance = 0;
                efficiency = 0;
                totalCores = 0;
                uint length = 0;
                // RelationProcessorCore = 0. One entry per physical core, not
                // per logical processor, and EfficiencyClass separates P/E.
                GetLogicalProcessorInformationEx(0, IntPtr.Zero, ref length);
                if (length == 0)
                {
                    return false;
                }
                IntPtr buffer = Marshal.AllocHGlobal((int)length);
                try
                {
                    if (!GetLogicalProcessorInformationEx(0, buffer, ref length))
                    {
                        return false;
                    }
                    var classes = new SortedDictionary<byte, int>();
                    int offset = 0;
                    while (offset + 8 <= length)
                    {
                        int relationship = Marshal.ReadInt32(buffer, offset);
                        int size = Marshal.ReadInt32(buffer, offset + 4);
                        if (size < 8 || offset + size > length)
                        {
                            return false;
                        }
                        if (relationship == 0)
                        {
                            // SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX header
                            // (8) + Flags (1) + EfficiencyClass (1) + Reserved (20)
                            // + GroupCount (2) = 32 bytes before group masks.
                            if (size < 32)
                            {
                                return false;
                            }
                            byte cls = Marshal.ReadByte(buffer, offset + 9);
                            int count;
                            classes.TryGetValue(cls, out count);
                            classes[cls] = count + 1;
                            totalCores++;
                        }
                        offset += size;
                    }
                    if (offset != length || totalCores <= 0 ||
                        classes.Count == 0 || classes.Count > 2)
                    {
                        return false;
                    }
                    byte highest = 0;
                    foreach (KeyValuePair<byte, int> pair in classes)
                    {
                        if (pair.Key >= highest) highest = pair.Key;
                    }
                    foreach (KeyValuePair<byte, int> pair in classes)
                    {
                        if (pair.Key == highest) performance += pair.Value;
                        else efficiency += pair.Value;
                    }
                    return performance > 0;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }

            [DllImport("kernel32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool IsProcessorFeaturePresent(uint feature);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool GetLogicalProcessorInformationEx(
                int relationshipType, IntPtr buffer, ref uint returnedLength);
        }

        private struct ModelBudget
        {
            internal string Architecture;
            internal bool Known;
            internal bool Dense;
            internal bool FlashNext;
            internal bool AllWeightsOnCard;
            internal bool OneSlot;
            internal bool CanOffload;
            internal bool ExtremeLowBit;
            internal double WeightGib;
            internal double BaseVramGib;
            internal double PleTableGib;
            internal double ExpertGib;
            internal int MinVram;
            internal int PreferredVram;
            internal int MinRam;
            internal double SpillGib;
            internal double EffRamGib;
            internal bool R4Mmap;
            internal string Label;
        }

        internal static AutoTuningPlan Recommend(EngineTuning baseline)
        {
            return Recommend(baseline, AutoTuningProfile.Balanced);
        }

        internal static AutoTuningPlan Recommend(EngineTuning baseline,
            AutoTuningProfile profile)
        {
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
            IList<GpuReading> gpus;
            try
            {
                gpus = GpuInfo.Read();
            }
            catch
            {
                gpus = new List<GpuReading>();
            }
            List<int> preferredCards = GpuInfo.ReadPreferredCardIndices(gpus);
            return Recommend(baseline, gpus, totalMib, profile, preferredCards,
                freeMib, totalCommitMib, availCommitMib);
        }

        /// <summary>
        /// Testable overload. The production path passes the live card list and
        /// physical RAM; a matrix test can pass synthetic cards without touching
        /// the machine or the saved preferences.
        /// </summary>
        internal static AutoTuningPlan Recommend(EngineTuning baseline,
            IList<GpuReading> gpus, double totalRamMib)
        {
            return Recommend(baseline, gpus, totalRamMib, AutoTuningProfile.Balanced,
                null, -1, -1, -1);
        }

        internal static AutoTuningPlan Recommend(EngineTuning baseline,
            IList<GpuReading> gpus, double totalRamMib, AutoTuningProfile profile)
        {
            return Recommend(baseline, gpus, totalRamMib, profile, null, -1, -1, -1);
        }

        internal static AutoTuningPlan Recommend(EngineTuning baseline,
            IList<GpuReading> gpus, double totalRamMib, AutoTuningProfile profile,
            IList<int> preferredCards, double availRamMib)
        {
            return Recommend(baseline, gpus, totalRamMib, profile, preferredCards,
                availRamMib, -1, -1);
        }

        internal static AutoTuningPlan Recommend(EngineTuning baseline,
            IList<GpuReading> gpus, double totalRamMib, AutoTuningProfile profile,
            IList<int> preferredCards, double availRamMib,
            double totalCommitMib, double availCommitMib)
        {
            return Recommend(baseline, gpus, totalRamMib, profile, preferredCards,
                availRamMib, totalCommitMib, availCommitMib, CpuInfo.Read());
        }

        internal static AutoTuningPlan Recommend(EngineTuning baseline,
            AutoTuningProfile profile, string evidenceRoot, string modelPath,
            AutoTuningEnvironment environment = null, EngineChannelSnapshot channel = null)
        {
            AutoTuningEnvironment env = environment ?? AutoTuningEnvironment.ReadLive(channel);
            if (channel == null) channel = env.Channel;
            IList<int> preferred = env.PreferredCards;
            if (channel != null && channel.IsCommunity)
            {
                string noticeZh, noticeEn;
                preferred = GpuInfo.ReadPreferredCardIndices(env.Gpus, channel,
                    out noticeZh, out noticeEn);
            }
            return Recommend(baseline, env.Gpus, env.TotalRamMib, profile,
                preferred, env.FreeRamMib, env.TotalCommitMib,
                env.AvailableCommitMib, env.Cpu, evidenceRoot, modelPath, channel);
        }

        internal static AutoTuningPlan Recommend(EngineTuning baseline,
            IList<GpuReading> gpus, double totalRamMib, AutoTuningProfile profile,
            IList<int> preferredCards, double availRamMib,
            double totalCommitMib, double availCommitMib, CpuProfile cpu)
        {
            return Recommend(baseline, gpus, totalRamMib, profile, preferredCards,
                availRamMib, totalCommitMib, availCommitMib, cpu, null, null);
        }

        internal static AutoTuningPlan Recommend(EngineTuning baseline,
            IList<GpuReading> gpus, double totalRamMib, AutoTuningProfile profile,
            IList<int> preferredCards, double availRamMib,
            double totalCommitMib, double availCommitMib, CpuProfile cpu,
            string evidenceRoot = null, string evidenceModelPath = null,
            EngineChannelSnapshot channel = null)
        {
            if (profile == AutoTuningProfile.Custom)
            {
                // Custom is a UI state, not a solver. If it reaches here, use
                // the neutral balanced vector instead of inventing values.
                profile = AutoTuningProfile.Balanced;
            }
            var plan = new AutoTuningPlan();
            plan.Profile = profile;
            if (baseline == null)
            {
                plan.Summary = UiLanguage.T("没有可用的调优来源。", "No tuning source.");
                plan.Warning = plan.Summary;
                plan.Severity = AutoTuningSeverity.Error;
                return plan;
            }

            // Start from the current page so an auto pass never silently wipes
            // advanced fields that this feature does not own.
            plan.Kv = string.IsNullOrWhiteSpace(baseline.Kv) ? "int8" : baseline.Kv;
            plan.VramReserveMib = baseline.VramReserveMib;
            plan.RamReserveMib = baseline.RamReserveMib;
            plan.Spec = baseline.Spec;
            plan.SuffixDraft = baseline.SuffixDraft;
            plan.Prefill = string.IsNullOrWhiteSpace(baseline.Prefill) ? "auto" : baseline.Prefill;
            plan.MaxRunning = baseline.MaxRunning;
            plan.PrefillCpuSharePercent = baseline.PrefillCpuSharePercent;
            plan.KvResidentAuto = baseline.KvResidentAuto;
            plan.KvResidentTokens = baseline.KvResidentTokens;
            plan.ResidentExperts = baseline.ResidentExperts;
            plan.AdaptSwaps = baseline.AdaptSwaps;
            plan.ResidentBudgetGib = baseline.ResidentBudgetGib;
            plan.PleIo = string.IsNullOrWhiteSpace(baseline.PleIo) ? "direct" : baseline.PleIo;
            plan.PleInflight = baseline.SupportsPleInflight ? baseline.PleInflight : 0;
            plan.Drafter = baseline.Drafter ?? "";
            plan.DraftExperts = baseline.DraftExperts;
            plan.MtpMaxT = baseline.MtpMaxT;
            plan.MtpWindow = baseline.MtpWindow > 0 ? baseline.MtpWindow : 32768;
            plan.PoolWorkers = baseline.PoolWorkers;
            plan.ConversationCacheMib = baseline.ConversationCacheMib;
            plan.ConversationCacheDiskMib = baseline.ConversationCacheDiskMib;

            BasaltModelInfo info = baseline.ModelInfo;
            bool knownModel = info != null && info.Valid;
            plan.HasKnownModel = knownModel;
            if (channel != null && channel.IsCommunity)
            {
                bool hasEligible = false;
                if (gpus != null)
                {
                    foreach (GpuReading candidate in gpus)
                    {
                        if (GpuInfo.CommunityMainEligible(candidate, channel)) { hasEligible = true; break; }
                    }
                }
                if (!hasEligible)
                {
                    plan.Summary = UiLanguage.T(
                        "未检测到已确认的 " + channel.RequiredSm + " 显卡，" + channel.LabelZh + " 渠道无法自动调优。",
                        "No confirmed " + channel.RequiredSm + " GPU was detected; " + channel.LabelEn + " cannot auto tune.");
                    plan.Warning = UiLanguage.T(
                        "社区渠道只对已确认的 " + channel.RequiredSm + " 主卡生成建议，未知算力不会猜测；请改用官方渠道或确认显卡后重试。",
                        "Community channels only tune for a confirmed " + channel.RequiredSm + " main card; unknown capabilities are not guessed. Use the official channel or confirm the GPU.");
                    plan.Severity = AutoTuningSeverity.Error;
                    plan.CanApply = false;
                    return plan;
                }
            }

            // Stage 1 & 2: Hardware probe (honoring saved GPU preferences)
            HardwareProfile hw = ProbeHardware(info, gpus, preferredCards, channel);
            hw.Cpu = cpu;
            plan.HasGpu = hw.Cards.Count > 0;
            plan.CanApply = plan.HasGpu && hw.TotalVramGib > 0;

            double ramGib = totalRamMib > 0 ? totalRamMib / 1024.0 : 0;
            if (hw.UnifiedMemory)
            {
                // Integrated Blackwell (RTX Spark): GPU and CPU share one
                // physical pool. Use the larger reported figure once, never
                // VRAM + RAM as two separate capacities.
                double poolGib = Math.Max(ramGib, Math.Max(hw.TotalVramGib, hw.PrimaryVramGib));
                if (poolGib > 0)
                {
                    hw.TotalVramGib = poolGib;
                    hw.PrimaryVramGib = poolGib;
                    ramGib = poolGib;
                }
                hw.Cpu.IsArm64 = true;
                totalRamMib = ramGib * 1024.0;
                plan.CanApply = plan.HasGpu && hw.TotalVramGib > 0;
            }
            string ramText = ramGib > 0
                ? (hw.UnifiedMemory ? UiLanguage.T("统一内存 ", "Unified ") : "") +
                    Math.Round(ramGib).ToString("0", CultureInfo.InvariantCulture) + "GB"
                : UiLanguage.T("内存未知", "RAM unknown");

            if (!plan.HasGpu)
            {
                plan.Summary = UiLanguage.T(
                    "未检测到可用 NVIDIA 显卡，无法自动适配。",
                    "No usable NVIDIA GPU was detected; auto tuning cannot run.");
                plan.Warning = UiLanguage.T(
                    "Basalt 需要 NVIDIA Blackwell（sm_120）显卡。",
                    "Basalt needs an NVIDIA Blackwell (sm_120) card.");
                plan.Severity = AutoTuningSeverity.Error;
                return plan;
            }

            // Stage 3: Model & memory budget calculation
            plan.VramReserveMib = VramReserve(info, hw.PrimaryVramGib, knownModel, profile);
            plan.RamReserveMib = RamReserve(info, totalRamMib, knownModel, profile);
            int combinedReserve = plan.VramReserveMib +
                (hw.IsPeerPair ? PeerReserve(hw.Cards[1].MemoryTotalMib) : 0);
            // Recommendations are tied to installed hardware capacity only:
            // VRAM-bound choices use total VRAM, RAM-bound choices use total
            // physical RAM. Live free/commit readings are kept for diagnostics
            // and must never shrink the plan just because the service or
            // another app is currently holding memory.
            ModelBudget budget = ComputeBudget(info, hw, ramGib, combinedReserve,
                plan.RamReserveMib, baseline.SupportsExpertCache);

            // Stage 4: Parameter solving across Quality / Balanced / Speed
            plan.Kv = ChooseKv(info, baseline.Kv, hw, budget, combinedReserve, profile, baseline.TuningContext);
            bool qwen4 = IsQwen4Pack(info);
            bool flashPack = IsFlashNvfp4(info);
            bool mx = qwen4 && BasaltModelInspector.HasMxfp8Experts(info);
            if (qwen4)
                FitQwenKv(plan, info, hw, budget, baseline.TuningContext, ramGib);
            plan.KvResidentAuto = false;
            plan.KvResidentTokens = ChooseResidentTokens(info, hw, budget, plan.Kv,
                combinedReserve, profile, ramGib);
            // On fast 16 GiB cards a large FP16 window displaces hot experts.
            // Apply the ceiling before budgeting the host copy and expert spill.
            // Limit the measured policy to the single-card NVFP4 35B layout.
            bool fastQwen16 = qwen4 && !hw.IsPeerPair && BasaltModelInspector.IsQwen4Nvfp4BlockDrafter(info) &&
                hw.PrimaryVramGib >= 14 && hw.PrimaryVramGib < 20 &&
                hw.ComputeScore >= 62;
            bool quality16 = fastQwen16 && profile == AutoTuningProfile.Quality;
            // Only widen verification and FP16 KV residency with the measured RAM headroom
            // (48 GiB nominal, allowing 1 GiB for hardware-reserved memory).
            bool fastQuality = quality16 && plan.Kv == "fp16" && ramGib >= 47;
            if (quality16)
                plan.KvResidentTokens = Math.Min(plan.KvResidentTokens,
                    plan.Kv == "fp16" ? (fastQuality ? 131072 : 65536) : 131072);
            if (qwen4)
                FitQwenCache(plan, baseline, hw, ref budget, ramGib, combinedReserve);

            plan.ResidentExperts = ChooseResidentExperts(baseline.SupportsExpertCache,
                budget, ramGib);
            plan.AdaptSwaps = ChooseAdaptSwaps(baseline.SupportsExpertCache,
                plan.ResidentExperts, ramGib, budget, hw, profile);
            plan.ResidentBudgetGib = 0;
            plan.Spec = ChooseSpec(info, hw, budget, plan.ResidentExperts,
                baseline.SupportsExpertCache, profile, baseline.Spec, fastQuality,
                baseline.TuningContext);
            plan.SuffixDraft = ChooseSuffixDraft(info, knownModel, plan.Spec,
                baseline.SuffixDraft, hw.ComputeScore, profile);
            // Leave the drafter on the engine's automatic choice: on a Qwen4
            // pack that is DMTP (MTP's first token plus a DFlash 2 block),
            // which drafts more tokens per window than MTP or DFlash 2 alone.
            plan.Drafter = "";
            plan.DraftExperts = ChooseDraftExperts(info, baseline, hw, ramGib, profile);
            plan.MtpMaxT = ChooseMtpMaxT(info, baseline, plan.Spec);
            plan.MtpWindow = ChooseMtpWindow(info, baseline, hw, ramGib, plan.Spec, profile);

            plan.Prefill = ChoosePrefill(hw.TotalVramGib, ramGib,
                BasaltModelInspector.SupportsPrefill(info), knownModel,
                hw.ComputeScore, profile);
            plan.PrefillCpuSharePercent = ChoosePrefillShare(
                baseline.SupportsPrefillCpuShare, hw, budget, plan.ResidentExperts, profile);
            plan.MaxRunning = ChooseMaxRunning(hw, budget, baseline.MaxRunningLimit, profile);
            if (qwen4 && (hw.PrimaryVramGib < 14 || (ramGib > 0 && budget.EffRamGib < 12)))
            {
                plan.MaxRunning = 1;
                plan.Prefill = "auto:8192";
            }
            plan.PleIo = ChoosePleIo(baseline.SupportsPleIo, budget, plan.ResidentExperts, ramGib);
            plan.PleInflight = ChoosePleInflight(baseline.SupportsPleInflight,
                qwen4 ? hw.PrimaryVramGib : hw.TotalVramGib,
                hw, ramGib, profile);
            ChooseConversationCache(plan, baseline, hw, budget, ramGib, profile);
            // Leave the resident expert budget automatic (0): a cap below the
            // engine's own host copy pushes experts to the SSD and costs far
            // more decode throughput than the extra RAM saves.
            plan.ResidentBudgetGib = 0;
            if (qwen4 && hw.PrimaryVramGib < 9.7 && plan.Spec > 0)
            {
                // 8GB cards can still use a very small speculative window when
                // the model fits and experts stay resident in RAM; keep it
                // tight so the drafter doesn't crowd out KV/experts.
                int smallCap = profile == AutoTuningProfile.Speed ? 4 : 2;
                if (plan.Spec > smallCap)
                {
                    plan.Spec = smallCap;
                    plan.MtpMaxT = ChooseMtpMaxT(info, baseline, plan.Spec);
                    if (plan.Spec <= 2)
                    {
                        plan.SuffixDraft = Math.Min(plan.SuffixDraft, 1);
                    }
                }
            }
            if ((mx || flashPack) && profile == AutoTuningProfile.Balanced) plan.Spec = Math.Min(plan.Spec, 8);
            if (mx && (!plan.ResidentExperts || budget.EffRamGib - budget.SpillGib < budget.PleTableGib + 18))
                plan.PleIo = "direct";
            if (flashPack)
            {
                plan.PleIo = "direct";
                plan.MaxRunning = 1;
                if (hw.PrimaryVramGib < 28)
                {
                    plan.Prefill = "auto:8192";
                    if (plan.Kv == "fp16") plan.Kv = "int8";
                }
                if (hw.PrimaryVramGib < 23.75) plan.Spec = 0;
                // Only the main card holds streamed KV. A peer can take experts, not this window.
                long bytes = GpuMemory.KvBytesPerPosition(info, plan.Kv);
                if (bytes > 0)
                {
                    double room = hw.PrimaryVramGib - budget.BaseVramGib - plan.VramReserveMib / 1024.0 - 1;
                    int cap = (int)(Math.Max(0, room) * 1073741824.0 / bytes);
                    plan.KvResidentTokens = PickResident(Math.Min(plan.KvResidentTokens, cap),
                        BasaltModelInspector.MinKvResident(info));
                }
            }
            string denseWarning = IsQwen27(info) ? FitQwen27(plan, baseline, hw, budget, ramGib) : null;

            ChooseSpeedAcceleration(plan, baseline, info, hw, budget);

            // Stage 5: Hard invariants & zero-misjudgment guard
            VerifyAndGuard(plan, baseline, info, hw, budget);

            PoolWorkerEvidenceRecord poolEvidence = null;
            // Official 13→12 pool-worker evidence is only validated for the official
            // engine; community builds stay on the engine's own automatic value.
            if (!string.IsNullOrWhiteSpace(evidenceRoot) && qwen4 && hw.Cards.Count == 1 &&
                (channel == null || !channel.IsCommunity))
            {
                string evidenceModel = !string.IsNullOrWhiteSpace(evidenceModelPath)
                    ? evidenceModelPath : info.Path;
                poolEvidence = PoolWorkerEvidence.Find(evidenceRoot, evidenceModel, profile,
                    EffectivePoolSettings(baseline, plan), gpus, totalRamMib, cpu, hw.Cards[0].Index);
            }
            plan.PoolWorkers = knownModel
                ? ChoosePoolWorkers(info, hw, budget, ramGib, profile, poolEvidence)
                : baseline.PoolWorkers;

            // Summary & 3-color status diagnostic
            BuildDiagnostic(plan, info, hw, budget, ramGib, ramText,
                availRamMib, totalCommitMib, availCommitMib, channel);
            if (denseWarning != null && !hw.HasUnsupportedMain)
            {
                plan.Severity = AutoTuningSeverity.Error;
                plan.Warning = denseWarning;
            }
            if (flashPack && !hw.HasUnsupportedMain && hw.PrimaryVramGib < 23.75)
            {
                plan.Warning = UiLanguage.T("Flash-Next 建议主卡至少有 24 GB 显存。peer 副卡只能分担部分计算和专家权重。",
                    "Flash-Next needs a main GPU with at least 24 GB recommended. A peer only shares expert weights and computation.");
                plan.Severity = AutoTuningSeverity.Error;
            }
            else if (flashPack && plan.ResidentExperts && budget.SpillGib > budget.EffRamGib &&
                plan.Severity == AutoTuningSeverity.Ok)
            {
                plan.Warning = UiLanguage.T("Flash-Next 将按可用内存缓存部分专家，其余按需从磁盘读取，解码可能变慢。",
                    "Flash-Next will cache some experts in RAM. Reading the rest from disk can slow decoding.");
                plan.Severity = AutoTuningSeverity.Notice;
            }
            return plan;
        }

        private static HardwareProfile ProbeHardware(BasaltModelInfo info,
            IList<GpuReading> gpus, IList<int> preferredCards,
            EngineChannelSnapshot channel = null)
        {
            List<GpuReading> cards = SelectCards(info, gpus, preferredCards, channel);
            double totalVramMib = 0;
            foreach (GpuReading card in cards)
            {
                if (card != null && card.MemoryTotalMib > 0)
                {
                    totalVramMib += card.MemoryTotalMib;
                }
            }
            double totalVramGib = totalVramMib / 1024.0;
            double primaryVramGib = cards.Count > 0 && cards[0].MemoryTotalMib > 0
                ? cards[0].MemoryTotalMib / 1024.0 : 0;

            int compScore = GpuPerformanceScore(cards);
            int bwScore = GpuBandwidthScore(cards);
            bool unsupportedMain = cards.Count > 0 &&
                (channel != null && channel.IsCommunity
                    ? !GpuInfo.CommunityMainEligible(cards[0], channel)
                    : GpuInfo.TierOf(cards[0]) == GpuInfo.GpuTier.Unsupported);
            bool unified = cards.Count > 0 && cards[0] != null && cards[0].UnifiedMemory;

            return new HardwareProfile
            {
                Cards = cards,
                TotalVramGib = totalVramGib,
                PrimaryVramGib = primaryVramGib,
                ComputeScore = compScore,
                BandwidthScore = bwScore,
                HasUnsupportedMain = unsupportedMain,
                HasUnverified = HasUnverifiedCard(cards, channel),
                IsPeerPair = cards.Count >= 2,
                UnifiedMemory = unified,
                Label = GpuLabel(cards)
            };
        }

        private static ModelBudget ComputeBudget(BasaltModelInfo info, HardwareProfile hw,
            double ramGib, int vramReserveMib, int ramReserveMib, bool supportsExpertCache)
        {
            bool knownModel = info != null && info.Valid;
            string architecture = info == null || info.Architecture == null
                ? "" : info.Architecture.Trim().ToLowerInvariant();
            bool flashNext = knownModel && BasaltModelInspector.IsFlashNext(info);
            bool dense = !knownModel || !info.HasExperts;
            bool allWeightsOnCard = dense ||
                string.Equals(architecture, "qwen35moe", StringComparison.OrdinalIgnoreCase);
            bool oneSlot = knownModel && BasaltModelInspector.IsOneSlot(info);
            double weightGib = info != null && info.Length > 0
                ? info.Length / 1073741824.0 : 0;

            // Dynamic vision weights stay on the host. Include the optional Muse drafter.
            if (architecture == "museglimmer" && weightGib > 0)
                weightGib = 14.6 + (info.HasDrafter ? 1.74 : 0);
            int minVram = MinimumVram(architecture, weightGib, allWeightsOnCard,
                dense, flashNext, knownModel);
            int preferredVram = PreferredVram(info, architecture, weightGib,
                flashNext, knownModel);
            int minRam = MinimumRam(info, architecture, weightGib, dense, flashNext,
                knownModel, hw.TotalVramGib);
            bool canOffload = knownModel && CanOffloadToRam(info, architecture);
            double baseVramGib = BaseVramGib(info, architecture, weightGib, allWeightsOnCard);

            // The full MXFP8 pack uses a Q8_0 table. An expert-only splice
            // can retain the smaller IQ4_NL table, so prefer the section size.
            baseVramGib += GpuMemory.FixedKvMib(info) / 1024.0;
            double pleTableGib = 0;
            if (string.Equals(architecture, "qwen4exp", StringComparison.OrdinalIgnoreCase) &&
                !flashNext && weightGib > 15.0)
            {
                bool q8 = info.GgufBytes > 0 ? info.GgufBytes > 20L * 1073741824 :
                    BasaltModelInspector.HasMxfp8Experts(info);
                pleTableGib = Math.Min(q8 ? 20.3 : 10.73, weightGib * 0.4);
            }

            double vramReserveGib = vramReserveMib / 1024.0;
            bool flashPack = IsFlashNvfp4(info);
            double experts = info != null && info.ExpertBytes > 0 &&
                (architecture == "qwen4exp" || architecture == "mistral5" || architecture == "hy4flash")
                ? info.ExpertBytes / 1073741824.0 : Math.Max(0, weightGib - pleTableGib - baseVramGib);
            double spillGib;
            double vramForExperts;
            double effRamGib;
            if (hw.UnifiedMemory)
            {
                // One shared physical pool: both reserve flags refer to the same
                // pool and are deducted once together, never as two capacities.
                double poolGib = Math.Max(hw.TotalVramGib, ramGib);
                double usableGib = Math.Max(0, poolGib - vramReserveGib - ramReserveMib / 1024.0);
                vramForExperts = Math.Max(0, usableGib - baseVramGib);
                spillGib = (!knownModel || weightGib <= 0 || allWeightsOnCard)
                    ? 0 : Math.Max(0, experts - vramForExperts);
                effRamGib = spillGib > 0.1
                    ? 0 : Math.Max(0, usableGib - baseVramGib - experts);
            }
            else
            {
                vramForExperts = Math.Max(0, hw.TotalVramGib - baseVramGib - vramReserveGib);
                spillGib = (!knownModel || weightGib <= 0 || allWeightsOnCard)
                    ? 0
                    : Math.Max(0, experts - vramForExperts);
                effRamGib = Math.Max(0, ramGib - ramReserveMib / 1024.0);
            }
            bool r4Mmap = supportsExpertCache && !allWeightsOnCard &&
                ramGib > 0 && spillGib > 0.1 && spillGib > effRamGib * 0.85;
            if (flashPack && ramGib > 0)
            {
                // Allow for prompt buffers, checkpoints and the engine's copy/top-up margin.
                // Basalt sizes the partial expert tier itself; never force a fixed host copy.
                effRamGib = Math.Max(0, effRamGib - 6);
                r4Mmap = supportsExpertCache && spillGib > 0.1 && effRamGib < 8;
            }

            return new ModelBudget
            {
                Architecture = architecture,
                Known = knownModel,
                Dense = dense,
                FlashNext = flashNext,
                AllWeightsOnCard = allWeightsOnCard,
                OneSlot = oneSlot,
                CanOffload = canOffload,
                ExtremeLowBit = IsExtremeLowBitModel(info),
                WeightGib = weightGib,
                BaseVramGib = baseVramGib,
                PleTableGib = pleTableGib,
                ExpertGib = experts,
                MinVram = minVram,
                PreferredVram = preferredVram,
                MinRam = minRam,
                SpillGib = spillGib,
                EffRamGib = effRamGib,
                R4Mmap = r4Mmap,
                Label = ModelLabel(info, knownModel)
            };
        }

        private static void VerifyAndGuard(AutoTuningPlan plan, EngineTuning baseline,
            BasaltModelInfo info, HardwareProfile hw, ModelBudget budget)
        {
            // I-1 / Floor: When weights are below minimum VRAM floor, turn off
            // speculative drafting so the drafter doesn't consume the last MiB.
            if (budget.Known && hw.TotalVramGib + 0.25 < budget.MinVram)
            {
                plan.Spec = 0;
                plan.SuffixDraft = 0;
            }

            // I-2: KV precision vs KV residency mutual exclusion.
            if (!budget.Known || !BasaltModelInspector.CanUseKvResident(info, plan.Kv))
            {
                plan.KvResidentAuto = false;
                plan.KvResidentTokens = 0;
            }
            else if (plan.KvResidentTokens > 0)
            {
                int minRes = BasaltModelInspector.MinKvResident(info);
                if (minRes > 0 && plan.KvResidentTokens < minRes)
                {
                    plan.KvResidentTokens = minRes;
                }
                if (info.ContextLength > 0 && plan.KvResidentTokens > info.ContextLength)
                {
                    plan.KvResidentTokens = PickResident((int)Math.Min(int.MaxValue, info.ContextLength), minRes);
                }
            }

            // I-3: Extreme low-bit model protection (no 4-bit KV).
            if (budget.ExtremeLowBit &&
                (string.Equals(plan.Kv, "nvfp4", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(plan.Kv, "q4_0", StringComparison.OrdinalIgnoreCase)))
            {
                string[] supported = BasaltModelInspector.SupportedKvValues(info);
                plan.Kv = ContainsKv(supported, "fp8") ? "fp8"
                    : (ContainsKv(supported, "int8") ? "int8" : supported[0]);
                // I-3 changes the KV layout after I-2 validated residency;
                // re-run the KV/resident guard against the final layout.
                GuardKvResident(plan, baseline, info, budget);
            }

            if (budget.R4Mmap)
            {
                plan.MaxRunning = 1;
                plan.PleIo = "direct";
                plan.Prefill = "auto:8192";
                plan.KvResidentTokens = Math.Min(plan.KvResidentTokens,
                    Math.Max(32768, BasaltModelInspector.MinKvResident(info)));
            }

            // I-4: R4 mmap mode vs speculative decoding mutual exclusion.
            if (baseline.SupportsExpertCache && !plan.ResidentExperts)
            {
                plan.Spec = 0;
                plan.SuffixDraft = 0;
                plan.AdaptSwaps = 0;
                plan.ResidentBudgetGib = 0;
                if (plan.PrefillCpuSharePercent > 20)
                {
                    plan.PrefillCpuSharePercent = 20;
                }
            }

            // I-5: Capability clamping.
            if (budget.Known && !BasaltModelInspector.SupportsPrefill(info))
            {
                plan.Prefill = "auto";
                plan.PrefillCpuSharePercent = 0;
            }
            if (!baseline.SupportsPrefillCpuShare)
            {
                plan.PrefillCpuSharePercent = 0;
            }
            if (!baseline.SupportsPleIo)
            {
                plan.PleIo = "direct";
            }
            if (!baseline.SupportsPleInflight)
            {
                plan.PleInflight = 0;
            }
            if (!baseline.SupportsExpertCache)
            {
                plan.ResidentExperts = false;
                plan.AdaptSwaps = 0;
                plan.ResidentBudgetGib = 0;
            }
            if (budget.OneSlot)
            {
                plan.MaxRunning = 1;
            }
            if (info == null || !info.Valid || !info.HasDrafter)
            {
                plan.Spec = 0;
                plan.SuffixDraft = 0;
            }
            if (plan.Spec <= 0)
            {
                plan.SuffixDraft = 0;
            }
            if (!BasaltModelInspector.SupportsSuffixDraft(info))
            {
                plan.SuffixDraft = 0;
            }
            if (!baseline.SupportsDrafterChoice)
            {
                plan.Drafter = "";
            }
            if (!baseline.SupportsDraftExperts)
            {
                plan.DraftExperts = 0;
            }
            if (!baseline.SupportsMtpMaxT)
            {
                plan.MtpMaxT = 0;
            }
            if (!baseline.SupportsMtpWindow)
            {
                plan.MtpWindow = 32768;
            }
            if (plan.Spec <= 0)
            {
                plan.Drafter = "";
                plan.DraftExperts = 0;
                plan.MtpMaxT = 0;
            }
            GuardKvResident(plan, baseline, info, budget);
            if (!baseline.SupportsConversationCache)
            {
                plan.ConversationCacheMib = 0;
                plan.ConversationCacheDiskMib = 0;
            }
            if (budget.R4Mmap || (baseline.SupportsExpertCache && !plan.ResidentExperts))
            {
                plan.ConversationCacheMib = 0;
                plan.ConversationCacheDiskMib = 0;
                if (plan.Spec > 0 && baseline.SupportsExpertCache && !plan.ResidentExperts)
                {
                    plan.Spec = 0;
                    plan.SuffixDraft = 0;
                    plan.Drafter = "";
                    plan.DraftExperts = 0;
                    plan.MtpMaxT = 0;
                }
            }
            if (budget.Known && hw.TotalVramGib + 0.25 < budget.MinVram)
            {
                plan.RelaxedDrafting = 0;
                plan.RoutePrior = "";
                plan.RouteTailSkip = "";
            }
            if (!BasaltModelInspector.SupportsRelaxedDrafting(info) || plan.Spec <= 0)
            {
                plan.RelaxedDrafting = 0;
            }
            if (!BasaltModelInspector.SupportsLossyRouting(info) ||
                budget.Dense || budget.AllWeightsOnCard || budget.R4Mmap ||
                (baseline.SupportsExpertCache && !plan.ResidentExperts))
            {
                plan.RoutePrior = "";
                plan.RouteTailSkip = "";
            }
        }

        private static void ChooseSpeedAcceleration(AutoTuningPlan plan, EngineTuning baseline,
            BasaltModelInfo info, HardwareProfile hw, ModelBudget budget)
        {
            plan.RelaxedDrafting = 0;
            plan.RoutePrior = "";
            plan.RouteTailSkip = "";
            if (plan.Profile != AutoTuningProfile.Speed || !budget.Known || info == null)
            {
                return;
            }
            if (BasaltModelInspector.SupportsRelaxedDrafting(info) && plan.Spec > 0)
            {
                plan.RelaxedDrafting = 0.3;
            }
            if (BasaltModelInspector.SupportsLossyRouting(info) &&
                !budget.Dense && !budget.AllWeightsOnCard && !budget.R4Mmap &&
                (!baseline.SupportsExpertCache || plan.ResidentExperts) &&
                budget.SpillGib > 0.1)
            {
                bool isQwen4Exp = string.Equals(budget.Architecture, "qwen4exp", StringComparison.OrdinalIgnoreCase);
                if (!isQwen4Exp)
                {
                    // DeepSeek-V4.1 (0.1), ERNIE-5.5 (0.05), Hy4-Flash (0.01) have much smaller
                    // calibrated default priors than Qwen4 (0.5); always defer to engine defaults.
                    plan.RouteTailSkip = "auto";
                    plan.RoutePrior = "auto";
                }
                else
                {
                    double spillRatio = budget.ExpertGib > 0 ? budget.SpillGib / budget.ExpertGib : 1.0;
                    int tier = VramTier(ProfileVramGib(info, hw));
                    if (spillRatio < 0.25)
                    {
                        // Light spill (e.g. 24 GiB card on NVFP4): keep gentle prior and safe auto tail skip.
                        plan.RouteTailSkip = "auto";
                        plan.RoutePrior = "0.25";
                    }
                    else if (tier >= 1 && spillRatio < 0.70)
                    {
                        // Moderate spill on 12–24 GiB cards (e.g. 5070 / 5060 Ti 16G / 5070 Ti 16G /
                        // 5080 / 4080S / 24G MXFP8): use measured Qwen4 Speed optimum.
                        int maxSkip = BasaltModelInspector.MaxRouteTailSkip(info);
                        plan.RouteTailSkip = maxSkip >= 4
                            ? (maxSkip - 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
                            : "auto";
                        plan.RoutePrior = "1";
                    }
                    else
                    {
                        // Extreme spill (8 GiB cards or >=70% experts spilled such as MXFP8 on 16 GiB):
                        // stay on Basalt's calibrated auto prior (0.5) and auto tail skip.
                        plan.RouteTailSkip = "auto";
                        plan.RoutePrior = "auto";
                    }
                }
            }
        }

        private static void GuardKvResident(AutoTuningPlan plan, EngineTuning baseline,
            BasaltModelInfo info, ModelBudget budget)
        {
            if (plan == null) return;
            if (!budget.Known || info == null || !info.Valid ||
                !BasaltModelInspector.CanUseKvResident(info, plan.Kv))
            {
                plan.KvResidentAuto = false;
                plan.KvResidentTokens = 0;
                return;
            }
            if (plan.KvResidentTokens <= 0) return;
            int minRes = BasaltModelInspector.MinKvResident(info);
            long context = info.ContextLength;
            if (context > 0 && plan.KvResidentTokens > context)
            {
                plan.KvResidentTokens = PickResident((int)Math.Min(int.MaxValue, context), minRes);
            }
            if (minRes > 0 && plan.KvResidentTokens < minRes)
            {
                plan.KvResidentTokens = minRes;
            }
            if (plan.KvResidentTokens <= 0)
            {
                plan.KvResidentAuto = false;
            }
        }

        private static void BuildDiagnostic(AutoTuningPlan plan, BasaltModelInfo info,
            HardwareProfile hw, ModelBudget budget, double ramGib, string ramText,
            double availRamMib, double totalCommitMib, double availCommitMib,
            EngineChannelSnapshot channel)
        {
            plan.Summary = hw.UnifiedMemory
                ? string.Format(
                    UiLanguage.T("【{0}】已按 {1} 适配 {2}",
                        "[{0}] Tuned for {1}, {2}"),
                    ProfileLabel(plan.Profile), ramText, budget.Label)
                : string.Format(
                    UiLanguage.T("【{0}】已按 {1} + {2} 内存适配 {3}",
                        "[{0}] Tuned for {1} + {2} RAM, {3}"),
                    ProfileLabel(plan.Profile), hw.Label, ramText, budget.Label);

            double availRamGib = availRamMib > 0 ? availRamMib / 1024.0 : -1;
            double totalCommitGib = totalCommitMib > 0 ? totalCommitMib / 1024.0 : -1;
            double availCommitGib = availCommitMib > 0 ? availCommitMib / 1024.0 : -1;
            double pagefileGib = (ramGib > 0 && totalCommitGib > ramGib)
                ? totalCommitGib - ramGib : 0;
            bool commitTightForSpill = budget.Known && availCommitGib > 0 &&
                budget.SpillGib > 2.0 && availCommitGib < budget.SpillGib + 4.0;
            bool pagefileCushionForModel = pagefileGib >= 4.0 && budget.MinRam > 0 &&
                totalCommitGib >= budget.MinRam;

            if (hw.HasUnsupportedMain)
            {
                plan.Warning = UiLanguage.T(
                    "显卡架构不支持：Basalt 需要 NVIDIA Blackwell（sm_120）主卡，当前主卡为非 Blackwell 架构。",
                    "Unsupported GPU: Basalt requires an NVIDIA Blackwell (sm_120) main GPU; the primary GPU is not Blackwell.");
                plan.Severity = AutoTuningSeverity.Error;
            }
            else if (budget.Known && hw.TotalVramGib + 0.25 < budget.MinVram)
            {
                plan.Warning = string.Format(
                    UiLanguage.T("显存偏小：建议至少 {0}GB，当前 {1}GB；建议换卡或双卡 split。",
                        "Below the validated floor: {0}GB VRAM recommended, {1}GB present; use a larger card or split mode."),
                    budget.MinVram.ToString(CultureInfo.InvariantCulture),
                    Math.Round(hw.TotalVramGib).ToString("0", CultureInfo.InvariantCulture));
                if (budget.FlashNext)
                {
                    plan.Warning += UiLanguage.T(" 该模型基础权重与视觉塔至少需要 24GB 显存。",
                        " Its base weights and vision tower require at least 24GB VRAM.");
                }
                else if (!budget.CanOffload && info != null && info.HasExperts)
                {
                    plan.Warning += UiLanguage.T(" 该模型的专家必须常驻显存。",
                        " Its experts must remain in VRAM.");
                }
                plan.Severity = AutoTuningSeverity.Error;
            }
            else if (budget.Known && budget.AllWeightsOnCard && budget.WeightGib > 0 &&
                hw.TotalVramGib + 0.25 < budget.WeightGib + 1.0)
            {
                plan.Warning = string.Format(
                    UiLanguage.T("显存不足：权重约 {0}GB，当前 {1}GB；建议换更大的卡或双卡 split。",
                        "Weights are about {0}GB but only {1}GB is available; use a larger card or split mode."),
                    Math.Round(budget.WeightGib).ToString("0", CultureInfo.InvariantCulture),
                    Math.Round(hw.TotalVramGib).ToString("0", CultureInfo.InvariantCulture));
                plan.Severity = AutoTuningSeverity.Error;
            }
            else if (commitTightForSpill && (budget.R4Mmap || (ramGib > 0 && ramGib + 0.5 < budget.MinRam)))
            {
                plan.Warning = string.Format(
                    UiLanguage.T("物理内存（{0}GB）与虚拟内存可用提交上限（约 {1}GB）均偏紧，建议调大 Windows 虚拟内存（页面文件）或关闭后台程序以防分配失败。",
                        "Both physical RAM ({0}GB) and available virtual memory commit (~{1}GB) are tight; enlarge the Windows pagefile or close background apps to avoid OOM."),
                    Math.Round(ramGib).ToString("0", CultureInfo.InvariantCulture),
                    Math.Round(availCommitGib).ToString("0", CultureInfo.InvariantCulture));
                plan.Severity = AutoTuningSeverity.Notice;
            }
            else if (budget.Known && budget.CanOffload && budget.PreferredVram > 0 &&
                hw.TotalVramGib + 0.25 < budget.PreferredVram)
            {
                plan.Warning = string.Format(
                    UiLanguage.T("显存低于该包建议的 {0}GB：多出的专家会驻留内存，建议内存至少 {1}GB。",
                        "Below the pack's recommended {0}GB VRAM: extra experts stay in RAM; use at least {1}GB system RAM."),
                    budget.PreferredVram.ToString(CultureInfo.InvariantCulture),
                    budget.MinRam.ToString(CultureInfo.InvariantCulture));
                if (ramGib > 0 && ramGib + 0.5 < budget.MinRam && pagefileCushionForModel)
                {
                    plan.Warning += string.Format(
                        UiLanguage.T(" 当前已开启虚拟内存（总提交上限约 {0}GB），可缓冲溢出但速度会低于纯物理内存。",
                            " Windows virtual memory (~{0}GB total commit) provides overflow headroom, though slower than physical RAM."),
                        Math.Round(totalCommitGib).ToString("0", CultureInfo.InvariantCulture));
                }
                plan.Severity = AutoTuningSeverity.Notice;
            }
            else if (budget.Known && ramGib > 0 && ramGib + 0.5 < budget.MinRam)
            {
                if (pagefileCushionForModel)
                {
                    plan.Warning = string.Format(
                        UiLanguage.T("物理内存偏小（{0}GB / 建议 {1}GB）：已自动保护并辅以虚拟内存（总提交上限约 {2}GB）防爆内存，但更多专家会走硬盘/页面文件。",
                            "Physical RAM is low ({0}GB / {1}GB recommended): virtual memory (~{2}GB total commit) helps prevent OOM, though experts will stream from disk/pagefile."),
                        Math.Round(ramGib).ToString("0", CultureInfo.InvariantCulture),
                        budget.MinRam.ToString(CultureInfo.InvariantCulture),
                        Math.Round(totalCommitGib).ToString("0", CultureInfo.InvariantCulture));
                }
                else
                {
                    plan.Warning = string.Format(
                        UiLanguage.T("内存偏小：此模型建议至少 {0}GB，当前 {1}GB；专家会更多从硬盘读取，可适当增大虚拟内存防溢出。",
                            "RAM is low: {0}GB recommended, {1}GB present; more experts will stream from disk and a larger pagefile helps avoid OOM."),
                        budget.MinRam.ToString(CultureInfo.InvariantCulture),
                        Math.Round(ramGib).ToString("0", CultureInfo.InvariantCulture));
                }
                plan.Severity = AutoTuningSeverity.Notice;
            }
            else if (budget.R4Mmap)
            {
                plan.Warning = pagefileCushionForModel
                    ? string.Format(
                        UiLanguage.T("物理内存不足以常驻全部溢出专家，已切换文件映射（mmap）并关闭投机解码；当前虚拟内存（总提交约 {0}GB）可防 OOM，避免页面文件抖动。",
                            "Physical RAM cannot hold all spilled experts; using file mapping (mmap) with speculation off while virtual memory (~{0}GB total commit) guards against OOM."),
                        Math.Round(totalCommitGib).ToString("0", CultureInfo.InvariantCulture))
                    : UiLanguage.T(
                        "物理内存不足以常驻全部溢出专家，已自动切换文件映射（mmap）并关闭投机解码以防硬盘卡顿。",
                        "RAM cannot hold all spilled experts; switched to file mapping (mmap) and disabled speculation.");
                plan.Severity = AutoTuningSeverity.Notice;
            }
            else if (budget.Known && budget.WeightGib > 0 &&
                (hw.UnifiedMemory ? Math.Max(hw.TotalVramGib, ramGib) : hw.TotalVramGib + ramGib) > 0 &&
                (budget.WeightGib - (string.Equals(plan.PleIo, "ram", StringComparison.OrdinalIgnoreCase) ? 0 : budget.PleTableGib)) >
                    (hw.UnifiedMemory ? Math.Max(hw.TotalVramGib, ramGib) : hw.TotalVramGib + ramGib) - 2.0)
            {
                plan.Warning = hw.UnifiedMemory
                    ? UiLanguage.T(
                        "统一内存小于模型文件，专家会频繁读硬盘，启动和生成都会很慢；请确保虚拟内存足够以防爆内存。",
                        "Unified memory is smaller than the model file; disk streaming will be slow—keep enough virtual memory to prevent OOM.")
                    : UiLanguage.T(
                        "显存加物理内存小于模型文件，专家会频繁读硬盘，启动和生成都会很慢；请确保虚拟内存足够以防爆内存。",
                        "VRAM plus physical RAM is smaller than the model file; disk streaming will be slow—keep enough virtual memory to prevent OOM.");
                plan.Severity = AutoTuningSeverity.Notice;
            }
            else if (commitTightForSpill)
            {
                plan.Warning = string.Format(
                    UiLanguage.T("当前可用提交内存（含虚拟内存）仅约 {0}GB，建议扩大 Windows 虚拟内存或关闭占用内存的程序后再启动。",
                        "Only ~{0}GB of virtual/commit memory is free now; enlarge the pagefile or close heavy apps before starting."),
                    Math.Round(availCommitGib).ToString("0", CultureInfo.InvariantCulture));
                plan.Severity = AutoTuningSeverity.Notice;
            }
            else if (budget.Known && availRamGib > 0 && budget.SpillGib > 1.0 &&
                availRamGib < Math.Min(budget.SpillGib, budget.EffRamGib) * 0.85)
            {
                plan.Warning = string.Format(
                    UiLanguage.T("当前后台占用较高（实时可用物理内存约 {0}GB），建议关闭部分程序后再启动服务。",
                        "Background memory usage is high (~{0}GB physical RAM free now); close heavy apps before starting."),
                    Math.Round(availRamGib).ToString("0", CultureInfo.InvariantCulture));
                plan.Severity = AutoTuningSeverity.Notice;
            }
            else if (budget.Known && hw.HasUnverified && (channel == null || !channel.IsCommunity))
            {
                plan.Warning = UiLanguage.T(
                    "未能确认显卡为 Blackwell（sm_120）；请先用启动预检验证。",
                    "The card could not be confirmed as Blackwell (sm_120); verify with the launch precheck.");
                plan.Severity = AutoTuningSeverity.Notice;
            }
            else if (!budget.Known)
            {
                plan.Warning = UiLanguage.T(
                    "模型未识别，已按通用规则估算；实际以启动预检为准。",
                    "The model was not recognized; these are generic estimates. The launch precheck is authoritative.");
                plan.Severity = AutoTuningSeverity.Notice;
            }
        }

        internal static List<GpuReading> SelectCards(BasaltModelInfo info,
            IList<GpuReading> gpus, IList<int> preferredCards,
            EngineChannelSnapshot channel = null)
        {
            var result = new List<GpuReading>();
            if (gpus == null || gpus.Count == 0)
            {
                return result;
            }
            bool community = channel != null && channel.IsCommunity;

            int limit = community
                ? 1
                : (info != null && info.Valid
                    ? Math.Max(1, GpuInfo.SelectionLimit(info))
                    : 2);

            if (preferredCards != null && preferredCards.Count > 0)
            {
                foreach (int id in preferredCards)
                {
                    if (result.Count >= limit) break;
                    foreach (GpuReading gpu in gpus)
                    {
                        if (gpu != null && gpu.Index == id && !ContainsCard(result, gpu) &&
                            (!community || GpuInfo.CommunityMainEligible(gpu, channel)))
                        {
                            result.Add(gpu);
                            break;
                        }
                    }
                }
                if (result.Count > 0)
                {
                    return result;
                }
            }

            List<int> ids = null;
            if (community)
            {
                ids = GpuInfo.AutomaticCards(info, gpus, channel);
                if (ids.Count == 0) return result;
            }
            else if (info != null && info.Valid)
            {
                try
                {
                    ids = GpuInfo.AutomaticCards(info, gpus);
                }
                catch
                {
                    ids = null;
                }
            }
            if (ids != null && ids.Count > 0)
            {
                foreach (int id in ids)
                {
                    foreach (GpuReading gpu in gpus)
                    {
                        if (gpu != null && gpu.Index == id && !ContainsCard(result, gpu))
                        {
                            result.Add(gpu);
                            break;
                        }
                    }
                }
            }
            if (result.Count == 0)
            {
                if (community) return result;
                GpuReading fallback = null;
                foreach (GpuReading gpu in gpus)
                {
                    if (gpu == null) continue;
                    if (GpuInfo.TierOf(gpu) == GpuInfo.GpuTier.Supported)
                    {
                        fallback = gpu;
                        break;
                    }
                    if (fallback == null || gpu.MemoryTotalMib > fallback.MemoryTotalMib)
                    {
                        fallback = gpu;
                    }
                }
                if (fallback != null) result.Add(fallback);
            }
            return result;
        }

        private static bool ContainsCard(IList<GpuReading> cards, GpuReading candidate)
        {
            foreach (GpuReading card in cards)
            {
                if (ReferenceEquals(card, candidate) ||
                    (card.Index == candidate.Index &&
                     string.Equals(card.Uuid, candidate.Uuid,
                         StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasUnverifiedCard(IList<GpuReading> cards,
            EngineChannelSnapshot channel = null)
        {
            foreach (GpuReading card in cards)
            {
                if (card != null && GpuInfo.TierOf(card, channel) == GpuInfo.GpuTier.Unverified)
                {
                    return true;
                }
            }
            return false;
        }

        private static int MinimumVram(string architecture, double weightGib,
            bool allWeightsOnCard, bool dense, bool flashNext, bool known)
        {
            if (!known || weightGib <= 0) return 0;
            switch (architecture)
            {
                case "museglimmer": return 20;
                case "mistral5": return 16;
                case "gemma4":
                    if (dense) return weightGib > 20 ? 32 : 16;
                    return 16;
                case "qwen35":
                    return 24;
                case "qwen35moe":
                    return 24;
                case "qwen4exp":
                    // Flash-Next's dense/vision base needs a 24GB card. The
                    // 35B-A3B family can push experts into host RAM, so its
                    // hard floor is the compact 8GB pack; a larger pack is a
                    // recommendation, not a hard refusal.
                    if (flashNext) return 24;
                    return 8;
                case "deepseek41":
                    return 16;
                case "hy4flash":
                    return 16;
                case "ernie55":
                    return 16;
                case "inkling2":
                    return 16;
                case "glm5next":
                    return 24;
                default:
                    if (allWeightsOnCard)
                    {
                        return Math.Max(8, (int)Math.Ceiling(weightGib + 1.0));
                    }
                    return dense ? 8 : 16;
            }
        }

        private static int PreferredVram(BasaltModelInfo info, string architecture,
            double weightGib, bool flashNext, bool known)
        {
            if (!known) return 0;
            if (!string.Equals(architecture, "qwen4exp", StringComparison.OrdinalIgnoreCase))
            {
                bool denseModel = info == null || !info.HasExperts;
                return MinimumVram(architecture, weightGib, denseModel, denseModel,
                    flashNext, true);
            }
            if (flashNext) return 24;
            int pack = PackVramTarget(info);
            if (pack > 0) return pack;
            return weightGib > 30 ? 16 : 8;
        }

        private static int PackVramTarget(BasaltModelInfo info)
        {
            if (info == null) return 0;
            string file = string.IsNullOrEmpty(info.Path)
                ? "" : Path.GetFileName(info.Path);
            string text = (info.Name ?? "") + " " + file;
            Match match = Regex.Match(text,
                @"(?<!\d)(8|12|16|24|32)\s*GB(?!\w)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success) return 0;
            int value;
            return int.TryParse(match.Groups[1].Value, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        private static bool CanOffloadToRam(BasaltModelInfo info, string architecture)
        {
            if (info == null || !info.Valid) return false;
            // Qwen3.6's routed experts are GPU-resident and its single-card
            // mode refuses to move them; dense models cannot trade VRAM for
            // RAM either.
            if (string.Equals(architecture, "qwen35moe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(architecture, "qwen35", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(architecture, "glm5next", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (string.Equals(architecture, "qwen4exp", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return info.HasExperts;
        }

        private static int MinimumRam(BasaltModelInfo info, string architecture,
            double weightGib, bool dense, bool flashNext, bool known,
            double totalVramGib)
        {
            if (!known || weightGib <= 0) return 0;
            switch (architecture)
            {
                case "museglimmer": return 32;
                case "mistral5": return 64;
                case "qwen4exp":
                    if (flashNext) return 64;
                    int pack = PackVramTarget(info);
                    int preferred = PreferredVram(info, architecture, weightGib,
                        false, true);
                    int ram = (pack > 0 && pack <= 8 && weightGib <= 30) ? 16 : 32;
                    if (weightGib > 48 && totalVramGib < 48)
                    {
                        ram = Math.Max(ram, 64);
                    }
                    else if (weightGib > 36 && totalVramGib < 24)
                    {
                        ram = Math.Max(ram, 48);
                    }
                    if (totalVramGib > 0 && preferred > totalVramGib + 0.25)
                    {
                        int shortfall = (int)Math.Ceiling(preferred - totalVramGib);
                        ram = Math.Max(ram, 16 + shortfall * 2);
                    }
                    return ram;
                case "deepseek41":
                    return 128;
                case "hy4flash":
                    return 128;
                case "ernie55":
                    return 192;
                case "inkling2":
                    return 32;
                case "gemma4":
                    if (dense) return weightGib > 20 ? 32 : 16;
                    return 32;
                case "qwen35":
                case "qwen35moe":
                    return 32;
                case "glm5next":
                    return 32;
                default:
                    return 16;
            }
        }

        private static int ReserveOffset(AutoTuningProfile profile)
        {
            return profile == AutoTuningProfile.Speed ? -1 : profile == AutoTuningProfile.Quality ? 1 : 0;
        }

        private static int VramReserve(BasaltModelInfo info, double primaryVramGib,
            bool known, AutoTuningProfile profile)
        {
            // Round to 4 GiB bands so driver overhead doesn't move a card down a tier.
            int bands = primaryVramGib > 0 ? (int)Math.Round(primaryVramGib / 4) : 4;
            int balanced = bands <= 2 ? 640 : bands == 3 ? 768 :
                Math.Min(3072, 384 + 128 * bands);
            if (IsQwen27(info) && bands <= 8)
                balanced = bands <= 6 ? 768 : 1152;
            if (IsQwen4Pack(info) && BasaltModelInspector.HasMxfp8Experts(info) && bands >= 4)
                balanced -= 128;
            if (IsFlashNvfp4(info) && bands <= 8)
                balanced = (bands <= 6 ? 896 : 1280) - (IsFlashDq8(info) ? 128 : 0);
            int reserve = balanced + 128 * ReserveOffset(profile);
            int floor = known ? 512 : 1024;
            if (known && BasaltModelInspector.IsFlashNext(info)) floor = 768;
            if (known && string.Equals(info.Architecture, "hy4flash", StringComparison.OrdinalIgnoreCase))
                floor = 1536;
            return Math.Max(floor, Math.Min(4096, reserve));
        }

        // The peer holds experts and prompt buffers. It has a separate engine flag.
        internal static int PeerReserve(double memoryMib)
        {
            if (memoryMib <= 0) return 600;
            return Math.Min(3072, 512 + 128 * Math.Max(1, (int)Math.Round(memoryMib / 8192)));
        }

        internal static int SelectedPeerReserve(IList<GpuReading> readings, IList<int> physicalCards)
        {
            if (physicalCards == null || physicalCards.Count < 2) return 0;
            foreach (GpuReading gpu in readings)
                if (gpu != null && gpu.Index == physicalCards[1]) return PeerReserve(gpu.MemoryTotalMib);
            return 600;
        }

        private static int RamReserve(BasaltModelInfo info, double totalRamMib,
            bool known, AutoTuningProfile profile)
        {
            int floor = known ? BasaltModelInspector.DefaultRamReserve(info) : 2048;
            if (totalRamMib <= 0) return Math.Max(floor, 4096);
            // 16 GiB hosts keep a leaner reserve so Qwen4 can use more RAM
            // for experts and pinned KV; 32 GiB adds 100 MiB to Balanced and
            // Speed headroom.
            bool smallHost = totalRamMib < 20 * 1024;
            if (smallHost && floor == 2048)
            {
                floor = 1536;
            }
            int tier = (int)Math.Round(totalRamMib / 8192);
            int minimumBaseline = smallHost ? 2048 : 2560;
            int baseline = (int)Math.Round(totalRamMib * 0.075 / 512.0) * 512;
            if (baseline < minimumBaseline) baseline = minimumBaseline;
            if (baseline > 19456) baseline = 19456;
            if (tier > 4 && IsQwen27(info)) baseline = Math.Min(19456, baseline + 512);
            if (tier > 4 && IsQwen4Pack(info) && BasaltModelInspector.HasMxfp8Experts(info))
                baseline -= 512;
            if (tier > 4 && IsFlashNvfp4(info)) baseline -= 512;
            int reserve = baseline - 512 * ReserveOffset(profile);
            if (tier == 4 && (profile == AutoTuningProfile.Balanced ||
                profile == AutoTuningProfile.Speed))
            {
                reserve += 100;
            }
            return Math.Max(floor, reserve);
        }

        private static bool IsFlashNvfp4(BasaltModelInfo info)
        {
            return BasaltModelInspector.IsFlashNext(info) && info.HasExperts &&
                string.Equals(info.ExpertFormat, "nvfp4", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsFlashDq8(BasaltModelInfo info)
        {
            // Both community packs share the same experts. The Q8 projections
            // add 685,277,184 bytes to the Q6_K GGUF section.
            if (!string.IsNullOrEmpty(info.DenseFormat)) return info.DenseFormat == "Q8_0";
            return info.GgufBytes == 60381535232L ||
                (info.GgufBytes == 0 && (info.Name ?? "").IndexOf("DQ8", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static bool IsQwen4Pack(BasaltModelInfo info)
        {
            return info != null && info.Valid && info.HasExperts &&
                string.Equals(info.Architecture, "qwen4exp", StringComparison.OrdinalIgnoreCase) &&
                !BasaltModelInspector.IsFlashNext(info) &&
                !BasaltModelInspector.IsStqOrExl3(info) &&
                (BasaltModelInspector.HasMxfp8Experts(info) ||
                 string.Equals(info.ExpertFormat, "nvfp4", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsQwen27(BasaltModelInfo info)
        {
            return info != null && info.Valid && !info.HasExperts &&
                string.Equals(info.Architecture, "qwen35", StringComparison.OrdinalIgnoreCase) &&
                (info.BlockCount == 64 && info.KvAttentionLayers == 16 ||
                 (info.Name ?? "").IndexOf("27B", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 info.Length == 21149505930L);
        }

        private static string FitQwen27(AutoTuningPlan plan, EngineTuning baseline,
            HardwareProfile hw, ModelBudget budget, double ramGib)
        {
            BasaltModelInfo info = baseline.ModelInfo;
            long context = baseline.TuningContext;
            if (info.ContextLength > 0) context = Math.Min(context, info.ContextLength);
            // Peer only pipelines prompts. Dense weights, draft and the KV pool stay on main.
            plan.MaxRunning = 1;
            plan.KvResidentTokens = 0;
            plan.Kv = "int8";
            if (hw.PrimaryVramGib < 23.75)
            {
                plan.Spec = 0;
                return UiLanguage.T("Qwen3.8-27B 建议使用至少 24 GB 显存的主卡。peer 副卡不能分担主卡权重。",
                    "A main GPU with at least 24 GB is recommended for Qwen3.8-27B. A peer cannot share its weights.");
            }
            double hostRoom = ramGib > 0 ? Math.Max(0, budget.EffRamGib - 3.5) : 0;
            // NVFP4 requires an extra 2 KiB per position for prompt reads.
            // It cannot stream or use a peer. Prefer on-device INT8 over spilling FP16
            // on the balanced path. A streamed layer needs one device staging buffer.
            string[] layouts = plan.Profile == AutoTuningProfile.Quality
                ? new[] { "fp16", "int8", "nvfp4" }
                : plan.Profile == AutoTuningProfile.Speed
                    ? new[] { "nvfp4", "int8" } : new[] { "int8", "nvfp4" };
            for (int attempt = 0; attempt < 2; attempt++)
            {
                double gpuRoom = hw.PrimaryVramGib - plan.VramReserveMib / 1024.0 -
                    (plan.Spec > 0 ? 16 : 14) - (info.HasVision ? 1.5 : 1) - 1.0;
                foreach (string layout in layouts)
                {
                    if (layout == "nvfp4" && (hw.IsPeerPair || budget.ExtremeLowBit)) continue;
                    double perToken = GpuMemory.KvBytesPerPosition(info, layout) / 1073741824.0;
                    double full = perToken * context;
                    if (layout == "nvfp4") full += context * 2048.0 / 1073741824.0;
                    if (full <= gpuRoom)
                    {
                        plan.Kv = layout;
                        return null;
                    }
                    if (hw.IsPeerPair || layout == "nvfp4") continue;
                    int tokens = PickResident((int)Math.Max(0, (gpuRoom - full / 16) / perToken), 0);
                    if (tokens > 0 && (context - tokens) * perToken <= hostRoom)
                    {
                        plan.Kv = layout;
                        plan.KvResidentTokens = tokens;
                        return null;
                    }
                }
                if (plan.Spec <= 0) break;
                plan.Spec = 0;
            }
            plan.Spec = 0;
            return hw.IsPeerPair
                ? UiLanguage.T("27B 的 peer 模式要求完整 KV 放在主卡上。请缩短上下文或切回单卡。",
                    "27B peer mode needs the full KV on the main card. Shorten context or use one GPU.")
                : UiLanguage.T("27B 当前上下文的 KV 预算不足，请缩短上下文或释放内存。",
                    "Insufficient KV space for 27B. Shorten context or free memory.");
        }

        private static double QwenPinnedGib(BasaltModelInfo info, string kv, long context)
        {
            long tokens = info.ContextLength > 0 ? Math.Min(info.ContextLength, context) : context;
            // The streamed NVFP4 layout includes block metadata (2.81 GiB at 512K).
            long bytes = GpuMemory.KvBytesPerPosition(info, kv);
            if (kv == "nvfp4") bytes = Math.Max(bytes, 576L * info.KvAttentionLayers);
            return bytes * (double)tokens / 1073741824.0;
        }

        private static void FitQwenKv(AutoTuningPlan plan, BasaltModelInfo info, HardwareProfile hw,
            ModelBudget budget, long context, double ramGib)
        {
            // Host staging, vision and the drafter need space alongside the full pinned KV.
            // Leave room for a portion of the experts; the remainder can be file-backed.
            if (ramGib <= 0 || info.KvAttentionLayers <= 0) return;
            double room = budget.EffRamGib - 3.5 - budget.SpillGib / 0.85;
            double fp16Window = QwenPinnedGib(info, "fp16", Math.Min(context, 131072));
            if (plan.Kv == "fp16" && (hw.PrimaryVramGib < 14 ||
                QwenPinnedGib(info, "fp16", context) + fp16Window > room)) plan.Kv = "int8";
            if (plan.Kv == "int8" && !budget.ExtremeLowBit &&
                (hw.PrimaryVramGib < 10 || QwenPinnedGib(info, "int8", context) > room) &&
                (!hw.IsPeerPair || BasaltModelInspector.SupportsKvOnSecondCard(info, "nvfp4")))
                plan.Kv = "nvfp4";
        }

        private static void FitQwenCache(AutoTuningPlan plan, EngineTuning baseline,
            HardwareProfile hw, ref ModelBudget budget, double ramGib, int combinedReserve)
        {
            // Peer memory can hold experts, but the main card still owns the KV workspace.
            BasaltModelInfo info = baseline.ModelInfo;
            long bytes = GpuMemory.KvBytesPerPosition(info, plan.Kv);
            if (bytes <= 0) return;
            double mainRoom = hw.PrimaryVramGib - plan.VramReserveMib / 1024.0 - budget.BaseVramGib;
            if (hw.UnifiedMemory)
                mainRoom -= plan.RamReserveMib / 1024.0;
            int cap = hw.PrimaryVramGib < 10 ? 32768 : hw.PrimaryVramGib < 14 ? 65536 : 1048576;
            int byMemory = (int)(Math.Max(0, mainRoom - 1) * 1073741824.0 / bytes);
            plan.KvResidentTokens = PickResident(Math.Min(plan.KvResidentTokens, Math.Min(cap, byMemory)),
                BasaltModelInspector.MinKvResident(info));
            if (ramGib <= 0) return;
            double pinned = QwenPinnedGib(info, plan.Kv, baseline.TuningContext);
            if (plan.Profile == AutoTuningProfile.Speed && plan.KvResidentTokens > 0 &&
                !hw.UnifiedMemory && budget.SpillGib <= 0.1)
            {
                double totalRoom = hw.TotalVramGib - combinedReserve / 1024.0 -
                    budget.BaseVramGib - budget.ExpertGib;
                if (mainRoom >= pinned + 1.5 && totalRoom >= pinned + 1.5)
                {
                    plan.KvResidentTokens = 0;
                }
            }
            if (budget.EffRamGib < pinned + 3.5 && mainRoom >= pinned + 1)
                plan.KvResidentTokens = 0;
            double hostKv = plan.KvResidentTokens > 0 ? pinned : 0;
            budget.EffRamGib = Math.Max(0, budget.EffRamGib - hostKv - 3.5);
            // The launch document clips residency to the active context. Before
            // falling back to mapped experts, try smaller GPU windows with the
            // same precision. Charge the host staging buffer only once.
            int floor = Math.Max(32768, BasaltModelInspector.MinKvResident(info));
            while (true)
            {
                long resident = plan.KvResidentTokens;
                if (baseline.TuningContext > 0) resident = Math.Min(resident, baseline.TuningContext);
                double gpuKv = resident > 0 ? resident * (double)bytes / 1073741824.0 : pinned;
                double expertSpace;
                if (hw.UnifiedMemory)
                {
                    // Unified memory has one shared pool. The RAM reserve, host
                    // KV/copy and the 3.5 GiB staging margin come from the same
                    // capacity as GPU KV and experts; never reassign one of
                    // those reservations to make a spilled plan look resident.
                    double sharedReserve = combinedReserve / 1024.0 +
                        plan.RamReserveMib / 1024.0;
                    expertSpace = Math.Max(0, hw.TotalVramGib - budget.BaseVramGib -
                        gpuKv - hostKv - 3.5 - sharedReserve);
                }
                else
                {
                    expertSpace = Math.Max(0, hw.TotalVramGib - budget.BaseVramGib - gpuKv -
                        combinedReserve / 1024.0);
                }
                budget.SpillGib = Math.Max(0, budget.ExpertGib - expertSpace);
                if (hw.UnifiedMemory)
                {
                    double leftover = Math.Max(0, expertSpace - budget.ExpertGib);
                    budget.EffRamGib = budget.SpillGib > 0.1 ? 0 : leftover;
                    budget.R4Mmap = baseline.SupportsExpertCache && budget.SpillGib > 0.1;
                }
                else
                {
                    budget.R4Mmap = baseline.SupportsExpertCache && budget.SpillGib > 0.1 &&
                        budget.SpillGib > budget.EffRamGib * 0.85;
                }
                // Preserve conservative streaming on 16 GiB hosts. A smaller
                // window there leaves too little margin for expert workers.
                if (!budget.R4Mmap || resident <= floor || ramGib < 23 ||
                    !BasaltModelInspector.IsQwen4Nvfp4BlockDrafter(info)) break;
                int smaller = PickResident((int)resident - 1, floor);
                if (smaller < floor || smaller >= resident) break;
                plan.KvResidentTokens = smaller;
            }
        }

        private static string ChooseKv(BasaltModelInfo info, string current,
            HardwareProfile hw, ModelBudget budget, int vramReserveMib,
            AutoTuningProfile profile, long context)
        {
            string[] supported = budget.Known
                ? BasaltModelInspector.SupportedKvValues(info)
                : new[] { "int8", "fp16", "fp8", "nvfp4", "q4_0", "k8v4", "k8v5" };
            if (supported == null || supported.Length == 0)
            {
                return string.IsNullOrWhiteSpace(current) ? "int8" : current;
            }

            // Unknown architectures leave their existing precision untouched
            // when valid rather than guessing a dialect flag the engine refuses.
            if (!budget.Known || !BasaltModelInspector.IsKnownArchitecture(info))
            {
                if (!string.IsNullOrWhiteSpace(current) &&
                    IsLegalKv(info, supported, current, hw.IsPeerPair, budget.ExtremeLowBit))
                {
                    return current;
                }
                return ContainsKv(supported, "int8") ? "int8" : supported[0];
            }

            if (budget.Architecture == "mistral5")
                return profile == AutoTuningProfile.Quality ? "int8" : "fp8";
            if (budget.Architecture == "museglimmer")
            {
                // INT8 decodes faster than NVFP4 on Muse. Compress only under pressure.
                double room = hw.TotalVramGib - budget.BaseVramGib - vramReserveMib / 1024.0;
                int tokens = (int)Math.Min(1048576L, context > 0 ? context : 32768L);
                double available = (room - 0.75) * 1073741824.0;
                if (profile == AutoTuningProfile.Quality &&
                    available >= tokens * GpuMemory.KvBytesPerPosition(info, "fp16")) return "fp16";
                return available >= tokens * GpuMemory.KvBytesPerPosition(info, "int8") ? "int8" : "nvfp4";
            }

            if (profile == AutoTuningProfile.Speed)
            {
                // Speed is the throughput tier: packed KV layouts cut the
                // per-token memory read and open a clear gap from Balanced.
                string[] speedOrder = { "nvfp4", "q4_0", "fp8", "int8", "k8v4", "k8v5", "fp16" };
                foreach (string candidate in speedOrder)
                {
                    if (IsLegalKv(info, supported, candidate, hw.IsPeerPair, budget.ExtremeLowBit))
                    {
                        return candidate;
                    }
                }
            }

            if (profile == AutoTuningProfile.Quality)
            {
                string qualityPick = ChooseQualityKv(info, supported, hw, budget, vramReserveMib);
                if (qualityPick != null &&
                    IsLegalKv(info, supported, qualityPick, hw.IsPeerPair, budget.ExtremeLowBit))
                {
                    return qualityPick;
                }
            }

            // Balanced (and fallback): fast card gets precise int8/fp16 when
            // VRAM allows; bandwidth-limited card uses fp8/nvfp4.
            bool fastCard = hw.ComputeScore >= 65 && hw.BandwidthScore >= 45;
            string preferred = null;
            switch (budget.Architecture)
            {
                case "qwen4exp":
                    // Balanced keeps int8 on 12GB and larger cards so the
                    // quality/speed midpoint is decided by the installed VRAM
                    // tier rather than by whichever tier happens to leave
                    // more free memory. Only 8GB cards drop to nvfp4 to leave
                    // room for experts; Speed remains nvfp4 on every tier.
                    if (hw.TotalVramGib < 10.0) preferred = "nvfp4";
                    else preferred = "int8";
                    if (budget.FlashNext && hw.TotalVramGib < 24) preferred = "nvfp4";
                    break;
                case "deepseek41":
                    preferred = "fp8";
                    break;
                case "qwen35":
                case "qwen35moe":
                    // qwen35/qwen35moe do NOT support fp8, and nvfp4 disables
                    // kv-resident + peer mode. Keep int8 as the balanced default.
                    preferred = "int8";
                    break;
                case "hy4flash":
                case "ernie55":
                    preferred = "fp8";
                    break;
                case "inkling2":
                    preferred = hw.TotalVramGib < 20
                        ? "fp8"
                        : (fastCard ? "int8" : "fp8");
                    break;
                case "gemma4":
                    preferred = hw.TotalVramGib < 24
                        ? "fp8"
                        : (fastCard ? "fp16" : "fp8");
                    break;
                case "glm5next":
                    preferred = "fp16";
                    break;
            }

            if (preferred != null &&
                IsLegalKv(info, supported, preferred, hw.IsPeerPair, budget.ExtremeLowBit))
            {
                return preferred;
            }
            if (!string.IsNullOrWhiteSpace(current) &&
                IsLegalKv(info, supported, current, hw.IsPeerPair, budget.ExtremeLowBit))
            {
                return current;
            }
            foreach (string fallback in new[] { "int8", "fp8", "fp16", "k8v5", "nvfp4" })
            {
                if (IsLegalKv(info, supported, fallback, hw.IsPeerPair, budget.ExtremeLowBit))
                {
                    return fallback;
                }
            }
            return supported[0];
        }

        private static string ChooseQualityKv(BasaltModelInfo info, string[] supported,
            HardwareProfile hw, ModelBudget budget, int vramReserveMib)
        {
            double freeGib = hw.TotalVramGib - budget.BaseVramGib - vramReserveMib / 1024.0;
            switch (budget.Architecture)
            {
                case "gemma4":
                    // Gemma 4 <24GB cards silently drop fp16 -> fp8 at >=128K in
                    // KvForContext; use fp8 below 24GB and fp16 at >=24GB.
                    return hw.TotalVramGib >= 24 ? "fp16" : "fp8";
                case "qwen4exp":
                    if (budget.FlashNext && hw.TotalVramGib < 24) return "int8";
                    if (hw.TotalVramGib < 14) return freeGib >= 3.0 ? "int8" : "nvfp4";
                    if (hw.TotalVramGib < 20)
                    {
                        // Allow fp16 on >=16GB cards only when free VRAM comfortably
                        // holds 64K fp16 KV without starving experts.
                        long fp16Bytes = GpuMemory.KvBytesPerPosition(info, "fp16");
                        double needed64kGib = fp16Bytes > 0
                            ? 65536.0 * fp16Bytes / 1073741824.0 : 2.0;
                        return freeGib >= needed64kGib + 4.0 ? "fp16" : "int8";
                    }
                    return "fp16";
                case "qwen35":
                case "qwen35moe":
                    if (hw.TotalVramGib >= 28 && freeGib >= 5.0) return "fp16";
                    return "int8";
                case "deepseek41":
                case "hy4flash":
                case "ernie55":
                    if (hw.TotalVramGib >= 28) return "fp16";
                    return "fp8";
                case "inkling2":
                    if (hw.TotalVramGib >= 24) return "fp16";
                    return "int8";
                case "glm5next":
                    return "fp16";
                default:
                    return hw.TotalVramGib >= 24 ? "fp16" : "int8";
            }
        }

        private static bool IsLegalKv(BasaltModelInfo info, string[] supported,
            string candidate, bool isPeerPair, bool lowBitForbidden)
        {
            if (!ContainsKv(supported, candidate))
            {
                return false;
            }
            if (lowBitForbidden &&
                (string.Equals(candidate, "nvfp4", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(candidate, "q4_0", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
            if (isPeerPair && !BasaltModelInspector.SupportsKvOnSecondCard(info, candidate))
            {
                return false;
            }
            return true;
        }

        private static bool IsExtremeLowBitModel(BasaltModelInfo info)
        {
            if (info == null) return false;
            string text = ((info.Name ?? "") + " " + (info.Path ?? "")).ToUpperInvariant();
            return text.Contains("IQ1_M") || text.Contains("UD-IQ1") ||
                text.Contains("IQ1_S") || text.Contains("IQ2_XXS");
        }

        private static bool ContainsKv(string[] values, string wanted)
        {
            foreach (string value in values)
            {
                if (string.Equals(value, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static int ChooseResidentTokens(BasaltModelInfo info, HardwareProfile hw,
            ModelBudget budget, string kv, int vramReserveMib, AutoTuningProfile profile,
            double ramGib)
        {
            if (!budget.Known || info == null || !BasaltModelInspector.CanUseKvResident(info, kv))
            {
                return 0;
            }
            double freeGib = hw.TotalVramGib - budget.BaseVramGib - vramReserveMib / 1024.0;
            if (freeGib <= 0.75)
            {
                return 0;
            }

            // Respect the KV share budget: dense/all-resident models can spend
            // up to 85% of remaining VRAM on KV; hybrid MoE keeps headroom for
            // hot routed experts so KV doesn't push all experts off GPU.
            double kvShare;
            if (budget.AllWeightsOnCard)
            {
                kvShare = 0.85;
            }
            else if (profile == AutoTuningProfile.Quality)
            {
                // 60% lets a 24GB fast card reach its 512K quality window;
                // 55% capped just below the 512K step on 23.9GiB cards.
                kvShare = 0.60;
            }
            else if (profile == AutoTuningProfile.Balanced)
            {
                kvShare = 0.40;
            }
            else
            {
                kvShare = 0.30;
            }

            int baseCap = ResidentCap(budget.Architecture, hw.TotalVramGib,
                budget.WeightGib, info.ContextLength);
            int nominalCap = HardwareResidentCap(hw.TotalVramGib);
            int contextLimit = info.ContextLength > 0
                ? (int)Math.Min(int.MaxValue, info.ContextLength) : 1048576;
            // Quality can use one larger prefix-residency window on 16/24 GB
            // fast cards when VRAM and RAM allow; Balanced uses half of that
            // window and Speed halves Balanced again so the three profiles have
            // a clear, measurable residency ladder instead of collapsing to the
            // same value. Entry 16GB cards keep the conservative caps.
            int qualityCap = baseCap;
            if (hw.ComputeScore >= 62 && hw.TotalVramGib < 28 && baseCap >= 131072 &&
                baseCap == Math.Min(nominalCap, contextLimit) && baseCap < 1048576)
            {
                qualityCap = Math.Min(1048576,
                    Math.Min(contextLimit, baseCap * 2));
            }
            // 12 GB Quality can hold 64K when the host has real room for the
            // pinned window plus spilled experts. A 16 GB or nearly-full host
            // keeps 32K so residency doesn't push the process into the pagefile.
            if (profile == AutoTuningProfile.Quality && baseCap >= 65536 &&
                hw.TotalVramGib >= 10 && hw.TotalVramGib < 14 &&
                !HasHostRoomForResidentWindow(info, budget, kv, 65536, ramGib))
            {
                qualityCap = Math.Min(qualityCap, 32768);
            }
            int balancedCap = qualityCap <= 32768
                ? qualityCap : Math.Max(32768, qualityCap / 2);
            if (hw.ComputeScore < 62 && hw.TotalVramGib < 20)
            {
                balancedCap = Math.Min(balancedCap, 65536);
            }
            int cap;
            if (profile == AutoTuningProfile.Quality)
            {
                cap = qualityCap;
            }
            else if (profile == AutoTuningProfile.Balanced)
            {
                cap = balancedCap;
            }
            else
            {
                cap = balancedCap <= 32768
                    ? balancedCap : Math.Max(32768, balancedCap / 2);
            }
            long bytes = GpuMemory.KvBytesPerPosition(info, kv);
            int byMemory = cap;
            if (bytes > 0)
            {
                double usableGib = Math.Max(0.5, freeGib * kvShare);
                double positions = usableGib * 1024.0 * 1024.0 * 1024.0 / bytes;
                if (positions < byMemory)
                {
                    byMemory = (int)Math.Max(0, Math.Min(int.MaxValue, positions));
                }
            }

            int limit = Math.Min(cap, byMemory);
            if (profile == AutoTuningProfile.Speed)
            {
                int speedCeiling = SpeedResidentCeiling(hw.TotalVramGib, hw.ComputeScore);
                if (limit > speedCeiling)
                {
                    limit = speedCeiling;
                }
            }

            int minimum = BasaltModelInspector.MinKvResident(info);
            if (minimum > 0 && limit > 0 && limit < minimum)
            {
                // If VRAM still physically fits minimum (using full freeGib),
                // honor the model's minimum resident floor; otherwise return 0.
                if (bytes <= 0 || freeGib * 0.90 * 1073741824.0 / bytes >= minimum)
                {
                    limit = minimum;
                }
                else
                {
                    return 0;
                }
            }
            return PickResident(limit, minimum);
        }

        private static bool HasHostRoomForResidentWindow(BasaltModelInfo info,
            ModelBudget budget, string kv, int tokens, double ramGib)
        {
            if (info == null || ramGib < 24.0)
            {
                return false;
            }
            long bytes = GpuMemory.KvBytesPerPosition(info, kv);
            if (string.Equals(kv, "nvfp4", StringComparison.OrdinalIgnoreCase) &&
                info.KvAttentionLayers > 0)
            {
                bytes = Math.Max(bytes, 576L * info.KvAttentionLayers);
            }
            if (bytes <= 0)
            {
                bytes = 1024;
            }
            double pinnedGib = bytes * (double)tokens / 1073741824.0;
            // EffRamGib already excludes the host reserve; keep 3.5 GiB for
            // host buffers plus ~2 GiB cushion before accepting the pinned window.
            double spareGib = budget.EffRamGib - Math.Max(0, budget.SpillGib) - pinnedGib;
            return spareGib >= 5.5;
        }

        private static int SpeedResidentCeiling(double totalVramGib, int gpuScore)
        {
            int ceiling;
            if (totalVramGib < 14) ceiling = 32768;
            else if (totalVramGib < 20) ceiling = gpuScore >= 65 ? 131072 : 65536;
            else if (totalVramGib < 28) ceiling = gpuScore >= 80 ? 131072 : 65536;
            else if (totalVramGib < 40) ceiling = 262144;
            else ceiling = 524288;

            if (gpuScore < 45) ceiling = Math.Min(ceiling, 32768);
            else if (gpuScore < 65) ceiling = Math.Min(ceiling, 65536);
            return ceiling;
        }

        private static double BaseVramGib(BasaltModelInfo info, string architecture,
            double weightGib, bool allWeightsOnCard)
        {
            if (allWeightsOnCard) return weightGib;
            switch (architecture)
            {
                case "mistral5":
                    return info.ExpertBytes > 0
                        ? Math.Max(0, weightGib - info.ExpertBytes / 1073741824.0 - (info.HasVision ? 3.1 : 0))
                        : 8.0;
                case "qwen4exp":
                    if (!BasaltModelInspector.IsFlashNext(info)) return 4.5;
                    return IsFlashDq8(info) ? 20.64 : 20.0;
                case "deepseek41":
                    return 8.0;
                case "hy4flash":
                    return 7.6;
                case "ernie55":
                    return 9.1;
                case "inkling2":
                    return 1.6;
                case "gemma4":
                    // The 26B A4B's dense part is 2.6 GiB; the 12B/31B are
                    // dense and are already covered by allWeightsOnCard.
                    return 2.6;
                default:
                    return Math.Min(24.0, weightGib * 0.25);
            }
        }

        private static int HardwareResidentCap(double totalVramGib)
        {
            if (totalVramGib < 10) return 32768;
            if (totalVramGib < 14) return 65536;
            if (totalVramGib < 20) return 131072;
            if (totalVramGib < 28) return 262144;
            if (totalVramGib < 40) return 524288;
            return 1048576;
        }

        private static int ResidentCap(string architecture, double totalVramGib,
            double weightGib, long modelContext)
        {
            int cap = HardwareResidentCap(totalVramGib);

            switch (architecture)
            {
                case "qwen4exp":
                    if (totalVramGib < 11.5) cap = Math.Min(cap, 32768);
                    break;
                case "qwen35":
                    cap = Math.Min(cap, totalVramGib < 28 ? 65536 : 262144);
                    break;
                case "qwen35moe":
                    cap = Math.Min(cap, totalVramGib < 28 ? 65536 : 262144);
                    break;
                case "gemma4":
                    if (weightGib > 20) cap = Math.Min(cap, totalVramGib < 28 ? 65536 : 131072);
                    else if (totalVramGib < 20) cap = Math.Min(cap, 131072);
                    else cap = Math.Min(cap, 262144);
                    break;
                case "inkling2":
                    if (totalVramGib < 20) cap = Math.Min(cap, 65536);
                    break;
            }

            if (modelContext > 0 && cap > modelContext)
            {
                cap = (int)Math.Min(int.MaxValue, modelContext);
            }
            return cap;
        }

        private static int PickResident(int limit, int minimum)
        {
            if (limit <= 0) return 0;
            int best = 0;
            foreach (int candidate in ResidentChoices)
            {
                if (candidate < minimum) continue;
                if (candidate <= limit && candidate > best)
                {
                    best = candidate;
                }
            }
            if (best == 0 && minimum > 0 && minimum <= limit)
            {
                best = minimum;
            }
            return best;
        }

        private static int ChooseSpec(BasaltModelInfo info, HardwareProfile hw,
            ModelBudget budget, bool residentExperts, bool supportsExpertCache,
            AutoTuningProfile profile, int currentSpec, bool fastQuality, long tuningContext)
        {
            if (!budget.Known || info == null || !info.HasDrafter) return 0;
            if (hw.TotalVramGib + 0.25 < budget.MinVram) return 0;
            if (budget.Architecture == "museglimmer" || budget.Architecture == "mistral5")
                return BasaltModelInspector.DefaultSpec(info);
            if (supportsExpertCache && !residentExperts) return 0;

            if (string.Equals(budget.Architecture, "inkling2", StringComparison.OrdinalIgnoreCase) &&
                hw.TotalVramGib < 20)
            {
                return 0;
            }
            if (string.Equals(budget.Architecture, "qwen35", StringComparison.OrdinalIgnoreCase) &&
                hw.TotalVramGib < 28)
            {
                long effectiveCtx = info.ContextLength > 0 && tuningContext > 0
                    ? Math.Min(tuningContext, info.ContextLength)
                    : (tuningContext > 0 ? tuningContext : info.ContextLength);
                bool allow24Speed = profile == AutoTuningProfile.Speed &&
                    hw.PrimaryVramGib >= 23.75 && effectiveCtx > 0 && effectiveCtx <= 131072;
                if (!allow24Speed)
                {
                    return 0;
                }
            }
            if (string.Equals(budget.Architecture, "gemma4", StringComparison.OrdinalIgnoreCase) &&
                budget.Dense && budget.WeightGib > 20 && hw.TotalVramGib < 31.5)
            {
                return 0;
            }
            if (string.Equals(budget.Architecture, "deepseek41", StringComparison.OrdinalIgnoreCase) &&
                hw.TotalVramGib < 20)
            {
                return 0;
            }

            int defaultSpec = BasaltModelInspector.DefaultSpec(info);
            // Path independence: when the pack publishes no default draft
            // depth, the fallback must not depend on whatever custom value
            // happened to be on disk before the user picked this profile.
            int fallbackSpec = Math.Min(8, BasaltModelInspector.MaxSpec(info));
            int value = defaultSpec > 0 ? defaultSpec : fallbackSpec;
            if (value <= 0) return 0;

            if (hw.ComputeScore < 45 && value > 4) value = 4;
            else if (hw.ComputeScore < 62 && value > 8) value = 8;

            // A smaller FP16 resident window frees room for hot experts and
            // lets Quality verify more draft tokens without changing KV precision.
            bool qwen4Family = string.Equals(budget.Architecture, "qwen4exp",
                    StringComparison.OrdinalIgnoreCase) && !budget.FlashNext;
            if (qwen4Family && hw.ComputeScore >= 62 && hw.TotalVramGib >= 14)
            {
                int tierCap = profile == AutoTuningProfile.Quality ? (fastQuality ? 6 : 4)
                    : (profile == AutoTuningProfile.Balanced ? 6 : 8);
                if (value > tierCap) value = tierCap;
            }
            else if (profile == AutoTuningProfile.Quality)
            {
                int qCap = hw.ComputeScore < 45 ? 2
                    : (hw.ComputeScore >= 65 && hw.TotalVramGib >= 14 ? 6 : 4);
                if (value > qCap) value = qCap;
            }
            else if (profile == AutoTuningProfile.Balanced)
            {
                int bCap = hw.TotalVramGib >= 24 ? 8
                    : (hw.ComputeScore >= 62 && hw.TotalVramGib >= 14 ? 8 : 4);
                if (value > bCap) value = bCap;
            }
            if (profile == AutoTuningProfile.Speed && !qwen4Family && hw.ComputeScore >= 45)
            {
                int maxSpec = BasaltModelInspector.MaxSpec(info);
                if (string.Equals(budget.Architecture, "deepseek41", StringComparison.OrdinalIgnoreCase) &&
                    hw.TotalVramGib >= 20 && maxSpec > 0)
                {
                    value = Math.Max(value, Math.Min(8, maxSpec));
                }
                else if (string.Equals(budget.Architecture, "gemma4", StringComparison.OrdinalIgnoreCase) &&
                         hw.ComputeScore >= 55 && maxSpec > 0)
                {
                    value = Math.Max(value, Math.Min(8, maxSpec));
                }
                else if (string.Equals(budget.Architecture, "qwen35moe", StringComparison.OrdinalIgnoreCase) &&
                         hw.ComputeScore >= 62 && hw.TotalVramGib >= 24 && maxSpec > 0)
                {
                    int target = hw.TotalVramGib >= 31.5 && hw.ComputeScore >= 80 ? 16 : 12;
                    value = Math.Max(value, Math.Min(target, maxSpec));
                }
            }
            if (hw.TotalVramGib < 9.7)
            {
                // 8GB cards have very little spare VRAM; still allow a small
                // speculative window when the model fits and experts stay in RAM.
                int smallCap = profile == AutoTuningProfile.Speed ? 4 : 2;
                if (value > smallCap) value = smallCap;
            }
            return value;
        }

        private static int ChooseSuffixDraft(BasaltModelInfo info, bool known,
            int spec, int currentSuffix, int computeScore, AutoTuningProfile profile)
        {
            if (!known || info == null || spec <= 0 ||
                !BasaltModelInspector.SupportsSuffixDraft(info))
            {
                return 0;
            }
            int value = BasaltModelInspector.DefaultSuffix(info);
            if (value <= 0 && currentSuffix > 0)
            {
                value = Math.Min(4, currentSuffix);
            }
            if (profile == AutoTuningProfile.Speed && computeScore >= 40)
            {
                value = 4;
            }
            return value;
        }

        private static string ChoosePrefill(double totalVramGib, double ramGib,
            bool supported, bool known, int gpuScore, AutoTuningProfile profile)
        {
            if (!known || !supported) return "auto";
            bool lowRam = ramGib > 0 && ramGib < 24;
            if (totalVramGib < 10 || lowRam)
            {
                return "auto:8192";
            }
            if (totalVramGib < 20)
            {
                if (profile == AutoTuningProfile.Quality)
                {
                    return gpuScore >= 65 ? "auto:16384" : "auto:8192";
                }
                if (profile == AutoTuningProfile.Balanced)
                {
                    return gpuScore >= 55 ? "auto:16384" : "auto:8192";
                }
                // Cap <20GB cards at auto:16384 in Speed (27K-prompt testing on
                // 5070 Ti 16GB showed auto:16384 outperforms auto:32768 by ~15%).
                return "auto:16384";
            }
            if (profile == AutoTuningProfile.Quality)
            {
                return totalVramGib >= 30 ? "auto:32768" : "auto:16384";
            }
            return "auto:32768";
        }

        private static int ChoosePrefillShare(bool supported, HardwareProfile hw,
            ModelBudget budget, bool residentExperts, AutoTuningProfile profile)
        {
            if (!supported) return 0;
            if (budget.SpillGib <= 0.1) return 0;
            int value;
            if (hw.ComputeScore >= 80)
            {
                bool strongCpu = hw.Cpu.PhysicalCores >= 8 && (hw.Cpu.HasAvx2 || hw.Cpu.IsArm64);
                value = profile == AutoTuningProfile.Quality ? 10
                    : (profile == AutoTuningProfile.Speed && strongCpu ? 20 : 15);
            }
            else if (hw.ComputeScore >= 65)
            {
                bool strongCpu = hw.Cpu.PhysicalCores >= 8 && (hw.Cpu.HasAvx2 || hw.Cpu.IsArm64);
                value = profile == AutoTuningProfile.Quality ? 15
                    : (profile == AutoTuningProfile.Speed && strongCpu ? 25 : 20);
            }
            else if (budget.EffRamGib > 0 && budget.EffRamGib < 22)
            {
                value = profile == AutoTuningProfile.Quality ? 30
                    : (profile == AutoTuningProfile.Speed ? 40 : 35);
            }
            else
            {
                value = profile == AutoTuningProfile.Quality ? 20
                    : (profile == AutoTuningProfile.Speed ? 30 : 25);
            }
            if (!residentExperts && value > 20)
            {
                value = 20;
            }
            value = CapPrefillShareForCpu(value, hw.Cpu);
            return Math.Max(0, Math.Min(100, value));
        }

        /// <summary>
        /// The prompt share the CPU computes must follow the CPU actually
        /// installed: a 4-core laptop should not be asked to take a large
        /// streamed-prompt share, and a CPU without AVX2 is slower per token
        /// than the engine's default assumes. Only caps, never raises, so the
        /// user's CPU load never grows because of detection.
        /// </summary>
        internal static int CapPrefillShareForCpu(int value, CpuProfile cpu)
        {
            if (cpu.PhysicalCores <= 0)
            {
                return value;
            }
            int cap;
            if (cpu.PhysicalCores <= 2)
            {
                cap = 5;
            }
            else if (cpu.PhysicalCores <= 4)
            {
                cap = 10;
            }
            else if (cpu.PhysicalCores <= 6 || (!cpu.HasAvx2 && !cpu.IsArm64))
            {
                cap = 15;
            }
            else
            {
                return value;
            }
            return Math.Min(value, cap);
        }

        private static int ChooseMaxRunning(HardwareProfile hw, ModelBudget budget,
            int limit, AutoTuningProfile profile)
        {
            if (limit < 1) limit = 1;
            if (budget.OneSlot) return 1;
            if (profile == AutoTuningProfile.Speed ||
                profile == AutoTuningProfile.Quality)
            {
                // Speed maximizes single-stream throughput; Quality keeps the
                // full VRAM/RAM budget for one long context.
                return 1;
            }
            if (budget.AllWeightsOnCard && hw.TotalVramGib > 0 &&
                hw.TotalVramGib - budget.WeightGib < 4.0)
            {
                // Dense/GPU-resident model leaves <4 GiB for KV: keep 1 slot.
                return 1;
            }
            if (budget.WeightGib > 0 && budget.SpillGib > budget.WeightGib * 0.30)
            {
                return 1;
            }
            int desired;
            if (hw.TotalVramGib < 14) desired = 1;
            else if (hw.TotalVramGib < 20) desired = budget.EffRamGib >= 28 && budget.WeightGib < 30 ? 2 : 1;
            else if (hw.TotalVramGib < 28) desired = 2;
            else desired = budget.WeightGib > 80 ? 2 : 4;

            if (budget.WeightGib > 0 && hw.TotalVramGib > 0)
            {
                if (budget.WeightGib > hw.TotalVramGib * 0.6 && desired > 2) desired = 2;
                if (budget.WeightGib > hw.TotalVramGib * 0.9) desired = 1;
            }
            if (budget.WeightGib > 100) desired = Math.Min(desired, 2);
            if (hw.ComputeScore < 45) desired = 1;
            else if (hw.ComputeScore < 62 && desired > 2) desired = 2;
            if (desired < 1) desired = 1;
            return Math.Min(limit, desired);
        }

        private static bool ChooseResidentExperts(bool supported, ModelBudget budget,
            double ramGib)
        {
            if (!supported) return false;
            if (budget.AllWeightsOnCard || budget.SpillGib <= 0.1)
            {
                return true;
            }
            if (ramGib <= 0) return true;
            return !budget.R4Mmap;
        }

        private static int ChooseAdaptSwaps(bool supported, bool residentExperts,
            double ramGib, ModelBudget budget, HardwareProfile hw, AutoTuningProfile profile)
        {
            if (!supported || !residentExperts) return 0;
            // Keep a memory-scaled swap batch even when the whole model fits on
            // the card: a later context/model change can spill experts, and a
            // non-zero batch avoids the "0 = disabled" state on big-VRAM hosts.
            // Only file-mapping / unsupported models really disable swapping.
            int[] steps = { 16, 32, 48, 64, 96, 128, 192, 256 };
            int index;
            if (ramGib <= 0) index = 2;
            else if (ramGib < 20) index = 0;
            else if (ramGib < 28) index = 1;
            else if (ramGib < 40) index = 2;
            else if (ramGib < 56) index = 3;
            else if (ramGib < 80) index = 4;
            else if (ramGib < 112) index = 5;
            else if (ramGib < 160) index = 6;
            else index = 7;
            if (hw.BandwidthScore > 0 && hw.BandwidthScore < 35) index--;
            else if (hw.BandwidthScore >= 70) index++;
            if (hw.ComputeScore > 0 && hw.ComputeScore < 45) index--;
            else if (hw.ComputeScore >= 80) index++;
            // Swapping experts in bigger batches hides more of the PCIe/SSD
            // latency, so every profile steps up (Speed by two). The headroom
            // fit below still trims it when host RAM cannot hold 4N places.
            index += profile == AutoTuningProfile.Speed ? 2 : 1;
            index = Math.Max(0, Math.Min(steps.Length - 1, index));
            // The RAM copy keeps four places free for every swapped-in expert
            // (~3 MiB budget per NVFP4 place). Cap the batch by real host
            // headroom after OS reserve, spilled experts and cache overhead,
            // not just total installed RAM.
            if (budget.EffRamGib > 0)
            {
                double headroom = budget.EffRamGib - Math.Max(0, budget.SpillGib) - 1.5;
                int fit = headroom > 0
                    ? (int)(headroom * 1024.0 / (4.0 * 3.0))
                    : 0;
                while (index > 0 && steps[index] > fit) index--;
                if (fit < steps[0]) index = 0;
            }
            return steps[index];
        }

        private static string ChoosePleIo(bool supported, ModelBudget budget,
            bool residentExperts, double ramGib)
        {
            if (!supported) return "direct";
            if (ramGib <= 0 || budget.PleTableGib <= 0)
            {
                return "direct";
            }
            double ramUsedByExperts = residentExperts ? budget.SpillGib : 0;
            double ramAfterExperts = budget.EffRamGib - ramUsedByExperts;
            if (ramUsedByExperts > 0.1)
            {
                // Experts spill to host RAM: only lock the pack's PLE table in
                // RAM on 64GB+ machines with >=18 GiB headroom beyond OS + experts;
                // on 32GB/48GB desktops keep PLE on DirectIO so experts stay in RAM.
                if (ramGib >= 63.0 && ramAfterExperts >= budget.PleTableGib + 18.0)
                {
                    return "ram";
                }
                return "direct";
            }
            // All experts fit in VRAM (e.g., 32GB GPU): still leave >=12 GiB OS
            // headroom before locking the PLE table in RAM (32GB+ host RAM).
            if (ramGib >= 31.0 && ramAfterExperts >= budget.PleTableGib + 12.0)
            {
                return "ram";
            }
            return "direct";
        }

        private static int ChoosePleInflight(bool supported, double capacityVramGib,
            HardwareProfile hw, double ramGib, AutoTuningProfile profile)
        {
            if (!supported) return 0;
            int tier = VramTier(capacityVramGib);
            if (hw.ComputeScore < 45) tier = Math.Max(0, tier - 1);
            else if (hw.ComputeScore >= 85) tier = Math.Min(6, tier + 1);
            int value;
            if (profile == AutoTuningProfile.Speed)
            {
                int[] speed = { 512, 768, 1024, 1536, 1536, 1536, 1536 };
                value = speed[tier];
            }
            else if (profile == AutoTuningProfile.Quality)
            {
                int[] quality = { 128, 256, 512, 768, 1024, 1536, 1536 };
                value = quality[tier];
            }
            else
            {
                int[] balanced = { 256, 512, 512, 1024, 1536, 1536, 1536 };
                value = balanced[tier];
            }
            if (ramGib > 0 && ramGib < 20 && value > 256)
            {
                value = 256;
            }
            return value;
        }

        private static double ProfileVramGib(BasaltModelInfo info, HardwareProfile hw)
        {
            return IsQwen4Pack(info) && hw.PrimaryVramGib > 0
                ? hw.PrimaryVramGib : hw.TotalVramGib;
        }

        private static int ChooseDraftExperts(BasaltModelInfo info, EngineTuning baseline,
            HardwareProfile hw, double ramGib, AutoTuningProfile profile)
        {
            if (info == null || !info.Valid || !baseline.SupportsDraftExperts ||
                !BasaltModelInspector.SupportsDraftExperts(info))
            {
                return 0;
            }
            int fallback = baseline.DefaultDraftExperts > 0
                ? baseline.DefaultDraftExperts
                : BasaltModelInspector.DefaultDraftExperts(info);
            if (string.Equals(info.Architecture, "deepseek41",
                    StringComparison.OrdinalIgnoreCase))
            {
                int tier = VramTier(ProfileVramGib(info, hw));
                int value;
                // Fewer drafter experts is faster per draft; the shipped
                // ranking keeps the hottest ones, so the leader profile now
                // tracks the old Speed table and the others stay leaner.
                if (profile == AutoTuningProfile.Quality)
                {
                    int[] values = { 16, 32, 32, 48, 64, 80, 96 };
                    value = values[tier];
                }
                else if (profile == AutoTuningProfile.Balanced)
                {
                    int[] values = { 16, 16, 32, 32, 48, 64, 80 };
                    value = values[tier];
                }
                else
                {
                    int[] values = { 16, 16, 16, 16, 32, 32, 48 };
                    value = values[tier];
                }
                if (hw.ComputeScore < 45) value -= 16;
                else if (hw.ComputeScore >= 90) value += 16;
                if (ramGib > 0 && ramGib < 32) value -= 16;
                value = Math.Max(16, Math.Min(128, value));
                value = (value / 16) * 16;
                return value;
            }
            return fallback;
        }

        internal static EngineTuning EffectivePoolSettings(EngineTuning baseline, AutoTuningPlan plan)
        {
            EngineTuning t = baseline.Copy();
            t.Kv = plan.Kv;
            t.KvResidentTokens = plan.KvResidentTokens;
            t.Spec = plan.Spec;
            t.SuffixDraft = plan.SuffixDraft;
            t.Drafter = plan.Drafter;
            t.DraftExperts = plan.DraftExperts;
            t.MtpMaxT = plan.MtpMaxT;
            t.MtpWindow = plan.MtpWindow;
            t.VramReserveMib = plan.VramReserveMib;
            t.RamReserveMib = plan.RamReserveMib;
            t.ResidentExperts = plan.ResidentExperts;
            t.AdaptSwaps = plan.AdaptSwaps;
            t.ResidentBudgetGib = plan.ResidentBudgetGib;
            t.MaxRunning = plan.MaxRunning;
            t.PleIo = plan.PleIo;
            t.PleInflight = plan.PleInflight;
            t.RelaxedDrafting = plan.RelaxedDrafting;
            t.RoutePrior = plan.RoutePrior;
            t.RouteTailSkip = plan.RouteTailSkip;
            return t;
        }

        private static int ChoosePoolWorkers(BasaltModelInfo info, HardwareProfile hw,
            ModelBudget budget, double ramGib, AutoTuningProfile profile,
            PoolWorkerEvidenceRecord evidence)
        {
            if (info == null || !info.Valid || !info.HasExperts)
            {
                return -1;
            }
            // Keep the engine's automatic expert pool unless both the model and
            // the hardware are inside the supported range: a single fast 16 GiB
            // class card with spilled experts, enough system RAM, and a CPU
            // topology with matching observations from a prior automatic launch.
            // Unknown topology, ARM64, low-core or unmeasured hybrid layouts and
            // peer pairs stay automatic rather than receiving a fixed count.
            if (profile == AutoTuningProfile.Custom ||
                !(IsQwen4Pack(info) && BasaltModelInspector.IsQwen4Nvfp4BlockDrafter(info)))
            {
                return -1;
            }
            CpuProfile cpu = hw.Cpu;
            if (cpu.IsArm64 || !cpu.Detected || cpu.PhysicalCores <= 0 ||
                cpu.LogicalCores < cpu.PhysicalCores)
            {
                return -1;
            }
            if (hw.IsPeerPair || hw.UnifiedMemory || hw.HasUnsupportedMain ||
                hw.HasUnverified || budget.Dense || !budget.CanOffload ||
                budget.SpillGib <= 0)
            {
                return -1;
            }
            if (hw.PrimaryVramGib < 14 || hw.PrimaryVramGib >= 20 ||
                hw.ComputeScore < 62 || ramGib < 47)
            {
                return -1;
            }
            bool hybrid = cpu.PerformanceCores > 0 && cpu.EfficiencyCores > 0 &&
                cpu.PerformanceCores + cpu.EfficiencyCores == cpu.PhysicalCores;
            if (hybrid)
            {
                // Only the measured 6P+8E hybrid topology (14 physical cores)
                // has runtime evidence that auto-1 (12) is safe. The engine's
                // actual final automatic count must have been observed on this
                // same hardware/model/engine/profile/config: auto 13 lowers
                // to 12, while auto 9, unknown, stale or mismatched evidence
                // keeps the engine automatic pool. Never derive auto value
                // from the topology formula.
                if (cpu.PerformanceCores != 6 || cpu.EfficiencyCores != 8)
                    return -1;
                if (evidence == null || evidence.AutoWorkers != 13) return -1;
                return 12;
            }
            return -1;
        }

        private static int ChooseMtpMaxT(BasaltModelInfo info, EngineTuning baseline,
            int spec)
        {
            if (info == null || !info.Valid || !baseline.SupportsMtpMaxT ||
                !BasaltModelInspector.SupportsMtpMaxT(info))
            {
                return 0;
            }
            return spec > 0 ? Math.Max(0, Math.Min(16, spec)) : 0;
        }

        private static int ChooseMtpWindow(BasaltModelInfo info, EngineTuning baseline,
            HardwareProfile hw, double ramGib, int spec, AutoTuningProfile profile)
        {
            if (info == null || !info.Valid || !baseline.SupportsMtpWindow ||
                !BasaltModelInspector.SupportsMtpWindow(info))
            {
                return 32768;
            }
            if (spec <= 0)
            {
                return 32768;
            }
            int tier = VramTier(ProfileVramGib(info, hw));
            // Keep the engine default (32K) whenever the card can hold it:
            // shrinking the draft window below the live context costs draft
            // acceptance, and a lower acceptance is slower than the few cells
            // saved. Only 8GB cards use a smaller ring.
            int value = tier == 0 ? 8192 : 32768;
            if (profile == AutoTuningProfile.Quality && tier >= 2 && hw.ComputeScore >= 62 && ramGib >= 47)
            {
                value = 65536;
            }
            if (hw.ComputeScore < 45 && value > 16384)
            {
                value = 16384;
            }
            // Low physical RAM can't back a large attention window while
            // experts are spilled; keep the drafter window conservative.
            if (ramGib > 0 && ramGib < 24)
            {
                if (profile == AutoTuningProfile.Quality)
                {
                    value = Math.Min(value, 32768);
                }
                else
                {
                    value = Math.Min(value, 16384);
                }
            }
            long effectiveContext = info.ContextLength;
            if (baseline != null && baseline.TuningContext > 0)
            {
                effectiveContext = effectiveContext > 0
                    ? Math.Min(effectiveContext, baseline.TuningContext)
                    : baseline.TuningContext;
            }
            if (effectiveContext > 0 && value > effectiveContext)
            {
                value = (int)Math.Min(int.MaxValue, effectiveContext);
            }
            return value;
        }

        private static void ChooseConversationCache(AutoTuningPlan plan,
            EngineTuning baseline, HardwareProfile hw, ModelBudget budget,
            double ramGib, AutoTuningProfile profile)
        {
            if (!baseline.SupportsConversationCache)
            {
                plan.ConversationCacheMib = 0;
                plan.ConversationCacheDiskMib = 0;
                return;
            }
            int tier = VramTier(ProfileVramGib(baseline.ModelInfo, hw));
            if (hw.ComputeScore > 0 && hw.ComputeScore < 45)
            {
                tier = Math.Max(0, tier - 1);
            }
            else if (hw.ComputeScore >= 85)
            {
                tier = Math.Min(6, tier + 1);
            }
            // The RAM session cache is page-locked and competes with the
            // resident expert copy, so keep it small on every profile; the
            // disk cache keeps restart speed without touching decode.
            int[] ramQuality = { 256, 512, 512, 512, 768, 1024, 1024 };
            int[] ramBalanced = { 256, 256, 512, 512, 512, 768, 1024 };
            int[] ramSpeed = { 256, 512, 512, 768, 1024, 1024, 1024 };
            int[] diskQuality = { 2048, 4096, 4096, 8192, 8192, 12288, 16384 };
            int[] diskBalanced = { 1024, 2048, 2048, 4096, 4096, 6144, 8192 };
            int[] diskSpeed = { 512, 1024, 1024, 2048, 2048, 3072, 4096 };
            int desiredRam;
            int desiredDisk;
            if (profile == AutoTuningProfile.Speed)
            {
                desiredRam = ramSpeed[tier];
                desiredDisk = diskSpeed[tier];
            }
            else if (profile == AutoTuningProfile.Quality)
            {
                desiredRam = ramQuality[tier];
                desiredDisk = diskQuality[tier];
            }
            else
            {
                desiredRam = ramBalanced[tier];
                desiredDisk = diskBalanced[tier];
            }
            bool streaming = budget.R4Mmap || !plan.ResidentExperts;
            if (streaming || ramGib < 24.0)
            {
                plan.ConversationCacheMib = 0;
                plan.ConversationCacheDiskMib = streaming ? 0 : desiredDisk;
                return;
            }
            double spareGib = budget.EffRamGib -
                (plan.ResidentExperts ? Math.Max(0, budget.SpillGib) : 0);
            int ramCache = 0;
            if (spareGib >= 5.5 + desiredRam / 1024.0)
            {
                ramCache = desiredRam;
            }
            else if (desiredRam > 512 && spareGib >= 5.5 + 0.5)
            {
                ramCache = 512;
            }
            else if (desiredRam > 256 && spareGib >= 5.5 + 0.25)
            {
                ramCache = 256;
            }
            plan.ConversationCacheMib = ramCache;
            plan.ConversationCacheDiskMib = desiredDisk;
        }

        private static int VramTier(double totalVramGib)
        {
            if (totalVramGib < 9.7) return 0;   // 8GB
            if (totalVramGib < 13.5) return 1;  // 12GB
            if (totalVramGib < 20.0) return 2;  // 16GB
            if (totalVramGib < 28.0) return 3;  // 24GB
            if (totalVramGib < 40.0) return 4;  // 32GB
            if (totalVramGib < 60.0) return 5;  // 48GB
            return 6;                           // 96GB+
        }

        internal static int GpuPerformanceScore(IList<GpuReading> cards)
        {
            if (cards == null || cards.Count == 0) return 0;
            int best = 0;
            int total = 0;
            foreach (GpuReading card in cards)
            {
                int score = GpuCardScore(card);
                if (score > best) best = score;
                total += score;
            }
            int combined = best + (total - best) * 3 / 5;
            return Math.Max(0, Math.Min(150, combined));
        }

        private static int GpuBandwidthScore(IList<GpuReading> cards)
        {
            if (cards == null || cards.Count == 0) return 0;
            int best = 0;
            int total = 0;
            foreach (GpuReading card in cards)
            {
                int bw = GpuCardBandwidth(card);
                if (bw > best) best = bw;
                total += bw;
            }
            int combined = best + (total - best) * 2 / 5;
            return Math.Max(0, Math.Min(120, combined));
        }

        private static int GpuCardScore(GpuReading card)
        {
            if (card == null) return 0;
            string name = (card.Name ?? "").ToLowerInvariant();
            int score;
            int refTdp = 0;
            if (name.Contains("pro 6000"))
            {
                bool maxQ = name.Contains("max-q");
                score = maxQ ? 94 : 105;
                refTdp = maxQ ? 300 : 600;
            }
            else if (name.Contains("pro 5000")) { score = 92; refTdp = 300; }
            else if (name.Contains("pro 4500")) { score = 74; refTdp = 200; }
            else if (name.Contains("pro 4000"))
            {
                bool sff = name.Contains("sff");
                score = sff ? 52 : 60;
                refTdp = sff ? 70 : 140;
            }
            else if (name.Contains("5090"))
            {
                score = card.MemoryTotalMib > 0 && card.MemoryTotalMib < 30 * 1024 ? 90 : 100;
                refTdp = 575;
            }
            else if (name.Contains("5080")) { score = 82; refTdp = 360; }
            else if (name.Contains("5070 ti")) { score = 72; refTdp = 300; }
            else if (name.Contains("5070")) { score = 56; refTdp = 250; }
            else if (name.Contains("5060 ti")) { score = 40; refTdp = 180; }
            else if (name.Contains("5060")) { score = 32; refTdp = 145; }
            else if (name.Contains("4090")) { score = 76; refTdp = 450; }
            else if (name.Contains("4080 super")) { score = 68; refTdp = 320; }
            else if (name.Contains("4080")) { score = 66; refTdp = 320; }
            else if (name.Contains("4070 ti super")) { score = 62; refTdp = 285; }
            else if (name.Contains("4070 ti")) { score = 58; refTdp = 285; }
            else if (name.Contains("4070 super")) { score = 54; refTdp = 220; }
            else if (name.Contains("4070")) { score = 50; refTdp = 200; }
            else if (name.Contains("4060 ti")) { score = 36; refTdp = 160; }
            else if (name.Contains("4060")) { score = 30; refTdp = 115; }
            else if (name.Contains("gb10") || name.Contains("spark")) { score = 52; }
            else if (card.PowerLimit > 0)
            {
                score = (int)Math.Max(20, Math.Min(70, 20 + card.PowerLimit / 8.0));
            }
            else
            {
                score = 45;
            }

            if (refTdp > 0 && card.PowerLimit > 0)
            {
                double ratio = card.PowerLimit / refTdp;
                if (ratio < 0.72) ratio = 0.72;
                if (ratio > 1.05) ratio = 1.05;
                score = (int)Math.Round(score * ratio);
            }
            else if (name.Contains("laptop"))
            {
                score = score * 7 / 10;
            }
            return Math.Max(10, Math.Min(115, score));
        }

        private static int GpuCardBandwidth(GpuReading card)
        {
            if (card == null) return 0;
            string name = (card.Name ?? "").ToLowerInvariant();
            int bw;
            if (name.Contains("pro 6000")) bw = 100;
            else if (name.Contains("pro 5000")) bw = 75;
            else if (name.Contains("pro 4500")) bw = 50;
            else if (name.Contains("pro 4000")) bw = 38;
            else if (name.Contains("5090"))
                bw = card.MemoryTotalMib > 0 && card.MemoryTotalMib < 30 * 1024 ? 75 : 100;
            else if (name.Contains("5080")) bw = 54;
            else if (name.Contains("5070 ti")) bw = 50;
            else if (name.Contains("5070")) bw = 38;
            else if (name.Contains("5060 ti")) bw = 25;
            else if (name.Contains("5060")) bw = 25;
            else if (name.Contains("4090")) bw = 56;
            else if (name.Contains("4080 super")) bw = 44;
            else if (name.Contains("4080")) bw = 42;
            else if (name.Contains("4070 ti super")) bw = 38;
            else if (name.Contains("4070 ti")) bw = 32;
            else if (name.Contains("4070 super")) bw = 30;
            else if (name.Contains("4070")) bw = 28;
            else if (name.Contains("4060 ti")) bw = 18;
            else if (name.Contains("4060")) bw = 16;
            else if (name.Contains("gb10") || name.Contains("spark")) bw = 28;
            else if (card.PowerLimit > 0)
                bw = (int)Math.Max(15, Math.Min(50, 15 + card.PowerLimit / 10.0));
            else
                bw = 30;

            if (name.Contains("laptop"))
            {
                bw = bw * 7 / 10;
            }
            return Math.Max(10, Math.Min(100, bw));
        }

        private static string GpuLabel(IList<GpuReading> cards)
        {
            if (cards == null || cards.Count == 0)
            {
                return UiLanguage.T("无显卡", "no GPU");
            }
            if (cards.Count == 1)
            {
                GpuReading only = cards[0];
                string name = ShortGpuName(only == null ? "" : only.Name);
                int gb = only != null && only.MemoryTotalMib > 0
                    ? (int)Math.Round(only.MemoryTotalMib / 1024.0) : 0;
                if (gb > 0)
                {
                    name += " " + gb.ToString(CultureInfo.InvariantCulture) + "GB";
                }
                return name;
            }

            int totalGb = 0;
            bool homogeneous = true;
            string first = ShortGpuName(cards[0] == null ? "" : cards[0].Name);
            var names = new List<string>();
            foreach (GpuReading card in cards)
            {
                if (card != null && card.MemoryTotalMib > 0)
                {
                    totalGb += (int)Math.Round(card.MemoryTotalMib / 1024.0);
                }
                string currentName = ShortGpuName(card == null ? "" : card.Name);
                if (!string.Equals(currentName, first, StringComparison.OrdinalIgnoreCase))
                {
                    homogeneous = false;
                }
                names.Add(currentName);
            }
            string headline = homogeneous
                ? first + " ×" + cards.Count.ToString(CultureInfo.InvariantCulture)
                : string.Join(" + ", names);
            if (totalGb > 0)
            {
                return string.Format(
                    UiLanguage.T("{0} · 共 {1}GB", "{0} · {1}GB total"),
                    headline, totalGb.ToString(CultureInfo.InvariantCulture));
            }
            return headline;
        }

        private static string ShortGpuName(string name)
        {
            string text = (name ?? "").Trim();
            if (text.StartsWith("NVIDIA GeForce ", StringComparison.OrdinalIgnoreCase))
            {
                text = text.Substring("NVIDIA GeForce ".Length);
            }
            else if (text.StartsWith("NVIDIA ", StringComparison.OrdinalIgnoreCase))
            {
                text = text.Substring("NVIDIA ".Length);
            }
            return text.Length == 0 ? "NVIDIA GPU" : text;
        }

        private static string ModelLabel(BasaltModelInfo info, bool known)
        {
            string name = known && info != null ? (info.Name ?? "").Trim() : "";
            if (name.Length == 0 && info != null && !string.IsNullOrWhiteSpace(info.Path))
            {
                try
                {
                    name = Path.GetFileNameWithoutExtension(info.Path);
                }
                catch
                {
                }
            }
            if (name.Length == 0) name = UiLanguage.T("当前模型", "current model");
            if (name.Length > 28) name = name.Substring(0, 27) + "…";
            return name;
        }

        internal static string ProfileLabel(AutoTuningProfile profile)
        {
            switch (profile)
            {
                case AutoTuningProfile.Quality:
                    return UiLanguage.T("质量", "Quality");
                case AutoTuningProfile.Speed:
                    return UiLanguage.T("速度", "Speed");
                case AutoTuningProfile.Custom:
                    return UiLanguage.T("自定义", "Custom");
                default:
                    return UiLanguage.T("平衡", "Balanced");
            }
        }

        internal static string TokenLabel(int tokens)
        {
            if (tokens <= 0) return UiLanguage.T("关闭", "off");
            if (tokens >= 1048576) return "1M";
            if (tokens % 1024 != 0)
            {
                return tokens.ToString(CultureInfo.InvariantCulture);
            }
            return (tokens / 1024).ToString(CultureInfo.InvariantCulture) + "K";
        }
    }
}
