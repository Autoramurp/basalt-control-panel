using System.Threading;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    internal enum LauncherInstallKind
    {
        Installer,
        Portable
    }

    internal sealed class LauncherReleaseAsset
    {
        public string Name = "";
        public string Url = "";
        public long Size;
        public bool Synthesized;
    }

    internal sealed class LauncherUpdateTarget
    {
        public WindowsArchitectureKind Architecture = WindowsArchitectureKind.Unknown;
        public LauncherInstallKind Kind = LauncherInstallKind.Installer;
        public LauncherInstallationState InstallationState = LauncherInstallationState.Unconfirmed;
        public string InstallDirectory = "";
        public bool ManualMigrationRequired;
        public bool ManualInstallRequired;
        public string Error = "";

        /// <summary>
        /// Single live entry point shared by update checks, download preparation
        /// and pre-install re-verification.
        /// </summary>
        internal static LauncherUpdateTarget Resolve(string executablePath)
        {
            return ResolveFromInspection(LauncherInstallDetector.Inspect(executablePath));
        }

        /// <summary>Classification-only entry for deterministic tests.</summary>
        internal static LauncherUpdateTarget ResolveFromEvidence(LauncherInstallEvidence evidence)
        {
            return ResolveFromInspection(LauncherInstallClassifier.Classify(evidence));
        }

        internal static LauncherUpdateTarget ResolveFromInspection(
            LauncherInstallationInspection inspection)
        {
            var target = new LauncherUpdateTarget();
            if (inspection == null)
            {
                target.Error = "无法确认当前控制台的安装状态；已停用自动更新，请手动下载安装包。";
                target.ManualInstallRequired = true;
                return target;
            }
            WindowsArchitectureSnapshot snapshot = inspection.Snapshot;
            target.Architecture = snapshot == null
                ? WindowsArchitectureKind.Unknown : snapshot.Os;
            target.InstallationState = inspection.State;
            target.Kind = inspection.IsPortable
                ? LauncherInstallKind.Portable : LauncherInstallKind.Installer;
            target.InstallDirectory = inspection.IsInstalled
                ? inspection.InstallDirectory : "";

            if (inspection.RequiresManualInstall)
            {
                target.Error = string.IsNullOrWhiteSpace(inspection.Message)
                    ? "无法确认当前控制台的安装状态；已停用自动更新，请手动下载安装包。"
                    : inspection.Message;
                target.ManualInstallRequired = true;
                return target;
            }
            if (target.Architecture == WindowsArchitectureKind.Unknown)
            {
                target.Error = "无法识别 Windows 原生架构，已保留当前版本";
                target.ManualInstallRequired = true;
                return target;
            }
            if (target.Architecture == WindowsArchitectureKind.X86)
            {
                target.Error = "控制台更新仅支持 Windows x64 与 Windows ARM64，已保留当前版本";
                target.ManualInstallRequired = true;
                return target;
            }
            if (target.Kind == LauncherInstallKind.Portable)
            {
                target.ManualMigrationRequired = true;
                target.ManualInstallRequired = true;
                target.Error = target.Architecture == WindowsArchitectureKind.Arm64
                    ? "正式发布不提供便携版控制台；请下载 ARM64 安装包手动迁移，现有配置、历史、模型和运行目录不会被删除。"
                    : "正式发布仅提供安装包，不再提供 x64 便携版自动更新；请下载 x64 安装包手动迁移，现有配置、历史、模型和运行目录不会被删除。";
                return target;
            }
            if (target.Architecture == WindowsArchitectureKind.Arm64)
            {
                if (snapshot.Package != WindowsArchitectureKind.Arm64)
                {
                    target.ManualMigrationRequired = true;
                    target.ManualInstallRequired = true;
                    target.Error = "检测到 ARM64 上的旧版 x64 安装。旧程序无法自动切换架构，请手动下载并运行 BasaltControlPanel-Install-版本-arm64.exe 完成一次性迁移；现有配置、历史、模型和运行目录不会被删除。";
                    return target;
                }
            }
            else if (target.Architecture == WindowsArchitectureKind.X64)
            {
                if (snapshot.Package == WindowsArchitectureKind.Arm64)
                {
                    target.Error = "检测到架构不匹配的安装包，已保留当前版本；请重新安装对应架构的安装包。";
                    target.ManualInstallRequired = true;
                    return target;
                }
            }
            return target;
        }
    }

    internal sealed class LauncherAssetSelection
    {
        public bool Success;
        public string Error = "";
        public string Tag = "";
        public string Version = "";
        public string FileName = "";
        public string Url = "";
        public string ChecksumsUrl = "";
        public long ExpectedSize;
        public bool SizeKnown = true;
        public WindowsArchitectureKind Architecture = WindowsArchitectureKind.Unknown;
        public LauncherInstallKind Kind = LauncherInstallKind.Installer;
    }

    internal sealed class LauncherReleaseInfo
    {
        public string Tag = "";
        public string Url = "";
        public string SetupUrl = "";
        public string PortableUrl = "";
        public string ChecksumsUrl = "";
        public long SetupSize;
        public long PortableSize;
        public DateTime? PublishedAt;
        public bool HasAssetList;
        public readonly List<LauncherReleaseAsset> Assets = new List<LauncherReleaseAsset>();

        /// <summary>
        /// Release page for this tag. The page body is the changelog, so the
        /// client only needs the link and never has to store a summary.
        /// </summary>
        public string NotesUrl
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Url))
                {
                    return Url;
                }
                string tag = (Tag ?? "").Trim();
                return string.IsNullOrWhiteSpace(tag)
                    ? LauncherUpdateChecker.RepositoryUrl + "/releases"
                    : LauncherUpdateChecker.RepositoryUrl + "/releases/tag/" +
                      Uri.EscapeDataString(tag);
            }
        }

        /// <summary>
        /// Page fallback has no asset list, so the exact target filename is
        /// derived from the tag and architecture. API responses with an asset
        /// list are never filled in this way: a missing asset stays missing.
        /// </summary>
        public void FillAssetUrls(LauncherUpdateTarget target)
        {
            if (string.IsNullOrWhiteSpace(Tag) || HasAssetList) return;
            string version = Tag.TrimStart('v', 'V');
            string baseUrl = LauncherUpdateChecker.RepositoryUrl + "/releases/download/" +
                Uri.EscapeDataString(Tag) + "/";
            if (string.IsNullOrWhiteSpace(ChecksumsUrl))
            {
                ChecksumsUrl = baseUrl + "SHA256SUMS.txt";
            }
            if (target == null || !string.IsNullOrWhiteSpace(target.Error)) return;
            string fileName;
            string error;
            if (!LauncherUpdateChecker.TryExpectedFileName(target, version, out fileName, out error))
                return;
            if (Assets.Count == 0)
            {
                Assets.Add(new LauncherReleaseAsset
                {
                    Name = fileName,
                    Url = baseUrl + fileName,
                    Size = 0,
                    Synthesized = true
                });
            }
        }

        public void FillAssetUrls()
        {
            var target = new LauncherUpdateTarget
            {
                Architecture = WindowsArchitecture.CurrentOs,
                Kind = LauncherInstallKind.Installer
            };
            FillAssetUrls(target);
        }
    }

    /// <summary>
    /// Checks the public Basalt Control Panel repository for a newer release.
    /// The API is tried first; the public releases page is used when the
    /// anonymous GitHub API quota is exhausted. Asset selection is exact and
    /// architecture-specific; it never falls back to another architecture.
    /// </summary>
    internal static class LauncherUpdateChecker
    {
        internal const string RepositoryUrl = "https://github.com/Autoramurp/basalt-control-panel";
        private const string LatestApi = "https://api.github.com/repos/Autoramurp/basalt-control-panel/releases/latest";
        private static readonly Regex VersionPattern = new Regex(
            @"^[0-9]+\.[0-9]+\.[0-9]+(?:[-+][0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant);

        internal static string CurrentVersion
        {
            get
            {
                Version version = typeof(LauncherUpdateChecker).Assembly.GetName().Version;
                if (version == null)
                {
                    return "3.1.32";
                }
                return version.Major + "." + version.Minor + "." + Math.Max(0, version.Build);
            }
        }

        internal static LauncherReleaseInfo FetchLatestRelease(CancellationToken cancel = default(CancellationToken))
        {
            var target = new LauncherUpdateTarget
            {
                Architecture = WindowsArchitecture.CurrentOs,
                Kind = LauncherInstallKind.Installer
            };
            return FetchLatestRelease(target, cancel);
        }

        internal static LauncherReleaseInfo FetchLatestRelease(LauncherUpdateTarget target,
            CancellationToken cancel = default(CancellationToken))
        {
            OfflineMode.AssertOutboundAllowed("检查控制台更新", LatestApi);
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Exception apiError = null;
            try
            {
                string json = FetchText(LatestApi, "application/vnd.github+json", cancel);
                LauncherReleaseInfo fromApi = ParseRelease(json);
                if (fromApi != null && !string.IsNullOrWhiteSpace(fromApi.Tag))
                {
                    if (!fromApi.HasAssetList)
                    {
                        fromApi.FillAssetUrls(target);
                    }
                    return fromApi;
                }
            }
            catch (Exception ex)
            {
                cancel.ThrowIfCancellationRequested();
                apiError = ex;
            }

            try
            {
                LauncherReleaseInfo release = FetchLatestFromPage(cancel);
                if (release != null)
                {
                    release.FillAssetUrls(target);
                    return release;
                }
            }
            catch (Exception ex)
            {
                cancel.ThrowIfCancellationRequested();
                throw new InvalidOperationException("无法读取控制台更新信息", apiError ?? ex);
            }

            throw new InvalidOperationException("无法读取控制台更新信息", apiError);
        }

        internal static LauncherReleaseInfo ParseRelease(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            var serializer = new JavaScriptSerializer();
            var root = serializer.DeserializeObject(json) as Dictionary<string, object>;
            if (root == null)
            {
                return null;
            }

            DateTimeOffset publishedOffset;
            DateTime? publishedAt = DateTimeOffset.TryParse(
                Convert.ToString(root.ContainsKey("published_at") ? root["published_at"] : ""),
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out publishedOffset)
                ? publishedOffset.UtcDateTime
                : (DateTime?)null;

            var release = new LauncherReleaseInfo
            {
                Tag = (Convert.ToString(root.ContainsKey("tag_name") ? root["tag_name"] : "") ?? "").Trim(),
                Url = (Convert.ToString(root.ContainsKey("html_url") ? root["html_url"] : "") ?? "")
                    .Replace("\\/", "/"),
                PublishedAt = publishedAt
            };

            object assetsValue;
            if (root.TryGetValue("assets", out assetsValue))
            {
                var assets = assetsValue as object[];
                if (assets != null)
                {
                    release.HasAssetList = true;
                    foreach (object item in assets)
                    {
                        var asset = item as Dictionary<string, object>;
                        if (asset == null)
                        {
                            continue;
                        }
                        string name = Convert.ToString(asset.ContainsKey("name") ? asset["name"] : "") ?? "";
                        string url = (Convert.ToString(asset.ContainsKey("browser_download_url")
                            ? asset["browser_download_url"] : "") ?? "").Replace("\\/", "/");
                        long size;
                        long.TryParse(Convert.ToString(asset.ContainsKey("size") ? asset["size"] : "0"),
                            NumberStyles.Integer, CultureInfo.InvariantCulture, out size);
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                        {
                            continue;
                        }
                        release.Assets.Add(new LauncherReleaseAsset
                        {
                            Name = name.Trim(),
                            Url = url.Trim(),
                            Size = size
                        });
                    }
                }
            }
            return release;
        }

        private static LauncherReleaseInfo FetchLatestFromPage(CancellationToken cancel)
        {
            return DownloadRetry.Run(delegate { return FetchLatestFromPageOnce(cancel); }, cancel);
        }

        private static LauncherReleaseInfo FetchLatestFromPageOnce(CancellationToken cancel)
        {
            OfflineMode.AssertOutboundAllowed("检查控制台更新", RepositoryUrl + "/releases/latest");
            var request = (HttpWebRequest)WebRequest.Create(RepositoryUrl + "/releases/latest");
            request.UserAgent = "Basalt-Control-Panel/" + CurrentVersion;
            request.Accept = "text/html,application/xhtml+xml";
            request.AllowAutoRedirect = true;
            request.Timeout = 8000;
            request.ReadWriteTimeout = 8000;

            cancel.ThrowIfCancellationRequested();
            using (cancel.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                string finalUrl = response.ResponseUri == null ? "" : response.ResponseUri.AbsoluteUri;
                Match tag = Regex.Match(finalUrl, "/releases/tag/([^/?#]+)");
                if (tag.Success)
                {
                    return new LauncherReleaseInfo
                    {
                        Tag = Uri.UnescapeDataString(tag.Groups[1].Value),
                        Url = finalUrl
                    };
                }

                using (var stream = response.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string html = reader.ReadToEnd();
                    Match link = Regex.Match(html,
                        "href=\"/Autoramurp/basalt-control-panel/releases/tag/([^\"]+)\"",
                        RegexOptions.IgnoreCase);
                    if (link.Success)
                    {
                        string value = Uri.UnescapeDataString(link.Groups[1].Value);
                        return new LauncherReleaseInfo
                        {
                            Tag = value,
                            Url = RepositoryUrl + "/releases/tag/" + Uri.EscapeDataString(value)
                        };
                    }
                }
            }
            return null;
        }

        internal static bool TryExpectedFileName(LauncherUpdateTarget target, string version,
            out string fileName, out string error)
        {
            fileName = "";
            error = "";
            if (target == null || !string.IsNullOrWhiteSpace(target.Error))
            {
                error = target == null ? "缺少更新目标架构" : target.Error;
                return false;
            }
            if (string.IsNullOrWhiteSpace(version) || !VersionPattern.IsMatch(version))
            {
                error = "发布版本号格式无效";
                return false;
            }
            if (target.Kind == LauncherInstallKind.Portable)
            {
                error = target.Architecture == WindowsArchitectureKind.Arm64
                    ? "正式发布不提供便携版控制台；请使用 ARM64 安装包手动迁移。"
                    : "正式发布仅提供安装包，不提供 x64 便携版自动更新；请手动下载 x64 安装包迁移。";
                return false;
            }
            if (target.Architecture == WindowsArchitectureKind.X64)
            {
                // The historical x64 installer keeps its old name so old x64
                // clients can still discover and download the update.
                fileName = "BasaltControlPanel-Setup-" + version + ".exe";
                return true;
            }
            if (target.Architecture == WindowsArchitectureKind.Arm64)
            {
                fileName = "BasaltControlPanel-Install-" + version + "-arm64.exe";
                return true;
            }
            error = "无法为未知架构选择控制台更新";
            return false;
        }

        internal static LauncherAssetSelection SelectAsset(LauncherReleaseInfo release,
            LauncherUpdateTarget target)
        {
            var selection = new LauncherAssetSelection();
            if (release == null)
            {
                selection.Error = "更新信息为空";
                return selection;
            }
            if (target == null || !string.IsNullOrWhiteSpace(target.Error))
            {
                selection.Error = target == null ? "缺少更新目标架构" : target.Error;
                return selection;
            }
            string tag = (release.Tag ?? "").Trim();
            if (tag.Length == 0)
            {
                selection.Error = "发布信息缺少版本标签";
                return selection;
            }
            string version = tag.StartsWith("v", StringComparison.OrdinalIgnoreCase)
                ? tag.Substring(1) : tag;
            string expectedName;
            string expectedError;
            if (!TryExpectedFileName(target, version, out expectedName, out expectedError))
            {
                selection.Error = expectedError;
                return selection;
            }
            selection.Tag = tag;
            selection.Version = version;
            selection.FileName = expectedName;
            selection.Architecture = target.Architecture;
            selection.Kind = target.Kind;

            LauncherReleaseAsset checksumAsset = null;
            foreach (LauncherReleaseAsset asset in release.Assets)
            {
                if (asset == null) continue;
                if (string.Equals(asset.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    if (checksumAsset != null)
                    {
                        selection.Error = "更新资产列表包含重复的 SHA256SUMS.txt";
                        return selection;
                    }
                    checksumAsset = asset;
                }
            }
            if (checksumAsset != null)
            {
                if (!IsValidAssetUrl(checksumAsset.Url, tag, "SHA256SUMS.txt"))
                {
                    selection.Error = "SHA256SUMS.txt 下载地址无效";
                    return selection;
                }
                selection.ChecksumsUrl = checksumAsset.Url;
            }
            else if (!string.IsNullOrWhiteSpace(release.ChecksumsUrl))
            {
                if (!IsValidAssetUrl(release.ChecksumsUrl, tag, "SHA256SUMS.txt"))
                {
                    selection.Error = "SHA256SUMS.txt 下载地址无效";
                    return selection;
                }
                selection.ChecksumsUrl = release.ChecksumsUrl;
            }
            else if (!release.HasAssetList)
            {
                // Page fallback: derive the official checksum URL as well.
                selection.ChecksumsUrl = RepositoryUrl + "/releases/download/" +
                    Uri.EscapeDataString(tag) + "/SHA256SUMS.txt";
            }
            if (string.IsNullOrWhiteSpace(selection.ChecksumsUrl))
            {
                selection.Error = "更新缺少 SHA256SUMS.txt，无法校验安装包";
                return selection;
            }

            LauncherReleaseAsset match = null;
            foreach (LauncherReleaseAsset asset in release.Assets)
            {
                if (asset == null) continue;
                if (!string.Equals(asset.Name, expectedName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (match != null)
                {
                    selection.Error = "更新资产列表包含重复的目标安装包";
                    return selection;
                }
                match = asset;
            }
            if (match == null)
            {
                string archLabel = target.Architecture == WindowsArchitectureKind.Arm64
                    ? "Windows ARM64" : "Windows x64";
                selection.Error = "该版本缺少适用于当前版本（" + version + "）和架构（" +
                    archLabel + "）的更新安装包，已保留当前版本";
                return selection;
            }
            if (target.Architecture == WindowsArchitectureKind.Arm64 &&
                (match.Name.IndexOf("Setup", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 match.Name.IndexOf("portable", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                selection.Error = "ARM64 更新包名称无效，已保留当前版本";
                return selection;
            }
            if (!match.Synthesized && match.Size <= 0)
            {
                selection.Error = "更新安装包大小信息无效，已保留当前版本";
                return selection;
            }
            if (!IsValidAssetUrl(match.Url, tag, expectedName))
            {
                selection.Error = "更新安装包下载地址与目标文件名不匹配";
                return selection;
            }
            selection.Url = match.Url;
            selection.ExpectedSize = match.Size;
            selection.SizeKnown = !match.Synthesized && match.Size > 0;
            selection.Success = true;
            return selection;
        }

        private static bool IsTrustedAssetHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            return string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host, "github-releases.githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsValidAssetUrl(string url, string tag, string fileName)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
            if (!IsTrustedAssetHost(uri.Host)) return false;
            string last = "";
            try
            {
                string path = Uri.UnescapeDataString(uri.AbsolutePath);
                int slash = path.LastIndexOf('/');
                last = slash >= 0 ? path.Substring(slash + 1) : path;
            }
            catch
            {
                return false;
            }
            if (!string.Equals(last, fileName, StringComparison.OrdinalIgnoreCase))
                return false;
            string decodedPath = uri.AbsolutePath;
            try { decodedPath = Uri.UnescapeDataString(uri.AbsolutePath); } catch { }
            const string marker = "/releases/download/";
            int index = decodedPath.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index >= 0)
            {
                string rest = decodedPath.Substring(index + marker.Length);
                int slash = rest.IndexOf('/');
                string urlTag = slash >= 0 ? rest.Substring(0, slash) : rest;
                if (!string.Equals(urlTag, tag, StringComparison.Ordinal)) return false;
            }
            return true;
        }

        internal static string FetchChecksums(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return "";
            }
            OfflineMode.AssertOutboundAllowed("获取控制台校验文件", url);
            return FetchText(url, "text/plain");
        }

        internal static string FindChecksum(string checksums, string fileName)
        {
            if (string.IsNullOrWhiteSpace(checksums) || string.IsNullOrWhiteSpace(fileName))
            {
                return "";
            }
            string found = "";
            string[] lines = checksums.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length < 67) continue;
                string hash = line.Substring(0, 64);
                if (!BasaltReleaseManifestVerifier.IsSha256(hash)) continue;
                string rest = line.Substring(64).TrimStart();
                if (rest.StartsWith("*", StringComparison.Ordinal)) rest = rest.Substring(1);
                if (!string.Equals(rest, fileName, StringComparison.Ordinal)) continue;
                string normalized = hash.ToLowerInvariant();
                if (found.Length > 0 && found != normalized) return "";
                found = normalized;
            }
            return found;
        }

        private static string FetchText(string url, string accept, CancellationToken cancel = default(CancellationToken))
        {
            return DownloadRetry.Run(delegate { return FetchTextOnce(url, accept, cancel); }, cancel);
        }

        private static string FetchTextOnce(string url, string accept, CancellationToken cancel)
        {
            OfflineMode.AssertOutboundAllowed("读取更新信息", url);
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Basalt-Control-Panel/" + CurrentVersion;
            request.Accept = accept;
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;

            cancel.ThrowIfCancellationRequested();
            using (cancel.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }
    }
}