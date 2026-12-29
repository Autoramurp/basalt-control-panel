using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    internal enum ModelEvidenceLevel
    {
        Unverified,
        MetadataOnly,
        PublisherReported,
        LocalVerified
    }

    internal enum ModelCatalogSourceKind
    {
        BuiltIn,
        LocalCache,
        RemoteVerified
    }

    internal sealed class ModelBenchmarkReference
    {
        internal string Gpu = "";
        internal string Ram = "";
        internal string EngineVersion = "";
        internal string WeightDigest = "";
        internal long ContextTokens;
        internal string Kv = "";
        internal string Workload = "";
        internal double PrefillTokS;
        internal double DecodeTokS;
        internal string SourceLabel = "";
        internal string SourceUrl = "";

        internal ModelBenchmarkReference Clone()
        {
            return (ModelBenchmarkReference)MemberwiseClone();
        }
    }

    internal sealed class ModelCatalogPartSpec
    {
        internal string FileName = "";
        internal long Bytes;
        internal string Sha256 = "";
    }

    internal sealed class ModelCatalogPackageSpec
    {
        internal string PackageId = "";
        internal string FamilyId = "";
        internal string FamilyDisplayName = "";
        internal string VariantId = "";
        internal string VariantLabel = "";
        internal string Channel = "";
        internal string DisplayName = "";
        internal string Description = "";
        internal string DescriptionEn = "";
        internal string FitNote = "";
        internal string Publisher = "";
        internal string BaseModel = "";
        internal string FineTuneSource = "";
        internal string LicenseName = "";
        internal string LicenseUrl = "";
        internal string Repository = "";
        internal string Revision = "";
        internal string PublishedAt = "";
        internal string AuditDate = "";
        internal string Architecture = "";
        internal string Quantization = "";
        internal string ExpertFormat = "";
        internal int ContainerVersion = 2;
        internal long ContextLimit;
        internal long ExpertBytes;
        internal long GgufBytes;
        internal bool HasVision;
        internal bool HasDrafter;
        internal bool HasMtp;
        internal bool HasDflash2;
        internal bool HasExperts;
        internal bool ModelScopeMaster;
        internal string MinEngineVersion = "";
        internal string[] SupportedChannels = new string[0];
        internal ModelEvidenceLevel EvidenceLevel = ModelEvidenceLevel.MetadataOnly;
        internal string EvidenceNote = "";
        internal string Changelog = "";
        internal string SupersededBy = "";
        internal bool Deprecated;
        internal int RecommendedOrder;
        internal readonly List<ModelCatalogPartSpec> Parts = new List<ModelCatalogPartSpec>();
        internal readonly List<ModelBenchmarkReference> Benchmarks = new List<ModelBenchmarkReference>();
    }

    internal sealed class ModelCatalogManifest
    {
        internal int SchemaVersion;
        internal long Sequence;
        internal string PublishedAt = "";
        internal string MinConsoleVersion = "";
        internal readonly List<ModelCatalogPackageSpec> Packages = new List<ModelCatalogPackageSpec>();
    }

    internal sealed class ModelCatalogSnapshot
    {
        internal readonly ModelCatalogEntry[] Official;
        internal readonly ModelCatalogEntry[] Community;
        internal readonly ModelCatalogEntry[] AllEntries;
        internal readonly ModelCatalogSourceKind SourceKind;
        internal readonly long Sequence;
        internal readonly string PublishedAt;
        internal readonly DateTime UpdatedUtc;
        internal readonly string SourceDetail;
        private readonly Dictionary<string, ModelCatalogEntry> byKey;

        internal ModelCatalogSnapshot(
            ModelCatalogEntry[] official,
            ModelCatalogEntry[] community,
            ModelCatalogSourceKind sourceKind,
            long sequence,
            string publishedAt,
            DateTime updatedUtc,
            string sourceDetail)
        {
            Official = official ?? new ModelCatalogEntry[0];
            Community = community ?? new ModelCatalogEntry[0];
            var all = new ModelCatalogEntry[Official.Length + Community.Length];
            Array.Copy(Official, 0, all, 0, Official.Length);
            Array.Copy(Community, 0, all, Official.Length, Community.Length);
            AllEntries = all;
            SourceKind = sourceKind;
            Sequence = sequence;
            PublishedAt = publishedAt ?? "";
            UpdatedUtc = updatedUtc;
            SourceDetail = sourceDetail ?? "";
            byKey = new Dictionary<string, ModelCatalogEntry>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && !string.IsNullOrWhiteSpace(all[i].Key) && !byKey.ContainsKey(all[i].Key))
                {
                    byKey[all[i].Key] = all[i];
                }
            }
        }

        internal ModelCatalogEntry Find(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            ModelCatalogEntry entry;
            return byKey.TryGetValue(key.Trim(), out entry) ? entry : null;
        }
    }

    internal sealed class ModelCatalogRefreshResult
    {
        internal bool Success;
        internal bool Updated;
        internal string Error = "";
        internal ModelCatalogSnapshot Snapshot;
    }

    /// <summary>
    /// Verifies and parses signed model catalog manifests using a dedicated
    /// trust key isolated from the Basalt engine release signing key.
    /// </summary>
    internal static class ModelCatalogManifestVerifier
    {
        internal const int MaxManifestBytes = 2 * 1024 * 1024;
        private const int MaxSignatureBytes = 4096;
        private static readonly Regex RepoRegex =
            new Regex(@"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant);
        private static readonly Regex Sha1Regex =
            new Regex(@"^[0-9a-fA-F]{40}$", RegexOptions.CultureInvariant);
        private static readonly Regex Sha256Regex =
            new Regex(@"^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant);
        private static readonly Regex PackageIdRegex =
            new Regex(@"^[a-zA-Z0-9._-]+$", RegexOptions.CultureInvariant);

        internal static bool TryVerifyAndParse(
            byte[] manifestBytes,
            string signatureText,
            string publicKeyText,
            long minSequence,
            Version currentConsoleVersion,
            out ModelCatalogManifest manifest,
            out string error)
        {
            manifest = null;
            error = "";
            if (manifestBytes == null || manifestBytes.Length == 0)
            {
                error = "模型清单内容为空";
                return false;
            }
            if (manifestBytes.Length > MaxManifestBytes)
            {
                error = "模型清单超过允许大小（2 MiB）";
                return false;
            }
            if (string.IsNullOrWhiteSpace(signatureText) || signatureText.Length > MaxSignatureBytes)
            {
                error = "模型清单签名缺失或长度异常";
                return false;
            }
            if (string.IsNullOrWhiteSpace(publicKeyText))
            {
                error = "未配置受信的模型清单公钥";
                return false;
            }
            if (string.Equals(publicKeyText.Trim(), MiniSign.BasaltReleasePublicKey.Trim(),
                StringComparison.Ordinal))
            {
                error = "模型清单不得复用引擎发布公钥";
                return false;
            }

            string sigError;
            if (!MiniSign.Verify(manifestBytes, signatureText, publicKeyText.Trim(), out sigError))
            {
                error = "模型清单签名验证失败：" + sigError;
                return false;
            }

            Dictionary<string, object> root;
            try
            {
                string json = new UTF8Encoding(false, true).GetString(manifestBytes);
                var serializer = new JavaScriptSerializer { MaxJsonLength = MaxManifestBytes };
                root = serializer.DeserializeObject(json) as Dictionary<string, object>;
            }
            catch (Exception ex)
            {
                error = "模型清单 JSON 解析失败：" + ex.Message;
                return false;
            }
            if (root == null)
            {
                error = "模型清单根节点必须是对象";
                return false;
            }

            var parsed = new ModelCatalogManifest();
            parsed.SchemaVersion = ReadInt(root, "schemaVersion", 0);
            if (parsed.SchemaVersion != 1)
            {
                error = "不支持的模型清单 schemaVersion：" + parsed.SchemaVersion;
                return false;
            }

            parsed.Sequence = ReadLong(root, "sequence", 0);
            if (parsed.Sequence < 1)
            {
                error = "模型清单 sequence 无效";
                return false;
            }
            if (minSequence > 0 && parsed.Sequence < minSequence)
            {
                error = "模型清单序号过旧（回放拒绝）：" + parsed.Sequence + " < " + minSequence;
                return false;
            }

            parsed.PublishedAt = ReadString(root, "publishedAt").Trim();
            parsed.MinConsoleVersion = ReadString(root, "minConsoleVersion").Trim();
            if (parsed.MinConsoleVersion.Length > 0)
            {
                Version minVer;
                if (!EngineChannelSnapshot.TryParseSemver(parsed.MinConsoleVersion, out minVer))
                {
                    error = "模型清单 minConsoleVersion 格式无效：" + parsed.MinConsoleVersion;
                    return false;
                }
                if (currentConsoleVersion != null && minVer.CompareTo(currentConsoleVersion) > 0)
                {
                    error = "当前控制台版本过低，清单要求至少 v" + parsed.MinConsoleVersion;
                    return false;
                }
            }

            object packagesObj;
            if (!root.TryGetValue("packages", out packagesObj))
            {
                error = "模型清单缺少 packages 字段";
                return false;
            }
            IList packagesList = packagesObj as IList;
            if (packagesList == null || packagesList.Count == 0)
            {
                error = "模型清单 packages 不能为空";
                return false;
            }

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < packagesList.Count; i++)
            {
                var row = packagesList[i] as Dictionary<string, object>;
                if (row == null)
                {
                    error = "模型清单第 " + (i + 1) + " 项格式无效";
                    return false;
                }

                ModelCatalogPackageSpec pkg;
                if (!TryParsePackage(row, i, seenIds, seenFiles, out pkg, out error))
                {
                    return false;
                }
                parsed.Packages.Add(pkg);
            }

            manifest = parsed;
            return true;
        }

        private static bool TryParsePackage(
            Dictionary<string, object> row,
            int index,
            HashSet<string> seenIds,
            HashSet<string> seenFiles,
            out ModelCatalogPackageSpec pkg,
            out string error)
        {
            pkg = null;
            error = "";
            string prefix = "第 " + (index + 1) + " 个模型包";

            string packageId = ReadString(row, "packageId").Trim();
            if (packageId.Length == 0 || packageId.Length > 100 || !PackageIdRegex.IsMatch(packageId))
            {
                error = prefix + " packageId 无效";
                return false;
            }
            if (!seenIds.Add(packageId))
            {
                error = "模型清单存在重复 packageId：" + packageId;
                return false;
            }

            string channel = ReadString(row, "channel").Trim().ToLowerInvariant();
            if (channel != "official" && channel != "community")
            {
                error = packageId + " channel 必须为 official 或 community";
                return false;
            }

            string displayName = ReadString(row, "displayName").Trim();
            if (displayName.Length == 0 || displayName.Length > 160)
            {
                error = packageId + " displayName 无效";
                return false;
            }

            string repository = ReadString(row, "repository").Trim();
            if (!RepoRegex.IsMatch(repository))
            {
                error = packageId + " repository 格式无效：" + repository;
                return false;
            }

            string revision = ReadString(row, "revision").Trim().ToLowerInvariant();
            if (!Sha1Regex.IsMatch(revision))
            {
                error = packageId + " revision 必须为 40 位十六进制提交号";
                return false;
            }

            string licenseUrl = ReadString(row, "licenseUrl").Trim();
            if (!IsSafeOptionalHttpsUrl(licenseUrl))
            {
                error = packageId + " licenseUrl 仅允许 https:// 链接";
                return false;
            }

            object partsObj;
            if (!row.TryGetValue("parts", out partsObj))
            {
                error = packageId + " 缺少 parts 列表";
                return false;
            }
            IList partsList = partsObj as IList;
            if (partsList == null || partsList.Count == 0 || partsList.Count > 64)
            {
                error = packageId + " parts 列表为空或数量超限";
                return false;
            }

            var spec = new ModelCatalogPackageSpec
            {
                PackageId = packageId,
                FamilyId = ReadString(row, "familyId").Trim(),
                FamilyDisplayName = ReadString(row, "familyDisplayName").Trim(),
                VariantId = ReadString(row, "variantId").Trim(),
                VariantLabel = ReadString(row, "variantLabel").Trim(),
                Channel = channel,
                DisplayName = displayName,
                Description = ReadString(row, "description").Trim(),
                DescriptionEn = ReadString(row, "descriptionEn").Trim(),
                FitNote = ReadString(row, "fitNote").Trim(),
                Publisher = ReadString(row, "publisher").Trim(),
                BaseModel = ReadString(row, "baseModel").Trim(),
                FineTuneSource = ReadString(row, "fineTuneSource").Trim(),
                LicenseName = ReadString(row, "licenseName").Trim(),
                LicenseUrl = licenseUrl,
                Repository = repository,
                Revision = revision,
                PublishedAt = ReadString(row, "publishedAt").Trim(),
                AuditDate = ReadString(row, "auditDate").Trim(),
                Architecture = ReadString(row, "architecture").Trim().ToLowerInvariant(),
                Quantization = ReadString(row, "quantization").Trim(),
                ExpertFormat = ReadString(row, "expertFormat").Trim().ToLowerInvariant(),
                ContainerVersion = ReadInt(row, "containerVersion", 2),
                ContextLimit = ReadLong(row, "contextLimit", 0),
                ExpertBytes = Math.Max(0, ReadLong(row, "expertBytes", 0)),
                GgufBytes = Math.Max(0, ReadLong(row, "ggufBytes", 0)),
                HasVision = ReadBool(row, "hasVision", false),
                HasDrafter = ReadBool(row, "hasDrafter", false),
                HasMtp = ReadBool(row, "hasMtp", false),
                HasDflash2 = ReadBool(row, "hasDflash2", false),
                HasExperts = ReadBool(row, "hasExperts", false),
                ModelScopeMaster = ReadBool(row, "modelScopeMaster", false),
                MinEngineVersion = ReadString(row, "minEngineVersion").Trim(),
                EvidenceLevel = ParseEvidenceLevel(ReadString(row, "evidenceLevel")),
                EvidenceNote = ReadString(row, "evidenceNote").Trim(),
                Changelog = ReadString(row, "changelog").Trim(),
                SupersededBy = ReadString(row, "supersededBy").Trim(),
                Deprecated = ReadBool(row, "deprecated", false),
                RecommendedOrder = ReadInt(row, "recommendedOrder", 100)
            };

            if (spec.ContainerVersion != 2 && spec.ContainerVersion != 3)
            {
                error = packageId + " containerVersion 仅支持 2 或 3";
                return false;
            }
            if (spec.ContextLimit < 0)
            {
                error = packageId + " contextLimit 不能为负数";
                return false;
            }
            if (spec.MinEngineVersion.Length > 0)
            {
                Version parsedEngine;
                if (!EngineChannelSnapshot.TryParseSemver(spec.MinEngineVersion, out parsedEngine))
                {
                    error = packageId + " minEngineVersion 格式无效";
                    return false;
                }
            }

            object channelsObj;
            if (row.TryGetValue("engineChannels", out channelsObj) && channelsObj is IList)
            {
                var chList = new List<string>();
                foreach (object item in (IList)channelsObj)
                {
                    string ch = Convert.ToString(item, CultureInfo.InvariantCulture) ?? "";
                    ch = ch.Trim().ToLowerInvariant();
                    if (ch.Length > 0 && !chList.Contains(ch)) chList.Add(ch);
                }
                spec.SupportedChannels = chList.ToArray();
            }

            long totalBytes = 0;
            for (int p = 0; p < partsList.Count; p++)
            {
                var partRow = partsList[p] as Dictionary<string, object>;
                if (partRow == null)
                {
                    error = packageId + " 第 " + (p + 1) + " 个分片格式无效";
                    return false;
                }
                string fileName = ReadString(partRow, "fileName").Trim();
                if (!IsSafeBasaltFileName(fileName))
                {
                    error = packageId + " 分片文件名不安全：" + fileName;
                    return false;
                }
                if (!seenFiles.Add(fileName))
                {
                    error = "模型清单存在重复文件名：" + fileName;
                    return false;
                }
                long bytes = ReadLong(partRow, "bytes", 0);
                if (bytes <= 0)
                {
                    error = packageId + " 分片字节数无效：" + fileName;
                    return false;
                }
                try
                {
                    checked { totalBytes += bytes; }
                }
                catch (OverflowException)
                {
                    error = packageId + " 分片总大小溢出";
                    return false;
                }
                string sha = ReadString(partRow, "sha256").Trim().ToLowerInvariant();
                if (!Sha256Regex.IsMatch(sha))
                {
                    error = packageId + " 分片 sha256 无效：" + fileName;
                    return false;
                }
                spec.Parts.Add(new ModelCatalogPartSpec
                {
                    FileName = fileName,
                    Bytes = bytes,
                    Sha256 = sha
                });
            }

            object benchObj;
            if (row.TryGetValue("benchmarks", out benchObj) && benchObj is IList)
            {
                foreach (object item in (IList)benchObj)
                {
                    var br = item as Dictionary<string, object>;
                    if (br == null) continue;
                    string srcUrl = ReadString(br, "sourceUrl").Trim();
                    if (!IsSafeOptionalHttpsUrl(srcUrl))
                    {
                        error = packageId + " benchmark sourceUrl 仅允许 https:// 链接";
                        return false;
                    }
                    spec.Benchmarks.Add(new ModelBenchmarkReference
                    {
                        Gpu = ReadString(br, "gpu").Trim(),
                        Ram = ReadString(br, "ram").Trim(),
                        EngineVersion = ReadString(br, "engineVersion").Trim(),
                        WeightDigest = ReadString(br, "weightDigest").Trim(),
                        ContextTokens = Math.Max(0, ReadLong(br, "contextTokens", 0)),
                        Kv = ReadString(br, "kv").Trim(),
                        Workload = ReadString(br, "workload").Trim(),
                        PrefillTokS = Math.Max(0, ReadDouble(br, "prefillTokS", 0)),
                        DecodeTokS = Math.Max(0, ReadDouble(br, "decodeTokS", 0)),
                        SourceLabel = ReadString(br, "sourceLabel").Trim(),
                        SourceUrl = srcUrl
                    });
                }
            }

            if (spec.Publisher.Length == 0)
            {
                int slash = spec.Repository.IndexOf('/');
                spec.Publisher = slash > 0 ? spec.Repository.Substring(0, slash) : spec.Repository;
            }
            if (spec.FamilyId.Length == 0) spec.FamilyId = spec.PackageId;
            if (spec.FamilyDisplayName.Length == 0) spec.FamilyDisplayName = spec.DisplayName;
            if (spec.VariantId.Length == 0) spec.VariantId = spec.Quantization.Length > 0 ? spec.Quantization.ToLowerInvariant() : "default";
            if (spec.VariantLabel.Length == 0) spec.VariantLabel = spec.Quantization.Length > 0 ? spec.Quantization : "默认";

            pkg = spec;
            return true;
        }

        internal static bool IsSafeBasaltFileName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 200) return false;
            if (!fileName.EndsWith(".basalt", StringComparison.OrdinalIgnoreCase)) return false;
            if (fileName.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
            if (fileName.IndexOf('/') >= 0 || fileName.IndexOf('\\') >= 0 || fileName.IndexOf(':') >= 0) return false;
            for (int i = 0; i < fileName.Length; i++)
            {
                char c = fileName[i];
                if (char.IsControl(c)) return false;
                if (c == '<' || c == '>' || c == '"' || c == '|' || c == '?' || c == '*') return false;
            }
            return string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal);
        }

        internal static bool IsSafeOptionalHttpsUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return true;
            Uri parsed;
            return Uri.TryCreate(url, UriKind.Absolute, out parsed) &&
                string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrEmpty(parsed.UserInfo);
        }

        private static ModelEvidenceLevel ParseEvidenceLevel(string raw)
        {
            string value = (raw ?? "").Trim().ToLowerInvariant();
            if (value == "localverified" || value == "local-verified" || value == "local")
                return ModelEvidenceLevel.LocalVerified;
            if (value == "publisherreported" || value == "publisher-reported" || value == "publisher")
                return ModelEvidenceLevel.PublisherReported;
            if (value == "metadataonly" || value == "metadata-only" || value == "metadata")
                return ModelEvidenceLevel.MetadataOnly;
            return ModelEvidenceLevel.Unverified;
        }

        private static string ReadString(Dictionary<string, object> map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) && value != null
                ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? "" : "";
        }

        private static int ReadInt(Dictionary<string, object> map, string key, int fallback)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value) || value == null) return fallback;
            try { return Convert.ToInt32(value, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        private static long ReadLong(Dictionary<string, object> map, string key, long fallback)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value) || value == null) return fallback;
            try { return Convert.ToInt64(value, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        private static double ReadDouble(Dictionary<string, object> map, string key, double fallback)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value) || value == null) return fallback;
            try { return Convert.ToDouble(value, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        private static bool ReadBool(Dictionary<string, object> map, string key, bool fallback)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value) || value == null) return fallback;
            if (value is bool) return (bool)value;
            bool parsed;
            return bool.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out parsed) ? parsed : fallback;
        }
    }

    /// <summary>
    /// Stores and loads verified catalog manifests on top of the built-in
    /// offline catalog. Production stays offline-only until a maintainer
    /// explicitly provisions a production manifest URL and dedicated public key.
    /// </summary>
    internal static class ModelCatalogStore
    {
        internal const string ProductionManifestUrl = "";
        internal const string ProductionPublicKey = "";

        private const string ManifestFileName = "manifest.json";
        private const string SignatureFileName = "manifest.json.minisig";
        private const string MetaFileName = "manifest.meta";
        private const int RequestTimeoutMs = 10000;

        // Test seams: production always leaves these null.
        internal static string CacheDirectoryOverride;
        internal static string ManifestSourceOverride;
        internal static string PublicKeyOverride;
        internal static Version ConsoleVersionOverride;

        internal static string CacheDirectory
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(CacheDirectoryOverride))
                    return CacheDirectoryOverride;
                return Path.Combine(LauncherStorage.FallbackDirectory, "catalog-cache");
            }
        }

        internal static string EffectiveManifestUrl
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(ManifestSourceOverride))
                    return ManifestSourceOverride.Trim();
                return ProductionManifestUrl;
            }
        }

        internal static string EffectivePublicKey
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(PublicKeyOverride))
                    return PublicKeyOverride.Trim();
                return ProductionPublicKey;
            }
        }

        internal static bool HasRemoteSourceConfigured
        {
            get
            {
                return !string.IsNullOrWhiteSpace(EffectiveManifestUrl) &&
                    !string.IsNullOrWhiteSpace(EffectivePublicKey);
            }
        }

        private static Version CurrentConsoleVersion()
        {
            if (ConsoleVersionOverride != null) return ConsoleVersionOverride;
            Version parsed;
            if (EngineChannelSnapshot.TryParseSemver(LauncherUpdateChecker.CurrentVersion, out parsed))
                return parsed;
            return new Version(3, 1, 30);
        }

        internal static ModelCatalogSnapshot LoadEffectiveSnapshot(
            ModelCatalogEntry[] builtInOfficial,
            ModelCatalogEntry[] builtInCommunity)
        {
            string cacheDir = CacheDirectory;
            string manifestPath = Path.Combine(cacheDir, ManifestFileName);
            string sigPath = Path.Combine(cacheDir, SignatureFileName);
            string metaPath = Path.Combine(cacheDir, MetaFileName);
            string pubKey = EffectivePublicKey;

            if (!string.IsNullOrWhiteSpace(pubKey) && File.Exists(manifestPath) && File.Exists(sigPath))
            {
                try
                {
                    var fi = new FileInfo(manifestPath);
                    if (fi.Length > 0 && fi.Length <= ModelCatalogManifestVerifier.MaxManifestBytes)
                    {
                        byte[] bytes = File.ReadAllBytes(manifestPath);
                        string sig = File.ReadAllText(sigPath, Encoding.UTF8);
                        ModelCatalogManifest manifest;
                        string error;
                        if (ModelCatalogManifestVerifier.TryVerifyAndParse(
                            bytes, sig, pubKey, 1, CurrentConsoleVersion(), out manifest, out error))
                        {
                            string conflictErr;
                            if (!ValidateNoBuiltInFileConflicts(builtInOfficial, builtInCommunity, manifest, out conflictErr))
                            {
                                throw new InvalidDataException(conflictErr);
                            }
                            DateTime updatedUtc = fi.LastWriteTimeUtc;
                            if (File.Exists(metaPath))
                            {
                                long ticks;
                                if (long.TryParse(File.ReadAllText(metaPath, Encoding.UTF8).Trim(),
                                    NumberStyles.Integer, CultureInfo.InvariantCulture, out ticks) && ticks > 0)
                                {
                                    updatedUtc = new DateTime(ticks, DateTimeKind.Utc);
                                }
                            }
                            return MergeWithBuiltIn(builtInOfficial, builtInCommunity, manifest,
                                ModelCatalogSourceKind.LocalCache, updatedUtc,
                                UiLanguage.T("已验证本地缓存清单", "Verified cached manifest"));
                        }
                    }
                }
                catch
                {
                }
            }

            return new ModelCatalogSnapshot(
                CloneArray(builtInOfficial),
                CloneArray(builtInCommunity),
                ModelCatalogSourceKind.BuiltIn,
                0,
                "",
                DateTime.MinValue,
                UiLanguage.T("内置离线目录", "Built-in offline catalog"));
        }

        internal static async Task<ModelCatalogRefreshResult> TryRefreshManifestAsync(
            ModelCatalogEntry[] builtInOfficial,
            ModelCatalogEntry[] builtInCommunity,
            CancellationToken cancel)
        {
            var result = new ModelCatalogRefreshResult();
            string url = EffectiveManifestUrl;
            string pubKey = EffectivePublicKey;
            if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(pubKey))
            {
                result.Error = UiLanguage.T("当前版本使用内置离线目录（未配置远程清单源）。",
                    "Using built-in offline catalog (no remote manifest configured).");
                result.Snapshot = LoadEffectiveSnapshot(builtInOfficial, builtInCommunity);
                return result;
            }

            if (OfflineMode.IsEnabled)
            {
                result.Error = OfflineMode.DisabledNoticeText();
                result.Snapshot = LoadEffectiveSnapshot(builtInOfficial, builtInCommunity);
                return result;
            }
            Uri manifestUri;
            if (!IsAllowedManifestUri(url, out manifestUri))
            {
                result.Error = UiLanguage.T("清单地址协议不受信任（仅允许 HTTPS 或本机回环测试源）。",
                    "Untrusted manifest URL (only HTTPS or local loopback test source is allowed).");
                result.Snapshot = LoadEffectiveSnapshot(builtInOfficial, builtInCommunity);
                return result;
            }

            string sigUrl = url + ".minisig";
            Uri sigUri;
            if (!IsAllowedManifestUri(sigUrl, out sigUri))
            {
                result.Error = UiLanguage.T("签名地址无效。", "Invalid signature URL.");
                result.Snapshot = LoadEffectiveSnapshot(builtInOfficial, builtInCommunity);
                return result;
            }

            long currentSeq = ReadCachedSequence();
            try
            {
                byte[] manifestBytes = null;
                byte[] sigBytes = null;
                await Task.Run(delegate
                {
                    manifestBytes = FetchBoundedBytes(manifestUri, ModelCatalogManifestVerifier.MaxManifestBytes, cancel);
                    sigBytes = FetchBoundedBytes(sigUri, 4096, cancel);
                }, cancel);

                string sigText = Encoding.UTF8.GetString(sigBytes);
                ModelCatalogManifest manifest;
                string error;
                if (!ModelCatalogManifestVerifier.TryVerifyAndParse(
                    manifestBytes, sigText, pubKey, Math.Max(1, currentSeq),
                    CurrentConsoleVersion(), out manifest, out error))
                {
                    result.Error = error;
                    result.Snapshot = LoadEffectiveSnapshot(builtInOfficial, builtInCommunity);
                    return result;
                }

                string conflictErr;
                if (!ValidateNoBuiltInFileConflicts(builtInOfficial, builtInCommunity, manifest, out conflictErr))
                {
                    result.Error = conflictErr;
                    result.Snapshot = LoadEffectiveSnapshot(builtInOfficial, builtInCommunity);
                    return result;
                }

                bool updated = manifest.Sequence > currentSeq || !HasValidCacheFiles();
                if (updated)
                {
                    WriteCacheAtomic(manifestBytes, sigText, DateTime.UtcNow);
                }

                result.Success = true;
                result.Updated = updated;
                result.Snapshot = MergeWithBuiltIn(builtInOfficial, builtInCommunity, manifest,
                    ModelCatalogSourceKind.RemoteVerified, DateTime.UtcNow,
                    UiLanguage.T("已验证远程清单 #" + manifest.Sequence,
                        "Verified remote manifest #" + manifest.Sequence));
                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.Error = UiLanguage.T("清单更新失败：", "Manifest refresh failed: ") + ex.Message;
                result.Snapshot = LoadEffectiveSnapshot(builtInOfficial, builtInCommunity);
                return result;
            }
        }

        private static bool IsAllowedManifestUri(string url, out Uri uri)
        {
            uri = null;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
            if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)))
                return true;
            return false;
        }

        private static byte[] FetchBoundedBytes(Uri uri, int maxBytes, CancellationToken cancel)
        {
            OfflineMode.AssertOutboundAllowed("刷新模型目录清单", uri == null ? "" : uri.AbsoluteUri);
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.UserAgent = "Basalt-Control-Panel/" + LauncherUpdateChecker.CurrentVersion;
            request.Timeout = RequestTimeoutMs;
            request.ReadWriteTimeout = RequestTimeoutMs;
            request.AllowAutoRedirect = false;
            request.UseDefaultCredentials = false;
            request.Credentials = null;
            request.CachePolicy = new System.Net.Cache.RequestCachePolicy(
                System.Net.Cache.RequestCacheLevel.NoCacheNoStore);

            using (cancel.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new IOException("HTTP " + (int)response.StatusCode);
                if (response.ContentLength > maxBytes)
                    throw new InvalidDataException("响应内容超出安全上限");
                using (var stream = response.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    var buffer = new byte[8192];
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (ms.Length + read > maxBytes)
                            throw new InvalidDataException("响应内容超出安全上限");
                        ms.Write(buffer, 0, read);
                    }
                    return ms.ToArray();
                }
            }
        }

        private static bool HasValidCacheFiles()
        {
            string dir = CacheDirectory;
            return File.Exists(Path.Combine(dir, ManifestFileName)) &&
                File.Exists(Path.Combine(dir, SignatureFileName));
        }

        private static long ReadCachedSequence()
        {
            try
            {
                string dir = CacheDirectory;
                string manifestPath = Path.Combine(dir, ManifestFileName);
                string sigPath = Path.Combine(dir, SignatureFileName);
                string pubKey = EffectivePublicKey;
                if (string.IsNullOrWhiteSpace(pubKey) || !File.Exists(manifestPath) || !File.Exists(sigPath))
                    return 0;
                byte[] bytes = File.ReadAllBytes(manifestPath);
                string sig = File.ReadAllText(sigPath, Encoding.UTF8);
                ModelCatalogManifest manifest;
                string error;
                if (ModelCatalogManifestVerifier.TryVerifyAndParse(
                    bytes, sig, pubKey, 1, CurrentConsoleVersion(), out manifest, out error))
                {
                    return manifest.Sequence;
                }
            }
            catch
            {
            }
            return 0;
        }

        private static void WriteCacheAtomic(byte[] manifestBytes, string sigText, DateTime updatedUtc)
        {
            string dir = CacheDirectory;
            Directory.CreateDirectory(dir);
            WriteFileAtomic(Path.Combine(dir, ManifestFileName), manifestBytes);
            WriteFileAtomic(Path.Combine(dir, SignatureFileName), new UTF8Encoding(false).GetBytes(sigText ?? ""));
            WriteFileAtomic(Path.Combine(dir, MetaFileName),
                new UTF8Encoding(false).GetBytes(updatedUtc.Ticks.ToString(CultureInfo.InvariantCulture)));
        }

        private static void WriteFileAtomic(string target, byte[] data)
        {
            string tmp = target + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                }
                if (File.Exists(target))
                {
                    try { File.Replace(tmp, target, null); }
                    catch { File.Copy(tmp, target, true); File.Delete(tmp); }
                }
                else
                {
                    File.Move(tmp, target);
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        internal static bool ValidateNoBuiltInFileConflicts(
            ModelCatalogEntry[] builtInOfficial,
            ModelCatalogEntry[] builtInCommunity,
            ModelCatalogManifest manifest,
            out string error)
        {
            error = "";
            if (manifest == null || manifest.Packages == null) return true;
            var fileOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Action<ModelCatalogEntry[]> indexEntries = delegate(ModelCatalogEntry[] arr)
            {
                if (arr == null) return;
                for (int i = 0; i < arr.Length; i++)
                {
                    ModelCatalogEntry e = arr[i];
                    if (e == null) continue;
                    for (int p = 0; p < e.FileCount; p++)
                    {
                        string fn = e.FileNameAt(p);
                        if (!string.IsNullOrWhiteSpace(fn)) fileOwners[fn] = e.Key;
                    }
                }
            };
            indexEntries(builtInOfficial);
            indexEntries(builtInCommunity);

            for (int i = 0; i < manifest.Packages.Count; i++)
            {
                ModelCatalogPackageSpec pkg = manifest.Packages[i];
                if (pkg == null) continue;
                for (int p = 0; p < pkg.Parts.Count; p++)
                {
                    string fn = pkg.Parts[p].FileName;
                    string owner;
                    if (fileOwners.TryGetValue(fn, out owner) &&
                        !string.Equals(owner, pkg.PackageId, StringComparison.OrdinalIgnoreCase))
                    {
                        error = "模型清单文件名与内置包冲突：" + fn + "（已归属 " + owner + "）";
                        return false;
                    }
                    fileOwners[fn] = pkg.PackageId;
                }
            }
            return true;
        }

        internal static ModelCatalogSnapshot MergeWithBuiltIn(
            ModelCatalogEntry[] builtInOfficial,
            ModelCatalogEntry[] builtInCommunity,
            ModelCatalogManifest manifest,
            ModelCatalogSourceKind sourceKind,
            DateTime updatedUtc,
            string sourceDetail)
        {
            var officialList = new List<ModelCatalogEntry>();
            var communityList = new List<ModelCatalogEntry>();
            var indexMap = new Dictionary<string, ModelCatalogEntry>(StringComparer.OrdinalIgnoreCase);

            if (builtInOfficial != null)
            {
                for (int i = 0; i < builtInOfficial.Length; i++)
                {
                    ModelCatalogEntry copy = builtInOfficial[i].Snapshot();
                    officialList.Add(copy);
                    indexMap[copy.Key] = copy;
                }
            }
            if (builtInCommunity != null)
            {
                for (int i = 0; i < builtInCommunity.Length; i++)
                {
                    ModelCatalogEntry copy = builtInCommunity[i].Snapshot();
                    communityList.Add(copy);
                    indexMap[copy.Key] = copy;
                }
            }

            if (manifest != null && manifest.Packages != null)
            {
                for (int i = 0; i < manifest.Packages.Count; i++)
                {
                    ModelCatalogPackageSpec spec = manifest.Packages[i];
                    ModelCatalogEntry built = EntryFromSpec(spec);
                    ModelCatalogEntry existing;
                    if (indexMap.TryGetValue(spec.PackageId, out existing))
                    {
                        bool targetIsCommunity = existing.IsCommunity;
                        if (targetIsCommunity)
                        {
                            int idx = communityList.IndexOf(existing);
                            if (idx >= 0) communityList[idx] = built;
                        }
                        else
                        {
                            int idx = officialList.IndexOf(existing);
                            if (idx >= 0) officialList[idx] = built;
                        }
                        if (targetIsCommunity != built.IsCommunity)
                        {
                            if (targetIsCommunity)
                            {
                                communityList.Remove(existing);
                                officialList.Add(built);
                            }
                            else
                            {
                                officialList.Remove(existing);
                                communityList.Add(built);
                            }
                        }
                        indexMap[spec.PackageId] = built;
                    }
                    else
                    {
                        if (built.IsCommunity) communityList.Add(built);
                        else officialList.Add(built);
                        indexMap[spec.PackageId] = built;
                    }
                }
            }

            return new ModelCatalogSnapshot(
                officialList.ToArray(),
                communityList.ToArray(),
                sourceKind,
                manifest != null ? manifest.Sequence : 0,
                manifest != null ? manifest.PublishedAt : "",
                updatedUtc,
                sourceDetail);
        }

        private static ModelCatalogEntry EntryFromSpec(ModelCatalogPackageSpec spec)
        {
            long total = 0;
            for (int i = 0; i < spec.Parts.Count; i++) total += spec.Parts[i].Bytes;
            ModelCatalogPartSpec primary = spec.Parts[0];
            ModelCatalogPart[] extras = null;
            if (spec.Parts.Count > 1)
            {
                extras = new ModelCatalogPart[spec.Parts.Count - 1];
                for (int i = 1; i < spec.Parts.Count; i++)
                {
                    extras[i - 1] = new ModelCatalogPart(
                        spec.Parts[i].FileName,
                        spec.Parts[i].Bytes,
                        spec.Parts[i].Sha256);
                }
            }

            var entry = new ModelCatalogEntry(
                spec.PackageId,
                spec.DisplayName,
                primary.FileName,
                spec.Repository,
                spec.Revision,
                total,
                primary.Sha256,
                spec.Description,
                spec.FitNote,
                spec.PublishedAt,
                extras,
                spec.ModelScopeMaster);
            entry.IsCommunity = string.Equals(spec.Channel, "community", StringComparison.OrdinalIgnoreCase);
            entry.FamilyId = spec.FamilyId;
            entry.FamilyDisplayName = spec.FamilyDisplayName;
            entry.VariantId = spec.VariantId;
            entry.VariantLabel = spec.VariantLabel;
            entry.DescriptionEn = spec.DescriptionEn;
            entry.Publisher = spec.Publisher;
            entry.BaseModel = spec.BaseModel;
            entry.FineTuneSource = spec.FineTuneSource;
            entry.LicenseName = spec.LicenseName;
            entry.LicenseUrl = spec.LicenseUrl;
            entry.Architecture = spec.Architecture;
            entry.Quantization = spec.Quantization;
            entry.ExpertFormat = spec.ExpertFormat;
            entry.ContainerVersion = spec.ContainerVersion;
            entry.ExpertBytes = spec.ExpertBytes;
            entry.GgufBytes = spec.GgufBytes;
            entry.HasVision = spec.HasVision;
            entry.HasDrafter = spec.HasDrafter;
            entry.HasMtp = spec.HasMtp;
            entry.HasDflash2 = spec.HasDflash2;
            entry.HasExperts = spec.HasExperts;
            entry.MinEngineVersion = spec.MinEngineVersion;
            entry.SupportedChannels = spec.SupportedChannels ?? new string[0];
            entry.EvidenceLevel = spec.EvidenceLevel;
            entry.EvidenceNote = spec.EvidenceNote;
            entry.AuditDate = spec.AuditDate;
            entry.Changelog = spec.Changelog;
            entry.SupersededBy = spec.SupersededBy;
            entry.Deprecated = spec.Deprecated;
            entry.RecommendedOrder = spec.RecommendedOrder;
            entry.Benchmarks = spec.Benchmarks.ToArray();
            if (spec.ContextLimit > 0)
            {
                entry.ContextLimit = spec.ContextLimit;
                entry.ContextLimitDigest = entry.Digest;
                entry.ContextLimitLength = entry.Length;
                entry.ContextLimitSignature = entry.PackageSignature();
            }
            return entry;
        }

        private static ModelCatalogEntry[] CloneArray(ModelCatalogEntry[] source)
        {
            if (source == null) return new ModelCatalogEntry[0];
            var copy = new ModelCatalogEntry[source.Length];
            for (int i = 0; i < source.Length; i++) copy[i] = source[i].Snapshot();
            return copy;
        }
    }
}
