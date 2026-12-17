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
        internal string ExitStatus = "";
        internal readonly List<string> Advice = new List<string>();
        internal string Detail = "";
        internal string Key = "";
        internal string Category = "";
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
            @"no CUDA-capable device|no visible device|no devices|CUDA_VISIBLE_DEVICES.*(?:invalid|no devices|not visible)|device\s+\d+\s+not found|cuda.*not available",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex BadArgument = new Regex(
            @"unknown argument|unrecognized argument|invalid value|invalid argument|unknown option|unrecognized option",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex BadModel = new Regex(
            @"not a basalt|bad magic|checksum (?:failed|mismatch)|\btruncated\b(?![=:]false)|\bcorrupt(?:ed)?\b|failed to (open|read).*model|model file.*(invalid|missing)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PortBusy = new Regex(
            @"address already in use|only one usage of each socket|bind.*(failed|error)|\bport\b.*in use|端口[^\r\n]*占用|占用[^\r\n]*端口|WSAEADDRINUSE",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex BadPython = new Regex(
            @"no module named|modulenotfounderror|importerror|python.*(not found|cannot|failed)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex CudaRuntime = new Regex(
            @"cuda error(?!\s*[:=]?\s*(?:0\b|no error|success))|cudaerror(?!success)|illegal memory access|device-side assert|unspecified launch failure|misaligned address|an illegal instruction was encountered|\bgpu\b[^\r\n]*\b(hang|hangs|hung|timeout|fell off the bus)\b",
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
            @"unsupported (kv|quant|architecture)|not supported (by|for) this (engine|model)|refuses|incompatible engine version",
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
            @"(resident-budget|resident budget|ram floor).*(exceed|too (large|high)|not enough|refused|cannot fit)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static StartupFailure FromLog(string root, string model, string context,
            bool timedOut, int exitCode, long fromOffset = 0, DateTime? started = null,
            string lastStage = null, TimeSpan? waited = null)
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
            // A busy server can push the engine path out of the bounded tail.
            if (!engineMatch.Success && !string.IsNullOrEmpty(logPath))
                engineMatch = LastMatch(EngineLogPath, ReadTail(logPath, fromOffset, 32768, Encoding.Default, true));
            if (engineMatch.Success)
            {
                enginePath = engineMatch.Groups[1].Value.Trim();
            }
            string engineTail = enginePath.Length > 0
                ? ReadTail(enginePath, 0, 192 * 1024, Encoding.UTF8)
                : "";
            string unscoped = "";
            if (started.HasValue && engineTail.Length > 0)
            {
                string scoped = CurrentEngineLog(engineTail, started.Value);
                if (scoped.Length == 0 && !Regex.IsMatch(engineTail, @"(?m)^\d\d-\d\d \d\d:\d\d:\d\d"))
                    unscoped = ServiceDiagnostics.Bounded(engineTail, 3000);
                engineTail = scoped;
            }
            string all = tail + "\n" + engineTail;
            failure.GpuTotalMib = LargestGpuTotalMib();
            failure.ExitStatus = timedOut ? "Timeout" : exitCode == -1 ? "ExitUnknown" :
                "ServiceExit=" + exitCode + " (0x" + exitCode.ToString("X8") + ")";
            failure.Classify(all, timedOut, exitCode, lastStage, waited);
            failure.Detail = failure.BuildDetail(logPath, enginePath, tail, engineTail, exitCode);
            if (unscoped.Length > 0)
                failure.Detail += "\n引擎输出无时间戳，无法确认所属启动，未用于判断原因：\n" + unscoped;
            failure.Key = failure.Cause.Length > 0
                ? failure.Cause.Substring(0, Math.Min(40, failure.Cause.Length))
                : "startup";
            return failure;
        }

        /// <summary>
        /// Bounded progress snapshot for the active startup attempt: launcher
        /// output written after fromOffset plus the current engine log section.
        /// Used only by StartupWatchdog to recognize real loading advancement.
        /// </summary>
        internal static string ReadAttemptLog(string root, long fromOffset, DateTime? started)
        {
            if (string.IsNullOrWhiteSpace(root)) return "";
            string logPath = Path.Combine(root, "launcher_run.log");
            string launcher = ReadTail(logPath, fromOffset, 64 * 1024, Encoding.Default);
            string enginePath = "";
            Match engineMatch = LastMatch(EngineLogPath, launcher);
            if (!engineMatch.Success)
                engineMatch = LastMatch(EngineLogPath, ReadTail(logPath, fromOffset, 32768, Encoding.Default, true));
            if (engineMatch.Success) enginePath = engineMatch.Groups[1].Value.Trim();
            string engine = enginePath.Length > 0
                ? ReadTail(enginePath, 0, 128 * 1024, Encoding.UTF8)
                : "";
            if (started.HasValue && engine.Length > 0)
            {
                string scoped = CurrentEngineLog(engine, started.Value);
                if (scoped.Length > 0) engine = scoped;
                else if (Regex.IsMatch(engine, @"(?m)^\d\d-\d\d \d\d:\d\d:\d\d"))
                    engine = "";
                else if (engine.Length > 16384)
                    engine = engine.Substring(engine.Length - 16384);
            }
            return launcher + "\n" + engine;
        }

        // engine.log is appended across runs, unlike the offset-scoped launcher output.
        internal static string CurrentEngineLog(string text, DateTime started)
        {
            var result = new StringBuilder();
            bool current = false;
            DateTime cutoff = started.AddTicks(-(started.Ticks % TimeSpan.TicksPerSecond));
            foreach (string line in text.Split('\n'))
            {
                DateTime stamp;
                if (line.Length >= 14 && DateTime.TryParseExact(
                    started.Year + "-" + line.Substring(0, 14), "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out stamp))
                {
                    if (stamp > started.AddMonths(6)) stamp = stamp.AddYears(-1);
                    else if (stamp < started.AddMonths(-6)) stamp = stamp.AddYears(1);
                    current = stamp >= cutoff;
                }
                if (current) result.AppendLine(line.TrimEnd('\r'));
            }
            return result.ToString();
        }

        internal static StartupFailure FromConfigProblem(string model, string context,
            string title, string message)
        {
            string clean = DiagnosticsLog.Redact(message ?? "").Trim();
            var failure = new StartupFailure
            {
                Model = model ?? "",
                Context = context ?? "",
                Title = string.IsNullOrWhiteSpace(title) ? "配置失败" : title.Trim()
            };
            string cause;
            List<string> advice;
            string category;
            if (StartupLogClassifier.TryClassify(clean, failure.Context, out cause, out advice,
                out category))
            {
                failure.Category = category;
                failure.Cause = cause;
                if (advice != null) failure.Advice.AddRange(advice);
            }
            else if (Regex.IsMatch(clean, @"版本|version|不匹配|mismatch", RegexOptions.IgnoreCase) &&
                     Regex.IsMatch(clean, @"配置|config", RegexOptions.IgnoreCase))
            {
                failure.Cause = "配置格式版本不匹配：" + clean;
                failure.Advice.Add("先备份当前预设和配置文件，再用与引擎匹配的 Basalt 控制台或引擎重新生成配置；不要自动清空全部预设。");
                failure.Advice.Add("确认控制台、引擎和配置文件没有混用不同版本；修正后重试，无需重新下载模型。");
            }
            else if (Regex.IsMatch(clean, @"字段|field|\bkey\b|参数|invalid value|out of range", RegexOptions.IgnoreCase))
            {
                failure.Cause = "配置文件字段错误：" + clean;
                failure.Advice.Add("先备份当前预设，在“配置向导”或配置文件中核对该字段并恢复有效值；不要清空全部预设或删除模型。");
                failure.Advice.Add("确认配置版本与控制台、引擎匹配，再重新生成该项配置。");
            }
            else
            {
                failure.Cause = "配置文件不可用：" + (clean.Length > 0 ? clean : "配置检查未通过。");
                failure.Advice.Add("先备份当前预设，再用“配置向导”检查并重新生成配置；不要自动清空全部预设。");
                failure.Advice.Add("确认 Basalt 目录可写且控制台与引擎版本匹配；无需重新下载模型。");
            }
            failure.Detail = "配置问题: " + clean;
            failure.Key = failure.Cause.Substring(0, Math.Min(40, failure.Cause.Length));
            return failure;
        }

        internal static StartupFailure FromException(string model, string context, Exception error)
        {
            var failure = new StartupFailure
            {
                Model = model ?? "",
                Context = context ?? ""
            };
            string message = error == null ? "" : DiagnosticsLog.Redact(error.Message ?? "");
            failure.Cause = message.Length > 0 ? message : "启动时发生未知错误。";
            string lower = message.ToLowerInvariant();
            int output = message.IndexOf("引擎输出：", StringComparison.Ordinal);
            string summary = output > 0 ? message.Substring(0, output) : message;
            if (output > 0) failure.Cause = summary.Trim();
            string classifierCause;
            List<string> classifierAdvice;
            string classifierCategory;
            if (StartupLogClassifier.TryClassify(summary, failure.Context,
                out classifierCause, out classifierAdvice, out classifierCategory))
            {
                failure.Category = classifierCategory;
                failure.Cause = classifierCause;
                if (classifierAdvice != null) failure.Advice.AddRange(classifierAdvice);
            }
            else if (failure.SpecificFailure(summary, 0))
            {
                // Keep the original exception and raw output in the detailed log below.
            }
            else if (KvPool.IsMatch(summary))
            {
                failure.ClassifyKvPool(summary);
            }
            else if (PortBusy.IsMatch(summary))
            {
                failure.Cause = UiLanguage.T(
                    "端口被占用，服务无法开始监听。",
                    "The port is in use, so the service cannot listen.");
                failure.Advice.Add(UiLanguage.T("换一个端口后重试", "Try another port"));
                failure.Advice.Add(UiLanguage.T("关闭占用该端口的程序",
                    "Close the app that holds the port"));
            }
            else if (Regex.IsMatch(message, @"缺少 Python|找不到.*Python|Python.*not found", RegexOptions.IgnoreCase))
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
            else if (summary.Contains("GPU 预检") && failure.ClassifyKnownReason(summary, false, 0))
            {
                // A preflight failure whose actual error reason matched a specific
                // engine/driver/argument/KV diagnosis must not fall back to multi-GPU advice.
            }
            else if (summary.Contains("GPU 预检") || summary.Contains("显卡映射") || summary.Contains("设备序号"))
            {
                failure.Advice.Add(UiLanguage.T("对照日志中的物理卡与 CUDA 序号，核对“多卡配置”中的主卡。",
                    "Compare physical and CUDA device numbers in the log with the selected primary GPU."));
                if (summary.Contains("副卡") || summary.Contains("peer"))
                    failure.Advice.Add(UiLanguage.T("先只启用主卡，确认模型是否支持双卡。", "Test with only the primary GPU and check peer support."));
            }
            else if (message.IndexOf("上下文", StringComparison.Ordinal) >= 0 ||
                     message.IndexOf("档位", StringComparison.Ordinal) >= 0 ||
                     message.IndexOf("YaRN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     lower.IndexOf("context", StringComparison.Ordinal) >= 0)
            {
                if (!failure.Context.StartsWith("128", StringComparison.Ordinal))
                    failure.Advice.Add(UiLanguage.T("把上下文档位降一档后重试", "Lower the context preset and retry"));
                failure.Advice.Add(UiLanguage.T("确认引擎已更新到支持该档位的版本",
                    "Make sure the engine supports this preset"));
            }
            else if (message.IndexOf("显卡", StringComparison.Ordinal) >= 0 ||
                     lower.IndexOf("gpu", StringComparison.Ordinal) >= 0 ||
                     lower.IndexOf("cuda", StringComparison.Ordinal) >= 0)
            {
                failure.Advice.Add(UiLanguage.T("打开“多卡配置”确认显卡已选中",
                    "Open the multi-GPU settings and select the card"));
                failure.Advice.Add(UiLanguage.T("查看预检输出，确认引擎能识别所选设备。", "Check that the engine sees the selected device in the GPU plan."));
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
                failure.Advice.Add(UiLanguage.T("重新选择模型文件，并核对模型是否完整；优先使用同版本完整备份或从原来源补齐缺失分片，避免直接用其它版本文件覆盖。",
                    "Pick the model again and verify its completeness; prefer a complete same-revision backup or restore missing parts from the original source."));
            }
            if (failure.Advice.Count == 0 && error != null)
            {
                failure.AddExceptionTypeAdvice(error);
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
                failure.ExitStatus = error.GetType().Name;
                detail.AppendLine("异常: " + DiagnosticsLog.DescribeExceptionTree(error));
            }
            failure.Detail = detail.ToString();
            failure.Key = failure.Cause.Substring(0, Math.Min(40, failure.Cause.Length));
            return failure;
        }

        private void AddExceptionTypeAdvice(Exception error)
        {
            for (Exception current = error; current != null; current = current.InnerException)
            {
                if (current is UnauthorizedAccessException)
                {
                    Advice.Add(UiLanguage.T("没有目录或文件访问权限，请将 Basalt 放到用户可写目录，或检查安全软件拦截。",
                        "Access denied; place Basalt in a user-writable folder and check antivirus."));
                    return;
                }
                if (current is FileNotFoundException || current is DirectoryNotFoundException)
                {
                    Advice.Add(UiLanguage.T("找不到启动所需的文件或目录，请确认模型及运行时路径未被移动或删除。",
                        "Required file or folder not found; verify model and runtime paths exist."));
                    return;
                }
                var io = current as IOException;
                if (io != null)
                {
                    int hr = io.HResult & 0xFFFF;
                    if (hr == 0x27 || hr == 0x70)
                    {
                        Advice.Add(UiLanguage.T("磁盘空间不足，请清理模型或运行目录所在盘的空间后重试。",
                            "Disk is full; free space on the target drive and retry."));
                        return;
                    }
                    if (hr == 0x20 || hr == 0x21)
                    {
                        Advice.Add(UiLanguage.T("文件正在被其他程序占用，请先关闭占用的进程后重试。",
                            "File is locked by another process; close it and retry."));
                        return;
                    }
                }
                if (current is TimeoutException)
                {
                    Advice.Add(UiLanguage.T("等待响应超时，请打开“查看日志”确认卡在哪一步，并检查系统负载。",
                        "Operation timed out; check the run log to see which step stalled."));
                    return;
                }
                if (current is System.Net.Sockets.SocketException)
                {
                    Advice.Add(UiLanguage.T("端口或本地连接异常，请检查端口占用、本地回环或防火墙设置。",
                        "Socket error; check port conflicts, loopback access, or firewall rules."));
                    return;
                }
                var win32 = current as System.ComponentModel.Win32Exception;
                if (win32 != null)
                {
                    if (win32.NativeErrorCode == 2 || win32.NativeErrorCode == 3)
                        Advice.Add(UiLanguage.T("系统找不到指定的可执行文件，请检查是否被杀毒软件隔离并用配置向导修复。",
                            "Executable not found; check antivirus quarantine or repair via Setup Wizard."));
                    else if (win32.NativeErrorCode == 5)
                        Advice.Add(UiLanguage.T("系统拒绝访问（Win32 5），请检查目录权限或安全软件拦截。",
                            "Access denied (Win32 5); check permissions or antivirus."));
                    else if (win32.NativeErrorCode == 193 || win32.NativeErrorCode == 216)
                        Advice.Add(UiLanguage.T("程序文件与 64 位 Windows 不兼容或已损坏，请通过“在线修复”重新安装。",
                            "Executable is incompatible with 64-bit Windows or corrupted; repair online."));
                    return;
                }
            }
        }

        private bool SpecificFailure(string text, int code)
        {
            if (code == unchecked((int)0xC000012D) ||
                Regex.IsMatch(text, @"paging file is too small|页面文件太小|WinError 1455|commitment limit|0xc000012d", RegexOptions.IgnoreCase))
            {
                Cause = UiLanguage.T("Windows 可提交内存不足，无法继续分配内存。", "Windows reached its memory commit limit.");
                Advice.Add(UiLanguage.T("打开任务管理器 → 性能 → 内存，查看“已提交”的用量与上限。",
                    "Check Committed under Task Manager → Performance → Memory."));
                Advice.Add(UiLanguage.T("关闭高内存程序，检查页面文件是否启用及所在磁盘的剩余空间。",
                    "Close memory-heavy apps and check page file settings and disk space."));
                return true;
            }
            if (Regex.IsMatch(text, @"CUDA(?: error)?[: ]+out of memory|cudaErrorMemoryAllocation|CUDA_ERROR_OUT_OF_MEMORY|out of (?:GPU |video )memory|显存不足", RegexOptions.IgnoreCase))
            {
                Cause = UiLanguage.T("显卡分配显存失败，当前可用显存不足。", "GPU memory allocation failed: not enough free VRAM.");
                Advice.Add(UiLanguage.T("检查所选显卡的可用显存，关闭占用显存的其他推理程序。", "Check free VRAM on the selected GPU and close other inference jobs."));
                if (!Context.StartsWith("128", StringComparison.Ordinal))
                    Advice.Add(UiLanguage.T("降低上下文档位后重试。", "Retry with a smaller context."));
                Advice.Add(UiLanguage.T("在性能调优中检查并发数，先用单并发验证。", "Check concurrency in tuning and test with one request at a time."));
                return true;
            }
            if (code == unchecked((int)0xC000007B) ||
                Regex.IsMatch(text, @"0xc000007b|STATUS_INVALID_IMAGE_FORMAT|not a valid Win32 application", RegexOptions.IgnoreCase))
            {
                Cause = UiLanguage.T("运行库或引擎 DLL 架构不匹配或损坏（0xC000007B）。",
                    "A runtime or engine DLL is corrupted or mismatched (0xC000007B).");
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，重新部署 64 位引擎与 CUDA 运行库。",
                    "Setup wizard → repair online to restore 64-bit engine and CUDA DLLs."));
                string archLabel = RuntimeArchitectureLabel();
                Advice.Add(UiLanguage.T("若仍出现，请安装最新的 Microsoft VC++ " + archLabel + " 运行库。",
                    "If it persists, install the latest Microsoft VC++ " + archLabel + " redistributable."));
                return true;
            }
            if (Regex.IsMatch(text, @"(?:No module named ['""]model_file['""])"))
            {
                Cause = UiLanguage.T("无法导入 Basalt 模型读取模块 model_file。", "Cannot import the Basalt model reader.");
                Advice.Add(UiLanguage.T("检查 tools/model_file.py，完整解压同版本运行包。", "Restore tools/model_file.py from the matching package."));
                return true;
            }
            Match missing = Regex.Match(text, @"No module named ['""]([A-Za-z0-9_.-]+)['""]");
            if (missing.Success)
            {
                string module = missing.Groups[1].Value;
                Cause = UiLanguage.T("Python 无法导入模块 " + module + "。", "Python could not import " + module + ".");
                Advice.Add(module == "serve" || module.StartsWith("serve.", StringComparison.Ordinal)
                    ? UiLanguage.T("检查运行目录下的 serve 文件夹，补齐同版本服务文件。", "Check the serve folder and restore the matching service files.")
                    : UiLanguage.T("在配置向导核对 Python 路径，修复该环境的依赖。", "Check the Python path in setup and repair its dependencies."));
                return true;
            }
            return false;
        }

        private void ClassifyKvPool(string text)
        {
            long need = 0;
            long free = -1;
            long pool = -1;
            Match lastPool = LastMatch(PoolMiB, text);
            if (lastPool.Success)
            {
                int end = text.IndexOf('\n', lastPool.Index);
                string line = text.Substring(lastPool.Index, (end < 0 ? text.Length : end) - lastPool.Index);
                var required = ParenMiB.Match(line);
                if (required.Success) need = Number(required.Groups[1].Value);
            }
            Match match = LastMatch(NeedMiB, text);
            if (need == 0 && match.Success) need = Number(match.Groups[1].Value);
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
            if (pool >= 0 && need > 0)
            {
                Cause = UiLanguage.T(context + " 的 KV 缓存需要 " + need + " MiB，当前池仅 " + pool + " MiB。",
                    context + " requires " + need + " MiB of KV cache, pool size " + pool + " MiB.");
            }
            else if (need > 0 && free >= 0)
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
                Advice.Add(UiLanguage.T("在“性能调优”中适当降低显存预留或并发数后重试",
                    "Lower VRAM reserve or concurrency in tuning and retry"));
            }
            if (Regex.IsMatch(text, @"\bgemma4\b", RegexOptions.IgnoreCase) && !Regex.IsMatch(text, @"\bspec=0\b"))
                Advice.Add(UiLanguage.T("性能调优中可尝试关闭投机解码，减少草稿模型占用",
                    "Try disabling speculative decoding to reduce draft memory."));
            if (!Regex.IsMatch(text, @"kv=fp8|fp8 KV", RegexOptions.IgnoreCase))
                Advice.Add(UiLanguage.T("检查模型支持的 KV 精度，选择占用更小的选项",
                    "Choose a lower-memory KV format supported by the model."));
            Advice.Add(UiLanguage.T("关闭动态壁纸、浏览器硬件加速等占显存的程序后重试",
                "Close dynamic wallpapers, GPU-accelerated browsers and retry"));
        }

        private bool ClassifyKnownReason(string text, bool timedOut, int exitCode,
            string lastStage = null, TimeSpan? waited = null)
        {
            if (CudaRuntime.IsMatch(text) && !OutOfMemory.IsMatch(text) && !CudaMismatch.IsMatch(text) && !NoDevice.IsMatch(text))
            {
                Match evidence = LastMatch(CudaRuntime, text);
                Cause = UiLanguage.T("引擎报告 CUDA 运行错误", "Engine reported a CUDA runtime error") +
                    " · " + evidence.Value;
                Advice.Add(UiLanguage.T("重新启动服务。若只在某个模型出现，恢复该模型的默认调优参数后复测。",
                    "Restart the service. If only one model fails, retest with its default tuning."));
                Advice.Add(UiLanguage.T("若可复现，请导出运行日志，并记录出错时的模型、上下文和操作。",
                    "If reproducible, export the run log and note the model, context and action."));
                return true;
            }

            if (BadArchitecture.IsMatch(text))
            {
                Cause = UiLanguage.T("当前引擎不认识这个模型的架构。",
                    "The current engine does not recognise this model architecture.");
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，把引擎更新到最新版",
                    "Setup wizard → repair online to get the newest engine"));
                Advice.Add(UiLanguage.T("换一个该引擎支持列表里的模型",
                    "Pick a model from the engine's supported list"));
                return true;
            }

            if (OutOfMemory.IsMatch(text))
            {
                Cause = UiLanguage.T("显存或内存不足，加载模型时分配失败。",
                    "Not enough VRAM or RAM: allocation failed while loading.");
                Advice.Add(UiLanguage.T("检查并发数和模型支持的 KV 精度",
                    "Check concurrency and supported KV formats"));
                Advice.Add(UiLanguage.T("关闭游戏、浏览器等占用显存的程序",
                    "Close games or browsers that hold VRAM"));
                Advice.Add(UiLanguage.T("确认显卡驱动正常后重试",
                    "Check the GPU driver and retry"));
                return true;
            }

            if (NoDevice.IsMatch(text))
            {
                Cause = UiLanguage.T("引擎看不到可用的 NVIDIA 显卡。",
                    "The engine cannot see a usable NVIDIA card.");
                Advice.Add(UiLanguage.T("打开“多卡配置”确认显卡已选中",
                    "Open the multi-GPU settings and select the card"));
                Advice.Add(DriverUpdateAdvice());
                Advice.Add(UiLanguage.T("检查 CUDA_VISIBLE_DEVICES 是否屏蔽了显卡",
                    "Check whether CUDA_VISIBLE_DEVICES hides the card"));
                return true;
            }

            if (DllRuntime.IsMatch(text))
            {
                bool cudaDll = Regex.IsMatch(text, @"cublas|cudart|cudnn|curand", RegexOptions.IgnoreCase);
                Cause = cudaDll
                    ? UiLanguage.T("缺少 CUDA 运行库 DLL（如 cuBLAS / cudart）。", "A CUDA runtime DLL is missing (cuBLAS / cudart).")
                    : UiLanguage.T("缺少运行库 DLL（VC++ 运行库或引擎组件）。", "A runtime DLL is missing (VC++ runtime or engine part).");
                Advice.Add(cudaDll
                    ? UiLanguage.T("配置向导 → 在线修复，补回 CUDA 加速组件",
                        "Setup wizard → repair online to restore CUDA runtime DLLs")
                    : UiLanguage.T("配置向导 → 在线修复，补回运行库",
                        "Setup wizard → repair online to restore the runtime"));
                if (!cudaDll)
                    Advice.Add(UiLanguage.T("安装最新 VC++ " + RuntimeArchitectureLabel() + " 运行库后重试",
                        "Install the latest VC++ " + RuntimeArchitectureLabel() + " runtime and retry"));
                return true;
            }

            if (CudaMismatch.IsMatch(text))
            {
                Cause = UiLanguage.T("显卡驱动或引擎与当前显卡不匹配。",
                    "The GPU driver or engine does not match this card.");
                Advice.Add(DriverUpdateAdvice());
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，更新引擎",
                    "Setup wizard → repair online to update the engine"));
                return true;
            }

            if (BadArgument.IsMatch(text))
            {
                Cause = UiLanguage.T("引擎不认识当前启动参数，控制台与引擎版本可能不匹配。",
                    "The engine rejects a start flag: console and engine versions may differ.");
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，更新引擎",
                    "Setup wizard → repair online to update the engine"));
                Advice.Add(UiLanguage.T("在“高级”里恢复改动过的参数",
                    "Restore changed options under Advanced"));
                return true;
            }

            if (DiskFull.IsMatch(text))
            {
                Cause = UiLanguage.T("磁盘空间不足，缓存或加载文件写不进去。",
                    "The disk is full: the cache or a load file cannot be written.");
                Advice.Add(UiLanguage.T("清理模型所在磁盘的空间",
                    "Free space on the disk that holds the model"));
                Advice.Add(UiLanguage.T("把对话缓存改到空间更大的盘",
                    "Move the conversation cache to a larger disk"));
                return true;
            }

            if (PermissionDenied.IsMatch(text))
            {
                Cause = UiLanguage.T("没有权限读取模型或写入缓存目录。",
                    "No permission to read the model or write the cache folder.");
                Advice.Add(UiLanguage.T("把 Basalt 放到当前用户可写的目录",
                    "Put Basalt in a folder the current user can write"));
                Advice.Add(UiLanguage.T("检查杀毒软件是否拦截了模型文件",
                    "Check whether antivirus blocks the model file"));
                return true;
            }

            if (BadModel.IsMatch(text))
            {
                Cause = UiLanguage.T("模型文件无法读取或已损坏。",
                    "The model file cannot be read or is damaged.");
                Advice.Add(UiLanguage.T("优先使用同一模型的完整备份，或从原来源核对文件完整性；分片模型只需补齐缺失或异常分片，不要用其它版本文件替代。",
                    "Prefer a complete same-revision backup or verify/restore the affected part from the original source."));
                Advice.Add(UiLanguage.T("换一个模型启动，确认是否只有它有问题。",
                    "Start another model to see whether only this file fails"));
                return true;
            }

            if (MissingFile.IsMatch(text))
            {
                Cause = UiLanguage.T("找不到启动需要的文件（模型或引擎组件）。",
                    "A file needed to start is missing (model or engine part).");
                Advice.Add(UiLanguage.T("确认模型文件还在原来的路径",
                    "Check that the model file is still at its path"));
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，补回运行时文件",
                    "Setup wizard → repair online to restore runtime files"));
                return true;
            }

            if (PortBusy.IsMatch(text))
            {
                Cause = UiLanguage.T("端口被占用，服务无法开始监听。",
                    "The port is in use, so the service cannot listen.");
                Advice.Add(UiLanguage.T("换一个端口重试",
                    "Try another port"));
                Advice.Add(UiLanguage.T("关闭占用该端口的程序",
                    "Close the app that holds the port"));
                return true;
            }

            if (BadPython.IsMatch(text))
            {
                Cause = UiLanguage.T("运行环境不完整（缺少 Python 依赖）。",
                    "The runtime is incomplete (a Python module is missing).");
                Advice.Add(UiLanguage.T("配置向导 → 在线修复",
                    "Setup wizard → repair online"));
                Advice.Add(UiLanguage.T("确认 .basalt-runtime 完整",
                    "Make sure .basalt-runtime is complete"));
                return true;
            }

            if (LowSystemMemory.IsMatch(text))
            {
                Cause = UiLanguage.T("系统内存不足。",
                    "The system is out of RAM.");
                Advice.Add(UiLanguage.T("关闭占用内存的程序后重试",
                    "Close memory-heavy apps and retry"));
                Advice.Add(UiLanguage.T("降低 RAM 预留或上下文档位",
                    "Lower the RAM reserve or the context"));
                return true;
            }

            if (BadContext.IsMatch(text))
            {
                Cause = UiLanguage.T("上下文超过模型或引擎支持的范围。",
                    "The context is beyond what the model or engine supports.");
                Advice.Add(UiLanguage.T("选择更低的上下文档位",
                    "Choose a lower context preset"));
                return true;
            }

            if (VisionFail.IsMatch(text) && !ComponentFallbackLine(text, "vision"))
            {
                Cause = UiLanguage.T("视觉组件（投影模型）加载失败。",
                    "The vision projector failed to load.");
                Advice.Add(UiLanguage.T("核对视觉组件文件与路径，并确认引擎版本支持该视觉架构。",
                    "Check the vision component file/path and confirm the engine supports it."));
                Advice.Add(UiLanguage.T("仅当该模型支持纯文本启动时，可在“高级”里关闭视觉功能后重试；不要误判为主模型损坏。",
                    "If the model supports text-only startup, turn off vision under Advanced; do not assume the main model is damaged."));
                return true;
            }

            if (SpecFail.IsMatch(text) && !ComponentFallbackLine(text, "draft"))
            {
                Cause = UiLanguage.T("投机解码或草稿组件与当前模型或引擎不兼容或加载失败。",
                    "The speculative-decoding draft failed or is incompatible.");
                Advice.Add(UiLanguage.T("在“高级”里关闭投机解码，或换用与当前模型匹配的草稿模型后重试。",
                    "Turn off speculative decoding under Advanced or use a matching draft model."));
                Advice.Add(UiLanguage.T("这是投机解码组件问题，不表示主模型权重损坏，无需仅因此重新下载主模型。",
                    "This is a draft-component issue, not main-model weight corruption; do not re-download the main model for it."));
                return true;
            }

            if (Unsupported.IsMatch(text))
            {
                Cause = UiLanguage.T("当前引擎不支持该模型或精度。",
                    "The engine does not support this model or precision.");
                Advice.Add(UiLanguage.T("配置向导 → 在线修复，更新引擎",
                    "Setup wizard → repair online to update the engine"));
                Advice.Add(UiLanguage.T("换回默认的 KV 精度",
                    "Return to the default KV precision"));
                return true;
            }

            if (timedOut)
            {
                string duration = waited.HasValue && waited.Value.TotalSeconds >= 1
                    ? ((int)Math.Round(waited.Value.TotalSeconds)).ToString(CultureInfo.InvariantCulture) + " 秒"
                    : "一段时间";
                string stage = string.IsNullOrWhiteSpace(lastStage) ? "未知（未取得加载阶段）" : lastStage.Trim();
                Cause = UiLanguage.T(
                    "等待服务就绪超时：已等待 " + duration + "，最后阶段：" + stage + "。加载可能卡住、被占用或过慢。",
                    "Timed out after " + duration + " waiting for the service. Last stage: " + stage +
                    ". Loading may be stuck, busy or too slow.");
                Advice.Add(UiLanguage.T("查看运行日志中的最后加载阶段，确认是否仍有真实读取或加载进展。",
                    "Check the last loading stage in the log and whether real progress is still occurring."));
                Advice.Add(UiLanguage.T("检查模型所在磁盘读取速度、连接和可用内存；大型模型首次加载请避免同时运行其它重负载程序后重试。",
                    "Check disk speed/connection and available memory; retry large first-time loads without other heavy apps."));
                Advice.Add(UiLanguage.T("若长时间没有任何加载进展，再重启服务或检查磁盘/引擎日志；仍失败可导出日志。",
                    "If no progress appears for a long time, restart or inspect disk/engine logs; export the log if it persists."));
                return true;
            }
            return false;
        }

        private static bool ComponentFallbackLine(string text, string kind)
        {
            Regex word = kind == "vision" ? VisionFail : SpecFail;
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || !word.IsMatch(line)) continue;
                if (Regex.IsMatch(line, @"\b(?:disabled|falling\s+back|fall\s+back|skipping|skipped|warning)\b|已关闭|回退|跳过|警告", RegexOptions.IgnoreCase))
                    continue;
                return false;
            }
            return true;
        }

        private void Classify(string text, bool timedOut, int exitCode,
            string lastStage = null, TimeSpan? waited = null)
        {
            text = text ?? "";
            if (KvPool.IsMatch(text))
            {
                ClassifyKvPool(text);
                return;
            }

            string scopedCause;
            List<string> scopedAdvice;
            string scopedCategory;
            if (StartupLogClassifier.TryClassify(text, Context, out scopedCause,
                out scopedAdvice, out scopedCategory))
            {
                Category = scopedCategory;
                Cause = scopedCause;
                if (scopedAdvice != null) Advice.AddRange(scopedAdvice);
                return;
            }
            if (SpecificFailure(text, exitCode)) return;
            if (ClassifyKnownReason(text, timedOut, exitCode, lastStage, waited)) return;

            Match flags = Regex.Match(text, @"could not check this model's flags \(exit code (-?\d+)\)", RegexOptions.IgnoreCase);
            if (flags.Success)
            {
                Cause = UiLanguage.T("引擎检查模型参数时退出，退出码 " + flags.Groups[1].Value,
                    "Engine exited during the model flag check, code " + flags.Groups[1].Value);
                Advice.Add(UiLanguage.T("检查引擎版本与模型是否兼容", "Check engine and model compatibility"));
                Advice.Add(UiLanguage.T("查看同一时间的引擎日志和 Windows 应用程序事件", "Check the engine log and Windows application events"));
                return;
            }
            string raw = LastErrorLine(text);
            if (raw.Length == 0 && exitCode == -1)
            {
                Cause = UiLanguage.T("服务未能就绪或意外停止，未取得退出码。", "The service stopped without an exit code.");
                Advice.Add(UiLanguage.T("查看运行日志中的最近服务状态和加载输出", "Check the last service state and loader output."));
                return;
            }
            if (raw.Length == 0 && exitCode == 1)
            {
                Cause = UiLanguage.T("服务异常退出，日志未说明原因（退出码 1）。",
                    "Service exited without a specific error (code 1).");
                Advice.Add(UiLanguage.T("检查任务管理器中内存的“已提交”是否接近上限", "Check committed memory against its limit in Task Manager"));
                Advice.Add(UiLanguage.T("查看同一时间的 Windows 应用程序错误记录", "Check Windows application errors at that time"));
                Advice.Add(UiLanguage.T("保留 engine.log 和运行日志以便排查", "Keep engine.log and the launcher log"));
                return;
            }
            if (raw.Length > 0)
            {
                Cause = UiLanguage.T("引擎报错：" + DiagnosticsLog.Redact(raw),
                    "Engine error: " + DiagnosticsLog.Redact(raw));
            }
            else
            {
                string codeText = ExitCodeText(exitCode);
                Cause = UiLanguage.T(
                    "引擎启动后立即退出（" + codeText + "），没有留下原因。",
                    "The engine exited at once (" + codeText + ") without a reason.");
                if (exitCode == -1073741819 || exitCode == unchecked((int)0xC0000005))
                {
                    Advice.Add(UiLanguage.T("发生内存访问冲突，请核对 Windows 应用程序错误中的故障模块。",
                        "Access violation. Check the faulting module in the Windows application error."));
                }
                else if (exitCode == -1073741515 || exitCode == unchecked((int)0xC0000135))
                {
                    Advice.Add(UiLanguage.T("缺少运行库 DLL：配置向导 → 在线修复",
                        "A runtime DLL is missing: setup wizard → repair online"));
                }
                else if (exitCode == unchecked((int)0xC0000142))
                {
                    Advice.Add(UiLanguage.T("DLL 初始化失败：请运行“配置向导 → 在线修复”检查 CUDA/VC++ 组件，并排查杀毒软件拦截。",
                        "DLL initialization failed: run Setup Wizard → repair online and check antivirus."));
                }
                else if (exitCode == unchecked((int)0xC0000409) || exitCode == unchecked((int)0xC0000374))
                {
                    Advice.Add(UiLanguage.T("发生栈或堆内存损坏，请尝试恢复该模型默认调优参数，并更新显卡驱动后复测。",
                        "Stack/heap corruption detected; reset tuning defaults for this model and update GPU drivers."));
                }
            }
            Advice.Add(UiLanguage.T("点“查看日志”看完整输出",
                "Open the log for the full output"));
            Advice.Add(UiLanguage.T("若重复出现，请导出本次操作的日志及复现步骤。", "If it recurs, export the run log and include reproduction steps."));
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
                : exitCode == -1 ? "未取得进程退出码" : "进程退出（退出码 " + exitCode + "）"));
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
            AppendEvidence(detail, "运行日志", tail, 100);
            AppendEvidence(detail, "引擎日志", engineTail, 80);
            return detail.ToString();
        }

        private static readonly Regex Important = new Regex(
            @"error|fail|exception|fatal|critical|traceback|assert|out of memory|denied|错误|失败|异常|崩溃",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static void AppendEvidence(StringBuilder detail, string name, string raw, int count)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                detail.AppendLine(name + "：未取得本次输出");
                return;
            }
            string[] lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int start = Math.Max(0, lines.Length - count);
            var errors = new StringBuilder();
            for (int i = 0; i < start; i++)
            {
                if (Important.IsMatch(lines[i])) errors.AppendLine(lines[i]);
            }
            if (errors.Length > 0)
            {
                detail.AppendLine("---- " + name + "较早的异常线索 ----");
                detail.AppendLine(ServiceDiagnostics.Bounded(errors.ToString(), 6000));
            }
            detail.AppendLine("---- " + name + "末尾（读取范围内 " + lines.Length + " 行，截取最后 " +
                (lines.Length - start) + " 行）----");
            detail.AppendLine(ServiceDiagnostics.Bounded(string.Join("\n", lines, start, lines.Length - start), 24000));
        }

        private static string LastErrorLine(string text)
        {
            string[] lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;
                // The server repeats the last progress message as an error on abrupt exit.
                if (Regex.IsMatch(line, @"^\[server\] error: (the SSD is kept awake while rows are read|experts via mmap \(|slots: slot \d+ on CUDA\d+ is the solo session)", RegexOptions.IgnoreCase)) continue;
                string upper = Regex.Replace(line.ToUpperInvariant(), @"\bNO ERRORS?\b", "");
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

        private static string ReadTail(string path, long fromOffset, int maxBytes, Encoding encoding, bool first = false)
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
                    if (first)
                    {
                        if (fromOffset > length) return "";
                        start = fromOffset;
                        length = Math.Min(length, start + maxBytes);
                    }
                    if (length - start > maxBytes) start = length - maxBytes;
                    stream.Seek(start, SeekOrigin.Begin);
                    var buffer = new byte[length - start];
                    int read = stream.Read(buffer, 0, buffer.Length);
                    if (encoding == Encoding.Default)
                    {
                        try { return new UTF8Encoding(false, true).GetString(buffer, 0, read); }
                        catch (DecoderFallbackException) { }
                    }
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

        private static string DriverUpdateAdvice()
        {
            return WindowsArchitecture.CurrentOs == WindowsArchitectureKind.Arm64
                ? UiLanguage.T(
                    "更新 NVIDIA 驱动到 R616 分支或更新版本（RTX Spark / CUDA 13.5）",
                    "Update the NVIDIA driver to R616 or newer (RTX Spark / CUDA 13.5)")
                : UiLanguage.T("更新 NVIDIA 驱动到较新版本",
                    "Update the NVIDIA driver to a recent version");
        }

        private static string RuntimeArchitectureLabel()
        {
            WindowsArchitectureKind os = WindowsArchitecture.CurrentOs;
            if (os == WindowsArchitectureKind.Arm64) return "ARM64";
            if (os == WindowsArchitectureKind.X64) return "x64";
            return "x64/ARM64";
        }

        internal static string ExitCodeText(int code)
        {
            uint unsigned = unchecked((uint)code);
            switch (unsigned)
            {
                case 0xC0000005: return "退出码 0xC0000005 · 内存访问冲突";
                case 0xC000007B: return "退出码 0xC000007B · DLL 架构不匹配或损坏";
                case 0xC0000409: return "退出码 0xC0000409 · 栈缓冲区溢出";
                case 0xC0000135: return "退出码 0xC0000135 · 缺少运行库 DLL";
                case 0xC0000142: return "退出码 0xC0000142 · 组件初始化失败";
                case 0xC0000374: return "退出码 0xC0000374 · 堆损坏";
                default: return "退出码 " + code;
            }
        }
    }
}
