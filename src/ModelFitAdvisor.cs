using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;

namespace BasaltLauncher
{
    internal enum ModelFitTier
    {
        Recommended,
        Runnable,
        NeedsRamAssist,
        Tight,
        Insufficient,
        Incompatible,
        Unverified
    }

    internal sealed class ModelFitHardwareContext
    {
        internal IList<GpuReading> Gpus = new List<GpuReading>();
        internal IList<int> PreferredCards = new List<int>();
        internal double TotalRamMib;
        internal double FreeRamMib = -1;
        internal double TotalCommitMib = -1;
        internal double AvailCommitMib = -1;
        internal AutoTuning.CpuProfile Cpu;
        internal EngineChannelSnapshot EngineChannel;
        internal string EngineVersion = "";
        internal long FreeDiskBytes = -1;
        internal long TargetContextTokens = 262144;
        internal bool HardwareKnown;

        internal static ModelFitHardwareContext CaptureLive(string engineRoot, string modelsFolder)
        {
            return CaptureLive(engineRoot, modelsFolder, null, null);
        }

        internal static ModelFitHardwareContext CaptureLive(
            string engineRoot,
            string modelsFolder,
            EngineChannelSnapshot knownChannel,
            string knownEngineVersion)
        {
            var ctx = new ModelFitHardwareContext();
            try
            {
                List<GpuReading> cached = GpuInfo.PeekCached(5000);
                ctx.Gpus = cached ?? GpuInfo.Read();
            }
            catch
            {
                ctx.Gpus = new List<GpuReading>();
            }
            try
            {
                double totalMib, freeMib, totalCommit, availCommit;
                if (SystemMemory.TryReadDetailed(out totalMib, out freeMib, out totalCommit, out availCommit))
                {
                    ctx.TotalRamMib = totalMib;
                    ctx.FreeRamMib = freeMib;
                    ctx.TotalCommitMib = totalCommit;
                    ctx.AvailCommitMib = availCommit;
                }
            }
            catch
            {
            }
            try { ctx.Cpu = AutoTuning.CpuInfo.Read(); }
            catch { }
            if (!string.IsNullOrWhiteSpace(engineRoot))
            {
                try
                {
                    string normalized = EngineChannelDetector.NormalizeRoot(engineRoot);
                    if (knownChannel != null && knownChannel.HasEngine &&
                        string.Equals(EngineChannelDetector.NormalizeRoot(knownChannel.Root),
                            normalized, StringComparison.OrdinalIgnoreCase))
                    {
                        ctx.EngineChannel = knownChannel;
                    }
                    else
                    {
                        ctx.EngineChannel = EngineChannelDetector.Detect(engineRoot, false);
                    }
                    if (ctx.EngineChannel != null && ctx.EngineChannel.HasEngine)
                    {
                        ctx.EngineVersion = !string.IsNullOrWhiteSpace(ctx.EngineChannel.DisplayVersion)
                            ? ctx.EngineChannel.DisplayVersion
                            : (knownEngineVersion ?? "");
                    }
                }
                catch
                {
                }
            }
            try
            {
                EngineChannelSnapshot gpuChannel = ctx.EngineChannel != null && ctx.EngineChannel.HasEngine
                    ? ctx.EngineChannel
                    : ctx.BuildPreviewChannelSnapshot();
                if (gpuChannel != null && gpuChannel.IsCommunity)
                {
                    string nz, ne;
                    ctx.PreferredCards = GpuInfo.ReadPreferredCardIndices(
                        ctx.Gpus, gpuChannel, out nz, out ne);
                }
                else
                {
                    ctx.PreferredCards = GpuInfo.ReadPreferredCardIndices(ctx.Gpus);
                }
            }
            catch
            {
                ctx.PreferredCards = new List<int>();
            }
            ctx.FreeDiskBytes = TryReadFreeDiskBytes(modelsFolder);
            ctx.HardwareKnown = ctx.Gpus != null && ctx.Gpus.Count > 0 && ctx.TotalRamMib > 0;
            return ctx;
        }

        internal bool EngineConfigured
        {
            get
            {
                return (EngineChannel != null && EngineChannel.HasEngine) ||
                    !string.IsNullOrWhiteSpace(EngineVersion);
            }
        }

        // Only a live, unambiguous version probe may drive a provisional upstream
        // estimate. Never use a saved sidebar version or grant update privileges.
        internal bool CanPreviewInstalledEngine
        {
            get
            {
                var ch = EngineChannel;
                Version version;
                return ch != null && ch.State == EngineChannelState.InstalledUnconfirmed &&
                    ch.Kind == EngineChannelKind.Unknown && OfficialEngineRecovery.IsEligibleCandidate(ch) &&
                    Version.TryParse(ch.ProbeVersion.Trim().TrimStart('v', 'V'), out version);
            }
        }

