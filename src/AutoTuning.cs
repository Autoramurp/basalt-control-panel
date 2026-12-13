using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
            internal string Label;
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

            BasaltModelInfo info = baseline.ModelInfo;
            bool knownModel = info != null && info.Valid;
            plan.HasKnownModel = knownModel;

            // Stage 1 & 2: Hardware probe (honoring saved GPU preferences)
            HardwareProfile hw = ProbeHardware(info, gpus, preferredCards);
            plan.HasGpu = hw.Cards.Count > 0;
            plan.CanApply = plan.HasGpu && hw.TotalVramGib > 0;

            double ramGib = totalRamMib > 0 ? totalRamMib / 1024.0 : 0;
            string ramText = ramGib > 0
                ? Math.Round(ramGib).ToString("0", CultureInfo.InvariantCulture) + "GB"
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
            ModelBudget budget = ComputeBudget(info, hw, ramGib, plan.VramReserveMib,
                plan.RamReserveMib, baseline.SupportsExpertCache);

            // Stage 4: Parameter solving across Quality / Balanced / Speed
            plan.Kv = ChooseKv(info, baseline.Kv, hw, budget, plan.VramReserveMib, profile);
            plan.KvResidentAuto = false;
            plan.KvResidentTokens = ChooseResidentTokens(info, hw, budget, plan.Kv,
                plan.VramReserveMib, profile);

            plan.ResidentExperts = ChooseResidentExperts(baseline.SupportsExpertCache,
                budget, ramGib);
            plan.AdaptSwaps = ChooseAdaptSwaps(baseline.SupportsExpertCache,
                plan.ResidentExperts, ramGib, budget.WeightGib, hw.BandwidthScore);
            plan.ResidentBudgetGib = 0;

            plan.Spec = ChooseSpec(info, hw, budget, plan.ResidentExperts,
                baseline.SupportsExpertCache, profile, baseline.Spec);
            plan.SuffixDraft = ChooseSuffixDraft(info, knownModel, plan.Spec,
                baseline.SuffixDraft, hw.ComputeScore, profile);

            plan.Prefill = ChoosePrefill(hw.TotalVramGib, ramGib,
                BasaltModelInspector.SupportsPrefill(info), knownModel,
                hw.ComputeScore, profile);
            plan.PrefillCpuSharePercent = ChoosePrefillShare(
                baseline.SupportsPrefillCpuShare, hw, budget, plan.ResidentExperts, profile);
            plan.MaxRunning = ChooseMaxRunning(hw, budget, baseline.MaxRunningLimit, profile);
            plan.PleIo = ChoosePleIo(baseline.SupportsPleIo, budget, plan.ResidentExperts, ramGib);
            plan.PleInflight = ChoosePleInflight(baseline.SupportsPleInflight, hw.TotalVramGib,
                hw.ComputeScore, profile);

            // Stage 5: Hard invariants & zero-misjudgment guard
            VerifyAndGuard(plan, baseline, info, hw, budget);

            // Summary & 3-color status diagnostic
            BuildDiagnostic(plan, info, hw, budget, ramGib, ramText,
                availRamMib, totalCommitMib, availCommitMib);
            return plan;
        }

        private static HardwareProfile ProbeHardware(BasaltModelInfo info,
            IList<GpuReading> gpus, IList<int> preferredCards)
        {
            List<GpuReading> cards = SelectCards(info, gpus, preferredCards);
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
                ? cards[0].MemoryTotalMib / 1024.0 : totalVramGib;

            int compScore = GpuPerformanceScore(cards);
            int bwScore = GpuBandwidthScore(cards);
            bool unsupportedMain = cards.Count > 0 &&
                GpuInfo.TierOf(cards[0]) == GpuInfo.GpuTier.Unsupported;

            return new HardwareProfile
            {
                Cards = cards,
                TotalVramGib = totalVramGib,
                PrimaryVramGib = primaryVramGib,
                ComputeScore = compScore,
                BandwidthScore = bwScore,
                HasUnsupportedMain = unsupportedMain,
                HasUnverified = HasUnverifiedCard(cards),
                IsPeerPair = cards.Count >= 2,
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

            int minVram = MinimumVram(architecture, weightGib, allWeightsOnCard,
                dense, flashNext, knownModel);
            int preferredVram = PreferredVram(info, architecture, weightGib,
                flashNext, knownModel);
            int minRam = MinimumRam(info, architecture, weightGib, dense, flashNext,
                knownModel, hw.TotalVramGib);
            bool canOffload = knownModel && CanOffloadToRam(info, architecture);
            double baseVramGib = BaseVramGib(info, architecture, weightGib, allWeightsOnCard);

            // Qwen4-35B-A3B stores its 10.73 GiB IQ4_NL PLE table inside the
            // .basalt file and reads it from SSD by default (not loaded into
            // VRAM or expert RAM unless ple-io=ram). Subtract it before
            // estimating host-RAM expert spill so 32GB/48GB machines aren't
            // falsely forced into mmap.
            double pleTableGib = 0;
            if (string.Equals(architecture, "qwen4exp", StringComparison.OrdinalIgnoreCase) &&
                !flashNext && weightGib > 15.0)
            {
                pleTableGib = Math.Min(10.73, weightGib * 0.4);
            }

            double vramReserveGib = vramReserveMib / 1024.0;
            double vramForExperts = Math.Max(0, hw.TotalVramGib - baseVramGib - vramReserveGib);
            double residentNeedGib = Math.Max(0, weightGib - pleTableGib);
            double spillGib = (!knownModel || weightGib <= 0 || allWeightsOnCard)
                ? 0
                : Math.Max(0, residentNeedGib - baseVramGib - vramForExperts);

            double effRamGib = ramGib > 0 ? Math.Max(0, ramGib - ramReserveMib / 1024.0) : 0;
            bool r4Mmap = supportsExpertCache && !allWeightsOnCard &&
                effRamGib > 0 && spillGib > effRamGib * 0.85;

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
        }

        private static void BuildDiagnostic(AutoTuningPlan plan, BasaltModelInfo info,
            HardwareProfile hw, ModelBudget budget, double ramGib, string ramText,
            double availRamMib, double totalCommitMib, double availCommitMib)
        {
            plan.Summary = string.Format(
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
                    UiLanguage.T("显存偏小：官方验证至少 {0}GB，当前 {1}GB；建议换卡或双卡 split。",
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
                hw.TotalVramGib + ramGib > 0 &&
                (budget.WeightGib - (string.Equals(plan.PleIo, "ram", StringComparison.OrdinalIgnoreCase) ? 0 : budget.PleTableGib)) >
                    hw.TotalVramGib + ramGib - 2.0)
            {
                plan.Warning = UiLanguage.T(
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
            else if (budget.Known && hw.HasUnverified)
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

        private static List<GpuReading> SelectCards(BasaltModelInfo info,
            IList<GpuReading> gpus, IList<int> preferredCards)
        {
            var result = new List<GpuReading>();
            if (gpus == null || gpus.Count == 0)
            {
                return result;
            }

            int limit = info != null && info.Valid
                ? Math.Max(1, GpuInfo.SelectionLimit(info))
                : 2;

            if (preferredCards != null && preferredCards.Count > 0)
            {
                foreach (int id in preferredCards)
                {
                    if (result.Count >= limit) break;
                    foreach (GpuReading gpu in gpus)
                    {
                        if (gpu != null && gpu.Index == id && !ContainsCard(result, gpu))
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
            if (info != null && info.Valid)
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

        private static bool HasUnverifiedCard(IList<GpuReading> cards)
        {
            foreach (GpuReading card in cards)
            {
                if (card != null && GpuInfo.TierOf(card) == GpuInfo.GpuTier.Unverified)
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

        private static int VramReserve(BasaltModelInfo info, double primaryVramGib,
            bool known, AutoTuningProfile profile)
        {
            int reserve;
            if (!known) reserve = 1024;
            else if (BasaltModelInspector.IsFlashNext(info)) reserve = 700;
            else
            {
                string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
                if (architecture == "hy4flash") reserve = 1536;
                // The reserve is per physical card, so a pair of 16GB cards keeps
                // the 12-16GB card's 512 MiB rather than a 32GB card's 1 GiB.
                else reserve = primaryVramGib > 0 && primaryVramGib <= 20 ? 512 : 1024;
            }
            return ScaleReserve(reserve, profile, 256, 2048);
        }

        private static int RamReserve(BasaltModelInfo info, double totalRamMib,
            bool known, AutoTuningProfile profile)
        {
            int modelFloor = known ? BasaltModelInspector.DefaultRamReserve(info) : 2048;
            int reserve = modelFloor;
            if (totalRamMib > 0)
            {
                int scaled = (int)Math.Round(totalRamMib * 0.08 / 512.0) * 512;
                if (scaled > reserve) reserve = scaled;
                int quarter = (int)(totalRamMib * 0.25);
                if (quarter < 2048) quarter = 2048;
                if (reserve > quarter && modelFloor <= 2048) reserve = quarter;
            }
            int upper = Math.Max(16384, modelFloor);
            if (reserve < 2048) reserve = 2048;
            if (reserve > upper) reserve = upper;
            if (reserve > 32768) reserve = 32768;
            int minFloor = Math.Max(2048, modelFloor);
            return ScaleReserve(reserve, profile, minFloor, 32768);
        }

        private static int ScaleReserve(int reserve, AutoTuningProfile profile,
            int minimum, int maximum)
        {
            // Reserves are a safety floor, not a quality knob. Keep the
            // balanced floor for Quality, and only let Speed trim by 10%
            // above the model's hard minimum floor.
            double factor = profile == AutoTuningProfile.Speed ? 0.90 : 1.0;
            int scaled = (int)Math.Round(reserve * factor / 128.0) * 128;
            if (scaled < minimum) scaled = minimum;
            if (scaled > maximum) scaled = maximum;
            return scaled;
        }

        private static string ChooseKv(BasaltModelInfo info, string current,
            HardwareProfile hw, ModelBudget budget, int vramReserveMib,
            AutoTuningProfile profile)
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

            if (profile == AutoTuningProfile.Speed)
            {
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
                    if (hw.TotalVramGib < 15.5) preferred = "nvfp4";
                    else if (hw.TotalVramGib < 28) preferred = fastCard ? "int8" : "nvfp4";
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
            ModelBudget budget, string kv, int vramReserveMib, AutoTuningProfile profile)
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
                kvShare = 0.55;
            }
            else if (profile == AutoTuningProfile.Balanced)
            {
                kvShare = 0.40;
            }
            else
            {
                kvShare = 0.30;
            }

            int cap = ResidentCap(budget.Architecture, hw.TotalVramGib, budget.WeightGib,
                info.ContextLength);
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
            else if (profile == AutoTuningProfile.Balanced &&
                hw.ComputeScore < 62 && hw.TotalVramGib < 20)
            {
                // Entry-level 16GB cards (e.g. 5060 Ti 16GB) keep balanced
                // residency capped at 64K to leave more room for experts.
                limit = Math.Min(limit, 65536);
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

        private static int SpeedResidentCeiling(double totalVramGib, int gpuScore)
        {
            int ceiling;
            if (totalVramGib < 14) ceiling = 32768;
            else if (totalVramGib < 20) ceiling = 32768;
            else if (totalVramGib < 28) ceiling = 65536;
            else if (totalVramGib < 40) ceiling = 131072;
            else ceiling = 262144;

            if (gpuScore < 45) ceiling = Math.Min(ceiling, 20480);
            else if (gpuScore < 80) ceiling = Math.Min(ceiling, 32768);
            else if (gpuScore < 90) ceiling = Math.Min(ceiling, 65536);
            return ceiling;
        }

        private static double BaseVramGib(BasaltModelInfo info, string architecture,
            double weightGib, bool allWeightsOnCard)
        {
            if (allWeightsOnCard) return weightGib;
            switch (architecture)
            {
                case "qwen4exp":
                    return BasaltModelInspector.IsFlashNext(info) ? 20.0 : 4.5;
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

        private static int ResidentCap(string architecture, double totalVramGib,
            double weightGib, long modelContext)
        {
            int cap;
            if (totalVramGib < 10) cap = 32768;
            else if (totalVramGib < 14) cap = 65536;
            else if (totalVramGib < 20) cap = 131072;
            else if (totalVramGib < 28) cap = 262144;
            else if (totalVramGib < 40) cap = 524288;
            else cap = 1048576;

            switch (architecture)
            {
                case "qwen4exp":
                    if (totalVramGib < 12) cap = Math.Min(cap, 32768);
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
            AutoTuningProfile profile, int currentSpec)
        {
            if (!budget.Known || info == null || !info.HasDrafter) return 0;
            if (hw.TotalVramGib < 10) return 0;
            if (hw.TotalVramGib + 0.25 < budget.MinVram) return 0;
            if (supportsExpertCache && !residentExperts) return 0;

            if (string.Equals(budget.Architecture, "inkling2", StringComparison.OrdinalIgnoreCase) &&
                hw.TotalVramGib < 20)
            {
                return 0;
            }
            if (string.Equals(budget.Architecture, "qwen35", StringComparison.OrdinalIgnoreCase) &&
                hw.TotalVramGib < 28)
            {
                return 0;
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
            int fallbackSpec = currentSpec > 0
                ? currentSpec
                : Math.Min(8, BasaltModelInspector.MaxSpec(info));
            int value = defaultSpec > 0 ? defaultSpec : fallbackSpec;
            if (value <= 0) return 0;

            if (hw.ComputeScore < 45 && value > 4) value = 4;
            else if (hw.ComputeScore < 62 && value > 8) value = 8;

            // Drafting is bitwise lossless on Basalt. Quality keeps a clean
            // conservative window on entry cards (2) or 4 on mainstream+,
            // Balanced uses 4 on entry/12GB, 6 on 16GB fast cards (5070 Ti/5080),
            // and 8 on 24GB+, and Speed uses the full legal window (up to 8).
            if (profile == AutoTuningProfile.Quality)
            {
                int qCap = hw.ComputeScore < 45 ? 2 : 4;
                if (value > qCap) value = qCap;
            }
            else if (profile == AutoTuningProfile.Balanced)
            {
                int bCap = hw.TotalVramGib >= 24 ? 8
                    : (hw.ComputeScore >= 65 && hw.TotalVramGib >= 14 ? 6 : 4);
                if (value > bCap) value = bCap;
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
                    return gpuScore >= 80 ? "auto:16384" : "auto:8192";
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
                value = profile == AutoTuningProfile.Quality ? 10 : 15;
            }
            else if (hw.ComputeScore >= 65)
            {
                value = profile == AutoTuningProfile.Quality ? 15 : 20;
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
            return Math.Max(0, Math.Min(100, value));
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
            double ramGib, double weightGib, int bwScore)
        {
            if (!supported || !residentExperts) return 0;
            if (weightGib > 100 && ramGib > 0 && ramGib < 128) return 32;
            if (ramGib > 0 && ramGib < 32) return 32;
            if ((ramGib > 0 && ramGib < 64) || bwScore < 35) return 64;
            if (ramGib >= 128 && bwScore >= 70) return 128;
            return 96;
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
                // Experts spill to host RAM: only lock the 10.73 GiB PLE table in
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

        private static int ChoosePleInflight(bool supported, double totalVramGib,
            int gpuScore, AutoTuningProfile profile)
        {
            if (!supported) return 0;
            if (profile == AutoTuningProfile.Speed)
            {
                return totalVramGib < 14 || gpuScore < 45 ? 512 : 1024;
            }
            if (profile == AutoTuningProfile.Quality)
            {
                return totalVramGib < 14 ? 128 : 256;
            }
            return totalVramGib < 14 ? 128 : 512;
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
            else if (name.Contains("4080")) { score = 66; refTdp = 320; }
            else if (name.Contains("4070 ti")) { score = 58; refTdp = 285; }
            else if (name.Contains("4070")) { score = 50; refTdp = 200; }
            else if (name.Contains("4060 ti")) { score = 36; refTdp = 160; }
            else if (name.Contains("4060")) { score = 30; refTdp = 115; }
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
            else if (name.Contains("4080")) bw = 42;
            else if (name.Contains("4070 ti")) bw = 32;
            else if (name.Contains("4070")) bw = 28;
            else if (name.Contains("4060 ti")) bw = 18;
            else if (name.Contains("4060")) bw = 16;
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
