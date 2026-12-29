using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BasaltLauncher
{
    internal sealed class EngineReasoningSupport
    {
        internal bool Supported;
        internal bool RuntimeMissing;
        internal string[] Choices = new string[0];
        internal string Scope = "";
        internal string Fingerprint = "";
        internal string Reason = "";
    }

    internal sealed class ReasoningCapabilities
    {
        internal bool EngineSupported;
        internal bool RuntimeMissing;
        internal bool ModelConfirmed;
        internal bool FromLiveServer;
        internal bool CanSelect;
        internal string[] AllowedLevels = new string[0];
        internal string ServerDefault = "";
        internal string UnavailableReason = "";
        internal string Hint = "";

        internal bool SupportsLevel(string level)
        {
            if (string.IsNullOrEmpty(level)) return true;
            for (int i = 0; i < AllowedLevels.Length; i++)
            {
                if (string.Equals(AllowedLevels[i], level, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
    }

    internal sealed class ReasoningLaunchResolution
    {
        internal string SavedPreference = "";
        internal string EffectiveOverride = "";
        internal bool FallbackTriggered;
        internal string FallbackReason = "";
        internal string ManualPresetEffort = "";
        internal long ManualBudgetTokens;
        internal bool HasManualBudget;
        internal bool BudgetConflict;
        internal string ConflictNote = "";
        internal ReasoningCapabilities Capabilities;
    }

    /// <summary>
    /// Engine-native default reasoning effort probing, per-model preference
    /// storage, live /v1/models observation cache, and launch-time validation.
    /// Never modifies HTTP request bodies, never spawns subprocesses, and
    /// never conflates distinct canonical levels (e.g. xhigh vs max).
    /// </summary>
    internal static class ReasoningEffort
    {
        internal const string PrefKeyPrefix = "reasoning_effort_";

        internal static readonly string[] CanonicalLevels =
        {
            "none", "low", "medium", "high", "xhigh", "max"
        };

        private sealed class LiveObservation
        {
            internal string ModelFingerprint = "";
            internal string EngineFingerprint = "";
            internal string[] SupportedEfforts = new string[0];
            internal string DefaultEffort = "";
        }

        private static readonly object CacheGate = new object();
        private static readonly Dictionary<string, EngineReasoningSupport> EngineCache =
            new Dictionary<string, EngineReasoningSupport>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, LiveObservation> LiveCache =
            new Dictionary<string, LiveObservation>(StringComparer.OrdinalIgnoreCase);

        private static readonly Regex FlagsChoicesRegex = new Regex(
            @"(?m)^[ \t]*reasoning-effort\.flag[ \t]*=[^\r\n]*choices[ \t]*=[ \t]*\[(?<items>[^\]]*)\]",
            RegexOptions.Compiled);

        private static readonly Regex QuotedItemRegex = new Regex(
            @"""([^""]+)""|'([^']+)'",
            RegexOptions.Compiled);

        private static readonly Regex FlagsScopeRegex = new Regex(
            @"(?m)^[ \t]*reasoning-effort\.flag[ \t]*=[^\r\n]*scope[ \t]*=[ \t]*""(?<scope>[^""]+)""",
            RegexOptions.Compiled);

        internal static string NormalizeValue(string raw)
        {
            if (raw == null) return "";
            string trimmed = raw.Trim().ToLowerInvariant();
            if (trimmed.Length == 0) return "";
            for (int i = 0; i < CanonicalLevels.Length; i++)
            {
                if (string.Equals(trimmed, CanonicalLevels[i], StringComparison.Ordinal))
                    return CanonicalLevels[i];
            }
            return null;
        }

        internal static string DisplayLabel(string value)
        {
            string norm = NormalizeValue(value);
            if (norm == null) return value ?? "";
            switch (norm)
            {
                case "": return UiLanguage.T("沿用原配置", "Use config");
                case "none": return UiLanguage.T("关闭思考", "Off");
                case "low": return UiLanguage.T("低", "Low");
                case "medium": return UiLanguage.T("中", "Medium");
                case "high": return UiLanguage.T("高", "High");
                case "xhigh": return UiLanguage.T("超高", "Very high");
                case "max": return UiLanguage.T("最高", "Max");
                default: return norm;
            }
        }

        internal static string ShortValueLabel(string value)
        {
            string norm = NormalizeValue(value);
            if (norm == null) return value ?? "";
            switch (norm)
            {
                case "": return UiLanguage.T("原配置", "Config");
                case "none": return UiLanguage.T("关闭", "Off");
                case "low": return UiLanguage.T("低", "Low");
                case "medium": return UiLanguage.T("中", "Med");
                case "high": return UiLanguage.T("高", "High");
                case "xhigh": return UiLanguage.T("超高", "XHigh");
                case "max": return UiLanguage.T("最高", "Max");
                default: return norm;
            }
        }

        internal static bool SameService(string alias, long started, string observedId, long observedStart)
        {
            return started == observedStart && !string.IsNullOrWhiteSpace(alias) &&
                string.Equals(alias, observedId, StringComparison.Ordinal);
        }

        internal static string DefaultHintText()
        {
            return UiLanguage.T(
                "强度或开关优先；仅设 token 预算可能不生效",
                "Effort or switch wins. A token budget alone may not take effect.");
        }

        internal static void InvalidateEngineCache(string root)
        {
            string prefix = NormalizeRootPrefix(root);
            lock (CacheGate)
            {
                if (prefix == null)
                {
                    EngineCache.Clear();
                    LiveCache.Clear();
                    return;
                }
                var stale = new List<string>();
                foreach (string key in EngineCache.Keys)
                {
                    if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        stale.Add(key);
                }
                for (int i = 0; i < stale.Count; i++) EngineCache.Remove(stale[i]);

                // Engine changes may change supported dialect levels.
                LiveCache.Clear();
            }
        }

        internal static void ResetCachesForTests()
        {
            lock (CacheGate)
            {
                EngineCache.Clear();
                LiveCache.Clear();
            }
        }

        private static string NormalizeRootPrefix(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return null;
            try
            {
                return Path.GetFullPath(root).TrimEnd('\\') + "|";
            }
            catch
            {
                return null;
            }
        }

        private static string FileFingerprint(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "missing";
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return "missing";
                return info.Length.ToString(CultureInfo.InvariantCulture) + ":" +
                    info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
            }
            catch
            {
                return "error";
            }
        }

        private static string ComputeEngineFingerprint(string root)
        {
            string flagsPath = Path.Combine(root, "data", "flags.toml");
            string serverPath = Path.Combine(root, "serve", "server.py");
            string serverMainPath = Path.Combine(root, "serve", "server", "__main__.py");
            string promptPath = Path.Combine(root, "serve", "service_prompt.py");
            return FileFingerprint(flagsPath) + "|" +
                   FileFingerprint(serverPath) + "|" +
                   FileFingerprint(serverMainPath) + "|" +
                   FileFingerprint(promptPath);
        }

        private static string ComputeModelFingerprint(BasaltModelInfo info)
        {
            if (info == null || string.IsNullOrWhiteSpace(info.Path)) return "none";
            return FileFingerprint(info.Path);
        }

        internal static EngineReasoningSupport ProbeEngine(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return new EngineReasoningSupport
                {
                    Supported = false,
                    RuntimeMissing = true,
                    Reason = UiLanguage.T("未设置 Basalt 运行目录", "Basalt runtime directory is not set")
                };
            }

            string fullRoot;
            try { fullRoot = Path.GetFullPath(root).TrimEnd('\\'); }
            catch
            {
                return new EngineReasoningSupport
                {
                    Supported = false,
                    RuntimeMissing = true,
                    Reason = UiLanguage.T("运行目录路径无效", "Runtime directory path is invalid")
                };
            }

            string fingerprint = ComputeEngineFingerprint(fullRoot);
            string cacheKey = fullRoot + "|" + fingerprint;
            lock (CacheGate)
            {
                EngineReasoningSupport cached;
                if (EngineCache.TryGetValue(cacheKey, out cached)) return cached;
            }

            EngineReasoningSupport result = ProbeEngineUncached(fullRoot, fingerprint);
            lock (CacheGate)
            {
                var stale = new List<string>();
                string prefix = fullRoot + "|";
                foreach (string key in EngineCache.Keys)
                {
                    if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        stale.Add(key);
                }
                for (int i = 0; i < stale.Count; i++) EngineCache.Remove(stale[i]);
                EngineCache[cacheKey] = result;
            }
            return result;
        }

        private static EngineReasoningSupport ProbeEngineUncached(string fullRoot, string fingerprint)
        {
            var unsupported = new EngineReasoningSupport
            {
                Supported = false,
                Fingerprint = fingerprint,
                Reason = UiLanguage.T(
                    "当前引擎暂不支持默认思考强度",
                    "This engine build does not support default reasoning effort")
            };

            if (!Directory.Exists(fullRoot))
            {
                return new EngineReasoningSupport
                {
                    Supported = false,
                    RuntimeMissing = true,
                    Fingerprint = fingerprint,
                    Reason = UiLanguage.T(
                        "Basalt 运行目录不存在，请在配置向导检查目录",
                        "Basalt runtime directory does not exist")
                };
            }

            string serverPath = Path.Combine(fullRoot, "serve", "server.py");
            string serverMainPath = Path.Combine(fullRoot, "serve", "server", "__main__.py");
            string activeServerPath = File.Exists(serverPath)
                ? serverPath
                : (File.Exists(serverMainPath) ? serverMainPath : null);
            if (activeServerPath == null)
            {
                return new EngineReasoningSupport
                {
                    Supported = false,
                    RuntimeMissing = true,
                    Fingerprint = fingerprint,
                    Reason = UiLanguage.T(
                        "运行环境不完整，缺少 serve/server.py",
                        "Runtime incomplete: serve/server.py is missing")
                };
            }

            string serverText;
            try { serverText = File.ReadAllText(activeServerPath); }
            catch
            {
                return new EngineReasoningSupport
                {
                    Supported = false,
                    RuntimeMissing = true,
                    Fingerprint = fingerprint,
                    Reason = UiLanguage.T(
                        "无法读取运行目录中的服务文件",
                        "Could not read server files in runtime directory")
                };
            }

            bool serverReadsEffort =
                serverText.IndexOf("reasoning_effort", StringComparison.Ordinal) >= 0 ||
                serverText.IndexOf("reasoning-effort", StringComparison.Ordinal) >= 0;
            if (!serverReadsEffort)
            {
                return unsupported;
            }

            // Primary check: data/flags.toml [server] section (Basalt v0.10+).
            string flagsPath = Path.Combine(fullRoot, "data", "flags.toml");
            if (File.Exists(flagsPath))
            {
                string flagsText;
                try { flagsText = File.ReadAllText(flagsPath); }
                catch { return unsupported; }

                string serverSection = ExtractTomlSection(flagsText, "server");
                if (serverSection != null)
                {
                    Match match = FlagsChoicesRegex.Match(serverSection);
                    if (match.Success)
                    {
                        var found = new List<string>();
                        foreach (Match item in QuotedItemRegex.Matches(match.Groups["items"].Value))
                        {
                            string raw = item.Groups[1].Success ? item.Groups[1].Value : item.Groups[2].Value;
                            string norm = NormalizeValue(raw);
                            if (!string.IsNullOrEmpty(norm) && !found.Contains(norm))
                                found.Add(norm);
                        }
                        string[] ordered = OrderCanonical(found);
                        if (ordered.Length > 0)
                        {
                            string scope = "entry";
                            Match scopeMatch = FlagsScopeRegex.Match(serverSection);
                            if (scopeMatch.Success) scope = scopeMatch.Groups["scope"].Value.Trim();
                            return new EngineReasoningSupport
                            {
                                Supported = true,
                                Choices = ordered,
                                Scope = scope,
                                Fingerprint = fingerprint
                            };
                        }
                    }
                    // flags.toml exists and defines [server] without reasoning-effort.
                    return unsupported;
                }
            }

            // Fallback check for older or custom layouts lacking data/flags.toml:
            // require an explicit parser/config definition in serve/server.py or serve/config.py.
            string configPath = Path.Combine(fullRoot, "serve", "config.py");
            string configText = "";
            if (File.Exists(configPath))
            {
                try { configText = File.ReadAllText(configPath); }
                catch { configText = ""; }
            }
            bool explicitDefinition =
                serverText.IndexOf("--reasoning-effort", StringComparison.Ordinal) >= 0 ||
                configText.IndexOf("reasoning-effort", StringComparison.Ordinal) >= 0 ||
                configText.IndexOf("--reasoning-effort", StringComparison.Ordinal) >= 0;
            if (!explicitDefinition)
            {
                return unsupported;
            }

            return new EngineReasoningSupport
            {
                Supported = true,
                Choices = (string[])CanonicalLevels.Clone(),
                Scope = "entry",
                Fingerprint = fingerprint
            };
        }

        private static string ExtractTomlSection(string toml, string sectionName)
        {
            if (string.IsNullOrEmpty(toml)) return null;
            string header = "[" + sectionName + "]";
            string[] lines = toml.Split('\n');
            var sb = new StringBuilder();
            bool inside = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.StartsWith("[", StringComparison.Ordinal) &&
                    trimmed.EndsWith("]", StringComparison.Ordinal))
                {
                    if (inside) break;
                    if (string.Equals(trimmed, header, StringComparison.Ordinal))
                    {
                        inside = true;
                        continue;
                    }
                }
                if (inside) sb.AppendLine(lines[i].TrimEnd('\r'));
            }
            return inside ? sb.ToString() : null;
        }

        internal static string[] OrderCanonical(IEnumerable<string> levels)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (levels != null)
            {
                foreach (string raw in levels)
                {
                    string norm = NormalizeValue(raw);
                    if (!string.IsNullOrEmpty(norm)) seen.Add(norm);
                }
            }
            var ordered = new List<string>();
            for (int i = 0; i < CanonicalLevels.Length; i++)
            {
                if (seen.Contains(CanonicalLevels[i]))
                    ordered.Add(CanonicalLevels[i]);
            }
            return ordered.ToArray();
        }

        private static string[] IntersectCanonical(string[] a, string[] b)
        {
            if (a == null || b == null || a.Length == 0 || b.Length == 0)
                return new string[0];
            var setB = new HashSet<string>(b, StringComparer.Ordinal);
            var list = new List<string>();
            for (int i = 0; i < CanonicalLevels.Length; i++)
            {
                string lvl = CanonicalLevels[i];
                if (setB.Contains(lvl) && Array.IndexOf(a, lvl) >= 0)
                    list.Add(lvl);
            }
            return list.ToArray();
        }

        internal static string ModelScopeKey(string root, BasaltModelInfo info, string alias)
        {
            string rootPath = "";
            try
            {
                rootPath = string.IsNullOrWhiteSpace(root)
                    ? "" : Path.GetFullPath(root).TrimEnd('\\');
            }
            catch { }
            string modelPath = "";
            try
            {
                modelPath = info != null && !string.IsNullOrWhiteSpace(info.Path)
                    ? Path.GetFullPath(info.Path) : "";
            }
            catch { }
            string effectiveAlias = (alias ?? "").Trim();
            if (effectiveAlias.Length == 0 && modelPath.Length > 0)
            {
                effectiveAlias = Path.GetFileNameWithoutExtension(modelPath);
            }
            // Deliberately excludes context index (shared across all 8 contexts)
            // and excludes engine hash (engine upgrade/downgrade preserves the
            // user's saved choice and re-validates it).
            string raw = rootPath.ToLowerInvariant() + "|" +
                         modelPath.ToLowerInvariant() + "|" +
                         effectiveAlias.ToLowerInvariant();
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        internal static string ReadSavedPreference(string root, BasaltModelInfo info, string alias)
        {
            if (info == null || string.IsNullOrWhiteSpace(info.Path)) return "";
            string key = PrefKeyPrefix + ModelScopeKey(root, info, alias);
            try
            {
                string raw = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, key);
                string norm = NormalizeValue(raw);
                return norm ?? "";
            }
            catch
            {
                return "";
            }
        }

        internal static bool SavePreference(string root, BasaltModelInfo info, string alias, string value)
        {
            if (info == null || string.IsNullOrWhiteSpace(info.Path)) return false;
            string norm = NormalizeValue(value);
            if (norm == null) return false;
            string key = PrefKeyPrefix + ModelScopeKey(root, info, alias);
            try
            {
                return LauncherStorage.UpdateValues(LauncherStorage.PrefsWritePath, new[]
                {
                    new KeyValuePair<string, string>(key, norm)
                });
            }
            catch
            {
                return false;
            }
        }

        internal static void RecordLiveObservation(string root, BasaltModelInfo info, string alias,
            IList<string> supportedEfforts, string defaultEffort)
        {
            if (string.IsNullOrWhiteSpace(root) || info == null || !info.Valid || supportedEfforts == null)
                return;
            string[] ordered = OrderCanonical(supportedEfforts);
            if (ordered.Length == 0) return;
            EngineReasoningSupport engine = ProbeEngine(root);
            string scope = ModelScopeKey(root, info, alias);
            string normDefault = NormalizeValue(defaultEffort) ?? "";
            lock (CacheGate)
            {
                LiveCache[scope] = new LiveObservation
                {
                    ModelFingerprint = ComputeModelFingerprint(info),
                    EngineFingerprint = engine.Fingerprint,
                    SupportedEfforts = ordered,
                    DefaultEffort = normDefault
                };
            }
        }

        internal static ReasoningCapabilities ResolveCapabilities(string root, BasaltModelInfo info, string alias)
        {
            EngineReasoningSupport engine = ProbeEngine(root);
            if (!engine.Supported || engine.Choices.Length == 0)
            {
                return new ReasoningCapabilities
                {
                    EngineSupported = false,
                    RuntimeMissing = engine.RuntimeMissing,
                    ModelConfirmed = false,
                    CanSelect = false,
                    AllowedLevels = new string[0],
                    UnavailableReason = engine.Reason.Length > 0
                        ? engine.Reason
                        : UiLanguage.T("当前引擎暂不支持默认思考强度",
                            "This engine build does not support default reasoning effort"),
                    Hint = DefaultHintText()
                };
            }

            if (info == null || !info.Valid)
            {
                return new ReasoningCapabilities
                {
                    EngineSupported = true,
                    ModelConfirmed = false,
                    CanSelect = false,
                    AllowedLevels = new string[0],
                    UnavailableReason = UiLanguage.T("请先选择模型", "Select a model first"),
                    Hint = DefaultHintText()
                };
            }

            // Priority 1: authoritative live /v1/models observation matching current files.
            string scope = ModelScopeKey(root, info, alias);
            string modelFp = ComputeModelFingerprint(info);
            LiveObservation live = null;
            lock (CacheGate)
            {
                LiveObservation found;
                if (LiveCache.TryGetValue(scope, out found) &&
                    string.Equals(found.ModelFingerprint, modelFp, StringComparison.Ordinal) &&
                    string.Equals(found.EngineFingerprint, engine.Fingerprint, StringComparison.Ordinal))
                {
                    live = found;
                }
            }
            if (live != null)
            {
                string[] intersected = IntersectCanonical(live.SupportedEfforts, engine.Choices);
                return new ReasoningCapabilities
                {
                    EngineSupported = true,
                    ModelConfirmed = true,
                    FromLiveServer = true,
                    CanSelect = intersected.Length > 0,
                    AllowedLevels = intersected,
                    ServerDefault = live.DefaultEffort,
                    UnavailableReason = intersected.Length > 0
                        ? ""
                        : UiLanguage.T("当前模型不支持思考强度选择",
                            "This model does not support reasoning effort selection"),
                    Hint = DefaultHintText()
                };
            }

            // Priority 2: verified Basalt v0.10/v0.11 serve/models/*.py dialect matrix.
            string[] staticLevels;
            string staticDefault;
            bool confirmed = TryGetStaticDialectMatrix(info, out staticLevels, out staticDefault);
            if (!confirmed)
            {
                return new ReasoningCapabilities
                {
                    EngineSupported = true,
                    ModelConfirmed = false,
                    CanSelect = false,
                    AllowedLevels = new string[0],
                    UnavailableReason = UiLanguage.T(
                        "尚未确认该模型的思考强度支持，启动服务后自动检测",
                        "Reasoning effort support for this model is unverified until the service starts"),
                    Hint = DefaultHintText()
                };
            }

            string[] allowed = IntersectCanonical(staticLevels, engine.Choices);
            return new ReasoningCapabilities
            {
                EngineSupported = true,
                ModelConfirmed = true,
                FromLiveServer = false,
                CanSelect = allowed.Length > 0,
                AllowedLevels = allowed,
                ServerDefault = staticDefault,
                UnavailableReason = allowed.Length > 0
                    ? ""
                    : UiLanguage.T("当前引擎与模型没有共同支持的思考强度",
                        "No reasoning effort levels are supported by both engine and model"),
                Hint = DefaultHintText()
            };
        }

        // Verified against Basalt v0.10.0 / v0.11.0 serve/models/*.py and service_prompt.py:
        // mistral5 and museglimmer set none_effort=True (no thinking-off level),
        // gemma4 sets supports_reasoning_effort=False (thinking switch only: none),
        // qwen4 separates low/high/xhigh (medium maps to high, max maps to xhigh).
        private static bool TryGetStaticDialectMatrix(BasaltModelInfo info,
            out string[] levels, out string defaultLevel)
        {
            levels = new string[0];
            defaultLevel = "";
            if (info == null) return false;
            string arch = (info.Architecture ?? "").Trim().ToLowerInvariant();
            switch (arch)
            {
                case "qwen4exp":
                    if (BasaltModelInspector.IsFlashNext(info))
                    {
                        levels = new[] { "none", "low", "medium", "xhigh" };
                        defaultLevel = "xhigh";
                    }
                    else
                    {
                        levels = new[] { "none", "low", "high", "xhigh" };
                        defaultLevel = "high";
                    }
                    return true;
                case "deepseek41":
                    levels = new[] { "none", "low", "high", "max" };
                    defaultLevel = "high";
                    return true;
                case "ernie55":
                    levels = new[] { "none", "low", "medium", "high" };
                    defaultLevel = "high";
                    return true;
                case "mistral5":
                    // none_effort = True: thinking off renders as "low".
                    levels = new[] { "low", "high", "max" };
                    defaultLevel = "high";
                    return true;
                case "museglimmer":
                    // none_effort = True: thinking off renders as "low".
                    levels = new[] { "low", "medium", "high", "xhigh" };
                    defaultLevel = "xhigh";
                    return true;
                case "glm5next":
                    levels = new[] { "none", "low", "high", "max" };
                    defaultLevel = "max";
                    return true;
                case "hy4flash":
                    levels = new[] { "none", "high", "max" };
                    defaultLevel = "high";
                    return true;
                case "inkling2":
                    levels = new[] { "low", "medium", "high", "max" };
                    defaultLevel = "high";
                    return true;
                case "gemma4":
                    // supports_reasoning_effort = False: only thinking-off switch.
                    levels = new[] { "none" };
                    defaultLevel = "";
                    return true;
                case "qwen35":
                case "qwen35moe":
                    // Conservative until live /v1/models reports Jinja template levels.
                    levels = new[] { "none" };
                    defaultLevel = "";
                    return true;
                default:
                    return false;
            }
        }

        internal static void InspectPresetKeys(Dictionary<string, object> selected,
            Dictionary<string, object> engine, out string manualEffort, out long manualBudget)
        {
            manualEffort = "";
            manualBudget = 0;

            string rawEffort = ReadStringKey(selected, "reasoning-effort");
            if (rawEffort.Length == 0) rawEffort = ReadStringKey(selected, "reasoning_effort");
            if (rawEffort.Length == 0) rawEffort = ReadStringKey(engine, "reasoning-effort");
            if (rawEffort.Length == 0) rawEffort = ReadStringKey(engine, "reasoning_effort");
            manualEffort = rawEffort;

            long budget = ReadLongKey(selected, "reasoning-budget-tokens");
            if (budget <= 0) budget = ReadLongKey(selected, "reasoning_budget_tokens");
            if (budget <= 0) budget = ReadLongKey(engine, "reasoning-budget-tokens");
            if (budget <= 0) budget = ReadLongKey(engine, "reasoning_budget_tokens");
            manualBudget = budget;
        }

        internal static ReasoningLaunchResolution ResolveForLaunch(string root,
            BasaltModelInfo info, string alias, string requestedPreference,
            Dictionary<string, object> selected = null, Dictionary<string, object> engine = null)
        {
            ReasoningCapabilities caps = ResolveCapabilities(root, info, alias);
            string manualEffort;
            long manualBudget;
            InspectPresetKeys(selected, engine, out manualEffort, out manualBudget);

            string norm = NormalizeValue(requestedPreference);
            var res = new ReasoningLaunchResolution
            {
                SavedPreference = norm ?? "",
                ManualPresetEffort = manualEffort,
                ManualBudgetTokens = manualBudget,
                HasManualBudget = manualBudget > 0,
                Capabilities = caps
            };

            // Empty / "沿用原配置": omit override and preserve preset as-is.
            if (string.IsNullOrEmpty(norm))
            {
                return res;
            }

            if (!caps.CanSelect)
            {
                res.FallbackTriggered = true;
                res.FallbackReason = !string.IsNullOrEmpty(caps.UnavailableReason)
                    ? caps.UnavailableReason
                    : UiLanguage.T("当前引擎或模型暂不支持该思考强度，已临时沿用原配置",
                        "Saved reasoning effort is unavailable for this engine/model; falling back to config");
                return res;
            }

            if (!caps.SupportsLevel(norm))
            {
                res.FallbackTriggered = true;
                res.FallbackReason = UiLanguage.T(
                    "已保存的思考强度“" + DisplayLabel(norm) + "”当前不兼容，已临时沿用原配置",
                    "Saved reasoning effort '" + norm + "' is unsupported here; falling back to config");
                return res;
            }

            res.EffectiveOverride = norm;
            if (manualBudget > 0 && string.Equals(norm, "none", StringComparison.Ordinal))
            {
                res.BudgetConflict = true;
                res.ConflictNote = UiLanguage.T(
                    "当前配置含手动思考预算（" + manualBudget.ToString(CultureInfo.InvariantCulture) +
                    " token），已保留原字段；关闭思考优先于预算。",
                    "Config contains manual reasoning-budget-tokens (" +
                    manualBudget.ToString(CultureInfo.InvariantCulture) +
                    "), preserved as-is; thinking off takes precedence.");
            }
            return res;
        }

        internal static ReasoningLaunchResolution ApplyToLaunchDocument(string root,
            Dictionary<string, object> selected, Dictionary<string, object> engine,
            BasaltModelInfo info, string alias, string requestedOverride)
        {
            ReasoningLaunchResolution res = ResolveForLaunch(root, info, alias, requestedOverride, selected, engine);
            if (selected == null || engine == null) return res;
            // Only write when an explicit, validated override is active.
            // Never delete or alter reasoning-budget-tokens or unrelated manual keys.
            if (string.IsNullOrEmpty(res.EffectiveOverride))
            {
                return res;
            }
            engine.Remove("reasoning-effort");
            engine.Remove("reasoning_effort");
            selected.Remove("reasoning_effort");
            selected["reasoning-effort"] = res.EffectiveOverride;
            return res;
        }

        private static string ReadStringKey(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return "";
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return "";
            return Convert.ToString(val, CultureInfo.InvariantCulture).Trim();
        }

        private static long ReadLongKey(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return 0;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return 0;
            long parsed;
            if (long.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture).Trim(),
                    NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                return parsed;
            return 0;
        }
    }
}
