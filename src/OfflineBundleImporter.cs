using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BasaltLauncher
{
    internal enum OfflineModelAttachMode
    {
        None,
        UseExistingDirectory,
        CopyBundledModels
    }

    internal sealed class OfflineBundlePreflight
    {
        internal bool Valid;
        internal bool ArchitectureMatches;
        internal bool ProvenanceVerified;
        internal bool IsUpgrade;
        internal bool VcRuntimeInstalled;
        internal bool DiskSpaceOk = true;
        internal bool HasReparsePoints;
        internal bool MinConsoleVersionOk = true;
        internal bool IsArchive;
        internal string ArchivePath = "";
        internal string BundleDirectory = "";
        internal OfflineBundleManifest Manifest;
        internal OfflineBundleProvenance Provenance = OfflineBundleProvenance.CustomUnverified;
        internal string ProvenanceSummary = "";
        internal string GpuWarning = "";
        internal string DriverSummary = "";
        internal string Error = "";
        internal long RequiredBytes;
        internal long AvailableBytes;
        internal readonly List<string> Warnings = new List<string>();
        internal readonly List<OfflineBundleFileEntry> BundledModels = new List<OfflineBundleFileEntry>();
    }

    internal sealed class OfflineBundleImportOptions
    {
        internal string BundleDirectory = "";
        internal string TargetDirectory = "";
        internal OfflineModelAttachMode ModelMode = OfflineModelAttachMode.None;
        internal string ExistingModelsDirectory = "";
        internal bool OverwriteExistingModels;
        internal bool PersistOfflineMode = false;
    }

    internal sealed class OfflineBundleImportProgress
    {
        internal int Step;
        internal int TotalSteps = 8;
        internal int Percent;
        internal string Message = "";
        internal string Detail = "";
    }

    internal sealed class OfflineBundleImportResult
    {
        internal bool Success;
        internal string TargetDirectory = "";
        internal string ModelsDirectory = "";
        internal string PythonExecutable = "";
        internal OfflineBundleProvenance Provenance = OfflineBundleProvenance.CustomUnverified;
        internal bool OfficialCredentialGranted;
        internal bool RolledBack;
        internal bool RestartRequired;
        internal string Error = "";
        internal readonly List<string> CopiedModels = new List<string>();
        internal readonly List<string> SkippedModels = new List<string>();
    }

    internal static class OfflineBundleImporter
    {
        // Test seam: allow exercising the full import + rollback pipeline with
        // synthetic Python/engine fixtures without executing real large CUDA installs.
        internal static Func<string, OfflineBundleManifest, string, Action<SetupProgressUpdate>, CancellationToken, string>
            OfflineRuntimePrepareOverrideForTests { get; set; }
        internal static Func<string, string, bool> DeepVerifyOverrideForTests { get; set; }
        internal static Func<string, bool> VcInstallOverrideForTests { get; set; }
        internal static Func<WindowsArchitectureKind> HostArchitectureOverrideForTests { get; set; }

        private static WindowsArchitectureKind HostArch
        {
            get
            {
                return HostArchitectureOverrideForTests != null
                    ? HostArchitectureOverrideForTests()
                    : WindowsArchitecture.CurrentOs;
            }
        }

        internal static bool IsBundleArchivePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                return File.Exists(path) && path.Trim().EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        internal static string CheckBundleGpu(IList<GpuReading> cards, WindowsArchitectureKind arch,
            string primary, EngineChannelKind channel)
        {
            string target = OfflineBundleBuilder.DefaultGpuSummary(arch, channel);
            if (cards == null || cards.Count == 0)
                return UiLanguage.T("未检测到可用显卡，离线包目标为 ", "GPU not detected. Bundle target: ") + target;
            if (EngineGpuRecommendation.IsChannelCompatible(cards, arch, primary, channel)) return "";
            return UiLanguage.T("主卡可能不匹配，离线包需要 ", "Primary GPU may not match. Bundle requires ") + target;
        }

        internal static OfflineBundlePreflight InspectBundle(string bundleDir, string targetDir = null)
        {
            var pf = new OfflineBundlePreflight();
            if (string.IsNullOrWhiteSpace(bundleDir))
            {
                pf.Error = UiLanguage.T("请选择离线部署包压缩包或目录。", "Select an offline bundle ZIP or directory.");
                return pf;
            }
            bool isArchive = IsBundleArchivePath(bundleDir);
            if (!isArchive && !Directory.Exists(bundleDir))
            {
                pf.Error = UiLanguage.T("所选离线部署包文件或目录不存在。", "Selected offline bundle file or directory does not exist.");
                return pf;
            }
            string fullBundle;
            try { fullBundle = Path.GetFullPath(bundleDir); }
            catch
            {
                pf.Error = UiLanguage.T("离线部署包路径无效。", "Offline bundle path is invalid.");
                return pf;
            }
            pf.BundleDirectory = fullBundle;
            pf.IsArchive = isArchive;
            pf.ArchivePath = isArchive ? fullBundle : "";

            OfflineBundleManifest manifest = null;
            long archiveSize = 0;
            string provErr = "";

            if (isArchive)
            {
                try
                {
                    if (OfflinePathGuard.HasReparsePointInAncestors(fullBundle))
                    {
                        pf.HasReparsePoints = true;
                        pf.Error = UiLanguage.T(
                            "离线包路径包含符号链接或联接点（不安全），已拒绝导入。",
                            "Offline bundle path is under an unsafe symlink/junction.");
                        return pf;
                    }
                    archiveSize = new FileInfo(fullBundle).Length;
                    using (ZipArchive archive = ZipFile.OpenRead(fullBundle))
                    {
                        string entryPrefix;
                        ZipArchiveEntry manifestEntry = FindArchiveManifestEntry(archive, out entryPrefix);
                        if (manifestEntry == null)
                        {
                            pf.Error = UiLanguage.T("压缩包内未找到 manifest.json，不是有效的 Basalt 离线部署包。",
                                "manifest.json not found in ZIP archive.");
                            return pf;
                        }
                        string json;
                        using (var sr = new StreamReader(manifestEntry.Open(), Encoding.UTF8))
                        {
                            json = sr.ReadToEnd();
                        }
                        string manifestErr;
                        if (!OfflineBundleManifest.TryParse(json, out manifest, out manifestErr))
                        {
                            pf.Error = manifestErr;
                            return pf;
                        }
                        pf.Manifest = manifest;
                        pf.Provenance = manifest.ParseProvenance();
                        pf.ProvenanceVerified = VerifyProvenanceOfflineFromArchive(archive, entryPrefix, manifest, out provErr);
                    }
                }
                catch (Exception ex)
                {
                    pf.Error = UiLanguage.T("无法读取离线部署压缩包：", "Failed to read offline bundle ZIP: ") + ex.Message;
                    return pf;
                }
            }
            else
            {
                // Reparse-point check before reading any bundle files
                string badReparse;
                if (OfflinePathGuard.HasReparsePointInTree(fullBundle, out badReparse))
                {
                    pf.HasReparsePoints = true;
                    pf.Error = UiLanguage.T(
                        "检测到符号链接或联接点（不安全），已拒绝导入：" + badReparse,
                        "Unsafe symlink/junction detected; import refused: " + badReparse);
                    return pf;
                }

                string manifestErr;
                if (!OfflineBundleManifest.TryLoad(Path.Combine(fullBundle, OfflineBundleManifest.FileName),
                    out manifest, out manifestErr))
                {
                    pf.Error = manifestErr;
                    return pf;
                }
                pf.Manifest = manifest;
                pf.Provenance = manifest.ParseProvenance();
                pf.ProvenanceVerified = VerifyProvenanceOffline(fullBundle, manifest, out provErr);
            }

            // Check minConsoleVersion
            if (!string.IsNullOrWhiteSpace(manifest.MinConsoleVersion) &&
                BasaltUpdateChecker.CompareVersions(LauncherUpdateChecker.CurrentVersion, manifest.MinConsoleVersion) < 0)
            {
                pf.MinConsoleVersionOk = false;
                pf.Error = UiLanguage.T(
                    "此离线包需要控制台 v" + manifest.MinConsoleVersion + " 或更新版本（当前 v" +
                    LauncherUpdateChecker.CurrentVersion + "）。请直接运行包内 launcher\\离线启动.bat。",
                    "This bundle requires console v" + manifest.MinConsoleVersion + " or newer (current v" +
                    LauncherUpdateChecker.CurrentVersion + "). Run launcher\\离线启动.bat instead.");
                return pf;
            }

            // Target architecture match
            WindowsArchitectureKind bundleArch = manifest.ParseArchitecture();
            WindowsArchitectureKind hostArch = HostArch;
            pf.ArchitectureMatches = hostArch == bundleArch;
            if (!pf.ArchitectureMatches)
            {
                pf.Error = UiLanguage.T(
                    "离线包架构（" + WindowsArchitecture.Label(bundleArch) + "）与本机架构（" +
                    WindowsArchitecture.Label(hostArch) + "）不匹配，已拒绝导入。",
                    "Bundle architecture (" + WindowsArchitecture.Label(bundleArch) + ") does not match host (" +
                    WindowsArchitecture.Label(hostArch) + ").");
                return pf;
            }

            // Collect bundled models
            pf.BundledModels.AddRange(manifest.FindAllByRole(OfflineBundleFileRole.Model));

            // Offline provenance result (separate from integrity!)
            if (pf.Provenance == OfflineBundleProvenance.OfficialSigned)
            {
                if (!pf.ProvenanceVerified)
                {
                    pf.Error = UiLanguage.T(
                        "离线包声称为官方签名版，但离线签名复验失败：" + provErr,
                        "Bundle claims official signature, but offline verification failed: " + provErr);
                    return pf;
                }
                pf.ProvenanceSummary = UiLanguage.T(
                    "官方签名已通过离线 MiniSign 验证",
                    "Official signature verified offline via MiniSign");
            }
            else if (pf.Provenance == OfflineBundleProvenance.CommunityDigest)
            {
                pf.ProvenanceSummary = UiLanguage.T(
                    "社区正式版（仅摘要校验，不授予官方在线更新凭据）",
                    "Community release (digest checked; no official update credential)");
                pf.Warnings.Add(pf.ProvenanceSummary);
            }
            else
            {
                pf.ProvenanceSummary = UiLanguage.T(
                    "自制/未验签离线包（仅清单完整性校验，不授予官方在线更新凭据）",
                    "Custom/unverified bundle (integrity only; no official update credential)");
                pf.Warnings.Add(pf.ProvenanceSummary);
            }

            // VC++ status
            pf.VcRuntimeInstalled = RuntimeEnvironment.VisualCppInstalled();
            if (!pf.VcRuntimeInstalled)
            {
                pf.Warnings.Add(UiLanguage.T(
                    "本机缺少 VC++ 运行库，导入时将尝试使用随包安装包进行安装。",
                    "VC++ runtime is missing; installer will attempt to install the bundled copy."));
            }

            // Allow staging for a different machine, but never call an unknown GPU verified.
            try
            {
                pf.GpuWarning = CheckBundleGpu(GpuInfo.Read(), hostArch,
                    GpuInfo.ReadPreferredPrimaryUuid(), manifest.ParseEngineChannel());
            }
            catch (Exception)
            {
                pf.GpuWarning = CheckBundleGpu(null, hostArch, "", manifest.ParseEngineChannel());
            }
            if (pf.GpuWarning.Length > 0) pf.Warnings.Insert(0, pf.GpuWarning);

            // GPU / driver advisory
            try
            {
                string driverVersion = GpuInfo.ReadDriverVersion();
                if (!string.IsNullOrWhiteSpace(driverVersion))
                {
                    DriverRequirementCheck check = WindowsDriverRequirements.Evaluate(hostArch, driverVersion);
                    string statusLabel = check.Status == DriverRequirementStatus.Supported
                        ? UiLanguage.T("已满足", "Supported")
                        : (check.Status == DriverRequirementStatus.BelowMinimum
                            ? UiLanguage.T("低于要求", "Too old")
                            : UiLanguage.T("未验证", "Unverified"));
                    pf.DriverSummary = driverVersion + " (" + statusLabel + ")";
                    if (check.Status == DriverRequirementStatus.BelowMinimum &&
                        !string.IsNullOrWhiteSpace(check.Summary))
                    {
                        pf.Warnings.Add(check.Summary);
                    }
                }
                else
                {
                    pf.DriverSummary = UiLanguage.T("未验证", "Unverified");
                }
            }
            catch
            {
                pf.DriverSummary = UiLanguage.T("未验证", "Unverified");
            }

            // Disk space & upgrade detection
            long required = 0;
            for (int i = 0; i < manifest.Files.Count; i++)
            {
                if (manifest.Files[i].Required) required += manifest.Files[i].Size;
            }
            pf.RequiredBytes = required * 3 + archiveSize + 512L * 1024L * 1024L;
            if (!string.IsNullOrWhiteSpace(targetDir))
            {
                try
                {
                    string fullTarget = Path.GetFullPath(targetDir);
                    pf.IsUpgrade = RuntimeLayout.IsRoot(fullTarget);
                    if (OfflinePathGuard.HasReparsePointInAncestors(fullTarget))
                    {
                        pf.HasReparsePoints = true;
                        pf.Error = UiLanguage.T("目标安装目录位于符号链接或联接点下，请改用普通目录。",
                            "Target install directory is under a symlink/junction.");
                        return pf;
                    }
                    string volume = Path.GetPathRoot(fullTarget);
                    if (!string.IsNullOrWhiteSpace(volume))
                    {
                        var drive = new DriveInfo(volume);
                        if (drive.IsReady)
                        {
                            pf.AvailableBytes = drive.AvailableFreeSpace;
                            pf.DiskSpaceOk = pf.AvailableBytes >= pf.RequiredBytes;
                            if (!pf.DiskSpaceOk)
                            {
                                pf.Error = UiLanguage.T(
                                    "目标盘可用空间不足：需要约 " + SetupFormat.Bytes(pf.RequiredBytes) +
                                    "，当前可用 " + SetupFormat.Bytes(pf.AvailableBytes) + "。",
                                    "Insufficient disk space: need ~" + SetupFormat.Bytes(pf.RequiredBytes) +
                                    ", available " + SetupFormat.Bytes(pf.AvailableBytes) + ".");
                                return pf;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    pf.Error = UiLanguage.T("检查目标目录失败：", "Failed to inspect target directory: ") + ex.Message;
                    return pf;
                }
            }

            pf.Valid = true;
            return pf;
        }

        private static bool VerifyProvenanceOffline(string bundleDir, OfflineBundleManifest manifest,
            out string error)
        {
            error = "";
            OfflineBundleProvenance prov = manifest.ParseProvenance();
            if (prov != OfflineBundleProvenance.OfficialSigned)
            {
                // Integrity is verified separately; non-official bundles never get official trust.
                return true;
            }
            OfflineBundleFileEntry relEntry = manifest.FindByRole(OfflineBundleFileRole.OfficialManifest);
            OfflineBundleFileEntry sigEntry = manifest.FindByRole(OfflineBundleFileRole.OfficialSignature);
            OfflineBundleFileEntry zipEntry = manifest.FindByRole(OfflineBundleFileRole.EngineZip);
            if (relEntry == null || sigEntry == null || zipEntry == null)
            {
                error = "缺少 release.json、release.json.minisig 或引擎压缩包。";
                return false;
            }
            try
            {
                string relPath = OfflinePathGuard.SafeCombine(bundleDir, relEntry.Path);
                string sigPath = OfflinePathGuard.SafeCombine(bundleDir, sigEntry.Path);
                string zipPath = OfflinePathGuard.SafeCombine(bundleDir, zipEntry.Path);
                if (!File.Exists(relPath) || !File.Exists(sigPath) || !File.Exists(zipPath))
                {
                    error = "官方签名或引擎文件缺失。";
                    return false;
                }
                byte[] manifestBytes = File.ReadAllBytes(relPath);
                string sigText = File.ReadAllText(sigPath, Encoding.UTF8);
                BasaltReleaseManifest parsed;
                if (!BasaltReleaseManifestVerifier.TryVerifyAndParse(manifestBytes, sigText, out parsed, out error))
                {
                    return false;
                }
                BasaltReleaseManifestAsset selected;
                if (!BasaltReleaseManifestVerifier.TrySelectAsset(parsed, manifest.EngineTag,
                    manifest.ParseArchitecture(), out selected, out error))
                {
                    return false;
                }
                var zipInfo = new FileInfo(zipPath);
                string zipSha = OfflinePathGuard.ComputeSha256(zipPath);
                if (zipInfo.Length != selected.Size ||
                    !string.Equals(zipSha, selected.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    error = "引擎压缩包大小或 SHA-256 与官方签名清单不匹配。";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static ZipArchiveEntry FindArchiveManifestEntry(ZipArchive archive, out string prefix)
        {
            prefix = "";
            if (archive == null) return null;
            for (int i = 0; i < archive.Entries.Count; i++)
            {
                ZipArchiveEntry e = archive.Entries[i];
                string norm = (e.FullName ?? "").Replace('\\', '/').TrimStart('/');
                if (string.Equals(norm, OfflineBundleManifest.FileName, StringComparison.OrdinalIgnoreCase))
                {
                    prefix = "";
                    return e;
                }
            }
            // Also support a single top-level folder inside the ZIP (e.g. "Basalt-Offline-Bundle/manifest.json")
            for (int i = 0; i < archive.Entries.Count; i++)
            {
                ZipArchiveEntry e = archive.Entries[i];
                string norm = (e.FullName ?? "").Replace('\\', '/').TrimStart('/');
                int slash = norm.IndexOf('/');
                if (slash > 0 && slash == norm.LastIndexOf('/') &&
                    string.Equals(norm.Substring(slash + 1), OfflineBundleManifest.FileName, StringComparison.OrdinalIgnoreCase))
                {
                    prefix = norm.Substring(0, slash + 1);
                    return e;
                }
            }
            return null;
        }

        private static ZipArchiveEntry FindArchiveEntry(ZipArchive archive, string prefix, string relativePath)
        {
            if (archive == null || string.IsNullOrWhiteSpace(relativePath)) return null;
            string target = ((prefix ?? "") + relativePath.Replace('\\', '/').TrimStart('/')).TrimStart('/');
            for (int i = 0; i < archive.Entries.Count; i++)
            {
                ZipArchiveEntry e = archive.Entries[i];
                string norm = (e.FullName ?? "").Replace('\\', '/').TrimStart('/');
                if (string.Equals(norm, target, StringComparison.OrdinalIgnoreCase))
                {
                    return e;
                }
            }
            return null;
        }

        private static bool VerifyProvenanceOfflineFromArchive(ZipArchive archive, string prefix,
            OfflineBundleManifest manifest, out string error)
        {
            error = "";
            OfflineBundleProvenance prov = manifest.ParseProvenance();
            if (prov != OfflineBundleProvenance.OfficialSigned)
            {
                return true;
            }
            OfflineBundleFileEntry relEntry = manifest.FindByRole(OfflineBundleFileRole.OfficialManifest);
            OfflineBundleFileEntry sigEntry = manifest.FindByRole(OfflineBundleFileRole.OfficialSignature);
            OfflineBundleFileEntry zipEntry = manifest.FindByRole(OfflineBundleFileRole.EngineZip);
            if (relEntry == null || sigEntry == null || zipEntry == null)
            {
                error = "缺少 release.json、release.json.minisig 或引擎压缩包。";
                return false;
            }
            try
            {
                ZipArchiveEntry relZip = FindArchiveEntry(archive, prefix, relEntry.Path);
                ZipArchiveEntry sigZip = FindArchiveEntry(archive, prefix, sigEntry.Path);
                ZipArchiveEntry engZip = FindArchiveEntry(archive, prefix, zipEntry.Path);
                if (relZip == null || sigZip == null || engZip == null)
                {
                    error = "官方签名或引擎文件缺失。";
                    return false;
                }
                byte[] manifestBytes;
                using (var ms = new MemoryStream())
                using (Stream s = relZip.Open())
                {
                    s.CopyTo(ms);
                    manifestBytes = ms.ToArray();
                }
                string sigText;
                using (var sr = new StreamReader(sigZip.Open(), Encoding.UTF8))
                {
                    sigText = sr.ReadToEnd();
                }
                BasaltReleaseManifest parsed;
                if (!BasaltReleaseManifestVerifier.TryVerifyAndParse(manifestBytes, sigText, out parsed, out error))
                {
                    return false;
                }
                BasaltReleaseManifestAsset selected;
                if (!BasaltReleaseManifestVerifier.TrySelectAsset(parsed, manifest.EngineTag,
                    manifest.ParseArchitecture(), out selected, out error))
                {
                    return false;
                }
                string zipSha;
                using (SHA256 sha = SHA256.Create())
                using (Stream s = engZip.Open())
                {
                    byte[] hash = sha.ComputeHash(s);
                    zipSha = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
                }
                if (engZip.Length != selected.Size ||
                    !string.Equals(zipSha, selected.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    error = "引擎压缩包大小或 SHA-256 与官方签名清单不匹配。";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string ExtractBundleArchiveSafely(string archivePath, string destRoot,
            Action<OfflineBundleImportProgress> progress, CancellationToken cancel)
        {
            Directory.CreateDirectory(destRoot);
            string fullDest = Path.GetFullPath(destRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string manifestPrefix;
            using (ZipArchive archive = ZipFile.OpenRead(archivePath))
            {
                ZipArchiveEntry manifestEntry = FindArchiveManifestEntry(archive, out manifestPrefix);
                if (manifestEntry == null)
                {
                    throw new InvalidDataException("压缩包内未找到 manifest.json。");
                }
                const long maxManifestBytes = 8L * 1024L * 1024L;
                string manifestJson;
                using (Stream msSrc = manifestEntry.Open())
                using (var msBuf = new MemoryStream())
                {
                    byte[] tmp = new byte[64 * 1024];
                    long readTotal = 0;
                    int n;
                    while ((n = msSrc.Read(tmp, 0, tmp.Length)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        readTotal += n;
                        if (readTotal > maxManifestBytes)
                        {
                            throw new InvalidDataException("离线包 manifest.json 体积超出安全上限。");
                        }
                        msBuf.Write(tmp, 0, n);
                    }
                    manifestJson = Encoding.UTF8.GetString(msBuf.ToArray());
                }
                OfflineBundleManifest manifest;
                string manifestErr;
                if (!OfflineBundleManifest.TryParse(manifestJson, out manifest, out manifestErr))
                {
                    throw new InvalidDataException("离线包 manifest.json 校验失败：" + manifestErr);
                }

                var allowedSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                allowedSizes[OfflineBundleManifest.FileName] = maxManifestBytes;
                for (int i = 0; i < manifest.Files.Count; i++)
                {
                    OfflineBundleFileEntry f = manifest.Files[i];
                    if (f == null || string.IsNullOrWhiteSpace(f.Path) || f.Size < 0)
                    {
                        throw new InvalidDataException("离线包清单包含无效文件条目。");
                    }
                    string relPath = f.Path.Replace('\\', '/').TrimStart('/');
                    allowedSizes[relPath] = f.Size;
                }

                int total = Math.Max(1, archive.Entries.Count);
                for (int i = 0; i < archive.Entries.Count; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    ZipArchiveEntry entry = archive.Entries[i];
                    string norm = (entry.FullName ?? "").Replace('\\', '/').TrimStart('/');
                    if (string.IsNullOrEmpty(norm) || norm.EndsWith("/", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (!string.IsNullOrEmpty(manifestPrefix) &&
                        !norm.StartsWith(manifestPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("离线压缩包包含清单目录之外的未登记条目：" + norm);
                    }
                    string rel = string.IsNullOrEmpty(manifestPrefix)
                        ? norm
                        : norm.Substring(manifestPrefix.Length);
                    long maxAllowedSize;
                    if (!allowedSizes.TryGetValue(rel, out maxAllowedSize))
                    {
                        throw new InvalidDataException("离线压缩包包含未在 manifest.json 中声明的文件：" + rel);
                    }
                    string outPath = OfflinePathGuard.SafeCombine(fullDest, norm);
                    string outDir = Path.GetDirectoryName(outPath);
                    if (!string.IsNullOrWhiteSpace(outDir)) Directory.CreateDirectory(outDir);
                    using (Stream src = entry.Open())
                    using (var dst = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        byte[] buf = new byte[1024 * 1024];
                        long written = 0;
                        int read;
                        while ((read = src.Read(buf, 0, buf.Length)) > 0)
                        {
                            cancel.ThrowIfCancellationRequested();
                            written += read;
                            if (written > maxAllowedSize)
                            {
                                throw new InvalidDataException("离线压缩包条目解压体积超出清单声明大小：" + rel);
                            }
                            dst.Write(buf, 0, read);
                        }
                    }
                    int pct = 2 + (int)Math.Round(10.0 * (i + 1) / total);
                    Report(progress, 1, Math.Min(12, pct),
                        UiLanguage.T("正在解压离线部署包…", "Extracting offline bundle ZIP…"), norm);
                }
            }
            if (!string.IsNullOrWhiteSpace(manifestPrefix))
            {
                return OfflinePathGuard.SafeCombine(fullDest, manifestPrefix.TrimEnd('/'));
            }
            return fullDest;
        }

        internal static bool VerifyBundleIntegrity(string bundleDir, OfflineBundleManifest manifest,
            bool includeModels, Action<OfflineBundleBuildProgress> ignored,
            Action<OfflineBundleImportProgress> progress, CancellationToken cancel, out string error)
        {
            error = "";
            var declaredFullPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var targets = new List<OfflineBundleFileEntry>();
            for (int i = 0; i < manifest.Files.Count; i++)
            {
                OfflineBundleFileEntry f = manifest.Files[i];
                if (f != null && !string.IsNullOrWhiteSpace(f.Path))
                {
                    declaredFullPaths.Add(Path.GetFullPath(OfflinePathGuard.SafeCombine(bundleDir, f.Path)));
                }
                if (!f.Required && !(includeModels && string.Equals(f.Role, OfflineBundleFileRole.Model, StringComparison.OrdinalIgnoreCase)))
                    continue;
                targets.Add(f);
            }

            // Reject any undeclared files inside execution-critical subdirectories
            // (e.g. an unlisted .whl dropped into wheels/ to hijack uv pip install).
            string[] guardedDirs = { "wheels", "runtime", "engine" };
            for (int d = 0; d < guardedDirs.Length; d++)
            {
                cancel.ThrowIfCancellationRequested();
                string dirPath = OfflinePathGuard.SafeCombine(bundleDir, guardedDirs[d]);
                if (!Directory.Exists(dirPath)) continue;
                string[] existingFiles = Directory.GetFiles(dirPath, "*", SearchOption.AllDirectories);
                for (int j = 0; j < existingFiles.Length; j++)
                {
                    string fullFile = Path.GetFullPath(existingFiles[j]);
                    if (!declaredFullPaths.Contains(fullFile))
                    {
                        string rel = fullFile.Length > bundleDir.Length
                            ? fullFile.Substring(bundleDir.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                            : Path.GetFileName(fullFile);
                        error = UiLanguage.T("离线包包含未在清单中声明的多余文件：", "Bundle contains undeclared file: ") + rel;
                        return false;
                    }
                }
            }

            for (int i = 0; i < targets.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                OfflineBundleFileEntry f = targets[i];
                string abs = OfflinePathGuard.SafeCombine(bundleDir, f.Path);
                if (!File.Exists(abs))
                {
                    error = UiLanguage.T("离线包缺少文件：", "Missing bundle file: ") + f.Path;
                    return false;
                }
                var fi = new FileInfo(abs);
                if (fi.Length != f.Size)
                {
                    error = UiLanguage.T("文件大小与清单不一致：", "File size mismatch: ") + f.Path;
                    return false;
                }
                string actual = OfflinePathGuard.ComputeSha256(abs);
                if (!string.Equals(actual, f.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    error = UiLanguage.T("文件校验失败（SHA-256 不匹配）：", "SHA-256 mismatch: ") + f.Path;
                    return false;
                }
                int pct = 8 + (i * 18 / Math.Max(1, targets.Count));
                Report(progress, 2, pct, UiLanguage.T("正在校验离线包完整性…", "Verifying bundle integrity…"), f.Path);
            }
            return true;
        }

        internal static OfflineBundleImportResult Import(OfflineBundleImportOptions options,
            Action<OfflineBundleImportProgress> progress, CancellationToken cancel)
        {
            var result = new OfflineBundleImportResult();
            if (options == null || string.IsNullOrWhiteSpace(options.BundleDirectory) ||
                string.IsNullOrWhiteSpace(options.TargetDirectory))
            {
                result.Error = UiLanguage.T("导入参数不完整。", "Import options are incomplete.");
                return result;
            }

            // Keep outbound network blocked during offline import, and restore afterward
            // unless the caller was already offline or explicitly requested persisting offline mode.
            bool wasOffline = OfflineMode.IsEnabled;
            OfflineMode.EnterOfflineModeAsync(false, 2000).GetAwaiter().GetResult();

            string targetRoot = Path.GetFullPath(options.TargetDirectory);
            result.TargetDirectory = targetRoot;

            string tempExtract = Path.Combine(Path.GetTempPath(),
                "basalt-offline-import-" + Guid.NewGuid().ToString("N"));
            string tempBundleUnpack = null;
            string upgradeBackup = null;
            string createdEnvDir = null;
            bool targetExisted = Directory.Exists(targetRoot);
            bool targetWasRuntime = RuntimeLayout.IsRoot(targetRoot);
            bool createdTargetRoot = false;
            bool createdRuntimeRoot = false;
            var newlyCreatedItems = new List<string>();
            string previousSelector = null;
            bool hadPreviousSelector = false;

            try
            {
                string effectiveBundleDir = options.BundleDirectory;
                if (IsBundleArchivePath(options.BundleDirectory))
                {
                    // Pre-check archive before unpacking
                    Report(progress, 1, 2, UiLanguage.T("正在预检离线部署压缩包…", "Inspecting offline bundle ZIP…"),
                        Path.GetFileName(options.BundleDirectory));
                    cancel.ThrowIfCancellationRequested();
                    OfflineBundlePreflight zipPf = InspectBundle(options.BundleDirectory, targetRoot);
                    if (!zipPf.Valid)
                    {
                        result.Error = zipPf.Error;
                        return result;
                    }
                    string unpackParent = Path.GetDirectoryName(targetRoot);
                    if (string.IsNullOrWhiteSpace(unpackParent) || !Directory.Exists(unpackParent))
                    {
                        unpackParent = Path.GetTempPath();
                    }
                    tempBundleUnpack = Path.Combine(unpackParent,
                        ".basalt-offline-unpack-" + Guid.NewGuid().ToString("N"));
                    effectiveBundleDir = ExtractBundleArchiveSafely(options.BundleDirectory, tempBundleUnpack, progress, cancel);
                }

                // Step 1: Preflight checks
                Report(progress, 1, 12, UiLanguage.T("正在执行离线包预检…", "Running preflight checks…"), "");
                cancel.ThrowIfCancellationRequested();
                OfflineBundlePreflight pf = InspectBundle(effectiveBundleDir, targetRoot);
                if (!pf.Valid)
                {
                    result.Error = pf.Error;
                    return result;
                }
                OfflineBundleManifest manifest = pf.Manifest;
                result.Provenance = pf.Provenance;

                // Step 2: Verify SHA-256 of ALL required files BEFORE executing any bundled binary
                bool verifyModels = options.ModelMode == OfflineModelAttachMode.CopyBundledModels;
                string integrityErr;
                if (!VerifyBundleIntegrity(pf.BundleDirectory, manifest, verifyModels, null, progress, cancel, out integrityErr))
                {
                    result.Error = integrityErr;
                    return result;
                }

                // Step 3: Extract engine safely into temp staging and validate structure & PE arch
                Report(progress, 3, 28, UiLanguage.T("正在解压引擎文件…", "Extracting engine files…"), manifest.EngineAssetName);
                cancel.ThrowIfCancellationRequested();
                OfflineBundleFileEntry zipEntry = manifest.FindByRole(OfflineBundleFileRole.EngineZip);
                if (zipEntry == null) throw new InvalidDataException("离线包缺少引擎压缩包。");
                string zipPath = OfflinePathGuard.SafeCombine(pf.BundleDirectory, zipEntry.Path);
                Directory.CreateDirectory(tempExtract);
                BasaltUpdater.ExtractZipSafely(zipPath, tempExtract);
                string stagedEngineExe = FindEngineExe(tempExtract);
                if (string.IsNullOrWhiteSpace(stagedEngineExe))
                    throw new InvalidDataException("引擎压缩包内缺少 bin\\basalt.exe。");
                WindowsArchitectureKind expectedArch = manifest.ParseArchitecture();
                if (WindowsArchitecture.PeArchitecture(stagedEngineExe) != expectedArch)
                    throw new InvalidDataException("引擎可执行文件架构与清单声明不一致。");
                string stagedRoot = Directory.GetParent(Directory.GetParent(stagedEngineExe).FullName).FullName;
                if (!Directory.Exists(Path.Combine(stagedRoot, "serve")))
                    throw new InvalidDataException("引擎压缩包缺少 serve 目录。");

                // Commit engine into targetRoot with rollback tracking
                if (!targetExisted)
                {
                    Directory.CreateDirectory(targetRoot);
                    createdTargetRoot = true;
                }
                createdRuntimeRoot = !Directory.Exists(RuntimeEnvironment.RuntimeRoot(targetRoot));
                string selectorPath = Path.Combine(targetRoot, RuntimeEnvironment.Selector);
                if (File.Exists(selectorPath))
                {
                    hadPreviousSelector = true;
                    previousSelector = File.ReadAllText(selectorPath, Encoding.UTF8);
                }

                if (targetWasRuntime)
                {
                    // Side-by-side upgrade: back up replaceable engine folders/files only, keep models/configs/profiles!
                    upgradeBackup = Path.Combine(Path.GetDirectoryName(targetRoot) ?? Path.GetTempPath(),
                        ".basalt-offline-backup-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(upgradeBackup);
                    SwapEngineIntoExistingRoot(stagedRoot, targetRoot, upgradeBackup, newlyCreatedItems);
                }
                else
                {
                    CopyTreeTracked(stagedRoot, targetRoot, newlyCreatedItems);
                }

                // Step 4: VC++ runtime check / offline install
                Report(progress, 4, 42, UiLanguage.T("正在检查 VC++ 运行库…", "Checking VC++ runtime…"), "");
                cancel.ThrowIfCancellationRequested();
                if (!RuntimeEnvironment.VisualCppInstalled())
                {
                    OfflineBundleFileEntry vcEntry = manifest.FindByRole(OfflineBundleFileRole.RuntimeVcRedist);
                    if (vcEntry != null)
                    {
                        string vcPath = OfflinePathGuard.SafeCombine(pf.BundleDirectory, vcEntry.Path);
                        InstallBundledVcRedist(vcPath);
                    }
                }

                // Step 5: Offline uv + Python + wheels setup at final path
                Report(progress, 5, 52, UiLanguage.T("正在离线创建 Python 与 CUDA 环境…", "Setting up offline Python & CUDA runtime…"), "");
                cancel.ThrowIfCancellationRequested();
                OfflineBundleFileEntry uvEntry = manifest.FindByRole(OfflineBundleFileRole.RuntimeUvWheel);
                OfflineBundleFileEntry pyEntry = manifest.FindByRole(OfflineBundleFileRole.RuntimePythonArchive);
                string uvPath = uvEntry == null ? "" : OfflinePathGuard.SafeCombine(pf.BundleDirectory, uvEntry.Path);
                string pyPath = pyEntry == null ? "" : OfflinePathGuard.SafeCombine(pf.BundleDirectory, pyEntry.Path);
                string wheelsDir = Path.Combine(pf.BundleDirectory, "wheels");

                string pythonExe;
                if (OfflineRuntimePrepareOverrideForTests != null)
                {
                    pythonExe = OfflineRuntimePrepareOverrideForTests(
                        targetRoot, manifest, pf.BundleDirectory,
                        delegate(SetupProgressUpdate u)
                        {
                            if (u == null) return;
                            int pct = 52 + Math.Min(30, u.Step * 4);
                            Report(progress, 5, pct, u.Action ?? "", u.Component ?? "");
                        }, cancel);
                    createdEnvDir = Path.GetDirectoryName(Path.GetDirectoryName(pythonExe));
                }
                else
                {
                    pythonExe = RuntimeEnvironment.PrepareOffline(
                        targetRoot, uvPath, pyPath, wheelsDir, expectedArch,
                        delegate(SetupProgressUpdate u)
                        {
                            if (u == null) return;
                            int pct = 52 + Math.Min(30, u.Step * 4);
                            Report(progress, 5, pct, u.Action ?? "", u.Component ?? "");
                        }, cancel, out createdEnvDir);
                }
                result.PythonExecutable = pythonExe;

                // Step 6: Deep self-check BEFORE switching selector or recording credentials
                Report(progress, 6, 84, UiLanguage.T("正在执行深度环境自检…", "Running deep self-check…"), "");
                cancel.ThrowIfCancellationRequested();
                bool deepOk = DeepVerifyOverrideForTests != null
                    ? DeepVerifyOverrideForTests(targetRoot, pythonExe)
                    : RunDeepSelfCheck(targetRoot, pythonExe);
                if (!deepOk)
                {
                    throw new InvalidOperationException("离线环境深度自检未通过，已回滚本次安装。");
                }

                // Step 7: Optional models attachment
                Report(progress, 7, 90, UiLanguage.T("正在处理模型目录…", "Attaching models…"), "");
                cancel.ThrowIfCancellationRequested();
                if (options.ModelMode == OfflineModelAttachMode.UseExistingDirectory &&
                    !string.IsNullOrWhiteSpace(options.ExistingModelsDirectory))
                {
                    result.ModelsDirectory = Path.GetFullPath(options.ExistingModelsDirectory);
                }
                else if (options.ModelMode == OfflineModelAttachMode.CopyBundledModels &&
                    pf.BundledModels.Count > 0)
                {
                    string destModels = Path.Combine(targetRoot, "models");
                    Directory.CreateDirectory(destModels);
                    for (int i = 0; i < pf.BundledModels.Count; i++)
                    {
                        cancel.ThrowIfCancellationRequested();
                        OfflineBundleFileEntry mf = pf.BundledModels[i];
                        string src = OfflinePathGuard.SafeCombine(pf.BundleDirectory, mf.Path);
                        string dst = Path.Combine(destModels, Path.GetFileName(mf.Path));
                        if (File.Exists(dst) && !options.OverwriteExistingModels)
                        {
                            result.SkippedModels.Add(Path.GetFileName(mf.Path));
                            continue;
                        }
                        File.Copy(src, dst, options.OverwriteExistingModels);
                        result.CopiedModels.Add(Path.GetFileName(mf.Path));
                    }
                    result.ModelsDirectory = destModels;
                }
                else
                {
                    RuntimeEnvironment.EnsureModelsFolder(targetRoot);
                }

                // Step 8: Atomic commit of selector, provenance record, paths, and offline_mode=1
                Report(progress, 8, 96, UiLanguage.T("正在提交配置并启用离线模式…", "Committing configuration and offline mode…"), "");
                LauncherConfig.Write(selectorPath, RuntimeEnvironment.Selection(pythonExe));

                // Never grant official in-place update credential unless offline MiniSign verification passed!
                if (result.Provenance == OfflineBundleProvenance.OfficialSigned && pf.ProvenanceVerified)
                {
                    string exePath = RuntimeLayout.Engine(targetRoot);
                    EngineFileIdentity id = EngineFileIdentity.Capture(exePath);
                    EngineChannelDetector.WriteSourceRecord(
                        targetRoot, EngineChannelKind.OfficialBlackwell, id,
                        manifest.EngineVersion, BasaltUpdateChecker.RepositoryUrl,
                        manifest.EngineTag, manifest.EngineAssetName, zipEntry.Sha256);
                    OfficialInstallCredentialStore.Register(
                        targetRoot, expectedArch, manifest.EngineVersion,
                        manifest.EngineTag, zipEntry.Sha256, id.Sha256);
                    result.OfficialCredentialGranted = true;
                }
                else if (result.Provenance == OfflineBundleProvenance.CommunityDigest)
                {
                    string exePath = RuntimeLayout.Engine(targetRoot);
                    EngineFileIdentity id = EngineFileIdentity.Capture(exePath);
                    EngineChannelDetector.WriteSourceRecord(
                        targetRoot, manifest.ParseEngineChannel(), id,
                        manifest.EngineVersion, manifest.ProvenanceDetail,
                        manifest.EngineTag, manifest.EngineAssetName, zipEntry.Sha256);
                    result.OfficialCredentialGranted = false;
                }

                LauncherStorage.WriteValue(LauncherStorage.PathsWritePath, "basalt_root", targetRoot);
                if (!string.IsNullOrWhiteSpace(result.ModelsDirectory))
                {
                    LauncherStorage.WriteValue(LauncherStorage.PathsWritePath, "models_dir", result.ModelsDirectory);
                }
                if (options.PersistOfflineMode)
                {
                    OfflineMode.PersistPreference(true);
                }

                // Clean up upgrade backup only after full commit succeeds
                if (!string.IsNullOrWhiteSpace(upgradeBackup)) DeleteDirectoryQuiet(upgradeBackup);
                upgradeBackup = null;

                Report(progress, 8, 100, UiLanguage.T("离线部署完成，已准备就绪。", "Offline deployment complete."), targetRoot);
                result.Success = true;
                return result;
            }
            catch (SetupException sex)
            {
                if (sex.Kind == InstallFailureKind.RestartRequired) result.RestartRequired = true;
                result.Error = sex.Message;
                result.RolledBack = Rollback(targetRoot, upgradeBackup, createdEnvDir,
                    newlyCreatedItems, createdTargetRoot, createdRuntimeRoot,
                    hadPreviousSelector, previousSelector);
                return result;
            }
            catch (OperationCanceledException)
            {
                result.Error = UiLanguage.T("已取消离线部署，已恢复原目录状态。", "Offline deployment cancelled; target restored.");
                result.RolledBack = Rollback(targetRoot, upgradeBackup, createdEnvDir,
                    newlyCreatedItems, createdTargetRoot, createdRuntimeRoot,
                    hadPreviousSelector, previousSelector);
                return result;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                result.RolledBack = Rollback(targetRoot, upgradeBackup, createdEnvDir,
                    newlyCreatedItems, createdTargetRoot, createdRuntimeRoot,
                    hadPreviousSelector, previousSelector);
                return result;
            }
            finally
            {
                DeleteDirectoryQuiet(tempExtract);
                if (!string.IsNullOrWhiteSpace(tempBundleUnpack)) DeleteDirectoryQuiet(tempBundleUnpack);
                if (!wasOffline && !options.PersistOfflineMode)
                {
                    OfflineMode.ExitOfflineMode(false);
                }
            }
        }

        private static bool RunDeepSelfCheck(string root, string pythonExe)
        {
            if (string.IsNullOrWhiteSpace(pythonExe) || !File.Exists(pythonExe)) return false;
            string detail;
            if (!RuntimeEnvironment.ProbeModules(pythonExe, root, out detail)) return false;
            if (!RuntimeEnvironment.CheckCuda(pythonExe, root).Ready) return false;
            EngineRuntimeCheck.Verify(root, pythonExe);
            return true;
        }

        private static void InstallBundledVcRedist(string vcPath)
        {
            if (VcInstallOverrideForTests != null)
            {
                if (!VcInstallOverrideForTests(vcPath))
                    throw new InvalidOperationException("随包 VC++ 运行库安装失败。");
                return;
            }
            if (!RuntimeEnvironment.IsPlausibleVcRedist(vcPath) ||
                !RuntimeEnvironment.VerifyMicrosoftInstaller(vcPath))
            {
                throw new InvalidDataException(
                    "随包 VC++ 安装包未通过 Microsoft 数字签名校验，已拒绝自动执行。");
            }
            using (var setup = Process.Start(new ProcessStartInfo(vcPath, "/install /quiet /norestart")
            {
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            }))
            {
                if (setup == null) throw new InvalidOperationException("无法启动随包 VC++ 安装程序。");
                setup.WaitForExit(10 * 60 * 1000);
                if (setup.ExitCode == 3010)
                {
                    throw new SetupException(InstallFailureKind.RestartRequired, SetupStage.VisualCpp,
                        "VC++ 运行库已安装，需要重启 Windows 后继续。", null, "vc_redist exit=3010", null, 0, 3010);
                }
                if (setup.ExitCode != 0 && setup.ExitCode != 1638)
                {
                    throw new InvalidOperationException(
                        "VC++ 运行库安装未完成（退出码 " + setup.ExitCode +
                        "）。请手动以管理员身份运行包内 " + Path.GetFileName(vcPath) + "。");
                }
            }
        }

        private static readonly string[] ReplaceableItems =
        {
            "bin", "serve", "data", "docs", "tools",
            "pyproject.toml", "requirements.txt", "requirements-windows.txt", "uv.lock",
            "README.md", "LICENSE", "THIRD_PARTY_LICENSES", "manifest.json", "capabilities.json"
        };

        private static void SwapEngineIntoExistingRoot(string stagedRoot, string targetRoot,
            string backupDir, List<string> createdItems)
        {
            for (int i = 0; i < ReplaceableItems.Length; i++)
            {
                string name = ReplaceableItems[i];
                string src = Path.Combine(stagedRoot, name);
                string dst = Path.Combine(targetRoot, name);
                string bak = Path.Combine(backupDir, name);
                if (!Directory.Exists(src) && !File.Exists(src)) continue;

                if (Directory.Exists(dst))
                {
                    Directory.Move(dst, bak);
                    CopyDirectory(src, dst);
                }
                else if (File.Exists(dst))
                {
                    File.Move(dst, bak);
                    File.Copy(src, dst, true);
                }
                else
                {
                    if (Directory.Exists(src)) CopyDirectory(src, dst);
                    else File.Copy(src, dst, true);
                    createdItems.Add(dst);
                }
            }
        }

        private static void CopyTreeTracked(string srcDir, string dstDir, List<string> createdItems)
        {
            foreach (string entry in Directory.GetDirectories(srcDir))
            {
                string name = Path.GetFileName(entry);
                string dest = Path.Combine(dstDir, name);
                if (!Directory.Exists(dest))
                {
                    CopyDirectory(entry, dest);
                    createdItems.Add(dest);
                }
                else
                {
                    CopyTreeTracked(entry, dest, createdItems);
                }
            }
            foreach (string file in Directory.GetFiles(srcDir))
            {
                string name = Path.GetFileName(file);
                string dest = Path.Combine(dstDir, name);
                if (!File.Exists(dest))
                {
                    File.Copy(file, dest, false);
                    createdItems.Add(dest);
                }
            }
        }

        private static void CopyDirectory(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (string dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
            {
                string rel = dir.Substring(src.Length).TrimStart(Path.DirectorySeparatorChar);
                Directory.CreateDirectory(Path.Combine(dst, rel));
            }
            foreach (string file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
            {
                string rel = file.Substring(src.Length).TrimStart(Path.DirectorySeparatorChar);
                string target = Path.Combine(dst, rel);
                string parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                File.Copy(file, target, true);
            }
        }

        private static bool Rollback(string targetRoot, string upgradeBackup, string createdEnvDir,
            List<string> newlyCreatedItems, bool createdTargetRoot, bool createdRuntimeRoot,
            bool hadPreviousSelector, string previousSelector)
        {
            bool ok = true;
            try
            {
                if (!string.IsNullOrWhiteSpace(createdEnvDir) && Directory.Exists(createdEnvDir))
                {
                    DeleteDirectoryQuiet(createdEnvDir);
                }
                if (createdRuntimeRoot && !hadPreviousSelector)
                {
                    string runtimeHome = RuntimeEnvironment.RuntimeRoot(targetRoot);
                    if (Directory.Exists(runtimeHome)) DeleteDirectoryQuiet(runtimeHome);
                }
                for (int i = newlyCreatedItems.Count - 1; i >= 0; i--)
                {
                    string item = newlyCreatedItems[i];
                    if (Directory.Exists(item)) DeleteDirectoryQuiet(item);
                    else if (File.Exists(item)) { try { File.Delete(item); } catch { ok = false; } }
                }
                if (!string.IsNullOrWhiteSpace(upgradeBackup) && Directory.Exists(upgradeBackup))
                {
                    foreach (string entry in Directory.GetDirectories(upgradeBackup))
                    {
                        string dst = Path.Combine(targetRoot, Path.GetFileName(entry));
                        if (Directory.Exists(dst)) DeleteDirectoryQuiet(dst);
                        Directory.Move(entry, dst);
                    }
                    foreach (string file in Directory.GetFiles(upgradeBackup))
                    {
                        string dst = Path.Combine(targetRoot, Path.GetFileName(file));
                        if (File.Exists(dst)) File.Delete(dst);
                        File.Move(file, dst);
                    }
                    DeleteDirectoryQuiet(upgradeBackup);
                }
                if (hadPreviousSelector)
                {
                    LauncherConfig.Write(Path.Combine(targetRoot, RuntimeEnvironment.Selector), previousSelector ?? "");
                }
                if (createdTargetRoot && Directory.Exists(targetRoot))
                {
                    DeleteDirectoryQuiet(targetRoot);
                }
            }
            catch
            {
                ok = false;
            }
            return ok;
        }

        private static string FindEngineExe(string root)
        {
            try
            {
                foreach (string exe in Directory.GetFiles(root, "basalt.exe", SearchOption.AllDirectories))
                {
                    DirectoryInfo bin = Directory.GetParent(exe);
                    if (bin != null && string.Equals(bin.Name, "bin", StringComparison.OrdinalIgnoreCase))
                    {
                        return exe;
                    }
                }
            }
            catch { }
            return null;
        }

        private static void Report(Action<OfflineBundleImportProgress> progress, int step,
            int percent, string message, string detail)
        {
            if (progress == null) return;
            try
            {
                progress(new OfflineBundleImportProgress
                {
                    Step = step,
                    Percent = Math.Max(0, Math.Min(100, percent)),
                    Message = message ?? "",
                    Detail = detail ?? ""
                });
            }
            catch
            {
            }
        }

        private static void DeleteDirectoryQuiet(string path)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                    Directory.Delete(path, true);
            }
            catch
            {
            }
        }
    }
}