        internal ModelFitHardwareContext ForVersionPreview()
        {
            var preview = (ModelFitHardwareContext)MemberwiseClone();
            preview.EngineVersion = EngineChannel.ProbeVersion.Trim().TrimStart('v', 'V');
            // This snapshot never leaves the advisor. No path, credentials or file identity.
            preview.EngineChannel = new EngineChannelSnapshot
            {
                Kind = EngineChannelKind.OfficialBlackwell,
                State = EngineChannelState.Confirmed,
                HasEngine = true,
                CompatibleVersion = preview.EngineVersion,
                RawVersion = preview.EngineVersion
            };
            return preview;
        }

        internal EngineChannelKind PreviewRecommendedChannel()
        {
            if (EngineChannel != null && EngineChannel.HasEngine) return EngineChannel.Kind;
            if (!string.IsNullOrWhiteSpace(EngineVersion)) return EngineChannelKind.OfficialBlackwell;
            if (Gpus == null || Gpus.Count == 0) return EngineChannelKind.Unknown;
            try
            {
                return EngineGpuRecommendation.Evaluate(
                    Gpus, WindowsArchitecture.CurrentOs, null).Recommended;
            }
            catch
            {
                return EngineChannelKind.Unknown;
            }
        }

        internal EngineChannelSnapshot BuildPreviewChannelSnapshot()
        {
            if (EngineChannel != null && EngineChannel.HasEngine) return EngineChannel;
            EngineChannelKind rec = PreviewRecommendedChannel();
            if (rec == EngineChannelKind.Unknown) return null;
            return new EngineChannelSnapshot
            {
                Kind = rec,
                State = EngineChannelState.Confirmed,
                HasEngine = false
            };
        }

        /// <summary>
        /// Resolves the upstream Basalt semver baseline suitable for comparing
        /// against catalog MinEngineVersion / Deprecated thresholds. Channels
        /// with independent version numbering (such as Basalt-RTX40 v0.3.x)
        /// intentionally return empty so they are never misclassified as older
        /// than upstream v0.7/v0.10.
        /// </summary>
        internal string ResolveComparableUpstreamVersion()
        {
            if (EngineChannel != null && EngineChannel.HasEngine)
            {
                if (EngineChannel.Kind == EngineChannelKind.BasaltRtx40 ||
                    EngineChannel.Kind == EngineChannelKind.BasaltAmpereNext)
                {
                    return "";
                }
                if (EngineChannel.Kind == EngineChannelKind.BasaltAda ||
                    EngineChannel.Kind == EngineChannelKind.BasaltAmpere)
                {
                    string baseline = EngineChannel.ResolveUpstreamBaseline();
                    if (!string.IsNullOrWhiteSpace(baseline)) return baseline;
                    Version parsed;
                    if (EngineChannelSnapshot.TryParseSemver(EngineVersion, out parsed))
                        return EngineVersion;
                    return "";
                }
                if (!string.IsNullOrWhiteSpace(EngineChannel.CompatibleVersion))
                    return EngineChannel.CompatibleVersion;
                if (!string.IsNullOrWhiteSpace(EngineChannel.DisplayVersion))
                    return EngineChannel.DisplayVersion;
                return EngineVersion ?? "";
            }
            return EngineVersion ?? "";
        }

        internal string EngineSummaryText()
        {
            if (EngineChannel != null && EngineChannel.HasEngine)
            {
                string label = UiLanguage.English ? EngineChannel.LabelEn : EngineChannel.LabelZh;
                string ver = !string.IsNullOrWhiteSpace(EngineChannel.DisplayVersion)
                    ? EngineChannel.DisplayVersion
                    : (EngineVersion ?? "");
                if (EngineChannel.IsCommunity && !string.IsNullOrWhiteSpace(ver))
                {
                    ver = CommunityUpdates.ShortDisplayTag(EngineChannel.Kind, ver);
                }
                ver = (ver ?? "").Trim();
                if (ver.Length > 0)
                {
                    if (ver[0] >= '0' && ver[0] <= '9') ver = "v" + ver;
                    return label + " " + ver;
                }
                return label + UiLanguage.T("（版本未探测）", " (version unknown)");
            }
            if (!string.IsNullOrWhiteSpace(EngineVersion))
            {
                string v = EngineVersion.Trim();
                if (v[0] >= '0' && v[0] <= '9') v = "v" + v;
                return UiLanguage.T("官方 Basalt ", "Official Basalt ") + v;
            }
            return UiLanguage.T("尚未配置引擎", "Engine not configured");
        }

