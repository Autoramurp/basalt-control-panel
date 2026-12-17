using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace BasaltLauncher
{
    /// <summary>
    /// Line-scoped diagnosis rules for model/config/component problems. Rules
    /// match one physical log line (or an explicit multi-field version sentence)
    /// so a component name mentioned in a capability dump cannot hijack the real
    /// error cause. Generic MissingFile/BadArgument rules run only afterwards.
    /// </summary>
    internal static class StartupLogClassifier
    {
        private static readonly Regex ConfigVersionFoundReads = new Regex(
            @"this is a v(?<found>\d+)\s+config[^\r\n]*?(?:reads|expects|supports)\s+v(?<reads>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ConfigVersionReadsFound = new Regex(
            @"this (?:Basalt|engine) reads v(?<reads>\d+)\s+config[^\r\n]*?(?:found|got|is)\s+v(?<found>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ConfigVersionRequires = new Regex(
            @"(?:Basalt|engine)\s+requires\s+v(?<requires>\d+)\s+config",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ConfigVersionUnsupported = new Regex(
            @"unsupported\s+config(?:uration)?\s+version\s+v?(?<found>\d+)[^\r\n]*?(?:expected|requires|supported)\s+v?(?<reads>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex ConfigFieldError = new Regex(
            @"(?:unknown|unrecognized|invalid|missing|unsupported|bad)\s+(?:config(?:uration)?\s+)?(?:field|key)|"
            + @"(?:field|key)\s+['""]?[A-Za-z0-9_.\-]+['""]?[^\r\n]*(?:is\s+)?(?:invalid|missing|unknown|unrecognized|unsupported|out of range|expected)|"
            + @"(?:配置|config(?:uration)?)[^\r\n]{0,40}(?:字段|配置项|field|key|value)[^\r\n]*(?:无效|错误|缺失|不支持|未知|越界|invalid|missing|unknown|unrecognized|unsupported|out of range)|"
            + @"(?:配置|config(?:uration)?)[^\r\n]{0,40}(?:invalid|missing|unknown|unrecognized|unsupported)[^\r\n]{0,40}(?:字段|配置项|field|key|value)|"
            + @"(?:字段|配置项)\s*['""]?[A-Za-z0-9_.\-]+['""]?[^\r\n]*(?:无效|错误|缺失|不支持|未知|越界)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ConfigFieldName = new Regex(
            @"(?:field|key|字段|配置项)\s*[:=]?\s*['""]?([A-Za-z0-9_.\-]+)['""]?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ConfigFieldNameAfterVerb = new Regex(
            @"(?:unknown|unrecognized|invalid|missing|unsupported|bad)\s+(?:config(?:uration)?\s+)?(?:field|key|配置项|字段)\s*[:=]?\s*['""]?([A-Za-z0-9_.\-]+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex UnknownArgument = new Regex(
            @"unknown\s+(?:argument|option|parameter|flag)|unrecognized\s+(?:argument|option|parameter|flag)|"
            + @"unexpected\s+(?:argument|option|parameter|flag)|invalid\s+option|"
            + @"unknown\s+command[- ]line|不认识的参数|未知参数|无效参数",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ArgumentName = new Regex(
            @"(--[A-Za-z0-9][A-Za-z0-9_.\-]*)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex VisionWord = new Regex(
            @"\b(?:vision|projector|mmproj|visual\s+(?:encoder|component|projector)|multimodal\s+projector|clip\s+projector)\b|视觉|投影",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex DraftWord = new Regex(
            @"\b(?:spec|speculative|drafter|draft|suffix[- ]?draft)\b|投机解码|草稿",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ComponentFallback = new Regex(
            @"\b(?:disabled|disabling|turned\s+off|falling\s+back|fall\s+back|skipping|skipped|warning)\b|已关闭|回退|跳过|警告",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex FailureWord = new Regex(
            @"\b(?:fail(?:ed|ure)?|error|invalid|refused|refuses|cannot|unable)\b|失败|错误|无法加载|加载出错",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex MissingWord = new Regex(
            @"\b(?:missing|not\s+found|no\s+such\s+file|cannot\s+find|unable\s+to\s+find|absent)\b|缺少|找不到|不存在",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex MemoryWord = new Regex(
            @"out\s+of\s+memory|failed\s+to\s+allocate|allocation\s+failed|cudaErrorMemoryAllocation|CUDA_ERROR_OUT_OF_MEMORY|\bOOM\b|显存不足|内存不足|显存分配失败|内存分配失败",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex UnsupportedWord = new Regex(
            @"\b(?:unsupported|not\s+supported|incompatible|does\s+not\s+support|unknown\s+(?:model\s+)?architecture)\b|不支持|不兼容",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex CacheWord = new Regex(
            @"\b(?:cache|cached|caching)\b|缓存",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex CacheCorrupt = new Regex(
            @"\b(?:corrupt(?:ed)?|damaged|invalid|checksum\s+(?:mismatch|failed|error)|failed\s+to\s+(?:read|open|parse|load|decode)|unable\s+to\s+(?:read|open|parse|load|decode))\b|损坏|校验失败|格式错误|无法读取",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex TokenizerWord = new Regex(
            @"\btokenizer\b|分词器",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ModelFileName = new Regex(
            @"([A-Za-z0-9_.\-]+\.basalt)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex PartWord = new Regex(
            @"\b(?:part|shard)\b|分片",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PartMissing = new Regex(
            @"(?:missing|not\s+found|no\s+such\s+file|cannot\s+find|absent|缺少|找不到)[^\r\n]{0,80}(?:part|shard|分片)|"
            + @"(?:part|shard|分片)[^\r\n]{0,80}(?:missing|not\s+found|no\s+such\s+file|cannot\s+find|absent|缺少|找不到)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PartTruncated = new Regex(
            @"(?:truncated|too\s+short|incomplete|长度不符|截断|不完整)[^\r\n]{0,80}(?:part|shard|分片)|"
            + @"(?:part|shard|分片)[^\r\n]{0,80}(?:truncated|too\s+short|incomplete|长度不符|截断|不完整)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PartMismatch = new Regex(
            @"(?:part|shard|分片)[^\r\n]{0,100}(?:mismatch|does\s+not\s+match|不一致|不匹配)|"
            + @"pack_id[^\r\n]{0,80}(?:mismatch|不一致|不匹配)|"
            + @"(?:mismatch|不一致|不匹配)[^\r\n]{0,80}(?:part|shard|分片)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex ExpertBudget = new Regex(
            @"(resident-budget|resident budget|ram floor).*(exceed|too (large|high)|not enough|refused|cannot fit)|"
            + @"(专家驻留预算|RAM 预留).*(超出|不足|拒绝|过大)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex RamAllocation = new Regex(
            @"out\s+of\s+system\s+memory|cannot\s+allocate\s+memory|insufficient\s+(?:system\s+)?memory|"
            + @"(?:failed\s+to\s+allocate|allocation\s+failed|out\s+of\s+memory)[^\r\n]{0,40}(?:ram|host\s+memory|system\s+memory)|"
            + @"(?:ram|host\s+memory|system\s+memory)[^\r\n]{0,40}(?:out\s+of\s+memory|failed\s+to\s+allocate|allocation\s+failed)|"
            + @"memory\s+allocation\s+failed|系统内存不足|内存分配失败|RAM\s*分配失败|主机内存不足",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex ReadIoFailure = new Regex(
            @"input/output\s+error|\bi/o\s+error\b|\bio\s+error\b|\bread\s+error\b|error\s+reading|"
            + @"failed\s+to\s+read|could\s+not\s+read|unable\s+to\s+read|读取模型失败|读取失败|磁盘读取.*失败",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static bool TryClassify(string text, string context, out string cause,
            out List<string> advice)
        {
            string category;
            return TryClassify(text, context, out cause, out advice, out category);
        }

        internal static bool TryClassify(string text, string context, out string cause,
            out List<string> advice, out string category)
        {
            cause = "";
            category = "";
            advice = new List<string>();
            string[] lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            string cfgFound = "", cfgReads = "", cfgRequires = "";
            bool configVersion = false;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                Match m = ConfigVersionFoundReads.Match(line);
                if (!m.Success) m = ConfigVersionReadsFound.Match(line);
                if (!m.Success) m = ConfigVersionUnsupported.Match(line);
                if (m.Success)
                {
                    string found = m.Groups["found"].Value;
                    string reads = m.Groups["reads"].Value;
                    cfgFound = found;
                    cfgReads = reads;
                    if (found.Length > 0 && reads.Length > 0 && found != reads)
                        configVersion = true;
                }
                Match req = ConfigVersionRequires.Match(line);
                if (req.Success)
                {
                    cfgRequires = req.Groups["requires"].Value;
                    if (cfgFound.Length == 0 && cfgReads.Length == 0)
                        configVersion = true;
                }
            }
            if (configVersion && cfgFound.Length > 0 && cfgReads.Length > 0 &&
                cfgFound == cfgReads && cfgRequires.Length > 0 && cfgRequires == cfgFound)
                configVersion = false;
            if (configVersion)
            {
                category = "config-version";
                string detail;
                if (cfgFound.Length > 0 && cfgReads.Length > 0)
                    detail = "当前配置格式为 v" + cfgFound + "，引擎支持 v" + cfgReads;
                else if (cfgReads.Length > 0)
                    detail = "引擎支持 v" + cfgReads + " 配置";
                else if (cfgRequires.Length > 0)
                    detail = "Basalt 需要 v" + cfgRequires + " 配置";
                else
                    detail = "配置格式版本与引擎不匹配";
                if (cfgRequires.Length > 0 && cfgRequires != cfgReads)
                    detail += "，Basalt 需要 v" + cfgRequires + " 配置";
                cause = UiLanguage.T("配置格式版本不匹配：" + detail + "。",
                    "Config format version mismatch: " + detail + ".");
                advice.Add(UiLanguage.T("先备份当前预设和配置文件，再使用与引擎匹配的 Basalt 控制台或引擎重新生成配置；不要自动清空全部预设。",
                    "Back up the presets and config first, then regenerate with a console/engine that matches the config version; do not wipe presets."));
                advice.Add(UiLanguage.T("确认控制台、引擎和配置文件没有混用不同版本；修正配置版本后重试，无需重新下载模型。",
                    "Make sure console, engine and config come from matching versions; no model re-download is needed."));
                return true;
            }

            // Config field errors (with the field name when the log exposes it).
            string fieldMatchLine = "";
            string fieldName = "";
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (!ConfigFieldError.IsMatch(line)) continue;
                // A line about an unknown CLI flag is a parameter error, not a config field error.
                if (UnknownArgument.IsMatch(line) && !Regex.IsMatch(line, @"config|配置", RegexOptions.IgnoreCase)) continue;
                fieldMatchLine = line;
                Match name = ConfigFieldNameAfterVerb.Match(line);
                if (!name.Success) name = ConfigFieldName.Match(line);
                if (name.Success)
                {
                    string candidate = name.Groups[1].Value;
                    if (!Regex.IsMatch(candidate, @"^(?:invalid|missing|unknown|value|is|in|expected)$", RegexOptions.IgnoreCase))
                        fieldName = candidate;
                }
            }
            if (fieldMatchLine.Length > 0)
            {
                category = "config-field";
                cause = fieldName.Length > 0
                    ? UiLanguage.T("配置文件字段错误：字段 \"" + fieldName + "\" 的值无效、缺失或不受支持。",
                        "Configuration field error: field \"" + fieldName + "\" is invalid, missing or unsupported.")
                    : UiLanguage.T("配置文件字段错误：存在无效、缺失或不受支持的配置字段。",
                        "Configuration field error: a config field is invalid, missing or unsupported.");
                advice.Add(UiLanguage.T("先备份当前预设，在“配置向导”或配置文件中核对该字段并恢复有效值；不要清空全部预设或删除模型。",
                    "Back up presets, then correct that field in the setup wizard/config; do not clear all presets or delete the model."));
                advice.Add(UiLanguage.T("确认配置版本与控制台、引擎匹配；只有字段值确实损坏时才重新生成该项配置。",
                    "Make sure config version matches the console/engine; only regenerate this config if its values are truly damaged."));
                return true;
            }

            // Unknown command-line arguments must stay distinct from config field values.
            string argLine = "";
            string argName = "";
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (!UnknownArgument.IsMatch(line)) continue;
                // Do not let "unknown field" fall into argument handling.
                if (Regex.IsMatch(line, @"\b(?:field|key|config(?:uration)?\s+field)\b|字段|配置项", RegexOptions.IgnoreCase) &&
                    !Regex.IsMatch(line, @"--[A-Za-z0-9]|argument|option|parameter|flag|参数", RegexOptions.IgnoreCase))
                    continue;
                argLine = line;
                Match m = ArgumentName.Match(line);
                if (m.Success) argName = m.Groups[1].Value;
            }
            if (argLine.Length > 0)
            {
                category = "unknown-argument";
                cause = argName.Length > 0
                    ? UiLanguage.T("引擎不认识启动参数 \"" + argName + "\"，控制台与引擎版本可能不匹配。",
                        "The engine rejects start flag \"" + argName + "\": console and engine may not match.")
                    : UiLanguage.T("引擎不认识当前启动参数，控制台与引擎版本可能不匹配。",
                        "The engine rejects a start flag: console and engine versions may differ.");
                advice.Add(UiLanguage.T("配置向导 → 在线修复，更新引擎到与控制台匹配的版本。",
                    "Setup wizard → repair online to update the engine to match the console."));
                advice.Add(UiLanguage.T("在“高级”里恢复改动过的启动参数；这是参数不兼容，不是模型文件损坏。",
                    "Restore changed start flags under Advanced; this is not model file corruption."));
                return true;
            }

            // Component errors: only match the same physical line/scope, never a
            // capability dump elsewhere in the log.
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || !VisionWord.IsMatch(line)) continue;
                if (ComponentFallback.IsMatch(line)) continue;
                if (MissingWord.IsMatch(line))
                {
                    category = "vision-missing";
                    cause = UiLanguage.T("视觉组件（投影模型）文件缺失，无法加载。",
                        "The vision component (projector) file is missing and cannot load.");
                    advice.Add(UiLanguage.T("核对视觉组件（mmproj/vision projector）文件路径，补齐同版本视觉组件后重试。",
                        "Check the vision component (mmproj/vision projector) path and restore the matching version."));
                    advice.Add(UiLanguage.T("仅当该模型支持纯文本启动时，可在“高级”里关闭视觉功能后临时使用；不要删除或重新下载主模型文件。",
                        "If this model supports text-only startup, turn off vision under Advanced; do not delete or re-download the main model."));
                    return true;
                }
                if (MemoryWord.IsMatch(line))
                {
                    category = "vision-oom";
                    bool vram = Regex.IsMatch(line, @"vram|gpu|显存|cuda", RegexOptions.IgnoreCase);
                    cause = vram
                        ? UiLanguage.T("加载视觉组件时显存分配失败（视觉组件内存不足）。",
                            "VRAM allocation failed while loading the vision component.")
                        : UiLanguage.T("加载视觉组件时内存分配失败（视觉组件内存不足）。",
                            "Memory allocation failed while loading the vision component.");
                    advice.Add(UiLanguage.T("降低视觉分辨率/并发或上下文档位释放显存、内存后重试。",
                        "Lower vision resolution/concurrency or context size to free VRAM/RAM and retry."));
                    advice.Add(UiLanguage.T("仅当该模型支持纯文本启动时，可在“高级”里关闭视觉功能后重试；这不是主模型权重损坏。",
                        "If the model supports text-only startup, turn off vision under Advanced; this does not mean the main weights are damaged."));
                    return true;
                }
                if (UnsupportedWord.IsMatch(line))
                {
                    category = "vision-unsupported";
                    cause = UiLanguage.T("当前引擎不支持该模型的视觉组件或视觉架构。",
                        "The current engine does not support this model's vision component or architecture.");
                    advice.Add(UiLanguage.T("配置向导 → 在线修复，更新到支持该视觉组件的引擎。",
                        "Setup wizard → repair online to update to an engine that supports this vision component."));
                    advice.Add(UiLanguage.T("仅当该模型支持纯文本启动时，可在“高级”里关闭视觉功能后重试；无需仅因此重新下载主模型。",
                        "If the model supports text-only startup, turn off vision under Advanced; no need to re-download the main model."));
                    return true;
                }
                if (FailureWord.IsMatch(line))
                {
                    category = "vision-failed";
                    cause = UiLanguage.T("视觉组件（投影模型）加载失败。",
                        "The vision projector failed to load.");
                    advice.Add(UiLanguage.T("核对视觉组件文件与路径，并确认引擎版本支持该视觉架构。",
                        "Check the vision component file/path and confirm the engine supports it."));
                    advice.Add(UiLanguage.T("仅当该模型支持纯文本启动时，可在“高级”里关闭视觉功能后重试；不要误判为主模型损坏。",
                        "If the model supports text-only startup, turn off vision under Advanced; do not assume the main model is damaged."));
                    return true;
                }
            }
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || !DraftWord.IsMatch(line)) continue;
                if (ComponentFallback.IsMatch(line)) continue;
                bool unsupported = UnsupportedWord.IsMatch(line) ||
                    Regex.IsMatch(line, @"\b(?:refused|refuses|mismatch)\b|拒绝|不匹配", RegexOptions.IgnoreCase);
                bool failed = FailureWord.IsMatch(line) || MissingWord.IsMatch(line);
                if (!unsupported && !failed) continue;
                if (unsupported)
                {
                    category = "draft-incompatible";
                    cause = UiLanguage.T("投机解码或草稿组件与当前模型或引擎不兼容。",
                        "The speculative-decoding draft is incompatible with this model or engine.");
                    advice.Add(UiLanguage.T("在“高级”里关闭投机解码，或换用与当前模型匹配的草稿模型；更新引擎后重试。",
                        "Turn off speculative decoding under Advanced or use a matching draft model; update the engine."));
                }
                else
                {
                    category = "draft-failed";
                    cause = UiLanguage.T("投机解码或草稿组件加载失败。",
                        "The speculative-decoding draft failed to load.");
                    advice.Add(UiLanguage.T("在“高级”里关闭投机解码后重试；若保留投机解码，请核对草稿文件路径和版本。",
                        "Turn off speculative decoding under Advanced; if kept, check the draft file path and version."));
                }
                advice.Add(UiLanguage.T("这是投机解码组件问题，不表示主模型权重损坏，无需仅因此重新下载主模型。",
                    "This is a draft-component issue, not main-model weight corruption; do not re-download the main model for it."));
                return true;
            }

            // Corrupted cache must not be reported as model-weight/part corruption.
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || !CacheWord.IsMatch(line) || !CacheCorrupt.IsMatch(line)) continue;
                if (Regex.IsMatch(line, @"\bweights?\b|权重", RegexOptions.IgnoreCase)) continue;
                category = "cache-corrupt";
                cause = UiLanguage.T("缓存文件损坏或与当前配置不一致。",
                    "A cache file is corrupted or does not match the current configuration.");
                advice.Add(UiLanguage.T("在缓存设置中重建或清理该模型的对话缓存后重试；不要手动删除模型文件。",
                    "Rebuild or clear this model's conversation cache in settings; do not delete model files."));
                advice.Add(UiLanguage.T("确认缓存所在磁盘空间充足且未被其它程序占用；缓存可由服务重新生成。",
                    "Check free space on the cache disk and that it is not locked; the cache can be regenerated."));
                return true;
            }

            // Tokenizer missing.
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || !TokenizerWord.IsMatch(line)) continue;
                if (!MissingWord.IsMatch(line) && !Regex.IsMatch(line, @"\b(?:invalid|corrupt(?:ed)?|failed\s+to\s+load|cannot\s+load)\b|无法加载", RegexOptions.IgnoreCase)) continue;
                category = "tokenizer-missing";
                cause = UiLanguage.T("模型缺少分词器（tokenizer）数据，无法加载。",
                    "The model is missing tokenizer data and cannot load.");
                advice.Add(UiLanguage.T("从原来源取得包含 tokenizer 段的完整模型包；自行转换或导出的模型请重新导出并保留 tokenizer 数据。",
                    "Get a complete model package containing the tokenizer section; re-export custom models with tokenizer data."));
                advice.Add(UiLanguage.T("无需更换显卡或重新下载其它模型。",
                    "No GPU change or re-download of other models is needed."));
                return true;
            }

            // Missing / truncated / mismatched model parts, preserving the file name.
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || !PartWord.IsMatch(line)) continue;
                string file = "";
                Match fm = ModelFileName.Match(line);
                if (fm.Success) file = fm.Groups[1].Value;
                if (PartMissing.IsMatch(line))
                {
                    category = "part-missing";
                    cause = file.Length > 0
                        ? UiLanguage.T("模型分片不完整，缺少分片：" + file + "。",
                            "The model is missing part: " + file + ".")
                        : UiLanguage.T("模型分片不完整，缺少模型分片文件。",
                            "The model is missing a shard file.");
                    advice.Add(UiLanguage.T("从原来源取得同一版本模型的缺失分片，放到主文件同一目录后再启动。",
                        "Get the missing part of the same model revision and place it beside the main file."));
                    advice.Add(UiLanguage.T("保留已完整的主文件，无需重新下载整个模型；不要混用其它模型或版本的分片。",
                        "Keep the complete main file; no full re-download is needed; do not mix parts from another revision."));
                    return true;
                }
                if (PartTruncated.IsMatch(line))
                {
                    category = "part-truncated";
                    cause = file.Length > 0
                        ? UiLanguage.T("模型分片被截断或不完整：" + file + "。",
                            "Model part is truncated or incomplete: " + file + ".")
                        : UiLanguage.T("模型分片被截断或不完整。",
                            "A model part is truncated or incomplete.");
                    advice.Add(UiLanguage.T("从原来源重新取得该分片，确认下载或复制完整后再启动；其它完整分片可保留。",
                        "Get that part again from the original source and verify it is complete; keep other complete parts."));
                    return true;
                }
                if (PartMismatch.IsMatch(line))
                {
                    category = "part-mismatch";
                    cause = file.Length > 0
                        ? UiLanguage.T("模型分片与主分片不匹配：" + file + "。",
                            "Model part does not match the main file: " + file + ".")
                        : UiLanguage.T("模型分片与主分片不匹配。",
                            "A model part does not match the main file.");
                    advice.Add(UiLanguage.T("确认所有分片属于同一个模型和同一版本，只替换不一致的分片。",
                        "Make sure every part belongs to the same model revision; replace only the inconsistent part."));
                    advice.Add(UiLanguage.T("不要混用不同版本模型的分片，也不要因此丢弃完整的主文件。",
                        "Do not mix parts from different revisions or discard a valid main file."));
                    return true;
                }
            }

            // Expert resident budget rejection is distinct from generic RAM/VRAM OOM.
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || !ExpertBudget.IsMatch(line)) continue;
                category = "expert-budget";
                cause = UiLanguage.T("专家驻留预算或 RAM 预留超出可用内存，被引擎拒绝。",
                    "The expert resident budget or RAM floor exceeds available memory.");
                advice.Add(UiLanguage.T("在“高级”里降低专家驻留预算。",
                    "Lower the expert resident budget under Advanced."));
                advice.Add(UiLanguage.T("降低 RAM 预留档位或上下文档位后重试；这不是显卡显存不足。",
                    "Lower the RAM reserve or context preset and retry; this is not a VRAM shortage."));
                return true;
            }
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || !RamAllocation.IsMatch(line)) continue;
                if (Regex.IsMatch(line, @"vram|cuda|gpu|显存", RegexOptions.IgnoreCase) &&
                    !Regex.IsMatch(line, @"\bram\b|system\s+memory|host\s+memory|内存|memory", RegexOptions.IgnoreCase)) continue;
                category = "ram-allocation";
                cause = UiLanguage.T("系统内存（RAM）分配失败，可用内存不足。",
                    "RAM allocation failed: not enough system memory.");
                advice.Add(UiLanguage.T("关闭占用内存的程序，降低 RAM 预留、并发数或上下文档位后重试。",
                    "Close memory-heavy apps and lower the RAM reserve, concurrency or context size."));
                advice.Add(UiLanguage.T("检查页面文件和系统盘剩余空间；这与专家驻留预算被拒绝或显卡显存不足不同。",
                    "Check the page file and system drive free space; this differs from expert budget rejection or VRAM shortage."));
                return true;
            }

            // Read I/O errors should not be swallowed by generic missing/corrupt model rules.
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || !ReadIoFailure.IsMatch(line)) continue;
                if (Regex.IsMatch(line, @"no\s+space|disk\s+full|permission\s+denied|access\s+is\s+denied|no\s+such\s+file|not\s+found|不匹配|mismatch", RegexOptions.IgnoreCase)) continue;
                category = "read-io";
                bool model = Regex.IsMatch(line, @"model|模型|\.basalt", RegexOptions.IgnoreCase);
                cause = model
                    ? UiLanguage.T("读取模型文件时发生 I/O 错误（磁盘、连接或文件被占用）。",
                        "I/O error while reading the model file (disk, connection or file lock).")
                    : UiLanguage.T("读取文件时发生 I/O 错误（磁盘、连接或文件被占用）。",
                        "I/O error while reading a file (disk, connection or file lock).");
                advice.Add(UiLanguage.T("检查模型所在磁盘/U 盘连接、健康状态以及是否被其它程序占用，然后重试。",
                    "Check the model drive/U-disk connection, health and file locks, then retry."));
                advice.Add(UiLanguage.T("先确认文件是否可正常读取和完整，不要因一次 I/O 错误直接删除或重新下载模型。",
                    "Verify the file is readable and intact before deleting or re-downloading anything."));
                return true;
            }
            return false;
        }
    }
}