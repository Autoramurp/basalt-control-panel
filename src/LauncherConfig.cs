using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    internal static class LauncherConfig
    {
        internal static Dictionary<string, object> Read(string file)
        {
            return Parse(File.ReadAllText(file), file);
        }

        internal static Dictionary<string, object> Parse(string json, string sourceName = "<memory>")
        {
            var doc = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            if (doc == null || !doc.ContainsKey("models") || !(doc["models"] is IList) || ((IList)doc["models"]).Count == 0)
                throw new InvalidDataException("配置缺少 models：" + sourceName);
            foreach (object entry in (IList)doc["models"])
                if (!(entry is Dictionary<string, object>)) throw new InvalidDataException("模型配置格式错误：" + sourceName);
            return doc;
        }

        private sealed class UsableConfigCacheEntry
        {
            internal long Length;
            internal long WriteTicks;
            internal bool Usable;
            internal string Error;
        }

        private const int MaxUsableConfigCacheEntries = 64;
        private static readonly object UsableConfigCacheLock = new object();
        private static readonly Dictionary<string, UsableConfigCacheEntry> UsableConfigCache =
            new Dictionary<string, UsableConfigCacheEntry>(StringComparer.OrdinalIgnoreCase);

        internal static bool IsUsableConfig(string file, out string error)
        {
            error = null;
            string full = null;
            long length = 0;
            long writeTicks = 0;
            bool hasStat = false;
            try
            {
                if (!string.IsNullOrWhiteSpace(file))
                {
                    full = Path.GetFullPath(file);
                    var fi = new FileInfo(full);
                    if (fi.Exists)
                    {
                        length = fi.Length;
                        writeTicks = fi.LastWriteTimeUtc.Ticks;
                        hasStat = true;
                        lock (UsableConfigCacheLock)
                        {
                            UsableConfigCacheEntry cached;
                            if (UsableConfigCache.TryGetValue(full, out cached) &&
                                cached.Length == length &&
                                cached.WriteTicks == writeTicks)
                            {
                                error = cached.Error;
                                return cached.Usable;
                            }
                        }
                    }
                }
            }
            catch
            {
                hasStat = false;
            }

            bool usable = IsUsableConfigCore(file, out error);
            if (hasStat && !string.IsNullOrWhiteSpace(full))
            {
                lock (UsableConfigCacheLock)
                {
                    if (UsableConfigCache.Count >= MaxUsableConfigCacheEntries &&
                        !UsableConfigCache.ContainsKey(full))
                    {
                        UsableConfigCache.Clear();
                    }
                    UsableConfigCache[full] = new UsableConfigCacheEntry
                    {
                        Length = length,
                        WriteTicks = writeTicks,
                        Usable = usable,
                        Error = error
                    };
                }
            }
            return usable;
        }

        private static bool IsUsableConfigCore(string file, out string error)
        {
            error = null;
            try
            {
                var doc = Read(file);
                object versionObject;
                if (!doc.TryGetValue("version", out versionObject))
                {
                    error = "配置缺少 version 字段";
                    return false;
                }
                int configVersion;
                if (!int.TryParse(Convert.ToString(versionObject), out configVersion))
                {
                    error = "配置字段 version 的值无效：" + Convert.ToString(versionObject);
                    return false;
                }
                if (configVersion != 2)
                {
                    error = "配置版本不受支持：当前配置为 v" + configVersion + "，需要 v2 配置";
                    return false;
                }
                var models = doc["models"] as IList;
                if (models == null || models.Count == 0)
                {
                    error = "配置没有 models";
                    return false;
                }
                foreach (object item in models)
                {
                    var entry = item as Dictionary<string, object>;
                    if (entry == null)
                    {
                        error = "模型配置格式错误";
                        return false;
                    }
                    object model;
                    if (!entry.TryGetValue("model", out model) ||
                        !(model is string) ||
                        string.IsNullOrWhiteSpace((string)model))
                    {
                        error = "模型路径为空或不是字符串";
                        return false;
                    }
                    object context;
                    if (entry.TryGetValue("max-context", out context))
                    {
                        long value;
                        if (!long.TryParse(Convert.ToString(context), out value) || value <= 0)
                        {
                            error = "max-context 无效";
                            return false;
                        }
                    }
                }
                object engine;
                if (doc.TryGetValue("engine", out engine) &&
                    !(engine is Dictionary<string, object>))
                {
                    error = "engine 段格式错误";
                    return false;
                }
                object server;
                if (doc.TryGetValue("server", out server) &&
                    server != null &&
                    !(server is Dictionary<string, object>))
                {
                    error = "server 段格式错误";
                    return false;
                }
                var serverValues = server as Dictionary<string, object>;
                if (serverValues != null)
                {
                    object port;
                    if (serverValues.TryGetValue("port", out port))
                    {
                        int value;
                        if (!int.TryParse(Convert.ToString(port), out value) || value < 1 || value > 65535)
                        {
                            error = "server.port 无效";
                            return false;
                        }
                    }
                    object host;
                    if (serverValues.TryGetValue("host", out host) &&
                        !string.Equals(Convert.ToString(host), "127.0.0.1",
                            StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(Convert.ToString(host), "localhost",
                            StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(Convert.ToString(host), "0.0.0.0",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        error = "server.host 必须是本机地址";
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        internal static Dictionary<string, object> Section(Dictionary<string, object> doc, string name)
        {
            object value;
            if (!doc.TryGetValue(name, out value))
            {
                value = new Dictionary<string, object>();
                doc[name] = value;
            }
            var section = value as Dictionary<string, object>;
            if (section == null) throw new InvalidDataException("配置段格式错误：" + name);
            return section;
        }

        internal static string Serialize(object doc) { return new JavaScriptSerializer().Serialize(doc); }

        internal static void Write(string file, string text)
        {
            string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, text, new UTF8Encoding(false));
                if (File.Exists(file))
                {
                    try
                    {
                        File.Replace(tmp, file, null);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        // FAT32/exFAT and some network shares do not implement ReplaceFile.
                        File.Copy(tmp, file, true);
                        File.Delete(tmp);
                    }
                    catch (IOException)
                    {
                        // ReplaceFile can also fail with a plain IOException on
                        // removable and network volumes; a copy is still atomic
                        // enough for a small settings file.
                        File.Copy(tmp, file, true);
                        File.Delete(tmp);
                    }
                }
                else File.Move(tmp, file);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        internal static string ForLaunch(string root, string preset, string model, string alias,
            int port, bool lanShare = false, IList<int> gpuCards = null, bool useYarn = false, int peerReserveMib = 0, IList<int> physicalCards = null, bool bindLocalOnly = false,
            string reasoningEffortOverride = null)
        {
            var doc = DocumentForLaunch(root, preset, model, alias, port, lanShare, gpuCards, useYarn, peerReserveMib, null, physicalCards, bindLocalOnly, reasoningEffortOverride);
            string file = Path.Combine(root, ".basalt-launch.json");
            Write(file, Serialize(doc));
            return file;
        }

        /// <summary>
        /// Build the launch document without writing it, so a card preflight
        /// can validate exactly the settings that will be written on start.
        /// </summary>
        internal static Dictionary<string, object> DocumentForLaunch(string root, string preset, string model,
            string alias, int port, bool lanShare = false, IList<int> gpuCards = null, bool useYarn = false, int peerReserveMib = 0,
            AutoTuningEnvironment environment = null, IList<int> physicalCards = null, bool bindLocalOnly = false,
            string reasoningEffortOverride = null)
        {
            if (port < 1 || port > 65535)
            {
                throw new InvalidDataException("控制台端口无效：" + port);
            }
            var doc = Read(Path.Combine(root, preset));
            if (string.IsNullOrWhiteSpace(model))
                throw new InvalidDataException("请选择可用的 .basalt 模型。");
            EngineChannelSnapshot launchChannel = EngineChannelDetector.Detect(root, false);
            String launchEngineVersion = null;
            if (launchChannel.CompatibleVersion.Length > 0) launchEngineVersion = launchChannel.CompatibleVersion;
            BasaltModelInfo launchModelInfo = BasaltModelInspector.Inspect(model);
            if (launchModelInfo != null && launchModelInfo.Valid &&
                launchChannel.IsCommunity &&
                !BasaltModelInspector.EngineSupportsPack(null, launchModelInfo, launchChannel))
            {
                ModelValidationResult communityCheck = ModelValidation.Describe(launchModelInfo, root, model,
                    null, launchChannel);
                throw new InvalidDataException(communityCheck.Cause +
                    (communityCheck.Advice.Count > 0 ? " " + communityCheck.Advice[0] : ""));
            }
            if (launchModelInfo == null || !launchModelInfo.Valid)
            {
                ModelValidationResult modelCheck = ModelValidation.Describe(launchModelInfo, root, model);
                throw new InvalidDataException(modelCheck.Cause +
                    (modelCheck.Advice.Count > 0 ? " " + modelCheck.Advice[0] : ""));
            }
            var models = (IList)doc["models"];
            Dictionary<string, object> selected = ModelIdentity.Find(models, root, model, alias);
            if (selected == null)
            {
                // The preset has no row for this (path, alias) yet. Build a
                // fresh entry instead of copying the first, unrelated model
                // and only renaming it.
                selected = CreateModelEntry(root, model, alias, preset);
            }
            selected["model"] = Path.GetFullPath(model);
            selected["alias"] = string.IsNullOrWhiteSpace(alias) ? Path.GetFileNameWithoutExtension(model) : alias;
            selected["conversation-cache-dir"] = Path.Combine(root, "cache", "conversations",
                CacheName(Convert.ToString(selected["alias"])));
            var engine = Section(doc, "engine");
            var tunedInfo = BasaltModelInspector.Inspect(Path.GetFullPath(model));
            ApplyModelProfile(root, preset, selected, engine, tunedInfo, gpuCards, useYarn);
            object mode;
            if (selected.TryGetValue("gpu-mode", out mode) && Equals(mode, "peer"))
            {
                if (peerReserveMib > 0 && !selected.ContainsKey("peer-reserve-mib") &&
                    !engine.ContainsKey("peer-reserve-mib"))
                    engine["peer-reserve-mib"] = peerReserveMib;
            }
            else
            {
                selected.Remove("peer-reserve-mib");
                engine.Remove("peer-reserve-mib");
            }
            // The console's auto-stop setting owns idle behavior. The engine's
            // idle-unload only drops the model while leaving the server up,
            // which looks like "the model unloaded even though auto-stop is
            // off". Strip the old 300-second default from presets and never
            // write it into the launch config.
            selected.Remove("idle-unload");
            engine.Remove("idle-unload");
            foreach (string flag in new[] { "pool-workers", "conversation-cache-slots", "conversation-cache-min-free-mib",
                "conversation-cache-mib", "conversation-cache-disk-mib",
                "relaxed-drafting", "route-prior", "route-tail-skip" })
            {
                if (!selected.ContainsKey(flag) && !engine.ContainsKey(flag)) continue;
                bool supported = flag == "pool-workers"
                    ? EngineTuning.SupportsPoolWorkers(tunedInfo, root)
                    : flag == "relaxed-drafting"
                        ? EngineTuning.SupportsRelaxedDraftingFlag(tunedInfo, root)
                        : (flag == "route-prior" || flag == "route-tail-skip")
                            ? EngineTuning.SupportsLossyRoutingFlags(tunedInfo, root)
                            : tunedInfo != null && tunedInfo.Valid && EngineCapabilities.SupportsFlag(root, flag);
                if (supported) continue;
                selected.Remove(flag);
                engine.Remove(flag);
            }
            // C2: auto profiles are tied to the context they were chosen for.
            // Recompute the transient launch copy when the requested context
            // (or main-card selection) differs, without touching stored presets.
            RecomputeAutoProfileForLaunch(root, preset, selected, engine, tunedInfo,
                physicalCards ?? gpuCards, useYarn, environment, launchChannel);
            ReasoningEffort.ApplyToLaunchDocument(root, selected, engine, tunedInfo,
                Convert.ToString(selected["alias"]), reasoningEffortOverride);
            doc["models"] = new[] { selected };
            // Defaults are chosen when creating presets. An existing 1024 MiB value
            // may have been chosen explicitly, so preserve it on launch.
            if (!selected.ContainsKey("vram-reserve-mib") && !engine.ContainsKey("vram-reserve-mib") &&
                BasaltModelInspector.IsKnownArchitecture(tunedInfo))
                engine["vram-reserve-mib"] = BasaltModelInspector.DefaultVramReserve(tunedInfo);
            var server = Section(doc, "server");
            // The console owns the bind address: LAN sharing uses 0.0.0.0,
            // except when the on-demand proxy owns the public address and the
            // engine runs behind it on loopback.
            server["port"] = port;
            server["host"] = (lanShare && !bindLocalOnly) ? "0.0.0.0" : "127.0.0.1";
            server["open"] = false;
            return doc;
        }

        private static Dictionary<string, object> CreateModelEntry(string root,
            string model, string alias, string preset)
        {
            BasaltModelInfo info = BasaltModelInspector.Inspect(Path.GetFullPath(model));
            var entry = new Dictionary<string, object>();
            entry["model"] = Path.GetFullPath(model);
            entry["alias"] = string.IsNullOrWhiteSpace(alias)
                ? Path.GetFileNameWithoutExtension(model)
                : alias;
            entry["gpu"] = "0";
            long requested = SetupWizardForm.ContextTokensForConfig(preset);
            long context = BasaltModelInspector.ClampContext(info, requested);
            if (context > 0) entry["max-context"] = context;
            entry["vision"] = info != null && info.Valid && info.HasVision ? "dynamic" : "off";
            string kv = BasaltModelInspector.DefaultKv(info);
            if (!string.IsNullOrWhiteSpace(kv)) entry["kv"] = kv;
            if (BasaltModelInspector.SupportsExpertResidency(info))
            {
                entry["resident-experts"] = true;
            }
            int ramReserve = BasaltModelInspector.DefaultRamReserve(info);
            if (ramReserve != 2048) entry["ram-reserve-mib"] = ramReserve;
            entry["fit-max-tokens"] = true;
            if (BasaltModelInspector.MaxRunning(info) > 1) entry["max-running"] = 1;
            return entry;
        }

        private static bool IsDflash2WithLayerSplit(Dictionary<string, object> selected,
            string drafter)
        {
            if (!string.Equals(drafter, "dflash2", StringComparison.OrdinalIgnoreCase))
                return false;
            object mode;
            if (selected != null && selected.TryGetValue("gpu-mode", out mode) &&
                string.Equals(Convert.ToString(mode), "split",
                    StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return selected != null && selected.ContainsKey("gpu-share");
        }

        private static string CacheName(string alias)
        {
            string text = string.IsNullOrWhiteSpace(alias) ? "local-model" : alias.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                text = text.Replace(c, '-');
            }
            text = text.Replace(' ', '-').ToLowerInvariant();
            if (text == "." || text == ".." || text.Length == 0)
            {
                return "local-model";
            }
            return text;
        }

        // The main card comes first. Replace stale GPU mode and shares on model switches.
        private static void ApplyGpuSelection(Dictionary<string, object> selected,
            IList<int> gpuCards, BasaltModelInfo info)
        {
            if (selected == null || gpuCards == null)
            {
                return;
            }
            int peerLimit = GpuInfo.SelectionLimit(info);
            if (gpuCards.Count >= 2 && peerLimit >= 2)
            {
                var parts = new List<string>();
                foreach (int card in gpuCards)
                {
                    if (card >= 0)
                    {
                        parts.Add(card.ToString(CultureInfo.InvariantCulture));
                    }
                    if (parts.Count >= peerLimit) break;
                }
                if (parts.Count >= 2)
                {
                    selected["gpu"] = string.Join(",", parts.ToArray());
                    selected["gpu-mode"] = GpuInfo.MultiCardMode(info);
                    selected.Remove("gpu-share");
                    return;
                }
            }
            int first = 0;
            if (gpuCards.Count > 0 && gpuCards[0] >= 0)
            {
                first = gpuCards[0];
            }
            selected["gpu"] = first.ToString(CultureInfo.InvariantCulture);
            selected.Remove("gpu-mode");
            selected.Remove("gpu-share");
        }

        private static bool IsGpuNumber(string text)
        {
            int index;
            return int.TryParse((text ?? "").Trim(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out index) && index >= 0;
        }

        private static bool ReadBool(object value, bool fallback)
        {
            if (value is bool) return (bool)value;
            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            bool parsed;
            if (bool.TryParse(text, out parsed)) return parsed;
            int number;
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out number)) return number != 0;
            return fallback;
        }

        private static void RemoveExpertRuntimeKeys(Dictionary<string, object> entry)
        {
            if (entry == null) return;
            entry.Remove("mmap-experts");
            entry.Remove("resident-experts");
            entry.Remove("resident-cpu-experts");
            entry.Remove("adapt-swaps");
            entry.Remove("peer-adapt-swaps");
            entry.Remove("resident-budget-gib");
        }

        /// <summary>
        /// The fp16 KV pool check needs the card that carries the weights.
        /// GpuInfo caches its reading, so this does not run nvidia-smi again.
        /// </summary>
        internal static double PrimaryMemory(GpuDeviceView view, IList<int> cards)
        {
            int ordinal = cards != null && cards.Count > 0 ? cards[0] : 0;
            foreach (var card in view.Visible)
                if (view.OrdinalOf(card) == ordinal) return card.MemoryTotalMib;
            return 0;
        }

        private static bool HasYarnMode(Dictionary<string, object> section)
        {
            foreach (var pair in section)
            {
                if (string.Equals(pair.Key.Replace('_', '-'), "rope-scaling", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Convert.ToString(pair.Value), "yarn", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static void ClearYarnFlags(Dictionary<string, object> section)
        {
            foreach (string key in new List<string>(section.Keys))
            {
                string flag = key.Replace('_', '-').ToLowerInvariant();
                if (flag.StartsWith("yarn-", StringComparison.Ordinal) ||
                    flag == "rope-scaling" || flag == "rope-scale" ||
                    flag == "rope-freq-scale" || flag == "max-context")
                    section.Remove(key);
            }
        }

        private static void SetEngineValue(Dictionary<string, object> selected,
            Dictionary<string, object> engine, string key, object value)
        {
            selected.Remove(key);
            if (value == null) engine.Remove(key);
            else engine[key] = value;
        }

        private static void SetSelectedValue(Dictionary<string, object> selected,
            Dictionary<string, object> engine, string key, object value)
        {
            engine.Remove(key);
            if (value == null) selected.Remove(key);
            else selected[key] = value;
        }

        internal static void RecomputeAutoProfileForLaunch(string root, string preset,
            Dictionary<string, object> selected, Dictionary<string, object> engine,
            BasaltModelInfo info, IList<int> gpuCards, bool useYarn,
            AutoTuningEnvironment environment = null, EngineChannelSnapshot channel = null)
        {
            if (info == null || !info.Valid || selected == null || engine == null) return;
            try
            {
                string alias = Convert.ToString(selected["alias"]);
                string modelPath = ModelIdentity.FullPath(root, Convert.ToString(selected["model"]));
                long launchContext = 0;
                object contextValue;
                if (selected.TryGetValue("max-context", out contextValue))
                {
                    long.TryParse(Convert.ToString(contextValue, CultureInfo.InvariantCulture),
                        NumberStyles.Integer, CultureInfo.InvariantCulture, out launchContext);
                }
                if (launchContext <= 0)
                {
                    launchContext = SetupWizardForm.ContextTokensForConfig(preset);
                }
                EngineTuning baseline = EngineTuning.Load(root, modelPath, alias);
                baseline.ModelInfo = info;
                if (launchContext > 0) baseline.TuningContext = launchContext;
                string label = EngineTuning.ReadSavedAutoProfile(root, info, alias, baseline);
                AutoTuningProfile profile;
                if (string.Equals(label, "quality", StringComparison.OrdinalIgnoreCase))
                    profile = AutoTuningProfile.Quality;
                else if (string.Equals(label, "balanced", StringComparison.OrdinalIgnoreCase))
                    profile = AutoTuningProfile.Balanced;
                else if (string.Equals(label, "speed", StringComparison.OrdinalIgnoreCase))
                    profile = AutoTuningProfile.Speed;
                else
                    return; // custom, hand-edited or old signature: keep values
                if (!EngineTuning.PresetMatchesAutoProfile(root, preset, modelPath, alias,
                        info, baseline, launchContext))
                    return; // target preset was hand-edited: keep its values for this context

                EngineChannelSnapshot effectiveChannel = channel ?? EngineChannelDetector.Detect(root, false);
                AutoTuningEnvironment env = environment ?? AutoTuningEnvironment.ReadLive(effectiveChannel);
                List<int> preferred = gpuCards != null && gpuCards.Count > 0
                    ? new List<int>(gpuCards)
                    : env.PreferredCards != null ? new List<int>(env.PreferredCards) : new List<int>();
                bool poolAffinitySet = selected.ContainsKey("pool-affinity") ||
                    engine.ContainsKey("pool-affinity");
                AutoTuningPlan plan = AutoTuning.Recommend(baseline, env.Gpus, env.TotalRamMib,
                    profile, preferred, env.FreeRamMib, env.TotalCommitMib,
                    env.AvailableCommitMib, env.Cpu, poolAffinitySet ? null : root, modelPath,
                    effectiveChannel);
                if (plan == null || !plan.CanApply) return;

                // KV and max-running live on the model row; runtime tuning
                // keys stay in the engine section like saved presets.
                if (string.IsNullOrWhiteSpace(BasaltModelInspector.DefaultKv(info)))
                    SetSelectedValue(selected, engine, "kv", null);
                else if (BasaltModelInspector.SupportsKv(info, plan.Kv))
                    SetSelectedValue(selected, engine, "kv", plan.Kv);
                SetSelectedValue(selected, engine, "max-running",
                    Math.Max(1, Math.Min(BasaltModelInspector.MaxRunning(info), plan.MaxRunning)));
                SetEngineValue(selected, engine, "spec", plan.Spec);
                if (info.HasDrafter && BasaltModelInspector.SupportsSuffixDraft(info))
                    SetEngineValue(selected, engine, "suffix-draft", Math.Max(0, plan.SuffixDraft));
                else
                    SetEngineValue(selected, engine, "suffix-draft", null);

                SetEngineValue(selected, engine, "vram-reserve-mib", plan.VramReserveMib);
                SetEngineValue(selected, engine, "ram-reserve-mib", plan.RamReserveMib);
                if (BasaltModelInspector.SupportsPrefill(info))
                {
                    SetEngineValue(selected, engine, "prefill", plan.Prefill);
                    if (BasaltModelInspector.SupportsPrefillCpuShare(info))
                        SetEngineValue(selected, engine, "prefill-cpu-share",
                            plan.PrefillCpuSharePercent / 100.0);
                    else
                        SetEngineValue(selected, engine, "prefill-cpu-share", null);
                }
                else
                {
                    SetEngineValue(selected, engine, "prefill", null);
                    SetEngineValue(selected, engine, "prefill-cpu-share", null);
                }

                bool canResident = BasaltModelInspector.CanUseKvResident(info, plan.Kv);
                int resident = canResident ? plan.KvResidentTokens : 0;
                if (resident > 0 && launchContext > 0 && resident > launchContext)
                {
                    resident = (int)Math.Min(launchContext, int.MaxValue);
                }
                if (resident > 0)
                {
                    int minimum = BasaltModelInspector.MinKvResident(info);
                    if (minimum > 0) resident = Math.Max(resident, minimum);
                    bool peerPair;
                    object gpuMode;
                    peerPair = selected.TryGetValue("gpu-mode", out gpuMode) &&
                        string.Equals(Convert.ToString(gpuMode), "peer", StringComparison.OrdinalIgnoreCase) &&
                        launchContext > 0 && resident < launchContext &&
                        string.Equals((info.Architecture ?? "").Trim(), "qwen35", StringComparison.OrdinalIgnoreCase);
                    if (peerPair) resident = 0;
                }
                if (resident > 0) SetEngineValue(selected, engine, "kv-resident", resident);
                else if (!EngineTuning.IsMuse(info)) SetEngineValue(selected, engine, "kv-resident", null);

                if (BasaltModelInspector.SupportsExpertResidency(info))
                {
                    SetEngineValue(selected, engine, "resident-experts", plan.ResidentExperts);
                    SetEngineValue(selected, engine, "mmap-experts",
                        plan.ResidentExperts ? (object)null : (object)true);
                    SetEngineValue(selected, engine, "adapt-swaps",
                        plan.ResidentExperts && plan.AdaptSwaps > 0
                            ? (object)Math.Max(0, plan.AdaptSwaps) : null);
                    SetEngineValue(selected, engine, "resident-budget-gib",
                        plan.ResidentExperts && plan.ResidentBudgetGib > 0
                            ? (object)Math.Max(0, plan.ResidentBudgetGib) : null);
                }
                if (BasaltModelInspector.SupportsPleIo(info))
                {
                    SetEngineValue(selected, engine, "ple-io", plan.PleIo);
                    if (BasaltModelInspector.SupportsPleInflight(info) &&
                        !string.Equals(plan.PleIo, "ram", StringComparison.OrdinalIgnoreCase))
                        SetEngineValue(selected, engine, "ple-inflight",
                            plan.PleInflight > 0 ? (object)plan.PleInflight : null);
                    else
                        SetEngineValue(selected, engine, "ple-inflight", null);
                }
                if (info.HasDrafter)
                {
                    if (!string.IsNullOrWhiteSpace(plan.Drafter) &&
                        EngineTuning.IsDrafterChoice(plan.Drafter) &&
                        BasaltModelInspector.HasDrafter(info, plan.Drafter))
                        SetEngineValue(selected, engine, "drafter", plan.Drafter.Trim().ToLowerInvariant());
                    else
                        SetEngineValue(selected, engine, "drafter", null);
                    if (plan.Spec > 0 && BasaltModelInspector.SupportsDraftExperts(info))
                        SetEngineValue(selected, engine, "draft-experts", Math.Max(0, plan.DraftExperts));
                    else
                        SetEngineValue(selected, engine, "draft-experts", null);
                    if (plan.Spec > 0 && BasaltModelInspector.SupportsMtpMaxT(info))
                        SetEngineValue(selected, engine, "mtp-max-t", Math.Max(0, plan.MtpMaxT));
                    else
                        SetEngineValue(selected, engine, "mtp-max-t", null);
                    if (plan.Spec > 0 && BasaltModelInspector.SupportsMtpWindow(info))
                        SetEngineValue(selected, engine, "mtp-window", Math.Max(0, plan.MtpWindow));
                    else
                        SetEngineValue(selected, engine, "mtp-window", null);
                }
                else
                {
                    SetEngineValue(selected, engine, "spec", null);
                    SetEngineValue(selected, engine, "suffix-draft", null);
                    SetEngineValue(selected, engine, "drafter", null);
                    SetEngineValue(selected, engine, "draft-experts", null);
                    SetEngineValue(selected, engine, "mtp-max-t", null);
                    SetEngineValue(selected, engine, "mtp-window", null);
                }
                if (EngineTuning.SupportsPoolWorkers(info, root))
                    SetEngineValue(selected, engine, "pool-workers",
                        plan.PoolWorkers > 0 ? (object)plan.PoolWorkers : null);
                if (EngineCapabilities.SupportsFlag(root, "conversation-cache-mib"))
                    SetEngineValue(selected, engine, "conversation-cache-mib",
                        Math.Max(0, plan.ConversationCacheMib));
                if (EngineCapabilities.SupportsFlag(root, "conversation-cache-disk-mib"))
                    SetEngineValue(selected, engine, "conversation-cache-disk-mib",
                        Math.Max(0, plan.ConversationCacheDiskMib));
                double relaxedDraft = EngineTuning.NormalizeRelaxedDrafting(plan.RelaxedDrafting);
                if (relaxedDraft > 0 && plan.Spec != 0 &&
                    EngineTuning.SupportsRelaxedDraftingFlag(info, root))
                    SetEngineValue(selected, engine, "relaxed-drafting", relaxedDraft);
                else
                    SetEngineValue(selected, engine, "relaxed-drafting", null);
                bool allowRouting = EngineTuning.SupportsLossyRoutingFlags(info, root) &&
                    (!BasaltModelInspector.SupportsExpertResidency(info) || plan.ResidentExperts);
                string routePrior = EngineTuning.NormalizeRoutePrior(plan.RoutePrior);
                if (allowRouting && routePrior.Length > 0)
                {
                    double priorVal;
                    SetEngineValue(selected, engine, "route-prior", routePrior == "auto"
                        ? (object)true
                        : double.TryParse(routePrior, NumberStyles.Float, CultureInfo.InvariantCulture, out priorVal)
                            ? (object)priorVal
                            : (object)null);
                }
                else
                {
                    SetEngineValue(selected, engine, "route-prior", null);
                }
                string routeSkip = EngineTuning.NormalizeRouteTailSkip(info, plan.RouteTailSkip);
                if (allowRouting && routeSkip.Length > 0)
                {
                    int skipVal;
                    SetEngineValue(selected, engine, "route-tail-skip", routeSkip == "auto"
                        ? (object)true
                        : int.TryParse(routeSkip, NumberStyles.Integer, CultureInfo.InvariantCulture, out skipVal)
                            ? (object)skipVal
                            : (object)null);
                }
                else
                {
                    SetEngineValue(selected, engine, "route-tail-skip", null);
                }
            }
            catch
            {
                // A failed re-plan must never break launch; the existing
                // sanitized values above remain in effect.
            }
        }

        private static void ApplyModelProfile(string root, string preset,
            Dictionary<string, object> selected, Dictionary<string, object> engine,
            BasaltModelInfo info, IList<int> gpuCards, bool useYarn)
        {
            long requested = SetupWizardForm.ContextTokensForConfig(preset);
            // Older hand-edited presets may specify scaling in either section.
            // Normalize the temporary launch copy only for supported models.
            if (useYarn || (requested > 0 && ContextPresets.SupportsYarn(info) &&
                (HasYarnMode(selected) || HasYarnMode(engine))))
            {
                ClearYarnFlags(selected);
                ClearYarnFlags(engine);
            }
            if (useYarn)
            {
                decimal scale = ContextPresets.YarnScale(info, requested);
                if (scale == 0 || !ContextPresets.EngineSupportsYarn(root))
                    throw new InvalidDataException("当前模型或引擎无法使用所选 YaRN 档位，请重新选择上下文。");

                // Only the transient launch document receives scaling. The
                // stored presets remain usable by native-only engines.
                selected["max-context"] = requested;
                selected["rope-scaling"] = "yarn";
                selected["rope-scale"] = scale;
                selected["conversation-cache-dir"] = Path.Combine(
                    Convert.ToString(selected["conversation-cache-dir"]),
                    "yarn-" + requested.ToString(CultureInfo.InvariantCulture));
            }
            else if (requested > 0 && info.Valid)
            {
                selected["max-context"] = BasaltModelInspector.ClampContext(info, requested);
            }
            if (!info.Valid) return;
            // The selected cards are authoritative even for an unknown
            // architecture: a stale peer mode from an earlier model must not
            // leak into a single-card launch.
            ApplyGpuSelection(selected, gpuCards, info);
            if (!BasaltModelInspector.IsKnownArchitecture(info))
            {
                // Unknown dialects do not get speculative tuning keys copied
                // from the previous model; leave them to their own defaults.
                RemoveExpertRuntimeKeys(selected);
                RemoveExpertRuntimeKeys(engine);
                selected.Remove("prefill");
                selected.Remove("prefill-cpu-share");
                engine.Remove("prefill");
                engine.Remove("prefill-cpu-share");
                return;
            }

            int defaultRamReserve = BasaltModelInspector.DefaultRamReserve(info);
            if (defaultRamReserve != 2048)
            {
                // A preset written before this model existed carries the
                // generic 2 GiB host-RAM reserve. ERNIE's expert tier needs
                // 24 GiB beside the OS; put the model's floor in its row only
                // when the user has not chosen a different value.
                object selectedRam;
                if (!selected.TryGetValue("ram-reserve-mib", out selectedRam))
                {
                    object engineRam;
                    int engineValue;
                    if (!engine.TryGetValue("ram-reserve-mib", out engineRam) ||
                        (int.TryParse(Convert.ToString(engineRam, CultureInfo.InvariantCulture),
                            NumberStyles.Integer, CultureInfo.InvariantCulture, out engineValue) &&
                         engineValue == 2048))
                    {
                        selected["ram-reserve-mib"] = defaultRamReserve;
                    }
                }
            }

            object value;
            string kv = null;
            if (selected.TryGetValue("kv", out value)) kv = Convert.ToString(value);
            else if (engine.TryGetValue("kv", out value)) kv = Convert.ToString(value);
            string fallback = BasaltModelInspector.DefaultKv(info);
            if (string.IsNullOrWhiteSpace(fallback))
            {
                // GLM-5.3 and future dialects may not take a KV selector at all.
                selected.Remove("kv");
                engine.Remove("kv");
                kv = null;
            }
            else if (string.IsNullOrWhiteSpace(kv) || !BasaltModelInspector.SupportsKv(info, kv))
            {
                selected["kv"] = fallback;
                kv = fallback;
            }
            if (!string.IsNullOrWhiteSpace(kv))
            {
                // Keep the model entry authoritative; a stale engine-level KV
                // selector can otherwise override the row being launched.
                selected["kv"] = kv;
                engine.Remove("kv");
            }
            object peerMode;
            bool kvPeerPair = selected.TryGetValue("gpu-mode", out peerMode) &&
                string.Equals(Convert.ToString(peerMode), "peer",
                    StringComparison.OrdinalIgnoreCase);
            if (kvPeerPair && !string.IsNullOrWhiteSpace(kv) &&
                !BasaltModelInspector.SupportsKvOnSecondCard(info, kv) &&
                !string.IsNullOrWhiteSpace(fallback))
            {
                // Qwen3.8-27B's nvfp4/k8v5 refuse a second card in either
                // gpu-mode. The launch copy falls back to the dialect default
                // instead of handing the engine a config it rejects; the
                // saved preset keeps the user's precision for single-card use.
                selected["kv"] = fallback;
                kv = fallback;
            }
            if (!string.IsNullOrWhiteSpace(kv))
            {
                long launchContext = requested;
                object contextValue;
                long parsed;
                if (selected.TryGetValue("max-context", out contextValue) &&
                    long.TryParse(Convert.ToString(contextValue, CultureInfo.InvariantCulture),
                        NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                {
                    launchContext = parsed;
                }
                string fit = BasaltModelInspector.KvForContext(info, kv, launchContext,
                    PrimaryMemory(GpuDeviceView.FromEnvironment(GpuInfo.Read()), gpuCards));
                if (!string.Equals(fit, kv, StringComparison.OrdinalIgnoreCase))
                {
                    // Gemma 4 at 256K cannot hold an fp16 pool on a 16 GiB
                    // card; the engine refuses the start. Use the compressed
                    // dialect for this launch only.
                    selected["kv"] = fit;
                    kv = fit;
                }
            }

            object visionValue;
            string vision = selected.TryGetValue("vision", out visionValue)
                ? Convert.ToString(visionValue)
                : null;
            if (!info.HasVision)
            {
                selected["vision"] = "off";
            }
            else
            {
                string normalized = (vision ?? "").Trim().ToLowerInvariant();
                if (normalized == "static")
                {
                    // 0.7.2 no longer accepts the historical static value.
                    normalized = "dynamic";
                }
                if (!(normalized == "off" || normalized == "dynamic" ||
                      normalized == "cpu" || IsGpuNumber(normalized)))
                {
                    normalized = "dynamic";
                }
                if ((normalized == "cpu" || IsGpuNumber(normalized)) &&
                    !BasaltModelInspector.IsFlashNext(info))
                {
                    // Only the Flash-Next family documents device-specific
                    // vision placement; other packs keep the safe dynamic mode.
                    normalized = "dynamic";
                }
                selected["vision"] = normalized;
            }

            if (!BasaltModelInspector.SupportsExpertResidency(info))
            {
                // expert-cache support is not the same capability as the
                // resident/mmap/adapt controls. Keep those keys only for
                // qwen4exp and remove stale values inherited from Qwen4.
                RemoveExpertRuntimeKeys(selected);
                RemoveExpertRuntimeKeys(engine);
            }
            else
            {
                // resident-experts and mmap-experts are two modes of the
                // same switch. The model row wins over the shared engine
                // section. An explicit resident=false means file mapping;
                // mmap=false alone means the engine default, not false.
                object residentValue;
                object mmapValue;
                bool hasResident = selected.TryGetValue("resident-experts", out residentValue) ||
                    engine.TryGetValue("resident-experts", out residentValue);
                bool hasMmap = selected.TryGetValue("mmap-experts", out mmapValue) ||
                    engine.TryGetValue("mmap-experts", out mmapValue);
                bool resident;
                if (hasResident)
                {
                    resident = ReadBool(residentValue, true);
                }
                else
                {
                    resident = !(hasMmap && ReadBool(mmapValue, false));
                }
                if (resident)
                {
                    selected.Remove("mmap-experts");
                    engine.Remove("mmap-experts");
                }
                else
                {
                    selected["mmap-experts"] = true;
                    engine.Remove("mmap-experts");
                }
            }
            if (!BasaltModelInspector.SupportsPrefill(info))
            {
                selected.Remove("prefill");
                engine.Remove("prefill");
            }
            if (!BasaltModelInspector.SupportsPrefillCpuShare(info))
            {
                selected.Remove("prefill-cpu-share");
                engine.Remove("prefill-cpu-share");
            }
            object hasSpecValue;
            bool hasSpec = selected.TryGetValue("spec", out hasSpecValue) ||
                engine.TryGetValue("spec", out hasSpecValue);
            if (!hasSpec)
            {
                // Following the engine means omitting the whole speculative
                // override, including the associated suffix-draft policy.
                selected.Remove("suffix-draft");
                engine.Remove("suffix-draft");
            }
            if (!BasaltModelInspector.SupportsPleIo(info))
            {
                selected.Remove("ple-io");
                selected.Remove("ple-inflight");
                engine.Remove("ple-io");
                engine.Remove("ple-inflight");
            }
            else
            {
                object pleValue;
                string pleIo = selected.TryGetValue("ple-io", out pleValue)
                    ? Convert.ToString(pleValue)
                    : engine.TryGetValue("ple-io", out pleValue)
                        ? Convert.ToString(pleValue)
                        : "direct";
                pleIo = (pleIo ?? "").Trim().ToLowerInvariant();
                if (pleIo != "direct" && pleIo != "ram")
                {
                    selected.Remove("ple-io");
                    engine.Remove("ple-io");
                    pleIo = "direct";
                }
                if (!BasaltModelInspector.SupportsPleInflight(info) || pleIo == "ram")
                {
                    selected.Remove("ple-inflight");
                    engine.Remove("ple-inflight");
                }
            }
            if (!info.HasDrafter)
            {
                selected.Remove("spec");
                selected.Remove("suffix-draft");
                engine.Remove("spec");
                engine.Remove("suffix-draft");
            }
            else
            {
                int maxSpec = BasaltModelInspector.MaxSpec(info);
                object specValue;
                int spec;
                if (selected.TryGetValue("spec", out specValue) &&
                    int.TryParse(Convert.ToString(specValue), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out spec))
                {
                    selected["spec"] = Math.Max(0, Math.Min(maxSpec, spec));
                }
                if (engine.TryGetValue("spec", out specValue) &&
                    int.TryParse(Convert.ToString(specValue), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out spec))
                {
                    engine["spec"] = Math.Max(0, Math.Min(maxSpec, spec));
                }
                if (!BasaltModelInspector.SupportsSuffixDraft(info))
                {
                    selected.Remove("suffix-draft");
                    engine.Remove("suffix-draft");
                }
            }

            if (!BasaltModelInspector.SupportsDrafterChoice(info))
            {
                selected.Remove("drafter");
                engine.Remove("drafter");
            }
            else
            {
                bool dmtpSupported = EngineCapabilities.SupportsDmtp(root);
                object drafterValue;
                if (engine.TryGetValue("drafter", out drafterValue))
                {
                    string drafter = Convert.ToString(drafterValue);
                    if (!EngineTuning.IsDrafterChoice(drafter) ||
                        !BasaltModelInspector.HasDrafter(info, drafter) ||
                        (string.Equals(drafter, "dmtp", StringComparison.OrdinalIgnoreCase) &&
                         !dmtpSupported) ||
                        IsDflash2WithLayerSplit(selected, drafter))
                    {
                        engine.Remove("drafter");
                    }
                }
                if (selected.TryGetValue("drafter", out drafterValue))
                {
                    string drafter = Convert.ToString(drafterValue);
                    if (!EngineTuning.IsDrafterChoice(drafter) ||
                        !BasaltModelInspector.HasDrafter(info, drafter) ||
                        (string.Equals(drafter, "dmtp", StringComparison.OrdinalIgnoreCase) &&
                         !dmtpSupported) ||
                        IsDflash2WithLayerSplit(selected, drafter))
                    {
                        // selected overrides engine; dropping only the entry
                        // value would let an inherited drafter take over.
                        selected.Remove("drafter");
                        engine.Remove("drafter");
                    }
                }
            }
            if (!BasaltModelInspector.SupportsDraftExperts(info))
            {
                selected.Remove("draft-experts");
                engine.Remove("draft-experts");
            }
            else
            {
                object draftExpertsValue;
                int draftExperts;
                if (engine.TryGetValue("draft-experts", out draftExpertsValue) &&
                    (!int.TryParse(Convert.ToString(draftExpertsValue), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out draftExperts) ||
                     !EngineTuning.IsDraftExpertsChoice(draftExperts)))
                {
                    engine.Remove("draft-experts");
                }
                if (selected.TryGetValue("draft-experts", out draftExpertsValue) &&
                    (!int.TryParse(Convert.ToString(draftExpertsValue), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out draftExperts) ||
                     !EngineTuning.IsDraftExpertsChoice(draftExperts)))
                {
                    selected.Remove("draft-experts");
                }
            }
            if (!BasaltModelInspector.SupportsMtpMaxT(info))
            {
                selected.Remove("mtp-max-t");
                engine.Remove("mtp-max-t");
            }
            else
            {
                object mtpMaxValue;
                int mtpMax;
                int mtpLimit = BasaltModelInspector.MaxMtpWindowTokens(info);
                if (engine.TryGetValue("mtp-max-t", out mtpMaxValue))
                {
                    if (!int.TryParse(Convert.ToString(mtpMaxValue), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out mtpMax) || mtpMax < 0)
                    {
                        engine.Remove("mtp-max-t");
                    }
                    else if (mtpMax > mtpLimit)
                    {
                        engine["mtp-max-t"] = mtpLimit;
                    }
                }
                if (selected.TryGetValue("mtp-max-t", out mtpMaxValue))
                {
                    if (!int.TryParse(Convert.ToString(mtpMaxValue), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out mtpMax) || mtpMax < 0)
                    {
                        selected.Remove("mtp-max-t");
                    }
                    else if (mtpMax > mtpLimit)
                    {
                        selected["mtp-max-t"] = mtpLimit;
                    }
                }
            }
            if (!BasaltModelInspector.SupportsMtpWindow(info))
            {
                selected.Remove("mtp-window");
                engine.Remove("mtp-window");
            }
            else
            {
                object mtpWindowValue;
                int mtpWindow;
                if (engine.TryGetValue("mtp-window", out mtpWindowValue))
                {
                    if (!int.TryParse(Convert.ToString(mtpWindowValue), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out mtpWindow) || mtpWindow < 0)
                    {
                        engine.Remove("mtp-window");
                    }
                    else if (mtpWindow > 1048576)
                    {
                        engine["mtp-window"] = 1048576;
                    }
                }
                if (selected.TryGetValue("mtp-window", out mtpWindowValue))
                {
                    if (!int.TryParse(Convert.ToString(mtpWindowValue), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out mtpWindow) || mtpWindow < 0)
                    {
                        selected.Remove("mtp-window");
                    }
                    else if (mtpWindow > 1048576)
                    {
                        selected["mtp-window"] = 1048576;
                    }
                }
            }

            SanitizeSpeedAccelerationKeys(selected, engine, info);

            int maxRunningLimit = BasaltModelInspector.MaxRunning(info);
            engine.Remove("max-running");
            if (maxRunningLimit <= 1)
            {
                selected.Remove("max-running");
            }
            else
            {
                object runningValue;
                int running;
                if (selected.TryGetValue("max-running", out runningValue) &&
                    int.TryParse(Convert.ToString(runningValue), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out running))
                {
                    selected["max-running"] = Math.Max(1, Math.Min(maxRunningLimit, running));
                }
            }

            if (EngineTuning.IsMuse(info))
            {
                object museValue;
                bool hasMuseValue = selected.TryGetValue("kv-resident", out museValue);
                if (!hasMuseValue) hasMuseValue = engine.TryGetValue("kv-resident", out museValue);
                string mode = EngineTuning.NormalizeMuseResident(museValue);
                selected.Remove("kv-resident");
                engine.Remove("kv-resident");
                if (hasMuseValue && mode.Length > 0)
                    engine["kv-resident"] = mode;
            }
            else if (!BasaltModelInspector.CanUseKvResident(info, kv))
            {
                selected.Remove("kv-resident");
                engine.Remove("kv-resident");
            }
            else
            {
                object residentValue;
                bool hasResident = selected.TryGetValue("kv-resident", out residentValue);
                if (!hasResident)
                {
                    hasResident = engine.TryGetValue("kv-resident", out residentValue);
                }
                if (hasResident)
                {
                    int resident;
                    if (int.TryParse(Convert.ToString(residentValue), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out resident) && resident > 0)
                    {
                        long maxContext = 0;
                        if (useYarn && resident == info.ContextLength)
                        {
                            // A fixed ceiling above the native length was
                            // clipped when saving the portable preset.
                            bool auto;
                            int ceiling;
                            if (EngineTuning.ReadSavedKvResident(root, info, Convert.ToString(selected["alias"]),
                                out auto, out ceiling, false) && !auto && ceiling > resident)
                                resident = ceiling;
                        }
                        object contextValue;
                        if (selected.TryGetValue("max-context", out contextValue))
                        {
                            long.TryParse(Convert.ToString(contextValue), NumberStyles.Integer,
                                CultureInfo.InvariantCulture, out maxContext);
                        }
                        if (maxContext <= 0)
                        {
                            maxContext = requested;
                        }
                        if (maxContext > 0 && resident > maxContext)
                        {
                            resident = (int)Math.Min(maxContext, int.MaxValue);
                        }
                        int minimum = BasaltModelInspector.MinKvResident(info);
                        bool peerPair = false;
                        object gpuMode;
                        if (selected.TryGetValue("gpu-mode", out gpuMode))
                        {
                            peerPair = string.Equals(Convert.ToString(gpuMode), "peer",
                                StringComparison.OrdinalIgnoreCase);
                        }
                        bool partialPeerQwen35 = peerPair &&
                            string.Equals((info.Architecture ?? "").Trim(), "qwen35",
                                StringComparison.OrdinalIgnoreCase) &&
                            maxContext > 0 && resident < maxContext;
                        if ((minimum > 0 && maxContext > 0 && maxContext < minimum) ||
                            partialPeerQwen35)
                        {
                            // Qwen3.8-27B on a peer pair refuses to start with
                            // a residency shorter than the full context; drop
                            // the flag rather than hand the engine a config it
                            // will reject.
                            selected.Remove("kv-resident");
                            engine.Remove("kv-resident");
                        }
                        else
                        {
                            if (minimum > 0) resident = Math.Max(resident, minimum);
                            engine["kv-resident"] = resident;
                            selected.Remove("kv-resident");
                        }
                    }
                    else
                    {
                        selected.Remove("kv-resident");
                        engine.Remove("kv-resident");
                    }
                }
            }
        }

        private static void SanitizeSpeedAccelerationKeys(Dictionary<string, object> selected,
            Dictionary<string, object> engine, BasaltModelInfo info)
        {
            object specObj;
            int effSpec = -1;
            if ((selected.TryGetValue("spec", out specObj) || engine.TryGetValue("spec", out specObj)) &&
                int.TryParse(Convert.ToString(specObj, CultureInfo.InvariantCulture), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out effSpec))
            {
                // keep effSpec
            }
            else
            {
                effSpec = -1;
            }
            if (!BasaltModelInspector.SupportsRelaxedDrafting(info) || effSpec == 0)
            {
                selected.Remove("relaxed-drafting");
                engine.Remove("relaxed-drafting");
            }
            else
            {
                SanitizeRelaxedDraftingKey(engine);
                SanitizeRelaxedDraftingKey(selected);
            }

            bool routingResident = true;
            if (BasaltModelInspector.SupportsExpertResidency(info))
            {
                object resVal;
                object mmapVal;
                if (selected.TryGetValue("resident-experts", out resVal) ||
                    engine.TryGetValue("resident-experts", out resVal))
                {
                    routingResident = ReadBool(resVal, true);
                }
                else if (selected.TryGetValue("mmap-experts", out mmapVal) ||
                         engine.TryGetValue("mmap-experts", out mmapVal))
                {
                    routingResident = !ReadBool(mmapVal, false);
                }
            }
            if (!BasaltModelInspector.SupportsLossyRouting(info) || !routingResident)
            {
                selected.Remove("route-prior");
                engine.Remove("route-prior");
                selected.Remove("route-tail-skip");
                engine.Remove("route-tail-skip");
            }
            else
            {
                SanitizeRoutePriorKey(engine);
                SanitizeRoutePriorKey(selected);
                SanitizeRouteTailSkipKey(engine, info);
                SanitizeRouteTailSkipKey(selected, info);
            }
        }

        private static void SanitizeRelaxedDraftingKey(Dictionary<string, object> section)
        {
            object raw;
            if (!section.TryGetValue("relaxed-drafting", out raw)) return;
            double parsed;
            if (!EngineTuning.TryParseRelaxedDrafting(raw, out parsed))
            {
                section.Remove("relaxed-drafting");
                return;
            }
            double normalized = EngineTuning.NormalizeRelaxedDrafting(parsed);
            if (normalized <= 0) section.Remove("relaxed-drafting");
            else section["relaxed-drafting"] = normalized;
        }

        private static void SanitizeRoutePriorKey(Dictionary<string, object> section)
        {
            object raw;
            if (!section.TryGetValue("route-prior", out raw)) return;
            string text = raw is bool
                ? (((bool)raw) ? "auto" : "")
                : Convert.ToString(raw, CultureInfo.InvariantCulture);
            string normalized = EngineTuning.NormalizeRoutePrior(text);
            if (normalized.Length == 0) section.Remove("route-prior");
            else if (normalized == "auto") section["route-prior"] = true;
            else
            {
                double val;
                if (double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                    section["route-prior"] = val;
                else
                    section.Remove("route-prior");
            }
        }

        private static void SanitizeRouteTailSkipKey(Dictionary<string, object> section, BasaltModelInfo info)
        {
            object raw;
            if (!section.TryGetValue("route-tail-skip", out raw)) return;
            string text = raw is bool
                ? (((bool)raw) ? "auto" : "")
                : Convert.ToString(raw, CultureInfo.InvariantCulture);
            string normalized = EngineTuning.NormalizeRouteTailSkip(info, text);
            if (normalized.Length == 0) section.Remove("route-tail-skip");
            else if (normalized == "auto") section["route-tail-skip"] = true;
            else
            {
                int val;
                if (int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out val))
                    section["route-tail-skip"] = val;
                else
                    section.Remove("route-tail-skip");
            }
        }
    }
}