        internal static long TryReadFreeDiskBytes(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return -1;
            try
            {
                string full = Path.GetFullPath(folder);
                string root = Path.GetPathRoot(full);
                if (string.IsNullOrWhiteSpace(root)) return -1;
                var drive = new DriveInfo(root);
                return drive.AvailableFreeSpace;
            }
            catch
            {
                return -1;
            }
        }

        internal GpuReading PrimaryGpu(BasaltModelInfo info, EngineChannelSnapshot channel)
        {
            var cards = AutoTuning.SelectCards(info, Gpus, PreferredCards, channel);
            if (cards.Count > 0) return cards[0];
            // No eligible card. Keep unknown capability separate from confirmed mismatch.
            GpuReading unsupported = null;
            if (Gpus != null)
            {
                foreach (GpuReading gpu in Gpus)
                {
                    if (gpu == null) continue;
                    if (GpuInfo.TierOf(gpu, channel) == GpuInfo.GpuTier.Unverified) return gpu;
                    if (unsupported == null) unsupported = gpu;
                }
            }
            return unsupported;
        }

        internal string HardwareSummaryText(BasaltModelInfo info = null)
        {
            GpuReading main = PrimaryGpu(info, BuildPreviewChannelSnapshot());
            if (main == null) return UiLanguage.T("显卡信息未知", "GPU unknown");
            string vram = main != null && main.MemoryTotalMib > 0
                ? (Math.Round(main.MemoryTotalMib / 1024.0)).ToString("0", CultureInfo.InvariantCulture) + " GB"
                : "? GB";
            string ram = TotalRamMib > 0
                ? Math.Round(TotalRamMib / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " GB RAM"
                : UiLanguage.T("内存未知", "RAM unknown");
            string name = main != null && !string.IsNullOrWhiteSpace(main.Name) ? main.Name : "GPU";
            string extra = Gpus.Count > 1 ? UiLanguage.T("（共 " + Gpus.Count + " 卡）", " (" + Gpus.Count + " GPUs)") : "";
            return name + " " + vram + extra + " · " + ram;
        }
    }

    internal sealed class ModelFitAssessment
    {
        internal ModelFitTier Tier = ModelFitTier.Unverified;
        internal string BadgeText = "";
        internal string ReasonText = "";
        internal bool EngineConfigured = true;
        internal bool EngineCompatible = true;
        internal bool EngineUnverified;
        internal string EngineAssessmentText = "";
        internal string HardwareAssessmentText = "";
        internal string SuggestedContextText = "";
        internal string DiskWarningText = "";
        internal bool DiskInsufficient;
        internal bool NeedsRamAssist;
        internal string RecommendedKv = "";
        internal double SpilledGib;

        internal bool FitsThisPc
        {
            get
            {
                return Tier == ModelFitTier.Recommended ||
                    Tier == ModelFitTier.Runnable ||
                    Tier == ModelFitTier.NeedsRamAssist;
            }
        }

        internal Color StatusColor
        {
            get
            {
                switch (Tier)
                {
                    case ModelFitTier.Recommended:
                    case ModelFitTier.Runnable:
                        return DashboardPalette.Green;
                    case ModelFitTier.NeedsRamAssist:
                    case ModelFitTier.Tight:
                        return DashboardPalette.Warning;
                    case ModelFitTier.Insufficient:
                    case ModelFitTier.Incompatible:
                        return DashboardPalette.Red;
                    default:
                        return DashboardPalette.Muted;
                }
            }
        }
    }

    /// <summary>
    /// Evaluates whether a catalog package can run on the user's machine by
    /// reusing BasaltModelInspector, GpuInfo, and AutoTuning. Never treats raw
    /// file size as VRAM requirement and never sums multiple GPU pools naively.
    /// </summary>
    internal static class ModelFitAdvisor
    {
        internal static ModelFitAssessment Evaluate(
            ModelCatalogEntry entry,
            ModelFitHardwareContext ctx,
            long installedBytesAlready = 0)
        {
            if (entry != null && ctx != null && ctx.CanPreviewInstalledEngine)
            {
                var preview = ctx.ForVersionPreview();
                var estimate = EvaluateCore(entry, preview, installedBytesAlready);
                estimate.EngineCompatible = false;
                estimate.EngineUnverified = true;
                estimate.EngineAssessmentText = UiLanguage.T(
                    "按 Basalt v" + preview.EngineVersion + " 预估，尚未确认引擎渠道",
                    "Estimated for Basalt v" + preview.EngineVersion + " · channel unconfirmed");
                if (estimate.Tier == ModelFitTier.Incompatible || string.IsNullOrEmpty(estimate.HardwareAssessmentText))
                    estimate.EngineAssessmentText += " · " + estimate.ReasonText;
                return estimate;
            }
            return EvaluateCore(entry, ctx, installedBytesAlready);
        }

