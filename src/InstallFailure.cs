using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Security.Authentication;
using System.Text;

namespace BasaltLauncher
{
    internal enum SetupStage
    {
        Check = 1,
        VisualCpp = 2,
        Tool = 3,
        Python = 4,
        Dependencies = 5,
        Cuda = 6,
        Verify = 7,
        Save = 8
    }

    internal enum InstallFailureKind
    {
        Unknown,
        DownloadTimeout,
        NameResolution,
        ProxyAuth,
        Certificate,
        HttpUnauthorized,
        HttpNotFound,
        MissingReleaseManifest,
        HttpForbidden,
        HttpRateLimited,
        HttpServerError,
        DownloadInterrupted,
        HashMismatch,
        DiskSpace,
        Permission,
        InstallLocked,
        RestartRequired,
        CorruptEnvironment,
        MissingFiles,
        ImportValidation,
        CudaLoad,
        ProcessExit,
        OfflinePolicy,
        Unsupported,
        StageTimeout
    }

    internal sealed class SetupException : Exception
    {
        internal readonly InstallFailureKind Kind;
        internal readonly SetupStage Stage;
        internal readonly string Detail;
        internal readonly string Domain;
        internal readonly int HttpStatus;
        internal readonly int ExitCode;

        internal SetupException(InstallFailureKind kind, SetupStage stage, string message,
            Exception inner, string detail, string domain, int httpStatus, int exitCode)
            : base(message, inner)
        {
            Kind = kind;
            Stage = stage;
            Detail = detail;
            Domain = domain;
            HttpStatus = httpStatus;
            ExitCode = exitCode;
        }

        internal SetupException(InstallFailureKind kind, SetupStage stage, string message,
            Exception inner)
            : this(kind, stage, message, inner, null, null, 0, 0)
        {
        }
    }

    internal sealed class InstallFailure
    {
        internal InstallFailureKind Kind = InstallFailureKind.Unknown;
        internal SetupStage Stage = SetupStage.Check;
        internal string StageAction = "";
        internal string Domain = "";
        internal int HttpStatus;
        internal int ExitCode;
        internal string RawDetail = "";
        internal string OperationId = "";
        internal string[] Attempts = new string[0];

        internal string Code
        {
            get { return Kind.ToString(); }
        }

        internal string StageTitle
        {
            get { return "第 " + (int)Stage + " / " + SetupSteps.Count + " 步 · " +
                SetupSteps.FailedAction((int)Stage); }
        }

        /// <summary>
        /// One short sentence naming the failed step and the confirmed cause.
        /// A second, separately rendered sentence is only added when there is
        /// a concrete action the user can take.
        /// </summary>
        internal string PopupText
        {
            get
            {
                switch (Kind)
                {
                    case InstallFailureKind.CorruptEnvironment:
                        return "Python 环境缺少必要文件，需要修复。";
                    case InstallFailureKind.ImportValidation:
                        return (RawDetail ?? "").Contains("No module named 'model_file'")
                            ? "运行包缺少模型读取模块 model_file。" : "Python 依赖导入或版本检查失败。";
                    case InstallFailureKind.RestartRequired:
                        return "Microsoft 运行库已安装，需要重启 Windows 后才能继续。";
                    case InstallFailureKind.Unsupported:
                        return UnsupportedArchitectureText();
                }
                string action = string.IsNullOrWhiteSpace(StageAction)
                    ? SetupSteps.FailedAction((int)Stage)
                    : StageAction;
                return action + "时，" + ReasonText() + "。";
            }
        }

