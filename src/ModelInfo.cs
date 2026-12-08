using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace BasaltLauncher
{
    /// <summary>
    /// The parts of a .basalt header and meta section that decide whether a
    /// generated config can actually start. Reading is bounded to 64 KiB of
    /// header + 64 KiB of meta, so scanning a 30 GB model is cheap.
    /// </summary>
    internal sealed class BasaltModelInfo
    {
        public string Path;
        public bool Valid;
        public string Architecture = "";
        public long ContextLength;
        public bool HasVision;
        public bool HasExperts;
        public bool HasDrafter;
        public long Length;
    }

    internal static class BasaltModelInspector
    {
        private const int HeaderBytes = 65536;
        private const long MinimumBytes = 2L * 1024L * 1024L;

        internal static BasaltModelInfo Inspect(string path)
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
                        if (name.Length == 0 || sections.ContainsKey(name)) return result;
                        long offset = BitConverter.ToInt64(header, position + 64);
                        long size = BitConverter.ToInt64(header, position + 72);
                        if (offset < HeaderBytes || size <= 0 || offset > result.Length - size) return result;
                        sections.Add(name, new[] { offset, size });
                    }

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
                    foreach (string name in sections.Keys)
                    {
                        if (name.Equals("vision/mmproj", StringComparison.OrdinalIgnoreCase)) result.HasVision = true;
                        if (name.StartsWith("experts", StringComparison.OrdinalIgnoreCase)) result.HasExperts = true;
                        if (name.StartsWith("mtp/", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("mtp", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("dflash2", StringComparison.OrdinalIgnoreCase)) result.HasDrafter = true;
                    }

                    long[] meta;
                    if (sections.TryGetValue("meta", out meta) && meta[1] > 0)
                    {
                        int limit = (int)Math.Min(meta[1], 65536L);
                        byte[] buffer = new byte[limit];
                        stream.Position = meta[0];
                        int n = 0;
                        while (n < limit)
                        {
                            int got = stream.Read(buffer, n, limit - n);
                            if (got <= 0) break;
                            n += got;
                        }
                        string text = Encoding.UTF8.GetString(buffer, 0, n);
                        Match architecture = Regex.Match(text,
                            "\"general\\.architecture\"\\s*:\\s*\"([^\"]+)\"");
                        if (architecture.Success)
                        {
                            result.Architecture = architecture.Groups[1].Value;
                        }
                        if (result.Architecture.Length > 0)
                        {
                            Match context = Regex.Match(text,
                                "\"" + Regex.Escape(result.Architecture) +
                                "\\.context_length\"\\s*:\\s*(\\d+)",
                                RegexOptions.IgnoreCase);
                            long value;
                            if (context.Success && long.TryParse(context.Groups[1].Value,
                                    NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                            {
                                result.ContextLength = value;
                            }
                        }
                        if (result.ContextLength <= 0)
                        {
                            Match context = Regex.Match(text, "\"context_length\"\\s*:\\s*(\\d+)");
                            long value;
                            if (context.Success && long.TryParse(context.Groups[1].Value,
                                    NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                            {
                                result.ContextLength = value;
                            }
                        }
                    }
                }
            }
            catch
            {
                result.Valid = false;
            }
            return result;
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
            if (architecture == "qwen4exp") return "int8";       // Qwen4 / Flash-Next: measured and recommended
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
                    return false;
                default:
                    return true;
            }
        }

        internal static bool IsPackedKv(string kv)
        {
            return IsOne(kv, "nvfp4", "q4_0", "k8v4", "k8v5");
        }

        internal static bool IsFlashNext(BasaltModelInfo info)
        {
            return info != null && info.Valid &&
                string.Equals(info.Architecture, "qwen4exp", StringComparison.OrdinalIgnoreCase);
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
            return architecture == "qwen4exp" || architecture == "qwen35";
        }

        internal static bool CanUseKvResident(BasaltModelInfo info, string kv)
        {
            if (!SupportsKvResident(info) || IsPackedKv(kv)) return false;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            if (architecture == "qwen35")
            {
                return string.IsNullOrWhiteSpace(kv) ||
                    string.Equals(kv.Trim(), "fp16", StringComparison.OrdinalIgnoreCase);
            }
            return true;
        }

        internal static bool SupportsSuffixDraft(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return false;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            return architecture == "qwen4exp" || architecture == "qwen35";
        }

        internal static bool SupportsPleIo(BasaltModelInfo info)
        {
            if (info == null || !info.Valid) return false;
            string architecture = (info.Architecture ?? "").Trim().ToLowerInvariant();
            return architecture == "qwen4exp" || architecture == "deepseek41" ||
                architecture == "hy4flash";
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
}