        private static ModelFitAssessment EvaluateCore(ModelCatalogEntry entry,
            ModelFitHardwareContext ctx, long installedBytesAlready)
        {
            var result = new ModelFitAssessment();
            if (entry == null)
            {
                result.Tier = ModelFitTier.Unverified;
                result.BadgeText = UiLanguage.T("待验证", "Unverified");
                result.ReasonText = UiLanguage.T("模型信息不足", "Missing model metadata");
                return result;
            }

            // Disk space is checked independently from VRAM/RAM fit.
            if (ctx != null && ctx.FreeDiskBytes >= 0 && entry.Length > 0)
            {
                long required = Math.Max(0, entry.Length - Math.Max(0, installedBytesAlready));
                if (required > ctx.FreeDiskBytes)
                {
                    result.DiskInsufficient = true;
                    result.DiskWarningText = UiLanguage.T(
                        "磁盘空间不足：需约 " + ModelCatalog.FormatSize(required) +
                        "，可用 " + ModelCatalog.FormatSize(ctx.FreeDiskBytes),
                        "Disk low: needs " + ModelCatalog.FormatSize(required) +
                        ", free " + ModelCatalog.FormatSize(ctx.FreeDiskBytes));
                }
            }

            // Software / engine version & channel checks come before hardware budget.
            bool engineConfigured = ctx != null && ctx.EngineConfigured;
            result.EngineConfigured = engineConfigured;
            EngineChannelSnapshot evalChannel = null;

            if (!engineConfigured)
            {
                result.EngineUnverified = true;
                EngineChannelKind previewKind = ctx != null
                    ? ctx.PreviewRecommendedChannel()
                    : EngineChannelKind.Unknown;
                evalChannel = ctx != null ? ctx.BuildPreviewChannelSnapshot() : null;
                result.EngineAssessmentText = previewKind != EngineChannelKind.Unknown
                    ? UiLanguage.T(
                        "尚未配置引擎（暂按推荐渠道 " + EngineChannelSnapshot.KindLabel(previewKind) + " 预览硬件，配置后校验版本兼容性）",
                        "Engine not configured (hardware preview via " + EngineChannelSnapshot.KindLabel(previewKind) + "; configure engine to verify version)")
                    : UiLanguage.T(
                        "尚未配置引擎（仅按本机硬件预览，配置引擎后校验兼容性）",
                        "Engine not configured (hardware preview only; configure engine to verify compatibility)");
            }
            else
            {
                evalChannel = ctx.EngineChannel;
                bool hasChannel = evalChannel != null && evalChannel.HasEngine;
                if (hasChannel && (!evalChannel.IsConfirmed || evalChannel.Kind == EngineChannelKind.Unknown))
                    return PendingEngine(entry, ctx, result, UiLanguage.T(
                        "引擎渠道未确认，请先核实当前安装", "Verify the installed engine channel first"));

                bool independent = hasChannel && (evalChannel.Kind == EngineChannelKind.BasaltAmpereNext ||
                    evalChannel.Kind == EngineChannelKind.BasaltRtx40);
                Version installed = null;
                if (independent)
                {
                    string tag = CommunityUpdates.InstalledTag(evalChannel);
                    if (string.IsNullOrWhiteSpace(tag)) tag = ctx.EngineVersion;
                    try { installed = CommunityUpdates.VersionOf(evalChannel.Kind, tag); }
                    catch (System.IO.InvalidDataException) { }
                }
                else
                {
                    EngineChannelSnapshot.TryParseSemver(ctx.ResolveComparableUpstreamVersion(), out installed);
                }
                if (installed == null)
                    return PendingEngine(entry, ctx, result, UiLanguage.T(
                        "未能确认当前引擎版本", "Installed engine version could not be verified"));

                if (hasChannel)
                {
                    string containerErrZh, containerErrEn;
                    if (!ctx.EngineChannel.SupportsPackVersion(entry.ContainerVersion, out containerErrZh, out containerErrEn))
                    {
                        result.Tier = ModelFitTier.Incompatible;
                        result.EngineCompatible = false;
                        result.BadgeText = UiLanguage.T("引擎不兼容", "Engine incompatible");
                        result.ReasonText = UiLanguage.T(containerErrZh, containerErrEn);
                        result.EngineAssessmentText = result.ReasonText;
                        return result;
                    }

                    if (entry.SupportedChannels != null && entry.SupportedChannels.Length > 0 &&
                        ctx.EngineChannel.Kind != EngineChannelKind.Unknown)
                    {
                        bool allowed = false;
                        for (int i = 0; i < entry.SupportedChannels.Length; i++)
                        {
                            if (string.Equals(entry.SupportedChannels[i], ctx.EngineChannel.ChannelKey,
                                StringComparison.OrdinalIgnoreCase))
                            {
                                allowed = true;
                                break;
                            }
                        }
                        if (!allowed)
                        {
                            return PendingEngine(entry, ctx, result, UiLanguage.T(
                                "当前引擎 " + evalChannel.LabelZh + " 尚未确认支持此模型",
                                "Channel " + evalChannel.LabelEn + " is not verified for this pack"));
                        }
                    }

                    if (evalChannel.Kind == EngineChannelKind.BasaltAmpereNext)
                    {
                        string minimum = entry.AmpereNextVerifiedFrom;
                        if (installed.CompareTo(CommunityUpdates.VersionOf(evalChannel.Kind, minimum)) < 0)
                        {
                            if (entry.Architecture != "museglimmer")
                                return PendingEngine(entry, ctx, result, UiLanguage.T(
                                    "旧版支持情况未确认，建议升级到 Basalt-Ampere-Next " + minimum + " 或以上",
                                    "Older build unverified; use Basalt-Ampere-Next " + minimum + " or newer"));
                            result.Tier = ModelFitTier.Incompatible;
                            result.EngineCompatible = false;
                            result.BadgeText = UiLanguage.T("需升级引擎", "Upgrade engine");
                            result.EngineAssessmentText = result.ReasonText = UiLanguage.T(
                                "此模型需要 Basalt-Ampere-Next " + minimum + " 或更高版本",
                                "Requires Basalt-Ampere-Next " + minimum + " or newer");
                            return result;
                        }
                    }
                }

                if (!independent)
                {
                    if (!string.IsNullOrWhiteSpace(entry.MinEngineVersion))
                    {
                        Version minVer;
                        if (EngineChannelSnapshot.TryParseSemver(entry.MinEngineVersion, out minVer) &&
                            installed.CompareTo(minVer) < 0)
                        {
                            result.Tier = ModelFitTier.Incompatible;
                            result.EngineCompatible = false;
                            result.BadgeText = UiLanguage.T("需升级引擎", "Upgrade engine");
                            result.ReasonText = UiLanguage.T(
                                "需要 v" + entry.MinEngineVersion + "+（当前 " + ctx.EngineSummaryText() + "）",
                                "Requires v" + entry.MinEngineVersion + "+ (installed " + ctx.EngineSummaryText() + ")");
                            result.EngineAssessmentText = result.ReasonText;
                            return result;
                        }
                    }
                    if (entry.Deprecated && string.Equals(entry.Architecture, "qwen35moe", StringComparison.OrdinalIgnoreCase) &&
                        installed.CompareTo(new Version(0, 12, 0)) >= 0)
                    {
                        result.Tier = ModelFitTier.Incompatible;
                        result.EngineCompatible = false;
                        result.BadgeText = UiLanguage.T("引擎已移除", "Deprecated");
                        result.ReasonText = UiLanguage.T(
                            "Basalt v0.12.0+ 默认构建已移除此架构，建议改用 Qwen4-35B-A3B",
                            "Removed from default Basalt v0.12.0+; use Qwen4-35B-A3B instead");
                        result.EngineAssessmentText = result.ReasonText;
                        return result;
                    }
                }

                result.EngineCompatible = true;
                result.EngineAssessmentText = UiLanguage.T(
                    "兼容 · " + ctx.EngineSummaryText(),
                    "Compatible · " + ctx.EngineSummaryText());
            }

            return EvaluateHardware(entry, ctx, evalChannel, result);
        }

