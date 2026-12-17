using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    internal sealed class BasaltReleaseManifestAsset
    {
        internal string Name = "";
        internal string Platform = "";
        internal long Size;
        internal string Sha256 = "";
        internal string CudaVersion = "";
    }

    internal sealed class BasaltReleaseManifest
    {
        internal int Schema;
        internal string Version = "";
        internal string Tag = "";
        internal int MinDriver;
        internal readonly List<BasaltReleaseManifestAsset> Assets =
            new List<BasaltReleaseManifestAsset>();
    }

    /// <summary>
    /// Parses and verifies the upstream signed release.json. Asset selection is
    /// exact by platform and filename; no fallback to a different architecture
    /// or a fuzzy name match is allowed.
    /// </summary>
    internal static class BasaltReleaseManifestVerifier
    {
        internal static bool TryVerifyAndParse(byte[] manifestBytes, string signatureText,
            out BasaltReleaseManifest manifest, out string error)
        {
            manifest = null;
            error = "";
            string signatureError;
            if (!MiniSign.Verify(manifestBytes, signatureText,
                MiniSign.BasaltReleasePublicKey, out signatureError))
            {
                error = "发布清单签名验证失败：" + signatureError;
                return false;
            }
            try
            {
                string json = Encoding.UTF8.GetString(manifestBytes);
                var serializer = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                var root = serializer.Deserialize<Dictionary<string, object>>(json);
                if (root == null)
                {
                    error = "发布清单内容为空";
                    return false;
                }
                var parsed = new BasaltReleaseManifest();
                parsed.Schema = IntValue(root, "schema");
                parsed.Version = StringValue(root, "version").Trim();
                parsed.Tag = StringValue(root, "tag").Trim();
                parsed.MinDriver = IntValue(root, "min_driver");
                if (parsed.Schema != 1)
                {
                    error = "不支持的发布清单版本：" + parsed.Schema;
                    return false;
                }
                if (parsed.Version.Length == 0 || parsed.Tag.Length == 0)
                {
                    error = "发布清单缺少版本或标签";
                    return false;
                }
                if (parsed.MinDriver <= 0)
                {
                    error = "发布清单缺少最低驱动版本";
                    return false;
                }
                object assetsObject;
                if (!root.TryGetValue("assets", out assetsObject))
                {
                    error = "发布清单缺少资产列表";
                    return false;
                }
                var assets = assetsObject as System.Collections.IEnumerable;
                if (assets == null || assets is string)
                {
                    error = "发布清单资产列表格式无效";
                    return false;
                }
                foreach (object item in assets)
                {
                    var row = item as Dictionary<string, object>;
                    if (row == null)
                    {
                        error = "发布清单资产条目格式无效";
                        return false;
                    }
                    var asset = new BasaltReleaseManifestAsset();
                    asset.Name = StringValue(row, "name").Trim();
                    asset.Platform = StringValue(row, "platform").Trim();
                    asset.Size = LongValue(row, "size");
                    asset.Sha256 = StringValue(row, "sha256").Trim().ToLowerInvariant();
                    asset.CudaVersion = StringValue(row, "cuda_version").Trim();
                    parsed.Assets.Add(asset);
                }
                manifest = parsed;
                return true;
            }
            catch (Exception ex)
            {
                error = "发布清单解析失败：" + ex.Message;
                return false;
            }
        }

        internal static bool TrySelectAsset(BasaltReleaseManifest manifest, string requestedTag,
            WindowsArchitectureKind architecture, out BasaltReleaseManifestAsset selected,
            out string error)
        {
            selected = null;
            error = "";
            if (manifest == null)
            {
                error = "发布清单不可用";
                return false;
            }
            if (architecture != WindowsArchitectureKind.X64 &&
                architecture != WindowsArchitectureKind.Arm64)
            {
                error = "无法为未知架构选择 Basalt 引擎";
                return false;
            }
            string tag = (requestedTag ?? "").Trim();
            if (tag.Length == 0 ||
                !string.Equals(manifest.Tag, tag, StringComparison.Ordinal))
            {
                error = "发布清单标签与请求版本不一致";
                return false;
            }
            string expectedVersion = tag.StartsWith("v", StringComparison.OrdinalIgnoreCase)
                ? tag.Substring(1) : tag;
            if (!string.Equals(manifest.Version, expectedVersion, StringComparison.Ordinal) &&
                !string.Equals(manifest.Version, tag, StringComparison.Ordinal))
            {
                error = "发布清单版本与标签不一致";
                return false;
            }
            string platform = architecture == WindowsArchitectureKind.Arm64
                ? "windows-arm64" : "windows-x64";
            string expectedName = "basalt-" + tag + "-" + platform + ".zip";

            BasaltReleaseManifestAsset match = null;
            foreach (BasaltReleaseManifestAsset asset in manifest.Assets)
            {
                if (asset == null) continue;
                if (!string.Equals(asset.Platform, platform, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (match != null)
                {
                    error = "发布清单中 " + platform + " 资产不唯一";
                    return false;
                }
                match = asset;
            }
            if (match == null)
            {
                error = "发布清单中没有适用于 " +
                    (architecture == WindowsArchitectureKind.Arm64 ? "Windows ARM64" : "Windows x64") +
                    " 的 Basalt 引擎";
                return false;
            }
            if (!string.Equals(match.Name, expectedName, StringComparison.Ordinal))
            {
                error = "发布清单资产名称与目标架构或版本不匹配";
                return false;
            }
            if (match.Size <= 0)
            {
                error = "发布清单资产大小无效";
                return false;
            }
            if (!IsSha256(match.Sha256))
            {
                error = "发布清单资产 SHA256 无效";
                return false;
            }
            if (architecture == WindowsArchitectureKind.Arm64)
            {
                Version cuda;
                if (!TryParseCudaVersion(match.CudaVersion, out cuda) ||
                    cuda.Major < 13 || (cuda.Major == 13 && cuda.Minor < 4))
                {
                    error = "Windows ARM64 引擎要求 CUDA 13.4 或更高版本";
                    return false;
                }
            }
            selected = match;
            return true;
        }

        internal static string AssetUrl(string tag, string fileName)
        {
            return "https://github.com/jesdga95/basalt/releases/download/" +
                Uri.EscapeDataString(tag ?? "") + "/" + Uri.EscapeDataString(fileName ?? "");
        }

        internal static bool TryParseCudaVersion(string text, out Version version)
        {
            version = null;
            string value = (text ?? "").Trim();
            if (value.Length == 0) return false;
            string[] parts = value.Split('.');
            if (parts.Length < 2) return false;
            int major;
            int minor;
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out major) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out minor))
            {
                return false;
            }
            version = new Version(major, minor);
            return true;
        }

        internal static bool IsSha256(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length != 64) return false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') ||
                    (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        private static string StringValue(IDictionary<string, object> row, string key)
        {
            object value;
            if (!row.TryGetValue(key, out value) || value == null) return "";
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }

        private static int IntValue(IDictionary<string, object> row, string key)
        {
            object value;
            if (!row.TryGetValue(key, out value) || value == null) return 0;
            try
            {
                return Convert.ToInt32(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                return 0;
            }
        }

        private static long LongValue(IDictionary<string, object> row, string key)
        {
            object value;
            if (!row.TryGetValue(key, out value) || value == null) return 0;
            try
            {
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                return 0;
            }
        }
    }
}