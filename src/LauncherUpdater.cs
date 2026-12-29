using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BasaltLauncher
{
    internal sealed class LauncherManualUpdateException : InvalidOperationException
    {
        internal LauncherManualUpdateException(string message) : base(message)
        {
        }

        internal LauncherManualUpdateException(string message, Exception inner)
            : base(message, inner)
        {
        }
    }

    internal sealed class LauncherPreparedUpdate
    {
        public string Tag = "";
        public string FilePath = "";
        public string FileName = "";
        public string StagingDirectory = "";
        public string Sha256 = "";
        public long ExpectedSize;
        public WindowsArchitectureKind Architecture = WindowsArchitectureKind.Unknown;
        public LauncherInstallKind Kind = LauncherInstallKind.Installer;
        public bool IsInstaller;
        public string ExecutablePath = "";
        public string ExpectedInstallDirectory = "";

        public void Cleanup()
        {
            if (string.IsNullOrWhiteSpace(StagingDirectory))
            {
                return;
            }
            try
            {
                if (Directory.Exists(StagingDirectory))
                {
                    Directory.Delete(StagingDirectory, true);
                }
            }
            catch
            {
            }
        }
    }

    internal static class LauncherUpdater
    {
        internal static LauncherPreparedUpdate Prepare(
            LauncherReleaseInfo release,
            string executablePath,
            Action<int, long, long> progress,
            Action<string> status,
            CancellationToken cancel = default(CancellationToken))
        {
            OfflineMode.AssertOutboundAllowed("下载控制台更新", release == null ? "" : release.Tag);
            if (release == null || string.IsNullOrWhiteSpace(release.Tag))
            {
                throw new InvalidOperationException("更新信息不完整");
            }
            cancel.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(executablePath))
            {
                try
                {
                    executablePath = Assembly.GetExecutingAssembly().Location;
                }
                catch
                {
                    executablePath = "";
                }
            }
            try
            {
                executablePath = Path.GetFullPath(executablePath);
            }
            catch
            {
            }
            LauncherUpdateTarget target = LauncherUpdateTarget.Resolve(executablePath);
            if (target.ManualInstallRequired || target.ManualMigrationRequired ||
                !string.IsNullOrWhiteSpace(target.Error))
            {
                throw new LauncherManualUpdateException(target.Error);
            }
            LauncherAssetSelection selection = LauncherUpdateChecker.SelectAsset(release, target);
            if (!selection.Success)
            {
                throw new InvalidOperationException(selection.Error);
            }

            if (status != null) status("正在获取控制台更新信息…");
            string checksums;
            try
            {
                checksums = LauncherUpdateChecker.FetchChecksums(selection.ChecksumsUrl);
            }
            catch (WebException ex)
            {
                cancel.ThrowIfCancellationRequested();
                var response = ex.Response as HttpWebResponse;
                if (response != null && response.StatusCode == HttpStatusCode.NotFound)
                {
                    throw new InvalidOperationException(
                        "该版本缺少 SHA256SUMS.txt，无法校验更新包，已保留当前版本", ex);
                }
                throw new InvalidOperationException("无法读取控制台更新的校验文件，已保留当前版本", ex);
            }
            string expected = LauncherUpdateChecker.FindChecksum(checksums, selection.FileName);
            if (string.IsNullOrWhiteSpace(expected))
            {
                throw new InvalidOperationException(
                    "SHA256SUMS.txt 中没有目标更新包的校验值，已取消更新");
            }

            string url = selection.Url;
            string fileName = selection.FileName;
            string staging = Path.Combine(
                Path.GetTempPath(),
                "basalt-launcher-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            string targetPath = Path.Combine(staging, fileName);

            try
            {
                string operationId = DiagnosticsLog.BeginOperation(DiagnosticsArea.Update,
                    "控制台更新", release.Tag + " · " + url);
                try
                {
                    if (status != null) status("正在下载控制台更新包…");
                    DownloadRetry.Run(delegate
                    {
                        DownloadFile(url, targetPath, selection.SizeKnown ? selection.ExpectedSize : 0,
                            progress, cancel);
                        return true;
                    }, cancel);
                    cancel.ThrowIfCancellationRequested();

                    if (status != null) status("正在校验控制台更新包…");
                    VerifyDownloadedFile(selection, checksums, targetPath);
                    string actual = ComputeSha256(targetPath);

                    DiagnosticsLog.EndOperation(operationId, true,
                        "控制台更新包已下载并校验：" + fileName);
                    return new LauncherPreparedUpdate
                    {
                        Tag = release.Tag,
                        FilePath = targetPath,
                        FileName = fileName,
                        StagingDirectory = staging,
                        Sha256 = actual,
                        ExpectedSize = selection.ExpectedSize,
                        Architecture = selection.Architecture,
                        Kind = selection.Kind,
                        IsInstaller = selection.Kind == LauncherInstallKind.Installer,
                        ExecutablePath = executablePath,
                        ExpectedInstallDirectory = target.Kind == LauncherInstallKind.Installer
                            ? target.InstallDirectory : ""
                    };
                }
                catch (OperationCanceledException)
                {
                    DiagnosticsLog.EndOperation(operationId, false,
                        "用户停止下载控制台更新包：" + fileName);
                    throw;
                }
                catch (Exception ex)
                {
                    DiagnosticsLog.Error(DiagnosticsArea.Update, "控制台更新", fileName,
                        ex.Message, ex, FileDownloader.HostOf(url), "", "", operationId);
                    DiagnosticsLog.EndOperation(operationId, false,
                        "控制台更新包下载失败：" + fileName);
                    throw;
                }
            }
            catch
            {
                try
                {
                    if (Directory.Exists(staging))
                    {
                        Directory.Delete(staging, true);
                    }
                }
                catch
                {
                }
                throw;
            }
        }

        internal static void StartInstaller(LauncherPreparedUpdate prepared)
        {
            if (prepared == null || !File.Exists(prepared.FilePath))
            {
                throw new InvalidOperationException("安装包不存在");
            }
            VerifyPreparedFile(prepared);
            if (!prepared.IsInstaller || prepared.Kind != LauncherInstallKind.Installer)
            {
                throw new LauncherManualUpdateException(
                    "更新包类型与当前安装方式不一致，已取消自动安装；请手动下载安装包。");
            }
            string executablePath = prepared.ExecutablePath;
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                try { executablePath = Assembly.GetExecutingAssembly().Location; }
                catch { executablePath = ""; }
            }
            LauncherInstallationInspection inspection =
                LauncherInstallDetector.Inspect(executablePath);
            LauncherUpdateTarget current = VerifyStartTarget(prepared, inspection);
            string arguments = BuildInstallerArguments(current.InstallDirectory);
            var start = new ProcessStartInfo(prepared.FilePath)
            {
                UseShellExecute = true,
                Arguments = arguments
            };
            Process.Start(start);
        }

        /// <summary>
        /// Pure pre-install re-verification: the same classifier used for the
        /// update check and download must still confirm the same installed
        /// architecture and exact directory before any installer is launched.
        /// </summary>
        internal static LauncherUpdateTarget VerifyStartTarget(
            LauncherPreparedUpdate prepared,
            LauncherInstallationInspection inspection)
        {
            if (prepared == null || !prepared.IsInstaller ||
                prepared.Kind != LauncherInstallKind.Installer)
            {
                throw new LauncherManualUpdateException(
                    "更新包不是安装版更新包，已取消自动安装；请手动下载安装包。");
            }
            LauncherUpdateTarget current =
                LauncherUpdateTarget.ResolveFromInspection(inspection);
            if (inspection == null || !inspection.IsInstalled ||
                !string.IsNullOrWhiteSpace(current.Error) ||
                current.Kind != LauncherInstallKind.Installer)
            {
                string reason = current.Error;
                if (string.IsNullOrWhiteSpace(reason) && inspection != null)
                {
                    reason = inspection.Message;
                }
                if (string.IsNullOrWhiteSpace(reason))
                {
                    reason = "无法确认当前目录仍是已登记的安装版。";
                }
                throw new LauncherManualUpdateException(
                    "安装前复验未通过：" + reason + " 已取消自动安装，请手动下载安装包。");
            }
            if (current.Architecture != prepared.Architecture)
            {
                throw new LauncherManualUpdateException(
                    "安装前复验发现系统架构或安装包架构已变化，已取消自动安装；请手动下载安装包。");
            }
            string expectedDirectory;
            string currentDirectory;
            if (!LauncherInstallClassifier.TryNormalizeDirectory(
                    prepared.ExpectedInstallDirectory, out expectedDirectory) ||
                !LauncherInstallClassifier.TryNormalizeDirectory(
                    current.InstallDirectory, out currentDirectory) ||
                !string.Equals(expectedDirectory, currentDirectory,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new LauncherManualUpdateException(
                    "安装前复验发现当前程序目录与下载更新时不一致，已取消自动安装；请手动下载安装包。");
            }
            return current;
        }

        internal static string BuildInstallerArguments(string installDirectory)
        {
            string normalized;
            if (!LauncherInstallClassifier.TryNormalizeDirectory(
                    installDirectory, out normalized))
            {
                throw new LauncherManualUpdateException(
                    "已确认的安装目录无效，已取消自动安装；请手动下载安装包。");
            }
            if (normalized.EndsWith(
                    Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            {
                throw new LauncherManualUpdateException(
                    "安装目录不能是磁盘根目录，已取消自动安装；请手动下载安装包。");
            }
            return "/SILENT /NORESTART /CLOSEAPPLICATIONS /DIR=\"" + normalized + "\"";
        }

        internal static void StartPortableSwap(LauncherPreparedUpdate prepared, string currentExe)
        {
            if (prepared == null || !File.Exists(prepared.FilePath))
            {
                throw new InvalidOperationException("便携版更新包不存在");
            }
            if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe))
            {
                throw new InvalidOperationException("找不到当前控制台程序");
            }
            VerifyPreparedFile(prepared);
            if (prepared.Kind != LauncherInstallKind.Portable)
            {
                throw new LauncherManualUpdateException(
                    "更新包类型与当前便携版不一致，已取消自动更新；请手动下载便携版更新包。");
            }
            LauncherInstallationInspection inspection =
                LauncherInstallDetector.Inspect(currentExe);
            LauncherUpdateTarget current =
                LauncherUpdateTarget.ResolveFromInspection(inspection);
            if (!inspection.IsPortable || !string.IsNullOrWhiteSpace(current.Error) ||
                current.Kind != LauncherInstallKind.Portable ||
                current.Architecture != prepared.Architecture)
            {
                throw new LauncherManualUpdateException(
                    "安装前复验发现当前控制台已不是原便携版副本，已取消自动替换；请手动下载更新包。");
            }

            string script = Path.Combine(prepared.StagingDirectory, "apply-update.ps1");
            string content = string.Join("\r\n", new[]
            {
                "param([int]$WaitPid, [string]$Source, [string]$Target, [string]$Sha256)",
                "$ErrorActionPreference = 'Stop'",
                "try {",
                "    for ($i = 0; $i -lt 120; $i++) {",
                "        if (-not (Get-Process -Id $WaitPid -ErrorAction SilentlyContinue)) { break }",
                "        Start-Sleep -Milliseconds 500",
                "    }",
                "    if (-not (Test-Path -LiteralPath $Source)) { exit 2 }",
                "    $actual = (Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash.ToLowerInvariant()",
                "    if ($actual -ne $Sha256.ToLowerInvariant()) { exit 3 }",
                "    $new = $Target + '.new'",
                "    $backup = $Target + '.old'",
                "    Copy-Item -LiteralPath $Source -Destination $new -Force",
                "    if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Force }",
                "    for ($i = 0; $i -lt 60; $i++) {",
                "        try {",
                "            if (Test-Path -LiteralPath $Target) { Move-Item -LiteralPath $Target -Destination $backup -Force }",
                "            Move-Item -LiteralPath $new -Destination $Target -Force",
                "            break",
                "        } catch {",
                "            if ((Test-Path -LiteralPath $backup) -and -not (Test-Path -LiteralPath $Target)) {",
                "                Move-Item -LiteralPath $backup -Destination $Target -Force",
                "            }",
                "            Start-Sleep -Milliseconds 500",
                "        }",
                "    }",
                "    if (-not (Test-Path -LiteralPath $Target)) {",
                "        if (Test-Path -LiteralPath $backup) { Move-Item -LiteralPath $backup -Destination $Target -Force }",
                "        exit 4",
                "    }",
                "    Start-Process -FilePath $Target -WorkingDirectory (Split-Path -Parent $Target)",
                "    if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Force }",
                "    if (Test-Path -LiteralPath $Source) { Remove-Item -LiteralPath $Source -Force }",
                "} finally {",
                "    Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue",
                "}",
                ""
            });
            File.WriteAllText(script, content, new UTF8Encoding(true));

            var start = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = "-NoProfile -ExecutionPolicy Bypass -File " + Quote(script) +
                    " -WaitPid " + Process.GetCurrentProcess().Id +
                    " -Source " + Quote(prepared.FilePath) +
                    " -Target " + Quote(currentExe) +
                    " -Sha256 " + prepared.Sha256
            };
            Process.Start(start);
        }

        /// <summary>
        /// Verifies a downloaded launcher installer against the release asset
        /// size and the exact SHA256SUMS.txt entry. Kept internal and pure so
        /// the same rules are exercised by local release simulations.
        /// </summary>
        internal static void VerifyDownloadedFile(LauncherAssetSelection selection,
            string checksums, string filePath)
        {
            if (selection == null || string.IsNullOrWhiteSpace(selection.FileName))
            {
                throw new InvalidOperationException("控制台更新包信息不完整，已取消更新");
            }
            if (!File.Exists(filePath))
            {
                throw new InvalidOperationException("控制台更新包不存在，已取消更新");
            }
            if (selection.SizeKnown &&
                new FileInfo(filePath).Length != selection.ExpectedSize)
            {
                throw new InvalidOperationException(
                    "控制台更新包大小与发布信息不一致，已取消更新");
            }
            string expected = LauncherUpdateChecker.FindChecksum(checksums, selection.FileName);
            if (string.IsNullOrWhiteSpace(expected))
            {
                throw new InvalidOperationException(
                    "SHA256SUMS.txt 中没有目标更新包的校验值，已取消更新");
            }
            string actual = ComputeSha256(filePath);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "控制台更新包校验失败（SHA-256 不匹配），已取消更新");
            }
        }

        private static void VerifyPreparedFile(LauncherPreparedUpdate prepared)
        {
            if (string.IsNullOrWhiteSpace(prepared.Sha256))
            {
                throw new InvalidOperationException("更新包缺少校验信息");
            }
            string actual = ComputeSha256(prepared.FilePath);
            if (!string.Equals(actual, prepared.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("更新包在安装前发生变化，已取消更新");
            }
            if (prepared.ExpectedSize > 0 && new FileInfo(prepared.FilePath).Length != prepared.ExpectedSize)
            {
                throw new InvalidOperationException("更新包大小发生变化，已取消更新");
            }
            if (prepared.Architecture != WindowsArchitectureKind.X64 &&
                prepared.Architecture != WindowsArchitectureKind.Arm64)
            {
                throw new InvalidOperationException("更新包目标架构无效，已取消更新");
            }
            if (prepared.Architecture != WindowsArchitecture.CurrentOs)
            {
                throw new InvalidOperationException("更新包架构与当前系统原生架构不匹配，已取消更新");
            }
        }

        private static string Quote(string value)
        {
            return "\"" + (value ?? "").Replace("\"", "\\\"") + "\"";
        }

        private static string ComputeSha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(stream);
                var text = new StringBuilder(hash.Length * 2);
                foreach (byte value in hash)
                {
                    text.Append(value.ToString("x2"));
                }
                return text.ToString();
            }
        }

        private static void DownloadFile(
            string url,
            string target,
            long expectedSize,
            Action<int, long, long> progress,
            CancellationToken cancel)
        {
            OfflineMode.AssertOutboundAllowed("下载控制台更新包", url);
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Basalt-Control-Panel/" + LauncherUpdateChecker.CurrentVersion;
            request.AllowAutoRedirect = true;
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;

            cancel.ThrowIfCancellationRequested();
            using (cancel.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var input = response.GetResponseStream())
            using (var output = new FileStream(target + ".part", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                long total = response.ContentLength > 0 ? response.ContentLength : expectedSize;
                if (expectedSize > 0 && response.ContentLength > 0 &&
                    response.ContentLength != expectedSize)
                {
                    throw new InvalidOperationException(
                        "控制台更新包大小与发布信息不一致，已取消更新");
                }
                long received = 0;
                byte[] buffer = new byte[81920];
                int read;
                int lastPercent = -1;
                long lastReport = Environment.TickCount;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    received += read;
                    if (expectedSize > 0 && received > expectedSize)
                    {
                        throw new InvalidOperationException(
                            "控制台更新包超出发布大小，已取消更新");
                    }
                    int percent = total > 0 ? (int)Math.Min(100, received * 100 / total) : -1;
                    // Report on percent changes and at least every 400 ms so the
                    // panel can show speed and raise the slow-download reminder.
                    int now = Environment.TickCount;
                    if (progress != null && (percent != lastPercent || now - lastReport >= 400))
                    {
                        lastPercent = percent;
                        lastReport = now;
                        progress(percent, received, total);
                    }
                }
            }

            cancel.ThrowIfCancellationRequested();
            if (File.Exists(target))
            {
                File.Delete(target);
            }
            File.Move(target + ".part", target);
        }
    }
}