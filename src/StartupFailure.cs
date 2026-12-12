using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace BasaltLauncher
{
    /// <summary>
    /// Turns the tail of launcher_run.log (and the engine log it names) into
    /// one short cause plus concrete advice. Every startup failure ends here,
    /// including the ones the engine exits from without printing a reason, so
    /// the compact card can say what happened instead of "check the log".
    /// </summary>
    internal sealed class StartupFailure
    {
        internal string Model = "";
        internal string Context = "";
        internal string Title = "启动失败";
        internal string Cause = "";
        internal readonly List<string> Advice = new List<string>();
        internal string Detail = "";
        internal string Key = "";
        internal bool TimedOut;
        internal double GpuTotalMib;

        internal string Headline
        {
            get
            {
                string who = string.IsNullOrWhiteSpace(Model) ? "" : " · " + Model;
                return Title + who + "：" + Cause;
            }
        }

        private static readonly Regex KvPool = new Regex(
            @"do not hold one conversation|beside the weights for one conversation",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex NeedMiB = new Regex(
            @"needs\s+(\d[\d,]*)\s*MiB", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex FreeMiB = new Regex(
            @"(\d[\d,]*)\s*MiB\s+are free", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ParenMiB = new Regex(
            @"\((\d[\d,]*)\s*MiB\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PoolMiB = new Regex(
            @"KV pool's\s+(\d[\d,]*)\s*MiB", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex EngineLogPath = new Regex(
            @"\[server\]\s+engine log:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.Multiline);
        private static readonly Regex OutOfMemory = new Regex(
            @"out of memory|OUT_OF_MEMORY|failed to allocate|allocation failed|cuda.*alloc.*fail",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex NoDevice = new Regex(
            @"no CUDA-capable device|no visible device|no devices|CUDA_VISIBLE_DEVICES|device\s+\d+\s+not found|cuda.*not available",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex BadArgument = new Regex(
            @"unknown argument|unrecognized argument|invalid value|invalid argument|unknown option|unrecognized option",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex BadModel = new Regex(
            @"not a basalt|bad magic|checksum|truncated|corrupt|failed to (open|read).*model|model file.*(invalid|missing)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PortBusy = new Regex(
            @"address already in use|only one usage of each socket|bind.*(failed|error)|port.*in use",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex BadPython = new Regex(
            @"no module named|modulenotfounderror|importerror|python.*(not found|cannot|failed)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex CudaRuntime = new Regex(
            @"cuda error|cudaerror|illegal memory access|device-side assert|unspecified launch failure|misaligned address|an illegal instruction was encountered|gpu.*(hang|timeout|fell off the bus)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex BadArchitecture = new Regex(
            @"unknown (model )?architecture|unsupported model (type|architecture)|unrecognized model|unknown model type|arch(itecture)? .*not (known|supported)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex LowSystemMemory = new Regex(
            @"out of system memory|cannot allocate memory|insufficient (system )?memory|memory allocation failed",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex BadContext = new Regex(
            @"(max-context|context).*(exceed|larger than|too (large|long)|above)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Unsupported = new Regex(
            @"unsupported (kv|quant|architecture)|not supported (by|for) this (engine|model)|refuses|engine version",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex DiskFull = new Regex(
            @"no space left|disk full|not enough (disk )?space|磁盘空间不足",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PermissionDenied = new Regex(
            @"permission denied|access is denied|拒绝访问|权限不足",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex MissingFile = new Regex(
            @"no such file or directory|cannot find the (file|path)|系统找不到指定的文件|找不到文件|系统找不到指定的路径|is not recognized as an internal or external",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex DllRuntime = new Regex(
            @"dll.*(was not found|not found|missing)|dll load failed|0xc0000135|3221225781|vcruntime|msvcp",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex CudaMismatch = new Regex(
            @"driver version is insufficient|no kernel image|unsupported (gpu architecture|sm)|sm_\d+.*(not supported|unsupported)|cuda.*not supported",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex VisionFail = new Regex(
            @"(vision|projector).*(fail|error|unsupported|missing|not found)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex SpecFail = new Regex(
            @"(spec|drafter|draft).*(unsupported|not supported|refus|invalid|fail)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ExpertBudget = new Regex(
            @"resident-budget|resident budget|ram floor",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static StartupFailure FromLog(string root, string model, string context,
            bool timedOut, int exitCode, long fromOffset = 0)
        {
            var failure = new StartupFailure
            {
                Model = model ?? "",
                Context = context ?? "",
                TimedOut = timedOut
            };
            string logPath = string.IsNullOrWhiteSpace(root)
                ? ""
                : Path.Combine(root, "launcher_run.log");
            string tail = ReadTail(logPath, fromOffset, 256 * 1024, Encoding.Default);
            string enginePath = "";
            Match engineMatch = LastMatch(EngineLogPath, tail);
            if (engineMatch.Success)
            {
                enginePath = engineMatch.Groups[1].Value.Trim();
            }
            string engineTail = enginePath.Length > 0
                ? ReadTail(enginePath, 0, 48 * 1024, Encoding.UTF8)
                : "";
            string all = tail + "\n" + engineTail;
            failure.GpuTotalMib = LargestGpuTotalMib();
            failure.Classify(all, timedOut, exitCode);
            failure.Detail = failure.BuildDetail(logPath, enginePath, tail, engineTail, exitCode);
            failure.Key = failure.Cause.Length > 0
                ? failure.Cause.Substring(0, Math.Min(40, failure.Cause.Length))
                : "startup";
            return failure;
        }

        internal static StartupFailure FromException(string model, string context, Exception error)
        {
            var failure = new StartupFailure
            {
                Model = model ?? "",
                Context = context ?? ""
            };
            string message = error == null ? "" : (error.Message ?? "");
            failure.Cause = message.Length > 0 ? message : "启动时发生未知错误。";
            string lower = message.ToLowerInvariant();
            if (message.IndexOf("占用", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("port", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("in use", StringComparison.Ordinal) >= 0)
            {
                failure.Cause = UiLanguage.T(
                    "端口被占用，服务无法开始监听。",
                    "The port is in use, so the service cannot listen.");
                failure.Advice.Add(UiLanguage.T("换一个端口后重试", "Try another port"));
                failure.Advice.Add(UiLanguage.T("关闭占用该端口的程序",
                    "Close the app that holds the port"));
            }
            else if (message.IndexOf("Python", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                failure.Cause = UiLanguage.T(
                    "运行环境不完整，找不到可用的 Python。",
                    "The runtime is incomplete: no usable Python.");
                failure.Advice.Add(UiLanguage.T("配置向导 → 在线修复",
                    "Setup wizard → repair online"));
            }
            else if (message.IndexOf("权限", StringComparison.Ordinal) >= 0 ||
                     lower.IndexOf("denied", StringComparison.Ordinal) >= 0)
            {
                failure.Advice.Add(UiLanguage.T("把 Basalt 放到当前用户可写的目录",
                    "Put Basalt in a folder the current user can write"));
                failure.Advice.Add(UiLanguage.T("检查杀毒软件或系统权限是否拦截",
                    "Check antivirus or system permissions"));
            }
            else if (message.IndexOf("上下文", StringComparison.Ordinal) >= 0 ||
                     message.IndexOf("档位", StringComparison.Ordinal) >= 0 ||
                     message.IndexOf("YaRN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     lower.IndexOf("context", StringComparison.Ordinal) >= 0)
            {
                failure.Advice.Add(UiLanguage.T("把上下文档位降一档后重试",
                    "Lower the context preset and retry"));
                failure.Advice.Add(UiLanguage.T("确认引擎已更新到支持该档位的版本",
                    "Make sure the engine supports this preset"));
            }
            else if (message.IndexOf("显卡", StringComparison.Ordinal) >= 0 ||
                     lower.IndexOf("gpu", StringComparison.Ordinal) >= 0 ||
                     lower.IndexOf("cuda", StringComparison.Ordinal) >= 0)
            {
                failure.Advice.Add(UiLanguage.T("打开“多卡配置”确认显卡已选中",
                    "Open the multi-GPU settings and select the card"));
                failure.Advice.Add(UiLanguage.T("更新显卡驱动后重试",
                    "Update the GPU driver and retry"));
            }
            else if (message.IndexOf("basalt.exe", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     message.IndexOf("运行时", StringComparison.Ordinal) >= 0 ||
                     message.IndexOf("引擎", StringComparison.Ordinal) >= 0)
            {
                failure.Advice.Add(UiLanguage.T("配置向导 → 在线修复，补回引擎文件",
                    "Setup wizard → repair online to restore the engine"));
            }
            else if (message.IndexOf("模型", StringComparison.Ordinal) >= 0 ||
                     lower.IndexOf("model", StringComparison.Ordinal) >= 0)
            {
                failure.Advice.Add(UiLanguage.T("重新选择模型文件，或重新下载该模型",
                    "Pick the model again, or download it again"));
            }
            if (failure.Advice.Count == 0)
            {
                failure.Advice.Add(UiLanguage.T("点“查看日志”看完整输出",
                    "Open the log for the full output"));
                failure.Advice.Add(UiLanguage.T("用配置向导的“在线修复”检查运行时",
                    "Check the runtime with the setup wizard"));
            }
            var detail = new StringBuilder();
            detail.AppendLine("时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            if (failure.Model.Length > 0) detail.AppendLine("模型: " + failure.Model);
            if (failure.Context.Length > 0) detail.AppendLine("档位: " + failure.Context);
            detail.AppendLine("原因: " + failure.Cause);
            if (error != null)
            {
                detail.AppendLine("异常: " + error.GetType().Name + ": " + error.Message);
                if (!string.IsNullOrWhiteSpace(error.StackTrace))
                {
                    detail.AppendLine(error.StackTrace);
                }
            }
            failure.Detail = detail.ToString();
            failure.Key = failure.Cause.Substring(0, Math.Min(40, failure.Cause.Length));
            return failure;
        }

        private void Classify(string text, bool timedOut, int exitCode)
        {
            text = text ?? "";
            if (KvPool.IsMatch(text))
            {
                long need = 0;
                long free = -1;
                long pool = -1;
                Match match = LastMatch(NeedMiB, text);
                if (match.Success) need = Number(match.Groups[1].Value);
                if (need <= 0)
                {
                    match = LastMatch(ParenMiB, text);
                    if (match.Success) need = Number(match.Groups[1].Value);
                }
                match = LastMatch(FreeMiB, text);
                if (match.Success) free = Number(match.Groups[1].Value);
                match = LastMatch(PoolMiB, text);
                if (match.Success) pool = Number(match.Groups[1].Value);

                string context = string.IsNullOrWhiteSpace(Context) ? "当前" : Context;
                string totalNote = GpuTotalMib > 0
                    ? "（显卡总 " + Gigabytes((long)GpuTotalMib) + "）"
                    : "";
                if (need > 0 && free >= 0)
                {
                    if (free <= 0)
                    {
                        Cause = UiLanguage.T(
                            context + " 上下文需要的 KV 缓存约 " + Gigabytes(need) +
                                "，加载权重后显卡已无剩余显存" + totalNote + "。",
                            "The " + context + " context needs about " + Gigabytes(need) +
                                " of KV cache; no VRAM is left after the weights.");
                    }
                    else
                    {
                        Cause = UiLanguage.T(
                            context + " 上下文需要的 KV 缓存约 " + Gigabytes(need) +
                                "，加载权重后显卡仅剩 " + Gigabytes(free) + totalNote + "。",
                            "The " + context + " context needs about " + Gigabytes(need) +
                                " of KV cache, only " + Gigabytes(free) + " free after the weights.");
                    }
                }
                else if (need > 0)
                {
                    Cause = UiLanguage.T(
                        context + " 上下文需要的 KV 缓存约 " + Gigabytes(need) +
                            "，超出本卡可用显存。",
                        "The " + context + " context needs about " + Gigabytes(need) +
                            " of KV cache, more than this card can hold.");
                }
                else if (pool == 0)
                {
                    Cause = UiLanguage.T(
                        "显存被权重占满，KV 缓存分不到空间。",
                        "The weights fill the VRAM, leaving no room for the KV cache.");
                }
                else
                {
                    Cause = UiLanguage.T(
                        "上下文太长，KV 缓存放不进显存。",
                        "The context is too long for the KV cache to fit in VRAM.");
                }
                if (context.IndexOf("128", StringComparison.Ordinal) < 0)
                {
                    Advice.Add(UiLanguage.T("把上下文档位降一档（例如 128K）再启动",
                        "Lower the context preset (for example 128K) and start again"));
                }
                else
                {
                    Advice.Add(UiLanguage.T("再降低一档上下文后启动",
                        "Lower the context one more step and start again"));
                }
                Advice.Add(UiLanguage.T("或在“高级 → KV 精度”里改成 fp8（约省一半显存）",
                    "Or set KV precision to fp8 under Advanced (about half the VRAM)"));
                Advice.Add(UiLanguage.T("关闭动态壁纸、浏览器硬件加速等占显存的程序后重试",
                    "Close dynamic wallpapers, GPU-accelerated browsers and retry"));
                return;
            }

            if (CudaRuntime.IsMatch(text))
            {
                Cause = UiLanguage.T("显卡驱动或引擎在运行时崩溃（CUDA 报错）。",
                    "The GPU driver or engine crashed at run time (CUDA error).");
                Advice.Add(UiLanguage.T("关闭显卡超频/降压工具后重试",
                    "Turn off GPU overclock or undervolt tools and retry"));
                Advice.Add(UiLanguage.T("更新 NVIDIA 驱动（建议用 Studio 版）",
                    "Update the NVIDIA driver (Studio build recommended)"));
                Advice.Add(UiLanguage.T("降低上下文档位或改用 fp8 KV 减轻显存压力",
                    "Lower the context or use fp8 KV to ease VRAM pressure"));
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，重装引擎文件",
                    "Setup wizard → repair online to reinstall the engine"));
                return;
            }

            if (BadArchitecture.IsMatch(text))
            {
                Cause = UiLanguage.T("当前引擎不认识这个模型的架构。",
                    "The current engine does not recognise this model architecture.");
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，把引擎更新到最新版",
                    "Setup wizard → repair online to get the newest engine"));
                Advice.Add(UiLanguage.T("换一个该引擎支持列表里的模型",
                    "Pick a model from the engine's supported list"));
                return;
            }

            if (OutOfMemory.IsMatch(text))
            {
                Cause = UiLanguage.T("显存或内存不足，加载模型时分配失败。",
                    "Not enough VRAM or RAM: allocation failed while loading.");
                Advice.Add(UiLanguage.T("降低上下文档位或改用 fp8 KV",
                    "Lower the context or use fp8 KV"));
                Advice.Add(UiLanguage.T("关闭游戏、浏览器等占用显存的程序",
                    "Close games or browsers that hold VRAM"));
                Advice.Add(UiLanguage.T("确认显卡驱动正常后重试",
                    "Check the GPU driver and retry"));
                return;
            }

            if (NoDevice.IsMatch(text))
            {
                Cause = UiLanguage.T("引擎看不到可用的 NVIDIA 显卡。",
                    "The engine cannot see a usable NVIDIA card.");
                Advice.Add(UiLanguage.T("打开“多卡配置”确认显卡已选中",
                    "Open the multi-GPU settings and select the card"));
                Advice.Add(UiLanguage.T("更新 NVIDIA 驱动",
                    "Update the NVIDIA driver"));
                Advice.Add(UiLanguage.T("检查 CUDA_VISIBLE_DEVICES 是否屏蔽了显卡",
                    "Check whether CUDA_VISIBLE_DEVICES hides the card"));
                return;
            }

            if (DllRuntime.IsMatch(text))
            {
                Cause = UiLanguage.T("缺少运行库 DLL（VC++ 运行库或引擎组件）。",
                    "A runtime DLL is missing (VC++ runtime or engine part).");
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，补回运行库",
                    "Setup wizard → repair online to restore the runtime"));
                Advice.Add(UiLanguage.T("安装最新 VC++ 运行库后重试",
                    "Install the latest VC++ runtime and retry"));
                return;
            }

            if (CudaMismatch.IsMatch(text))
            {
                Cause = UiLanguage.T("显卡驱动或引擎与当前显卡不匹配。",
                    "The GPU driver or engine does not match this card.");
                Advice.Add(UiLanguage.T("更新 NVIDIA 驱动到较新版本",
                    "Update the NVIDIA driver to a recent version"));
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，更新引擎",
                    "Setup wizard → repair online to update the engine"));
                return;
            }

            if (BadArgument.IsMatch(text))
            {
                Cause = UiLanguage.T("引擎不认识当前启动参数，控制台与引擎版本可能不匹配。",
                    "The engine rejects a start flag: console and engine versions may differ.");
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，更新引擎",
                    "Setup wizard → repair online to update the engine"));
                Advice.Add(UiLanguage.T("在“高级”里恢复改动过的参数",
                    "Restore changed options under Advanced"));
                return;
            }

            if (DiskFull.IsMatch(text))
            {
                Cause = UiLanguage.T("磁盘空间不足，缓存或加载文件写不进去。",
                    "The disk is full: the cache or a load file cannot be written.");
                Advice.Add(UiLanguage.T("清理模型所在磁盘的空间",
                    "Free space on the disk that holds the model"));
                Advice.Add(UiLanguage.T("把对话缓存改到空间更大的盘",
                    "Move the conversation cache to a larger disk"));
                return;
            }

            if (PermissionDenied.IsMatch(text))
            {
                Cause = UiLanguage.T("没有权限读取模型或写入缓存目录。",
                    "No permission to read the model or write the cache folder.");
                Advice.Add(UiLanguage.T("把 Basalt 放到当前用户可写的目录",
                    "Put Basalt in a folder the current user can write"));
                Advice.Add(UiLanguage.T("检查杀毒软件是否拦截了模型文件",
                    "Check whether antivirus blocks the model file"));
                return;
            }

            if (BadModel.IsMatch(text))
            {
                Cause = UiLanguage.T("模型文件无法读取或已损坏。",
                    "The model file cannot be read or is damaged.");
                Advice.Add(UiLanguage.T("重新下载或校验这个模型文件",
                    "Download or verify this model file again"));
                Advice.Add(UiLanguage.T("换一个模型启动，确认是否只有它有问题",
                    "Start another model to see whether only this file fails"));
                return;
            }

            if (MissingFile.IsMatch(text))
            {
                Cause = UiLanguage.T("找不到启动需要的文件（模型或引擎组件）。",
                    "A file needed to start is missing (model or engine part).");
                Advice.Add(UiLanguage.T("确认模型文件还在原来的路径",
                    "Check that the model file is still at its path"));
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，补回运行时文件",
                    "Setup wizard → repair online to restore runtime files"));
                return;
            }

            if (PortBusy.IsMatch(text))
            {
                Cause = UiLanguage.T("端口被占用，服务无法开始监听。",
                    "The port is in use, so the service cannot listen.");
                Advice.Add(UiLanguage.T("换一个端口重试",
                    "Try another port"));
                Advice.Add(UiLanguage.T("关闭占用该端口的程序",
                    "Close the app that holds the port"));
                return;
            }

            if (BadPython.IsMatch(text))
            {
                Cause = UiLanguage.T("运行环境不完整（缺少 Python 依赖）。",
                    "The runtime is incomplete (a Python module is missing).");
                Advice.Add(UiLanguage.T("配置向导 → 在线修复",
                    "Setup wizard → repair online"));
                Advice.Add(UiLanguage.T("确认 .basalt-runtime 完整",
                    "Make sure .basalt-runtime is complete"));
                return;
            }

            if (LowSystemMemory.IsMatch(text))
            {
                Cause = UiLanguage.T("系统内存不足。",
                    "The system is out of RAM.");
                Advice.Add(UiLanguage.T("关闭占用内存的程序后重试",
                    "Close memory-heavy apps and retry"));
                Advice.Add(UiLanguage.T("降低 RAM 预留或上下文档位",
                    "Lower the RAM reserve or the context"));
                return;
            }

            if (BadContext.IsMatch(text))
            {
                Cause = UiLanguage.T("上下文超过模型或引擎支持的范围。",
                    "The context is beyond what the model or engine supports.");
                Advice.Add(UiLanguage.T("选择更低的上下文档位",
                    "Choose a lower context preset"));
                return;
            }

            if (VisionFail.IsMatch(text))
            {
                Cause = UiLanguage.T("视觉组件（投影模型）加载失败。",
                    "The vision projector failed to load.");
                Advice.Add(UiLanguage.T("在“高级”里关闭视觉功能后重试",
                    "Turn off vision under Advanced and retry"));
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，更新引擎",
                    "Setup wizard → repair online to update the engine"));
                return;
            }

            if (SpecFail.IsMatch(text))
            {
                Cause = UiLanguage.T("投机解码组件不被当前模型或引擎支持。",
                    "The speculative-decoding draft is not supported here.");
                Advice.Add(UiLanguage.T("在“高级”里关闭投机解码后重试",
                    "Turn off speculative decoding under Advanced and retry"));
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，更新引擎",
                    "Setup wizard → repair online to update the engine"));
                return;
            }

            if (ExpertBudget.IsMatch(text))
            {
                Cause = UiLanguage.T("专家驻留预算或 RAM 预留超出可用内存，被引擎拒绝。",
                    "The expert resident budget or RAM floor exceeds available memory.");
                Advice.Add(UiLanguage.T("在“高级”里降低专家驻留预算",
                    "Lower the expert resident budget under Advanced"));
                Advice.Add(UiLanguage.T("降低 RAM 预留档位后重试",
                    "Lower the RAM reserve preset and retry"));
                return;
            }

            if (Unsupported.IsMatch(text))
            {
                Cause = UiLanguage.T("当前引擎不支持该模型或精度。",
                    "The engine does not support this model or precision.");
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，更新引擎",
                    "Setup wizard → repair online to update the engine"));
                Advice.Add(UiLanguage.T("换回默认的 KV 精度",
                    "Return to the default KV precision"));
                return;
            }

            if (timedOut)
            {
                // Reached either by the 120 s silence check or by the 300 s cap,
                // so the wording must not promise one specific duration.
                Cause = UiLanguage.T("等待服务就绪超时：加载可能卡住、被占用或过慢。",
                    "Timed out waiting for the service: loading may be stuck, busy or too slow.");
                Advice.Add(UiLanguage.T("打开“查看日志”确认停在哪一步",
                    "Open the log to see which step stalls"));
                Advice.Add(UiLanguage.T("降低上下文档位后重试",
                    "Lower the context and retry"));
                Advice.Add(UiLanguage.T("关掉杀毒扫描或动态壁纸后重试",
                    "Turn off antivirus scanning or dynamic wallpapers and retry"));
                return;
            }

            string raw = LastErrorLine(text);
            if (raw.Length > 0)
            {
                Cause = UiLanguage.T("引擎报错：" + Shorten(raw, 160),
                    "Engine error: " + Shorten(raw, 160));
            }
            else
            {
                string codeText = ExitCodeText(exitCode);
                Cause = UiLanguage.T(
                    "引擎启动后立即退出（" + codeText + "），没有留下原因。",
                    "The engine exited at once (" + codeText + ") without a reason.");
                if (exitCode == -1073741819 || exitCode == unchecked((int)0xC0000005))
                {
                    Advice.Add(UiLanguage.T("多为驱动或引擎崩溃：更新驱动并在线修复引擎",
                        "Often a driver/engine crash: update the driver and repair the engine"));
                }
                else if (exitCode == -1073741515 || exitCode == unchecked((int)0xC0000135))
                {
                    Advice.Add(UiLanguage.T("缺少运行库 DLL：配置向导 → 在线修复",
                        "A runtime DLL is missing: setup wizard → repair online"));
                }
            }
            Advice.Add(UiLanguage.T("点“查看日志”看完整输出",
                "Open the log for the full output"));
            Advice.Add(UiLanguage.T("用配置向导的“在线修复”更新运行时",
                "Update the runtime with the setup wizard"));
            Advice.Add(UiLanguage.T("更新显卡驱动后重试",
                "Update the GPU driver and retry"));
        }

        private string BuildDetail(string logPath, string enginePath, string tail,
            string engineTail, int exitCode)
        {
            var detail = new StringBuilder();
            detail.AppendLine("时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            if (Model.Length > 0) detail.AppendLine("模型: " + Model);
            if (Context.Length > 0) detail.AppendLine("档位: " + Context);
            detail.AppendLine("结果: " + (TimedOut
                ? "等待服务就绪超时"
                : "进程退出（退出码 " + exitCode + "）"));
            detail.AppendLine("原因: " + Cause);
            if (Advice.Count > 0)
            {
                detail.AppendLine("建议:");
                for (int i = 0; i < Advice.Count; i++)
                {
                    detail.AppendLine("  · " + Advice[i]);
                }
            }
            if (logPath.Length > 0) detail.AppendLine("运行日志: " + logPath);
            if (enginePath.Length > 0) detail.AppendLine("引擎日志: " + enginePath);
            string[] lines = (tail ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var tailLines = new List<string>();
            for (int i = Math.Max(0, lines.Length - 80); i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd();
                if (line.Length > 0) tailLines.Add(Shorten(line, 400));
            }
            if (tailLines.Count > 0)
            {
                detail.AppendLine("---- 日志末尾 ----");
                for (int i = 0; i < tailLines.Count; i++)
                {
                    detail.AppendLine(tailLines[i]);
                }
            }
            string[] engineLines = (engineTail ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var engineTailLines = new List<string>();
            for (int i = Math.Max(0, engineLines.Length - 40); i < engineLines.Length; i++)
            {
                string line = engineLines[i].TrimEnd();
                if (line.Length > 0) engineTailLines.Add(Shorten(line, 400));
            }
            if (engineTailLines.Count > 0)
            {
                detail.AppendLine("---- 引擎日志末尾 ----");
                for (int i = 0; i < engineTailLines.Count; i++)
                {
                    detail.AppendLine(engineTailLines[i]);
                }
            }
            return detail.ToString();
        }

        private static string LastErrorLine(string text)
        {
            string[] lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;
                string upper = line.ToUpperInvariant();
                if (upper.IndexOf("ERROR", StringComparison.Ordinal) >= 0 ||
                    upper.IndexOf("TRACEBACK", StringComparison.Ordinal) >= 0 ||
                    upper.IndexOf("CRITICAL", StringComparison.Ordinal) >= 0 ||
                    upper.IndexOf("EXCEPTION", StringComparison.Ordinal) >= 0 ||
                    line.IndexOf("错误", StringComparison.Ordinal) >= 0 ||
                    line.IndexOf("异常", StringComparison.Ordinal) >= 0)
                {
                    return line;
                }
            }
            return "";
        }

        /// <summary>
        /// True when the run-log slice written since <paramref name="fromOffset"/>
        /// already shows the launcher/engine giving up ("[server] stopped",
        /// "engine log ... stopped"). The console uses this instead of only the
        /// process handle: when the engine is started through a cmd/python
        /// wrapper the handle can stay alive long after the engine died, which
        /// used to flip the UI back to "stopped" with no notice.
        /// </summary>
        internal static bool LogShowsStopped(string root, long fromOffset)
        {
            string logPath = string.IsNullOrWhiteSpace(root)
                ? ""
                : Path.Combine(root, "launcher_run.log");
            // Match on raw bytes: the log is UTF-8, and decoding a slice that
            // starts mid-character (or through the ANSI default encoding) ate
            // the '[' before "server] stopped", so a dead engine was reported
            // as alive and the UI went quiet.
            byte[] slice = ReadRawTail(logPath, fromOffset, 128 * 1024);
            return ByteIndexOf(slice, "[server] stopped") >= 0;
        }

        private static int ByteIndexOf(byte[] buffer, string ascii)
        {
            if (buffer == null || buffer.Length == 0) return -1;
            byte[] needle = Encoding.ASCII.GetBytes(ascii);
            int last = buffer.Length - needle.Length;
            for (int i = 0; i <= last; i++)
            {
                int j = 0;
                while (j < needle.Length && buffer[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }

        private static byte[] ReadRawTail(string path, long fromOffset, int maxBytes)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return Array.Empty<byte>();
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    long length = stream.Length;
                    long start = (fromOffset > 0 && fromOffset <= length) ? fromOffset : 0;
                    if (length - start > maxBytes) start = length - maxBytes;
                    if (length <= start) return Array.Empty<byte>();
                    stream.Seek(start, SeekOrigin.Begin);
                    var buffer = new byte[length - start];
                    int read = stream.Read(buffer, 0, buffer.Length);
                    if (read <= 0) return Array.Empty<byte>();
                    if (read == buffer.Length) return buffer;
                    var exact = new byte[read];
                    Array.Copy(buffer, exact, read);
                    return exact;
                }
            }
            catch
            {
                return Array.Empty<byte>();
            }
        }

        private static string ReadTail(string path, long fromOffset, int maxBytes, Encoding encoding)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return "";
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    long length = stream.Length;
                    long start;
                    if (fromOffset > 0 && fromOffset <= length)
                    {
                        // Only the lines this attempt wrote; a previous start's
                        // KV error must not be read as this one's reason.
                        start = fromOffset;
                    }
                    else
                    {
                        start = Math.Max(0, length - maxBytes);
                    }
                    if (length - start > maxBytes) start = length - maxBytes;
                    stream.Seek(start, SeekOrigin.Begin);
                    var buffer = new byte[length - start];
                    int read = stream.Read(buffer, 0, buffer.Length);
                    return (encoding ?? Encoding.UTF8).GetString(buffer, 0, read);
                }
            }
            catch
            {
                return "";
            }
        }

        private static Match LastMatch(Regex regex, string text)
        {
            MatchCollection matches = regex.Matches(text ?? "");
            return matches.Count == 0 ? Match.Empty : matches[matches.Count - 1];
        }

        private static long Number(string text)
        {
            long value;
            return long.TryParse((text ?? "").Replace(",", ""), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        private static string Gigabytes(long mib)
        {
            return (mib / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        }

        private static string Shorten(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Length <= max ? text : text.Substring(0, max - 1) + "…";
        }

        private static double LargestGpuTotalMib()
        {
            try
            {
                double best = 0;
                foreach (GpuReading card in GpuInfo.Read())
                {
                    if (card.MemoryTotalMib > best) best = card.MemoryTotalMib;
                }
                return best;
            }
            catch
            {
                return 0;
            }
        }

        internal static string ExitCodeText(int code)
        {
            uint unsigned = unchecked((uint)code);
            switch (unsigned)
            {
                case 0xC0000005: return "退出码 0xC0000005 · 内存访问冲突";
                case 0xC0000409: return "退出码 0xC0000409 · 栈缓冲区溢出";
                case 0xC0000135: return "退出码 0xC0000135 · 缺少运行库 DLL";
                case 0xC0000142: return "退出码 0xC0000142 · 组件初始化失败";
                case 0xC0000374: return "退出码 0xC0000374 · 堆损坏";
                default: return "退出码 " + code;
            }
        }
    }
}
