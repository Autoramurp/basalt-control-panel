using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BasaltLauncher
{
    internal sealed class LauncherPreparedUpdate
    {
        public string Tag = "";
        public string FilePath = "";
        public string FileName = "";
        public string StagingDirectory = "";
        public string Sha256 = "";
        public bool IsInstaller;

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
            bool installedCopy,
            Action<int, long, long> progress,
            Action<string> status,
            CancellationToken cancel = default(CancellationToken))
        {
            if (release == null || string.IsNullOrWhiteSpace(release.Tag))
            {
                throw new InvalidOperationException("更新信息不完整");
            }
            cancel.ThrowIfCancellationRequested();

            string preferred = installedCopy
                ? (string.IsNullOrWhiteSpace(release.SetupUrl) ? release.PortableUrl : release.SetupUrl)
                : (string.IsNullOrWhiteSpace(release.PortableUrl) ? release.SetupUrl : release.PortableUrl);
            string alternate = string.Equals(preferred, release.SetupUrl, StringComparison.OrdinalIgnoreCase)
                ? release.PortableUrl
                : release.SetupUrl;
            if (string.IsNullOrWhiteSpace(preferred))
            {
                throw new InvalidOperationException("这个版本没有可下载的安装包");
            }

            if (status != null) status("正在获取控制台更新信息…");
            string checksums = LauncherUpdateChecker.FetchChecksums(release.ChecksumsUrl);
            string url = preferred;
            string fileName = FileNameFromUrl(url);
            string expected = LauncherUpdateChecker.FindChecksum(checksums, fileName);
            if (string.IsNullOrWhiteSpace(expected) && !string.IsNullOrWhiteSpace(alternate))
            {
                string alternateName = FileNameFromUrl(alternate);
                string alternateHash = LauncherUpdateChecker.FindChecksum(checksums, alternateName);
                if (!string.IsNullOrWhiteSpace(alternateHash))
                {
                    url = alternate;
                    fileName = alternateName;
                    expected = alternateHash;
                }
            }
            if (string.IsNullOrWhiteSpace(fileName))
            {
                throw new InvalidOperationException("更新包文件名无效");
            }
            if (string.IsNullOrWhiteSpace(expected))
            {
                throw new InvalidOperationException(
                    "更新包没有提供 SHA-256 校验值，已取消更新");
            }

            string staging = Path.Combine(
                Path.GetTempPath(),
                "basalt-launcher-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            string target = Path.Combine(staging, fileName);

            try
            {
                string operationId = DiagnosticsLog.BeginOperation(DiagnosticsArea.Update,
                    "控制台更新", release.Tag + " · " + url);
                try
                {
                    if (status != null) status("正在下载控制台更新包…");
                    DownloadFile(url, target, progress, cancel);
                    cancel.ThrowIfCancellationRequested();

                    if (status != null) status("正在校验控制台更新包…");
                    string actual = ComputeSha256(target);
                    if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            "控制台更新包校验失败（SHA-256 不匹配），已取消更新");
                    }

                    DiagnosticsLog.EndOperation(operationId, true,
                        "控制台更新包已下载并校验：" + fileName);
                    return new LauncherPreparedUpdate
                    {
                        Tag = release.Tag,
                        FilePath = target,
                        FileName = fileName,
                        StagingDirectory = staging,
                        Sha256 = actual,
                        IsInstaller = !string.IsNullOrWhiteSpace(release.SetupUrl) &&
                            url.Equals(release.SetupUrl, StringComparison.OrdinalIgnoreCase)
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
            var start = new ProcessStartInfo(prepared.FilePath)
            {
                UseShellExecute = true,
                Arguments = "/SILENT /NORESTART /CLOSEAPPLICATIONS"
            };
            Process.Start(start);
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

            string script = Path.Combine(prepared.StagingDirectory, "apply-update.ps1");
            string content = string.Join("\r\n", new[]
            {
                "param([int]$WaitPid, [string]$Source, [string]$Target)",
                "$ErrorActionPreference = 'SilentlyContinue'",
                "for ($i = 0; $i -lt 120; $i++) {",
                "    if (-not (Get-Process -Id $WaitPid -ErrorAction SilentlyContinue)) { break }",
                "    Start-Sleep -Milliseconds 500",
                "}",
                "for ($i = 0; $i -lt 60; $i++) {",
                "    try {",
                "        Copy-Item -LiteralPath $Source -Destination $Target -Force -ErrorAction Stop",
                "        break",
                "    } catch {",
                "        Start-Sleep -Milliseconds 500",
                "    }",
                "}",
                "Start-Process -FilePath $Target -WorkingDirectory (Split-Path -Parent $Target)",
                "Remove-Item -LiteralPath $Source -Force",
                "Remove-Item -LiteralPath $PSCommandPath -Force",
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
                    " -Target " + Quote(currentExe)
            };
            Process.Start(start);
        }

        private static string FileNameFromUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return "";
            }
            try
            {
                return Path.GetFileName(Uri.UnescapeDataString(new Uri(url).AbsolutePath));
            }
            catch
            {
                return "";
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
            Action<int, long, long> progress,
            CancellationToken cancel)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Basalt-Control-Panel/" + LauncherUpdateChecker.CurrentVersion;
            request.AllowAutoRedirect = true;
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;

            using (var response = (HttpWebResponse)request.GetResponse())
            using (var input = response.GetResponseStream())
            using (var output = new FileStream(target + ".part", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                long total = response.ContentLength;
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
