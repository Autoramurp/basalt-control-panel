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
            string pattern = kind == EngineChannelKind.BasaltAda
                ? @"^v?(\d+\.\d+\.\d+)(?:-ada\.(\d+))?$"
                : @"^(?:Basalt-RTX40-)?v?(\d+\.\d+\.\d+)$";
            Match m = Regex.Match((text ?? "").Trim(), pattern, RegexOptions.IgnoreCase);
            Version result;
            if (!m.Success || !Version.TryParse(m.Groups[1].Value + "." +
                (m.Groups[2].Success ? m.Groups[2].Value : "0"), out result))
                throw new InvalidDataException("无法识别社区版本号：" + text);
            return result;
        }

        internal static string InstalledTag(EngineChannelSnapshot channel)
        {
            if (channel.Authentication == "community-record" && !string.IsNullOrEmpty(channel.SourceTag))
                return channel.SourceTag;
            return channel.DisplayVersion;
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
                (raw.IndexOf("-ada.", StringComparison.OrdinalIgnoreCase) >= 0 && detected != expected))
                throw new InvalidDataException("社区引擎版本与下载信息不一致。");
            return detected.ToString(3);
        }

        internal static CommunityEngineRelease Latest(EngineChannelKind kind, CancellationToken cancel)
        {
            string repo = Repository(kind);
            BasaltUpdateChecker.ConfigureTls();
            return DownloadRetry.Run(delegate { return LatestOnce(kind, repo, cancel); }, cancel);
        }

        private static CommunityEngineRelease LatestOnce(EngineChannelKind kind, string repo,
            CancellationToken cancel)
        {
            string url = "https://api.github.com/repos/" + repo.Substring("https://github.com/".Length) + "/releases/latest";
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

        internal static CommunityEngineRelease Parse(EngineChannelKind kind, string json)
        {
            string repo = Repository(kind);
            var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            string tag = Convert.ToString(data["tag_name"]);
            if (Convert.ToBoolean(data["draft"]) || Convert.ToBoolean(data["prerelease"]))
                throw new InvalidDataException("此版本尚未正式发布。");
            if (!Regex.IsMatch(tag, kind == EngineChannelKind.BasaltAda
                ? @"\Av\d+\.\d+\.\d+-ada\.\d+\z" : @"\ABasalt-RTX40-v\d+\.\d+\.\d+\z"))
                throw new InvalidDataException("发布版本与当前社区引擎不匹配。");
            VersionOf(kind, tag);
            string name = "basalt-" + (kind == EngineChannelKind.BasaltAda ?
                tag : "rtx40-" + tag.Substring("Basalt-RTX40-".Length)) + "-windows-x64.zip";
            foreach (Dictionary<string, object> file in (IEnumerable)data["assets"])
            {
                if (!string.Equals(Convert.ToString(file["name"]), name, StringComparison.Ordinal)) continue;
                object digest;
                if (!file.TryGetValue("digest", out digest) ||
                    !Regex.IsMatch(Convert.ToString(digest), "^sha256:[0-9a-fA-F]{64}$")) break;
                var release = new CommunityEngineRelease {
                    Channel = kind, RepositoryUrl = repo, Tag = tag, AssetName = name,
                    Size = Convert.ToInt64(file["size"]), Sha256 = Convert.ToString(digest).Substring(7)
                };
                if (release.Size > 0 && release.DownloadUrl == Convert.ToString(file["browser_download_url"]))
                    return release;
            }
            throw new InvalidDataException("未找到可校验的 Windows x64 社区安装包。");
        }
    }
}
