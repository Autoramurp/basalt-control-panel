using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BasaltLauncher
{
    internal enum EngineChannelKind
    {
        Unknown,
        OfficialBlackwell,
        BasaltAda,
        BasaltRtx40,
        BasaltAmpere,
        BasaltAmpereNext
    }

    internal enum EngineChannelState
    {
        EmptyDirectory,
        InstalledUnconfirmed,
        Confirmed,
        Conflict,
        ProbeFailed
    }

    internal enum EngineEvidenceSource
    {
        VersionOutput,
        HelpOutput,
        InstallSourceRecord,
        VerifiedOfficialTrail,
        UserConfirmation,
        MarkerHint,
        ReadmeHint,
        PackageNameHint
    }

    internal enum EngineWriteKind
    {
        OfficialUpdate,
        CommunityUpdate,
        OfficialRepair,
        OnlineProvision,
        LocalImport,
        RuntimeEnvironment
    }

    /// <summary>Immutable identity of one engine executable on disk.</summary>
    internal sealed class EngineFileIdentity
    {
        private sealed class CachedDigest
        {
            internal long Length;
            internal long LastWriteTicks;
            internal long CreationTicks;
            internal long ChangeTicks;
            internal string Sha256 = "";
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileBasicInfo
        {
            internal long CreationTime;
            internal long LastAccessTime;
            internal long LastWriteTime;
            internal long ChangeTime;
            internal uint FileAttributes;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(
            Microsoft.Win32.SafeHandles.SafeFileHandle hFile, int infoClass,
            out FileBasicInfo info, uint size);

        private static readonly object HashCacheGate = new object();
        private static readonly Dictionary<string, CachedDigest> HashCache =
            new Dictionary<string, CachedDigest>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// NTFS change time advances on every write and on every explicit
        /// timestamp assignment, even when a replacement restores the old
        /// length and LastWriteTime. Including it keeps a same-size/same-time
        /// replacement from reusing a stale confirmation digest.
        /// </summary>
        private static bool TryReadChangeTicks(string path, out long changeTicks)
        {
            changeTicks = 0;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    FileBasicInfo info;
                    if (!GetFileInformationByHandleEx(stream.SafeFileHandle, 0, out info,
                        (uint)Marshal.SizeOf(typeof(FileBasicInfo))))
                    {
                        return false;
                    }
                    changeTicks = info.ChangeTime;
                    return changeTicks != 0;
                }
            }
            catch
            {
                return false;
            }
        }

        internal string Path = "";
        internal bool Exists;
        internal long Length;
        internal long LastWriteTicks;
        internal string Sha256 = "";

        internal static EngineFileIdentity Capture(string path)
        {
            var identity = new EngineFileIdentity();
            try
            {
                identity.Path = string.IsNullOrWhiteSpace(path) ? "" : System.IO.Path.GetFullPath(path);
                if (identity.Path.Length == 0 || !File.Exists(identity.Path))
                {
                    return identity;
                }
                var info = new FileInfo(identity.Path);
                identity.Exists = true;
                identity.Length = info.Length;
                identity.LastWriteTicks = info.LastWriteTimeUtc.Ticks;
                identity.Sha256 = HashFile(identity.Path);
            }
            catch
            {
                identity.Exists = false;
            }
            return identity;
        }

        /// <summary>
        /// Read-only channel inspection reuses the digest while path, length,
        /// write and creation timestamps are unchanged. Hashing the engine
        /// executable takes ~200 ms on a real install; every dialog and
        /// channel button refresh was paying that cost twice. Write
        /// verification still calls Capture()/FreshIdentity and re-hashes.
        /// </summary>
        internal static EngineFileIdentity CaptureCached(string path)
        {
            try
            {
                string full = string.IsNullOrWhiteSpace(path) ? "" : System.IO.Path.GetFullPath(path);
                if (full.Length == 0 || !File.Exists(full)) return Capture(path);
                var info = new FileInfo(full);
                long length = info.Length;
                long writeTicks = info.LastWriteTimeUtc.Ticks;
                long creationTicks = info.CreationTimeUtc.Ticks;
                long changeTicks;
                if (!TryReadChangeTicks(full, out changeTicks))
                {
                    return Capture(full);
                }
                lock (HashCacheGate)
                {
                    CachedDigest hit;
                    if (HashCache.TryGetValue(full, out hit) && hit.Length == length &&
                        hit.LastWriteTicks == writeTicks && hit.CreationTicks == creationTicks &&
                        hit.ChangeTicks == changeTicks && !string.IsNullOrEmpty(hit.Sha256))
                    {
                        return new EngineFileIdentity
                        {
                            Path = full,
                            Exists = true,
                            Length = length,
                            LastWriteTicks = writeTicks,
                            Sha256 = hit.Sha256
                        };
                    }
                }
                EngineFileIdentity fresh = Capture(full);
                long changeAfter;
                if (fresh.Exists && fresh.Length == length &&
                    fresh.LastWriteTicks == writeTicks &&
                    TryReadChangeTicks(full, out changeAfter) && changeAfter == changeTicks &&
                    !string.IsNullOrEmpty(fresh.Sha256))
                {
                    lock (HashCacheGate)
                    {
                        if (HashCache.Count >= 16) HashCache.Clear();
                        HashCache[full] = new CachedDigest
                        {
                            Length = length,
                            LastWriteTicks = writeTicks,
                            CreationTicks = creationTicks,
                            ChangeTicks = changeTicks,
                            Sha256 = fresh.Sha256
                        };
                    }
                }
                return fresh;
            }
            catch
            {
                return Capture(path);
            }
        }

        internal static string HashFile(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sha = SHA256.Create())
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
            catch
            {
                return "";
            }
        }

        internal static string HashText(string text)
        {
            try
            {
                using (var sha = SHA256.Create())
                {
                    byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
                    var builder = new StringBuilder();
                    for (int i = 0; i < 6 && i < bytes.Length; i++)
                    {
                        builder.Append(bytes[i].ToString("x2"));
                    }
                    return builder.ToString();
                }
            }
            catch
            {
                return "000000000000";
            }
        }

        internal bool SameFileIdentity(EngineFileIdentity other)
        {
            return other != null && Exists && other.Exists &&
                Length == other.Length &&
                LastWriteTicks == other.LastWriteTicks &&
                string.Equals(Sha256, other.Sha256, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal sealed class EngineEvidence
    {
        internal EngineEvidenceSource Source;
        internal EngineChannelKind Channel;
        internal string Value = "";
        internal string Detail = "";
        internal bool Strong;
    }

    internal sealed class EngineChannelSnapshot
    {
        internal string Root = "";
        internal string ExePath = "";
        internal EngineFileIdentity Identity = new EngineFileIdentity();
        internal EngineChannelKind Kind = EngineChannelKind.Unknown;
        internal EngineChannelKind HintKind = EngineChannelKind.Unknown;
        internal EngineChannelState State = EngineChannelState.EmptyDirectory;
        internal string RawVersion = "";
        internal string CompatibleVersion = "";
        internal string UpstreamBaseline = "";
        internal string ConflictReason = "";
        internal string ProbeFailure = "";
        internal bool ProbeMissingDependency;
        internal bool ProbeAttempted;
        internal bool ProbeSucceeded;
        internal string ProbeVersion = "";
        internal readonly List<EngineChannelKind> ProbeOutputChannels = new List<EngineChannelKind>();
        internal bool RootExists;
        internal bool HasEngine;
        internal string Authentication = "none";
        internal string SourceRepository = "";
        internal string SourceTag = "";
        internal string SourceAsset = "";
        internal string SourceAssetSha256 = "";
        internal string SourceInstalledAt = "";
        internal readonly List<EngineEvidence> Evidence = new List<EngineEvidence>();

        internal bool IsOfficial
        {
            get { return Kind == EngineChannelKind.OfficialBlackwell; }
        }

        internal bool IsCommunity
        {
            get { return IsCommunityKind(Kind); }
        }

        internal static bool IsCommunityKind(EngineChannelKind kind)
        {
            return kind == EngineChannelKind.BasaltAda || kind == EngineChannelKind.BasaltRtx40 ||
                kind == EngineChannelKind.BasaltAmpere || kind == EngineChannelKind.BasaltAmpereNext;
        }

        internal string RequiredSm
        {
            get
            {
                if (Kind == EngineChannelKind.BasaltAmpereNext) return "sm_86 / sm_89";
                return Kind == EngineChannelKind.BasaltAmpere ? "sm_86" : "sm_89";
            }
        }

        internal bool IsConfirmed
        {
            get { return State == EngineChannelState.Confirmed; }
        }

        internal bool IsEmptyDirectory
        {
            get { return State == EngineChannelState.EmptyDirectory; }
        }

        internal bool OfficialAuthenticated
        {
            get
            {
                return IsConfirmed && IsOfficial && Authentication == "official-record";
            }
        }

        internal bool AllowsOfficialOverwrite
        {
            get { return OfficialAuthenticated && string.IsNullOrEmpty(ConflictReason); }
        }

        internal string ChannelKey
        {
            get
            {
                switch (Kind)
                {
                    case EngineChannelKind.OfficialBlackwell: return "official";
                    case EngineChannelKind.BasaltAda: return "ada";
                    case EngineChannelKind.BasaltAmpere: return "ampere";
                    case EngineChannelKind.BasaltAmpereNext: return "ampere-next";
                    case EngineChannelKind.BasaltRtx40: return "rtx40";
                    default: return "unknown";
                }
            }
        }

        internal string LabelZh
        {
            get
            {
                switch (Kind)
                {
                    case EngineChannelKind.OfficialBlackwell: return "官方 Basalt";
                    case EngineChannelKind.BasaltAda: return "Basalt-Ada";
                    case EngineChannelKind.BasaltAmpere: return "Basalt-Ampere";
                    case EngineChannelKind.BasaltAmpereNext: return "Basalt-Ampere-Next";
                    case EngineChannelKind.BasaltRtx40: return "Basalt-RTX40";
                    default: return "未确认引擎";
                }
            }
        }

        internal string LabelEn
        {
            get
            {
                switch (Kind)
                {
                    case EngineChannelKind.OfficialBlackwell: return "Official Basalt";
                    case EngineChannelKind.BasaltAda: return "Basalt-Ada";
                    case EngineChannelKind.BasaltAmpere: return "Basalt-Ampere";
                    case EngineChannelKind.BasaltAmpereNext: return "Basalt-Ampere-Next";
                    case EngineChannelKind.BasaltRtx40: return "Basalt-RTX40";
                    default: return "Unconfirmed engine";
                }
            }
        }

        internal static string KindLabel(EngineChannelKind kind)
        {
            switch (kind)
            {
                case EngineChannelKind.OfficialBlackwell: return "官方 Basalt";
                case EngineChannelKind.BasaltAda: return "Basalt-Ada";
                case EngineChannelKind.BasaltAmpere: return "Basalt-Ampere";
                case EngineChannelKind.BasaltAmpereNext: return "Basalt-Ampere-Next";
                case EngineChannelKind.BasaltRtx40: return "Basalt-RTX40";
                default: return "未确认";
            }
        }

        internal static string KindKey(EngineChannelKind kind)
        {
            switch (kind)
            {
                case EngineChannelKind.OfficialBlackwell: return "official";
                case EngineChannelKind.BasaltAda: return "ada";
                case EngineChannelKind.BasaltAmpere: return "ampere";
                case EngineChannelKind.BasaltAmpereNext: return "ampere-next";
                case EngineChannelKind.BasaltRtx40: return "rtx40";
                default: return "unknown";
            }
        }

        internal static EngineChannelKind ParseKey(string value)
        {
            string text = (value ?? "").Trim().ToLowerInvariant();
            if (text == "official" || text == "officialblackwell") return EngineChannelKind.OfficialBlackwell;
            if (text == "ampere-next" || text == "amperenext" || text == "basaltamperenext" || text == "basalt-ampere-next") return EngineChannelKind.BasaltAmpereNext;
            if (text == "ampere" || text == "basaltampere" || text == "basalt-ampere") return EngineChannelKind.BasaltAmpere;
            if (text == "ada" || text == "basaltada" || text == "basalt-ada") return EngineChannelKind.BasaltAda;
            if (text == "rtx40" || text == "basaltrtx40" || text == "basalt-rtx40") return EngineChannelKind.BasaltRtx40;
            return EngineChannelKind.Unknown;
        }

        internal string DisplayVersion
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(RawVersion)) return RawVersion;
                if (IsOfficial && !string.IsNullOrWhiteSpace(CompatibleVersion)) return "v" + CompatibleVersion.TrimStart('v', 'V');
                if (IsOfficial && !string.IsNullOrWhiteSpace(SourceTag)) return SourceTag;
                if (IsCommunity && !string.IsNullOrWhiteSpace(SourceTag)) return SourceTag;
                return "";
            }
        }

        /// <summary>
        /// Confirmed or explicit pack-format capability per channel. Official
        /// keeps the historical 0.8.0 threshold for v3. Ada carries the
        /// upstream 0.8.0 build baseline; RTX40 uses an independent version
        /// series and has no confirmed v3 support.
        /// </summary>
        internal bool SupportsPackVersion(int version, out string reasonZh, out string reasonEn)
        {
            reasonZh = "";
            reasonEn = "";
            if (version <= 2)
            {
                return true;
            }
            if (version != 3)
            {
                reasonZh = "仅支持 BASALTMF v2/v3 模型。";
                reasonEn = "Only BASALTMF v2/v3 model packs are supported.";
                return false;
            }
            if (Kind == EngineChannelKind.OfficialBlackwell || Kind == EngineChannelKind.Unknown)
            {
                string numeric = CompatibleVersion;
                if (string.IsNullOrWhiteSpace(numeric) && IsOfficial)
                {
                    numeric = SourceTag;
                }
                if (string.IsNullOrWhiteSpace(numeric))
                {
                    numeric = RawVersion;
                }
                Version parsed;
                if (!TryParseSemver(numeric, out parsed) || parsed.CompareTo(new Version(0, 8, 0)) < 0)
                {
                    reasonZh = "BASALTMF v3 需要 Basalt 0.8.0 或更高版本。";
                    reasonEn = "BASALTMF v3 requires Basalt 0.8.0 or newer.";
                    return false;
                }
                return true;
            }
            if (Kind == EngineChannelKind.BasaltAmpereNext)
            {
                return true;
            }
            if (Kind == EngineChannelKind.BasaltAda || Kind == EngineChannelKind.BasaltAmpere)
            {
                // Ada and Ampere version macros derive from its upstream Basalt release.
                // Never assume 0.8.0 for an unknown or older v0.7.3-ada.x
                // build: only an actually extracted baseline >= 0.8.0 allows v3.
                Version parsed;
                string baseline = ResolveUpstreamBaseline();
                if (TryParseSemver(baseline, out parsed) && parsed.CompareTo(new Version(0, 8, 0)) >= 0)
                {
                    return true;
                }
                reasonZh = "当前构建尚未确认支持该模型格式（BASALTMF v3）。";
                reasonEn = "This build is not confirmed to support this model pack format (BASALTMF v3).";
                return false;
            }
            reasonZh = "当前构建尚未确认支持该模型格式（BASALTMF v3）。";
            reasonEn = "This build is not confirmed to support this model pack format (BASALTMF v3).";
            return false;
        }

        internal static bool TryParseSemver(string text, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            Match match = Regex.Match(text.Trim(), @"^[vV]?(\d+(?:\.\d+){0,3})");
            if (!match.Success) return false;
            string numeric = match.Groups[1].Value;
            int dots = 0;
            foreach (char c in numeric) if (c == '.') dots++;
            while (dots < 2)
            {
                numeric += ".0";
                dots++;
            }
            return Version.TryParse(numeric, out version);
        }

        /// <summary>
        /// Numeric upstream baseline for Ada and Ampere extracted from verified
        /// evidence only (source record tag/version, probe output or a
        /// previously derived baseline). Unknown stays empty and is refused.
        /// </summary>
        internal string ResolveUpstreamBaseline()
        {
            string[] candidates = { UpstreamBaseline, CompatibleVersion, RawVersion, SourceTag };
            for (int i = 0; i < candidates.Length; i++)
            {
                Version parsed;
                if (!TryParseSemver(candidates[i], out parsed)) continue;
                return parsed.Major.ToString(CultureInfo.InvariantCulture) + "." +
                    parsed.Minor.ToString(CultureInfo.InvariantCulture) + "." +
                    parsed.Build.ToString(CultureInfo.InvariantCulture);
            }
            return "";
        }

        /// <summary>Single sanitized line for diagnostics.</summary>
        internal string DiagnosticSummary()
        {
            string version = SanitizeLine(DisplayVersion, 48);
            if (version.Length > 0 && (version[0] == 'v' || version[0] == 'V') == false &&
                version[0] >= '0' && version[0] <= '9')
            {
                version = "v" + version;
            }
            var text = new StringBuilder();
            text.Append("root=").Append(SanitizeLine(Root, 120));
            text.Append("; channel=").Append(ChannelKey);
            text.Append("; state=").Append(State.ToString());
            text.Append("; version=").Append(version.Length == 0 ? "-" : version);
            if (!string.IsNullOrWhiteSpace(UpstreamBaseline))
            {
                text.Append("; upstream=").Append(UpstreamBaseline);
            }
            text.Append("; auth=").Append(Authentication);
            text.Append("; evidence=");
            for (int i = 0; i < Evidence.Count && i < 4; i++)
            {
                if (i > 0) text.Append(",");
                text.Append(Evidence[i].Source.ToString()).Append(":").Append(Evidence[i].Channel.ToString());
            }
            if (!string.IsNullOrWhiteSpace(ConflictReason))
            {
                text.Append("; conflict=").Append(SanitizeLine(ConflictReason, 80));
            }
            if (!string.IsNullOrWhiteSpace(ProbeFailure))
            {
                text.Append("; probe=").Append(SanitizeLine(ProbeFailure, 80));
            }
            return SanitizeLine(text.ToString(), 360);
        }

        internal static string SanitizeLine(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var text = new StringBuilder(Math.Min(value.Length, maxLength));
            foreach (char c in value)
            {
                if (text.Length >= maxLength) break;
                if (c == '\r' || c == '\n' || c == '\t') text.Append(' ');
                else if (char.IsControl(c)) continue;
                else text.Append(c);
            }
            return text.ToString().Trim();
        }
    }

    internal sealed class EngineProbeResult
    {
        internal bool Started;
        internal bool TimedOut;
        internal bool ExitOk;
        internal int ExitCode;
        internal string StdOut = "";
        internal string StdErr = "";
        internal string FailureZh = "";
        internal string FailureEn = "";
        internal string LoaderError = "";

        internal string Combined
        {
            get { return (StdOut ?? "") + "\n" + (StdErr ?? ""); }
        }
    }

    internal sealed class EngineDetectionOptions
    {
        internal bool AllowProbe;
        internal string HintName = "";
        internal bool FreshIdentity { get; set; }
        internal bool IgnoreUserConfirmation { get; set; }
    }

    internal sealed class EngineUpdatePolicy
    {
        internal bool AllowOfficialCheck;
        internal bool AllowOfficialOverwrite;
        internal bool AllowOfficialRepair;
        internal bool AllowAutomatic;
        internal string ReasonZh = "";
        internal string ReasonEn = "";
        internal string MigrationZh = "";
        internal string MigrationEn = "";
    }

    internal sealed class EngineChannelRejectedException : InvalidOperationException
    {
        internal EngineChannelRejectedException(string message) : base(message) { }
    }

    /// <summary>
    /// Authorization record for an official Basalt installation. It lives in
    /// the console's own data directory, outside the engine target, and is
    /// written only after the signed release pipeline has verified the
    /// package and committed the engine files. A target folder (or a ZIP
    /// extracted into it) can never authorize official overwrite by itself.
    /// </summary>
    internal sealed class OfficialInstallCredential
    {
        internal string Root = "";
        internal WindowsArchitectureKind Architecture = WindowsArchitectureKind.Unknown;
        internal string Version = "";
        internal string Tag = "";
        internal string AssetSha256 = "";
        internal string ExeSha256 = "";
        internal string InstalledAt = "";
    }

    internal static class OfficialInstallCredentialStore
    {
        private static readonly object Gate = new object();

        internal static string StorePath
        {
            get { return LauncherStorage.OfficialCredentialWritePath; }
        }

        internal static string NormalizeRootKey(string root)
        {
            return EngineChannelDetector.NormalizeRoot(root).ToLowerInvariant();
        }

        internal static string NormalizeVersionKey(string version)
        {
            string value = (version ?? "").Trim();
            if (value.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                value = value.Substring(1);
            return value.ToLowerInvariant();
        }

        internal static bool IsValidSha256(string value)
        {
            return !string.IsNullOrWhiteSpace(value) && value.Trim().Length == 64 &&
                Regex.IsMatch(value.Trim(), "^[0-9a-fA-F]{64}$");
        }

        internal static List<OfficialInstallCredential> ReadAll()
        {
            var list = new List<OfficialInstallCredential>();
            try
            {
                string file = StorePath;
                if (!File.Exists(file)) return list;
                string[] lines;
                try { lines = File.ReadAllLines(file, Encoding.UTF8); }
                catch { return list; }
                foreach (string raw in lines)
                {
                    string line = (raw ?? "").Trim();
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                    string[] parts = line.Split('\t');
                    if (parts.Length < 7) continue;
                    WindowsArchitectureKind arch;
                    if (!Enum.TryParse(parts[1], true, out arch)) continue;
                    var cred = new OfficialInstallCredential
                    {
                        Root = parts[0].Trim(),
                        Architecture = arch,
                        Version = parts[2].Trim(),
                        Tag = parts[3].Trim(),
                        AssetSha256 = parts[4].Trim().ToLowerInvariant(),
                        ExeSha256 = parts[5].Trim().ToLowerInvariant(),
                        InstalledAt = parts[6].Trim()
                    };
                    if (cred.Root.Length == 0 || !IsValidSha256(cred.AssetSha256) ||
                        !IsValidSha256(cred.ExeSha256)) continue;
                    list.Add(cred);
                }
            }
            catch
            {
            }
            return list;
        }

        private static void WriteAllLocked(List<OfficialInstallCredential> records)
        {
            string file = StorePath;
            string directory = Path.GetDirectoryName(file);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            var text = new StringBuilder();
            text.Append("# Basalt Control Panel official install credentials v1\n");
            text.Append("# Written only after verified official package commit; outside engine folders.\n");
            for (int i = 0; i < records.Count; i++)
            {
                OfficialInstallCredential cred = records[i];
                if (cred == null || cred.Root.Length == 0) continue;
                text.Append(SanitizeField(cred.Root)).Append('\t')
                    .Append(cred.Architecture.ToString()).Append('\t')
                    .Append(SanitizeField(cred.Version)).Append('\t')
                    .Append(SanitizeField(cred.Tag)).Append('\t')
                    .Append(cred.AssetSha256).Append('\t')
                    .Append(cred.ExeSha256).Append('\t')
                    .Append(SanitizeField(cred.InstalledAt)).Append('\n');
            }
            string temp = file + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, text.ToString(), new UTF8Encoding(false));
            try
            {
                if (File.Exists(file))
                {
                    try { File.Replace(temp, file, null); }
                    catch { File.Copy(temp, file, true); File.Delete(temp); }
                }
                else
                {
                    File.Move(temp, file);
                }
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        private static string SanitizeField(string value)
        {
            return (value ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        internal static bool TryGet(string root, out OfficialInstallCredential credential)
        {
            credential = null;
            string key = NormalizeRootKey(root);
            if (key.Length == 0) return false;
            List<OfficialInstallCredential> all = ReadAll();
            for (int i = 0; i < all.Count; i++)
            {
                if (string.Equals(NormalizeRootKey(all[i].Root), key, StringComparison.OrdinalIgnoreCase))
                {
                    credential = all[i];
                    return true;
                }
            }
            return false;
        }

        internal static void Register(string root, WindowsArchitectureKind architecture,
            string version, string tag, string assetSha256, string exeSha256)
        {
            string normalizedRoot = EngineChannelDetector.NormalizeRoot(root);
            string rootKey = NormalizeRootKey(normalizedRoot);
            string versionKey = NormalizeVersionKey(version);
            string asset = (assetSha256 ?? "").Trim().ToLowerInvariant();
            string exe = (exeSha256 ?? "").Trim().ToLowerInvariant();
            if (rootKey.Length == 0 || (architecture != WindowsArchitectureKind.X64 &&
                architecture != WindowsArchitectureKind.Arm64) || versionKey.Length == 0 ||
                !IsValidSha256(asset) || !IsValidSha256(exe))
            {
                throw new InvalidOperationException("官方安装凭据字段不完整，已拒绝登记");
            }
            lock (Gate)
            {
                List<OfficialInstallCredential> all = ReadAll();
                all.RemoveAll(delegate(OfficialInstallCredential item)
                {
                    return item != null && string.Equals(NormalizeRootKey(item.Root), rootKey,
                        StringComparison.OrdinalIgnoreCase);
                });
                all.Add(new OfficialInstallCredential
                {
                    Root = normalizedRoot,
                    Architecture = architecture,
                    Version = EngineChannelSnapshot.SanitizeLine(versionKey, 64),
                    Tag = EngineChannelSnapshot.SanitizeLine(tag, 80),
                    AssetSha256 = asset,
                    ExeSha256 = exe,
                    InstalledAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ",
                        CultureInfo.InvariantCulture)
                });
                WriteAllLocked(all);
            }
        }

        internal static void Remove(string root)
        {
            string rootKey = NormalizeRootKey(root);
            if (rootKey.Length == 0) return;
            lock (Gate)
            {
                List<OfficialInstallCredential> all = ReadAll();
                int removed = all.RemoveAll(delegate(OfficialInstallCredential item)
                {
                    return item != null && string.Equals(NormalizeRootKey(item.Root), rootKey,
                        StringComparison.OrdinalIgnoreCase);
                });
                if (removed > 0) WriteAllLocked(all);
            }
        }

        internal static void Restore(string root, OfficialInstallCredential previous)
        {
            if (previous == null) Remove(root);
            else Register(root, previous.Architecture, previous.Version, previous.Tag,
                previous.AssetSha256, previous.ExeSha256);
        }

        internal static bool Matches(string root, WindowsArchitectureKind expectedArchitecture,
            EngineFileIdentity identity, string recordVersion, string recordTag,
            string recordAssetSha256, out OfficialInstallCredential credential)
        {
            credential = null;
            if (identity == null || !identity.Exists || !IsValidSha256(identity.Sha256)) return false;
            OfficialInstallCredential found;
            if (!TryGet(root, out found) || found == null) return false;
            if (found.Architecture != expectedArchitecture) return false;
            if (!string.Equals(found.ExeSha256, identity.Sha256, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.Equals(found.AssetSha256, (recordAssetSha256 ?? "").Trim(),
                    StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.Equals(NormalizeVersionKey(found.Version), NormalizeVersionKey(recordVersion),
                    StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.Equals((found.Tag ?? "").Trim(), (recordTag ?? "").Trim(),
                    StringComparison.OrdinalIgnoreCase))
                return false;
            credential = found;
            return true;
        }
    }

    /// <summary>
    /// Read-only channel identification, per-root user confirmation, update
    /// policy, write guards and one-shot operation tokens. Nothing here writes
    /// into an engine root except the explicit installation-source record.
    /// </summary>
    internal static class EngineChannelDetector
    {
        internal const string SourceRecordName = ".basalt-engine-source";
        private const int ProbeMaxChars = 65536;
        private const int HintFileMaxBytes = 8192;
        private const int VersionTimeoutMs = 4000;

        private static readonly Regex VersionPattern = new Regex(
            @"(?:Basalt[\s_-]*(?:RTX[\s_-]?40|Ampere[\s_-]*Next)[\s_-]*)?[vV]?\d+\.\d+(?:\.\d+)?(?:[-+][A-Za-z0-9]+(?:[._-][A-Za-z0-9]+)*)?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static string NormalizeRoot(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return "";
            try
            {
                string full = Path.GetFullPath(root.Trim().Trim('"'));
                if (full.Length > 3) full = full.TrimEnd('\\', '/');
                return full;
            }
            catch
            {
                return root.Trim();
            }
        }

        internal static bool IsDirectoryEmpty(string root)
        {
            try
            {
                string full = NormalizeRoot(root);
                if (full.Length == 0 || !Directory.Exists(full)) return true;
                return Directory.GetFileSystemEntries(full).Length == 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Before commit an online provisioning target may contain only the
        /// launcher-managed .basalt-runtime folder created while preparing the
        /// Python/CUDA environment. Any engine or user entry still means the
        /// folder is no longer a clean provisioning target.
        /// </summary>
        internal static bool IsProvisionTargetClean(string root)
        {
            try
            {
                string full = NormalizeRoot(root);
                if (full.Length == 0) return false;
                if (!Directory.Exists(full)) return true;
                string runtimeRoot = Path.GetFullPath(RuntimeEnvironment.RuntimeRoot(full))
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                foreach (string entry in Directory.GetFileSystemEntries(full))
                {
                    if (!Directory.Exists(entry)) return false;
                    string entryPath = Path.GetFullPath(entry)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (!string.Equals(entryPath, runtimeRoot, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static EngineChannelSnapshot Detect(string root, bool allowProbe)
        {
            return Detect(root, new EngineDetectionOptions { AllowProbe = allowProbe });
        }

        internal static EngineChannelSnapshot Detect(string root, EngineDetectionOptions options)
        {
            options = options ?? new EngineDetectionOptions();
            var snapshot = new EngineChannelSnapshot();
            snapshot.Root = NormalizeRoot(root);
            snapshot.RootExists = snapshot.Root.Length > 0 && Directory.Exists(snapshot.Root);
            snapshot.ExePath = snapshot.Root.Length == 0 ? "" : RuntimeLayout.Engine(snapshot.Root);
            snapshot.HasEngine = snapshot.ExePath.Length > 0 && File.Exists(snapshot.ExePath);
            if (!snapshot.HasEngine)
            {
                snapshot.Identity = options.FreshIdentity
                    ? EngineFileIdentity.Capture(snapshot.ExePath)
                    : EngineFileIdentity.CaptureCached(snapshot.ExePath);
                snapshot.State = snapshot.RootExists && !IsDirectoryEmpty(snapshot.Root)
                    ? EngineChannelState.InstalledUnconfirmed
                    : EngineChannelState.EmptyDirectory;
                string nameHint = (options.HintName ?? "") + " " + Path.GetFileName(snapshot.Root);
                snapshot.HintKind = ClassifyHintText(nameHint);
                return snapshot;
            }

            snapshot.Identity = options.FreshIdentity
                ? EngineFileIdentity.Capture(snapshot.ExePath)
                : EngineFileIdentity.CaptureCached(snapshot.ExePath);
            var strongKinds = new List<EngineChannelKind>();
            bool strongConflict = false;
            var strongSources = new Dictionary<EngineChannelKind, EngineEvidenceSource>();

            // 1. Trusted installation source record bound to the exe digest.
            string recordChannel, recordVersion, recordRepo, recordTag, recordAsset, recordAssetSha, recordInstalledAt;
            bool recordValid = TryReadSourceRecord(snapshot.Root, snapshot.Identity, out recordChannel,
                out recordVersion, out recordRepo, out recordTag, out recordAsset, out recordAssetSha, out recordInstalledAt);
            if (recordValid)
            {
                EngineChannelKind kind = EngineChannelSnapshot.ParseKey(recordChannel);
                if (kind == EngineChannelKind.OfficialBlackwell)
                {
                    // Official overwrite qualification is never proven by the
                    // target folder itself: the record must match the console's
                    // independent credential written after a verified official
                    // commit, and the executable must still match its PE class.
                    OfficialInstallCredential credential;
                    bool credentialMatches = OfficialInstallCredentialStore.Matches(
                        snapshot.Root, WindowsArchitecture.CurrentOs, snapshot.Identity,
                        recordVersion, recordTag, recordAssetSha, out credential) &&
                        WindowsArchitecture.PeArchitecture(snapshot.ExePath) == credential.Architecture;
                    if (!credentialMatches)
                    {
                        snapshot.Evidence.Add(new EngineEvidence
                        {
                            Source = EngineEvidenceSource.InstallSourceRecord,
                            Channel = EngineChannelKind.OfficialBlackwell,
                            Value = "unverified",
                            Detail = "目标目录内的来源记录缺少匹配的官方安装凭据",
                            Strong = false
                        });
                        recordValid = false;
                    }
                }
            }
            if (recordValid)
            {
                EngineChannelKind kind = EngineChannelSnapshot.ParseKey(recordChannel);
                snapshot.SourceRepository = recordRepo;
                snapshot.SourceTag = recordTag;
                snapshot.SourceAsset = recordAsset;
                snapshot.SourceAssetSha256 = recordAssetSha;
                snapshot.SourceInstalledAt = recordInstalledAt;
                if (kind != EngineChannelKind.Unknown)
                {
                    AddStrong(snapshot, strongKinds, strongSources, kind, EngineEvidenceSource.InstallSourceRecord,
                        recordTag.Length > 0 ? recordTag : recordChannel, "exe sha256 matched", ref strongConflict);
                    snapshot.Authentication = kind == EngineChannelKind.OfficialBlackwell
                        ? "official-record" : "community-record";
                }
            }

            // 3. Bounded probe (never called from directory pickers / UI refresh).
            if (options.AllowProbe)
            {
                snapshot.ProbeAttempted = true;
                EngineProbeResult probe = ProbeVersion(snapshot.ExePath, snapshot.Root,
                    RuntimeEnvironment.Python(snapshot.Root));
                if (!probe.Started || probe.TimedOut || !probe.ExitOk)
                {
                    snapshot.ProbeMissingDependency = !probe.Started
                        ? false : !string.IsNullOrEmpty(probe.LoaderError);
                    snapshot.ProbeFailure = probe.TimedOut
                        ? "探测超时"
                        : (!probe.Started ? "无法启动引擎"
                            : !string.IsNullOrEmpty(probe.LoaderError) ? probe.LoaderError
                            : "退出码 " + probe.ExitCode);
                }
                else
                {
                    string output = probe.Combined;
                    string probeRaw = ExtractRawVersion(output);
                    string probeNumeric = ExtractNumericVersion(output);
                    snapshot.ProbeVersion = probeRaw.Length > 0 ? probeRaw : probeNumeric;
                    snapshot.RawVersion = probeRaw;
                    snapshot.CompatibleVersion = probeNumeric;
                    List<EngineChannelKind> kinds = ClassifyOutputChannels(output);
                    snapshot.ProbeOutputChannels.AddRange(kinds);
                    if (string.IsNullOrWhiteSpace(probeNumeric) ||
                        string.IsNullOrWhiteSpace(snapshot.ProbeVersion))
                    {
                        snapshot.ProbeSucceeded = false;
                        snapshot.ProbeFailure = "未输出可用版本";
                    }
                    else
                    {
                        snapshot.ProbeSucceeded = true;
                    }
                    if (kinds.Count > 1)
                    {
                        strongConflict = true;
                        snapshot.Evidence.Add(new EngineEvidence
                        {
                            Source = EngineEvidenceSource.VersionOutput,
                            Channel = kinds[0],
                            Value = EngineChannelSnapshot.SanitizeLine(snapshot.RawVersion, 48),
                            Detail = "版本输出包含互相矛盾的渠道标记",
                            Strong = true
                        });
                    }
                    else if (kinds.Count == 1)
                    {
                        EngineEvidenceSource source = EngineEvidenceSource.VersionOutput;
                        AddStrong(snapshot, strongKinds, strongSources, kinds[0], source,
                            EngineChannelSnapshot.SanitizeLine(snapshot.RawVersion, 48), "", ref strongConflict);
                    }
                    if (kinds.Count == 0 && snapshot.RawVersion.Length > 0)
                    {
                        // Plain numeric output is not proof of any channel. Ask
                        // --help only for explicit brand text; flags are merely
                        // corroboration and never classify a channel alone.
                        EngineProbeResult help = ProbeHelpLimited(snapshot.ExePath, snapshot.Root,
                            RuntimeEnvironment.Python(snapshot.Root));
                        if (help.Started && help.ExitOk && !help.TimedOut)
                        {
                            string head = help.StdOut ?? "";
                            if (head.Length > 1024) head = head.Substring(0, 1024);
                            List<EngineChannelKind> helpKinds = ClassifyOutputChannels(head);
                            if (helpKinds.Count > 1)
                            {
                                strongConflict = true;
                            }
                            else if (helpKinds.Count == 1)
                            {
                                AddStrong(snapshot, strongKinds, strongSources, helpKinds[0],
                                    EngineEvidenceSource.HelpOutput, "help output", "", ref strongConflict);
                            }
                        }
                    }
                }
            }

            // 4. Weak hints: markers, README, directory / package names.
            var hintKinds = new List<EngineChannelKind>();
            AddHint(snapshot, hintKinds, EngineEvidenceSource.MarkerHint, ScanMarkerHints(snapshot.Root));
            AddHint(snapshot, hintKinds, EngineEvidenceSource.ReadmeHint, ScanReadmeHints(snapshot.Root));
            string nameText = (options.HintName ?? "") + " " + Path.GetFileName(snapshot.Root);
            EngineChannelKind nameKind = ClassifyHintText(nameText);
            if (nameKind != EngineChannelKind.Unknown)
            {
                AddHint(snapshot, hintKinds, EngineEvidenceSource.PackageNameHint,
                    EngineChannelSnapshot.KindKey(nameKind));
            }

            // 5. Saved user confirmation tied to this root and exe identity.
            string savedVersion = "";
            EngineChannelKind saved = options.IgnoreUserConfirmation
                ? EngineChannelKind.Unknown
                : ReadSavedChannelChoice(snapshot.Root, snapshot.Identity, out savedVersion);
            if (saved != EngineChannelKind.Unknown)
            {
                snapshot.Evidence.Add(new EngineEvidence
                {
                    Source = EngineEvidenceSource.UserConfirmation,
                    Channel = saved,
                    Value = EngineChannelSnapshot.KindKey(saved),
                    Strong = false
                });
            }

            if (snapshot.RawVersion.Length == 0 && recordValid && recordVersion.Length > 0)
            {
                snapshot.RawVersion = EngineChannelSnapshot.SanitizeLine(recordVersion, 48);
            }
            if (snapshot.CompatibleVersion.Length == 0 && recordValid && recordVersion.Length > 0)
            {
                snapshot.CompatibleVersion = ExtractNumericVersion(recordVersion);
            }
            if (saved != EngineChannelKind.Unknown && !string.IsNullOrWhiteSpace(savedVersion))
            {
                // A channel confirmation bound to this exact exe records the
                // version observed by the latest real probe (or explicitly
                // verified source metadata). It outranks an older source tag
                // so a stale label cannot grant v3 support to a 0.7.3 build.
                string savedNumeric = ExtractNumericVersion(savedVersion);
                if (savedNumeric.Length > 0)
                {
                    snapshot.RawVersion = EngineChannelSnapshot.SanitizeLine(savedVersion, 48);
                    snapshot.CompatibleVersion = savedNumeric;
                }
            }

            // 6. Decision.
            if (strongKinds.Count > 1 || strongConflict)
            {
                snapshot.State = EngineChannelState.Conflict;
                snapshot.Kind = EngineChannelKind.Unknown;
                snapshot.ConflictReason = "检测到互相矛盾的渠道证据";
                snapshot.Authentication = "none";
                return snapshot;
            }
            if (strongKinds.Count == 1)
            {
                EngineChannelKind kind = strongKinds[0];
                if (HasConflictingHint(hintKinds, kind))
                {
                    snapshot.State = EngineChannelState.Conflict;
                    snapshot.Kind = EngineChannelKind.Unknown;
                    snapshot.ConflictReason = "程序输出与目录/标记记录的渠道不一致";
                    snapshot.Authentication = "none";
                    return snapshot;
                }
                if (saved != EngineChannelKind.Unknown && saved != kind)
                {
                    snapshot.State = EngineChannelState.Conflict;
                    snapshot.Kind = EngineChannelKind.Unknown;
                    snapshot.ConflictReason = "已保存的手动渠道选择与检测结果冲突";
                    snapshot.Authentication = "none";
                    return snapshot;
                }
                snapshot.Kind = kind;
                snapshot.State = EngineChannelState.Confirmed;
                snapshot.HintKind = kind;
                if (kind == EngineChannelKind.BasaltAda || kind == EngineChannelKind.BasaltAmpere)
                {
                    snapshot.UpstreamBaseline = snapshot.ResolveUpstreamBaseline();
                }
                EngineEvidenceSource primarySource;
                if (strongSources.TryGetValue(kind, out primarySource) &&
                    (primarySource == EngineEvidenceSource.InstallSourceRecord ||
                     primarySource == EngineEvidenceSource.VerifiedOfficialTrail))
                {
                    // Record/trail authentication already set above.
                }
                else
                {
                    snapshot.Authentication = "probe";
                }
                return snapshot;
            }

            if (hintKinds.Count > 1)
            {
                snapshot.State = EngineChannelState.Conflict;
                snapshot.Kind = EngineChannelKind.Unknown;
                snapshot.ConflictReason = "目录/标记之间的渠道线索互相矛盾";
                snapshot.Authentication = "none";
                return snapshot;
            }

            EngineChannelKind hint = hintKinds.Count == 1 ? hintKinds[0] : EngineChannelKind.Unknown;
            snapshot.HintKind = hint;
            if (saved != EngineChannelKind.Unknown)
            {
                if (hint != EngineChannelKind.Unknown && hint != saved)
                {
                    snapshot.State = EngineChannelState.Conflict;
                    snapshot.Kind = EngineChannelKind.Unknown;
                    snapshot.ConflictReason = "手动渠道选择与目录线索不一致";
                    snapshot.Authentication = "none";
                    return snapshot;
                }
                snapshot.Kind = saved;
                snapshot.State = EngineChannelState.Confirmed;
                snapshot.Authentication = "user";
                if (saved == EngineChannelKind.BasaltAda || saved == EngineChannelKind.BasaltAmpere)
                {
                    snapshot.UpstreamBaseline = snapshot.ResolveUpstreamBaseline();
                }
                return snapshot;
            }

            snapshot.Kind = EngineChannelKind.Unknown;
            if (!string.IsNullOrWhiteSpace(snapshot.ProbeFailure))
            {
                snapshot.State = EngineChannelState.ProbeFailed;
            }
            else
            {
                snapshot.State = EngineChannelState.InstalledUnconfirmed;
            }
            snapshot.Authentication = "none";
            return snapshot;
        }

        private static void AddStrong(EngineChannelSnapshot snapshot, List<EngineChannelKind> kinds,
            Dictionary<EngineChannelKind, EngineEvidenceSource> sources, EngineChannelKind kind,
            EngineEvidenceSource source, string value, string detail, ref bool conflict)
        {
            if (!kinds.Contains(kind))
            {
                if (kinds.Count > 0) conflict = true;
                kinds.Add(kind);
                if (!sources.ContainsKey(kind)) sources[kind] = source;
            }
            snapshot.Evidence.Add(new EngineEvidence
            {
                Source = source,
                Channel = kind,
                Value = EngineChannelSnapshot.SanitizeLine(value, 80),
                Detail = detail,
                Strong = true
            });
        }

        private static void AddHint(EngineChannelSnapshot snapshot, List<EngineChannelKind> kinds,
            EngineEvidenceSource source, string value)
        {
            EngineChannelKind kind = EngineChannelSnapshot.ParseKey(value);
            if (kind == EngineChannelKind.Unknown) kind = ClassifyHintText(value);
            if (kind == EngineChannelKind.Unknown) return;
            if (!kinds.Contains(kind)) kinds.Add(kind);
            snapshot.Evidence.Add(new EngineEvidence
            {
                Source = source,
                Channel = kind,
                Value = EngineChannelSnapshot.SanitizeLine(value, 80),
                Strong = false
            });
        }

        private static bool HasConflictingHint(List<EngineChannelKind> hints, EngineChannelKind kind)
        {
            for (int i = 0; i < hints.Count; i++)
            {
                if (hints[i] != kind) return true;
            }
            return false;
        }

        private static void AddHint(EngineChannelSnapshot snapshot, List<EngineChannelKind> kinds,
            EngineEvidenceSource source, List<string> values)
        {
            if (values == null) return;
            for (int i = 0; i < values.Count; i++)
            {
                AddHint(snapshot, kinds, source, values[i]);
            }
        }

        // ---- Raw identity parsing ----------------------------------------

        internal static string ExtractRawVersion(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            Match match = VersionPattern.Match(text);
            if (!match.Success) return "";
            string value = match.Value.Trim().TrimEnd('.', ',', ';', ':', ')', ']');
            return EngineChannelSnapshot.SanitizeLine(value, 64);
        }

        internal static string ExtractNumericVersion(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            Match match = Regex.Match(text, @"v?\d+\.\d+(?:\.\d+)?", RegexOptions.IgnoreCase);
            if (!match.Success) return "";
            string value = match.Value;
            if (value.StartsWith("v", StringComparison.OrdinalIgnoreCase)) value = value.Substring(1);
            return value;
        }

        internal static List<EngineChannelKind> ClassifyOutputChannels(string text)
        {
            var kinds = new List<EngineChannelKind>();
            if (string.IsNullOrWhiteSpace(text)) return kinds;
            string value = text;
            if (Regex.IsMatch(value, @"(?i)\bbasalt[\s_-]*rtx[\s_-]?40\b"))
            {
                if (!kinds.Contains(EngineChannelKind.BasaltRtx40)) kinds.Add(EngineChannelKind.BasaltRtx40);
            }
            if (Regex.IsMatch(value, @"(?i)\bbasalt[\s_-]*ada\b"))
            {
                if (!kinds.Contains(EngineChannelKind.BasaltAda)) kinds.Add(EngineChannelKind.BasaltAda);
            }
            if (Regex.IsMatch(value, @"(?i)\bbasalt[\s_-]*ampere[\s_-]*next\b"))
            {
                if (!kinds.Contains(EngineChannelKind.BasaltAmpereNext)) kinds.Add(EngineChannelKind.BasaltAmpereNext);
            }
            if (Regex.IsMatch(value, @"(?i)\bbasalt[\s_-]*ampere(?![\s_-]*next\b)\b"))
            {
                if (!kinds.Contains(EngineChannelKind.BasaltAmpere)) kinds.Add(EngineChannelKind.BasaltAmpere);
            }
            Match raw = VersionPattern.Match(value);
            if (raw.Success)
            {
                string token = raw.Value;
                if (Regex.IsMatch(token, @"(?i)-ampere(?![\s_-]*next\b)(?:[.\-_+]|$)") &&
                    !kinds.Contains(EngineChannelKind.BasaltAmpere)) kinds.Add(EngineChannelKind.BasaltAmpere);
                if (Regex.IsMatch(token, @"(?i)ampere[\s_-]*next") &&
                    !kinds.Contains(EngineChannelKind.BasaltAmpereNext)) kinds.Add(EngineChannelKind.BasaltAmpereNext);
                if (Regex.IsMatch(token, @"(?i)-rtx[\s_-]?40(?:[.\-_+]|$)") ||
                    Regex.IsMatch(token, @"(?i)^basalt"))
                {
                    if (Regex.IsMatch(token, @"(?i)rtx[\s_-]?40"))
                    {
                        if (!kinds.Contains(EngineChannelKind.BasaltRtx40)) kinds.Add(EngineChannelKind.BasaltRtx40);
                    }
                }
                if (Regex.IsMatch(token, @"(?i)-ada(?:[.\-_+]|$)"))
                {
                    if (!kinds.Contains(EngineChannelKind.BasaltAda)) kinds.Add(EngineChannelKind.BasaltAda);
                }
            }
            return kinds;
        }

        internal static EngineChannelKind ClassifyHintText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return EngineChannelKind.Unknown;
            bool ada = Regex.IsMatch(text, @"(?i)\bbasalt[\s_-]*ada\b") ||
                Regex.IsMatch(text, @"(?i)\bbasalt[\s_-]+v?\d+\.\d+(?:\.\d+)?-ada(?:[.\-_+]|$)");
            bool rtx = Regex.IsMatch(text, @"(?i)\bbasalt[\s_-]*rtx[\s_-]?40\b") ||
                Regex.IsMatch(text, @"(?i)\bbasalt[\s_-]+v?\d+\.\d+(?:\.\d+)?-rtx[\s_-]?40(?:[.\-_+]|$)");
            bool ampereNext = Regex.IsMatch(text, @"(?i)\bbasalt[\s_-]*ampere[\s_-]*next\b");
            bool ampere = Regex.IsMatch(text, @"(?i)\bbasalt[\s_-]*(?:v?\d+\.\d+(?:\.\d+)?-)?ampere(?![\s_-]*next\b)(?:[.\-_+\s]|$)");
            if (ampereNext) return (ampere || ada || rtx) ? EngineChannelKind.Unknown : EngineChannelKind.BasaltAmpereNext;
            if (ampere) return ada || rtx ? EngineChannelKind.Unknown : EngineChannelKind.BasaltAmpere;
            if (ada && rtx) return EngineChannelKind.Unknown;
            if (ada) return EngineChannelKind.BasaltAda;
            if (rtx) return EngineChannelKind.BasaltRtx40;
            return EngineChannelKind.Unknown;
        }

        private static List<string> ScanMarkerHints(string root)
        {
            var values = new List<string>();
            string[] names = { "basalt-channel.txt", ".basalt-channel", "ENGINE_CHANNEL", "version-rtx40.txt", "version-rtx30.txt" };
            for (int i = 0; i < names.Length; i++)
            {
                try
                {
                    string file = Path.Combine(root, names[i]);
                    if (!File.Exists(file)) continue;
                    // Basalt-RTX40 ships version-rtx40.txt and Basalt-Ampere-Next ships
                    // version-rtx30.txt; each file name is a weak hint unless its content
                    // explicitly names another channel.
                    bool isRtx40Marker = string.Equals(names[i], "version-rtx40.txt",
                        StringComparison.OrdinalIgnoreCase);
                    bool isRtx30Marker = string.Equals(names[i], "version-rtx30.txt",
                        StringComparison.OrdinalIgnoreCase);
                    string text = ReadSmallText(file, HintFileMaxBytes);
                    bool added = false;
                    EngineChannelKind kind = ClassifyHintText(text);
                    if (kind == EngineChannelKind.Unknown && isRtx40Marker)
                    {
                        kind = EngineChannelKind.BasaltRtx40;
                    }
                    else if (kind == EngineChannelKind.Unknown && isRtx30Marker)
                    {
                        kind = EngineChannelKind.BasaltAmpereNext;
                    }
                    if (kind != EngineChannelKind.Unknown)
                    {
                        values.Add(EngineChannelSnapshot.KindKey(kind));
                        added = true;
                    }
                    if (!added)
                    {
                        kind = ClassifyHintText(names[i] + " " + text);
                        if (kind != EngineChannelKind.Unknown)
                            values.Add(EngineChannelSnapshot.KindKey(kind));
                    }
                }
                catch
                {
                }
            }
            return values;
        }

        private static List<string> ScanReadmeHints(string root)
        {
            var values = new List<string>();
            string[] names = { "README.md", "README_CN.md", "README.txt", "README" };
            for (int i = 0; i < names.Length; i++)
            {
                try
                {
                    string file = Path.Combine(root, names[i]);
                    if (!File.Exists(file)) continue;
                    string text = ReadSmallText(file, HintFileMaxBytes * 2);
                    // Ampere credits its Ada parent in the opening paragraph.
                    // Only its own heading is a hint, never the upstream link.
                    EngineChannelKind kind = Regex.IsMatch(text,
                        @"(?im)Basalt\s+Ampere\s+Next\s+is\s+an\s+independent\s+fork\b|alt=""Basalt Ampere Next\b")
                        ? EngineChannelKind.BasaltAmpereNext
                        : (Regex.IsMatch(text, @"(?im)^\*\*Basalt-Ampere\*\* is the community NVIDIA Ampere\b")
                            ? EngineChannelKind.BasaltAmpere : ClassifyHintText(text));
                    if (kind != EngineChannelKind.Unknown) values.Add(EngineChannelSnapshot.KindKey(kind));
                }
                catch
                {
                }
            }
            return values;
        }

        private static string ReadSmallText(string file, int maxBytes)
        {
            try
            {
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int count = (int)Math.Min(maxBytes, stream.Length);
                    var buffer = new byte[count];
                    int read = stream.Read(buffer, 0, count);
                    return Encoding.UTF8.GetString(buffer, 0, read);
                }
            }
            catch
            {
                return "";
            }
        }

        // ---- Install source record ---------------------------------------

        internal static Dictionary<string, string> ReadSourceRecord(string root)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string file = Path.Combine(NormalizeRoot(root), SourceRecordName);
                if (!File.Exists(file)) return map;
                return ParseSourceRecordText(ReadSmallText(file, HintFileMaxBytes));
            }
            catch
            {
            }
            return map;
        }

        internal static Dictionary<string, string> ParseSourceRecordText(string text)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(text)) return map;
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                if (key.Length > 0) map[key] = value;
            }
            return map;
        }

        internal static bool TryValidateOfficialSourceRecord(string recordContent,
            EngineFileIdentity installedIdentity, string verifiedVersion, string tag,
            string assetSha256, string verifiedExeSha256)
        {
            if (installedIdentity == null || !installedIdentity.Exists ||
                string.IsNullOrWhiteSpace(installedIdentity.Sha256)) return false;
            if (string.IsNullOrWhiteSpace(verifiedVersion) || string.IsNullOrWhiteSpace(tag) ||
                !OfficialInstallCredentialStore.IsValidSha256(assetSha256) ||
                !OfficialInstallCredentialStore.IsValidSha256(verifiedExeSha256)) return false;
            if (!string.Equals(installedIdentity.Sha256, verifiedExeSha256,
                    StringComparison.OrdinalIgnoreCase)) return false;
            Dictionary<string, string> map = ParseSourceRecordText(recordContent);
            string channel, version, recordTag, asset, exeHash;
            map.TryGetValue("channel", out channel);
            map.TryGetValue("version", out version);
            map.TryGetValue("tag", out recordTag);
            map.TryGetValue("asset_sha256", out asset);
            map.TryGetValue("exe_sha256", out exeHash);
            if (EngineChannelSnapshot.ParseKey(channel) != EngineChannelKind.OfficialBlackwell) return false;
            if (!string.Equals((exeHash ?? "").Trim(), installedIdentity.Sha256,
                    StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals((asset ?? "").Trim(), (assetSha256 ?? "").Trim(),
                    StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals((recordTag ?? "").Trim(), (tag ?? "").Trim(),
                    StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals(OfficialInstallCredentialStore.NormalizeVersionKey(version),
                    OfficialInstallCredentialStore.NormalizeVersionKey(verifiedVersion),
                    StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        internal static bool TryReadSourceRecord(string root, EngineFileIdentity identity,
            out string channel, out string version, out string repository, out string tag,
            out string asset, out string assetSha256, out string installedAt)
        {
            channel = version = repository = tag = asset = assetSha256 = installedAt = "";
            Dictionary<string, string> map = ReadSourceRecord(root);
            if (map.Count == 0 || identity == null || !identity.Exists ||
                string.IsNullOrWhiteSpace(identity.Sha256))
            {
                return false;
            }
            string storedHash;
            if (!map.TryGetValue("exe_sha256", out storedHash) ||
                !string.Equals(storedHash, identity.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            map.TryGetValue("channel", out channel);
            map.TryGetValue("version", out version);
            map.TryGetValue("repository", out repository);
            map.TryGetValue("tag", out tag);
            map.TryGetValue("asset", out asset);
            map.TryGetValue("asset_sha256", out assetSha256);
            map.TryGetValue("installed_at", out installedAt);
            channel = channel ?? "";
            version = version ?? "";
            repository = repository ?? "";
            tag = tag ?? "";
            asset = asset ?? "";
            assetSha256 = assetSha256 ?? "";
            installedAt = installedAt ?? "";
            return channel.Length > 0;
        }

        internal static string FormatSourceRecord(EngineChannelKind kind, EngineFileIdentity identity,
            string version, string repository, string tag, string asset, string assetSha256)
        {
            var text = new StringBuilder();
            text.Append("schema=1\n");
            text.Append("channel=").Append(EngineChannelSnapshot.KindKey(kind)).Append('\n');
            text.Append("exe_sha256=").Append(identity == null ? "" : identity.Sha256).Append('\n');
            text.Append("exe_size=").Append(identity == null ? 0 : identity.Length).Append('\n');
            text.Append("version=").Append(EngineChannelSnapshot.SanitizeLine(version, 64)).Append('\n');
            text.Append("repository=").Append(EngineChannelSnapshot.SanitizeLine(repository, 200)).Append('\n');
            text.Append("tag=").Append(EngineChannelSnapshot.SanitizeLine(tag, 80)).Append('\n');
            text.Append("asset=").Append(EngineChannelSnapshot.SanitizeLine(asset, 120)).Append('\n');
            text.Append("asset_sha256=").Append((assetSha256 ?? "").ToLowerInvariant()).Append('\n');
            text.Append("installed_at=").Append(DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ",
                CultureInfo.InvariantCulture)).Append('\n');
            return text.ToString();
        }

        internal static string WriteSourceRecord(string root, EngineChannelKind kind,
            EngineFileIdentity identity, string version, string repository, string tag,
            string asset, string assetSha256)
        {
            string file = Path.Combine(NormalizeRoot(root), SourceRecordName);
            string content = FormatSourceRecord(kind, identity, version, repository, tag, asset, assetSha256);
            File.WriteAllText(file, content, new UTF8Encoding(false));
            return content;
        }

        // ---- Local channel confirmation preference ------------------------

        internal static string ChannelPreferenceKey(string root, EngineFileIdentity identity)
        {
            string normalized = NormalizeRoot(root).ToLowerInvariant();
            string digest = identity == null || !identity.Exists
                ? "" : (identity.Sha256 ?? "").Trim().ToLowerInvariant();
            return "engine_channel_" + EngineFileIdentity.HashText(normalized) + "_" +
                EngineFileIdentity.HashText(digest);
        }

        internal static string ChannelVersionPreferenceKey(string root, EngineFileIdentity identity)
        {
            string normalized = NormalizeRoot(root).ToLowerInvariant();
            string digest = identity == null || !identity.Exists
                ? "" : (identity.Sha256 ?? "").Trim().ToLowerInvariant();
            return "engine_channel_ver_" + EngineFileIdentity.HashText(normalized) + "_" +
                EngineFileIdentity.HashText(digest);
        }

        internal static EngineChannelKind ReadSavedChannelChoice(string root, EngineFileIdentity identity)
        {
            string ignoredVersion;
            return ReadSavedChannelChoice(root, identity, out ignoredVersion);
        }

        internal static EngineChannelKind ReadSavedChannelChoice(string root,
            EngineFileIdentity identity, out string savedVersion)
        {
            savedVersion = "";
            try
            {
                string value = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath,
                    ChannelPreferenceKey(root, identity));
                string version = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath,
                    ChannelVersionPreferenceKey(root, identity));
                savedVersion = EngineChannelSnapshot.SanitizeLine(version, 48);
                return EngineChannelSnapshot.ParseKey(value);
            }
            catch
            {
                return EngineChannelKind.Unknown;
            }
        }

        /// <summary>
        /// Automatically resolves the channel of an existing engine folder
        /// without asking the user. A single detected channel, a clear local
        /// marker, or a probed legacy official install is enough; ambiguous or
        /// conflicting evidence is left alone.
        /// </summary>
        internal static bool AutoIdentifyChannel(EngineChannelSnapshot snapshot,
            out EngineChannelKind kind, out string errorZh, out string errorEn)
        {
            kind = EngineChannelKind.Unknown;
            errorZh = errorEn = "";
            if (snapshot == null || !snapshot.HasEngine) return false;
            if (snapshot.State == EngineChannelState.Conflict)
            {
                errorZh = snapshot.ConflictReason.Length > 0
                    ? snapshot.ConflictReason : "检测到互相矛盾的渠道证据";
                errorEn = "Conflicting engine channel evidence.";
                return false;
            }
            if (snapshot.OfficialAuthenticated)
            {
                kind = EngineChannelKind.OfficialBlackwell;
                return true;
            }
            if (snapshot.Kind != EngineChannelKind.Unknown)
            {
                kind = snapshot.Kind;
                return true;
            }
            if (snapshot.HintKind != EngineChannelKind.Unknown)
            {
                kind = snapshot.HintKind;
                return true;
            }
            if (OfficialEngineRecovery.IsLegacyOfficialUpdatable(snapshot))
            {
                kind = EngineChannelKind.OfficialBlackwell;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Saves the automatically identified channel (and probed version) so
        /// later launches keep using the same engine without another prompt.
        /// </summary>
        internal static bool AutoPersistChannel(EngineChannelSnapshot snapshot,
            out string errorZh, out string errorEn)
        {
            EngineChannelKind kind;
            if (!AutoIdentifyChannel(snapshot, out kind, out errorZh, out errorEn))
            {
                return false;
            }
            if (snapshot.OfficialAuthenticated)
            {
                return true;
            }
            return ConfirmChannelFromSnapshot(snapshot, kind, out errorZh, out errorEn);
        }

        internal static EngineChannelSnapshot DetectAndAutoPersist(string root, string hintName)
        {
            EngineChannelSnapshot snapshot = Detect(root, new EngineDetectionOptions
            {
                AllowProbe = true,
                HintName = hintName ?? ""
            });
            if (snapshot.HasEngine && snapshot.State != EngineChannelState.Conflict)
            {
                string errorZh, errorEn;
                AutoPersistChannel(snapshot, out errorZh, out errorEn);
            }
            return snapshot;
        }

        /// <summary>
        /// One-time channel confirmation for a package that cannot be
        /// auto-distinguished. Refuses to override contradicting probe/record
        /// evidence; it only drives compatibility policy, never authentication.
        /// </summary>
        internal static bool ConfirmChannel(string root, EngineChannelKind kind, out string errorZh,
            out string errorEn)
        {
            EngineChannelSnapshot probe = Detect(root, new EngineDetectionOptions { AllowProbe = true });
            return ConfirmChannelFromSnapshot(probe, kind, out errorZh, out errorEn);
        }

        internal static bool ConfirmChannelFromSnapshot(EngineChannelSnapshot probe,
            EngineChannelKind kind, out string errorZh, out string errorEn)
        {
            errorZh = errorEn = "";
            if (kind == EngineChannelKind.Unknown)
            {
                errorZh = "必须选择一个渠道。";
                errorEn = "Choose a channel first.";
                return false;
            }
            if (probe == null || !probe.HasEngine)
            {
                errorZh = "目录中没有可确认的 basalt.exe。";
                errorEn = "No basalt.exe to confirm in this folder.";
                return false;
            }
            if (probe.State == EngineChannelState.Conflict ||
                (probe.State == EngineChannelState.Confirmed && probe.Kind != kind &&
                 probe.Authentication != "user"))
            {
                errorZh = probe.ConflictReason.Length > 0 ? probe.ConflictReason : "检测到的渠道与所选渠道冲突。";
                errorEn = "Detected channel conflicts with the selected channel.";
                return false;
            }
            EngineFileIdentity identity = probe.Identity;
            if (identity == null || !identity.Exists)
            {
                errorZh = "目录中没有可确认的 basalt.exe。";
                errorEn = "No basalt.exe to confirm in this folder.";
                return false;
            }
            string key = ChannelPreferenceKey(probe.Root, identity);
            string version = "";
            if (probe.ProbeAttempted && probe.ProbeSucceeded &&
                !string.IsNullOrWhiteSpace(probe.ProbeVersion))
            {
                version = probe.ProbeVersion;
            }
            else if (probe.RawVersion.Length > 0)
            {
                version = probe.RawVersion;
            }
            else if (probe.CompatibleVersion.Length > 0)
            {
                version = probe.CompatibleVersion;
            }
            else
            {
                version = probe.ProbeVersion;
            }
            return WriteChannelConfirmation(probe.Root, identity, kind, version);
        }

        private static bool WriteChannelConfirmation(string root, EngineFileIdentity identity,
            EngineChannelKind kind, string version)
        {
            string key = ChannelPreferenceKey(root, identity);
            var values = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>(key, EngineChannelSnapshot.KindKey(kind))
            };
            if (!string.IsNullOrWhiteSpace(version))
            {
                values.Add(new KeyValuePair<string, string>(
                    ChannelVersionPreferenceKey(root, identity),
                    EngineChannelSnapshot.SanitizeLine(version, 48)));
            }
            return LauncherStorage.UpdateValues(LauncherStorage.PrefsWritePath, values);
        }

        /// <summary>
        /// Persists the version observed by THIS successful post-prepare probe
        /// for an already confirmed community channel. The preference is bound
        /// to the normalized target and the exact exe SHA-256; official
        /// credentials/source records are never touched.
        /// </summary>
        internal static bool PersistConfirmedProbeVersion(EngineChannelSnapshot probe,
            EngineFileIdentity expectedIdentity, string expectedRoot,
            out string errorZh, out string errorEn)
        {
            errorZh = errorEn = "";
            if (probe == null || !probe.HasEngine || probe.Identity == null ||
                !probe.Identity.Exists || string.IsNullOrWhiteSpace(probe.Identity.Sha256))
            {
                errorZh = "没有可确认版本的引擎程序。";
                errorEn = "No engine executable is available for version persistence.";
                return false;
            }
            string normalizedRoot = NormalizeRoot(expectedRoot ?? "");
            if (normalizedRoot.Length == 0 ||
                !string.Equals(probe.Root, normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                errorZh = "配置目标目录在复验后发生变化，未写入版本记录。";
                errorEn = "The setup target folder changed after verification; version was not saved.";
                return false;
            }
            if (expectedIdentity == null || !expectedIdentity.Exists ||
                !probe.Identity.SameFileIdentity(expectedIdentity))
            {
                errorZh = "引擎程序在环境配置期间发生变化，未写入版本记录。";
                errorEn = "The engine executable changed during environment setup; version was not saved.";
                return false;
            }
            if (probe.State != EngineChannelState.Confirmed || !probe.IsCommunity)
            {
                errorZh = "仅已确认的社区引擎可持久化本次探测版本。";
                errorEn = "Only a confirmed community engine can persist a probed version.";
                return false;
            }
            if (!probe.ProbeAttempted || !probe.ProbeSucceeded ||
                string.IsNullOrWhiteSpace(probe.ProbeVersion))
            {
                errorZh = "本次运行探测没有成功输出可用版本。";
                errorEn = "This runtime probe did not produce a usable version.";
                return false;
            }
            string numeric = ExtractNumericVersion(probe.ProbeVersion);
            if (numeric.Length == 0)
            {
                errorZh = "本次运行探测输出的版本格式不可用。";
                errorEn = "This runtime probe output did not contain a usable numeric version.";
                return false;
            }
            for (int i = 0; i < probe.ProbeOutputChannels.Count; i++)
            {
                if (probe.ProbeOutputChannels[i] != probe.Kind)
                {
                    errorZh = "本次运行探测输出的渠道与已确认渠道不一致。";
                    errorEn = "This runtime probe output disagrees with the confirmed channel.";
                    return false;
                }
            }
            return WriteChannelConfirmation(probe.Root, probe.Identity, probe.Kind,
                probe.ProbeVersion);
        }

        // ---- Restricted probes -------------------------------------------

        internal static EngineProbeResult ProbeVersion(string exe, string workingDirectory, string python)
        {
            return RunBoundedProbe(exe, "--version", workingDirectory, python, VersionTimeoutMs);
        }

        internal static EngineProbeResult ProbeHelpLimited(string exe, string root, string python)
        {
            return RunBoundedProbe(exe, "--help", root, python, 5000);
        }

        internal static EngineProbeResult RunBoundedProbe(string exe, string argument,
            string workingDirectory, string python, int timeoutMs)
        {
            var result = new EngineProbeResult();
            try
            {
                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                {
                    result.FailureZh = "引擎文件不存在";
                    result.FailureEn = "Engine file is missing";
                    return result;
                }
                var start = new ProcessStartInfo(exe, argument)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                        ? Path.GetDirectoryName(exe) : workingDirectory
                };
                RuntimeEnvironment.SetLibraryPath(start, python);
                using (Process process = EngineCapabilities.StartProbe(start))
                {
                    if (process == null)
                    {
                        result.FailureZh = "无法启动引擎";
                        result.FailureEn = "Could not start the engine";
                        return result;
                    }
                    result.Started = true;
                    Task<string> outTask = Task.Run(() => ReadBounded(process.StandardOutput, ProbeMaxChars));
                    Task<string> errTask = Task.Run(() => ReadBounded(process.StandardError, ProbeMaxChars));
                    if (!process.WaitForExit(timeoutMs))
                    {
                        result.TimedOut = true;
                        try
                        {
                            if (!process.HasExited) process.Kill();
                            process.WaitForExit(3000);
                        }
                        catch
                        {
                        }
                        // Drain pipe readers after the process releases handles
                        // so callers can immediately clean up a created target.
                        SafeAwait(outTask);
                        SafeAwait(errTask);
                        result.FailureZh = "探测超时";
                        result.FailureEn = "Probe timed out";
                        return result;
                    }
                    try { process.WaitForExit(); } catch { }
                    result.StdOut = SafeAwait(outTask);
                    result.StdErr = SafeAwait(errTask);
                    result.ExitCode = process.ExitCode;
                    result.ExitOk = process.ExitCode == 0;
                    if (!result.ExitOk)
                    {
                        result.LoaderError = EngineCapabilities.LoaderError(process.ExitCode) ?? "";
                        result.FailureZh = result.LoaderError.Length > 0 ? result.LoaderError : "退出码 " + result.ExitCode;
                        result.FailureEn = "Exit code " + process.ExitCode;
                    }
                    return result;
                }
            }
            catch (Exception ex)
            {
                result.Started = false;
                result.FailureZh = "无法启动引擎";
                result.FailureEn = "Could not start the engine";
                DiagnosticsLog.Warn(DiagnosticsArea.Environment, "探测引擎标识", "失败",
                    ex.GetType().Name, EngineChannelSnapshot.SanitizeLine(ex.Message, 120));
                return result;
            }
        }

        private static string ReadBounded(StreamReader reader, int maxChars)
        {
            var builder = new StringBuilder();
            try
            {
                var buffer = new char[4096];
                while (builder.Length < maxChars)
                {
                    int want = Math.Min(buffer.Length, maxChars - builder.Length);
                    int read = reader.Read(buffer, 0, want);
                    if (read <= 0) break;
                    builder.Append(buffer, 0, read);
                }
            }
            catch
            {
            }
            return builder.ToString();
        }

        private static string SafeAwait(Task<string> task)
        {
            try
            {
                if (task.Wait(1000)) return task.Result ?? "";
            }
            catch
            {
            }
            return "";
        }

        // ---- Policies and write guards -----------------------------------

        internal static EngineUpdatePolicy PolicyFor(EngineChannelSnapshot snapshot)
        {
            var policy = new EngineUpdatePolicy();
            if (snapshot == null)
            {
                policy.ReasonZh = policy.ReasonEn = "尚未识别运行目录";
                return policy;
            }
            if (snapshot.State == EngineChannelState.EmptyDirectory && !snapshot.HasEngine)
            {
                policy.AllowOfficialCheck = true;
                policy.AllowOfficialOverwrite = true;
                policy.AllowOfficialRepair = true;
                policy.AllowAutomatic = false;
                return policy;
            }
            if (snapshot.IsOfficial && snapshot.OfficialAuthenticated)
            {
                policy.AllowOfficialCheck = true;
                policy.AllowOfficialOverwrite = true;
                policy.AllowOfficialRepair = true;
                policy.AllowAutomatic = true;
                return policy;
            }
            if (OfficialEngineRecovery.IsLegacyOfficialUpdatable(snapshot))
            {
                // Keep existing legacy official folders on the official channel:
                // no manual channel confirmation is needed when the engine
                // probes successfully as official.
                policy.AllowOfficialCheck = true;
                policy.AllowOfficialOverwrite = true;
                policy.AllowAutomatic = true;
                return policy;
            }
            if (snapshot.IsOfficial && !snapshot.OfficialAuthenticated)
            {
                policy.ReasonZh = "此目录声称官方 Basalt，但缺少控制台登记的官方安装凭据（可能来自旧版本、复制或本地 ZIP），禁止原位覆盖；本地启动不受影响";
                policy.ReasonEn = "This folder claims official Basalt but has no console-registered official install credential (old version, copied folder or local ZIP); in-place overwrite is disabled while local start keeps working.";
                policy.MigrationZh = "可在手动“检查引擎更新”时点“验证当前官方版本”：优先选择原版 ZIP，或确认下载同版官方完整包到隔离临时目录做只读核对，不修改引擎本体、模型和配置；验证通过只恢复当前目录的官方更新资格。若无法验证，可在配置向导中选择一个新的空目录在线安装官方 Basalt（原目录、模型和配置保持不变），安装后切换到新目录并把模型目录指向现有 models；旧目录不会被自动覆盖。";
                policy.MigrationEn = "In manual Check for engine updates, choose Verify current official version: select the original ZIP, or confirm downloading the matching official package into an isolated temporary folder for a read-only comparison; the engine body, models and configs are not modified, and a successful check only restores official update eligibility for this folder. If verification is unavailable, choose a new empty folder in Setup and install official Basalt online (the old folder, models and configs stay untouched), then switch and point the models folder at the existing models. The old folder is never overwritten automatically.";
                return policy;
            }
            if (snapshot.IsCommunity)
            {
                policy.ReasonZh = snapshot.LabelZh + " 仅从当前社区项目检查并在线更新，不会切换到官方版。";
                policy.ReasonEn = snapshot.LabelEn + " checks and updates only from its own community project and never switches to official builds.";
                policy.MigrationZh = "可在主窗口左下角引擎版本按钮一键检查并更新该社区版本，或另选空目录重新安装；模型可复用原模型目录。";
                policy.MigrationEn = "Use the engine version button in the main window to check and update this community build, or install into a new empty folder; reuse the existing models folder.";
                return policy;
            }
            if (snapshot.State == EngineChannelState.Conflict)
            {
                policy.ReasonZh = "渠道证据冲突，已关闭覆盖：" +
                    (snapshot.ConflictReason.Length > 0 ? snapshot.ConflictReason : "未知冲突");
                policy.ReasonEn = "Conflicting channel evidence; overwrite disabled.";
                policy.MigrationZh = "重新识别引擎，或向空目录安装后再切换；不会改动现有文件。";
                policy.MigrationEn = "Re-identify the engine or install into a new empty folder; existing files stay untouched.";
                return policy;
            }
            if (snapshot.State == EngineChannelState.ProbeFailed)
            {
                policy.ReasonZh = "引擎探测失败（" + snapshot.ProbeFailure + "），禁止静默覆盖";
                policy.ReasonEn = "Engine probe failed (" + snapshot.ProbeFailure + "); silent overwrite disabled";
                policy.MigrationZh = "可先修复 Python/CUDA 环境后重新识别，或向空目录安装官方版后由你切换，原目录与模型保留。";
                policy.MigrationEn = "Repair the Python/CUDA runtime and re-identify, or install into a new empty folder and switch manually; the original folder and models are preserved.";
                return policy;
            }
            // Installed but unconfirmed (legacy official or unknown package).
            policy.ReasonZh = "未能确认此目录的引擎来源，禁止静默覆盖；本地启动与配置仍按原规则可用";
            policy.ReasonEn = "Engine source could not be confirmed; silent overwrite disabled, local start and configuration keep working";
            policy.MigrationZh = "此目录仍可本地启动，但不会原位自动更新。若这是旧版官方 Basalt 且版本探测正常，可在手动“检查引擎更新”时点“验证当前官方版本”，按已验签的同版官方清单只读核对 exe 与启动核心文件；验证通过只恢复当前目录的官方更新资格，真正升级前仍会确认。若无法验证，可在配置向导选择一个新的空目录在线安装官方 Basalt（原目录、模型和配置保持不变），安装后切换到新目录并把模型目录指向现有 models。";
            policy.MigrationEn = "Local start keeps working, but in-place automatic update stays disabled. If this is an old official Basalt folder whose version probe succeeds, choose Verify current official version in manual Check for engine updates to compare the exe and core startup files read-only against the signed official manifest for the same release; a successful check only restores official update eligibility for this folder, and real upgrades still ask for confirmation. If verification is unavailable, choose a new empty folder in Setup and install official Basalt online (the old folder, models and configs stay untouched), then switch and point the models folder at the existing models.";
            return policy;
        }

        /// <summary>Root-level write guard used before stopping a service or touching target files.</summary>
        internal static void AssertWriteAllowed(string root, EngineWriteKind kind)
        {
            string normalized = NormalizeRoot(root);
            if (normalized.Length == 0)
            {
                throw new EngineChannelRejectedException("运行目录为空，已拒绝写入");
            }
            if (kind == EngineWriteKind.RuntimeEnvironment || kind == EngineWriteKind.LocalImport)
            {
                // Environment setup never replaces the engine executable.
                return;
            }
            EngineChannelSnapshot snapshot = Detect(normalized, new EngineDetectionOptions { AllowProbe = false });
            if (kind == EngineWriteKind.OnlineProvision)
            {
                if (snapshot.HasEngine || !IsProvisionTargetClean(normalized))
                {
                    throw new EngineChannelRejectedException("目标目录不是空目录，禁止作为在线安装目标覆盖已有文件");
                }
                return;
            }
            EngineUpdatePolicy policy = PolicyFor(snapshot);
            if (!policy.AllowOfficialOverwrite &&
                !snapshot.IsCommunity &&
                (snapshot.State == EngineChannelState.InstalledUnconfirmed ||
                 (snapshot.IsOfficial && !snapshot.OfficialAuthenticated)))
            {
                snapshot = Detect(normalized, new EngineDetectionOptions { AllowProbe = true });
                policy = PolicyFor(snapshot);
            }
            if (!policy.AllowOfficialOverwrite)
            {
                throw new EngineChannelRejectedException(policy.ReasonZh);
            }
        }
    }

    internal sealed class EngineOperationToken
    {
        internal string TargetRoot = "";
        internal string ExePath = "";
        internal string ExeSha256 = "";
        internal long ExeLength;
        internal long ExeLastWriteTicks;
        internal bool ExeExisted;
        internal EngineChannelKind Channel = EngineChannelKind.Unknown;
        internal EngineWriteKind Kind;
        internal WindowsArchitectureKind Architecture;
        internal string SourceRecordDigest = "";
        internal string Nonce = "";
        internal string TargetIdentityHash = "";
        internal bool OfficialAuthenticated;
    }

    internal static class EngineOperationTokens
    {
        internal static string HashRecord(string root)
        {
            try
            {
                string file = Path.Combine(EngineChannelDetector.NormalizeRoot(root),
                    EngineChannelDetector.SourceRecordName);
                if (!File.Exists(file)) return "none";
                var info = new FileInfo(file);
                return EngineFileIdentity.HashFile(file) + ":" + info.Length + ":" +
                    info.LastWriteTimeUtc.Ticks;
            }
            catch
            {
                return "none";
            }
        }

        internal static string HashRootIdentity(string root)
        {
            try
            {
                string normalized = EngineChannelDetector.NormalizeRoot(root);
                return EngineFileIdentity.HashText(normalized.ToLowerInvariant());
            }
            catch
            {
                return "";
            }
        }

        internal static EngineOperationToken Create(string targetRoot, EngineWriteKind kind,
            EngineChannelSnapshot snapshot, WindowsArchitectureKind architecture)
        {
            string root = EngineChannelDetector.NormalizeRoot(targetRoot);
            EngineChannelSnapshot current = snapshot ?? EngineChannelDetector.Detect(root,
                new EngineDetectionOptions { FreshIdentity = true });
            // Bind the token to a freshly hashed executable, even when the
            // caller passed a read-only snapshot that reused the identity cache.
            EngineFileIdentity identity = EngineFileIdentity.Capture(current.ExePath);
            var token = new EngineOperationToken();
            token.TargetRoot = root;
            token.TargetIdentityHash = HashRootIdentity(root);
            token.Kind = kind;
            token.Architecture = architecture;
            token.Channel = current.Kind;
            token.ExePath = current.ExePath;
            token.ExeExisted = identity.Exists;
            token.ExeSha256 = identity.Sha256;
            token.ExeLength = identity.Length;
            token.ExeLastWriteTicks = identity.LastWriteTicks;
            token.SourceRecordDigest = HashRecord(root);
            token.OfficialAuthenticated = current.OfficialAuthenticated;
            token.Nonce = Guid.NewGuid().ToString("N");
            return token;
        }

        internal static EngineChannelSnapshot VerifyForWrite(EngineOperationToken token,
            string targetRoot, EngineWriteKind kind, WindowsArchitectureKind architecture)
        {
            if (token == null)
            {
                throw new EngineChannelRejectedException("缺少更新操作令牌，已拒绝写入");
            }
            string root = EngineChannelDetector.NormalizeRoot(targetRoot);
            if (!string.Equals(root, token.TargetRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new EngineChannelRejectedException("更新目标目录已切换，已中止写入");
            }
            if (token.Kind != kind)
            {
                throw new EngineChannelRejectedException("更新操作类型与准备阶段不一致，已拒绝写入");
            }
            if (token.Architecture != architecture)
            {
                throw new EngineChannelRejectedException("系统架构与准备阶段不一致，已拒绝写入");
            }
            if (!string.Equals(HashRootIdentity(root), token.TargetIdentityHash,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new EngineChannelRejectedException("目标目录实际落点已变更，已中止写入");
            }
            if (!string.Equals(HashRecord(root), token.SourceRecordDigest, StringComparison.Ordinal))
            {
                throw new EngineChannelRejectedException("目标引擎来源记录在准备期间发生变化，已中止写入");
            }
            EngineChannelSnapshot fresh = EngineChannelDetector.Detect(root,
                new EngineDetectionOptions { AllowProbe = false, FreshIdentity = true });
            if (fresh.Identity.Exists != token.ExeExisted ||
                fresh.Identity.Length != token.ExeLength ||
                fresh.Identity.LastWriteTicks != token.ExeLastWriteTicks ||
                !string.Equals(fresh.Identity.Sha256, token.ExeSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new EngineChannelRejectedException("目标引擎文件在准备期间被替换或修改，已中止写入");
            }
            if (kind == EngineWriteKind.OnlineProvision)
            {
                if (fresh.HasEngine || !EngineChannelDetector.IsProvisionTargetClean(root))
                {
                    throw new EngineChannelRejectedException("目标目录已不再是空目录，已中止写入");
                }
                return fresh;
            }
            if (kind == EngineWriteKind.CommunityUpdate)
            {
                if (!fresh.IsConfirmed || !fresh.IsCommunity || token.Channel != fresh.Kind ||
                    architecture != WindowsArchitectureKind.X64 || !fresh.Identity.Exists)
                    throw new EngineChannelRejectedException("社区引擎来源已改变，已停止更新。");
                return fresh;
            }
            EngineUpdatePolicy policy = EngineChannelDetector.PolicyFor(fresh);
            if (!policy.AllowOfficialOverwrite)
            {
                fresh = EngineChannelDetector.Detect(root,
                    new EngineDetectionOptions { AllowProbe = true, FreshIdentity = true });
                policy = EngineChannelDetector.PolicyFor(fresh);
            }
            if (!policy.AllowOfficialOverwrite ||
                (!token.OfficialAuthenticated &&
                 !OfficialEngineRecovery.IsLegacyOfficialUpdatable(fresh)) ||
                fresh.Kind != token.Channel)
            {
                throw new EngineChannelRejectedException(policy.AllowOfficialOverwrite
                    ? "目标引擎渠道在准备期间发生变化，已中止写入"
                    : policy.ReasonZh);
            }
            return fresh;
        }
    }

    internal sealed class CommunityEngineRelease
    {
        internal EngineChannelKind Channel;
        internal string Author = "";
        internal string RepositoryUrl = "";
        internal string Tag = "";
        internal string AssetName = "";
        internal long Size;
        internal string Sha256 = "";
        internal WindowsArchitectureKind Architecture = WindowsArchitectureKind.X64;
        internal string CustomDownloadUrl = "";
        internal DateTime? PublishedAt;
        internal string DownloadUrl
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(CustomDownloadUrl)) return CustomDownloadUrl;
                return RepositoryUrl + "/releases/download/" +
                    Uri.EscapeDataString(Tag) + "/" +
                    Uri.EscapeDataString(AssetName);
            }
        }
    }

    /// <summary>
    /// Fixed, verified community download table. Never follows "latest" and
    /// never falls back to the official repository. SHA-256 verification is
    /// integrity checking only and is not an official MiniSign signature.
    /// </summary>
    internal static class CommunityEngineCatalog
    {
        internal static readonly object Gate = new object();
        private static readonly Dictionary<EngineChannelKind, CommunityEngineRelease> releases =
            new Dictionary<EngineChannelKind, CommunityEngineRelease>();

        static CommunityEngineCatalog()
        {
            ResetDefaults();
        }

        internal static void ResetDefaults()
        {
            lock (Gate)
            {
                releases.Clear();
                releases[EngineChannelKind.BasaltAmpere] = new CommunityEngineRelease
                {
                    Channel = EngineChannelKind.BasaltAmpere,
                    Author = "dunkman",
                    RepositoryUrl = "https://github.com/dunkman/Basalt-Ampere",
                    Tag = "v0.11.0-ampere.4",
                    AssetName = "basalt-v0.11.0-ampere.4-windows-x64.zip",
                    Size = 92226714,
                    Sha256 = "bd607d6033f515253e9dbb8971dd5fad78dd2144e3b4aa153ebfe7405cc50f87",
                    Architecture = WindowsArchitectureKind.X64
                };
                releases[EngineChannelKind.BasaltAmpereNext] = new CommunityEngineRelease
                {
                    Channel = EngineChannelKind.BasaltAmpereNext,
                    Author = "Nevern1y",
                    RepositoryUrl = "https://github.com/Nevern1y/Basalt-Ampere-Next",
                    Tag = "v0.3.0-beta.4",
                    AssetName = "Basalt-Ampere-Next-v0.3.0-beta.4-windows-x64.zip",
                    Size = 591371756,
                    Sha256 = "a92dd58bd334e391d5b4a720e8187f957a4ab380ba3dbac8fef364dfc74b5438",
                    Architecture = WindowsArchitectureKind.X64
                };
                releases[EngineChannelKind.BasaltAda] = new CommunityEngineRelease
                {
                    Channel = EngineChannelKind.BasaltAda,
                    Author = "KurrynDev13",
                    RepositoryUrl = "https://github.com/KurrynDev13/Basalt-Ada",
                    Tag = "v0.8.0-ada.1",
                    AssetName = "basalt-v0.8.0-ada.1-windows-x64.zip",
                    Size = 82576866,
                    Sha256 = "0559d8377cc27e57622f6f16c443ba06c36501847ebac559cad1fdabcd9b55f2",
                    Architecture = WindowsArchitectureKind.X64
                };
                releases[EngineChannelKind.BasaltRtx40] = new CommunityEngineRelease
                {
                    Channel = EngineChannelKind.BasaltRtx40,
                    Author = "FahadAlAlawi",
                    RepositoryUrl = "https://github.com/FahadAlAlawi/Basalt-RTX40",
                    Tag = "Basalt-RTX40-v0.3.12",
                    AssetName = "basalt-rtx40-v0.3.12-windows-x64.zip",
                    Size = 90285942,
                    Sha256 = "6caddede01120576f7353287cc7c455f6a670bc489c85d4b45acdef9c05fdf75",
                    Architecture = WindowsArchitectureKind.X64
                };
            }
        }

        internal static CommunityEngineRelease Find(EngineChannelKind kind)
        {
            lock (Gate)
            {
                CommunityEngineRelease value;
                return releases.TryGetValue(kind, out value) ? value : null;
            }
        }

        internal static void OverrideForTests(EngineChannelKind kind, CommunityEngineRelease release)
        {
            lock (Gate)
            {
                if (release == null) releases.Remove(kind);
                else releases[kind] = release;
            }
        }

        internal static bool IsOnlineAllowed(EngineChannelKind kind, WindowsArchitectureKind architecture)
        {
            CommunityEngineRelease release = Find(kind);
            return release != null && architecture == WindowsArchitectureKind.X64 &&
                release.Architecture == WindowsArchitectureKind.X64 &&
                architecture == WindowsArchitectureKind.X64 && !string.IsNullOrWhiteSpace(release.Sha256);
        }

        internal static bool IsAllowedDownloadUrl(CommunityEngineRelease release, string url)
        {
            if (release == null || string.IsNullOrWhiteSpace(url)) return false;
            CommunityEngineRelease entry = Find(release.Channel);
            if (entry == null) return false;
            if (string.IsNullOrWhiteSpace(release.CustomDownloadUrl))
            {
                if (!string.Equals(release.RepositoryUrl, entry.RepositoryUrl, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            else if (!string.Equals(release.CustomDownloadUrl, entry.CustomDownloadUrl, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            string expected = release.DownloadUrl;
            return string.Equals(url, expected, StringComparison.OrdinalIgnoreCase);
        }
    }
}