        internal string RemedyText
        {
            get
            {
                switch (Kind)
                {
                    case InstallFailureKind.DownloadTimeout:
                    case InstallFailureKind.NameResolution:
                    case InstallFailureKind.DownloadInterrupted:
                        return "请检查网络连接，或换一个网络后重试。";
                    case InstallFailureKind.ProxyAuth:
                        return "请检查系统代理的用户名和密码，或暂时关闭代理后重试。";
                    case InstallFailureKind.Certificate:
                        return "请检查系统时间、代理或安全软件是否拦截了 HTTPS 连接。";
                    case InstallFailureKind.HttpUnauthorized:
                        return "请核对下载源的登录凭据和访问权限。代理认证失败对应 HTTP 407。";
                    case InstallFailureKind.MissingReleaseManifest:
                        return "请稍后重试，或选择已验证的官方版本。";
                    case InstallFailureKind.HttpNotFound:
                        return "请刷新版本列表，确认目标文件仍在该版本中。";
                    case InstallFailureKind.HttpForbidden:
                        return "请确认下载源允许访问该文件，检查仓库权限或切换下载源。";
                    case InstallFailureKind.HttpRateLimited:
                        return "请等待限流解除后重试，避免短时间内反复请求。";
                    case InstallFailureKind.HttpServerError:
                        return "下载站暂时不可用，请稍后重试或切换下载源。";
                    case InstallFailureKind.HashMismatch:
                        return "请重新下载。若校验仍失败，请切换到原始源并核对版本。";
                    case InstallFailureKind.DiskSpace:
                        return "请清理磁盘空间后重试。";
                    case InstallFailureKind.Permission:
                        return "请检查目标目录的写入权限，或换到当前用户可写的目录。";
                    case InstallFailureKind.InstallLocked:
                        return "请先关闭正在占用目标文件的程序，再重试。";
                    case InstallFailureKind.RestartRequired:
                        return "请重启 Windows 后再次打开配置向导。";
                    case InstallFailureKind.CorruptEnvironment:
                        return "请在配置向导中安装或修复环境。已有的 .venv 会保留。";
                    case InstallFailureKind.MissingFiles:
                        return "请重新解压 Basalt ZIP，或重试在线配置；详细信息见运行日志。";
                    case InstallFailureKind.ImportValidation:
                        return (RawDetail ?? "").Contains("No module named 'model_file'")
                            ? "请从同版本运行包补齐 tools/model_file.py，或在线修复运行包。"
                            : "查看日志中缺少的模块或版本要求，再用配置向导修复 Python 环境。";
                    case InstallFailureKind.CudaLoad:
                        return "请更新 NVIDIA 显卡驱动，或重试配置显卡加速组件。";
                    case InstallFailureKind.ProcessExit:
                        return "请打开运行日志查看安装工具的输出。";
                    case InstallFailureKind.OfflinePolicy:
                        return "请关闭该设置或预先下载所需文件后重试。";
                    case InstallFailureKind.Unsupported:
                        return SupportedArchitectureText();
                    case InstallFailureKind.StageTimeout:
                        return "请稍后重试；若反复超时，请打开运行日志查看详细输出。";
                    default:
                        return "请打开运行日志查看详细输出。";
                }
            }
        }

        private static string UnsupportedArchitectureText()
        {
            WindowsArchitectureKind os = WindowsArchitecture.CurrentOs;
            if (os == WindowsArchitectureKind.X64 || os == WindowsArchitectureKind.Arm64)
                return "需要 " + WindowsArchitecture.WindowsLabel(os) + "。";
            return "需要 Windows x64 或 Windows ARM64。";
        }

        private static string SupportedArchitectureText()
        {
            WindowsArchitectureKind os = WindowsArchitecture.CurrentOs;
            if (os == WindowsArchitectureKind.X64 || os == WindowsArchitectureKind.Arm64)
                return "请使用 " + WindowsArchitecture.WindowsLabel(os) + "。";
            return "请使用 Windows x64 或 Windows ARM64。";
        }