        private static ModelFitAssessment PendingEngine(ModelCatalogEntry entry,
            ModelFitHardwareContext ctx, ModelFitAssessment result, string reason)
        {
            // Preserve the resource estimate without promoting it to a compatibility verdict.
            var channel = ctx.EngineChannel;
            EvaluateHardware(entry, ctx, channel != null && channel.IsConfirmed ? channel : null, result);
            result.EngineCompatible = false;
            result.EngineUnverified = true;
            result.Tier = ModelFitTier.Unverified;
            result.BadgeText = UiLanguage.T("引擎待验证", "Engine unverified");
            result.EngineAssessmentText = result.ReasonText = reason;
            return result;
        }

        private static ModelFitAssessment EvaluateHardware(ModelCatalogEntry entry,
            ModelFitHardwareContext ctx, EngineChannelSnapshot evalChannel, ModelFitAssessment result)
        {
            bool engineConfigured = result.EngineConfigured;
            // Hardware availability check.
            if (ctx == null || ctx.Gpus == null || ctx.Gpus.Count == 0 || ctx.TotalRamMib <= 0)
            {
                result.Tier = ModelFitTier.Unverified;
                result.BadgeText = UiLanguage.T("待验证", "Unverified");
                result.ReasonText = UiLanguage.T("未读取到完整显卡或内存信息", "GPU or RAM info unavailable");
                result.HardwareAssessmentText = result.ReasonText;
                return result;
            }

            BasaltModelInfo synth = entry.ToSyntheticModelInfo();
            if (!synth.Valid)
            {
                result.Tier = ModelFitTier.Unverified;
                result.BadgeText = UiLanguage.T("待验证", "Unverified");
                result.ReasonText = UiLanguage.T("模型架构元数据待核实", "Architecture metadata pending");
                result.HardwareAssessmentText = result.ReasonText;
                return result;
            }

            // Reuse AutoTuning.Recommend with the synthetic model header so we
            // inherit exact VRAM reserve, peer rules, unified memory and spill logic.
            long requestedCtx = ctx.TargetContextTokens > 0 ? ctx.TargetContextTokens : 262144;
            if (synth.ContextLength > 0) requestedCtx = Math.Min(requestedCtx, synth.ContextLength);

            var baseline = BuildSyntheticBaseline(synth, requestedCtx);
            AutoTuningPlan plan = AutoTuning.Recommend(
                baseline,
                ctx.Gpus,
                ctx.TotalRamMib,
                AutoTuningProfile.Balanced,
                ctx.PreferredCards,
                ctx.FreeRamMib,
                ctx.TotalCommitMib,
                ctx.AvailCommitMib,
                ctx.Cpu,
                null,
                null,
                evalChannel);

            result.RecommendedKv = plan.Kv ?? "";
            double ramGib = ctx.TotalRamMib / 1024.0;
            bool unverifiedGpu = false;
            GpuReading primary = ctx.PrimaryGpu(synth, evalChannel);
            if (primary != null && GpuInfo.TierOf(primary, evalChannel) == GpuInfo.GpuTier.Unverified)
            {
                unverifiedGpu = true;
            }

            if (unverifiedGpu)
            {
                result.Tier = ModelFitTier.Unverified;
                result.BadgeText = UiLanguage.T("待验证", "Unverified");
                result.ReasonText = UiLanguage.T("显卡算力未确认，无法给出确定建议", "GPU compute capability unverified");
                result.HardwareAssessmentText = result.ReasonText;
                return result;
            }

            string warning = plan.Warning ?? "";
            if (plan.Severity == AutoTuningSeverity.Error || !plan.CanApply)
            {
                if (primary != null && GpuInfo.TierOf(primary, evalChannel) == GpuInfo.GpuTier.Unsupported)
                {
                    if (engineConfigured && evalChannel != null && evalChannel.HasEngine)
                    {
                        result.Tier = ModelFitTier.Incompatible;
                        result.EngineCompatible = false;
                        result.BadgeText = UiLanguage.T("引擎与显卡不匹配", "GPU / engine mismatch");
                        result.ReasonText = UiLanguage.T(
                            "当前引擎 " + evalChannel.LabelZh + " 不支持主卡架构，请切换匹配显卡的引擎",
                            "Installed " + evalChannel.LabelEn + " does not match your primary GPU");
                        result.EngineAssessmentText = result.ReasonText;
                        result.HardwareAssessmentText = result.ReasonText;
                        return result;
                    }
                    result.Tier = ModelFitTier.Insufficient;
                    result.BadgeText = UiLanguage.T("显卡不支持", "Unsupported GPU");
                    result.ReasonText = UiLanguage.T("未找到兼容当前主卡架构的 Basalt 引擎版本", "No Basalt engine supports this GPU architecture");
                    result.HardwareAssessmentText = result.ReasonText;
                    return result;
                }
                // Check if shortening context rescues a dense/27B card plan before calling insufficient.
                if (requestedCtx > 131072 && TryFitShorterContext(synth, ctx, 131072, evalChannel))
                {
                    result.Tier = ModelFitTier.Tight;
                    result.BadgeText = UiLanguage.T("资源紧张", "Tight fit");
                    result.SuggestedContextText = "128K";
                    result.ReasonText = UiLanguage.T("当前上下文偏紧，建议降至 128K", "Tight at current context; try 128K");
                    result.HardwareAssessmentText = result.ReasonText;
                    return result;
                }
                if (requestedCtx > 65536 && TryFitShorterContext(synth, ctx, 65536, evalChannel))
                {
                    result.Tier = ModelFitTier.Tight;
                    result.BadgeText = UiLanguage.T("资源紧张", "Tight fit");
                    result.SuggestedContextText = "64K";
                    result.ReasonText = UiLanguage.T("当前上下文偏紧，建议降至 64K", "Tight at current context; try 64K");
                    result.HardwareAssessmentText = result.ReasonText;
                    return result;
                }
                result.Tier = ModelFitTier.Insufficient;
                result.BadgeText = UiLanguage.T("配置不足", "Insufficient");
                result.ReasonText = ShortenWarning(warning,
                    UiLanguage.T("显卡架构或显存低于该包硬门槛", "GPU below minimum requirement"));
                result.HardwareAssessmentText = result.ReasonText;
                return result;
            }

            // Detect STQ target VRAM note honestly without claiming local verification.
            double primaryGib = primary != null && primary.MemoryTotalMib > 0
                ? primary.MemoryTotalMib / 1024.0 : 0;
            bool isStq = BasaltModelInspector.IsStqOrExl3(synth);
            if (isStq && synth.ExpertBytes > 0)
            {
                double expertGib = synth.ExpertBytes / 1073741824.0;
                double baseAndReserve = 4.5 + plan.VramReserveMib / 1024.0 + 1.0;
                double spill = Math.Max(0, expertGib - Math.Max(0, primaryGib - baseAndReserve));
                result.SpilledGib = spill;
                if (spill > 0.25)
                {
                    result.NeedsRamAssist = true;
                    if (ramGib < Math.Max(16, spill + 10))
                    {
                        result.Tier = ModelFitTier.Tight;
                        result.BadgeText = UiLanguage.T("资源紧张", "Tight fit");
                        result.ReasonText = UiLanguage.T(
                            "专家预计溢出约 " + spill.ToString("0.0", CultureInfo.InvariantCulture) + " GB，内存偏紧",
                            "~" + spill.ToString("0.0", CultureInfo.InvariantCulture) + " GB experts spill; RAM tight");
                        result.HardwareAssessmentText = result.ReasonText;
                        return result;
                    }
                    result.Tier = ModelFitTier.NeedsRamAssist;
                    result.BadgeText = UiLanguage.T("需要内存辅助", "RAM-assisted");
                    result.ReasonText = UiLanguage.T(
                        "约 " + spill.ToString("0.0", CultureInfo.InvariantCulture) + " GB 专家驻留内存（速度低于全显存）",
                        "~" + spill.ToString("0.0", CultureInfo.InvariantCulture) + " GB experts in RAM (slower)");
                    result.HardwareAssessmentText = result.ReasonText;
                    return result;
                }
                result.Tier = ModelFitTier.Runnable;
                result.BadgeText = UiLanguage.T("预计可运行", "Expected to run");
                result.ReasonText = UiLanguage.T(
                    "专家约 " + expertGib.ToString("0.0", CultureInfo.InvariantCulture) + " GB，主卡预计可容纳（未本机实测）",
                    "~" + expertGib.ToString("0.0", CultureInfo.InvariantCulture) + " GB experts fit on GPU (untested locally)");
                result.HardwareAssessmentText = result.ReasonText;
                return result;
            }

            if (plan.Severity == AutoTuningSeverity.Notice)
            {
                bool mmapOrLowRam = warning.IndexOf("mmap", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    warning.IndexOf("物理内存偏小", StringComparison.Ordinal) >= 0 ||
                    warning.IndexOf("内存偏小", StringComparison.Ordinal) >= 0 ||
                    warning.IndexOf("RAM is low", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    warning.IndexOf("小于模型文件", StringComparison.Ordinal) >= 0 ||
                    warning.IndexOf("smaller than the model", StringComparison.OrdinalIgnoreCase) >= 0;
                if (mmapOrLowRam)
                {
                    result.Tier = ModelFitTier.Tight;
                    result.BadgeText = UiLanguage.T("资源紧张", "Tight fit");
                    result.ReasonText = ShortenWarning(warning,
                        UiLanguage.T("内存余量偏紧，专家可能走磁盘", "RAM is tight; disk streaming likely"));
                    result.HardwareAssessmentText = result.ReasonText;
                    return result;
                }
                result.NeedsRamAssist = true;
                result.Tier = ModelFitTier.NeedsRamAssist;
                result.BadgeText = UiLanguage.T("需要内存辅助", "RAM-assisted");
                result.ReasonText = ShortenWarning(warning,
                    UiLanguage.T("部分专家驻留内存，速度低于全显存", "Extra experts stay in RAM (slower)"));
                result.HardwareAssessmentText = result.ReasonText;
                return result;
            }

            if (entry.EvidenceLevel == ModelEvidenceLevel.LocalVerified)
            {
                result.Tier = ModelFitTier.Recommended;
                result.BadgeText = UiLanguage.T("推荐", "Recommended");
                result.ReasonText = UiLanguage.T(
                    "已验证兼容 · 平衡档 " + (plan.Kv ?? "").ToUpperInvariant(),
                    "Verified · Balanced " + (plan.Kv ?? "").ToUpperInvariant());
            }
            else if (entry.EvidenceLevel == ModelEvidenceLevel.PublisherReported && !entry.IsCommunity)
            {
                result.Tier = ModelFitTier.Runnable;
                result.BadgeText = UiLanguage.T("预计可运行", "Expected to run");
                result.ReasonText = UiLanguage.T(
                    "预算充足 · 建议 KV " + (plan.Kv ?? "").ToUpperInvariant() + "（未本机实测）",
                    "Budget ok · KV " + (plan.Kv ?? "").ToUpperInvariant() + " (untested locally)");
            }
            else
            {
                result.Tier = ModelFitTier.Runnable;
                result.BadgeText = UiLanguage.T("预计可运行", "Expected to run");
                result.ReasonText = UiLanguage.T(
                    "预算满足 · 建议 KV " + (plan.Kv ?? "").ToUpperInvariant(),
                    "Fits budget · KV " + (plan.Kv ?? "").ToUpperInvariant());
            }
            result.HardwareAssessmentText = result.ReasonText;
            return result;
        }

        private static bool TryFitShorterContext(BasaltModelInfo synth,
            ModelFitHardwareContext ctx, long contextTokens, EngineChannelSnapshot evalChannel)
        {
            var baseline = BuildSyntheticBaseline(synth, contextTokens);
            AutoTuningPlan plan = AutoTuning.Recommend(
                baseline, ctx.Gpus, ctx.TotalRamMib, AutoTuningProfile.Balanced,
                ctx.PreferredCards, ctx.FreeRamMib, ctx.TotalCommitMib,
                ctx.AvailCommitMib, ctx.Cpu, null, null, evalChannel);
            return plan.CanApply && plan.Severity != AutoTuningSeverity.Error;
        }

        private static EngineTuning BuildSyntheticBaseline(BasaltModelInfo synth, long contextTokens)
        {
            return new EngineTuning
            {
                ModelInfo = synth,
                TuningContext = contextTokens,
                Kv = BasaltModelInspector.DefaultKv(synth) ?? "int8",
                MaxRunningLimit = BasaltModelInspector.MaxRunning(synth),
                VramReserveMib = 1024,
                RamReserveMib = BasaltModelInspector.DefaultRamReserve(synth),
                SupportsExpertCache = BasaltModelInspector.SupportsExpertResidency(synth),
                SupportsDrafterChoice = BasaltModelInspector.SupportsDrafterChoice(synth),
                SupportsDraftExperts = BasaltModelInspector.SupportsDraftExperts(synth),
                SupportsMtpMaxT = BasaltModelInspector.SupportsMtpMaxT(synth),
                SupportsMtpWindow = BasaltModelInspector.SupportsMtpWindow(synth),
                SupportsPleIo = BasaltModelInspector.SupportsPleIo(synth),
                SupportsPleInflight = BasaltModelInspector.SupportsPleInflight(synth),
                SupportsPrefillCpuShare = BasaltModelInspector.SupportsPrefillCpuShare(synth),
                SupportsConversationCache = synth.Valid
            };
        }

        private static string ShortenWarning(string warning, string fallback)
        {
            if (string.IsNullOrWhiteSpace(warning)) return fallback;
            string line = warning.Trim().Replace("\r", " ").Replace("\n", " ");
            int stop = line.IndexOf('。');
            if (stop > 0 && stop < 42) line = line.Substring(0, stop);
            if (line.Length > 44) line = line.Substring(0, 43) + "…";
            return line;
        }
    }
}
