using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BasaltLauncher
{
    internal sealed class CloudflarePlatformSupport
    {
        internal bool Supported;
        internal WindowsArchitectureKind OsArchitecture;
        internal string AssetName = "";
        internal string DownloadUrl = "";
        internal string ExpectedSha256 = "";
        internal string Reason = "";
    }

    internal sealed class CloudflareConnectorStatus
    {
        internal bool PlatformSupported;
        internal string PlatformReason = "";
        internal bool Installed;
        internal bool Trusted;
        internal bool SystemCopy;
        internal string Version = CloudflareConnectorInstaller.PinnedVersion;
        internal string License = CloudflareConnectorInstaller.PinnedLicense;
        internal string ReleaseUrl = CloudflareConnectorInstaller.OfficialReleaseUrl;
        internal string DownloadUrl = "";
        internal string ExpectedSha256 = "";
        internal string InstallDirectory = "";
        internal string ExecutablePath = "";
        internal string VerificationDetail = "";
    }

    /// <summary>
    /// Discovers, verifies, downloads, and atomically installs the pinned official
    /// Cloudflare cloudflared binary into the application-managed user directory.
    /// Never trusts arbitrary binaries on PATH. Verifies SHA-256 and PE architecture
    /// against the pinned official release manifest before running or installing.
    /// </summary>
    internal static class CloudflareConnectorInstaller
    {
        // Verified directly against https://github.com/cloudflare/cloudflared/releases/tag/2026.12.2
        // Windows assets published by Cloudflare:
        //   cloudflared-windows-amd64.exe (SHA256: 6957105acaf646bd45a85f651057bde93738a7124dc41d6324f8abfe530a7264)
        //   cloudflared-windows-386.exe   (SHA256: 017709a6d7e6bebb1e6691a0e856002a78ba1431531a31495ce85a04c69305b1)
        // Note: Cloudflare does NOT publish a native Windows ARM64 binary in this release.
        internal const string PinnedVersion = "2026.12.2";
        internal const string PinnedLicense = "Apache-2.0";
        internal const string OfficialReleaseUrl =
            "https://github.com/cloudflare/cloudflared/releases/tag/2026.12.2";
        internal const string X64AssetName = "cloudflared-windows-amd64.exe";
        internal const string X64DownloadUrl =
            "https://github.com/cloudflare/cloudflared/releases/download/2026.12.2/cloudflared-windows-amd64.exe";
        internal const string X64ExpectedSha256 =
            "6957105acaf646bd45a85f651057bde93738a7124dc41d6324f8abfe530a7264";

        // Test seams (always null in production)
        internal static Func<WindowsArchitectureKind> PlatformOverrideForTests { get; set; }
        internal static string InstallDirectoryOverrideForTests { get; set; }
        internal static Func<string, string, Action<int, string>, CancellationToken, Task> DownloadOverrideForTests { get; set; }
        internal static string ExpectedSha256OverrideForTests { get; set; }

        internal static WindowsArchitectureKind CurrentOsArchitecture()
        {
            Func<WindowsArchitectureKind> fn = PlatformOverrideForTests;
            if (fn != null) return fn();
            return WindowsArchitecture.CurrentOs;
        }

        internal static string ManagedInstallDirectory()
        {
            if (!string.IsNullOrWhiteSpace(InstallDirectoryOverrideForTests))
            {
                return InstallDirectoryOverrideForTests;
            }
            try
            {
                string local = Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(local))
                {
                    return Path.Combine(local, "Basalt", "tools", "cloudflared");
                }
            }
            catch
            {
            }
            return Path.Combine(LauncherStorage.FallbackDirectory, "tools", "cloudflared");
        }

        internal static string ManagedExecutablePath()
        {
            return Path.Combine(ManagedInstallDirectory(), "cloudflared.exe");
        }

        internal static CloudflarePlatformSupport CheckPlatformSupport()
        {
            return CheckPlatformSupport(CurrentOsArchitecture());
        }

        internal static CloudflarePlatformSupport CheckPlatformSupport(WindowsArchitectureKind arch)
        {
            var result = new CloudflarePlatformSupport { OsArchitecture = arch };
            if (arch == WindowsArchitectureKind.X64)
            {
                result.Supported = true;
                result.AssetName = X64AssetName;
                result.DownloadUrl = X64DownloadUrl;
                result.ExpectedSha256 = string.IsNullOrWhiteSpace(ExpectedSha256OverrideForTests)
                    ? X64ExpectedSha256
                    : ExpectedSha256OverrideForTests.Trim().ToLowerInvariant();
                return result;
            }
            if (arch == WindowsArchitectureKind.Arm64)
            {
                result.Supported = false;
                result.Reason = UiLanguage.T(
                    "Cloudflare 官方尚未发布原生 Windows ARM64 版 cloudflared（已核对 2026.12.2 发行资产），当前设备暂不支持 Cloudflare 隧道；局域网共享仍可正常使用。",
                    "Cloudflare does not publish a native Windows ARM64 cloudflared binary (verified against release 2026.12.2). Cloudflare Tunnel is disabled on this device; LAN sharing remains available.");
                return result;
            }
            result.Supported = false;
            result.Reason = UiLanguage.T(
                "当前系统架构（" + WindowsArchitecture.WindowsLabel(arch) + "）暂不支持托管 Cloudflare 隧道组件。",
                "Managed Cloudflare Tunnel connector is not supported on " + WindowsArchitecture.WindowsLabel(arch) + ".");
            return result;
        }

        internal static string SystemPathOverrideForTests;

        private static IEnumerable<string> SystemCandidates()
        {
            if (!string.IsNullOrEmpty(InstallDirectoryOverrideForTests))
            {
                if (!string.IsNullOrEmpty(SystemPathOverrideForTests)) yield return SystemPathOverrideForTests;
                yield break;
            }
            foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                string root = Environment.GetFolderPath(folder);
                if (!string.IsNullOrEmpty(root)) yield return Path.Combine(root, "cloudflared", "cloudflared.exe");
            }
        }

        internal static bool HasCandidate()
        {
            if (File.Exists(ManagedExecutablePath())) return true;
            foreach (string path in SystemCandidates()) if (File.Exists(path)) return true;
            return false;
        }

        internal static CloudflareConnectorStatus InspectInstalled()
        {
            var managed = InspectManaged();
            if (!managed.PlatformSupported || managed.Trusted) return managed;
            var platform = CheckPlatformSupport();
            foreach (string path in SystemCandidates())
            {
                if (!File.Exists(path)) continue;
                string error;
                try { if (!VerifyBinaryFile(path, platform, out error)) continue; }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                managed.Installed = managed.Trusted = managed.SystemCopy = true;
                managed.ExecutablePath = path;
                managed.InstallDirectory = Path.GetDirectoryName(path);
                managed.VerificationDetail = UiLanguage.T("系统连接器的 SHA-256 与 PE 架构校验通过",
                    "System connector SHA-256 and PE architecture verified");
                break;
            }
            return managed;
        }

        private static CloudflareConnectorStatus InspectManaged()
        {
            CloudflarePlatformSupport platform = CheckPlatformSupport();
            string dir = ManagedInstallDirectory();
            string exePath = Path.Combine(dir, "cloudflared.exe");
            var status = new CloudflareConnectorStatus
            {
                PlatformSupported = platform.Supported,
                PlatformReason = platform.Reason,
                DownloadUrl = platform.DownloadUrl,
                ExpectedSha256 = platform.ExpectedSha256,
                InstallDirectory = dir,
                ExecutablePath = exePath
            };

            if (!platform.Supported)
            {
                status.VerificationDetail = platform.Reason;
                return status;
            }
            if (!File.Exists(exePath))
            {
                status.VerificationDetail = UiLanguage.T("尚未安装受信任组件", "Trusted connector not installed yet");
                return status;
            }

            status.Installed = true;
            string verifyError;
            if (VerifyBinaryFile(exePath, platform, out verifyError))
            {
                status.Trusted = true;
                status.VerificationDetail = UiLanguage.T(
                    "已校验官方 " + PinnedVersion + "（SHA-256 与 PE 架构通过）",
                    "Verified official " + PinnedVersion + " (SHA-256 & PE architecture matched)");
            }
            else
            {
                status.Trusted = false;
                status.VerificationDetail = verifyError;
            }
            return status;
        }

        internal static bool VerifyBinaryFile(string path, CloudflarePlatformSupport platform,
            out string error)
        {
            error = "";
            if (platform == null || !platform.Supported)
            {
                error = platform != null ? platform.Reason : "Unsupported platform";
                return false;
            }
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                error = UiLanguage.T("未找到 cloudflared 组件文件。", "cloudflared binary not found.");
                return false;
            }
            if (!WindowsArchitecture.IsExpectedPe(path, platform.OsArchitecture))
            {
                error = UiLanguage.T(
                    "组件文件不是有效的 " + WindowsArchitecture.WindowsLabel(platform.OsArchitecture) + " 可执行文件。",
                    "Connector file is not a valid " + WindowsArchitecture.WindowsLabel(platform.OsArchitecture) + " executable.");
                return false;
            }
            string actualSha = ComputeFileSha256(path);
            if (!string.Equals(actualSha, platform.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                error = UiLanguage.T(
                    "组件 SHA-256 校验不匹配，已拒绝运行。",
                    "Connector SHA-256 checksum mismatch; refused to run.");
                return false;
            }
            return true;
        }

        internal static async Task<CloudflareConnectorStatus> EnsureInstalledAsync(
            Action<int, string> progress, CancellationToken ct, bool reinstall = false)
        {
            // All downloads and replacements target Basalt's own directory.
            CloudflareConnectorStatus current = reinstall ? InspectManaged() : InspectInstalled();
            if (!current.PlatformSupported)
            {
                throw new NotSupportedException(current.PlatformReason);
            }
            if (current.Trusted && !reinstall)
            {
                ReportProgress(progress, 100, UiLanguage.T("已就绪", "Ready"));
                return current;
            }

            OfflineMode.AssertOutboundAllowed(
                UiLanguage.T("下载 cloudflared 组件", "download cloudflared connector"),
                current.DownloadUrl);

            CloudflarePlatformSupport platform = CheckPlatformSupport();
            string dir = current.InstallDirectory;
            Directory.CreateDirectory(dir);

            string tempFile = Path.Combine(dir, "cloudflared-" + Guid.NewGuid().ToString("N") + ".part");
            string backupFile = Path.Combine(dir, "cloudflared-" + Guid.NewGuid().ToString("N") + ".bak");
            bool backedUp = false;

            try
            {
                ct.ThrowIfCancellationRequested();
                ReportProgress(progress, 5, UiLanguage.T("正在下载 cloudflared " + PinnedVersion + "…",
                    "Downloading cloudflared " + PinnedVersion + "…"));

                Func<string, string, Action<int, string>, CancellationToken, Task> overrideDl =
                    DownloadOverrideForTests;
                using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                using (OfflineMode.RegisterActiveTask("cloudflared-download", linkedCts, null, false))
                {
                    if (overrideDl != null)
                    {
                        await overrideDl(platform.DownloadUrl, tempFile, progress, linkedCts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        await DownloadFileAsync(platform.DownloadUrl, tempFile, progress, linkedCts.Token).ConfigureAwait(false);
                    }
                }

                ct.ThrowIfCancellationRequested();
                ReportProgress(progress, 92, UiLanguage.T("正在校验 SHA-256 与文件架构…",
                    "Verifying SHA-256 and binary architecture…"));

                string verifyError;
                if (!VerifyBinaryFile(tempFile, platform, out verifyError))
                {
                    SafeDelete(tempFile);
                    throw new InvalidOperationException(verifyError);
                }

                ReportProgress(progress, 96, UiLanguage.T("正在安装组件…", "Installing connector…"));

                ct.ThrowIfCancellationRequested();
                string target = current.ExecutablePath;
                if (File.Exists(target))
                {
                    File.Replace(tempFile, target, backupFile);
                    backedUp = true;
                }
                else File.Move(tempFile, target);

                CloudflareConnectorStatus verified;
                try
                {
                    verified = InspectManaged();
                    if (!verified.Trusted) throw new InvalidOperationException(verified.VerificationDetail);
                }
                catch
                {
                    if (backedUp) File.Replace(backupFile, target, null);
                    throw;
                }
                WriteInstallManifest(dir, platform);
                if (backedUp) SafeDelete(backupFile);
                ReportProgress(progress, 100, UiLanguage.T("组件校验完成", "Connector verified"));
                DiagnosticsLog.Info(DiagnosticsArea.Config, "Cloudflare 隧道", "安装组件",
                    "cloudflared " + PinnedVersion + " 安装并校验通过：" + verified.ExecutablePath);
                return verified;
            }
            catch
            {
                SafeDelete(tempFile);
                if (backedUp && File.Exists(backupFile) && !File.Exists(current.ExecutablePath))
                {
                    try { File.Move(backupFile, current.ExecutablePath); } catch { }
                }
                throw;
            }
        }

        private static async Task DownloadFileAsync(string url, string destination,
            Action<int, string> progress, CancellationToken ct)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.UserAgent = "BasaltControlPanel";
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            request.AllowAutoRedirect = true;
            request.MaximumAutomaticRedirections = 5;

            using (ct.Register(delegate { try { request.Abort(); } catch { } }))
            using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
            using (Stream netStream = response.GetResponseStream())
            using (var fileStream = new FileStream(destination, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 65536, true))
            {
                if (netStream == null)
                    throw new IOException("Empty download response stream.");

                long total = response.ContentLength;
                byte[] buffer = new byte[65536];
                long downloaded = 0;
                int lastReported = -1;

                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    int read = await netStream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                    if (read <= 0) break;
                    await fileStream.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                    downloaded += read;
                    if (total > 0)
                    {
                        int pct = (int)Math.Min(90, Math.Max(5, (downloaded * 85L / total) + 5));
                        if (pct != lastReported)
                        {
                            lastReported = pct;
                            ReportProgress(progress, pct, UiLanguage.T(
                                "正在下载 cloudflared（" + pct + "%）…",
                                "Downloading cloudflared (" + pct + "%)…"));
                        }
                    }
                }
                await fileStream.FlushAsync(ct).ConfigureAwait(false);
            }
        }

        private static void WriteInstallManifest(string dir, CloudflarePlatformSupport platform)
        {
            try
            {
                string path = Path.Combine(dir, "manifest.json");
                string json = "{\n" +
                    "  \"version\": \"" + PinnedVersion + "\",\n" +
                    "  \"license\": \"" + PinnedLicense + "\",\n" +
                    "  \"asset\": \"" + platform.AssetName + "\",\n" +
                    "  \"sha256\": \"" + platform.ExpectedSha256 + "\",\n" +
                    "  \"source\": \"" + platform.DownloadUrl + "\",\n" +
                    "  \"installed_utc\": \"" + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\"\n" +
                    "}\n";
                File.WriteAllText(path, json, new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        internal static string ComputeFileSha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] hash = sha.ComputeHash(stream);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static void ReportProgress(Action<int, string> progress, int pct, string message)
        {
            if (progress == null) return;
            try { progress(pct, message ?? ""); } catch { }
        }

        private static void SafeDelete(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