        private string ReasonText()
        {
            string where = DomainText();
            switch (Kind)
            {
                case InstallFailureKind.DownloadTimeout:
                    return "连接" + where + "超时";
                case InstallFailureKind.NameResolution:
                    return "无法解析" + where + "的域名";
                case InstallFailureKind.ProxyAuth:
                    return "代理认证失败";
                case InstallFailureKind.Certificate:
                    return "HTTPS 证书验证失败";
                case InstallFailureKind.HttpUnauthorized:
                    return "下载源要求身份验证（HTTP 401）";
                case InstallFailureKind.MissingReleaseManifest:
                    return "官方版本缺少签名清单，已停止安装";
                case InstallFailureKind.HttpNotFound:
                    return "下载源找不到目标文件（HTTP 404）";
                case InstallFailureKind.HttpForbidden:
                    return "下载请求被拒绝（HTTP 403）";
                case InstallFailureKind.HttpRateLimited:
                    return "请求过于频繁，已被限流（HTTP 429）";
                case InstallFailureKind.HttpServerError:
                    return "下载服务器返回错误（HTTP " + (HttpStatus > 0 ? HttpStatus : 500) + "）";
                case InstallFailureKind.DownloadInterrupted:
                    return "下载连接中断";
                case InstallFailureKind.HashMismatch:
                    return "下载的文件校验不通过";
                case InstallFailureKind.DiskSpace:
                    return "磁盘空间不足";
                case InstallFailureKind.Permission:
                    return "目录不可写";
                case InstallFailureKind.InstallLocked:
                    return "目标文件或安装目录正在使用中";
                case InstallFailureKind.RestartRequired:
                    return "Microsoft 运行库已安装，需要重启 Windows";
                case InstallFailureKind.CorruptEnvironment:
                    return "Python 环境缺少必要文件，需要修复";
                case InstallFailureKind.MissingFiles:
                    return "运行目录缺少 pyproject.toml 或 requirements.txt";
                case InstallFailureKind.ImportValidation:
                    return "导入检查没有通过";
                case InstallFailureKind.CudaLoad:
                    return "CUDA 库无法加载";
                case InstallFailureKind.ProcessExit:
                    return "安装工具执行失败（退出码 " + ExitCode + "）";
                case InstallFailureKind.OfflinePolicy:
                    return "uv 处于离线模式，无法下载所需文件";
                case InstallFailureKind.Unsupported:
                    return "系统不受支持";
                case InstallFailureKind.StageTimeout:
                    return "等待超时";
                default:
                    return "出现未归类的错误";
            }
        }

