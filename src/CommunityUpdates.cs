using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    // The running engine chooses the repository. Never use repository URLs from
    // a local package, a saved preference, a redirect or a release response.
    internal static class CommunityUpdates
    {
        internal static string Repository(EngineChannelKind kind)
        {
            CommunityEngineRelease entry = CommunityEngineCatalog.Find(kind);
            if (entry == null || entry.Channel != kind ||
                !entry.RepositoryUrl.StartsWith("https://github.com/", StringComparison.Ordinal))
                throw new InvalidDataException("无法确认社区引擎的更新来源。");
            return entry.RepositoryUrl;
        }

        internal static Version VersionOf(EngineChannelKind kind, string text)
        {
            if (kind == EngineChannelKind.BasaltAmpereNext)
            {
                Match nm = Regex.Match((text ?? "").Trim(),
                    @"^(?:Basalt[\s_-]*Ampere[\s_-]*Next[\s_-]+)?v?(\d+\.\d+\.\d+)(?:-(alpha|beta|rc)(?:\.|(?<=rc))(\d+))?$",
                    RegexOptions.IgnoreCase);
                if (!nm.Success) throw new InvalidDataException("无法识别社区版本号：" + text);
                int rev = 9999;
                if (nm.Groups[2].Success && nm.Groups[3].Success)
                {
                    int preNum;
                    if (!int.TryParse(nm.Groups[3].Value, out preNum) || preNum < 0 || preNum > 999)
                        throw new InvalidDataException("无法识别社区版本号：" + text);
                    string stage = nm.Groups[2].Value.ToLowerInvariant();
                    rev = stage == "alpha" ? preNum : (stage == "beta" ? 1000 + preNum : 5000 + preNum);
                }
                Version nextResult;
                if (!Version.TryParse(nm.Groups[1].Value + "." + rev, out nextResult))
                    throw new InvalidDataException("无法识别社区版本号：" + text);
                return nextResult;
            }
            string pattern = kind == EngineChannelKind.BasaltAmpere
                ? @"^(?:Basalt[\s_-]*Ampere[\s_-]+)?v?(\d+\.\d+\.\d+)(?:-ampere\.(\d+))?$"
                : kind == EngineChannelKind.BasaltAda
                ? @"^(?:Basalt[\s_-]*Ada[\s_-]+)?v?(\d+\.\d+\.\d+)(?:-ada\.(\d+))?$"
                : @"^(?:Basalt[\s_-]*RTX[\s_-]?40[\s_-]+)?v?(\d+\.\d+\.\d+)$";
            Match m = Regex.Match((text ?? "").Trim(), pattern, RegexOptions.IgnoreCase);
            Version result;
            if (!m.Success || !Version.TryParse(m.Groups[1].Value + "." +
                (m.Groups[2].Success ? m.Groups[2].Value : "0"), out result))
                throw new InvalidDataException("无法识别社区版本号：" + text);
            return result;
        }

        private static string CatalogAuthor(EngineChannelKind kind)
        {
            CommunityEngineRelease entry = CommunityEngineCatalog.Find(kind);
            return entry != null && !string.IsNullOrWhiteSpace(entry.Author) ? entry.Author : EngineChannelSnapshot.KindLabel(kind);
        }

        internal static string InstalledTag(EngineChannelSnapshot channel)
        {
            if (channel.Authentication == "community-record" && !string.IsNullOrEmpty(channel.SourceTag))
                return channel.SourceTag;
            return channel.DisplayVersion;
        }

        internal static string ShortDisplayTag(EngineChannelKind kind, string tag)
        {
            string value = (tag ?? "").Trim();
            if (value.Length == 0) return "";
            if (kind == EngineChannelKind.BasaltRtx40)
            {
                value = Regex.Replace(value, @"^Basalt[\s_-]*RTX[\s_-]?40[\s_-]+", "", RegexOptions.IgnoreCase).Trim();
            }
            else if (kind == EngineChannelKind.BasaltAmpereNext)
            {
                value = Regex.Replace(value, @"^Basalt[\s_-]*Ampere[\s_-]*Next[\s_-]+", "", RegexOptions.IgnoreCase).Trim();
            }
            else if (kind == EngineChannelKind.BasaltAmpere)
            {
                value = Regex.Replace(value, @"^Basalt[\s_-]*Ampere[\s_-]+", "", RegexOptions.IgnoreCase).Trim();
            }
            else if (kind == EngineChannelKind.BasaltAda)
            {
                value = Regex.Replace(value, @"^Basalt[\s_-]*Ada[\s_-]+", "", RegexOptions.IgnoreCase).Trim();
            }
            return value;
        }

        internal static string ProbePackage(CommunityEngineRelease release, string exe, string package, string python)
        {
            EngineProbeResult probe = EngineChannelDetector.ProbeVersion(exe, package, python);
            if (!probe.Started || probe.TimedOut || !probe.ExitOk)
                throw new InvalidDataException("无法验证社区引擎版本。");
            foreach (var kind in EngineChannelDetector.ClassifyOutputChannels(probe.Combined))
                if (kind != release.Channel)
                    throw new InvalidDataException("更新包与当前引擎来源不一致。");
            string raw = EngineChannelDetector.ExtractRawVersion(probe.Combined);
            Version detected = VersionOf(release.Channel, raw);
            Version expected = VersionOf(release.Channel, release.Tag);
            if (detected.ToString(3) != expected.ToString(3) ||
                (raw.IndexOf('-') >= 0 && detected != expected))
                throw new InvalidDataException("社区引擎版本与下载信息不一致。");
            return detected.ToString(3);
        }

        internal static CommunityEngineRelease Latest(EngineChannelKind kind, CancellationToken cancel)
        {
            OfflineMode.AssertOutboundAllowed("检查社区引擎更新", Repository(kind));
            string repo = Repository(kind);
            BasaltUpdateChecker.ConfigureTls();
            return DownloadRetry.Run(delegate { return LatestOnce(kind, repo, cancel); }, cancel);
        }

        private static CommunityEngineRelease LatestOnce(EngineChannelKind kind, string repo,
            CancellationToken cancel)
        {
            try
            {
                return LatestFromApi(kind, repo, cancel);
            }
            catch (Exception)
            {
                cancel.ThrowIfCancellationRequested();
                return LatestFromWeb(kind, repo, cancel);
            }
        }

        private static CommunityEngineRelease LatestFromApi(EngineChannelKind kind, string repo,
            CancellationToken cancel)
        {
            string url = "https://api.github.com/repos/" + repo.Substring("https://github.com/".Length) + "/releases/latest";
            OfflineMode.AssertOutboundAllowed("检查社区引擎更新", url);
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "Basalt-Control-Panel";
            req.AllowAutoRedirect = false;
            req.Timeout = req.ReadWriteTimeout = 20000;
            cancel.ThrowIfCancellationRequested();
            using (cancel.Register(req.Abort))
            using (var response = (HttpWebResponse)req.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream()))
                return Parse(kind, reader.ReadToEnd());
        }

        private static CommunityEngineRelease LatestFromWeb(EngineChannelKind kind, string repo,
            CancellationToken cancel)
        {
            string repoPath = repo.Substring("https://github.com".Length);
            string tagPrefix = repo + "/releases/tag/";
            string relTagPrefix = repoPath + "/releases/tag/";
            OfflineMode.AssertOutboundAllowed("检查社区引擎发布页", repo + "/releases/latest");
            var req = (HttpWebRequest)WebRequest.Create(repo + "/releases/latest");
            req.UserAgent = "Basalt-Control-Panel";
            req.AllowAutoRedirect = false;
            req.Timeout = req.ReadWriteTimeout = 20000;
            string location;
            cancel.ThrowIfCancellationRequested();
            using (cancel.Register(req.Abort))
            using (var response = (HttpWebResponse)req.GetResponse())
            {
                location = (response.Headers["Location"] ?? "").Trim();
            }
            string tag;
            if (location.StartsWith(tagPrefix, StringComparison.OrdinalIgnoreCase))
                tag = location.Substring(tagPrefix.Length);
            else if (location.StartsWith(relTagPrefix, StringComparison.OrdinalIgnoreCase))
                tag = location.Substring(relTagPrefix.Length);
            else
                throw new InvalidDataException("无法从社区发布页确认最新版本标签。");
            int cut = tag.IndexOfAny(new[] { '?', '#', '/' });
            if (cut >= 0) tag = tag.Substring(0, cut);
            tag = Uri.UnescapeDataString(tag).Trim();
            ValidateTag(kind, tag);

            string assetsUrl = repo + "/releases/expanded_assets/" + Uri.EscapeDataString(tag);
            var assetsReq = (HttpWebRequest)WebRequest.Create(assetsUrl);
            assetsReq.UserAgent = "Basalt-Control-Panel";
            assetsReq.AllowAutoRedirect = false;
            assetsReq.Timeout = assetsReq.ReadWriteTimeout = 20000;
            cancel.ThrowIfCancellationRequested();
            using (cancel.Register(assetsReq.Abort))
            using (var response = (HttpWebResponse)assetsReq.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream()))
                return ParseExpandedAssets(kind, tag, reader.ReadToEnd());
        }

        private static string ExpectedAssetName(EngineChannelKind kind, string tag)
        {
            if (kind == EngineChannelKind.BasaltAmpereNext)
                return "Basalt-Ampere-Next-" + tag + "-windows-x64.zip";
            return "basalt-" + (kind == EngineChannelKind.BasaltAda || kind == EngineChannelKind.BasaltAmpere
                ? tag : "rtx40-" + tag.Substring("Basalt-RTX40-".Length)) + "-windows-x64.zip";
        }

        private static void ValidateTag(EngineChannelKind kind, string tag)
        {
            string pattern = kind == EngineChannelKind.BasaltAmpereNext
                ? @"\Av\d+\.\d+\.\d+(?:-(?:alpha\.|beta\.|rc\.?)\d+)?\z"
                : kind == EngineChannelKind.BasaltAmpere
                ? @"\Av\d+\.\d+\.\d+-ampere\.\d+\z"
                : kind == EngineChannelKind.BasaltAda
                ? @"\Av\d+\.\d+\.\d+-ada\.\d+\z"
                : @"\ABasalt-RTX40-v\d+\.\d+\.\d+\z";
            if (!Regex.IsMatch(tag ?? "", pattern))
                throw new InvalidDataException("发布版本与当前社区引擎不匹配。");
            VersionOf(kind, tag);
        }

        internal static CommunityEngineRelease ParseExpandedAssets(EngineChannelKind kind,
            string tag, string html)
        {
            string repo = Repository(kind);
            ValidateTag(kind, tag);
            string name = ExpectedAssetName(kind, tag);
            string repoPath = repo.Substring("https://github.com".Length);
            string expectedHref = repoPath + "/releases/download/" +
                Uri.EscapeDataString(tag) + "/" + Uri.EscapeDataString(name);
            string[] items = Regex.Split(html ?? "", @"<li\b", RegexOptions.IgnoreCase);
            for (int i = 0; i < items.Length; i++)
            {
                string block = items[i];
                int closeLi = block.IndexOf("</li>", StringComparison.OrdinalIgnoreCase);
                if (closeLi >= 0) block = block.Substring(0, closeLi);
                if (block.IndexOf("href=\"" + expectedHref + "\"", StringComparison.Ordinal) < 0 &&
                    block.IndexOf("href='" + expectedHref + "'", StringComparison.Ordinal) < 0)
                    continue;
                MatchCollection digests = Regex.Matches(block, @"sha256:([0-9a-fA-F]{64})");
                if (digests.Count == 0) break;
                string sha = digests[0].Groups[1].Value.ToLowerInvariant();
                for (int j = 1; j < digests.Count; j++)
                {
                    if (!string.Equals(digests[j].Groups[1].Value, sha, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("社区安装包摘要存在冲突，已拒绝更新。");
                }
                return new CommunityEngineRelease
                {
                    Channel = kind,
                    Author = CatalogAuthor(kind),
                    RepositoryUrl = repo,
                    Tag = tag,
                    AssetName = name,
                    Size = 0,
                    Sha256 = sha
                };
            }
            throw new InvalidDataException("未找到可校验的 Windows x64 社区安装包。");
        }

        internal static CommunityEngineRelease Parse(EngineChannelKind kind, string json)
        {
            string repo = Repository(kind);
            var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            string tag = Convert.ToString(data["tag_name"]);
            if (Convert.ToBoolean(data["draft"]) || Convert.ToBoolean(data["prerelease"]))
                throw new InvalidDataException("此版本尚未正式发布。");
            ValidateTag(kind, tag);
            DateTime? publishedAt = null;
            object rawPublished;
            DateTime parsedPublished;
            if (data.TryGetValue("published_at", out rawPublished) &&
                DateTime.TryParse(Convert.ToString(rawPublished), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                    out parsedPublished))
            {
                publishedAt = parsedPublished;
            }
            string name = ExpectedAssetName(kind, tag);
            foreach (Dictionary<string, object> file in (IEnumerable)data["assets"])
            {
                if (!string.Equals(Convert.ToString(file["name"]), name, StringComparison.Ordinal)) continue;
                object digest;
                if (!file.TryGetValue("digest", out digest) ||
                    !Regex.IsMatch(Convert.ToString(digest), "^sha256:[0-9a-fA-F]{64}$")) break;
                var release = new CommunityEngineRelease {
                    Channel = kind, Author = CatalogAuthor(kind), RepositoryUrl = repo, Tag = tag, AssetName = name,
                    Size = Convert.ToInt64(file["size"]), Sha256 = Convert.ToString(digest).Substring(7),
                    PublishedAt = publishedAt
                };
                if (release.Size > 0 && release.DownloadUrl == Convert.ToString(file["browser_download_url"]))
                    return release;
            }
            throw new InvalidDataException("未找到可校验的 Windows x64 社区安装包。");
        }
    }
}
