using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    internal enum OfflineBundleProvenance
    {
        CustomUnverified,
        CommunityDigest,
        OfficialSigned
    }

    internal static class OfflineBundleFileRole
    {
        internal const string Launcher = "launcher";
        internal const string LauncherScript = "launcher-script";
        internal const string Docs = "docs";
        internal const string EngineZip = "engine-zip";
        internal const string OfficialManifest = "official-manifest";
        internal const string OfficialSignature = "official-signature";
        internal const string RuntimeUvWheel = "runtime-uv-wheel";
        internal const string RuntimePythonArchive = "runtime-python-archive";
        internal const string RuntimeVcRedist = "runtime-vc-redist";
        internal const string WheelLock = "wheel-lock";
        internal const string Wheel = "wheel";
        internal const string Model = "model";
        internal const string Instructions = "instructions";
    }

    internal sealed class OfflineBundleFileEntry
    {
        public string Path = "";
        public string Role = "";
        public long Size;
        public string Sha256 = "";
        public bool Required = true;
    }

    internal sealed class OfflineBundleManifest
    {
        internal const int CurrentSchemaVersion = 1;
        internal const string FileName = "manifest.json";

        public int SchemaVersion = CurrentSchemaVersion;
        public string CreatedUtc = "";
        public string ConsoleVersion = "";
        public string MinConsoleVersion = "3.1.31";
        public string TargetArchitecture = "";
        public string TargetGpuSummary = "";
        public string EngineChannel = "";
        public string EngineTag = "";
        public string EngineVersion = "";
        public string EngineAssetName = "";
        public string Provenance = "";
        public string ProvenanceDetail = "";
        public string DriverRequirement = "";
        public string PythonVersion = "3.13";
        public string UvVersion = RuntimeEnvironment.UvVersion;
        public bool IncludesModels;
        public string Notes = "";
        public List<OfflineBundleFileEntry> Files = new List<OfflineBundleFileEntry>();

        internal WindowsArchitectureKind ParseArchitecture()
        {
            string value = (TargetArchitecture ?? "").Trim().ToLowerInvariant();
            if (value == "x64" || value == "amd64" || value == "x86_64")
                return WindowsArchitectureKind.X64;
            if (value == "arm64" || value == "aarch64")
                return WindowsArchitectureKind.Arm64;
            return WindowsArchitectureKind.Unknown;
        }

        internal EngineChannelKind ParseEngineChannel()
        {
            return EngineChannelSnapshot.ParseKey(EngineChannel);
        }

        internal OfflineBundleProvenance ParseProvenance()
        {
            string value = (Provenance ?? "").Trim().ToLowerInvariant();
            if (value == "official-signed") return OfflineBundleProvenance.OfficialSigned;
            if (value == "community-digest") return OfflineBundleProvenance.CommunityDigest;
            return OfflineBundleProvenance.CustomUnverified;
        }

        internal static string ProvenanceKey(OfflineBundleProvenance value)
        {
            switch (value)
            {
                case OfflineBundleProvenance.OfficialSigned: return "official-signed";
                case OfflineBundleProvenance.CommunityDigest: return "community-digest";
                default: return "custom-unverified";
            }
        }

        internal static string ProvenanceLabel(OfflineBundleProvenance value)
        {
            switch (value)
            {
                case OfflineBundleProvenance.OfficialSigned:
                    return UiLanguage.T("官方签名（可离线复验）", "Official signed (offline verified)");
                case OfflineBundleProvenance.CommunityDigest:
                    return UiLanguage.T("社区正式版（摘要校验）", "Community release (digest checked)");
                default:
                    return UiLanguage.T("自制/未验签包（仅完整性校验）", "Custom/unverified (integrity only)");
            }
        }

        internal OfflineBundleFileEntry FindByRole(string role)
        {
            for (int i = 0; i < Files.Count; i++)
            {
                OfflineBundleFileEntry entry = Files[i];
                if (entry != null && string.Equals(entry.Role, role, StringComparison.OrdinalIgnoreCase))
                    return entry;
            }
            return null;
        }

        internal List<OfflineBundleFileEntry> FindAllByRole(string role)
        {
            var list = new List<OfflineBundleFileEntry>();
            for (int i = 0; i < Files.Count; i++)
            {
                OfflineBundleFileEntry entry = Files[i];
                if (entry != null && string.Equals(entry.Role, role, StringComparison.OrdinalIgnoreCase))
                    list.Add(entry);
            }
            return list;
        }

        internal string ToJson()
        {
            var root = new Dictionary<string, object>();
            root["schemaVersion"] = SchemaVersion;
            root["createdUtc"] = CreatedUtc ?? "";
            root["consoleVersion"] = ConsoleVersion ?? "";
            root["minConsoleVersion"] = MinConsoleVersion ?? "";
            root["targetArchitecture"] = TargetArchitecture ?? "";
            root["targetGpuSummary"] = TargetGpuSummary ?? "";
            root["engineChannel"] = EngineChannel ?? "";
            root["engineTag"] = EngineTag ?? "";
            root["engineVersion"] = EngineVersion ?? "";
            root["engineAssetName"] = EngineAssetName ?? "";
            root["provenance"] = Provenance ?? "";
            root["provenanceDetail"] = ProvenanceDetail ?? "";
            root["driverRequirement"] = DriverRequirement ?? "";
            root["pythonVersion"] = PythonVersion ?? "";
            root["uvVersion"] = UvVersion ?? "";
            root["includesModels"] = IncludesModels;
            root["notes"] = Notes ?? "";

            var fileList = new List<Dictionary<string, object>>();
            for (int i = 0; i < Files.Count; i++)
            {
                OfflineBundleFileEntry f = Files[i];
                if (f == null) continue;
                var item = new Dictionary<string, object>();
                item["path"] = (f.Path ?? "").Replace('\\', '/');
                item["role"] = f.Role ?? "";
                item["size"] = f.Size;
                item["sha256"] = (f.Sha256 ?? "").ToLowerInvariant();
                item["required"] = f.Required;
                fileList.Add(item);
            }
            root["files"] = fileList;

            var serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = 8 * 1024 * 1024;
            return FormatJson(serializer.Serialize(root));
        }

        internal static bool TryLoad(string manifestPath, out OfflineBundleManifest manifest, out string error)
        {
            manifest = null;
            error = "";
            if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
            {
                error = UiLanguage.T("缺少 manifest.json 清单文件。", "Missing manifest.json file.");
                return false;
            }
            try
            {
                var info = new FileInfo(manifestPath);
                if (info.Length <= 0 || info.Length > 8 * 1024 * 1024)
                {
                    error = UiLanguage.T("manifest.json 文件大小异常。", "manifest.json size is invalid.");
                    return false;
                }
                string text = File.ReadAllText(manifestPath, Encoding.UTF8);
                return TryParse(text, out manifest, out error);
            }
            catch (Exception ex)
            {
                error = UiLanguage.T("读取 manifest.json 失败：", "Failed to read manifest.json: ") + ex.Message;
                return false;
            }
        }

        internal static bool TryParse(string json, out OfflineBundleManifest manifest, out string error)
        {
            manifest = null;
            error = "";
            if (string.IsNullOrWhiteSpace(json))
            {
                error = UiLanguage.T("manifest.json 内容为空。", "manifest.json is empty.");
                return false;
            }
            try
            {
                var serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = 8 * 1024 * 1024;
                var map = serializer.DeserializeObject(json) as Dictionary<string, object>;
                if (map == null)
                {
                    error = UiLanguage.T("manifest.json 格式无效。", "manifest.json format is invalid.");
                    return false;
                }

                var result = new OfflineBundleManifest();
                result.SchemaVersion = ReadInt(map, "schemaVersion", 0);
                if (result.SchemaVersion != CurrentSchemaVersion)
                {
                    error = UiLanguage.T(
                        "不支持的离线包清单版本：" + result.SchemaVersion + "（当前支持 v" + CurrentSchemaVersion + "）。",
                        "Unsupported bundle manifest schema version: " + result.SchemaVersion + ".");
                    return false;
                }
                result.CreatedUtc = ReadString(map, "createdUtc");
                result.ConsoleVersion = ReadString(map, "consoleVersion");
                result.MinConsoleVersion = ReadString(map, "minConsoleVersion");
                result.TargetArchitecture = ReadString(map, "targetArchitecture");
                result.TargetGpuSummary = ReadString(map, "targetGpuSummary");
                result.EngineChannel = ReadString(map, "engineChannel");
                result.EngineTag = ReadString(map, "engineTag");
                result.EngineVersion = ReadString(map, "engineVersion");
                result.EngineAssetName = ReadString(map, "engineAssetName");
                result.Provenance = ReadString(map, "provenance");
                result.ProvenanceDetail = ReadString(map, "provenanceDetail");
                result.DriverRequirement = ReadString(map, "driverRequirement");
                result.PythonVersion = ReadString(map, "pythonVersion");
                result.UvVersion = ReadString(map, "uvVersion");
                result.IncludesModels = ReadBool(map, "includesModels");
                result.Notes = ReadString(map, "notes");

                if (result.ParseArchitecture() == WindowsArchitectureKind.Unknown)
                {
                    error = UiLanguage.T("离线包目标架构无效。", "Invalid target architecture in manifest.");
                    return false;
                }
                if (result.ParseEngineChannel() == EngineChannelKind.Unknown)
                {
                    error = UiLanguage.T("离线包引擎渠道无效。", "Invalid engine channel in manifest.");
                    return false;
                }

                object rawFiles;
                var filesArr = map.TryGetValue("files", out rawFiles) ? rawFiles as object[] : null;
                if (filesArr == null || filesArr.Length == 0)
                {
                    error = UiLanguage.T("离线包清单缺少文件列表。", "Bundle manifest contains no files.");
                    return false;
                }

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < filesArr.Length; i++)
                {
                    var fm = filesArr[i] as Dictionary<string, object>;
                    if (fm == null)
                    {
                        error = UiLanguage.T("离线包清单包含无效文件项。", "Bundle manifest contains an invalid file entry.");
                        return false;
                    }
                    string rel = ReadString(fm, "path").Replace('\\', '/');
                    string pathError;
                    if (!OfflinePathGuard.IsSafeRelativePath(rel, out pathError))
                    {
                        error = UiLanguage.T("离线包清单包含不安全路径：", "Unsafe path in manifest: ") + rel + " (" + pathError + ")";
                        return false;
                    }
                    if (!seen.Add(rel))
                    {
                        error = UiLanguage.T("离线包清单包含重复路径：", "Duplicate path in manifest: ") + rel;
                        return false;
                    }
                    if (OfflinePathGuard.IsSensitiveOrForbiddenFile(rel))
                    {
                        error = UiLanguage.T("离线包清单包含禁止打包的私密/本机文件：", "Forbidden local/private file in manifest: ") + rel;
                        return false;
                    }
                    long size = ReadLong(fm, "size", -1);
                    string sha = ReadString(fm, "sha256").ToLowerInvariant();
                    if (size < 0 || !BasaltReleaseManifestVerifier.IsSha256(sha))
                    {
                        error = UiLanguage.T("离线包清单文件校验字段无效：", "Invalid size or SHA-256 for manifest entry: ") + rel;
                        return false;
                    }
                    result.Files.Add(new OfflineBundleFileEntry
                    {
                        Path = rel,
                        Role = ReadString(fm, "role"),
                        Size = size,
                        Sha256 = sha,
                        Required = ReadBool(fm, "required", true)
                    });
                }

                manifest = result;
                return true;
            }
            catch (Exception ex)
            {
                error = UiLanguage.T("解析 manifest.json 失败：", "Failed to parse manifest.json: ") + ex.Message;
                return false;
            }
        }

        private static string ReadString(Dictionary<string, object> map, string key)
        {
            object v;
            return map.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
        }

        private static int ReadInt(Dictionary<string, object> map, string key, int fallback)
        {
            object v;
            int n;
            return map.TryGetValue(key, out v) && v != null &&
                int.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out n) ? n : fallback;
        }

        private static long ReadLong(Dictionary<string, object> map, string key, long fallback)
        {
            object v;
            long n;
            return map.TryGetValue(key, out v) && v != null &&
                long.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out n) ? n : fallback;
        }

        private static bool ReadBool(Dictionary<string, object> map, string key, bool fallback = false)
        {
            object v;
            if (!map.TryGetValue(key, out v) || v == null) return fallback;
            if (v is bool) return (bool)v;
            bool b;
            return bool.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out b) ? b : fallback;
        }

        internal static string FormatJson(string raw)
        {
            var sb = new StringBuilder(raw.Length + 256);
            bool inString = false;
            bool escaped = false;
            int indent = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (escaped)
                {
                    sb.Append(ch);
                    escaped = false;
                    continue;
                }
                if (inString)
                {
                    sb.Append(ch);
                    if (ch == '\\') escaped = true;
                    else if (ch == '"') inString = false;
                    continue;
                }
                switch (ch)
                {
                    case '"':
                        inString = true;
                        sb.Append(ch);
                        break;
                    case '{':
                    case '[':
                        sb.Append(ch);
                        indent++;
                        sb.AppendLine();
                        AppendIndent(sb, indent);
                        break;
                    case '}':
                    case ']':
                        indent = Math.Max(0, indent - 1);
                        sb.AppendLine();
                        AppendIndent(sb, indent);
                        sb.Append(ch);
                        break;
                    case ',':
                        sb.Append(ch);
                        sb.AppendLine();
                        AppendIndent(sb, indent);
                        break;
                    case ':':
                        sb.Append(": ");
                        break;
                    default:
                        if (!char.IsWhiteSpace(ch)) sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }

        private static void AppendIndent(StringBuilder sb, int level)
        {
            for (int i = 0; i < level; i++) sb.Append("  ");
        }
    }

    internal static class OfflinePathGuard
    {
        private const long Fat32MaxFileBytes = 4294967295L; // 4 GiB - 1

        private static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        private static readonly HashSet<string> ForbiddenFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "control_prefs.ini",
            "launcher_paths.ini",
            "official_install_credentials.ini",
            "official_recovery_evidence.txt",
            "run_history.json",
            "control_error.log",
            "launcher_run.log"
        };

        internal static bool IsSafeRelativePath(string relativePath, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                error = "empty path";
                return false;
            }
            string normalized = relativePath.Replace('\\', '/');
            if (normalized.StartsWith("/", StringComparison.Ordinal) ||
                normalized.StartsWith("//", StringComparison.Ordinal) ||
                normalized.EndsWith("/", StringComparison.Ordinal))
            {
                error = "rooted or trailing slash";
                return false;
            }
            if (normalized.Length >= 2 && char.IsLetter(normalized[0]) && normalized[1] == ':')
            {
                error = "drive prefix";
                return false;
            }
            for (int i = 0; i < normalized.Length; i++)
            {
                char ch = normalized[i];
                if (ch < 32 || ch == ':' || ch == '*' || ch == '?' || ch == '"' ||
                    ch == '<' || ch == '>' || ch == '|')
                {
                    error = "invalid character";
                    return false;
                }
            }
            string[] parts = normalized.Split('/');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.Length == 0 || part == "." || part == "..")
                {
                    error = "traversal segment";
                    return false;
                }
                if (part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal))
                {
                    error = "trailing dot or space";
                    return false;
                }
                int dot = part.IndexOf('.');
                string stem = dot >= 0 ? part.Substring(0, dot) : part;
                if (ReservedNames.Contains(stem))
                {
                    error = "reserved Windows device name";
                    return false;
                }
            }
            return true;
        }

        internal static string SafeCombine(string baseDir, string relativePath)
        {
            string error;
            if (!IsSafeRelativePath(relativePath, out error))
            {
                throw new InvalidDataException("不安全的相对路径：" + relativePath + " (" + error + ")");
            }
            string root = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string combined = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!combined.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("路径超出目标目录范围：" + relativePath);
            }
            return combined;
        }

        internal static bool IsSensitiveOrForbiddenFile(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return true;
            string norm = relativePath.Replace('\\', '/').TrimStart('/');
            string fileName = Path.GetFileName(norm);
            if (ForbiddenFileNames.Contains(fileName)) return true;
            if (fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".key", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".pem", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            string lower = "/" + norm.ToLowerInvariant();
            if (lower.Contains("/.venv/") || lower.Contains("/.basalt-runtime/") ||
                lower.Contains("/console-profiles/") || lower.Contains("/__pycache__/"))
            {
                return true;
            }
            return false;
        }

        internal static bool IsReparsePoint(string path)
        {
            try
            {
                if (!File.Exists(path) && !Directory.Exists(path)) return false;
                FileAttributes attrs = File.GetAttributes(path);
                return (attrs & FileAttributes.ReparsePoint) != 0;
            }
            catch
            {
                return true;
            }
        }

        internal static bool HasReparsePointInAncestors(string path)
        {
            try
            {
                string current = Path.GetFullPath(path);
                while (!string.IsNullOrWhiteSpace(current))
                {
                    if ((File.Exists(current) || Directory.Exists(current)) && IsReparsePoint(current))
                        return true;
                    string parent = Path.GetDirectoryName(current);
                    if (string.IsNullOrWhiteSpace(parent) ||
                        string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                        break;
                    current = parent;
                }
            }
            catch
            {
                return true;
            }
            return false;
        }

        internal static bool HasReparsePointInTree(string directory, out string offendingPath)
        {
            offendingPath = "";
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return false;
            if (HasReparsePointInAncestors(directory))
            {
                offendingPath = directory;
                return true;
            }
            try
            {
                var stack = new Stack<string>();
                stack.Push(Path.GetFullPath(directory));
                while (stack.Count > 0)
                {
                    string dir = stack.Pop();
                    foreach (string sub in Directory.GetDirectories(dir))
                    {
                        if (IsReparsePoint(sub))
                        {
                            offendingPath = sub;
                            return true;
                        }
                        stack.Push(sub);
                    }
                    foreach (string file in Directory.GetFiles(dir))
                    {
                        if (IsReparsePoint(file))
                        {
                            offendingPath = file;
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                offendingPath = directory + " (" + ex.Message + ")";
                return true;
            }
            return false;
        }

        internal static bool CheckFat32Limit(string targetDirectory, IList<long> fileSizes, out string error)
        {
            error = "";
            if (fileSizes == null || fileSizes.Count == 0) return true;
            long largest = 0;
            for (int i = 0; i < fileSizes.Count; i++)
            {
                if (fileSizes[i] > largest) largest = fileSizes[i];
            }
            if (largest < Fat32MaxFileBytes) return true;
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(targetDirectory));
                if (string.IsNullOrWhiteSpace(root)) return true;
                var drive = new DriveInfo(root);
                if (!drive.IsReady) return true;
                if (string.Equals(drive.DriveFormat, "FAT32", StringComparison.OrdinalIgnoreCase))
                {
                    error = UiLanguage.T(
                        "目标盘 " + root.TrimEnd('\\') + " 为 FAT32 格式，无法保存超过 4 GiB 的单个文件（最大文件 " +
                        (largest / 1073741824.0).ToString("0.00", CultureInfo.InvariantCulture) +
                        " GiB）。请改用 NTFS 或 exFAT 分区/U 盘。",
                        "Target drive " + root.TrimEnd('\\') + " uses FAT32 and cannot store files >= 4 GiB (largest file " +
                        (largest / 1073741824.0).ToString("0.00", CultureInfo.InvariantCulture) +
                        " GiB). Use NTFS or exFAT instead.");
                    return false;
                }
            }
            catch
            {
            }
            return true;
        }

        internal static string ComputeSha256(string filePath)
        {
            using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }
    }

    internal sealed class OfflinePylockWheel
    {
        internal string Name = "";
        internal string Version = "";
        internal string FileName = "";
        internal string Url = "";
        internal long Size = -1;
        internal string Sha256 = "";
    }

    /// <summary>
    /// Parses PEP 751 pylock.toml produced by `uv pip compile --format pylock.toml`.
    /// Strictly rejects packages without a wheel (sdist-only) so offline target
    /// machines never require compilers or remote build isolation.
    /// </summary>
    internal static class OfflinePylockParser
    {
        internal static bool TryParse(string tomlContent, out List<OfflinePylockWheel> wheels, out string error)
        {
            var parsedWheels = new List<OfflinePylockWheel>();
            wheels = parsedWheels;
            error = "";
            if (string.IsNullOrWhiteSpace(tomlContent))
            {
                error = UiLanguage.T("依赖锁文件 pylock.toml 为空。", "pylock.toml is empty.");
                return false;
            }

            string[] lines = tomlContent.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            string section = "";
            string pkgName = "";
            string pkgVersion = "";
            bool hasWheelInPkg = false;
            bool hasSdistInPkg = false;
            OfflinePylockWheel currentWheel = null;

            Action finalizeWheel = delegate
            {
                if (currentWheel != null)
                {
                    if (string.IsNullOrWhiteSpace(currentWheel.FileName) &&
                        !string.IsNullOrWhiteSpace(currentWheel.Url))
                    {
                        currentWheel.FileName = FileNameFromUrl(currentWheel.Url);
                    }
                    parsedWheels.Add(currentWheel);
                    hasWheelInPkg = true;
                    currentWheel = null;
                }
            };

            string rejectReason = "";
            Action finalizePackage = delegate
            {
                finalizeWheel();
                if (!string.IsNullOrWhiteSpace(pkgName) && !hasWheelInPkg && hasSdistInPkg &&
                    string.IsNullOrWhiteSpace(rejectReason))
                {
                    rejectReason = UiLanguage.T(
                        "依赖包 " + pkgName + (string.IsNullOrWhiteSpace(pkgVersion) ? "" : "==" + pkgVersion) +
                        " 仅有源码包（sdist）而无预编译 wheel，无法用于纯离线安装。",
                        "Package " + pkgName + (string.IsNullOrWhiteSpace(pkgVersion) ? "" : "==" + pkgVersion) +
                        " only has a source distribution (sdist) and no wheel; cannot be bundled for offline install.");
                }
                pkgName = "";
                pkgVersion = "";
                hasWheelInPkg = false;
                hasSdistInPkg = false;
            };

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#') continue;

                if (line.StartsWith("[[", StringComparison.Ordinal) && line.EndsWith("]]", StringComparison.Ordinal))
                {
                    string header = line.Substring(2, line.Length - 4).Trim();
                    if (string.Equals(header, "packages", StringComparison.Ordinal))
                    {
                        finalizePackage();
                        if (!string.IsNullOrWhiteSpace(rejectReason))
                        {
                            error = rejectReason;
                            return false;
                        }
                        section = "packages";
                    }
                    else if (string.Equals(header, "packages.wheels", StringComparison.Ordinal))
                    {
                        finalizeWheel();
                        section = "packages.wheels";
                        currentWheel = new OfflinePylockWheel
                        {
                            Name = pkgName,
                            Version = pkgVersion
                        };
                    }
                    else
                    {
                        finalizeWheel();
                        section = header;
                    }
                    continue;
                }

                if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
                {
                    string header = line.Substring(1, line.Length - 2).Trim();
                    if (string.Equals(header, "packages.sdist", StringComparison.Ordinal))
                    {
                        finalizeWheel();
                        hasSdistInPkg = true;
                    }
                    else if (string.Equals(header, "packages.wheels.hashes", StringComparison.Ordinal))
                    {
                        section = "packages.wheels.hashes";
                        continue;
                    }
                    else
                    {
                        finalizeWheel();
                    }
                    section = header;
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string rawVal = line.Substring(eq + 1).Trim();

                if (section == "packages")
                {
                    if (key == "name") pkgName = UnquoteTomlString(rawVal);
                    else if (key == "version") pkgVersion = UnquoteTomlString(rawVal);
                    else if (key == "wheels")
                    {
                        string wheelsVal = rawVal;
                        if (wheelsVal.StartsWith("[", StringComparison.Ordinal) &&
                            !wheelsVal.EndsWith("]", StringComparison.Ordinal))
                        {
                            var multi = new StringBuilder(wheelsVal);
                            while (i + 1 < lines.Length)
                            {
                                i++;
                                string nextLine = lines[i].Trim();
                                if (nextLine.Length == 0 || nextLine[0] == '#') continue;
                                multi.Append(' ').Append(nextLine);
                                if (nextLine.EndsWith("]", StringComparison.Ordinal) ||
                                    nextLine.IndexOf(']') >= 0)
                                {
                                    break;
                                }
                            }
                            wheelsVal = multi.ToString();
                        }
                        // Inline array form: wheels = [ { name = "...", url = "...", size = ..., hashes = { sha256 = "..." } } ]
                        ParseInlineWheels(wheelsVal, pkgName, pkgVersion, parsedWheels, ref hasWheelInPkg);
                    }
                    else if (key == "sdist")
                    {
                        hasSdistInPkg = true;
                    }
                }
                else if (section == "packages.wheels" && currentWheel != null)
                {
                    if (key == "name") currentWheel.FileName = UnquoteTomlString(rawVal);
                    else if (key == "url") currentWheel.Url = UnquoteTomlString(rawVal);
                    else if (key == "size")
                    {
                        long sz;
                        if (long.TryParse(rawVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out sz))
                            currentWheel.Size = sz;
                    }
                    else if (key == "hashes")
                    {
                        Match m = Regex.Match(rawVal, @"sha256\s*=\s*""([0-9a-fA-F]{64})""");
                        if (m.Success) currentWheel.Sha256 = m.Groups[1].Value.ToLowerInvariant();
                    }
                }
                else if (section == "packages.wheels.hashes" && currentWheel != null)
                {
                    if (key == "sha256")
                    {
                        string sha = UnquoteTomlString(rawVal).ToLowerInvariant();
                        if (BasaltReleaseManifestVerifier.IsSha256(sha))
                            currentWheel.Sha256 = sha;
                    }
                }
            }

            finalizePackage();
            if (!string.IsNullOrWhiteSpace(rejectReason))
            {
                error = rejectReason;
                return false;
            }
            if (wheels.Count == 0)
            {
                error = UiLanguage.T("pylock.toml 中未解析到任何预编译 wheel。", "No prebuilt wheels found in pylock.toml.");
                return false;
            }
            for (int i = 0; i < wheels.Count; i++)
            {
                OfflinePylockWheel w = wheels[i];
                if (string.IsNullOrWhiteSpace(w.Url) || string.IsNullOrWhiteSpace(w.FileName))
                {
                    error = UiLanguage.T("wheel 条目缺少下载地址或文件名：", "Wheel entry missing URL or filename: ") + w.Name;
                    return false;
                }
                if (!w.FileName.EndsWith(".whl", StringComparison.OrdinalIgnoreCase))
                {
                    error = UiLanguage.T("仅允许打包预编译 .whl 文件：", "Only prebuilt .whl files are allowed: ") + w.FileName;
                    return false;
                }
            }
            return true;
        }

        private static void ParseInlineWheels(string inlineArray, string pkgName, string pkgVersion,
            List<OfflinePylockWheel> wheels, ref bool hasWheelInPkg)
        {
            MatchCollection objects = Regex.Matches(inlineArray ?? "", @"\{[^{}]*(?:\{[^{}]*\}[^{}]*)*\}");
            for (int i = 0; i < objects.Count; i++)
            {
                string block = objects[i].Value;
                var w = new OfflinePylockWheel
                {
                    Name = pkgName,
                    Version = pkgVersion
                };
                Match nm = Regex.Match(block, @"\bname\s*=\s*""([^""]+)""");
                if (nm.Success) w.FileName = nm.Groups[1].Value;
                Match um = Regex.Match(block, @"\burl\s*=\s*""([^""]+)""");
                if (um.Success) w.Url = um.Groups[1].Value;
                Match sm = Regex.Match(block, @"\bsize\s*=\s*(\d+)");
                long sz;
                if (sm.Success && long.TryParse(sm.Groups[1].Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out sz))
                {
                    w.Size = sz;
                }
                Match hm = Regex.Match(block, @"\bsha256\s*=\s*""([0-9a-fA-F]{64})""");
                if (hm.Success) w.Sha256 = hm.Groups[1].Value.ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(w.FileName) && !string.IsNullOrWhiteSpace(w.Url))
                {
                    w.FileName = FileNameFromUrl(w.Url);
                }
                if (!string.IsNullOrWhiteSpace(w.Url))
                {
                    wheels.Add(w);
                    hasWheelInPkg = true;
                }
            }
        }

        private static string FileNameFromUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "";
            try
            {
                Uri uri = new Uri(url);
                string seg = uri.Segments[uri.Segments.Length - 1];
                return Uri.UnescapeDataString(seg);
            }
            catch
            {
                return "";
            }
        }

        private static string UnquoteTomlString(string raw)
        {
            string s = (raw ?? "").Trim();
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
            {
                return s.Substring(1, s.Length - 2).Replace("\\\"", "\"").Replace("\\\\", "\\");
            }
            if (s.Length >= 2 && s[0] == '\'' && s[s.Length - 1] == '\'')
            {
                return s.Substring(1, s.Length - 2);
            }
            return s;
        }
    }

    /// <summary>
    /// Pure C# safe .tar.gz extractor for python-build-standalone archives.
    /// Rejects path traversal, symlinks, hardlinks, special device nodes, and
    /// oversized total extraction volume without relying on external tar.exe.
    /// </summary>
    internal static class OfflineTarGzExtractor
    {
        internal const long DefaultMaxTotalBytes = 2L * 1024L * 1024L * 1024L; // 2 GiB

        internal static void ExtractSafely(string tarGzPath, string destinationDir,
            long maxTotalBytes = DefaultMaxTotalBytes,
            CancellationToken cancel = default(CancellationToken))
        {
            if (string.IsNullOrWhiteSpace(tarGzPath) || !File.Exists(tarGzPath))
                throw new FileNotFoundException("找不到归档文件", tarGzPath);
            Directory.CreateDirectory(destinationDir);
            string fullRoot = Path.GetFullPath(destinationDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            long extractedTotal = 0;
            byte[] header = new byte[512];
            byte[] buffer = new byte[65536];
            string pendingLongName = null;

            using (var fileStream = new FileStream(tarGzPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var gzip = new GZipStream(fileStream, CompressionMode.Decompress))
            {
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    int read = ReadExact(gzip, header, 512);
                    if (read == 0) break;
                    if (read < 512)
                        throw new InvalidDataException("tar.gz 归档头被截断。");
                    if (IsZeroBlock(header)) break;

                    string name = ReadAscii(header, 0, 100);
                    string prefix = ReadAscii(header, 345, 155);
                    if (!string.IsNullOrEmpty(prefix))
                        name = prefix + "/" + name;
                    if (!string.IsNullOrEmpty(pendingLongName))
                    {
                        name = pendingLongName;
                        pendingLongName = null;
                    }

                    long size = ReadOctal(header, 124, 12);
                    if (size < 0) throw new InvalidDataException("tar 归档条目大小无效。");
                    char typeFlag = (char)header[156];

                    long paddedSkip = (512 - (size % 512)) % 512;

                    if (typeFlag == 'L')
                    {
                        byte[] nameBytes = ReadBytes(gzip, (int)Math.Min(size, 65536));
                        pendingLongName = Encoding.UTF8.GetString(nameBytes).TrimEnd('\0', '\r', '\n');
                        if (size > nameBytes.Length) SkipBytes(gzip, size - nameBytes.Length);
                        SkipBytes(gzip, paddedSkip);
                        continue;
                    }
                    if (typeFlag == 'x' || typeFlag == 'g')
                    {
                        byte[] paxBytes = ReadBytes(gzip, (int)Math.Min(size, 65536));
                        if (typeFlag == 'x')
                        {
                            string paxPath = ParsePaxPath(Encoding.UTF8.GetString(paxBytes));
                            if (!string.IsNullOrEmpty(paxPath)) pendingLongName = paxPath;
                        }
                        if (size > paxBytes.Length) SkipBytes(gzip, size - paxBytes.Length);
                        SkipBytes(gzip, paddedSkip);
                        continue;
                    }
                    if (typeFlag == '1' || typeFlag == '2' || typeFlag == '3' ||
                        typeFlag == '4' || typeFlag == '6')
                    {
                        throw new InvalidDataException(
                            "归档包含不安全的链接或设备节点（type=" + typeFlag + "）：" + name);
                    }

                    string normalized = (name ?? "").Replace('\\', '/');
                    if (normalized.StartsWith("./", StringComparison.Ordinal))
                        normalized = normalized.Substring(2);
                    normalized = normalized.TrimEnd('/');
                    if (string.IsNullOrEmpty(normalized) || normalized == ".")
                    {
                        SkipBytes(gzip, size + paddedSkip);
                        continue;
                    }

                    if (typeFlag == '5')
                    {
                        string dirPath = OfflinePathGuard.SafeCombine(fullRoot, normalized);
                        Directory.CreateDirectory(dirPath);
                        SkipBytes(gzip, size + paddedSkip);
                        continue;
                    }

                    if (typeFlag == '\0' || typeFlag == '0')
                    {
                        extractedTotal += size;
                        if (extractedTotal > maxTotalBytes)
                            throw new InvalidDataException("tar.gz 解压总大小超出安全上限。");

                        string targetFile = OfflinePathGuard.SafeCombine(fullRoot, normalized);
                        string parent = Path.GetDirectoryName(targetFile);
                        if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);

                        using (var outStream = new FileStream(targetFile, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            long remaining = size;
                            while (remaining > 0)
                            {
                                cancel.ThrowIfCancellationRequested();
                                int want = (int)Math.Min(buffer.Length, remaining);
                                int got = gzip.Read(buffer, 0, want);
                                if (got <= 0)
                                    throw new EndOfStreamException("tar.gz 文件数据被截断：" + normalized);
                                outStream.Write(buffer, 0, got);
                                remaining -= got;
                            }
                        }
                        SkipBytes(gzip, paddedSkip);
                    }
                    else
                    {
                        SkipBytes(gzip, size + paddedSkip);
                    }
                }
            }
        }

        private static bool IsZeroBlock(byte[] block)
        {
            for (int i = 0; i < block.Length; i++)
            {
                if (block[i] != 0) return false;
            }
            return true;
        }

        private static int ReadExact(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int n = stream.Read(buffer, offset, count - offset);
                if (n <= 0) return offset;
                offset += n;
            }
            return offset;
        }

        private static byte[] ReadBytes(Stream stream, int count)
        {
            byte[] buf = new byte[count];
            int got = ReadExact(stream, buf, count);
            if (got < count) throw new EndOfStreamException("tar.gz 扩展头被截断。");
            return buf;
        }

        private static void SkipBytes(Stream stream, long count)
        {
            byte[] scratch = new byte[8192];
            long remaining = count;
            while (remaining > 0)
            {
                int got = stream.Read(scratch, 0, (int)Math.Min(scratch.Length, remaining));
                if (got <= 0) break;
                remaining -= got;
            }
        }

        private static string ReadAscii(byte[] buffer, int offset, int length)
        {
            int end = offset;
            int max = Math.Min(buffer.Length, offset + length);
            while (end < max && buffer[end] != 0) end++;
            return Encoding.UTF8.GetString(buffer, offset, end - offset);
        }

        private static long ReadOctal(byte[] buffer, int offset, int length)
        {
            string raw = ReadAscii(buffer, offset, length).Trim();
            if (raw.Length == 0) return 0;
            long value = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (ch < '0' || ch > '7') return -1;
                value = (value << 3) + (ch - '0');
            }
            return value;
        }

        private static string ParsePaxPath(string content)
        {
            if (string.IsNullOrEmpty(content)) return null;
            string[] lines = content.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                int space = line.IndexOf(' ');
                if (space <= 0 || space + 1 >= line.Length) continue;
                string kv = line.Substring(space + 1);
                if (kv.StartsWith("path=", StringComparison.Ordinal))
                {
                    return kv.Substring(5);
                }
            }
            return null;
        }
    }
}
