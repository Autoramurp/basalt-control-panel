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
    internal sealed class BasaltModelInfo
    {
        public string Path;
        public string Name = "";
        public bool Valid;
        public string Architecture = "";
        public long ContextLength;
        /// <summary>
        /// True when the meta section was larger than the scan cap and the
        /// declared context could not be read. In that case zero means
        /// "unverified", not "the pack declared no limit".
        /// </summary>
        public bool MetadataTruncated;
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

        internal static BasaltModelInfo Inspect(string path)
        {
            return InspectFile(path, false);
        }

        internal static bool HasValidHeader(string path)
        {
            return InspectFile(path, true).Valid;
        }

        private static BasaltModelInfo InspectFile(string path, bool headerOnly)
        {
            var result = new BasaltModelInfo();
            result.Path = path;
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return result;
                var file = new FileInfo(path);
                if (!file.Exists) return result;
                result.Length = file.Length;
                if (result.Length < MinimumBytes) return result;

                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    byte[] header = new byte[HeaderBytes];
                    int read = 0;
                    while (read < header.Length)
                    {
                        int got = stream.Read(header, read, header.Length - read);
                        if (got <= 0) break;
                        read += got;
                    }
                    if (read < 64 || Encoding.ASCII.GetString(header, 0, 8) != "BASALTMF") return result;

                    int version = BitConverter.ToInt32(header, 8);
                    int count = BitConverter.ToInt32(header, 12);
                    if (version != 2 || count < 3 || count > 511) return result;

                    var sections = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < count; i++)
                    {
                        int position = 64 + i * 128;
                        if (position + 80 > read) return result;
                        string name = Encoding.ASCII.GetString(header, position, 64).TrimEnd('\0');
                        if (string.IsNullOrWhiteSpace(name) || sections.ContainsKey(name)) return result;
                        long offset = BitConverter.ToInt64(header, position + 64);
                        long size = BitConverter.ToInt64(header, position + 72);
                        if (offset < HeaderBytes || size <= 0 || offset > result.Length - size) return result;
                        sections.Add(name, new[] { offset, size });
                    }

                    var ranges = new List<long[]>(sections.Values);
                    ranges.Sort((left, right) => left[0].CompareTo(right[0]));
                    for (int i = 1; i < ranges.Count; i++)
                        if (ranges[i - 1][0] + ranges[i - 1][1] > ranges[i][0]) return result;

                    long[] metaSection;
                    long[] ggufSection;
                    if (!sections.TryGetValue("meta", out metaSection) ||
                        !sections.TryGetValue("gguf", out ggufSection)) return result;
                    if (metaSection[1] <= 1024 || ggufSection[1] <= 1024 * 1024) return result;
                    bool hasTokenizer = false;
                    foreach (string name in sections.Keys)
                    {
                        if (name.StartsWith("tokenizer/", StringComparison.OrdinalIgnoreCase))
                        {
                            hasTokenizer = true;
                        }
                    }
                    if (!hasTokenizer) return result;

                    result.Valid = true;
                    if (headerOnly) return result;
                    result.GgufBytes = ggufSection[1];
                    long[] experts;
                    if (sections.TryGetValue("experts", out experts)) result.ExpertBytes = experts[1];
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

                    long[] meta;
                    if (sections.TryGetValue("meta", out meta) && meta[1] > 0)
                    {
                        ReadMeta(stream, meta[0], meta[1], result);
                        result.ExpertFormat = FindExpertFormat(stream, meta[0], meta[1], result);
                    }
                }
            }
            catch
            {
                result.Valid = false;
            }
            if (string.IsNullOrWhiteSpace(result.ExpertFormat))
            {
                // A pack name is a secondary signal only when the header has
                // no checkpoint metadata (older packs and test fixtures).
                string fileName = result.Valid ? Path.GetFileName(path ?? "") : "";
                if (fileName.IndexOf("MXFP8", StringComparison.OrdinalIgnoreCase) >= 0)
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
            if (TryPositiveInt(text, "inkling2.dflash2.block_count", out drafterBlocks))
            {
                result.HasDrafter = true;
                result.HasDflash2 = true;
                result.DrafterBlockCount = drafterBlocks;
            }
            if (TryPositiveInt(text, "qwen35.nextn_predict_layers", out drafterBlocks))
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
            if (architecture == "inkling2") return "fp16";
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

        internal static int MaxSpec(BasaltModelInfo info)
        {
            if (info == null || !info.Valid || !info.HasDrafter) return 0;
            switch ((info.Architecture ?? "").Trim().ToLowerInvariant())
            {
                case "qwen35":
                case "qwen4exp":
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
            return info.HasDrafter && info.HasMtp;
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
                architecture == "inkling2" || IsFlashNext(info);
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
