using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace BasaltLauncher
{
    internal sealed class OfficialRecoveryCoreFile
    {
        internal string RelativePath = "";
        internal long Size;
        internal string Sha256 = "";
    }

    internal sealed class OfficialRecoveryEvidenceEntry
    {
        internal string Tag = "";
        internal WindowsArchitectureKind Architecture = WindowsArchitectureKind.Unknown;
        internal string AssetName = "";
        internal string AssetSha256 = "";
        internal List<OfficialRecoveryCoreFile> CoreFiles = new List<OfficialRecoveryCoreFile>();
    }

    internal sealed class OfficialRecoveryPlan
    {
        internal string Root = "";
        internal string Tag = "";
        internal string Version = "";
        internal string AssetName = "";
        internal string AssetSha256 = "";
        internal WindowsArchitectureKind Architecture = WindowsArchitectureKind.Unknown;
        internal EngineFileIdentity ExeIdentity = new EngineFileIdentity();
        internal string CoreDigest = "";
        internal List<OfficialRecoveryCoreFile> CoreFiles = new List<OfficialRecoveryCoreFile>();
    }

    internal sealed class OfficialRecoveryOutcome
    {
        internal bool Success;
        internal bool Changed;
        internal bool Cancelled;
        internal bool Temporary;
        internal bool Mismatch;
        internal bool MissingManifest;
        internal bool NotCandidate;
        internal string Code = "";
        internal string ErrorZh = "";
        internal string ErrorEn = "";
        internal string Tag = "";
        internal string Version = "";
        internal OfficialRecoveryPlan Plan;

        internal string Error(bool english)
        {
            return english ? (ErrorEn ?? ErrorZh ?? "") : (ErrorZh ?? ErrorEn ?? "");
        }
    }

    /// <summary>Release exists but does not publish the signed manifest pair.</summary>
    internal sealed class BasaltReleaseManifestMissingException : InvalidOperationException
    {
        internal BasaltReleaseManifestMissingException(string message, Exception inner = null)
            : base(message, inner) { }
    }

    /// <summary>Network/service failure while reading the official manifest.</summary>
    internal sealed class BasaltReleaseManifestUnavailableException : InvalidOperationException
    {
        internal BasaltReleaseManifestUnavailableException(string message, Exception inner = null)
            : base(message, inner) { }
    }

    /// <summary>The manifest was present but failed official signature verification.</summary>
    internal sealed class BasaltReleaseManifestSignatureException : InvalidOperationException
    {
        internal BasaltReleaseManifestSignatureException(string message)
            : base(message) { }
    }

    /// <summary>
    /// Trusted local evidence cache, generated only from a package that has
    /// already passed the official signed manifest + SHA-256 verification.
    /// The cache lives in the console data directory, never inside an engine
    /// folder, and stores core-file digests only (no executable bytes).
    /// </summary>
    internal static class OfficialRecoveryEvidenceStore
    {
        private static readonly object Gate = new object();
        private const string FileName = "official_recovery_evidence.txt";
        private const int MaxFileBytes = 4 * 1024 * 1024;

        internal static string FilePath
        {
            get
            {
                string credentialPath = OfficialInstallCredentialStore.StorePath;
                if (string.IsNullOrWhiteSpace(credentialPath)) return "";
                string folder = Path.GetDirectoryName(credentialPath);
                return string.IsNullOrWhiteSpace(folder) ? "" : Path.Combine(folder, FileName);
            }
        }

        internal static List<OfficialRecoveryEvidenceEntry> ReadAll()
        {
            var list = new List<OfficialRecoveryEvidenceEntry>();
            lock (Gate)
            {
                try
                {
                    string file = FilePath;
                    if (string.IsNullOrWhiteSpace(file) || !System.IO.File.Exists(file)) return list;
                    var info = new FileInfo(file);
                    if (info.Length <= 0 || info.Length > MaxFileBytes) return list;
                    string[] lines = System.IO.File.ReadAllLines(file, Encoding.UTF8);
                    // Older caches built before the expanded core layout existed
                    // have no format marker and must not authorize recovery.
                    bool formatV2 = false;
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string header = (lines[i] ?? "").Trim();
                        if (header.Length == 0) continue;
                        formatV2 = string.Equals(header,
                            "# Basalt Control Panel official recovery evidence v2",
                            StringComparison.Ordinal);
                        break;
                    }
                    if (!formatV2) return list;
                    OfficialRecoveryEvidenceEntry current = null;
                    int expected = 0;
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = lines[i] ?? "";
                        if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                        string[] parts = line.Split('\t');
                        if (parts.Length == 6 && parts[0] == "record")
                        {
                            if (current != null && expected == 0) list.Add(current);
                            current = null;
                            expected = 0;
                            WindowsArchitectureKind arch;
                            int count;
                            if (!Enum.TryParse(parts[2], true, out arch) || !int.TryParse(parts[5],
                                NumberStyles.None, CultureInfo.InvariantCulture, out count) ||
                                count <= 0 || count > 100000 ||
                                !OfficialInstallCredentialStore.IsValidSha256(parts[4])) continue;
                            current = new OfficialRecoveryEvidenceEntry
                            {
                                Tag = (parts[1] ?? "").Trim(),
                                Architecture = arch,
                                AssetName = (parts[3] ?? "").Trim(),
                                AssetSha256 = parts[4].Trim().ToLowerInvariant()
                            };
                            expected = count;
                        }
                        else if (parts.Length == 4 && parts[0] == "file" && current != null)
                        {
                            long size;
                            if (!long.TryParse(parts[2], NumberStyles.None,
                                CultureInfo.InvariantCulture, out size) ||
                                !OfficialInstallCredentialStore.IsValidSha256(parts[3])) continue;
                            string rel = (parts[1] ?? "").Replace('\\', '/').Trim();
                            if (rel.Length == 0 || rel.StartsWith("/", StringComparison.Ordinal) ||
                                rel.Contains("..")) continue;
                            current.CoreFiles.Add(new OfficialRecoveryCoreFile
                            {
                                RelativePath = rel,
                                Size = size,
                                Sha256 = parts[3].Trim().ToLowerInvariant()
                            });
                            expected--;
                        }
                        else
                        {
                            continue;
                        }
                    }
                    if (current != null && expected == 0 &&
                        current.Tag.Length > 0 && current.AssetName.Length > 0)
                    {
                        list.Add(current);
                    }
                }
                catch
                {
                    list.Clear();
                }
            }
            return list;
        }

        internal static bool Record(BasaltReleaseAsset asset, string tag,
            IList<OfficialRecoveryCoreFile> coreFiles)
        {
            try
            {
                if (asset == null || !asset.ManifestVerified ||
                    !OfficialInstallCredentialStore.IsValidSha256(asset.Sha256) ||
                    coreFiles == null || coreFiles.Count == 0) return false;
                string normalizedTag = BasaltUpdateChecker.NormalizeVersionText(tag);
                if (string.IsNullOrWhiteSpace(normalizedTag)) return false;
                var entry = new OfficialRecoveryEvidenceEntry
                {
                    Tag = normalizedTag,
                    Architecture = asset.Architecture,
                    AssetName = Sanitize(asset.FileName),
                    AssetSha256 = asset.Sha256.Trim().ToLowerInvariant(),
                    CoreFiles = CloneCore(coreFiles)
                };
                if (entry.AssetName.Length == 0 || entry.CoreFiles.Count == 0) return false;
                lock (Gate)
                {
                    string file = FilePath;
                    if (string.IsNullOrWhiteSpace(file)) return false;
                    List<OfficialRecoveryEvidenceEntry> all = ReadAll();
                    all.RemoveAll(delegate(OfficialRecoveryEvidenceEntry item)
                    {
                        return item != null &&
                            string.Equals(item.Tag, entry.Tag, StringComparison.OrdinalIgnoreCase) &&
                            item.Architecture == entry.Architecture &&
                            string.Equals(item.AssetSha256, entry.AssetSha256,
                                StringComparison.OrdinalIgnoreCase);
                    });
                    all.Add(entry);
                    if (all.Count > 16) all.RemoveRange(0, all.Count - 16);
                    string directory = Path.GetDirectoryName(file);
                    if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
                    var text = new StringBuilder();
                    text.Append("# Basalt Control Panel official recovery evidence v2\n");
                    text.Append("# Generated only from signature-verified official packages; stored outside engine folders.\n");
                    for (int i = 0; i < all.Count; i++)
                    {
                        OfficialRecoveryEvidenceEntry item = all[i];
                        text.Append("record\t").Append(Sanitize(item.Tag)).Append('\t')
                            .Append(item.Architecture).Append('\t')
                            .Append(Sanitize(item.AssetName)).Append('\t')
                            .Append(item.AssetSha256).Append('\t')
                            .Append(item.CoreFiles.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
                        for (int j = 0; j < item.CoreFiles.Count; j++)
                        {
                            OfficialRecoveryCoreFile core = item.CoreFiles[j];
                            text.Append("file\t").Append(Sanitize(core.RelativePath)).Append('\t')
                                .Append(core.Size.ToString(CultureInfo.InvariantCulture)).Append('\t')
                                .Append(core.Sha256).Append('\n');
                        }
                    }
                    string temp = file + ".tmp-" + Guid.NewGuid().ToString("N");
                    System.IO.File.WriteAllText(temp, text.ToString(), new UTF8Encoding(false));
                    try
                    {
                        if (System.IO.File.Exists(file))
                        {
                            try { System.IO.File.Replace(temp, file, null); }
                            catch { System.IO.File.Copy(temp, file, true); System.IO.File.Delete(temp); }
                        }
                        else
                        {
                            System.IO.File.Move(temp, file);
                        }
                    }
                    finally
                    {
                        try { if (System.IO.File.Exists(temp)) System.IO.File.Delete(temp); } catch { }
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static List<OfficialRecoveryCoreFile> CloneCore(IList<OfficialRecoveryCoreFile> source)
        {
            var list = new List<OfficialRecoveryCoreFile>();
            for (int i = 0; i < source.Count; i++)
            {
                OfficialRecoveryCoreFile item = source[i];
                if (item == null || item.RelativePath.Length == 0 ||
                    !OfficialInstallCredentialStore.IsValidSha256(item.Sha256)) return new List<OfficialRecoveryCoreFile>();
                list.Add(new OfficialRecoveryCoreFile
                {
                    RelativePath = NormalizeRelative(item.RelativePath),
                    Size = item.Size,
                    Sha256 = item.Sha256.Trim().ToLowerInvariant()
                });
            }
            list.Sort(CompareCore);
            return list;
        }

        private static int CompareCore(OfficialRecoveryCoreFile left, OfficialRecoveryCoreFile right)
        {
            return string.Compare(left.RelativePath, right.RelativePath, StringComparison.OrdinalIgnoreCase);
        }

        internal static string NormalizeRelative(string path)
        {
            return (path ?? "").Replace('\\', '/').Trim().TrimStart('/');
        }

        private static string Sanitize(string value)
        {
            return (value ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        }
    }

    /// <summary>
    /// In-place identity recovery for old official Basalt folders. It compares
    /// the installed core files against a verified official package without
    /// running the package or overwriting the engine body. Only a small source
    /// record and the console-side credential are committed atomically.
    /// </summary>
    internal static class OfficialEngineRecovery
    {
        internal static Action<string> CommitTestHookForTests { get; set; }
        internal static Action<string> RecoveryTestHookForTests { get; set; }
        internal static Action<string> CoreScanTestHookForTests { get; set; }
        private static readonly object CommitWriteGate = new object();
        private static readonly Dictionary<string, string> ActiveCommitTokens =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Regex OfficialAssetPattern = new Regex(
            @"^basalt-(v[0-9]+\.[0-9]+(?:\.[0-9]+)?(?:[-+][A-Za-z0-9][A-Za-z0-9._-]*)?)-(windows-x64|windows-arm64)\.zip$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly string[] DependencyFiles =
        {
            "requirements.txt", "pyproject.toml", "uv.lock"
        };

        internal static bool IsEligibleCandidate(EngineChannelSnapshot snapshot)
        {
            if (snapshot == null || !snapshot.HasEngine || snapshot.OfficialAuthenticated) return false;
            if (snapshot.IsCommunity) return false;
            if (EngineChannelSnapshot.IsCommunityKind(snapshot.HintKind)) return false;
            if (snapshot.State == EngineChannelState.Conflict ||
                snapshot.State == EngineChannelState.ProbeFailed) return false;
            if (!snapshot.ProbeAttempted || !snapshot.ProbeSucceeded ||
                string.IsNullOrWhiteSpace(snapshot.ProbeVersion)) return false;
            for (int i = 0; i < snapshot.ProbeOutputChannels.Count; i++)
            {
                EngineChannelKind kind = snapshot.ProbeOutputChannels[i];
                if (EngineChannelSnapshot.IsCommunityKind(kind))
                    return false;
            }
            if (snapshot.Authentication == "user" && snapshot.IsOfficial) return true;
            return snapshot.State == EngineChannelState.InstalledUnconfirmed;
        }

        // Existing engine folders with a working version probe and no community
        // markers/records stay on the official channel automatically without
        // asking the user for secondary source confirmation, even when an
        // official .basalt-engine-source record exists without a matching
        // console-side credential (for example a portable/copied/reinstalled
        // console). Folders with a tampered active credential or a community
        // source record remain excluded.
        internal static bool IsLegacyOfficialUpdatable(EngineChannelSnapshot snapshot)
        {
            if (snapshot == null || !snapshot.HasEngine || snapshot.OfficialAuthenticated) return false;
            if (snapshot.IsCommunity) return false;
            if (EngineChannelSnapshot.IsCommunityKind(snapshot.HintKind)) return false;
            if (snapshot.State == EngineChannelState.Conflict ||
                snapshot.State == EngineChannelState.ProbeFailed) return false;
            if (!snapshot.ProbeAttempted || !snapshot.ProbeSucceeded ||
                string.IsNullOrWhiteSpace(snapshot.ProbeVersion)) return false;
            for (int i = 0; i < snapshot.ProbeOutputChannels.Count; i++)
            {
                EngineChannelKind kind = snapshot.ProbeOutputChannels[i];
                if (EngineChannelSnapshot.IsCommunityKind(kind))
                    return false;
            }
            try
            {
                string root = EngineChannelDetector.NormalizeRoot(snapshot.Root);
                if (root.Length == 0) return false;
                string recordPath = Path.Combine(root, EngineChannelDetector.SourceRecordName);
                bool hasSourceRecord = File.Exists(recordPath);
                string recExeSha = "";
                if (hasSourceRecord)
                {
                    Dictionary<string, string> map = EngineChannelDetector.ReadSourceRecord(root);
                    string recChannel;
                    if (map.TryGetValue("channel", out recChannel))
                    {
                        EngineChannelKind recKind = EngineChannelSnapshot.ParseKey(recChannel);
                        if (EngineChannelSnapshot.IsCommunityKind(recKind))
                        {
                            return false;
                        }
                    }
                    map.TryGetValue("exe_sha256", out recExeSha);
                    recExeSha = (recExeSha ?? "").Trim();
                }
                OfficialInstallCredential existingCredential;
                if (hasSourceRecord &&
                    OfficialInstallCredentialStore.TryGet(root, out existingCredential) &&
                    (snapshot.Identity == null ||
                     !string.Equals(existingCredential.ExeSha256, snapshot.Identity.Sha256,
                         StringComparison.OrdinalIgnoreCase)))
                {
                    // Block mismatched record/credential pairs and same-version
                    // in-place tampering, while still allowing a user who
                    // unpacked a different official version (such as a legacy
                    // pre-manifest ZIP) over a previously installed folder.
                    bool recordMatchesCredential =
                        !string.IsNullOrWhiteSpace(recExeSha) &&
                        string.Equals(recExeSha, existingCredential.ExeSha256,
                            StringComparison.OrdinalIgnoreCase);
                    string probedVersion = OfficialInstallCredentialStore.NormalizeVersionKey(
                        !string.IsNullOrWhiteSpace(snapshot.CompatibleVersion)
                            ? snapshot.CompatibleVersion : snapshot.ProbeVersion);
                    string credVersion = OfficialInstallCredentialStore.NormalizeVersionKey(
                        existingCredential.Version);
                    bool replacedWithDifferentVersion = recordMatchesCredential &&
                        probedVersion.Length > 0 && credVersion.Length > 0 &&
                        !string.Equals(probedVersion, credVersion, StringComparison.OrdinalIgnoreCase);
                    if (!replacedWithDifferentVersion)
                    {
                        return false;
                    }
                }
            }
            catch
            {
                return false;
            }
            return snapshot.State == EngineChannelState.InstalledUnconfirmed || snapshot.IsOfficial;
        }

        internal static string SuggestedRecoveryTag(EngineChannelSnapshot snapshot)
        {
            if (snapshot == null) return "";
            string version = !string.IsNullOrWhiteSpace(snapshot.CompatibleVersion)
                ? snapshot.CompatibleVersion
                : (!string.IsNullOrWhiteSpace(snapshot.ProbeVersion)
                    ? snapshot.ProbeVersion : snapshot.RawVersion);
            version = (version ?? "").Trim();
            Match match = Regex.Match(version,
                @"[vV]?([0-9]+\.[0-9]+(?:\.[0-9]+)?(?:[-+][A-Za-z0-9][A-Za-z0-9._-]*)?)");
            if (!match.Success) return "";
            return "v" + match.Groups[1].Value;
        }

        internal static BasaltReleaseAsset FetchVerifiedAssetForRecovery(string tag,
            WindowsArchitectureKind architecture, CancellationToken cancel)
        {
            OfflineMode.AssertOutboundAllowed("获取官方发布清单", tag);
            string normalizedTag = NormalizeTag(tag);
            if (normalizedTag.Length == 0)
                throw new InvalidOperationException("官方版本标签无效。");
            if (architecture != WindowsArchitectureKind.X64 &&
                architecture != WindowsArchitectureKind.Arm64)
                throw new InvalidOperationException("无法识别 Windows 原生架构，无法验证官方版本。");
            return BasaltUpdateChecker.FetchWindowsAsset(normalizedTag, architecture, cancel);
        }

        /// <summary>
        /// Download-path metadata preflight. It performs no writes and returns
        /// a classified outcome so the UI can distinguish a historical release
        /// without a signed manifest from network or signature failures.
        /// </summary>
        internal static OfficialRecoveryOutcome FetchRecoveryAssetForDownload(string root,
            string tag, WindowsArchitectureKind architecture, CancellationToken cancel,
            out BasaltReleaseAsset asset)
        {
            asset = null;
            if (OfflineMode.IsEnabled)
            {
                return Fail("offline_mode",
                    "已开启离线模式，无法在线获取官方发布清单。当前目录与设置未改动。",
                    "Offline mode is enabled; cannot fetch official release manifest online. Nothing was changed.",
                    false, false);
            }
            if (cancel.IsCancellationRequested) return Cancelled();
            string normalizedRoot = EngineChannelDetector.NormalizeRoot(root);
            if (normalizedRoot.Length == 0 || !Directory.Exists(normalizedRoot))
            {
                return Fail("target_missing", "当前引擎目录不存在，无法验证。",
                    "The current engine folder does not exist; nothing was verified.", false, false);
            }
            try
            {
                BasaltReleaseAsset fetched = FetchVerifiedAssetForRecovery(tag, architecture, cancel);
                cancel.ThrowIfCancellationRequested();
                string assetErrorZh, assetErrorEn;
                if (!ValidateVerifiedAsset(tag, architecture, fetched,
                        out assetErrorZh, out assetErrorEn))
                {
                    return Fail("manifest_rejected", assetErrorZh, assetErrorEn, false, true);
                }
                asset = fetched;
                return new OfficialRecoveryOutcome
                {
                    Success = true,
                    Tag = NormalizeTag(tag),
                    Version = BasaltUpdateChecker.NormalizeVersionText(tag)
                };
            }
            catch (OperationCanceledException)
            {
                return Cancelled();
            }
            catch (Exception ex)
            {
                cancel.ThrowIfCancellationRequested();
                return ClassifyManifestFetchFailure(tag, ex);
            }
        }

        internal static string MissingManifestGuidanceZh(string tag)
        {
            string normalized = NormalizeTag(tag);
            string label = normalized.Length == 0 ? "该官方版本" : "官方版本 " + normalized;
            return label + " 的 Release 未提供签名清单 release.json / release.json.minisig（多为历史版本早于签名清单机制，或当前未能读取该文件）。\n" +
                "这不表示该版本一定永久下架，也不是所选 ZIP 损坏；控制台不会绕过官方 MiniSign 签名验证，也不会用 GitHub 摘要代替官方签名。\n" +
                "当前目录、文件、模型与设置均未改动，服务运行状态不受影响。\n" +
                "可行处理：\n" +
                "1. 旧目录可继续使用，无需删除、替换或重新配置现有文件；\n" +
                "2. 如需使用官方新版本，请在配置向导中用新的空目录安装已签名的官方最新版，并将模型目录指向原 models（旧目录与数据保留）；\n" +
                "3. 无需反复选择同一个旧 ZIP 或继续重试本同版下载。";
        }

        internal static string MissingManifestGuidanceEn(string tag)
        {
            string normalized = NormalizeTag(tag);
            string label = normalized.Length == 0 ? "This official release" : "Official release " + normalized;
            return label + " does not publish the signed manifest release.json / release.json.minisig (historical releases often predate the signing manifest, or it cannot be read right now).\n" +
                "This does not prove the release was permanently removed, and the selected ZIP is not corrupt. The console will not bypass official MiniSign verification or substitute GitHub digests for the signature.\n" +
                "The current folder, files, models and settings were not changed, and the running service was not stopped.\n" +
                "Options:\n" +
                "1. Keep using the old folder as-is without deleting, replacing or reconfiguring existing files;\n" +
                "2. To use an official newer release, install the signed latest official build into a new empty folder in the setup wizard and point its model folder at the original models directory (the old folder and data stay intact);\n" +
                "3. You do not need to pick the same old ZIP again or retry this same-version download.";
        }

        internal static bool IsMissingManifestFailure(Exception ex)
        {
            if (ex == null) return false;
            if (ex is BasaltReleaseManifestMissingException) return true;
            string message = ex.Message ?? "";
            if (message.IndexOf("缺少签名清单", StringComparison.Ordinal) >= 0 ||
                message.IndexOf("未提供签名清单", StringComparison.Ordinal) >= 0 ||
                message.IndexOf("missing signed release manifest", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("missing release.json", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            return false;
        }

        internal static bool IsSignatureFailure(Exception ex)
        {
            if (ex == null || IsMissingManifestFailure(ex)) return false;
            if (ex is BasaltReleaseManifestSignatureException) return true;
            string message = ex.Message ?? "";
            if (message.IndexOf("签名验证失败", StringComparison.Ordinal) >= 0 ||
                message.IndexOf("签名校验失败", StringComparison.Ordinal) >= 0 ||
                message.IndexOf("签名无效", StringComparison.Ordinal) >= 0)
            {
                return true;
            }
            if (message.IndexOf("签名", StringComparison.Ordinal) >= 0 &&
                message.IndexOf("清单", StringComparison.Ordinal) >= 0) return true;
            if (message.IndexOf("manifest", StringComparison.OrdinalIgnoreCase) >= 0 &&
                (message.IndexOf("verify", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 message.IndexOf("signature", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }
            return false;
        }

        internal static OfficialRecoveryOutcome ClassifyManifestFetchFailure(string tag, Exception ex)
        {
            if (ex is OperationCanceledException) return Cancelled();
            string detail = ex == null ? "" : (ex.Message ?? ex.GetType().Name);
            if (IsMissingManifestFailure(ex))
            {
                return Fail("manifest_missing", MissingManifestGuidanceZh(tag),
                    MissingManifestGuidanceEn(tag), false, false, true);
            }
            if (IsSignatureFailure(ex))
            {
                return Fail("manifest_invalid",
                    "官方发布清单签名验证失败：" + detail + "。当前目录与设置未改动。",
                    "Official release manifest signature verification failed: " + detail +
                    ". Nothing was changed.", false, false);
            }
            return Fail("manifest_unavailable",
                "暂时无法获取已验签的同版官方清单：" + detail +
                "。当前目录与设置未改动，可检查网络后重试，或在新空目录安装已签名官方版并指向原模型目录。",
                "Could not obtain the signed official manifest for this version: " + detail +
                ". Nothing was changed; check the network and retry later, or install a signed official build into a new empty folder and point it at the original models directory.",
                true, false);
        }

        internal static OfficialRecoveryOutcome TryAutoRecoverFromLocalEvidence(
            string root, EngineChannelSnapshot snapshot, CancellationToken cancel)
        {
            return TryAutoRecoverFromLocalEvidence(root, snapshot, cancel, null);
        }

        internal static OfficialRecoveryOutcome TryAutoRecoverFromLocalEvidence(
            string root, EngineChannelSnapshot snapshot, CancellationToken cancel,
            Func<bool> stillCurrent)
        {
            if (cancel.IsCancellationRequested) return Cancelled();
            if (IsStale(stillCurrent)) return StaleTask();
            if (!IsEligibleCandidate(snapshot)) return NotCandidate();
            if (!RootMatchesSnapshot(root, snapshot))
            {
                return Fail("target_changed",
                    "探测快照与目标引擎目录不一致，已停止官方身份验证；目录未改动。",
                    "The detection snapshot does not belong to the target engine folder; verification stopped without changes.",
                    false, false);
            }
            OfficialRecoveryOutcome prepared = PrepareFromLocalEvidence(root, snapshot, cancel, stillCurrent);
            if (!prepared.Success) return prepared;
            if (cancel.IsCancellationRequested) return Cancelled();
            if (IsStale(stillCurrent)) return StaleTask();
            return Commit(prepared.Plan, root, cancel, stillCurrent);
        }

        internal static OfficialRecoveryOutcome PrepareFromLocalEvidence(
            string root, EngineChannelSnapshot snapshot, CancellationToken cancel)
        {
            return PrepareFromLocalEvidence(root, snapshot, cancel, null);
        }

        internal static OfficialRecoveryOutcome PrepareFromLocalEvidence(
            string root, EngineChannelSnapshot snapshot, CancellationToken cancel, Func<bool> stillCurrent)
        {
            if (cancel.IsCancellationRequested) return Cancelled();
            if (IsStale(stillCurrent)) return StaleTask();
            if (!IsEligibleCandidate(snapshot)) return NotCandidate();
            if (!RootMatchesSnapshot(root, snapshot))
            {
                return Fail("target_changed",
                    "探测快照与目标引擎目录不一致，已停止官方身份验证；目录未改动。",
                    "The detection snapshot does not belong to the target engine folder; verification stopped without changes.",
                    false, false);
            }
            // Performance: old users without any cached evidence must not
            // trigger a scan of bin/serve on every launch. Only read the small
            // console-side cache first and stop early when nothing can match.
            List<OfficialRecoveryEvidenceEntry> entries = OfficialRecoveryEvidenceStore.ReadAll();
            bool hasArchitectureCandidate = false;
            for (int i = 0; i < exactCount(entries); i++)
            {
                OfficialRecoveryEvidenceEntry item = entries[i];
                if (item != null && item.Architecture == WindowsArchitecture.CurrentOs)
                {
                    hasArchitectureCandidate = true;
                    break;
                }
            }
            if (!hasArchitectureCandidate)
            {
                return new OfficialRecoveryOutcome
                {
                    Code = "no_local_evidence",
                    NotCandidate = false,
                    ErrorZh = "本机没有与该引擎核心文件匹配的可信官方验证缓存。",
                    ErrorEn = "No trusted local official verification cache matches this engine's core files."
                };
            }
            string normalizedRoot = EngineChannelDetector.NormalizeRoot(root);
            if (normalizedRoot.Length == 0 || !Directory.Exists(normalizedRoot))
                return TargetChanged();
            if (PathHasReparsePointChain(normalizedRoot)) return ReparseFailure();
            List<OfficialRecoveryCoreFile> installed;
            string scanCode;
            if (!TryBuildCoreManifest(normalizedRoot, out installed, out scanCode))
            {
                if (scanCode == "reparse_point") return ReparseFailure();
                return Mismatch("core_missing",
                    "当前目录缺少可核对的官方启动核心文件（bin、serve 与依赖声明），或核心文件无法读取。",
                    "The folder is missing readable core official startup files (bin, serve, dependency declarations).");
            }
            if (RecoveryTestHookForTests != null) RecoveryTestHookForTests("auto-after-core");
            if (IsStale(stillCurrent)) return StaleTask();
            for (int i = exactCount(entries) - 1; i >= 0; i--)
            {
                OfficialRecoveryEvidenceEntry entry = entries[i];
                if (entry == null || entry.Architecture != WindowsArchitecture.CurrentOs) continue;
                if (!CoreEquals(entry.CoreFiles, installed)) continue;
                if (!CoreExeMatchesSnapshot(normalizedRoot, installed, snapshot.Identity))
                    return TargetChanged();
                EngineFileIdentity identity = snapshot.Identity;
                var plan = new OfficialRecoveryPlan
                {
                    Root = normalizedRoot,
                    Tag = entry.Tag,
                    Version = BasaltUpdateChecker.NormalizeVersionText(entry.Tag),
                    AssetName = entry.AssetName,
                    AssetSha256 = entry.AssetSha256,
                    Architecture = entry.Architecture,
                    ExeIdentity = identity,
                    CoreFiles = CloneCore(installed),
                    CoreDigest = ComputeCoreDigest(installed)
                };
                return new OfficialRecoveryOutcome { Success = true, Plan = plan, Tag = plan.Tag, Version = plan.Version };
            }
            return new OfficialRecoveryOutcome
            {
                Code = "no_local_evidence",
                NotCandidate = false,
                ErrorZh = "本机没有与该引擎核心文件匹配的可信官方验证缓存。",
                ErrorEn = "No trusted local official verification cache matches this engine's core files."
            };
        }

        internal static OfficialRecoveryOutcome PrepareFromLocalZip(string root, string zipPath,
            CancellationToken cancel)
        {
            return PrepareFromLocalZip(root, zipPath, cancel, true);
        }

        internal static OfficialRecoveryOutcome PrepareFromLocalZip(string root, string zipPath,
            CancellationToken cancel, bool allowFetchFromOfficial)
        {
            if (cancel.IsCancellationRequested) return Cancelled();
            string normalizedRoot = EngineChannelDetector.NormalizeRoot(root);
            if (normalizedRoot.Length == 0 || !Directory.Exists(normalizedRoot))
                return Fail("target_missing", "当前引擎目录不存在，无法验证。",
                    "The current engine folder does not exist; nothing was verified.", false, false);
            EngineChannelSnapshot snapshot = EngineChannelDetector.Detect(normalizedRoot, true);
            if (!IsEligibleCandidate(snapshot) || !RootMatchesSnapshot(normalizedRoot, snapshot))
                return NotCandidate();
            if (PathHasReparsePointChain(normalizedRoot)) return ReparseFailure();
            string fileName = Path.GetFileName(zipPath ?? "");
            Match match = OfficialAssetPattern.Match(fileName);
            if (!match.Success)
            {
                return Fail("invalid_zip_name",
                    "所选文件不是原版官方 ZIP 命名（应为 basalt-v版本-windows-x64/arm64.zip），当前目录未改动。",
                    "The selected file is not a canonical official ZIP name (basalt-v<version>-windows-x64/arm64.zip); nothing changed.",
                    false, true);
            }
            string tag = "v" + match.Groups[1].Value.Substring(1).ToLowerInvariant();
            WindowsArchitectureKind arch = string.Equals(match.Groups[2].Value, "windows-arm64",
                StringComparison.OrdinalIgnoreCase) ? WindowsArchitectureKind.Arm64 : WindowsArchitectureKind.X64;
            if (arch != WindowsArchitecture.CurrentOs)
            {
                return Fail("platform_mismatch",
                    "所选 ZIP 平台为 " + WindowsArchitecture.Label(arch) + "，与当前系统 " +
                    WindowsArchitecture.Label(WindowsArchitecture.CurrentOs) + " 不一致；当前目录未改动。",
                    "The ZIP target is " + WindowsArchitecture.Label(arch) + " but this system is " +
                    WindowsArchitecture.Label(WindowsArchitecture.CurrentOs) + "; nothing changed.",
                    false, true);
            }
            if (!File.Exists(zipPath))
            {
                return Fail("zip_missing", "所选官方 ZIP 不存在，请重新选择。",
                    "The selected official ZIP does not exist; choose it again.", true, false);
            }
            if (!allowFetchFromOfficial || OfflineMode.IsEnabled) return NotCandidate();
            BasaltReleaseAsset asset;
            try
            {
                asset = FetchVerifiedAssetForRecovery(tag, arch, cancel);
            }
            catch (OperationCanceledException)
            {
                return Cancelled();
            }
            catch (Exception ex)
            {
                cancel.ThrowIfCancellationRequested();
                return ClassifyManifestFetchFailure(tag, ex);
            }
            string assetErrorZh, assetErrorEn;
            if (!ValidateVerifiedAsset(tag, arch, asset, out assetErrorZh, out assetErrorEn))
            {
                return Fail("manifest_rejected", assetErrorZh, assetErrorEn, false, true);
            }
            long length;
            string hash;
            try
            {
                length = new FileInfo(zipPath).Length;
                hash = EngineFileIdentity.HashFile(zipPath);
            }
            catch (Exception ex)
            {
                return Fail("zip_read_failed", "无法读取所选官方 ZIP：" + ex.Message + "。当前目录未改动。",
                    "Could not read the selected official ZIP: " + ex.Message + ". Nothing was changed.", true, false);
            }
            if (length != asset.Size || !string.Equals(hash, asset.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return Fail("zip_mismatch",
                    "所选 ZIP 的大小或 SHA-256 与已验签同版官方清单不一致；当前目录未改动。",
                    "The selected ZIP size or SHA-256 does not match the signed official manifest for that version; nothing changed.",
                    false, true);
            }
            return PrepareFromVerifiedZip(normalizedRoot, snapshot, tag, arch, asset, zipPath, cancel);
        }

        internal static OfficialRecoveryOutcome PrepareFromVerifiedAsset(string root, string tag,
            BasaltReleaseAsset asset, Action<int, long, long> progress, CancellationToken cancel)
        {
            if (OfflineMode.IsEnabled)
            {
                return Fail("offline_mode",
                    "已开启离线模式，无法下载官方同版完整包。当前目录与设置未改动。",
                    "Offline mode is enabled; cannot download the official package. Nothing was changed.",
                    false, false);
            }
            if (cancel.IsCancellationRequested) return Cancelled();
            string normalizedRoot = EngineChannelDetector.NormalizeRoot(root);
            if (normalizedRoot.Length == 0 || !Directory.Exists(normalizedRoot))
                return Fail("target_missing", "当前引擎目录不存在，无法验证。",
                    "The current engine folder does not exist; nothing was verified.", false, false);
            EngineChannelSnapshot snapshot = EngineChannelDetector.Detect(normalizedRoot, true);
            if (!IsEligibleCandidate(snapshot) || !RootMatchesSnapshot(normalizedRoot, snapshot))
                return NotCandidate();
            if (PathHasReparsePointChain(normalizedRoot)) return ReparseFailure();
            string normalizedTag = NormalizeTag(tag);
            WindowsArchitectureKind arch = WindowsArchitecture.CurrentOs;
            string assetErrorZh, assetErrorEn;
            if (!ValidateVerifiedAsset(normalizedTag, arch, asset, out assetErrorZh, out assetErrorEn))
            {
                return Fail("manifest_rejected", assetErrorZh, assetErrorEn, false, true);
            }
            string tempRoot = MakeTempRoot();
            try
            {
                string zipPath = Path.Combine(tempRoot, asset.FileName);
                try
                {
                    BasaltUpdater.DownloadFile(asset.Url, zipPath, progress, cancel);
                }
                catch (OperationCanceledException)
                {
                    return Cancelled();
                }
                catch (Exception ex)
                {
                    cancel.ThrowIfCancellationRequested();
                    return Fail("download_failed",
                        "下载官方同版完整包失败：" + (ex.Message ?? ex.GetType().Name) + "。当前目录与设置未改动，可重试。",
                        "Downloading the official full package failed: " + (ex.Message ?? ex.GetType().Name) +
                        ". Nothing was changed; you can retry.", true, false);
                }
                cancel.ThrowIfCancellationRequested();
                long length = new FileInfo(zipPath).Length;
                string hash = EngineFileIdentity.HashFile(zipPath);
                if (length != asset.Size || !string.Equals(hash, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return Fail("download_mismatch",
                        "下载的官方包大小或 SHA-256 与已验签清单不一致，已丢弃临时文件；当前目录未改动。",
                        "The downloaded package size or SHA-256 did not match the signed manifest; the temporary file was discarded and nothing changed.",
                        false, true);
                }
                return PrepareFromVerifiedZip(normalizedRoot, snapshot, normalizedTag, arch, asset, zipPath, cancel);
            }
            finally
            {
                TryDeleteDirectory(tempRoot);
            }
        }

        internal static OfficialRecoveryOutcome RecoverFromLocalZip(string root, string zipPath,
            CancellationToken cancel)
        {
            return RecoverFromLocalZip(root, zipPath, cancel, null);
        }

        internal static OfficialRecoveryOutcome RecoverFromLocalZip(string root, string zipPath,
            CancellationToken cancel, Func<bool> stillCurrent)
        {
            OfficialRecoveryOutcome prepared = PrepareFromLocalZip(root, zipPath, cancel);
            if (!prepared.Success) return prepared;
            return Commit(prepared.Plan, root, cancel, stillCurrent);
        }

        internal static OfficialRecoveryOutcome RecoverFromVerifiedAsset(string root, string tag,
            BasaltReleaseAsset asset, Action<int, long, long> progress, CancellationToken cancel)
        {
            return RecoverFromVerifiedAsset(root, tag, asset, progress, cancel, null);
        }

        internal static OfficialRecoveryOutcome RecoverFromVerifiedAsset(string root, string tag,
            BasaltReleaseAsset asset, Action<int, long, long> progress, CancellationToken cancel,
            Func<bool> stillCurrent)
        {
            OfficialRecoveryOutcome prepared = PrepareFromVerifiedAsset(root, tag, asset, progress, cancel);
            if (!prepared.Success) return prepared;
            return Commit(prepared.Plan, root, cancel, stillCurrent);
        }

        private static OfficialRecoveryOutcome PrepareFromVerifiedZip(string root,
            EngineChannelSnapshot snapshot, string tag, WindowsArchitectureKind arch,
            BasaltReleaseAsset asset, string zipPath, CancellationToken cancel)
        {
            string tempRoot = MakeTempRoot();
            try
            {
                string extractRoot = Path.Combine(tempRoot, "extract");
                Directory.CreateDirectory(extractRoot);
                try
                {
                    BasaltUpdater.ExtractZipSafely(zipPath, extractRoot);
                }
                catch (Exception ex)
                {
                    return Fail("package_invalid", "无法安全解压官方 ZIP：" + ex.Message + "。当前目录未改动。",
                        "Could not safely extract the official ZIP: " + ex.Message + ". Nothing changed.", false, true);
                }
                cancel.ThrowIfCancellationRequested();
                string packageRoot = FindPackageRoot(extractRoot);
                if (packageRoot.Length == 0)
                {
                    return Mismatch("package_invalid",
                        "官方 ZIP 内没有唯一可识别的 bin/basalt.exe 与 serve 启动结构。",
                        "The official ZIP has no single recognizable bin/basalt.exe and serve layout.");
                }
                string packagedExe = RuntimeLayout.Engine(packageRoot);
                if (WindowsArchitecture.PeArchitecture(packagedExe) != arch ||
                    arch != WindowsArchitecture.CurrentOs)
                {
                    return Mismatch("package_platform",
                        "官方 ZIP 内引擎架构为 " + WindowsArchitecture.Label(
                            WindowsArchitecture.PeArchitecture(packagedExe)) + "，与清单/当前系统 " +
                        WindowsArchitecture.Label(arch) + " 不一致。",
                        "The engine architecture inside the ZIP is " +
                        WindowsArchitecture.Label(WindowsArchitecture.PeArchitecture(packagedExe)) +
                        ", which does not match the manifest/current system " + WindowsArchitecture.Label(arch) + ".");
                }
                List<OfficialRecoveryCoreFile> packageCore;
                string packageScanCode;
                if (!TryBuildCoreManifest(packageRoot, out packageCore, out packageScanCode))
                {
                    return Mismatch("package_invalid",
                        "官方 ZIP 缺少可核对的启动核心文件（bin、serve、tools 或依赖声明），或核心文件无法读取。",
                        "The official ZIP is missing readable core startup files (bin, serve, tools or dependency declarations).");
                }
                List<OfficialRecoveryCoreFile> installedCore;
                string installedScanCode;
                if (!TryBuildCoreManifest(root, out installedCore, out installedScanCode))
                {
                    if (installedScanCode == "reparse_point") return ReparseFailure();
                    return Mismatch("content_mismatch",
                        "当前目录缺少可核对且可读取的官方启动核心文件，不会获得官方原位更新资格。",
                        "The current folder is missing verifiable, readable official core files and will not gain in-place official updates.");
                }
                string diff = FirstCoreDifference(installedCore, packageCore);
                if (diff.Length > 0)
                {
                    return Mismatch("content_mismatch",
                        "当前目录的核心文件与已验签同名官方包不一致（" + diff + "），已拒绝恢复；目录未改动。",
                        "The current folder's core files do not match the signed official package (" + diff +
                        "); recovery was refused without changing the folder.");
                }
                if (!CoreExeMatchesSnapshot(root, installedCore, snapshot.Identity))
                {
                    return TargetChanged();
                }
                EngineFileIdentity identity = snapshot.Identity;
                // Only a signature-verified package whose core layout matches
                // this folder is cached as reusable local evidence. Failed or
                // mismatched attempts leave the cache untouched.
                OfficialRecoveryEvidenceStore.Record(asset, tag, packageCore);
                var plan = new OfficialRecoveryPlan
                {
                    Root = EngineChannelDetector.NormalizeRoot(root),
                    Tag = tag,
                    Version = BasaltUpdateChecker.NormalizeVersionText(tag),
                    AssetName = asset.FileName,
                    AssetSha256 = asset.Sha256.Trim().ToLowerInvariant(),
                    Architecture = arch,
                    ExeIdentity = identity,
                    CoreFiles = CloneCore(installedCore),
                    CoreDigest = ComputeCoreDigest(installedCore)
                };
                return new OfficialRecoveryOutcome
                {
                    Success = true,
                    Plan = plan,
                    Tag = plan.Tag,
                    Version = plan.Version
                };
            }
            finally
            {
                TryDeleteDirectory(tempRoot);
            }
        }

        internal static OfficialRecoveryOutcome Commit(OfficialRecoveryPlan plan,
            string currentTargetRoot, CancellationToken cancel)
        {
            return Commit(plan, currentTargetRoot, cancel, null);
        }

        internal static OfficialRecoveryOutcome Commit(OfficialRecoveryPlan plan,
            string currentTargetRoot, CancellationToken cancel, Func<bool> stillCurrent)
        {
            if (cancel.IsCancellationRequested) return Cancelled();
            if (IsStale(stillCurrent)) return StaleTask();
            if (plan == null || string.IsNullOrWhiteSpace(plan.Root))
                return TargetChanged();
            string target = EngineChannelDetector.NormalizeRoot(currentTargetRoot);
            if (target.Length == 0 || !string.Equals(target,
                EngineChannelDetector.NormalizeRoot(plan.Root), StringComparison.OrdinalIgnoreCase))
                return TargetChanged();
            if (!Directory.Exists(target) || PathHasReparsePointChain(target))
                return ReparseFailure();
            List<OfficialRecoveryCoreFile> currentCore;
            string currentScanCode;
            if (!TryBuildCoreManifest(target, out currentCore, out currentScanCode))
            {
                if (currentScanCode == "reparse_point") return ReparseFailure();
                return TargetChanged();
            }
            if (!CoreEquals(plan.CoreFiles, currentCore) ||
                !string.Equals(plan.CoreDigest, ComputeCoreDigest(currentCore), StringComparison.OrdinalIgnoreCase))
                return TargetChanged();
            EngineFileIdentity currentIdentity = IdentityFromCore(target, currentCore, "bin/basalt.exe");
            if (!currentIdentity.Exists || !plan.ExeIdentity.SameFileIdentity(currentIdentity))
                return TargetChanged();
            if (WindowsArchitecture.PeArchitecture(currentIdentity.Path) != plan.Architecture ||
                plan.Architecture != WindowsArchitecture.CurrentOs)
                return TargetChanged();

            EngineChannelSnapshot fresh = EngineChannelDetector.Detect(target, false);
            if (fresh.OfficialAuthenticated)
            {
                OfficialInstallCredential existingCredential;
                if (OfficialInstallCredentialStore.TryGet(target, out existingCredential) &&
                    existingCredential != null &&
                    existingCredential.Architecture == plan.Architecture &&
                    string.Equals(existingCredential.Tag ?? "", plan.Tag, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(existingCredential.AssetSha256 ?? "", plan.AssetSha256,
                        StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(existingCredential.ExeSha256 ?? "", plan.ExeIdentity.Sha256,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return new OfficialRecoveryOutcome
                    {
                        Success = true,
                        Changed = false,
                        Code = "already_authenticated",
                        Tag = plan.Tag,
                        Version = plan.Version
                    };
                }
                return TargetChanged();
            }
            if (fresh.IsCommunity || fresh.State == EngineChannelState.Conflict ||
                fresh.State == EngineChannelState.ProbeFailed ||
                (fresh.Authentication == "user" && fresh.IsCommunity))
                return NotCandidate();
            if (!fresh.Identity.SameFileIdentity(currentIdentity))
                return TargetChanged();

            string recordPath = Path.Combine(target, EngineChannelDetector.SourceRecordName);
            if (PathHasReparsePointChain(recordPath)) return ReparseFailure();
            int recordKind = GetPathKind(recordPath);
            if (recordKind < 0) return ReparseFailure();
            if (recordKind == 2) return Fail("conflict_record",
                "目标位置存在同名目录，无法写入官方来源记录；目录未改动。",
                "A directory occupies the official source record path; nothing was changed.", false, false);
            bool recordExisted = recordKind == 1;
            byte[] previousRecord = null;
            if (recordExisted)
            {
                try { previousRecord = File.ReadAllBytes(recordPath); }
                catch
                {
                    return Fail("conflict_record",
                        "无法读取已有来源记录，已保留该文件且未写入凭据。",
                        "The existing source record could not be read; it was preserved and no credential was written.",
                        false, false);
                }
                string existingErrorZh, existingErrorEn;
                if (!ExistingRecordAllowsUpgrade(previousRecord, currentIdentity,
                    out existingErrorZh, out existingErrorEn))
                {
                    return Fail("conflict_record", existingErrorZh, existingErrorEn, false, false);
                }
            }
            string credentialStorePath = OfficialInstallCredentialStore.StorePath;
            if (!string.IsNullOrWhiteSpace(credentialStorePath) &&
                PathHasReparsePointChain(credentialStorePath))
            {
                return ReparseFailure();
            }
            OfficialInstallCredential previousCredential;
            bool hadPreviousCredential = OfficialInstallCredentialStore.TryGet(target, out previousCredential);
            string tempRecord = recordPath + ".tmp-" + Guid.NewGuid().ToString("N");
            string targetKey = target.ToLowerInvariant();
            string commitToken = Guid.NewGuid().ToString("N");
            bool tokenClaimed = false;
            try
            {
                if (IsStale(stillCurrent)) throw new OperationCanceledException();
                cancel.ThrowIfCancellationRequested();
                string content = EngineChannelDetector.FormatSourceRecord(
                    EngineChannelKind.OfficialBlackwell, currentIdentity, plan.Version,
                    BasaltUpdateChecker.RepositoryUrl, plan.Tag, plan.AssetName, plan.AssetSha256);
                lock (CommitWriteGate)
                {
                    if (IsStale(stillCurrent)) throw new OperationCanceledException();
                    cancel.ThrowIfCancellationRequested();
                    // Re-check the record under the same lock used by other
                    // commits/rollbacks so a stale writer cannot clobber a
                    // newer official authorization.
                    if (PathHasReparsePointChain(recordPath))
                        throw new CommitConflictException("reparse_point",
                            "提交前发现来源记录路径变为重解析点，已拒绝写入；目录未改动。",
                            "The source record path became a reparse point before commit; nothing was written.");
                    int liveKind = GetPathKind(recordPath);
                    if (liveKind < 0)
                        throw new CommitConflictException("reparse_point",
                            "提交前无法确认来源记录路径，已拒绝写入；目录未改动。",
                            "The source record path could not be verified before commit; nothing was written.");
                    if (liveKind == 2)
                        throw new CommitConflictException("conflict_record",
                            "目标位置存在同名目录，无法写入官方来源记录；目录未改动。",
                            "A directory occupies the official source record path; nothing was changed.");
                    byte[] liveRecord = liveKind == 1 ? File.ReadAllBytes(recordPath) : null;
                    string liveZh, liveEn;
                    if (liveKind == 1 && !ExistingRecordAllowsUpgrade(liveRecord, currentIdentity,
                        out liveZh, out liveEn))
                    {
                        throw new CommitConflictException("conflict_record", liveZh, liveEn);
                    }
                    recordExisted = liveKind == 1;
                    previousRecord = liveRecord;
                    ActiveCommitTokens[targetKey] = commitToken;
                    tokenClaimed = true;
                    File.WriteAllText(tempRecord, content, new UTF8Encoding(false));
                    if (recordExisted)
                    {
                        try { File.Replace(tempRecord, recordPath, null); }
                        catch { File.Copy(tempRecord, recordPath, true); File.Delete(tempRecord); }
                    }
                    else
                    {
                        File.Move(tempRecord, recordPath);
                    }
                }
                if (CommitTestHookForTests != null) CommitTestHookForTests("after-record");
                if (IsStale(stillCurrent)) throw new OperationCanceledException();
                cancel.ThrowIfCancellationRequested();
                lock (CommitWriteGate)
                {
                    if (!OwnsCommitToken(targetKey, commitToken))
                        throw new OperationCanceledException();
                    if (IsStale(stillCurrent)) throw new OperationCanceledException();
                    cancel.ThrowIfCancellationRequested();
                    OfficialInstallCredentialStore.Register(target, plan.Architecture,
                        plan.Version, plan.Tag, plan.AssetSha256, currentIdentity.Sha256);
                }
                if (CommitTestHookForTests != null) CommitTestHookForTests("after-credential");
                if (IsStale(stillCurrent)) throw new OperationCanceledException();
                cancel.ThrowIfCancellationRequested();
                lock (CommitWriteGate)
                {
                    if (!OwnsCommitToken(targetKey, commitToken))
                        throw new OperationCanceledException();
                    if (IsStale(stillCurrent)) throw new OperationCanceledException();
                    cancel.ThrowIfCancellationRequested();
                    EngineChannelSnapshot committed = EngineChannelDetector.Detect(target, false);
                    OfficialInstallCredential committedCredential;
                    bool credentialOk = OfficialInstallCredentialStore.Matches(target,
                        plan.Architecture, currentIdentity, plan.Version, plan.Tag, plan.AssetSha256,
                        out committedCredential);
                    List<OfficialRecoveryCoreFile> afterCore;
                    string afterScanCode;
                    if (!TryBuildCoreManifest(target, out afterCore, out afterScanCode))
                    {
                        throw new InvalidOperationException(afterScanCode == "reparse_point"
                            ? "回读时发现重解析点，已回滚提交。"
                            : "回读官方核心文件失败，已回滚提交。");
                    }
                    EngineFileIdentity afterIdentity = IdentityFromCore(target, afterCore, "bin/basalt.exe");
                    if (!committed.OfficialAuthenticated || !credentialOk ||
                        !currentIdentity.SameFileIdentity(afterIdentity) ||
                        afterCore == null || !CoreEquals(plan.CoreFiles, afterCore))
                    {
                        throw new InvalidOperationException("回读官方身份失败，已回滚提交。");
                    }
                    // Keep the successful token as the latest owner; an older
                    // paused commit must see it and skip its rollback.
                }
                return new OfficialRecoveryOutcome
                {
                    Success = true,
                    Changed = true,
                    Code = "recovered",
                    Tag = plan.Tag,
                    Version = plan.Version
                };
            }
            catch (CommitConflictException conflict)
            {
                TryRollbackOwned(targetKey, target, recordPath, commitToken, tokenClaimed,
                    recordExisted, previousRecord, hadPreviousCredential, previousCredential);
                return Fail(conflict.Code, conflict.Message, conflict.English, false, false);
            }
            catch (OperationCanceledException)
            {
                TryRollbackOwned(targetKey, target, recordPath, commitToken, tokenClaimed,
                    recordExisted, previousRecord, hadPreviousCredential, previousCredential);
                return Cancelled();
            }
            catch (Exception ex)
            {
                TryRollbackOwned(targetKey, target, recordPath, commitToken, tokenClaimed,
                    recordExisted, previousRecord, hadPreviousCredential, previousCredential);
                return Fail("commit_failed",
                    "写入官方身份记录失败，已回滚并保持未授权状态：" + (ex.Message ?? ex.GetType().Name),
                    "Writing the official identity record failed; the commit was rolled back and remains unauthorized: " +
                    (ex.Message ?? ex.GetType().Name), false, false);
            }
            finally
            {
                try
                {
                    if (!PathHasReparsePointChain(target) && !PathHasReparsePointChain(tempRecord) &&
                        File.Exists(tempRecord)) File.Delete(tempRecord);
                }
                catch { }
            }
        }

        private sealed class CommitConflictException : Exception
        {
            internal readonly string Code;
            internal readonly string English;

            internal CommitConflictException(string code, string chinese, string english)
                : base(chinese)
            {
                Code = code;
                English = english;
            }
        }

        private static void TryRollbackOwned(string targetKey, string target, string recordPath,
            string commitToken, bool tokenClaimed, bool recordExisted, byte[] previousRecord,
            bool hadPreviousCredential, OfficialInstallCredential previousCredential)
        {
            if (!tokenClaimed) return;
            lock (CommitWriteGate)
            {
                string active;
                if (!ActiveCommitTokens.TryGetValue(targetKey, out active) ||
                    !string.Equals(active, commitToken, StringComparison.OrdinalIgnoreCase))
                {
                    // A newer commit owns this target now (or already finished
                    // successfully); never let an older task roll back its
                    // successful authorization.
                    return;
                }
                RollbackCommit(target, recordPath, recordExisted, previousRecord,
                    hadPreviousCredential, previousCredential);
                ActiveCommitTokens.Remove(targetKey);
            }
        }

        private static bool OwnsCommitToken(string targetKey, string commitToken)
        {
            string active;
            return ActiveCommitTokens.TryGetValue(targetKey, out active) &&
                string.Equals(active, commitToken, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsStale(Func<bool> stillCurrent)
        {
            if (stillCurrent == null) return false;
            try
            {
                return !stillCurrent();
            }
            catch
            {
                return true;
            }
        }

        private static void RollbackCommit(string target, string recordPath,
            bool recordExisted, byte[] previousRecord, bool hadPreviousCredential,
            OfficialInstallCredential previousCredential)
        {
            string credentialPath = OfficialInstallCredentialStore.StorePath;
            if (string.IsNullOrWhiteSpace(credentialPath) ||
                !PathHasReparsePointChain(credentialPath))
            {
                try
                {
                    OfficialInstallCredentialStore.Restore(target,
                        hadPreviousCredential ? previousCredential : null);
                }
                catch
                {
                    try { OfficialInstallCredentialStore.Remove(target); } catch { }
                }
            }
            if (PathHasReparsePointChain(target) || PathHasReparsePointChain(recordPath) ||
                !PathIsInsideRoot(target, recordPath)) return;
            try
            {
                if (recordExisted)
                {
                    string restoreTemp = recordPath + ".restore-" + Guid.NewGuid().ToString("N");
                    File.WriteAllBytes(restoreTemp, previousRecord ?? new byte[0]);
                    try { File.Replace(restoreTemp, recordPath, null); }
                    catch
                    {
                        File.WriteAllBytes(recordPath, previousRecord ?? new byte[0]);
                        try { if (File.Exists(restoreTemp)) File.Delete(restoreTemp); } catch { }
                    }
                }
                else if (File.Exists(recordPath))
                {
                    File.Delete(recordPath);
                }
            }
            catch
            {
                // Never leave a half-written record able to unlock overwrite.
                try
                {
                    if (!PathHasReparsePointChain(target) && !PathHasReparsePointChain(recordPath))
                    {
                        if (File.Exists(recordPath)) File.Delete(recordPath);
                    }
                }
                catch { }
            }
        }

        private static bool ExistingRecordAllowsUpgrade(byte[] bytes,
            EngineFileIdentity identity, out string errorZh, out string errorEn)
        {
            errorZh = "目标目录已存在不同或无效的来源记录，无法安全覆盖；已保留该文件且未写入凭据。";
            errorEn = "The target folder already contains a different or invalid source record; it was preserved and no credential was written.";
            try
            {
                string text = Encoding.UTF8.GetString(bytes ?? new byte[0]);
                Dictionary<string, string> map = EngineChannelDetector.ParseSourceRecordText(text);
                if (map.Count == 0) return false;
                string channel, exeHash;
                map.TryGetValue("channel", out channel);
                map.TryGetValue("exe_sha256", out exeHash);
                if (EngineChannelSnapshot.ParseKey(channel) != EngineChannelKind.OfficialBlackwell) return false;
                if (string.IsNullOrWhiteSpace(identity.Sha256) ||
                    !string.Equals((exeHash ?? "").Trim(), identity.Sha256,
                        StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static bool ValidateVerifiedAsset(string tag, WindowsArchitectureKind arch,
            BasaltReleaseAsset asset, out string errorZh, out string errorEn)
        {
            errorZh = "";
            errorEn = "";
            string normalizedTag = NormalizeTag(tag);
            if (normalizedTag.Length == 0 || (arch != WindowsArchitectureKind.X64 &&
                arch != WindowsArchitectureKind.Arm64))
            {
                errorZh = "官方版本或架构无效，已拒绝验证。";
                errorEn = "Invalid official version or architecture; verification was refused.";
                return false;
            }
            if (asset == null || !asset.ManifestVerified)
            {
                errorZh = "发布清单尚未通过官方签名验证，已拒绝验证；当前目录未改动。";
                errorEn = "The release manifest is not signature-verified; verification was refused with no changes.";
                return false;
            }
            string expectedName = "basalt-" + normalizedTag + "-windows-" +
                (arch == WindowsArchitectureKind.X64 ? "x64" : "arm64") + ".zip";
            if (asset.Architecture != arch ||
                !string.Equals((asset.FileName ?? "").Trim(), expectedName,
                    StringComparison.OrdinalIgnoreCase))
            {
                errorZh = "发布清单提供的平台或资产名与当前请求不一致，已拒绝验证；当前目录未改动。";
                errorEn = "The manifest asset platform or name does not match this request; verification was refused with no changes.";
                return false;
            }
            if (!OfficialInstallCredentialStore.IsValidSha256(asset.Sha256) || asset.Size <= 0)
            {
                errorZh = "发布清单中的资产大小或 SHA-256 无效，已拒绝验证；当前目录未改动。";
                errorEn = "The manifest asset size or SHA-256 is invalid; verification was refused with no changes.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(asset.Url))
            {
                errorZh = "发布清单缺少下载地址，已拒绝验证；当前目录未改动。";
                errorEn = "The manifest has no download URL; verification was refused with no changes.";
                return false;
            }
            return true;
        }

        internal static string FindPackageRoot(string extractRoot)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(extractRoot) || !Directory.Exists(extractRoot)) return "";
                string[] files = Directory.GetFiles(extractRoot, "basalt.exe", SearchOption.AllDirectories);
                string found = "";
                for (int i = 0; i < files.Length; i++)
                {
                    DirectoryInfo bin = Directory.GetParent(files[i]);
                    if (bin == null || !string.Equals(bin.Name, "bin", StringComparison.OrdinalIgnoreCase))
                        continue;
                    DirectoryInfo root = bin.Parent;
                    if (root == null) continue;
                    if (found.Length == 0) found = root.FullName;
                    else if (!string.Equals(found, root.FullName, StringComparison.OrdinalIgnoreCase)) return "";
                }
                return found;
            }
            catch
            {
                return "";
            }
        }

        internal static List<OfficialRecoveryCoreFile> BuildCoreManifest(string packageRoot)
        {
            List<OfficialRecoveryCoreFile> files;
            string code;
            return TryBuildCoreManifest(packageRoot, out files, out code) ? files : null;
        }

        internal static bool TryBuildCoreManifest(string packageRoot,
            out List<OfficialRecoveryCoreFile> files, out string code)
        {
            files = new List<OfficialRecoveryCoreFile>();
            code = "";
            try
            {
                if (string.IsNullOrWhiteSpace(packageRoot) || !Directory.Exists(packageRoot))
                {
                    code = "target_missing";
                    return false;
                }
                if (CoreScanTestHookForTests != null) CoreScanTestHookForTests(packageRoot);
                if (PathHasReparsePointChain(packageRoot))
                {
                    code = "reparse_point";
                    return false;
                }
                string rootFull = Path.GetFullPath(packageRoot).TrimEnd('\\', '/');
                if (rootFull.Length == 0 || !Directory.Exists(rootFull))
                {
                    code = "target_missing";
                    return false;
                }
                string bin = Path.Combine(rootFull, "bin");
                string serve = Path.Combine(rootFull, "serve");
                string tools = Path.Combine(rootFull, "tools");
                string scanCode;
                if (!AddCoreTree(rootFull, bin, "bin", files, false, out scanCode))
                {
                    code = scanCode;
                    return false;
                }
                if (!AddCoreTree(rootFull, serve, "serve", files, true, out scanCode))
                {
                    code = scanCode;
                    return false;
                }
                int toolsKind = GetPathKind(tools);
                if (toolsKind == -2)
                {
                    code = "reparse_point";
                    return false;
                }
                if (toolsKind < 0)
                {
                    code = "scan_failed";
                    return false;
                }
                if (toolsKind == 1)
                {
                    code = "core_invalid";
                    return false;
                }
                if (toolsKind == 2 &&
                    !AddCoreTree(rootFull, tools, "tools", files, true, out scanCode))
                {
                    code = scanCode;
                    return false;
                }
                for (int i = 0; i < DependencyFiles.Length; i++)
                {
                    string dep = Path.Combine(rootFull, DependencyFiles[i]);
                    int depKind = GetPathKind(dep);
                    if (depKind == -2)
                    {
                        code = "reparse_point";
                        return false;
                    }
                    if (depKind < 0)
                    {
                        code = "scan_failed";
                        return false;
                    }
                    if (depKind == 2)
                    {
                        code = "core_invalid";
                        return false;
                    }
                    if (depKind == 1)
                    {
                        if (PathHasReparsePointChain(dep) ||
                            !AddCoreFile(rootFull, dep, DependencyFiles[i], files))
                        {
                            code = PathHasReparsePointChain(dep) ? "reparse_point" : "core_unreadable";
                            return false;
                        }
                    }
                }
                listSortCore(files);
                bool hasExe = false;
                for (int i = 0; i < files.Count; i++)
                {
                    if (string.Equals(files[i].RelativePath, "bin/basalt.exe",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        hasExe = true;
                        break;
                    }
                }
                if (!hasExe)
                {
                    code = "core_invalid";
                    return false;
                }
                return files.Count > 0;
            }
            catch
            {
                code = "scan_failed";
                return false;
            }
        }

        private static void listSortCore(List<OfficialRecoveryCoreFile> list)
        {
            list.Sort(delegate(OfficialRecoveryCoreFile left, OfficialRecoveryCoreFile right)
            {
                return string.Compare(left.RelativePath, right.RelativePath, StringComparison.OrdinalIgnoreCase);
            });
        }

        // Layer-by-layer scan: every directory/file is checked for reparse
        // points before descending or hashing. We never follow a junction or
        // expand an unchecked tree first.
        private static bool AddCoreTree(string rootFull, string directory, string relativePrefix,
            List<OfficialRecoveryCoreFile> list, bool skipMutable, out string code)
        {
            code = "";
            try
            {
                int kind = GetPathKind(directory);
                if (kind == -2)
                {
                    code = "reparse_point";
                    return false;
                }
                if (kind != 2)
                {
                    code = "core_missing";
                    return false;
                }
                if (PathHasReparsePointChain(directory))
                {
                    code = "reparse_point";
                    return false;
                }
                string[] files = Directory.GetFiles(directory);
                for (int i = 0; i < files.Length; i++)
                {
                    string file = files[i];
                    int fileKind = GetPathKind(file);
                    if (fileKind == -2 || PathHasReparsePointChain(file))
                    {
                        code = "reparse_point";
                        return false;
                    }
                    if (fileKind != 1)
                    {
                        code = "scan_failed";
                        return false;
                    }
                    string relative = relativePrefix + "/" + Path.GetFileName(file);
                    if (skipMutable && IsMutableCorePath(relative)) continue;
                    if (!AddCoreFile(rootFull, file, relative, list))
                    {
                        code = "core_unreadable";
                        return false;
                    }
                }
                string[] dirs = Directory.GetDirectories(directory);
                for (int i = 0; i < dirs.Length; i++)
                {
                    string child = dirs[i];
                    int childKind = GetPathKind(child);
                    if (childKind == -2 || PathHasReparsePointChain(child))
                    {
                        code = "reparse_point";
                        return false;
                    }
                    if (childKind != 2)
                    {
                        code = "scan_failed";
                        return false;
                    }
                    string childRelative = relativePrefix + "/" + Path.GetFileName(child);
                    if (skipMutable && IsMutableCorePath(childRelative)) continue;
                    if (!AddCoreTree(rootFull, child, childRelative, list, skipMutable, out code))
                        return false;
                }
                return true;
            }
            catch
            {
                code = "scan_failed";
                return false;
            }
        }

        private static bool AddCoreFile(string rootFull, string file, string relative,
            List<OfficialRecoveryCoreFile> list)
        {
            try
            {
                string rel = OfficialRecoveryEvidenceStore.NormalizeRelative(relative);
                if (rel.Length == 0 || rel.StartsWith("/", StringComparison.Ordinal) ||
                    rel.Contains("..") || !PathIsInsideRoot(rootFull, file)) return false;
                if (GetPathKind(file) != 1 || PathHasReparsePointChain(file)) return false;
                var info = new FileInfo(file);
                if (!info.Exists) return false;
                long length = info.Length;
                string hash = EngineFileIdentity.HashFile(file);
                if (hash.Length != 64) return false;
                var after = new FileInfo(file);
                if (!after.Exists || after.Length != length ||
                    GetPathKind(file) != 1 || PathHasReparsePointChain(file)) return false;
                list.Add(new OfficialRecoveryCoreFile
                {
                    RelativePath = rel,
                    Size = length,
                    Sha256 = hash.ToLowerInvariant()
                });
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static int GetPathKind(string path)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) return -2;
                return (attributes & FileAttributes.Directory) != 0 ? 2 : 1;
            }
            catch (FileNotFoundException) { return 0; }
            catch (DirectoryNotFoundException) { return 0; }
            catch { return -1; }
        }

        private static bool PathHasReparsePointChain(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return true;
                string current = Path.GetFullPath(path);
                current = current.TrimEnd('\\', '/');
                while (!string.IsNullOrEmpty(current))
                {
                    bool exists = false;
                    FileAttributes attributes = 0;
                    try
                    {
                        attributes = File.GetAttributes(current);
                        exists = true;
                    }
                    catch (FileNotFoundException) { }
                    catch (DirectoryNotFoundException) { }
                    catch { return true; }
                    if (exists && (attributes & FileAttributes.ReparsePoint) != 0) return true;
                    string parent = Path.GetDirectoryName(current);
                    if (string.IsNullOrEmpty(parent) || parent.Length >= current.Length ||
                        string.Equals(parent, current, StringComparison.OrdinalIgnoreCase)) break;
                    current = parent;
                }
                return false;
            }
            catch
            {
                return true;
            }
        }

        private static bool PathIsInsideRoot(string root, string path)
        {
            try
            {
                string rootFull = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                string pathFull = Path.GetFullPath(path);
                return pathFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static EngineFileIdentity IdentityFromCore(string root,
            IList<OfficialRecoveryCoreFile> core, string relative)
        {
            var identity = new EngineFileIdentity();
            try
            {
                string rel = OfficialRecoveryEvidenceStore.NormalizeRelative(relative);
                OfficialRecoveryCoreFile found = null;
                for (int i = 0; core != null && i < core.Count; i++)
                {
                    if (core[i] != null && string.Equals(core[i].RelativePath, rel,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        found = core[i];
                        break;
                    }
                }
                if (found == null || !OfficialInstallCredentialStore.IsValidSha256(found.Sha256))
                    return identity;
                string path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                if (PathHasReparsePointChain(root) || PathHasReparsePointChain(path)) return identity;
                var info = new FileInfo(path);
                if (!info.Exists || info.Length != found.Size) return identity;
                identity.Path = info.FullName;
                identity.Exists = true;
                identity.Length = info.Length;
                identity.LastWriteTicks = info.LastWriteTimeUtc.Ticks;
                identity.Sha256 = found.Sha256.Trim().ToLowerInvariant();
            }
            catch
            {
                return new EngineFileIdentity();
            }
            return identity;
        }

        private static bool CoreExeMatchesSnapshot(string root,
            IList<OfficialRecoveryCoreFile> core, EngineFileIdentity snapshotIdentity)
        {
            try
            {
                if (snapshotIdentity == null || !snapshotIdentity.Exists ||
                    !OfficialInstallCredentialStore.IsValidSha256(snapshotIdentity.Sha256) ||
                    PathHasReparsePointChain(root)) return false;
                OfficialRecoveryCoreFile exe = null;
                for (int i = 0; core != null && i < core.Count; i++)
                {
                    if (string.Equals(core[i].RelativePath, "bin/basalt.exe",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        exe = core[i];
                        break;
                    }
                }
                if (exe == null || exe.Size != snapshotIdentity.Length ||
                    !string.Equals(exe.Sha256, snapshotIdentity.Sha256,
                        StringComparison.OrdinalIgnoreCase)) return false;
                string path = RuntimeLayout.Engine(root);
                if (PathHasReparsePointChain(path)) return false;
                var info = new FileInfo(path);
                return info.Exists && info.Length == snapshotIdentity.Length &&
                    info.LastWriteTimeUtc.Ticks == snapshotIdentity.LastWriteTicks;
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsMutableCorePath(string relativePath)
        {
            string rel = OfficialRecoveryEvidenceStore.NormalizeRelative(relativePath);
            string[] segments = rel.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                string segment = segments[i] ?? "";
                if (string.Equals(segment, "__pycache__", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(segment, "cache", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(segment, "logs", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(segment, "log", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(segment, "tmp", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(segment, "temp", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(segment, ".git", StringComparison.OrdinalIgnoreCase)) return true;
            }
            string name = segments.Length > 0 ? segments[segments.Length - 1] : "";
            string lower = name.ToLowerInvariant();
            if (lower == ".ds_store" || lower == "thumbs.db" || lower == "desktop.ini") return true;
            return lower.EndsWith(".pyc", StringComparison.Ordinal) ||
                lower.EndsWith(".pyo", StringComparison.Ordinal) ||
                lower.EndsWith(".log", StringComparison.Ordinal) ||
                lower.EndsWith(".tmp", StringComparison.Ordinal) ||
                lower.EndsWith(".bak", StringComparison.Ordinal) ||
                lower.EndsWith(".swp", StringComparison.Ordinal);
        }

        internal static List<OfficialRecoveryCoreFile> CloneCore(IList<OfficialRecoveryCoreFile> source)
        {
            var list = new List<OfficialRecoveryCoreFile>();
            if (source == null) return list;
            for (int i = 0; i < source.Count; i++)
            {
                OfficialRecoveryCoreFile item = source[i];
                if (item == null) continue;
                list.Add(new OfficialRecoveryCoreFile
                {
                    RelativePath = OfficialRecoveryEvidenceStore.NormalizeRelative(item.RelativePath),
                    Size = item.Size,
                    Sha256 = (item.Sha256 ?? "").Trim().ToLowerInvariant()
                });
            }
            list.Sort(delegate(OfficialRecoveryCoreFile left, OfficialRecoveryCoreFile right)
            {
                return string.Compare(left.RelativePath, right.RelativePath, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        internal static bool CoreEquals(IList<OfficialRecoveryCoreFile> left,
            IList<OfficialRecoveryCoreFile> right)
        {
            if (left == null || right == null || left.Count != right.Count) return false;
            if (ComputeCoreDigest(left) != ComputeCoreDigest(right)) return false;
            return true;
        }

        internal static string ComputeCoreDigest(IList<OfficialRecoveryCoreFile> files)
        {
            try
            {
                var sorted = CloneCore(files);
                var text = new StringBuilder();
                for (int i = 0; i < sorted.Count; i++)
                {
                    text.Append(sorted[i].RelativePath.ToLowerInvariant()).Append('|')
                        .Append(sorted[i].Size.ToString(CultureInfo.InvariantCulture)).Append('|')
                        .Append(sorted[i].Sha256.ToLowerInvariant()).Append('\n');
                }
                using (SHA256 sha = SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString()));
                    var hex = new StringBuilder(hash.Length * 2);
                    for (int i = 0; i < hash.Length; i++) hex.Append(hash[i].ToString("x2"));
                    return hex.ToString();
                }
            }
            catch
            {
                return "";
            }
        }

        private static string FirstCoreDifference(IList<OfficialRecoveryCoreFile> installed,
            IList<OfficialRecoveryCoreFile> expected)
        {
            var left = new Dictionary<string, OfficialRecoveryCoreFile>(StringComparer.OrdinalIgnoreCase);
            var right = new Dictionary<string, OfficialRecoveryCoreFile>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < installed.Count; i++) left[installed[i].RelativePath] = installed[i];
            for (int i = 0; i < expected.Count; i++) right[expected[i].RelativePath] = expected[i];
            foreach (KeyValuePair<string, OfficialRecoveryCoreFile> item in right)
            {
                OfficialRecoveryCoreFile found;
                if (!left.TryGetValue(item.Key, out found)) return "缺少 " + item.Key;
                if (found.Size != item.Value.Size ||
                    !string.Equals(found.Sha256, item.Value.Sha256, StringComparison.OrdinalIgnoreCase))
                    return "内容不一致 " + item.Key;
            }
            foreach (KeyValuePair<string, OfficialRecoveryCoreFile> item in left)
            {
                if (!right.ContainsKey(item.Key)) return "多出非官方核心文件 " + item.Key;
            }
            return installed.Count == expected.Count ? "" : "核心文件摘要不一致";
        }

        private static string NormalizeTag(string tag)
        {
            string value = (tag ?? "").Trim();
            if (value.Length == 0) return "";
            if (!value.StartsWith("v", StringComparison.OrdinalIgnoreCase)) value = "v" + value;
            else value = "v" + value.Substring(1);
            return value;
        }

        private static int exactCount(IList<OfficialRecoveryEvidenceEntry> entries)
        {
            return entries == null ? 0 : entries.Count;
        }

        private static string MakeTempRoot()
        {
            string path = Path.Combine(Path.GetTempPath(), "basalt-recovery-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        private static void TryDeleteDirectory(string path)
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

        private static OfficialRecoveryOutcome Cancelled()
        {
            return new OfficialRecoveryOutcome
            {
                Cancelled = true,
                Code = "cancelled",
                ErrorZh = "已取消官方版本验证，当前目录与设置未改动。",
                ErrorEn = "Official version verification was cancelled; nothing was changed."
            };
        }

        private static OfficialRecoveryOutcome NotCandidate()
        {
            return new OfficialRecoveryOutcome
            {
                NotCandidate = true,
                Code = "not_candidate",
                ErrorZh = "当前目录不是可验证的未认证官方候选（社区、冲突、探测失败或身份不明确的目录不会发起官方覆盖）。",
                ErrorEn = "This folder is not an eligible unauthenticated official candidate (community, conflicting, probe-failed or unclear folders are never overwritten)."
            };
        }

        private static bool RootMatchesSnapshot(string root, EngineChannelSnapshot snapshot)
        {
            if (snapshot == null) return false;
            string target = EngineChannelDetector.NormalizeRoot(root);
            string snapshotRoot = EngineChannelDetector.NormalizeRoot(snapshot.Root);
            return target.Length > 0 && snapshotRoot.Length > 0 &&
                string.Equals(target, snapshotRoot, StringComparison.OrdinalIgnoreCase);
        }

        private static OfficialRecoveryOutcome StaleTask()
        {
            return Fail("stale_task",
                "官方版本验证任务已过期（任务代次或当前引擎目录已变化），未写入任何内容，目录未改动。",
                "The official verification task is stale (task generation or current engine folder changed); nothing was written.",
                false, false);
        }

        private static OfficialRecoveryOutcome ReparseFailure()
        {
            return Fail("reparse_point",
                "当前引擎目录或其父目录包含重解析点、目录联接或符号链接，已停止官方身份验证；目录未改动。",
                "The engine folder or one of its parent folders contains a reparse point, junction or symbolic link; official verification stopped without changes.",
                false, false);
        }

        private static OfficialRecoveryOutcome TargetChanged()
        {
            return new OfficialRecoveryOutcome
            {
                Code = "target_changed",
                ErrorZh = "验证期间目标目录、exe 或核心文件发生变化，已停止提交；未写入官方凭据，请重新验证。",
                ErrorEn = "The target folder, exe or core files changed during verification; commit stopped and no credential was written. Verify again."
            };
        }

        private static OfficialRecoveryOutcome Mismatch(string code, string zh, string en)
        {
            return Fail(code, zh, en, false, true);
        }

        private static OfficialRecoveryOutcome Fail(string code, string zh, string en,
            bool temporary, bool mismatch, bool missingManifest = false)
        {
            return new OfficialRecoveryOutcome
            {
                Code = code,
                ErrorZh = zh,
                ErrorEn = en,
                Temporary = temporary,
                Mismatch = mismatch,
                MissingManifest = missingManifest
            };
        }
    }
}