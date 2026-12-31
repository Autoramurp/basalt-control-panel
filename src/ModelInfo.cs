using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace BasaltLauncher
{
    /// <summary>
    /// The parts of a .basalt header and meta section that decide whether a
    /// generated config can actually start. The header stays bounded to 64 KiB;
    /// meta is read in order up to a generous cap so a large legal JSON field
    /// before gguf_kv cannot hide the architecture or context declaration.
    /// </summary>
    internal enum BasaltModelProblem
    {
        None,
        PathInvalid,
        NotFound,
        AccessDenied,
        ReadFailed,
        TooSmall,
        NotBasalt,
        UnsupportedFormat,
        SubsequentPart,
        MissingPart,
        TruncatedPart,
        PartMismatch,
        InvalidSection,
        MissingMeta,
        MissingTokenizer
    }

    internal sealed class BasaltModelInfo
    {
        public string Path;
        public string Name = "";
        public bool Valid;
        public string Error = "";
        public BasaltModelProblem Problem;
        public string ProblemFile = "";
        public string ExpectedMainFile = "";
        public int Version;
        public int PartCount = 1;
        public int PartIndex;
        public string[] PartPaths = new string[0];
        public string PackId = "";
        public bool IsSplit { get { return PartCount > 1; } }
        public string Architecture = "";
        public long ContextLength;
        /// <summary>
        /// True when the meta section was larger than the scan cap and the
        /// declared context could not be read. In that case zero means
        /// "unverified", not "the pack declared no limit".
        /// </summary>
        public bool MetadataTruncated;
        internal int MetaPartIndex;
        internal long MetaOffset;
        internal int MetaBytesRead;
        public bool HasVision;
        public bool HasExperts;
        public bool HasDrafter;
        public bool HasMtp;
        public bool HasDflash2;
        public bool HasDmtp;
        public bool HasDspark;
        public int DrafterBlockCount;
        public int BlockCount;
        public int KvAttentionLayers;
        public string ExpertFormat = "";
        internal string DenseFormat = "";
        internal long ExpertBytes;
        internal long GgufBytes;
        internal bool HasHc8;
        public long Length;
    }

    internal static class BasaltModelInspector
    {
        internal const int HeaderBytes = 65536;
        private const long MaximumMetaBytes = 16L * 1024L * 1024L;
        private const long MinimumBytes = 2L * 1024L * 1024L;

        private sealed class CachedModelEntry
        {
            internal BasaltModelInfo Info;
            internal string[] TrackedPaths;
            internal long[] TrackedLengths;
            internal long[] TrackedWriteTicks;
        }

        private const int MaxInspectCacheEntries = 64;
        private static readonly object InspectCacheLock = new object();
        private static readonly Dictionary<string, CachedModelEntry> InspectCache =
            new Dictionary<string, CachedModelEntry>(StringComparer.OrdinalIgnoreCase);

        internal static BasaltModelInfo InspectCached(string path)
        {
            BasaltModelInfo cached;
            if (TryGetCached(path, out cached)) return cached;
            return Inspect(path);
        }

        internal static void InvalidateCache(string path = null)
        {
            lock (InspectCacheLock)
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    InspectCache.Clear();
                    return;
                }
                try { InspectCache.Remove(Path.GetFullPath(path)); }
                catch { InspectCache.Remove(path); }
            }
        }

        internal static bool TryGetCached(string path, out BasaltModelInfo info)
        {
            info = null;
            if (string.IsNullOrWhiteSpace(path)) return false;
            string full;
            try { full = Path.GetFullPath(path); }
            catch { return false; }

            CachedModelEntry entry;
            lock (InspectCacheLock)
            {
                if (!InspectCache.TryGetValue(full, out entry) || entry == null)
                {
                    return false;
                }
            }
            if (!MatchesTrackedFiles(entry))
            {
                lock (InspectCacheLock)
                {
                    InspectCache.Remove(full);
                }
                return false;
            }
            info = CloneInfo(entry.Info);
            return true;
        }

        private static bool MatchesTrackedFiles(CachedModelEntry entry)
        {
            if (entry.TrackedPaths == null || entry.TrackedPaths.Length == 0) return false;
            for (int i = 0; i < entry.TrackedPaths.Length; i++)
            {
                try
                {
                    var fi = new FileInfo(entry.TrackedPaths[i]);
                    if (!fi.Exists ||
                        fi.Length != entry.TrackedLengths[i] ||
                        fi.LastWriteTimeUtc.Ticks != entry.TrackedWriteTicks[i])
                    {
                        return false;
                    }
                }
                catch
                {
                    return false;
                }
            }
            return true;
        }

        private static void StoreCache(string fullPath, BasaltModelInfo info)
        {
            if (string.IsNullOrWhiteSpace(fullPath) || info == null || !info.Valid) return;
            var paths = new List<string>();
            paths.Add(fullPath);
            if (info.PartPaths != null)
            {
                foreach (string part in info.PartPaths)
                {
                    if (string.IsNullOrWhiteSpace(part)) continue;
                    string fp;
                    try { fp = Path.GetFullPath(part); }
                    catch { continue; }
                    if (!paths.Exists(p => string.Equals(p, fp, StringComparison.OrdinalIgnoreCase)))
                    {
                        paths.Add(fp);
                    }
                }
            }
            var lengths = new long[paths.Count];
            var ticks = new long[paths.Count];
            for (int i = 0; i < paths.Count; i++)
            {
                try
                {
                    var fi = new FileInfo(paths[i]);
                    if (!fi.Exists) return;
                    lengths[i] = fi.Length;
                    ticks[i] = fi.LastWriteTimeUtc.Ticks;
                }
                catch
                {
                    return;
                }
            }
            var entry = new CachedModelEntry
            {
                Info = CloneInfo(info),
                TrackedPaths = paths.ToArray(),
                TrackedLengths = lengths,
                TrackedWriteTicks = ticks
            };
            lock (InspectCacheLock)
            {
                if (InspectCache.Count >= MaxInspectCacheEntries && !InspectCache.ContainsKey(fullPath))
                {
                    InspectCache.Clear();
                }
                InspectCache[fullPath] = entry;
            }
        }

        private static BasaltModelInfo CloneInfo(BasaltModelInfo source)
        {
            if (source == null) return null;
            return new BasaltModelInfo
            {
                Path = source.Path,
                Name = source.Name,
                Valid = source.Valid,
                Error = source.Error,
                Problem = source.Problem,
                ProblemFile = source.ProblemFile,
                ExpectedMainFile = source.ExpectedMainFile,
                Version = source.Version,
                PartCount = source.PartCount,
                PartIndex = source.PartIndex,
                PartPaths = source.PartPaths == null ? new string[0] : (string[])source.PartPaths.Clone(),
                PackId = source.PackId,
                Architecture = source.Architecture,
                ContextLength = source.ContextLength,
                MetadataTruncated = source.MetadataTruncated,
                MetaPartIndex = source.MetaPartIndex,
                MetaOffset = source.MetaOffset,
                MetaBytesRead = source.MetaBytesRead,
                HasVision = source.HasVision,
                HasExperts = source.HasExperts,
                HasDrafter = source.HasDrafter,
                HasMtp = source.HasMtp,
                HasDflash2 = source.HasDflash2,
                HasDmtp = source.HasDmtp,
                HasDspark = source.HasDspark,
                DrafterBlockCount = source.DrafterBlockCount,
                BlockCount = source.BlockCount,
                KvAttentionLayers = source.KvAttentionLayers,
                ExpertFormat = source.ExpertFormat,
                DenseFormat = source.DenseFormat,
                ExpertBytes = source.ExpertBytes,
                GgufBytes = source.GgufBytes,
                HasHc8 = source.HasHc8,
                Length = source.Length
            };
        }

        internal static BasaltModelInfo Inspect(string path)
        {
            return InspectFresh(path);
        }

        internal static BasaltModelInfo InspectFresh(string path)
        {
            BasaltModelInfo info = InspectFile(path, false);
            if (!string.IsNullOrWhiteSpace(path))
            {
                try
                {
                    string full = Path.GetFullPath(path);
                    if (info != null && info.Valid)
                    {
                        StoreCache(full, info);
                    }
                    else
                    {
                        InvalidateCache(full);
                    }
                }
                catch { }
            }
            return info;
        }

        internal static bool HasValidHeader(string path)
        {
            bool valid = InspectFile(path, true).Valid;
            if (!valid && !string.IsNullOrWhiteSpace(path)) InvalidateCache(path);
            return valid;
        }

        private sealed class SectionRange
        {
            internal int Part;
            internal long Offset;
            internal long Size;
            internal byte[] Digest;
        }

        internal static string FormatLabel(BasaltModelInfo info)
        {
            if (info == null || !info.Valid || info.Version <= 0) return "BASALTMF";
            return "BASALTMF v" + info.Version +
                (info.PartCount > 1 ? " · " + info.PartCount + " 分片" : "");
        }

        internal static bool EngineSupportsPack(string engineVersion, BasaltModelInfo info)
        {
            if (info == null || !info.Valid || info.Version <= 2) return true;
            if (string.IsNullOrWhiteSpace(engineVersion)) return false;
            // Version 3 is refused by every engine older than 0.8.0, both
            // one-file v3 packs and split packs. Do not fall back to string
            // comparison: an unparseable version is not evidence of support.
            Match match = Regex.Match(engineVersion.Trim(), "^[vV]?([0-9]+(?:\\.[0-9]+){1,3})");
            Version version;
            if (!match.Success || !Version.TryParse(match.Groups[1].Value, out version))
                return false;
            return version.CompareTo(new Version(0, 8, 0)) >= 0;
        }

        internal static bool EngineSupportsPack(string engineVersion, BasaltModelInfo info,
            EngineChannelSnapshot channel)
        {
            if (info == null || !info.Valid || info.Version <= 2) return true;
            if (channel != null && channel.IsCommunity)
            {
                string reasonZh, reasonEn;
                return channel.SupportsPackVersion(info.Version, out reasonZh, out reasonEn);
            }
            return EngineSupportsPack(engineVersion, info);
        }

        internal static BasaltModelInfo InspectFile(string path, bool headerOnly)
        {
            var result = new BasaltModelInfo();
            result.Path = path;
            var streams = new List<FileStream>();
            try
            {
                if (string.IsNullOrWhiteSpace(path))
                    return Fail(result, "模型路径为空", BasaltModelProblem.PathInvalid);
                var file = new FileInfo(path);
                if (!file.Exists)
                    return Fail(result, "模型文件不存在", BasaltModelProblem.NotFound,
                        Path.GetFileName(path));
                result.Length = file.Length;
                if (result.Length < MinimumBytes)
                    return Fail(result, "模型文件过小", BasaltModelProblem.TooSmall,
                        Path.GetFileName(path));

                var root = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                streams.Add(root);
                byte[] header = ReadHeader(root);
                if (header == null || Encoding.ASCII.GetString(header, 0, 8) != "BASALTMF")
                    return Fail(result, "不是 BASALTMF 模型文件", BasaltModelProblem.NotBasalt,
                        Path.GetFileName(path));

                int version = BitConverter.ToInt32(header, 8);
                int count = BitConverter.ToInt32(header, 12);
                result.Version = version;
                if ((version != 2 && version != 3) || count < 2 || count > 511)
                    return Fail(result, "不支持的 BASALTMF 版本或段表长度",
                        BasaltModelProblem.UnsupportedFormat, Path.GetFileName(path));

                var sections = new Dictionary<string, SectionRange>(StringComparer.OrdinalIgnoreCase);
                var declaredSizes = new List<long>();
                var partPaths = new List<string>();
                var extraHeaders = new List<byte[]>();
                partPaths.Add(path);

                if (version == 2)
                {
                    if (header[24] != 0 || header[25] != 0)
                        return Fail(result, "v2 模型不能标记为分片");
                    if (64 + count * 128 > HeaderBytes)
                        return Fail(result, "v2 段表超出文件头");
                    declaredSizes.Add(result.Length);
                    if (!ReadSectionsV2(header, count, root, result.Length, 0, sections, result))
                        return result;
                }
                else
                {
                    long fileBytes = ReadUInt64(header, 16);
                    int partNumber = header[24];
                    int extraParts = header[25];
                    byte[] packId = new byte[32];
                    Array.Copy(header, 32, packId, 0, 32);
                    if (partNumber != 0)
                    {
                        string skippedName = Path.GetFileName(path);
                        string expectedMain = "";
                        Match partMatch = Regex.Match(skippedName,
                            @"^(.*)-\d{2,}\.basalt$", RegexOptions.IgnoreCase);
                        if (partMatch.Success)
                            expectedMain = partMatch.Groups[1].Value + "-01.basalt";
                        return Fail(result, "该文件是后续分片，请选择 -01 主文件",
                            BasaltModelProblem.SubsequentPart, skippedName, expectedMain);
                    }
                    if (extraParts > 98)
                        return Fail(result, "分片数量超出格式上限",
                            BasaltModelProblem.UnsupportedFormat, Path.GetFileName(path));
                    if (64L + (long)count * 128L + (long)extraParts * 40L > HeaderBytes)
                        return Fail(result, "分片索引超出文件头");
                    if (fileBytes < HeaderBytes || root.Length < fileBytes)
                        return Fail(result, "主分片长度与声明不符或被截断",
                            BasaltModelProblem.TruncatedPart, Path.GetFileName(path));
                    result.PartIndex = 0;
                    result.PackId = ToHex(packId);
                    declaredSizes.Add(fileBytes);

                    if (extraParts > 0)
                    {
                        string name = Path.GetFileName(path);
                        const string FirstSuffix = "-01.basalt";
                        if (!name.EndsWith(FirstSuffix, StringComparison.OrdinalIgnoreCase))
                            return Fail(result, "分片模型主文件必须命名为 -01.basalt");
                        string stem = name.Substring(0, name.Length - FirstSuffix.Length);
                        int tablePosition = 64 + count * 128;
                        for (int i = 1; i <= extraParts; i++)
                        {
                            int position = tablePosition + (i - 1) * 40;
                            long declared = ReadUInt64(header, position);
                            byte[] entryPackId = new byte[32];
                            Array.Copy(header, position + 8, entryPackId, 0, 32);
                            if (!BytesEqual(entryPackId, packId))
                                return Fail(result, "分片索引中的 pack_id 不一致");
                            string partName = stem + "-" + (i + 1).ToString("00",
                                CultureInfo.InvariantCulture) + ".basalt";
                            string partPath = Path.Combine(Path.GetDirectoryName(path) ?? "", partName);
                            var partInfo = new FileInfo(partPath);
                            if (!partInfo.Exists)
                                return Fail(result, "缺少模型分片：" + partName,
                                    BasaltModelProblem.MissingPart, partName);
                            if (declared < HeaderBytes || partInfo.Length < declared)
                                return Fail(result, "模型分片被截断：" + partName,
                                    BasaltModelProblem.TruncatedPart, partName);
                            var partStream = new FileStream(partPath, FileMode.Open, FileAccess.Read,
                                FileShare.Read | FileShare.Delete);
                            streams.Add(partStream);
                            byte[] partHeader = ReadHeader(partStream);
                            if (partHeader == null ||
                                Encoding.ASCII.GetString(partHeader, 0, 8) != "BASALTMF" ||
                                BitConverter.ToInt32(partHeader, 8) != 3 ||
                                partHeader[24] != i || partHeader[25] != extraParts ||
                                ReadUInt64(partHeader, 16) != declared)
                                return Fail(result, "模型分片与主分片不匹配：" + partName,
                                    BasaltModelProblem.PartMismatch, partName);
                            byte[] partPackId = new byte[32];
                            Array.Copy(partHeader, 32, partPackId, 0, 32);
                            if (!BytesEqual(partPackId, packId) || !BytesEqual(partPackId, entryPackId))
                                return Fail(result, "模型分片的 pack_id 不一致：" + partName,
                                    BasaltModelProblem.PartMismatch, partName);
                            partPaths.Add(partPath);
                            extraHeaders.Add(partHeader);
                            declaredSizes.Add(declared);
                        }
                    }
                    result.PartCount = extraParts + 1;
                    result.PartPaths = partPaths.ToArray();
                    long total = 0;
                    for (int i = 0; i < declaredSizes.Count; i++)
                    {
                        checked { total += declaredSizes[i]; }
                    }
                    result.Length = total;
                    if (!ReadSectionsV3(header, count, extraParts, declaredSizes, sections, result))
                        return result;
                    for (int p = 1; p <= extraParts; p++)
                    {
                        if (!ValidatePartTable(extraHeaders[p - 1], p, declaredSizes[p],
                            sections, result, Path.GetFileName(partPaths[p])))
                            return result;
                    }
                }

                result.PartPaths = partPaths.ToArray();
                result.PartCount = partPaths.Count;
                var rangesByPart = new List<List<SectionRange>>();
                for (int i = 0; i < partPaths.Count; i++) rangesByPart.Add(new List<SectionRange>());
                foreach (var pair in sections)
                {
                    if (pair.Value.Part < 0 || pair.Value.Part >= rangesByPart.Count)
                        return Fail(result, "段表引用了不存在的分片");
                    rangesByPart[pair.Value.Part].Add(pair.Value);
                }
                for (int part = 0; part < rangesByPart.Count; part++)
                {
                    var ranges = rangesByPart[part];
                    ranges.Sort(delegate(SectionRange left, SectionRange right)
                    {
                        return left.Offset.CompareTo(right.Offset);
                    });
                    for (int i = 1; i < ranges.Count; i++)
                    {
                        if (ranges[i - 1].Offset + ranges[i - 1].Size > ranges[i].Offset)
                            return Fail(result, "模型段区域发生重叠");
                    }
                }

                SectionRange metaSection;
                SectionRange ggufSection;
                if (!sections.TryGetValue("meta", out metaSection) ||
                    !sections.TryGetValue("gguf", out ggufSection))
                    return Fail(result, "模型缺少 meta 或 gguf 段",
                        BasaltModelProblem.MissingMeta, Path.GetFileName(path));
                if (metaSection.Size <= 1024 || ggufSection.Size <= 1024 * 1024)
                    return Fail(result, "模型 meta 或 gguf 段大小异常",
                        BasaltModelProblem.InvalidSection, Path.GetFileName(path));
                bool hasTokenizer = false;
                foreach (string name in sections.Keys)
                {
                    if (name.StartsWith("tokenizer/", StringComparison.OrdinalIgnoreCase))
                    {
                        hasTokenizer = true;
                        break;
                    }
                }
                if (!hasTokenizer)
                    return Fail(result, "模型缺少 tokenizer 段",
                        BasaltModelProblem.MissingTokenizer, Path.GetFileName(path));

                result.Valid = true;
                if (headerOnly) return result;
                result.GgufBytes = ggufSection.Size;
                SectionRange experts;
                if (sections.TryGetValue("experts", out experts)) result.ExpertBytes = experts.Size;
                result.HasHc8 = sections.ContainsKey("hc8");
                foreach (string name in sections.Keys)
                {
                    if (name.Equals("vision/mmproj", StringComparison.OrdinalIgnoreCase)) result.HasVision = true;
                    if (name.StartsWith("experts", StringComparison.OrdinalIgnoreCase)) result.HasExperts = true;
                    bool mtpSection = name.StartsWith("mtp/", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("mtp", StringComparison.OrdinalIgnoreCase);
                    bool dflashSection = name.Equals("dflash2", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("dflash2/", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("dfly", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("dfly/", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("dfly2", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("dfly2/", StringComparison.OrdinalIgnoreCase);
                    bool dmtpSection = name.Equals("dmtp", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("dmtp/", StringComparison.OrdinalIgnoreCase);
                    bool dsparkSection = name.Equals("dspark", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("dspark/", StringComparison.OrdinalIgnoreCase);
                    if (mtpSection) result.HasMtp = true;
                    if (dflashSection) result.HasDflash2 = true;
                    if (dmtpSection) result.HasDmtp = true;
                    if (dsparkSection) result.HasDspark = true;
                    if (mtpSection || dflashSection || dmtpSection || dsparkSection ||
                        name.Equals("assistant", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("assistant/", StringComparison.OrdinalIgnoreCase))
                    {
                        result.HasDrafter = true;
                    }
                }

                result.MetaPartIndex = metaSection.Part;
                Stream metaStream = streams[metaSection.Part];
                if (metaSection.Size > 0)
                {
                    ReadMeta(metaStream, metaSection.Offset, metaSection.Size, result);
                    result.ExpertFormat = FindExpertFormat(metaStream, metaSection.Offset,
                        metaSection.Size, result);
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                Fail(result, "读取模型失败：" + ex.Message, BasaltModelProblem.AccessDenied,
                    Path.GetFileName(path));
            }
            catch (FileNotFoundException ex)
            {
                Fail(result, "读取模型失败：" + ex.Message, BasaltModelProblem.NotFound,
                    Path.GetFileName(path));
            }
            catch (Exception ex)
            {
                Fail(result, "读取模型失败：" + ex.Message, BasaltModelProblem.ReadFailed,
                    Path.GetFileName(path));
            }
            finally
            {
                for (int i = 0; i < streams.Count; i++)
                {
                    try { streams[i].Dispose(); } catch { }
                }
            }
            if (result.Valid && string.IsNullOrWhiteSpace(result.ExpertFormat))
            {
                // A pack name is a secondary signal only when the header has
                // no checkpoint metadata (older packs and test fixtures).
                string fileName = Path.GetFileName(path ?? "");
                if (string.Equals(result.Architecture, "mistral5", StringComparison.OrdinalIgnoreCase) &&
                    fileName.IndexOf("MXFP4", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    result.ExpertFormat = "mxfp4";
                }
                else if (fileName.IndexOf("MXFP8", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    result.ExpertFormat = "mxfp8";
                }
                else if (fileName.IndexOf("NVFP4", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    result.ExpertFormat = "nvfp4";
                }
            }
            return result;
        }

        private static BasaltModelInfo Fail(BasaltModelInfo result, string message,
            BasaltModelProblem problem = BasaltModelProblem.InvalidSection,
            string problemFile = null, string expectedMain = null)
        {
            result.Valid = false;
            if (result.Problem == BasaltModelProblem.None)
            {
                result.Problem = problem;
                result.ProblemFile = problemFile ?? (string.IsNullOrWhiteSpace(result.Path)
                    ? "" : Path.GetFileName(result.Path));
                result.ExpectedMainFile = expectedMain ?? "";
            }
            if (string.IsNullOrEmpty(result.Error)) result.Error = message ?? "模型无效";
            return result;
        }

        private static byte[] ReadHeader(Stream stream)
        {
            if (stream.Length < 64) return null;
            byte[] header = new byte[HeaderBytes];
            int read = 0;
            stream.Position = 0;
            while (read < header.Length)
            {
                int got = stream.Read(header, read, header.Length - read);
                if (got <= 0) break;
                read += got;
            }
            return read < 64 ? null : header;
        }

        private static bool ReadSectionsV2(byte[] header, int count, Stream stream, long length,
            int part, Dictionary<string, SectionRange> sections, BasaltModelInfo result)
        {
            for (int i = 0; i < count; i++)
            {
                int position = 64 + i * 128;
                string name = DecodeName(header, position);
                if (string.IsNullOrWhiteSpace(name) || sections.ContainsKey(name))
                {
                    Fail(result, "v2 段名为空或重复");
                    return false;
                }
                long offset = BitConverter.ToInt64(header, position + 64);
                long size = BitConverter.ToInt64(header, position + 72);
                if (offset < HeaderBytes || size <= 0 || offset > length - size)
                {
                    Fail(result, "v2 段超出文件范围");
                    return false;
                }
                sections.Add(name, new SectionRange { Part = part, Offset = offset, Size = size });
            }
            return true;
        }

        private static bool ReadSectionsV3(byte[] header, int count, int extraParts,
            List<long> declaredSizes, Dictionary<string, SectionRange> sections, BasaltModelInfo result)
        {
            for (int i = 0; i < count; i++)
            {
                int position = 64 + i * 128;
                string name = DecodeName(header, position);
                if (string.IsNullOrWhiteSpace(name) || sections.ContainsKey(name))
                {
                    Fail(result, "v3 段名为空或重复");
                    return false;
                }
                long offset;
                long size;
                try
                {
                    offset = ReadUInt64(header, position + 64);
                    size = ReadUInt64(header, position + 72);
                }
                catch (OverflowException)
                {
                    Fail(result, "v3 段偏移溢出");
                    return false;
                }
                int part = header[position + 112];
                if (part < 0 || part > extraParts)
                {
                    Fail(result, "v3 段引用了不存在的分片");
                    return false;
                }
                long partLength = declaredSizes[part];
                if (size <= 0 || offset < HeaderBytes || offset > partLength ||
                    size > partLength - offset)
                {
                    Fail(result, "v3 段超出所属分片范围");
                    return false;
                }
                byte[] digest = new byte[32];
                Array.Copy(header, position + 80, digest, 0, 32);
                sections.Add(name, new SectionRange {
                    Part = part, Offset = offset, Size = size, Digest = digest });
            }
            return true;
        }

        private static bool ValidatePartTable(byte[] header, int part, long readDeclaredSize,
            Dictionary<string, SectionRange> sections, BasaltModelInfo result, string partName)
        {
            int count = BitConverter.ToInt32(header, 12);
            if (count < 3 || 64L + (long)count * 128L > HeaderBytes)
            {
                Fail(result, "分片段表长度异常", BasaltModelProblem.PartMismatch, partName);
                return false;
            }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int expectedCount = 0;
            foreach (var pair in sections)
                if (pair.Value.Part == part) expectedCount++;
            if (count != expectedCount)
            {
                Fail(result, "分片段表与主分片不一致", BasaltModelProblem.PartMismatch, partName);
                return false;
            }
            for (int i = 0; i < count; i++)
            {
                int position = 64 + i * 128;
                string name = DecodeName(header, position);
                long offset;
                long size;
                try
                {
                    offset = ReadUInt64(header, position + 64);
                    size = ReadUInt64(header, position + 72);
                }
                catch (OverflowException)
                {
                    Fail(result, "分片段偏移溢出", BasaltModelProblem.PartMismatch, partName);
                    return false;
                }
                if (string.IsNullOrWhiteSpace(name) || !seen.Add(name))
                {
                    Fail(result, "分片段名为空或重复", BasaltModelProblem.PartMismatch, partName);
                    return false;
                }
                SectionRange expected;
                if (!sections.TryGetValue(name, out expected) || expected.Part != part ||
                    expected.Offset != offset || expected.Size != size ||
                    header[position + 112] != (byte)part)
                {
                    Fail(result, "分片段表与主分片不一致", BasaltModelProblem.PartMismatch, partName);
                    return false;
                }
                if (expected.Digest == null)
                {
                    Fail(result, "分片段缺少哈希记录", BasaltModelProblem.PartMismatch, partName);
                    return false;
                }
                for (int b = 0; b < 32; b++)
                {
                    if (header[position + 80 + b] != expected.Digest[b])
                    {
                        Fail(result, "分片段哈希与主分片不一致", BasaltModelProblem.PartMismatch, partName);
                        return false;
                    }
                }
            }
            return true;
        }

        private static string DecodeName(byte[] header, int position)
        {
            int length = 0;
            while (length < 64 && header[position + length] != 0) length++;
            if (length <= 0 || length >= 64) return "";
            for (int i = length; i < 64; i++)
            {
                if (header[position + i] != 0) return "";
            }
            try
            {
                return new UTF8Encoding(false, true).GetString(header, position, length);
            }
            catch
            {
                return "";
            }
        }

        private static long ReadUInt64(byte[] buffer, int offset)
        {
            ulong value = BitConverter.ToUInt64(buffer, offset);
            if (value > (ulong)long.MaxValue) throw new OverflowException();
            return (long)value;
        }

        private static bool BytesEqual(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
                if (left[i] != right[i]) return false;
            return true;
        }

        private static string ToHex(byte[] bytes)
        {
            var builder = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++) builder.Append(bytes[i].ToString("x2"));
            return builder.ToString();
        }

        private static void ReadMeta(Stream stream, long offset, long size,
            BasaltModelInfo result)
        {
            long cap = Math.Min(size, MaximumMetaBytes);
            int initialLimit = (int)Math.Min(cap, 1024L * 1024L);
            byte[] initial = new byte[initialLimit];
            int n = ReadBytes(stream, offset, initial);
            string text = Encoding.UTF8.GetString(initial, 0, n);
            ApplyMeta(text, result);

            // Real packs keep the architecture and context keys near the start.
            // Only a pack with a large legal prefix needs the longer scan. Keep
            // reading to the cap so a key just past 64 KiB is still found, but
            // do not treat an unread tail as "the pack declared no limit".
            if ((result.Architecture.Length == 0 || result.ContextLength <= 0) &&
                n < cap)
            {
                byte[] full = new byte[(int)cap];
                Array.Copy(initial, full, n);
                int more = ReadBytes(stream, offset + n, full, n);
                n += more;
                text = Encoding.UTF8.GetString(full, 0, n);
                ApplyMeta(text, result);
            }

            result.MetaOffset = offset;
            result.MetaBytesRead = n;
            result.MetadataTruncated = n < size &&
                (result.Architecture.Length == 0 || result.ContextLength <= 0);
        }

        private static int ReadBytes(Stream stream, long offset, byte[] buffer)
        {
            return ReadBytes(stream, offset, buffer, 0);
        }

        private static int ReadBytes(Stream stream, long offset, byte[] buffer, int start)
        {
            stream.Position = offset;
            int read = start;
            while (read < buffer.Length)
            {
                int got = stream.Read(buffer, read, buffer.Length - read);
                if (got <= 0) break;
                read += got;
            }
            return read - start;
        }

        private static void ApplyMeta(string text, BasaltModelInfo result)
        {
            Match name = Regex.Match(text,
                "\"name\"\\s*:\\s*\"([^\"]+)\"");
            if (name.Success)
            {
                result.Name = name.Groups[1].Value;
            }
            Match architecture = Regex.Match(text,
                "\"general\\.architecture\"\\s*:\\s*\"([^\"]+)\"");
            if (architecture.Success)
            {
                result.Architecture = architecture.Groups[1].Value;
            }
            // Drafters are not always separate sections. Use the
            // pack's own metadata first; the architecture name alone
            // must not turn every Gemma pack into a speculative one.
            int drafterBlocks;
            if (TryPositiveInt(text, "gemma4.assistant.block_count", out drafterBlocks))
            {
                result.HasDrafter = true;
                result.DrafterBlockCount = drafterBlocks;
            }
            if (TryPositiveInt(text, "inkling2.dspark.block_count", out drafterBlocks))
            {
                result.HasDrafter = true;
                result.HasDspark = true;
                result.DrafterBlockCount = drafterBlocks;
            }
            if (TryPositiveInt(text, "inkling2.dflash2.block_count", out drafterBlocks) ||
                TryPositiveInt(text, "museglimmer.dflash.block_count", out drafterBlocks))
            {
                result.HasDrafter = true;
                result.HasDflash2 = true;
                result.DrafterBlockCount = drafterBlocks;
            }
            if (TryPositiveInt(text, "museglimmer.vision.block_count", out drafterBlocks) ||
                TryPositiveInt(text, "mistral5.vision.block_count", out drafterBlocks))
                result.HasVision = true;
            if (TryPositiveInt(text, "qwen35.nextn_predict_layers", out drafterBlocks) ||
                TryPositiveInt(text, "mistral5.nextn_predict_layers", out drafterBlocks))
            {
                result.HasDrafter = true;
                result.HasMtp = true;
            }
            // A read boundary can split an integer. Require a JSON delimiter
            // before accepting it, so ReadMeta can retry with the larger buffer.
            result.ContextLength = 0;
            if (result.Architecture.Length > 0)
            {
                result.ContextLength = ReadContext(text, result.Architecture + ".context_length");
            }
            if (result.ContextLength <= 0 &&
                string.Equals(result.Architecture.Trim(), "hy4flash", StringComparison.OrdinalIgnoreCase))
            {
                result.ContextLength = ReadContext(text, "hy_v4_flash.context_length");
            }
            if (result.ContextLength <= 0)
            {
                result.ContextLength = ReadContext(text, "context_length");
            }
            ReadAttentionLayout(text, result);
        }

        private static long ReadContext(string text, string key)
        {
            Match match = Regex.Match(text,
                "\"" + Regex.Escape(key) + "\"\\s*:\\s*([0-9]+)\\s*[,}]",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            long value;
            return match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        private static bool TryPositiveInt(string text, string key, out int value)
        {
            value = 0;
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(key)) return false;
            Match match = Regex.Match(text,
                "\"" + Regex.Escape(key) + "\"\\s*:\\s*(\\d+)",
                RegexOptions.IgnoreCase);
            return match.Success &&
                int.TryParse(match.Groups[1].Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out value) && value > 0;
        }

        /// <summary>
        /// Hybrid packs keep KV only on their full-attention layers; the
        /// recurrent layers hold a fixed state instead. The published KV
        /// coefficients are per cell, so the resident estimate must multiply
        /// them by that layer count rather than assume the whole block stack.
        /// </summary>
        private static void ReadAttentionLayout(string text, BasaltModelInfo result)
        {
            if (result == null || string.IsNullOrWhiteSpace(result.Architecture)) return;
            string architecture = Regex.Escape(result.Architecture);
            Match blocks = Regex.Match(text,
                "\"" + architecture + "\\.block_count\"\\s*:\\s*(\\d+)",
                RegexOptions.IgnoreCase);
            int blockCount;
            if (blocks.Success && int.TryParse(blocks.Groups[1].Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out blockCount) && blockCount > 0)
            {
                result.BlockCount = blockCount;
            }

            Match recurrent = Regex.Match(text,
                "\"" + architecture + "\\.attention\\.recurrent_layers\"\\s*:\\s*\\[([^\\]]*)\\]",
                RegexOptions.IgnoreCase);
            if (recurrent.Success)
            {
                MatchCollection values = Regex.Matches(recurrent.Groups[1].Value,
                    "true|false", RegexOptions.IgnoreCase);
                int attentionLayers = 0;
                foreach (Match value in values)
                {
                    if (string.Equals(value.Value, "false", StringComparison.OrdinalIgnoreCase))
                    {
                        attentionLayers++;
                    }
                }
                if (attentionLayers > 0)
                {
                    result.KvAttentionLayers = attentionLayers;
                    if (result.BlockCount <= 0) result.BlockCount = values.Count;
                    return;
                }
            }

            Match interval = Regex.Match(text,
                "\"" + architecture + "\\.full_attention_interval\"\\s*:\\s*(\\d+)",
                RegexOptions.IgnoreCase);
            int every;
            if (result.BlockCount > 0 && interval.Success &&
                int.TryParse(interval.Groups[1].Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out every) && every > 0)
            {
                result.KvAttentionLayers = (result.BlockCount + every - 1) / every;
            }
        }

        private static string FindExpertFormat(Stream stream, long offset, long size, BasaltModelInfo result)
        {
            if (stream == null || size <= 0)
            {
                return "";
            }
            const int ChunkBytes = 262144;
            const int OverlapBytes = 512;
            string carry = "";
            long remaining = size;
            long position = offset;
            try
            {
                while (remaining > 0)
                {
                    int request = (int)Math.Min(ChunkBytes, remaining);
                    byte[] buffer = new byte[request];
                    stream.Position = position;
                    int read = 0;
                    while (read < request)
                    {
                        int got = stream.Read(buffer, read, request - read);
                        if (got <= 0) break;
                        read += got;
                    }
                    if (read <= 0)
                    {
                        break;
                    }
                    string text = carry + Encoding.UTF8.GetString(buffer, 0, read);
                    if (result.DenseFormat.Length == 0)
                    {
                        Match dense = Regex.Match(text,
                            "\"dense\"\\s*:\\s*\\{\\s*\"projections\"\\s*:\\s*\"(Q6_K|Q8_0)\\b",
                            RegexOptions.IgnoreCase);
                        if (dense.Success) result.DenseFormat = dense.Groups[1].Value.ToUpperInvariant();
                    }
                    Match match = Regex.Match(text,
                        "\"experts\"\\s*:\\s*\\{\\s*\"format\"\\s*:\\s*\"([^\"]+)\"",
                        RegexOptions.IgnoreCase | RegexOptions.Singleline);
                    if (match.Success)
                    {
                        return match.Groups[1].Value.Trim().ToLowerInvariant();
                    }
                    int keep = Math.Min(OverlapBytes, text.Length);
                    carry = keep > 0 ? text.Substring(text.Length - keep) : "";
                    position += read;
                    remaining -= read;
                }
            }
            catch
            {
            }
            return "";
        }

        internal static bool HasMxfp8Experts(BasaltModelInfo info)
        {
            if (info == null || !info.Valid)
            {
                return false;
            }
            return string.Equals((info.ExpertFormat ?? "").Trim(), "mxfp8",
                StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsStqOrExl3(BasaltModelInfo info)
        {
            if (info == null || !info.Valid)
            {
                return false;
            }
            string format = (info.ExpertFormat ?? "").Trim().ToLowerInvariant();
            if (format == "stq" || format == "pair1" || format == "exl3")
            {
                return true;
            }
            string fileName = string.IsNullOrEmpty(info.Path) ? "" : Path.GetFileName(info.Path);
            string text = ((info.Name ?? "") + " " + fileName).ToLowerInvariant();
            return text.IndexOf("-stq-", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("stq-", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("-stq.", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("exl3", StringComparison.Ordinal) >= 0;
        }

        internal static bool FullQwenMxfp8(BasaltModelInfo info)
        {
            // The full Q8 pack supports peer. Expert-only MXFP8 splices do not.
            return HasMxfp8Experts(info) && info.HasHc8 && info.ExpertBytes > 0 &&
                info.GgufBytes > 20L * 1073741824 &&
                string.Equals(info.Architecture, "qwen4exp", StringComparison.OrdinalIgnoreCase) &&
                !IsFlashNext(info);
        }

        internal static bool SupportsPeerMode(BasaltModelInfo info)
        {
            if (info == null || !info.Valid ||
                (HasMxfp8Experts(info) && !FullQwenMxfp8(info)) || IsStqOrExl3(info))
            {
                return false;
            }
            switch ((info.Architecture ?? "").Trim().ToLowerInvariant())
            {
                case "qwen4exp":
                case "deepseek41":
                case "qwen35":
                case "hy4flash":
                case "mistral5":
                case "inkling2":
                case "ernie55":
                case "glm5next":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The KV format each shipped dialect accepts. Unknown architectures
        /// get null so the launcher leaves the config's value alone instead of
        /// guessing and making the engine refuse the start.
        /// </summary>
        internal static string DefaultKv(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return null;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            if (architecture == "qwen4exp")
            {
                // Qwen4 is measured at int8; Qwen3.8 Flash-Next keeps the
                // engine's fp16 default and trades VRAM for precision.
                return IsFlashNext(info) ? "fp16" : "int8";
            }
            if (architecture == "deepseek41") return "fp8";      // DeepSeek refuses int8/fp16 defaults
            if (architecture == "qwen35" || architecture == "qwen35moe") return "fp16";
            if (architecture == "hy4flash") return "fp16";
            if (architecture == "mistral5") return "fp8";
            if (architecture == "museglimmer" || architecture == "inkling2") return "fp16";
            if (architecture == "ernie55") return "fp8";
            if (architecture == "gemma4") return "fp16";
            return null;
        }

        internal static bool SupportsKv(BasaltModelInfo info, string kv)
        {
            if (info == null || !info.Valid || string.IsNullOrWhiteSpace(kv)) return true;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            switch (architecture)
            {
                case "qwen4exp":
                    return IsOne(kv, "fp16", "int8", "nvfp4", "q4_0", "k8v4", "k8v5");
                case "deepseek41":
                    return IsOne(kv, "fp8", "fp16");
                case "qwen35":
                case "qwen35moe":
                    return IsOne(kv, "fp16", "int8", "nvfp4", "k8v5");
                case "hy4flash":
                    return IsOne(kv, "fp16", "fp8");
                case "mistral5": return IsOne(kv, "fp8", "int8");
                case "museglimmer":
                case "inkling2":
                    return IsOne(kv, "fp16", "fp8", "int8", "nvfp4");
                case "ernie55":
                    return IsOne(kv, "fp8", "fp16");
                case "gemma4":
                    return IsOne(kv, "fp16", "fp8");
                case "glm5next":
                    return IsOne(kv, "fp16");
                default:
                    return true;
            }
        }

        internal static string[] SupportedKvValues(BasaltModelInfo info)
        {
            if (info == null || !info.Valid)
            {
                return new[] { "int8", "fp16", "fp8", "nvfp4", "q4_0", "k8v4", "k8v5" };
            }
            switch ((info.Architecture ?? "").Trim().ToLowerInvariant())
            {
                case "qwen4exp":
                    return new[] { "fp16", "int8", "nvfp4", "q4_0", "k8v4", "k8v5" };
                case "deepseek41":
                    return new[] { "fp8", "fp16" };
                case "qwen35":
                case "qwen35moe":
                    return new[] { "fp16", "int8", "nvfp4", "k8v5" };
                case "hy4flash":
                    return new[] { "fp16", "fp8" };
                case "mistral5": return new[] { "fp8", "int8" };
                case "museglimmer":
                case "inkling2":
                    return new[] { "fp16", "fp8", "int8", "nvfp4" };
                case "ernie55":
                    return new[] { "fp8", "fp16" };
                case "gemma4":
                    return new[] { "fp16", "fp8" };
                case "glm5next":
                    return new[] { "fp16" };
                default:
                    return new[] { "int8", "fp16", "fp8", "nvfp4", "q4_0", "k8v4", "k8v5" };
            }
        }

        internal static bool IsPackedKv(string kv)
        {
            return IsOne(kv, "nvfp4", "q4_0", "k8v4", "k8v5");
        }

        internal static bool IsFlashNext(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return false;
            // Use the pack's own identity. A parent folder named Flash-Next
            // must not change the dialect of an unrelated Qwen4 model.
            string text = (info.Name ?? "") + " " +
                Path.GetFileName(info.Path ?? "");
            return text.IndexOf("flash-next", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("flash next", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("qwen3.8-fn", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("qwen38-fn", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static bool IsOneSlot(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return false;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            return architecture == "glm5next" || architecture == "ernie55";
        }

        internal static int MaxRunning(BasaltModelInfo info)
        {
            return IsOneSlot(info) ? 1 : 64;
        }

        internal static int DefaultSpec(BasaltModelInfo info)
        {
            if (info == null || !info.Valid || !info.HasDrafter) return 0;
            switch ((info.Architecture ?? "").Trim().ToLowerInvariant())
            {
                case "museglimmer": return 16;
                case "mistral5": return 4;
                case "qwen4exp":
                    return 8;
                case "deepseek41":
                    return 6;
                case "qwen35":
                    return 16;
                case "qwen35moe":
                    return 8;
                case "hy4flash":
                    return 8;
                case "inkling2":
                    return info.DrafterBlockCount > 0 ? info.DrafterBlockCount : 16;
                case "ernie55":
                    return 8;
                case "gemma4":
                    return info.DrafterBlockCount > 0 ? info.DrafterBlockCount : 7;
                default:
                    return 0;
            }
        }

        internal static int DefaultSuffix(BasaltModelInfo info)
        {
            if (info == null || !info.Valid || !info.HasDrafter) return 0;
            return SupportsSuffixDraft(info) ? 3 : 0;
        }

        internal static bool IsQwen4Nvfp4BlockDrafter(BasaltModelInfo info)
        {
            return info != null && info.KvAttentionLayers == 10 && info.HasDflash2 &&
                string.Equals(info.Architecture, "qwen4exp", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(info.ExpertFormat, "nvfp4", StringComparison.OrdinalIgnoreCase) &&
                !IsFlashNext(info) &&
                !IsStqOrExl3(info);
        }

        internal static int MaxMtpWindowTokens(BasaltModelInfo info)
        {
            // The 0.8.0 block drafter can load a larger verification window but
            // fails on the first request ("a window of 12 rows" or 16 rows).
            // Protect both NVFP4 and STQ packs that share the qwen4exp DFlash2 drafter
            // without altering generic/other qwen4exp packs.
            if (IsQwen4Nvfp4BlockDrafter(info))
            {
                return 8;
            }
            if (info != null && IsStqOrExl3(info) &&
                info.KvAttentionLayers == 10 && info.HasDflash2 &&
                string.Equals(info.Architecture, "qwen4exp", StringComparison.OrdinalIgnoreCase) &&
                !IsFlashNext(info))
            {
                return 8;
            }
            return 16;
        }

        internal static int MaxSpec(BasaltModelInfo info)
        {
            if (info == null || !info.Valid || !info.HasDrafter) return 0;
            switch ((info.Architecture ?? "").Trim().ToLowerInvariant())
            {
                case "museglimmer": return 16;
                case "mistral5": return 4;
                case "qwen4exp":
                    return MaxMtpWindowTokens(info);
                case "qwen35":
                case "qwen35moe":
                    return 16;
                case "deepseek41":
                case "hy4flash":
                case "ernie55":
                case "glm5next":
                    return Math.Max(8, info.DrafterBlockCount);
                case "inkling2":
                    return Math.Max(16, info.DrafterBlockCount);
                case "gemma4":
                    return Math.Max(8, info.DrafterBlockCount);
                default:
                    return 8;
            }
        }

        internal static int DefaultVramReserve(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return 1024;
            if (IsFlashNext(info)) return 700;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            if (architecture == "hy4flash") return 1536;
            // A 12–16 GB card spends almost all of its VRAM on the weights: a
            // 12B FP8 load leaves roughly 1.5 GiB, so a 1 GiB reserve left the
            // KV pool at 0 MiB and the same model that a 24 GB card serves at
            // 256K refused to start. Even the smaller reserve may be too
            // large when other applications are using VRAM.
            int largest = LargestGpuTotalMib();
            if (largest > 0 && largest <= 20480) return 512;
            return 1024;
        }

        private static int LargestGpuTotalMib()
        {
            try
            {
                List<GpuReading> rows = GpuInfo.Read();
                double best = 0;
                foreach (GpuReading row in rows)
                {
                    if (row != null && row.MemoryTotalMib > best) best = row.MemoryTotalMib;
                }
                return (int)Math.Round(best);
            }
            catch
            {
                return 0;
            }
        }

        internal static int DefaultRamReserve(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return 2048;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            // ERNIE 5.5's shipped 16–32 GB-card profile reserves 24 GiB of
            // host RAM; leaving the generic 2 GiB lets the expert tier claim
            // memory the OS and guard need.
            if (architecture == "ernie55") return 24576;
            return 2048;
        }

        internal static int MinKvResident(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return 0;
            return string.Equals((info.Architecture ?? "").Trim(), "qwen4exp",
                StringComparison.OrdinalIgnoreCase) ? 20480 : 0;
        }

        internal static bool SupportsPrefill(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return false;
            // The 0.7.2 dialect only accepts the prefill chunking flags on the
            // qwen4exp family (Qwen4 and Flash-Next). Other families reject
            // --prefill and --prefill-cpu-share even when they have experts.
            return string.Equals((info.Architecture ?? "").Trim(),
                "qwen4exp", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool SupportsPrefillCpuShare(BasaltModelInfo info)
        {
            return SupportsPrefill(info);
        }

        internal static bool IsKnownArchitecture(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return false;
            switch ((info.Architecture ?? "").Trim().ToLowerInvariant())
            {
                case "qwen4exp":
                case "deepseek41":
                case "qwen35":
                case "qwen35moe":
                case "hy4flash":
                case "mistral5":
                case "museglimmer":
                case "inkling2":
                case "ernie55":
                case "gemma4":
                case "glm5next":
                    return true;
                default:
                    return false;
            }
        }

        internal static bool SupportsKvResident(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return false;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            return architecture == "qwen4exp" || architecture == "qwen35" ||
                architecture == "qwen35moe";
        }

        internal static bool CanUseKvResident(BasaltModelInfo info, string kv)
        {
            if (!SupportsKvResident(info)) return false;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            if (architecture == "qwen35" || architecture == "qwen35moe")
            {
                // Qwen3.8-27B and Qwen3.6-35B-A3B: fp16 and int8 can stay
                // resident on one card. nvfp4 and k8v5 run on one card but
                // not with --kv-resident.
                return string.IsNullOrWhiteSpace(kv) ||
                    string.Equals(kv.Trim(), "fp16", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(kv.Trim(), "int8", StringComparison.OrdinalIgnoreCase);
            }
            // Qwen4 / Flash-Next stream every KV layout from pinned RAM with
            // --kv-resident: q4_0 and nvfp4 keep the fused shared-window
            // decode, k8v4 and streamed fp16 take turns per slot but are
            // still supported (official model guides).
            return true;
        }

        /// <summary>
        /// Whether the KV layout may run with a second card. Qwen3.8-27B's
        /// nvfp4 and k8v5 are one-card formats: the engine refuses a second
        /// card in either gpu-mode with these precisions (official guide).
        /// </summary>
        internal static bool SupportsKvOnSecondCard(BasaltModelInfo info, string kv)
        {
            if (info == null || !info.Valid || string.IsNullOrWhiteSpace(kv)) return true;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            if (architecture == "qwen35" || architecture == "qwen35moe")
            {
                string format = kv.Trim().ToLowerInvariant();
                return format != "nvfp4" && format != "k8v5";
            }
            return true;
        }

        internal static bool SupportsSuffixDraft(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return false;
            // Prompt lookup rides the MTP drafter. The engine accepts it on
            // Qwen4 too (the docs' Flash-Next/27B table is stale).
            return info.HasDrafter && info.HasMtp &&
                !string.Equals(info.Architecture, "mistral5", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool HasDrafter(BasaltModelInfo info, string drafter)
        {
            if (info == null || !info.Valid || string.IsNullOrWhiteSpace(drafter))
                return false;
            if (string.Equals(drafter, "dflash2", StringComparison.OrdinalIgnoreCase))
                return info.HasDflash2;
            if (string.Equals(drafter, "mtp", StringComparison.OrdinalIgnoreCase))
                return info.HasMtp;
            if (string.Equals(drafter, "dmtp", StringComparison.OrdinalIgnoreCase))
                return info.HasDmtp;
            return false;
        }

        internal static bool SupportsDrafterChoice(BasaltModelInfo info)
        {
            // MTP drafter plus a block drafter (DFlash2 or its DMTP wrapper).
            // A pack with a single drafter keeps the engine's own choice.
            return info != null && info.Valid && info.HasMtp &&
                (info.HasDflash2 || info.HasDmtp);
        }

        internal static bool SupportsDraftExperts(BasaltModelInfo info)
        {
            if (info == null || !info.Valid || !info.HasDrafter) return false;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            return architecture == "deepseek41" || architecture == "ernie55";
        }

        internal static int DefaultDraftExperts(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return 0;
            return string.Equals((info.Architecture ?? "").Trim(), "deepseek41",
                StringComparison.OrdinalIgnoreCase) ? 32 : 0;
        }

        internal static bool SupportsMtpMaxT(BasaltModelInfo info)
        {
            // mtp-max-t is the Qwen4/Flash-Next MTP contract. Decide from the
            // architecture and the pack's MTP section, never the file name:
            // a renamed Qwen4 pack must keep the flag, a dense pack must not
            // receive it.
            return info != null && info.Valid && info.HasMtp &&
                string.Equals((info.Architecture ?? "").Trim(), "qwen4exp",
                    StringComparison.OrdinalIgnoreCase);
        }

        internal static bool SupportsMtpWindow(BasaltModelInfo info)
        {
            if (info == null || !info.Valid || !info.HasMtp) return false;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            return architecture == "qwen4exp" || IsFlashNext(info);
        }

        internal static bool SupportsPleIo(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return false;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            return architecture == "qwen4exp" || architecture == "deepseek41" ||
                architecture == "hy4flash";
        }

        internal static bool SupportsPleInflight(BasaltModelInfo info)
        {
            // ple-inflight only reads the n-gram table's direct-SSD path and
            // is currently measured on Qwen4. Other PLE models keep the
            // engine default instead of writing a flag their path ignores.
            return info != null && info.Valid &&
                string.Equals((info.Architecture ?? "").Trim(), "qwen4exp",
                    StringComparison.OrdinalIgnoreCase);
        }

        internal static bool SupportsExpertCache(BasaltModelInfo info)
        {
            if (info == null || !info.Valid || !info.HasExperts) return false;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            // DeepSeek and Inkling expose the same shared expert tier and
            // honour --expert-cache; the other MoE packs place experts
            // automatically and must not inherit this flag.
            return architecture == "qwen4exp" || architecture == "deepseek41" ||
                architecture == "inkling2" || architecture == "mistral5" || IsFlashNext(info);
        }

        internal static bool SupportsExpertResidency(BasaltModelInfo info)
        {
            if (info == null || !info.Valid || !info.HasExperts) return false;
            // Only the qwen4exp dialect (Qwen4 and Flash-Next) accepts the
            // resident/mmap/adapt family. expert-cache support is a different
            // capability and must not be used to expose these controls.
            return string.Equals((info.Architecture ?? "").Trim(),
                "qwen4exp", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool SupportsRelaxedDrafting(BasaltModelInfo info)
        {
            if (info == null || !info.Valid || !info.HasDrafter) return false;
            return string.Equals((info.Architecture ?? "").Trim(),
                "qwen4exp", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool SupportsLossyRouting(BasaltModelInfo info)
        {
            if (info == null || !info.Valid || !info.HasExperts) return false;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            if (architecture == "qwen4exp") return !IsStqOrExl3(info);
            return architecture == "deepseek41" || architecture == "hy4flash" ||
                architecture == "ernie55";
        }

        internal static string DefaultRoutePriorLabel(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return "";
            switch ((info.Architecture ?? "").Trim().ToLowerInvariant())
            {
                case "qwen4exp": return "0.5";
                case "deepseek41": return "0.1";
                case "hy4flash": return "0.01";
                case "ernie55": return "0.05";
                default: return "";
            }
        }

        internal static int MaxRouteTailSkip(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return 0;
            switch ((info.Architecture ?? "").Trim().ToLowerInvariant())
            {
                case "qwen4exp": return IsFlashNext(info) ? 9 : 7;
                case "deepseek41": return 5;
                case "hy4flash": return 15;
                case "ernie55": return 9;
                default: return 0;
            }
        }

        /// <summary>
        /// Gemma 4 packs declare 256K, but the 12B pack on a 16 GiB card holds
        /// that many tokens only with fp8 KV. Measured on a 5070 Ti: 256K with
        /// fp16 needs 8.2 GiB beside the weights and the engine refuses to
        /// start ("lower --max-context or --kv fp8"), while fp8 reaches ready;
        /// 128K with fp16 still starts. Switch only the launch copy, and only
        /// when the card is too small for the fp16 pool, so a preset the user
        /// wrote keeps its own precision.
        /// </summary>
        internal static string KvForContext(BasaltModelInfo info, string kv, long contextTokens,
            double cardMemoryMiB)
        {
            if (info == null || !info.Valid || string.IsNullOrWhiteSpace(kv)) return kv;
            if (!string.Equals((info.Architecture ?? "").Trim(), "gemma4",
                StringComparison.OrdinalIgnoreCase))
            {
                return kv;
            }
            // 128K fp16 already needs ~2 GiB beside the weights; on a 12–16 GB
            // card that is the difference between ready and an empty KV pool,
            // so the launch copy drops to fp8 there as well. 64K and below keep
            // the preset's own precision.
            if (!IsOne(kv, "fp16") || contextTokens < 131072) return kv;
            if (cardMemoryMiB <= 0 || cardMemoryMiB >= 24000) return kv;
            return "fp8";
        }

        internal static long ClampContext(BasaltModelInfo info, long requested)
        {
            if (info != null && info.Valid && info.ContextLength > 0 &&
                requested > info.ContextLength)
            {
                return info.ContextLength;
            }
            return requested;
        }

        internal static string DescribeArchitecture(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return "未知";
            return string.IsNullOrWhiteSpace(info.Architecture) ? "未知" : info.Architecture;
        }

        private static bool IsOne(string value, params string[] candidates)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            foreach (string candidate in candidates)
            {
                if (string.Equals(value.Trim(), candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// One model file can be configured under several aliases, each with its
    /// own cache and tuning. Loading, saving and launching must therefore use
    /// the same (path, alias) identity instead of the first path match.
    /// </summary>
    internal static class ModelIdentity
    {
        internal static string FullPath(string root, string configured)
        {
            if (string.IsNullOrWhiteSpace(configured)) return "";
            string text = configured.Trim().Replace('/', '\\');
            try
            {
                return Path.GetFullPath(Path.IsPathRooted(text) || string.IsNullOrWhiteSpace(root)
                    ? text
                    : Path.Combine(root, text));
            }
            catch
            {
                return text;
            }
        }

        internal static string AliasOf(Dictionary<string, object> entry, string root)
        {
            if (entry == null) return "";
            object alias;
            if (entry.TryGetValue("alias", out alias))
            {
                string text = Convert.ToString(alias).Trim();
                if (text.Length > 0) return text;
            }
            object model;
            if (!entry.TryGetValue("model", out model)) return "";
            return Path.GetFileNameWithoutExtension(FullPath(root, Convert.ToString(model)));
        }

        internal static bool MatchesAlias(Dictionary<string, object> entry, string root,
            string alias)
        {
            if (string.IsNullOrWhiteSpace(alias)) return true;
            return string.Equals(AliasOf(entry, root), alias.Trim(),
                StringComparison.OrdinalIgnoreCase);
        }

        internal static Dictionary<string, object> Find(IList models, string root,
            string modelPath, string alias)
        {
            if (models == null || models.Count == 0) return null;
            string target = FullPath(root, modelPath);
            var candidates = new List<Dictionary<string, object>>();
            foreach (object item in models)
            {
                var entry = item as Dictionary<string, object>;
                if (entry == null) continue;
                if (string.IsNullOrWhiteSpace(target))
                {
                    candidates.Add(entry);
                    continue;
                }
                object model;
                if (!entry.TryGetValue("model", out model)) continue;
                if (string.Equals(FullPath(root, Convert.ToString(model)), target,
                        StringComparison.OrdinalIgnoreCase))
                {
                    candidates.Add(entry);
                }
            }
            if (candidates.Count == 0) return null;
            if (!string.IsNullOrWhiteSpace(alias))
            {
                foreach (Dictionary<string, object> candidate in candidates)
                {
                    if (MatchesAlias(candidate, root, alias)) return candidate;
                }
                // A requested alias that none of the entries carries must not
                // silently resolve to a different alias of the same file.
                return null;
            }
            return candidates[0];
        }
    }
}