        private string DomainText()
        {
            string host = Domain ?? "";
            if (host.Length == 0) return "下载服务器";
            if (host.IndexOf("pypi", StringComparison.OrdinalIgnoreCase) >= 0 ||
                host.IndexOf("pythonhosted", StringComparison.OrdinalIgnoreCase) >= 0 ||
                host.IndexOf("tuna.tsinghua", StringComparison.OrdinalIgnoreCase) >= 0 ||
                host.IndexOf("ustc.edu", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "依赖下载站（PyPI）";
            }
            if (host.IndexOf("github", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "GitHub";
            }
            if (host.IndexOf("microsoft", StringComparison.OrdinalIgnoreCase) >= 0 ||
                host.IndexOf("aka.ms", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "Microsoft 下载服务器";
            }
            if (host.IndexOf("huggingface", StringComparison.OrdinalIgnoreCase) >= 0 ||
                host.IndexOf("hf-mirror", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "模型下载站";
            }
            return host;
        }

        internal string DiagnosticSummary()
        {
            var text = new StringBuilder();
            text.Append(PopupText);
            if (!string.IsNullOrWhiteSpace(RemedyText))
            {
                text.Append(" ").Append(RemedyText);
            }
            if (!string.IsNullOrWhiteSpace(Domain)) text.Append(" [").Append(Domain).Append(']');
            if (HttpStatus > 0) text.Append(" HTTP=").Append(HttpStatus);
            if (ExitCode != 0) text.Append(" exit=").Append(ExitCode);
            if (Attempts != null && Attempts.Length > 0)
            {
                text.Append(" 尝试: ").Append(string.Join("；", Attempts));
            }
            if (!string.IsNullOrWhiteSpace(RawDetail))
            {
                text.AppendLine();
                text.Append(RawDetail);
            }
            return text.ToString();
        }
    }

    internal static class InstallFailureClassifier
    {
        internal static InstallFailure Classify(Exception error, SetupStage stage)
        {
            var failure = new InstallFailure { Stage = stage };
            var setup = FindSetupException(error);
            if (setup != null)
            {
                failure.Kind = setup.Kind;
                failure.Stage = setup.Stage;
                failure.Domain = setup.Domain ?? "";
                failure.HttpStatus = setup.HttpStatus;
                failure.ExitCode = setup.ExitCode;
                failure.RawDetail = setup.Detail ?? "";
                failure.StageAction = ActionFor(setup.Stage, setup.Kind);
            }
            else
            {
                failure.Kind = DetectKind(error, stage);
                failure.StageAction = ActionFor(stage, failure.Kind);
            }

            var download = Find<DownloadFailedException>(error);
            if (download != null)
            {
                failure.Attempts = download.Attempts.ToArray();
                if (string.IsNullOrWhiteSpace(failure.Domain)) failure.Domain = download.Domain;
                if (failure.HttpStatus == 0) failure.HttpStatus = download.HttpStatus;
            }

            var web = Find<WebException>(error);
            if (web != null)
            {
                var response = web.Response as HttpWebResponse;
                if (response != null)
                {
                    failure.HttpStatus = (int)response.StatusCode;
                }
                if (string.IsNullOrWhiteSpace(failure.Domain) && web.Response != null)
                {
                    try
                    {
                        failure.Domain = web.Response.ResponseUri.Host;
                    }
                    catch
                    {
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(failure.RawDetail))
            {
                failure.RawDetail = BuildRaw(error);
            }
            failure.RawDetail = DiagnosticsLog.Redact(failure.RawDetail);
            return failure;
        }

        private static string ActionFor(SetupStage stage, InstallFailureKind kind)
        {
            bool download = kind == InstallFailureKind.DownloadTimeout ||
                kind == InstallFailureKind.NameResolution ||
                kind == InstallFailureKind.ProxyAuth ||
                kind == InstallFailureKind.Certificate ||
                kind == InstallFailureKind.HttpUnauthorized || kind == InstallFailureKind.HttpNotFound ||
                kind == InstallFailureKind.HttpForbidden ||
                kind == InstallFailureKind.HttpRateLimited ||
                kind == InstallFailureKind.HttpServerError ||
                kind == InstallFailureKind.DownloadInterrupted ||
                kind == InstallFailureKind.HashMismatch;
            bool install = kind == InstallFailureKind.ProcessExit ||
                kind == InstallFailureKind.RestartRequired ||
                kind == InstallFailureKind.Permission ||
                kind == InstallFailureKind.DiskSpace;
            switch (stage)
            {
                case SetupStage.VisualCpp:
                    return download ? "下载 VC++ 运行库" : (install ? "安装 VC++ 运行库" : "准备 VC++ 运行库");
                case SetupStage.Tool:
                    return download ? "下载环境安装工具" : "准备环境安装工具";
                case SetupStage.Python:
                    return download ? "下载 Python" : "创建 Python 环境";
                case SetupStage.Dependencies:
                    return download ? "下载 Python 依赖" : "安装 Python 依赖";
                case SetupStage.Cuda:
                    return download ? "下载显卡加速组件（cuBLAS）" : "安装 CUDA 组件";
                case SetupStage.Verify:
                    return "验证 Python 环境";
                case SetupStage.Save:
                    return "保存环境状态";
                default:
                    return "检查安装目录";
            }
        }

        private static InstallFailureKind HttpKind(int status)
        {
            switch (status)
            {
                case 401: return InstallFailureKind.HttpUnauthorized;
                case 403: return InstallFailureKind.HttpForbidden;
                case 404: return InstallFailureKind.HttpNotFound;
                case 407: return InstallFailureKind.ProxyAuth;
                case 429: return InstallFailureKind.HttpRateLimited;
                default: return status >= 500 && status <= 599 ? InstallFailureKind.HttpServerError : InstallFailureKind.Unknown;
            }
        }

        private static InstallFailureKind DetectKind(Exception error, SetupStage stage)
        {
            if (error == null) return InstallFailureKind.Unknown;
            if (Find<BasaltReleaseManifestMissingException>(error) != null) return InstallFailureKind.MissingReleaseManifest;

            var download = Find<DownloadFailedException>(error);
            Exception source = download != null && download.InnerException != null
                ? download.InnerException
                : error;

            if (download != null && download.HttpStatus > 0)
            {
                var http = HttpKind(download.HttpStatus);
                if (http != InstallFailureKind.Unknown) return http;
            }
            var auth = Find<AuthenticationException>(source);
            if (auth != null) return InstallFailureKind.Certificate;

            var web = Find<WebException>(source);
            if (web != null)
            {
                var response = web.Response as HttpWebResponse;
                if (response != null)
                {
                    var kind = HttpKind((int)response.StatusCode);
                    if (kind != InstallFailureKind.Unknown) return kind;
                }
                switch (web.Status)
                {
                    case WebExceptionStatus.Timeout:
                        return InstallFailureKind.DownloadTimeout;
                    case WebExceptionStatus.NameResolutionFailure:
                    case WebExceptionStatus.ProxyNameResolutionFailure:
                        return InstallFailureKind.NameResolution;
                    case WebExceptionStatus.TrustFailure:
                    case WebExceptionStatus.SecureChannelFailure:
                        return InstallFailureKind.Certificate;
                    case WebExceptionStatus.ReceiveFailure:
                    case WebExceptionStatus.ConnectionClosed:
                    case WebExceptionStatus.KeepAliveFailure:
                        return InstallFailureKind.DownloadInterrupted;
                    case WebExceptionStatus.ConnectFailure:
                        return stage == SetupStage.Verify
                            ? InstallFailureKind.StageTimeout
                            : InstallFailureKind.DownloadTimeout;
                }
            }

            var io = Find<IOException>(source);
            if (io != null)
            {
                int hr = io.HResult & 0xFFFF;
                if (hr == 0x27 || hr == 0x70 ||
                    io.Message.IndexOf("空间不足", StringComparison.Ordinal) >= 0 ||
                    io.Message.IndexOf("disk full", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return InstallFailureKind.DiskSpace;
                }
                if (hr == 0x20 || hr == 0x21)
                {
                    return InstallFailureKind.InstallLocked;
                }
            }

            if (Find<UnauthorizedAccessException>(source) != null)
            {
                return InstallFailureKind.Permission;
            }
            if (Find<EndOfStreamException>(error) != null) return InstallFailureKind.DownloadInterrupted;
            var invalid = Find<InvalidDataException>(error);
            if (invalid != null)
            {
                string message = invalid.Message ?? "";
                if (message.IndexOf("校验", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("SHA-256", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return InstallFailureKind.HashMismatch;
                }
                return InstallFailureKind.DownloadInterrupted;
            }
            if (Find<DllNotFoundException>(error) != null) return InstallFailureKind.CudaLoad;
            if (Find<BadImageFormatException>(error) != null) return InstallFailureKind.CudaLoad;
            if (Find<TimeoutException>(error) != null)
            {
                return InstallFailureKind.StageTimeout;
            }
            var fileMissing = Find<FileNotFoundException>(error);
            if (fileMissing != null)
            {
                if (stage == SetupStage.Python || stage == SetupStage.Verify)
                {
                    return InstallFailureKind.CorruptEnvironment;
                }
                if (stage == SetupStage.Check)
                {
                    string text = ((fileMissing.Message ?? "") + " " + (fileMissing.FileName ?? "")).ToLowerInvariant();
                    if (text.Contains("python") || text.Contains(".venv") || text.Contains("pyvenv") ||
                        text.Contains("tools") || text.Contains("serve") || text.Contains("basalt.exe"))
                    {
                        return InstallFailureKind.CorruptEnvironment;
                    }
                }
            }
            return InstallFailureKind.Unknown;
        }

        private static SetupException FindSetupException(Exception error)
        {
            for (Exception current = error; current != null; current = current.InnerException)
            {
                var setup = current as SetupException;
                if (setup != null) return setup;
            }
            return null;
        }

        private static T Find<T>(Exception error) where T : Exception
        {
            for (Exception current = error; current != null; current = current.InnerException)
            {
                var match = current as T;
                if (match != null) return match;
            }
            return null;
        }

        private static string BuildRaw(Exception error)
        {
            if (error == null) return "";
            var text = new StringBuilder();
            int depth = 0;
            for (Exception current = error; current != null && depth < 6;
                 current = current.InnerException, depth++)
            {
                text.Append(depth == 0 ? "" : "--> ").Append(current.GetType().Name)
                    .Append(": ").AppendLine(current.Message ?? "");
                var win32 = current as Win32Exception;
                if (win32 != null)
                {
                    text.Append("    Win32=").Append(win32.NativeErrorCode).AppendLine();
                }
            }
            return text.ToString();
        }

        /// <summary>
        /// Short notification line for the main window (no printed dialog).
        /// </summary>
        internal static string DescribeShort(Exception error)
        {
            InstallFailure failure = Classify(error, SetupStage.Check);
            return DiagnosticsLog.Redact(failure.PopupText);
        }
    }
}
