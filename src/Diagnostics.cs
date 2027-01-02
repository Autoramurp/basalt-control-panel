using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal static class DiagnosticsArea
    {
        internal const string Startup = "startup";
        internal const string Config = "config";
        internal const string Environment = "env.install";
        internal const string Download = "download";
        internal const string Update = "update";
        internal const string Model = "model";
        internal const string Service = "service";
        internal const string Ui = "ui";
    }

    internal sealed class DiagnosticsEntry
    {
        internal DateTime TimeUtc = DateTime.UtcNow;
        internal string Level = "INFO";
        internal string Area = "";
        internal string Operation = "";
        internal string Stage = "";
        internal string Source = "";
        internal string Code = "";
        internal string Message = "";
        internal string Detail = "";
        internal string OperationId = "";
        internal string Stack = "";
        internal int Repeat;
        internal int Sequence;
    }

    /// <summary>
    /// One writable diagnostics log for the whole console. It records
    /// startup/config failures, environment installation, downloads, engine
    /// operations and service start/stop, so a popup and the log entry that
    /// explains it can be matched by time or operation id.
    ///
    /// Secrets are filtered before anything reaches the disk. Repeating
    /// background errors are collapsed into one entry with a count, and the
    /// file is rotated by size so a long-running console cannot fill the disk.
    /// </summary>
    internal static class DiagnosticsLog
    {
        private const int MaxFileBytes = 2 * 1024 * 1024;
        private const int KeepFiles = 5;
        private const int RecentLineLimit = 600;
        private const int RepeatWindowSeconds = 120;

        private static readonly object Gate = new object();
        private static readonly List<string> RecentLines = new List<string>();
        private static readonly Dictionary<string, RepeatState> Repeats =
            new Dictionary<string, RepeatState>(StringComparer.Ordinal);

        private static string directory;
        private static string filePath;
        private static string currentDay;
        private static string lastCleanupDay;
        private static bool usingFallback;
        private static string sessionId;
        private static string lastOperationId = "";
        private static DiagnosticsEntry pendingRepeat;
        private static DateTime pendingRepeatFirstUtc;
        private static DateTime pendingRepeatLastUtc;
        private static int pendingRepeatCount;
        private static string pendingRepeatSignature;
        private static bool fallbackNoted;

        internal static string SessionId
        {
            get
            {
                if (string.IsNullOrEmpty(sessionId))
                {
                    sessionId = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) +
                        "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
                }
                return sessionId;
            }
        }

        internal static string LastOperationId
        {
            get { return lastOperationId; }
        }

        internal static bool UsingFallbackDirectory
        {
            get { return usingFallback; }
        }

        internal static string LauncherLogPath(string root)
        {
            return string.IsNullOrWhiteSpace(root)
                ? null
                : Path.Combine(root, "launcher_run.log");
        }

        /// <summary>
        /// %LOCALAPPDATA%\Basalt\logs, so the first start and a failed first
        /// install can be recorded before any Basalt folder is configured.
        /// One file is used per local date (diagnostics-yyyy-MM-dd.log); a
        /// full day is rotated into numbered backups instead of mixing days
        /// in one file. Falls back to %TEMP%\Basalt\logs when the profile is
        /// not writable.
        /// </summary>
        internal static string DirectoryPath
        {
            get
            {
                lock (Gate)
                {
                    EnsurePaths();
                    return directory;
                }
            }
        }

        internal static string FilePath
        {
            get
            {
                lock (Gate)
                {
                    EnsurePaths();
                    return filePath;
                }
            }
        }

        internal static string BeginOperation(string area, string operation, string detail)
        {
            string id = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) +
                "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
            lastOperationId = id;
            var entry = new DiagnosticsEntry
            {
                Level = "INFO",
                Area = area,
                Operation = operation,
                Stage = "开始",
                Message = "操作开始",
                Detail = detail,
                OperationId = id
            };
            Write(entry);
            return id;
        }

        internal static void Info(string area, string operation, string stage, string message)
        {
            Write(new DiagnosticsEntry
            {
                Level = "INFO",
                Area = area,
                Operation = operation,
                Stage = stage,
                Message = message,
                OperationId = lastOperationId
            });
        }

        internal static void Warn(string area, string operation, string stage, string message,
            string detail)
        {
            Write(new DiagnosticsEntry
            {
                Level = "WARN",
                Area = area,
                Operation = operation,
                Stage = stage,
                Message = message,
                Detail = detail,
                OperationId = lastOperationId
            });
        }

        internal static void Error(string area, string operation, string stage, string message,
            Exception error)
        {
            Error(area, operation, stage, message, error, null, null, null, lastOperationId);
        }

        /// <summary>
        /// A failure with no exception of its own, such as an engine that
        /// exited after printing its reason. The detail carries the raw tail
        /// so the run-log window can show what the engine said.
        /// </summary>
        internal static void Error(string area, string operation, string stage, string message,
            string detail)
        {
            Write(new DiagnosticsEntry
            {
                Level = "ERROR",
                Area = area,
                Operation = operation,
                Stage = stage,
                Message = message,
                Detail = detail,
                OperationId = lastOperationId
            });
        }

        internal static void Error(string area, string operation, string stage, string message,
            Exception error, string source, string code, string detail, string operationId)
        {
            Write(new DiagnosticsEntry
            {
                Level = "ERROR",
                Area = area,
                Operation = operation,
                Stage = stage,
                Source = source,
                Code = code,
                Message = message,
                Detail = detail,
                Stack = DescribeExceptionTree(error),
                OperationId = string.IsNullOrWhiteSpace(operationId)
                    ? lastOperationId
                    : operationId
            });
        }

        internal static void Record(DiagnosticsEntry entry)
        {
            if (entry != null) Write(entry);
        }

        internal static void EndOperation(string operationId, bool ok, string summary)
        {
            Write(new DiagnosticsEntry
            {
                Level = ok ? "INFO" : "ERROR",
                Area = DiagnosticsArea.Ui,
                Operation = summary,
                Stage = ok ? "完成" : "结束",
                Message = ok ? "操作完成" : "操作未完成",
                OperationId = string.IsNullOrWhiteSpace(operationId)
                    ? lastOperationId
                    : operationId
            });
        }

        private static void Write(DiagnosticsEntry entry)
        {
            if (entry == null) return;
            if (string.IsNullOrEmpty(entry.OperationId))
            {
                entry.OperationId = lastOperationId;
            }
            entry.Message = Redact(entry.Message);
            entry.Detail = Redact(entry.Detail);
            entry.Stack = Redact(entry.Stack);
            entry.Source = Redact(entry.Source);
            entry.Stage = Redact(entry.Stage);
            entry.Code = Redact(entry.Code);
            entry.Operation = Redact(entry.Operation);
            lock (Gate)
            {
                string signature = entry.OperationId + "|" + entry.Level + "|" + entry.Area + "|" + entry.Operation + "|" +
                    entry.Stage + "|" + entry.Code + "|" + entry.Message;
                if (entry.Level == "ERROR")
                {
                    RepeatState state;
                    DateTime now = entry.TimeUtc;
                    if (Repeats.TryGetValue(signature, out state) &&
                        (now - state.LastUtc).TotalSeconds <= RepeatWindowSeconds)
                    {
                        state.Count++;
                        state.LastUtc = now;
                        Repeats[signature] = state;
                        // Keep a single record per burst. The count is written
                        // when the burst ends or the user copies diagnostics.
                        if (pendingRepeat == null || pendingRepeatSignature != signature)
                        {
                            FlushRepeatLocked();
                            pendingRepeat = entry;
                            pendingRepeatSignature = signature;
                            pendingRepeatFirstUtc = state.FirstUtc;
                            pendingRepeatCount = 1;
                        }
                        else
                        {
                            pendingRepeatCount = state.Count;
                        }
                        pendingRepeatLastUtc = now;
                        if (pendingRepeatCount >= 50 ||
                            (now - pendingRepeatFirstUtc).TotalMinutes >= 5)
                        {
                            FlushRepeatLocked();
                        }
                        return;
                    }

                    Repeats[signature] = new RepeatState
                    {
                        FirstUtc = now,
                        LastUtc = now,
                        Count = 1
                    };
                    FlushRepeatLocked();
                }

                string block = Format(entry);
                AppendLocked(block);
            }
        }

        private static void FlushRepeatLocked()
        {
            if (pendingRepeat == null) return;
            int count = Math.Max(1, pendingRepeatCount);
            if (count > 1)
            {
                var summary = new DiagnosticsEntry
                {
                    TimeUtc = pendingRepeatLastUtc,
                    Level = "WARN",
                    Area = pendingRepeat.Area,
                    Operation = pendingRepeat.Operation,
                    Stage = pendingRepeat.Stage,
                    Code = "Repeat",
                    Message = "同一错误重复 " + count + " 次（首次 " +
                        pendingRepeatFirstUtc.ToLocalTime().ToString("HH:mm:ss",
                            CultureInfo.InvariantCulture) + "，最近 " +
                        pendingRepeatLastUtc.ToLocalTime().ToString("HH:mm:ss",
                            CultureInfo.InvariantCulture) + "）",
                    OperationId = pendingRepeat.OperationId
                };
                AppendLocked(Format(summary));
            }
            pendingRepeat = null;
            pendingRepeatSignature = null;
            pendingRepeatCount = 0;
        }

        private static string Format(DiagnosticsEntry entry)
        {
            var text = new StringBuilder(512);
            text.Append('[').Append(entry.TimeUtc.ToLocalTime().ToString(
                "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append("] ");
            text.Append(entry.Level).Append("  ").Append(entry.Area);
            if (!string.IsNullOrWhiteSpace(entry.OperationId))
            {
                text.Append("  op=").Append(entry.OperationId);
            }
            text.AppendLine();
            AppendField(text, "operation", entry.Operation);
            AppendField(text, "stage", entry.Stage);
            AppendField(text, "source", entry.Source);
            AppendField(text, "code", entry.Code);
            AppendField(text, "message", entry.Message);
            if (!string.IsNullOrWhiteSpace(entry.Detail))
            {
                text.AppendLine("  detail:");
                AppendIndented(text, entry.Detail);
            }
            if (!string.IsNullOrWhiteSpace(entry.Stack))
            {
                text.AppendLine("  stack:");
                AppendIndented(text, entry.Stack);
            }
            text.AppendLine();
            return text.ToString();
        }

        private static void AppendField(StringBuilder text, string name, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            text.Append("  ").Append(name).Append(": ")
                .AppendLine(value.Replace("\r", " ").Replace("\n", " "));
        }

        private static void AppendIndented(StringBuilder text, string value)
        {
            string[] lines = value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                text.Append("    ").AppendLine(lines[i]);
            }
        }

        private static void AppendLocked(string block)
        {
            RememberLines(block);
            EnsurePaths();
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return;
            }

            if (!TryAppend(filePath, block))
            {
                string failure = Format(new DiagnosticsEntry
                {
                    Level = "WARN",
                    Area = DiagnosticsArea.Ui,
                    Operation = "诊断日志",
                    Stage = "写入",
                    Code = "LogWriteFailed",
                    Message = "日志写入失败，已尝试备用位置",
                    Detail = filePath
                });
                SwitchToFallbackLocked(block + failure);
            }
        }

        private static bool TryAppend(string path, string block)
        {
            try
            {
                string folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
                RotateIfNeeded(path);
                byte[] bytes = new UTF8Encoding(false).GetBytes(block);
                using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write,
                           FileShare.ReadWrite))
                {
                    stream.Write(bytes, 0, bytes.Length);
                }
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("diagnostics append failed: " + ex.Message);
                return false;
            }
        }

        private static void RotateIfNeeded(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                var info = new FileInfo(path);
                if (info.Length < MaxFileBytes) return;
                string folder = Path.GetDirectoryName(path);
                if (string.IsNullOrWhiteSpace(folder)) return;
                string baseName = Path.GetFileNameWithoutExtension(path);
                string extension = Path.GetExtension(path);
                try
                {
                    string oldest = Path.Combine(folder, baseName + "." + KeepFiles + extension);
                    if (File.Exists(oldest)) File.Delete(oldest);
                }
                catch
                {
                }
                for (int index = KeepFiles - 1; index >= 1; index--)
                {
                    string from = Path.Combine(folder, baseName + "." + index + extension);
                    string to = Path.Combine(folder, baseName + "." + (index + 1) + extension);
                    try
                    {
                        if (File.Exists(from)) File.Move(from, to);
                    }
                    catch
                    {
                    }
                }
                try
                {
                    File.Move(path, Path.Combine(folder, baseName + ".1" + extension));
                }
                catch
                {
                }
            }
            catch
            {
            }
        }

        private static void EnsurePaths()
        {
            if (!string.IsNullOrWhiteSpace(directory))
            {
                EnsureCurrentFileLocked();
                CleanupOldLogsLocked();
                return;
            }
            string primary = "";
            try
            {
                string local = Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(local))
                {
                    primary = Path.Combine(local, "Basalt", "logs");
                }
            }
            catch
            {
            }
            if (!string.IsNullOrWhiteSpace(primary) && TryPrepareDirectory(primary))
            {
                directory = primary;
                usingFallback = false;
                EnsureCurrentFileLocked();
                CleanupOldLogsLocked();
                return;
            }
            string fallback = Path.Combine(Path.GetTempPath(), "Basalt", "logs");
            if (TryPrepareDirectory(fallback))
            {
                directory = fallback;
                filePath = Path.Combine(fallback, DayFileName(DateTime.Now));
                currentDay = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                usingFallback = true;
                CleanupOldLogsLocked();
                return;
            }
            directory = "";
            filePath = "";
        }

        private static string DayFileName(DateTime day)
        {
            return "diagnostics-" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log";
        }

        /// <summary>
        /// Keeps the active file on the current local date. A session that
        /// stays open past midnight switches to the new day's file without
        /// restarting the console.
        /// </summary>
        private static void EnsureCurrentFileLocked()
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                return;
            }
            string day = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (string.IsNullOrEmpty(filePath) || !string.Equals(day, currentDay, StringComparison.Ordinal))
            {
                currentDay = day;
                filePath = Path.Combine(directory, DayFileName(DateTime.Now));
            }
        }

        /// <summary>
        /// The log grows one file per day. Keep today and the previous six
        /// days, so the folder can never grow without bound. Old files are
        /// deleted once per session/day, never while they are being written.
        /// </summary>
        private static void CleanupOldLogsLocked()
        {
            string day = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (string.Equals(day, lastCleanupDay, StringComparison.Ordinal))
            {
                return;
            }
            lastCleanupDay = day;
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                return;
            }
            CleanupFolder(directory, DateTime.Today, RecordLimit.Days.Value);
        }

        internal static void ApplyRetention()
        {
            lock (Gate)
            {
                lastCleanupDay = null;
                EnsurePaths();
            }
        }

        internal static int CleanupFolder(string folder, DateTime today, int retentionDays)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                return 0;
            }
            int keepDays = Math.Max(1, retentionDays);
            DateTime cutoff = today.Date.AddDays(-(keepDays - 1));
            string[] files;
            try
            {
                files = Directory.GetFiles(folder, "diagnostics*.log");
            }
            catch
            {
                return 0;
            }
            int deleted = 0;
            for (int i = 0; i < files.Length; i++)
            {
                string path = files[i];
                DateTime stamp = LogFileDate(path);
                if (stamp != DateTime.MinValue && stamp.Date < cutoff)
                {
                    try
                    {
                        File.Delete(path);
                        deleted++;
                    }
                    catch
                    {
                    }
                }
            }
            return deleted;
        }

        private static DateTime LogFileDate(string path)
        {
            string name = Path.GetFileName(path);
            if (name.Length >= 22 && name.StartsWith("diagnostics-", StringComparison.OrdinalIgnoreCase))
            {
                DateTime parsed;
                if (DateTime.TryParseExact(name.Substring(12, 10), "yyyy-MM-dd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                {
                    return parsed;
                }
            }
            try
            {
                return File.GetLastWriteTime(path);
            }
            catch
            {
                return DateTime.MinValue;
            }
        }

        private static bool TryPrepareDirectory(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                string probe = Path.Combine(path, ".write-" + Guid.NewGuid().ToString("N"));
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write,
                           FileShare.None))
                {
                }
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void SwitchToFallbackLocked(string block)
        {
            string fallback = Path.Combine(Path.GetTempPath(), "Basalt", "logs");
            if (!TryPrepareDirectory(fallback))
            {
                return;
            }
            directory = fallback;
            filePath = Path.Combine(fallback, DayFileName(DateTime.Now));
            currentDay = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            usingFallback = true;
            if (!fallbackNoted)
            {
                fallbackNoted = true;
                block = Format(new DiagnosticsEntry
                {
                    Level = "WARN",
                    Area = DiagnosticsArea.Ui,
                    Operation = "诊断日志",
                    Stage = "切换",
                    Code = "LogFallback",
                    Message = "主日志目录不可写，改用 " + fallback
                }) + block;
            }
            TryAppend(filePath, block);
        }

        private static void RememberLines(string block)
        {
            string[] lines = block.Replace("\r\n", "\n").Split('\n');
            foreach (string line in lines)
            {
                if (line.Length == 0) continue;
                RecentLines.Add(line);
            }
            int overflow = RecentLines.Count - RecentLineLimit;
            if (overflow > 0)
            {
                RecentLines.RemoveRange(0, overflow);
            }
        }

        internal static string DescribeExceptionTree(Exception error)
        {
            if (error == null) return "";
            var text = new StringBuilder();
            int depth = 0;
            for (Exception current = error; current != null && depth < 8;
                 current = current.InnerException, depth++)
            {
                text.Append(depth == 0 ? "" : "--> ").Append(current.GetType().FullName)
                    .Append(": ").AppendLine(current.Message ?? "");
                text.Append("    HRESULT=0x").AppendLine(current.HResult.ToString("X8"));
                var native = current as System.ComponentModel.Win32Exception;
                if (native != null) text.Append("    Win32=").AppendLine(native.NativeErrorCode.ToString());
                var web = current as System.Net.WebException;
                if (web != null)
                {
                    text.Append("    WebExceptionStatus=").Append(web.Status).AppendLine();
                    var response = web.Response as System.Net.HttpWebResponse;
                    if (response != null)
                    {
                        text.Append("    HTTP=").Append((int)response.StatusCode)
                            .Append(' ').Append(response.StatusCode).AppendLine();
                    }
                }
                if (!string.IsNullOrWhiteSpace(current.StackTrace))
                {
                    text.AppendLine(current.StackTrace);
                }
            }
            return text.ToString();
        }

        // ---------------------------------------------------------------
        // Redaction
        // ---------------------------------------------------------------
        private static readonly Regex CredentialPair = new Regex(
            @"(?i)(api[_-]?key|access[_-]?token|auth[_-]?token|bearer[_-]?token|tunnel[_-]?token|ticket|token|secret|password|passwd|pwd|authorization|x-api-key|cookie|signature|sig)[""']*\s*([:=])\s*(""[^""]*""|'[^']*'|[^\s,;&}]+)",
            RegexOptions.Compiled);

        private static readonly Regex UriSecretParam = new Regex(
            @"(?i)([?&](?:key|api[_-]?key|ticket|token)=)([^&\s""']+)",
            RegexOptions.Compiled);

        private static readonly Regex Bearer = new Regex(
            @"(?i)\bBearer\s+[A-Za-z0-9\-\._~\+/]+=*", RegexOptions.Compiled);

        private static readonly Regex UrlCredentials = new Regex(
            @"(?i)\b(https?|socks5?|ftp)://[^/\s:@]+:[^/\s@]+@", RegexOptions.Compiled);

        private static readonly Regex KnownKey = new Regex(
            @"\b(hf_[A-Za-z0-9]{16,}|(?:bsk|bkd|sk)-[A-Za-z0-9_-]{16,}|ghp_[A-Za-z0-9]{16,}|github_pat_[A-Za-z0-9_]{16,}|eyJ[A-Za-z0-9_\-=]{24,})",
            RegexOptions.Compiled);

        internal static string Redact(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            string text = value;
            try
            {
                text = Bearer.Replace(text, "Bearer ***");
                text = Regex.Replace(text, @"(?im)\b(authorization|cookie|set-cookie)\s*:[^\r\n]*", "$1: ***");
                text = Regex.Replace(text, @"(?i)(--(?:api-key|token|password|secret)\s+)(""[^""]*""|'[^']*'|\S+)", "$1***");
                text = UriSecretParam.Replace(text, "$1***");
                text = CredentialPair.Replace(text, delegate(Match match)
                {
                    return match.Groups[1].Value + match.Groups[2].Value + "***";
                });
                text = UrlCredentials.Replace(text, "$1://***:***@");
                text = KnownKey.Replace(text, "***");
            }
            catch
            {
            }
            return text;
        }

        // ---------------------------------------------------------------
        internal static string ForSharing(string value)
        {
            string text = Redact(value ?? "");
            return Regex.Replace(text, @"(?i)([a-z]:[\\/]+Users[\\/]+)[^\\/\r\n]+(?=[\\/])", "$1<user>");
        }

        // Reporting
        // ---------------------------------------------------------------
        internal static string BuildReport(string operationId, string launcherLogPath)
        {
            lock (Gate)
            {
                FlushRepeatLocked();
            }

            var report = new StringBuilder(8192);
            report.AppendLine("Basalt 控制台 · 运行日志");
            report.AppendLine("生成时间: " +
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
            report.AppendLine("控制台版本: " + LauncherUpdateChecker.CurrentVersion);
            report.AppendLine("会话: " + SessionId);
            WindowsArchitectureSnapshot architecture = WindowsArchitecture.Current;
            report.AppendLine("系统: " + Environment.OSVersion.VersionString + " · " +
                WindowsArchitecture.WindowsLabel(architecture.Os) +
                " · 进程架构 " + WindowsArchitecture.Label(architecture.Process) +
                " · 安装包架构 " + WindowsArchitecture.Label(architecture.Package) +
                " · 识别来源 " + architecture.Source);
            string driverVersion = "";
            try
            {
                driverVersion = GpuInfo.ReadDriverVersion();
            }
            catch
            {
            }
            DriverRequirementCheck driverCheck =
                WindowsDriverRequirements.Evaluate(architecture.Os, driverVersion);
            report.AppendLine("驱动要求: " + driverCheck.Summary);
            report.AppendLine("日志文件: " +
                (string.IsNullOrWhiteSpace(FilePath) ? "（不可写，仅内存）" : FilePath));
            if (usingFallback)
            {
                report.AppendLine("注意: %LOCALAPPDATA% 不可写，日志改存临时目录。");
            }
            if (!string.IsNullOrWhiteSpace(operationId))
            {
                report.AppendLine("筛选操作: " + operationId);
            }
            AppendEnvironment(report);
            report.AppendLine();

            string fromDisk = ReadMatchingBlocks(operationId);
            if (!string.IsNullOrWhiteSpace(fromDisk))
            {
                report.AppendLine("---- 诊断记录 ----");
                report.AppendLine(fromDisk.TrimEnd());
            }
            else
            {
                report.AppendLine("---- 诊断记录（本次运行） ----");
                int start = Math.Max(0, RecentLines.Count - 80);
                for (int i = start; i < RecentLines.Count; i++)
                {
                    report.AppendLine(RecentLines[i]);
                }
            }

            if (!string.IsNullOrWhiteSpace(launcherLogPath) && File.Exists(launcherLogPath))
            {
                report.AppendLine();
                report.AppendLine("---- launcher_run.log 末尾 ----");
                report.AppendLine(ReadTail(launcherLogPath, 60));
            }
            return ForSharing(report.ToString());
        }

        private static void AppendEnvironment(StringBuilder report)
        {
            report.AppendLine("工作目录: " + Environment.CurrentDirectory);
            try
            {
                report.AppendLine("安装目录: " +
                    LauncherStorage.LauncherDirectory);
            }
            catch
            {
            }
            AppendEnvironmentValue(report, "PYTHONHOME");
            AppendEnvironmentValue(report, "PYTHONPATH");
            AppendEnvironmentValue(report, "UV_OFFLINE");
            AppendEnvironmentValue(report, "UV_PYTHON_DOWNLOADS");
            AppendEnvironmentValue(report, "UV_NO_INDEX");
            AppendEnvironmentValue(report, "PIP_INDEX_URL");
            AppendEnvironmentValue(report, "HTTP_PROXY");
            AppendEnvironmentValue(report, "HTTPS_PROXY");
            try
            {
                var temp = new DriveInfo(Path.GetPathRoot(Path.GetTempPath()));
                report.AppendLine("临时目录可用空间: " +
                    SetupFormat.Bytes(temp.AvailableFreeSpace));
            }
            catch
            {
            }
        }

        private static void AppendEnvironmentValue(StringBuilder report, string name)
        {
            string value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                report.AppendLine(name + ": " + Redact(value));
            }
        }

        private static string ReadAllDiagnosticsText()
        {
            string folder = DirectoryPath;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return "";
            string[] files;
            try
            {
                files = Directory.GetFiles(folder, "diagnostics*.log");
            }
            catch
            {
                return "";
            }
            Array.Sort(files, delegate(string left, string right)
            {
                int compared = SafeWriteTime(left).CompareTo(SafeWriteTime(right));
                return compared != 0 ? compared : string.Compare(left, right,
                    StringComparison.OrdinalIgnoreCase);
            });
            var text = new StringBuilder();
            int start = Math.Max(0, files.Length - 20);
            for (int i = start; i < files.Length; i++)
            {
                string part = ReadTextShared(files[i]);
                if (!string.IsNullOrEmpty(part))
                {
                    text.AppendLine(part.TrimEnd());
                }
            }
            return text.ToString();
        }

        private static string ReadMatchingBlocks(string operationId)
        {
            string text = ReadAllDiagnosticsText();
            if (string.IsNullOrWhiteSpace(text)) return "";

            var selected = new StringBuilder();
            var blocks = new List<string>();
            var current = new StringBuilder();
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                bool starts = line.Length > 22 && line[0] == '[' && line[5] == '-' &&
                    line[8] == '-' && line[11] == ' ';
                if (starts)
                {
                    if (current.Length > 0) blocks.Add(current.ToString());
                    current.Length = 0;
                }
                if (line.Length > 0)
                {
                    current.AppendLine(line);
                }
            }
            if (current.Length > 0) blocks.Add(current.ToString());

            int from = 0;
            if (!string.IsNullOrWhiteSpace(operationId))
            {
                for (int i = 0; i < blocks.Count; i++)
                {
                    if (blocks[i].IndexOf("op=" + operationId, StringComparison.Ordinal) >= 0)
                    {
                        from = i;
                        break;
                    }
                }
                for (int i = from; i < blocks.Count; i++)
                {
                    if (blocks[i].IndexOf("op=" + operationId, StringComparison.Ordinal) < 0 &&
                        blocks[i].IndexOf("同一错误重复", StringComparison.Ordinal) < 0)
                    {
                        break;
                    }
                    selected.AppendLine(blocks[i].TrimEnd());
                }
                if (selected.Length > 0) return selected.ToString();
            }

            // No operation filter, or nothing matched: keep the newest blocks.
            int start = Math.Max(0, blocks.Count - 60);
            for (int i = start; i < blocks.Count; i++)
            {
                selected.AppendLine(blocks[i].TrimEnd());
            }
            return selected.ToString();
        }

        private static string ReadTail(string path, int lines)
        {
            try
            {
                var queue = new Queue<string>();
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        queue.Enqueue(line);
                        while (queue.Count > lines) queue.Dequeue();
                    }
                }
                var text = new StringBuilder();
                foreach (string line in queue)
                {
                    text.AppendLine(Redact(line));
                }
                return text.ToString();
            }
            catch (Exception ex)
            {
                return "（无法读取: " + ex.Message + "）";
            }
        }

        internal static bool CopyReport(string operationId, string launcherLogPath)
        {
            string report = BuildReport(operationId, launcherLogPath);
            return CopyText(report);
        }

        internal static bool CopyText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Clipboard.SetText(text);
                    return true;
                }
                catch
                {
                    Thread.Sleep(80);
                }
            }
            return false;
        }

        internal static void OpenLogFolder()
        {
            try
            {
                string folder = DirectoryPath;
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                {
                    UiPrompt.Show("还没有生成日志文件。", "Basalt 控制台",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                UiPrompt.Show(ex.Message, "Basalt 控制台",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        internal static void OpenLauncherLog(string root)
        {
            string path = LauncherLogPath(root);
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    return;
                }
                catch
                {
                }
            }
            OpenLogFolder();
        }

        // ---------------------------------------------------------------
        // Table reader
        // ---------------------------------------------------------------
        private static readonly Regex BlockHeaderPattern = new Regex(
            @"^\[(?<time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3})\]\s+" +
            @"(?<level>[A-Za-z]+)\s+(?<area>[^\s]+)(?:\s+op=(?<op>[^\s]+))?\s*$",
            RegexOptions.Compiled);

        private static readonly Regex LineTimePattern = new Regex(
            @"^\s*\[?(?<time>\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}:\d{2}(?:[.,]\d{1,3})?)",
            RegexOptions.Compiled);

        private static readonly string[] LineTimeFormats = new string[]
        {
            "yyyy-MM-dd HH:mm:ss.fff",
            "yyyy-MM-dd HH:mm:ss.ff",
            "yyyy-MM-dd HH:mm:ss.f",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-ddTHH:mm:ss.fff",
            "yyyy-MM-ddTHH:mm:ss",
            "yyyy-MM-dd HH:mm:ss,fff",
            "yyyy-MM-dd HH:mm:ss,ff",
            "yyyy-MM-dd HH:mm:ss,f"
        };

        /// <summary>
        /// Reads the newest daily diagnostics files plus the engine output
        /// into one flat list for the log table. The caller decides how many
        /// entries to keep; rows are newest first.
        /// </summary>
        internal static List<DiagnosticsEntry> ReadEntries(string launcherLogPath, int maxEntries)
        {
            lock (Gate)
            {
                FlushRepeatLocked();
            }
            var all = new List<DiagnosticsEntry>();
            string folder = DirectoryPath;
            if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
            {
                string[] files;
                try
                {
                    files = Directory.GetFiles(folder, "diagnostics*.log");
                }
                catch
                {
                    files = new string[0];
                }
                Array.Sort(files, delegate(string left, string right)
                {
                    int compared = SafeWriteTime(left).CompareTo(SafeWriteTime(right));
                    return compared != 0 ? compared : string.Compare(left, right,
                        StringComparison.OrdinalIgnoreCase);
                });
                // Read newest files first, stopping once the table is full.
                var batches = new Stack<List<DiagnosticsEntry>>();
                int loaded = 0;
                for (int i = files.Length - 1; i >= 0 && (maxEntries <= 0 || loaded < maxEntries); i--)
                {
                    string text = ReadTextShared(files[i]);
                    if (!string.IsNullOrEmpty(text))
                    {
                        var batch = ParseEntries(text);
                        loaded += batch.Count;
                        batches.Push(batch);
                    }
                }
                foreach (var batch in batches) all.AddRange(batch);
            }

            AppendLauncherEntries(launcherLogPath, all, 400);
            for (int i = 0; i < all.Count; i++)
            {
                all[i].Sequence = i;
            }
            all.Sort(delegate(DiagnosticsEntry left, DiagnosticsEntry right)
            {
                int byTime = right.TimeUtc.CompareTo(left.TimeUtc);
                return byTime != 0 ? byTime : right.Sequence.CompareTo(left.Sequence);
            });
            if (maxEntries > 0 && all.Count > maxEntries)
            {
                all.RemoveRange(maxEntries, all.Count - maxEntries);
            }
            return all;
        }

        internal static List<DiagnosticsEntry> ParseEntries(string text)
        {
            var result = new List<DiagnosticsEntry>();
            if (string.IsNullOrEmpty(text))
            {
                return result;
            }

            DiagnosticsEntry current = null;
            var detail = new StringBuilder();
            var stack = new StringBuilder();
            string section = "";
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                Match header = BlockHeaderPattern.Match(line);
                if (header.Success)
                {
                    FinishParsed(current, detail, stack);
                    if (current != null)
                    {
                        result.Add(current);
                    }
                    current = new DiagnosticsEntry();
                    detail.Length = 0;
                    stack.Length = 0;
                    section = "";
                    current.Level = header.Groups["level"].Value.ToUpperInvariant();
                    current.Area = header.Groups["area"].Value;
                    current.OperationId = header.Groups["op"].Value;
                    current.TimeUtc = ParseLocalTime(header.Groups["time"].Value,
                        "yyyy-MM-dd HH:mm:ss.fff");
                    continue;
                }

                if (current == null)
                {
                    continue;
                }
                if (line.StartsWith("    ", StringComparison.Ordinal))
                {
                    if (section == "detail")
                    {
                        detail.AppendLine(line.Substring(4));
                    }
                    else if (section == "stack")
                    {
                        stack.AppendLine(line.Substring(4));
                    }
                    continue;
                }
                if (line.StartsWith("  ", StringComparison.Ordinal))
                {
                    section = "";
                    int colon = line.IndexOf(':', 2);
                    if (colon < 0)
                    {
                        continue;
                    }
                    string name = line.Substring(2, colon - 2).Trim();
                    string value = line.Substring(colon + 1).Trim();
                    if (name == "operation")
                    {
                        current.Operation = value;
                    }
                    else if (name == "stage")
                    {
                        current.Stage = value;
                    }
                    else if (name == "source")
                    {
                        current.Source = value;
                    }
                    else if (name == "code")
                    {
                        current.Code = value;
                    }
                    else if (name == "message")
                    {
                        current.Message = value;
                    }
                    else if (name == "detail")
                    {
                        section = "detail";
                        detail.Length = 0;
                    }
                    else if (name == "stack")
                    {
                        section = "stack";
                        stack.Length = 0;
                    }
                    continue;
                }
                section = "";
            }

            FinishParsed(current, detail, stack);
            if (current != null)
            {
                result.Add(current);
            }
            return result;
        }

        private static void FinishParsed(DiagnosticsEntry entry, StringBuilder detail,
            StringBuilder stack)
        {
            if (entry == null)
            {
                return;
            }
            entry.Detail = detail.ToString().TrimEnd();
            entry.Stack = stack.ToString().TrimEnd();
        }

        private static DateTime ParseLocalTime(string value, string format)
        {
            DateTime local;
            if (DateTime.TryParseExact(value, format, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out local))
            {
                return DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime();
            }
            return DateTime.MinValue;
        }

        private static void AppendLauncherEntries(string path, List<DiagnosticsEntry> target,
            int maxLines)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return;
            }
            string text = ReadTextSmart(path);
            if (string.IsNullOrEmpty(text))
            {
                return;
            }
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int start = Math.Max(0, lines.Length - maxLines);
            for (int i = start; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd();
                if (line.Length == 0)
                {
                    continue;
                }
                var entry = new DiagnosticsEntry();
                entry.Level = LauncherLevel(line);
                entry.Area = "launcher";
                entry.Operation = "引擎输出";
                entry.Message = Redact(line);
                entry.TimeUtc = ParseLineTime(line);
                target.Add(entry);
            }
        }

        private static string LauncherLevel(string line)
        {
            string upper = line.ToUpperInvariant();
            if (upper.IndexOf("ERROR", StringComparison.Ordinal) >= 0 ||
                upper.IndexOf("CRITICAL", StringComparison.Ordinal) >= 0 ||
                upper.IndexOf("FATAL", StringComparison.Ordinal) >= 0 ||
                upper.IndexOf("TRACEBACK", StringComparison.Ordinal) >= 0 ||
                line.IndexOf("错误", StringComparison.Ordinal) >= 0 ||
                line.IndexOf("异常", StringComparison.Ordinal) >= 0)
            {
                return "ERROR";
            }
            if (upper.IndexOf("WARN", StringComparison.Ordinal) >= 0 ||
                line.IndexOf("警告", StringComparison.Ordinal) >= 0)
            {
                return "WARN";
            }
            return "INFO";
        }

        private static DateTime ParseLineTime(string line)
        {
            Match match = LineTimePattern.Match(line);
            if (!match.Success)
            {
                return DateTime.MinValue;
            }
            string value = match.Groups["time"].Value.Replace('T', ' ');
            for (int i = 0; i < LineTimeFormats.Length; i++)
            {
                DateTime local;
                if (DateTime.TryParseExact(value, LineTimeFormats[i],
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out local))
                {
                    return DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime();
                }
            }
            return DateTime.MinValue;
        }

        private static DateTime SafeWriteTime(string path)
        {
            try
            {
                return File.GetLastWriteTimeUtc(path);
            }
            catch
            {
                return DateTime.MinValue;
            }
        }

        private static string ReadTextShared(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, new UTF8Encoding(false), true))
                {
                    return reader.ReadToEnd();
                }
            }
            catch
            {
                return "";
            }
        }

        private static string ReadTextSmart(string path)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                try
                {
                    return new UTF8Encoding(false, true).GetString(bytes);
                }
                catch
                {
                    return Encoding.Default.GetString(bytes);
                }
            }
            catch
            {
                return "";
            }
        }

        private struct RepeatState
        {
            internal DateTime FirstUtc;
            internal DateTime LastUtc;
            internal int Count;
        }
    }
}
