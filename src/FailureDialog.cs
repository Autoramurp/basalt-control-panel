using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class FailureDialog : NoticeDialog
    {
        internal FailureDialog(InstallFailure failure, string stepText, string operationId, string launcherLogPath)
            : base(520, 196, UiLanguage.T("配置失败", "Setup failed"), stepText, null,
                failure == null ? "" : failure.PopupText, BuildInstallAdvice(failure))
        {
            LogRequested += delegate { LogTableForm.Show(this, operationId, launcherLogPath); };
        }

        internal static void Show(IWin32Window owner, InstallFailure failure, string stepText,
            string operationId, string launcherLogPath)
        {
            if (failure == null) return;
            using (var dialog = new FailureDialog(failure, stepText, operationId, launcherLogPath))
                dialog.ShowDialog(UiPrompt.TopOwner(owner));
        }

        internal static void ShowNotice(IWin32Window owner, string title, string subject, string cause,
            string logPath, params string[] advice)
        {
            var tips = new List<string>();
            if (advice != null)
            {
                foreach (string item in advice)
                    if (!string.IsNullOrWhiteSpace(item)) tips.Add(item);
            }
            if (tips.Count == 0)
                tips.Add(UiLanguage.T("点“查看日志”查看详细运行记录。", "Open the log for full run details."));
            using (var dialog = new NoticeDialog(470, 204, title, subject, null, DiagnosticsLog.Redact(cause ?? ""), tips))
            {
                dialog.LogRequested += delegate { LogTableForm.Show(dialog, DiagnosticsLog.LastOperationId, logPath); };
                dialog.ShowDialog(UiPrompt.TopOwner(owner));
            }
        }

        internal static void ShowError(IWin32Window owner, string title, string subject, Exception error,
            string area, string logPath)
        {
            error = Unwrap(error);
            string rawMessage = error == null ? UiLanguage.T("发生未知错误。", "An unknown error occurred.") : (error.Message ?? error.GetType().Name);
            var failure = InstallFailureClassifier.Classify(error, SetupStage.Check);
            if (failure.Kind != InstallFailureKind.Unknown)
            {
                failure.StageAction = StageActionFor(title, area);
            }
            string op = DiagnosticsLog.BeginOperation(area, title, subject);
            DiagnosticsLog.Error(area, title, "失败", rawMessage, error,
                failure.Domain, failure.Code, failure.DiagnosticSummary(), op);
            DiagnosticsLog.EndOperation(op, false, title);

            string message = DiagnosticsLog.Redact(rawMessage);
            if (failure.Kind != InstallFailureKind.Unknown && !UiLanguage.English &&
                !string.IsNullOrWhiteSpace(failure.PopupText) &&
                message.IndexOf(failure.PopupText, StringComparison.Ordinal) < 0)
            {
                message = failure.PopupText + Environment.NewLine + message;
            }
            else if (error != null && error.InnerException != null && !string.IsNullOrWhiteSpace(error.InnerException.Message))
            {
                string inner = DiagnosticsLog.Redact(error.InnerException.Message);
                if (message.IndexOf(inner, StringComparison.Ordinal) < 0)
                    message += Environment.NewLine + inner;
            }

            List<string> advice = BuildErrorAdvice(failure, error, area, subject, rawMessage);
            using (var dialog = new NoticeDialog(470, 204, title, subject, null, message, advice))
            {
                dialog.LogRequested += delegate { LogTableForm.Show(dialog, op, logPath); };
                dialog.ShowDialog(UiPrompt.TopOwner(owner));
            }
        }

        private static string StageActionFor(string title, string area)
        {
            string trimmed = (title ?? "").Trim();
            if (trimmed.EndsWith("失败", StringComparison.Ordinal) && trimmed.Length > 2 &&
                !trimmed.Contains("异常") && !trimmed.Contains("错误"))
            {
                string action = trimmed.Substring(0, trimmed.Length - 2).Trim();
                if (action == "模型下载") return "下载模型";
                if (action.Length > 0) return action;
            }
            if (area == DiagnosticsArea.Model) return "下载模型";
            if (area == DiagnosticsArea.Update) return "下载更新";
            if (area == DiagnosticsArea.Config) return "保存配置";
            if (area == DiagnosticsArea.Environment) return "检查环境";
            return "执行操作";
        }

        private static List<string> BuildInstallAdvice(InstallFailure failure)
        {
            var tips = new List<string>();
            if (failure == null) return tips;
            if (!UiLanguage.English && !string.IsNullOrWhiteSpace(failure.RemedyText))
                tips.Add(failure.RemedyText);
            else if (UiLanguage.English)
                tips.Add(EnglishRemedy(failure.Kind));
            if (failure.Kind == InstallFailureKind.HttpRateLimited || failure.Kind == InstallFailureKind.HttpForbidden)
                tips.Add(UiLanguage.T("避免短时间内反复点击重试，可先等待数分钟或切换网络节点。", "Wait a few minutes or switch network routes before retrying."));
            else if (failure.Kind == InstallFailureKind.DownloadTimeout || failure.Kind == InstallFailureKind.NameResolution)
                tips.Add(UiLanguage.T("如使用了系统代理或加速器，可尝试切换节点或直连后再试。", "If using a proxy or accelerator, try switching nodes or connecting directly."));
            return tips;
        }

        private static List<string> BuildErrorAdvice(InstallFailure failure, Exception error,
            string area, string subject, string rawMessage)
        {
            var tips = new List<string>();
            if (failure.Kind != InstallFailureKind.Unknown)
            {
                if (failure.Kind == InstallFailureKind.DiskSpace)
                {
                    string drive = ExtractDrive(subject, rawMessage);
                    tips.Add(string.IsNullOrEmpty(drive)
                        ? UiLanguage.T("请清理目标磁盘可用空间后重试。", "Free up space on the target drive and retry.")
                        : UiLanguage.T("请清理 " + drive + " 盘可用空间后重试。", "Free up space on drive " + drive + " and retry."));
                    if (area == DiagnosticsArea.Model)
                        tips.Add(UiLanguage.T("也可将 Basalt 运行目录迁移到剩余空间充足的磁盘。", "You can also move the Basalt folder to a drive with more free space."));
                    return tips;
                }
                if (failure.Kind == InstallFailureKind.Permission)
                {
                    tips.Add(UiLanguage.T("请确认当前用户对目标目录有读写权限，避免放在 Program Files 等受保护路径。",
                        "Ensure the current user can write to the folder; avoid protected locations like Program Files."));
                    tips.Add(UiLanguage.T("若被安全软件或“受控文件夹访问”拦截，请添加放行后重试。",
                        "Check whether antivirus or Controlled Folder Access blocked the write."));
                    return tips;
                }
                if (!UiLanguage.English && !string.IsNullOrWhiteSpace(failure.RemedyText))
                    tips.Add(failure.RemedyText);
                else if (UiLanguage.English)
                    tips.Add(EnglishRemedy(failure.Kind));

                if (failure.Kind == InstallFailureKind.DownloadTimeout ||
                    failure.Kind == InstallFailureKind.NameResolution ||
                    failure.Kind == InstallFailureKind.DownloadInterrupted)
                {
                    if (area == DiagnosticsArea.Update)
                        tips.Add(UiLanguage.T("若 GitHub 访问不稳定，可开启或切换网络加速工具后重试。", "If GitHub is unreachable, try switching network or using an accelerator."));
                    else if (area == DiagnosticsArea.Model)
                        tips.Add(UiLanguage.T("可检查代理设置或切换网络后再次点击下载（支持断点续传）。", "Check proxy settings or switch networks and resume the download."));
                }
                else if (failure.Kind == InstallFailureKind.HttpRateLimited || failure.Kind == InstallFailureKind.HttpForbidden)
                {
                    tips.Add(UiLanguage.T("请等待限流解除后再试，或更换出口网络节点。", "Wait for the rate limit to clear or switch network exit nodes."));
                }
                return tips;
            }

            if (Find<PathTooLongException>(error) != null)
            {
                tips.Add(UiLanguage.T("路径过长，请将 Basalt 放到较浅的目录（例如 D:\\Basalt）。",
                    "The path is too long; move Basalt to a shorter folder such as D:\\Basalt."));
            }
            else if (Find<DirectoryNotFoundException>(error) != null || Find<FileNotFoundException>(error) != null)
            {
                tips.Add(UiLanguage.T("找不到指定文件或目录，请确认路径存在且未被移动、删除或重命名。",
                    "The target file or folder was not found; check that it was not moved or deleted."));
                if (area == DiagnosticsArea.Model)
                    tips.Add(UiLanguage.T("可打开模型目录确认 .basalt 模型文件是否完整存在。", "Open the models folder to verify the .basalt file is present."));
            }
            else if (Find<InvalidDataException>(error) != null || Find<FormatException>(error) != null ||
                (rawMessage ?? "").IndexOf("JSON", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                tips.Add(UiLanguage.T("配置文件或下载数据格式异常，请核对文件内容或重新保存/下载。",
                    "The config or downloaded data appears invalid; re-save or download it again."));
            }
            else if (Find<SocketException>(error) != null || Find<WebException>(error) != null || Find<TimeoutException>(error) != null)
            {
                tips.Add(UiLanguage.T("网络连接异常或超时，请检查本地网络、系统代理与防火墙放行。",
                    "Network error or timeout; check connectivity, proxy settings, and firewall rules."));
            }
            else if (Find<OutOfMemoryException>(error) != null)
            {
                tips.Add(UiLanguage.T("系统可用内存不足，请关闭占内存较大的程序，或调低上下文长度 / 换用更小模型。",
                    "Insufficient system memory; close memory-heavy apps, lower the context length, or switch to a smaller model."));
            }
            else if (IsSharingViolation(Find<IOException>(error)))
            {
                tips.Add(UiLanguage.T("目标文件正在被其他程序占用，请关闭占用进程（如残留后台或编辑器）后重试。",
                    "The target file is locked by another process; close any program using it and retry."));
            }
            else if (Find<OperationCanceledException>(error) != null)
            {
                tips.Add(UiLanguage.T("操作已取消或等待超时；若非手动取消，请检查网络与代理设置后重试。",
                    "The operation was cancelled or timed out; if unexpected, check network/proxy settings and retry."));
            }

            var win32 = Find<Win32Exception>(error);
            if (win32 != null)
            {
                string winTip = Win32Advice(win32.NativeErrorCode);
                if (!string.IsNullOrEmpty(winTip)) tips.Add(winTip);
            }

            if (tips.Count < 2)
                tips.Add(UiLanguage.T("点“查看日志”查看完整错误堆栈与发生上下文。", "Open the run log for the full exception details."));
            return tips;
        }

        private static string EnglishRemedy(InstallFailureKind kind)
        {
            switch (kind)
            {
                case InstallFailureKind.DownloadTimeout:
                case InstallFailureKind.NameResolution:
                case InstallFailureKind.DownloadInterrupted:
                    return "Check your network or proxy settings and retry.";
                case InstallFailureKind.ProxyAuth:
                    return "Check proxy credentials or temporarily disable the system proxy.";
                case InstallFailureKind.Certificate:
                    return "Check system clock, proxy, or security software HTTPS inspection.";
                case InstallFailureKind.HttpNotFound:
                    return "Refresh the version list and confirm the target file still exists.";
                case InstallFailureKind.HttpForbidden:
                case InstallFailureKind.HttpRateLimited:
                    return "Wait before retrying or switch network route.";
                case InstallFailureKind.HttpServerError:
                    return "The download server returned an error; retry later.";
                case InstallFailureKind.HashMismatch:
                    return "File verification failed; delete the partial file and download again.";
                case InstallFailureKind.InstallLocked:
                    return "Close any program locking the target file and retry.";
                case InstallFailureKind.CudaLoad:
                    return "Update NVIDIA drivers or run Online Repair in Setup Wizard.";
                default:
                    return "Open the run log for details.";
            }
        }

        private static string Win32Advice(int code)
        {
            switch (code)
            {
                case 2:
                case 3:
                    return UiLanguage.T("系统找不到目标文件或路径，请确认未缺失或被安全软件拦截。",
                        "System cannot find the file or path; check if antivirus quarantined it.");
                case 5:
                    return UiLanguage.T("系统拒绝访问（错误码 5），请检查目录写入权限或杀毒软件拦截。",
                        "Access denied (Win32 5); check folder permissions or antivirus.");
                case 32:
                case 33:
                    return UiLanguage.T("文件正在被其他进程占用，请先关闭占用程序后重试。",
                        "File is in use by another process; close it and retry.");
                case 193:
                case 216:
                    return UiLanguage.T("可执行文件与当前系统不兼容（需 64 位 Windows）或文件已损坏。",
                        "Executable is incompatible with 64-bit Windows or corrupted.");
                case 740:
                    return UiLanguage.T("操作需要更高权限（错误码 740），请换到用户可写目录或以管理员运行。",
                        "Elevation required (Win32 740); use a user-writable folder or run as administrator.");
                case 1223:
                    return UiLanguage.T("操作已被取消（错误码 1223）。", "The operation was cancelled (Win32 1223).");
                default:
                    return UiLanguage.T("系统错误码 " + code + "，可打开运行日志结合上下文排查。",
                        "Windows error code " + code + "; check the run log for context.");
            }
        }

        private static string ExtractDrive(string subject, string message)
        {
            foreach (string text in new[] { subject ?? "", message ?? "" })
            {
                Match m = Regex.Match(text, @"\b([A-Za-z]):[\\/]");
                if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
            }
            return "";
        }

        private static Exception Unwrap(Exception error)
        {
            while (error != null)
            {
                var agg = error as AggregateException;
                if (agg != null)
                {
                    AggregateException flat = agg.Flatten();
                    if (flat.InnerExceptions.Count > 0 && flat.InnerExceptions[0] != null)
                    {
                        error = flat.InnerExceptions[0];
                        continue;
                    }
                    break;
                }
                var tie = error as System.Reflection.TargetInvocationException;
                if (tie != null && tie.InnerException != null)
                {
                    error = tie.InnerException;
                    continue;
                }
                break;
            }
            return error;
        }

        private static bool IsSharingViolation(IOException io)
        {
            if (io == null) return false;
            int hr = io.HResult;
            return hr == unchecked((int)0x80070020) || hr == unchecked((int)0x80070021);
        }

        private static T Find<T>(Exception error) where T : Exception
        {
            for (Exception current = error; current != null; current = current.InnerException)
            {
                var match = current as T;
                if (match != null) return match;
                var agg = current as AggregateException;
                if (agg != null)
                {
                    foreach (Exception inner in agg.InnerExceptions)
                    {
                        T nested = Find<T>(inner);
                        if (nested != null) return nested;
                    }
                }
            }
            return null;
        }
    }
}
