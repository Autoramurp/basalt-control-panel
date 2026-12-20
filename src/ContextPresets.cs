using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;

namespace BasaltLauncher
{
    /// <summary>
    /// One policy for the console's context presets and the context a
    /// model pack actually declares. Preset indices, labels and file names stay
    /// unchanged so old preferences and existing presets keep working; the
    /// preference loader migrates the pre-64K index schema once. Only the
    /// choices offered to the user are limited; the underlying config files are
    /// still generated with the engine-side clamp.
    /// </summary>
    internal static class ContextPresets
    {
        internal static int Count
        {
            get { return SetupWizardForm.ContextLabels.Length; }
        }

        internal static bool TryLimit(BasaltModelInfo info, out long limit)
        {
            limit = info != null && info.Valid ? info.ContextLength : 0;
            return limit > 0;
        }

        // Qwen4 and Flash-Next share qwen4exp. Only accept a verified
        // 256K shape and the pack's own name, never a user-supplied alias.
        internal static bool SupportsYarn(BasaltModelInfo info)
        {
            long limit;
            if (!TryLimit(info, out limit) || limit != 262144 || info.MetadataTruncated)
                return false;
            string name = (info.Name ?? "").Trim();
            switch ((info.Architecture ?? "").ToLowerInvariant())
            {
                case "qwen35moe":
                    return info.BlockCount == 40 &&
                        name.StartsWith("Qwen3.6-35B-A3B", StringComparison.OrdinalIgnoreCase);
                case "qwen35":
                    return info.BlockCount == 64 &&
                        name.StartsWith("Qwen3.8-27B", StringComparison.OrdinalIgnoreCase);
                case "qwen4exp":
                    return info.BlockCount == 48 &&
                        name.StartsWith("Qwen3.8-Flash-Next", StringComparison.OrdinalIgnoreCase);
                default:
                    return false;
            }
        }

        internal static bool EngineSupportsYarn(string root)
        {
            return EngineCapabilities.SupportsFlag(root, "rope-scaling") &&
                EngineCapabilities.SupportsFlag(root, "rope-scale");
        }

        internal static decimal YarnScale(BasaltModelInfo info, long tokens)
        {
            if (!SupportsYarn(info) || tokens <= info.ContextLength ||
                Array.IndexOf(SetupWizardForm.ContextTokens, tokens) < 0) return 0;
            return (decimal)tokens / info.ContextLength;
        }

        internal static string MenuLabel(BasaltModelInfo info, int index)
        {
            decimal scale = YarnScale(info, SetupWizardForm.ContextTokens[index]);
            string label = Label(info, index);
            return scale == 0 ? label : label + "   YaRN " +
                scale.ToString("0.#", CultureInfo.InvariantCulture) + "×";
        }

        internal static int[] AllIndexes()
        {
            var indexes = new int[Count];
            for (int i = 0; i < indexes.Length; i++)
            {
                indexes[i] = i;
            }
            return indexes;
        }

        /// <summary>
        /// The preset indices a model accepts. An unknown or incomplete header
        /// keeps all presets selectable. GPU planning cannot verify the limit.
        /// </summary>
        internal static int[] Indexes(BasaltModelInfo info)
        {
            long limit;
            if (!TryLimit(info, out limit))
            {
                return AllIndexes();
            }
            var indexes = new List<int>();
            for (int i = 0; i < Count; i++)
            {
                if (SetupWizardForm.ContextTokens[i] <= limit)
                {
                    indexes.Add(i);
                }
            }
            return indexes.ToArray();
        }

        internal static bool IsSelectable(BasaltModelInfo info, int index)
        {
            if (index < 0 || index >= Count)
            {
                return false;
            }
            long limit;
            return !TryLimit(info, out limit) ||
                SetupWizardForm.ContextTokens[index] <= limit;
        }

        /// <summary>
        /// Keeps a legal choice, otherwise takes the largest preset that does
        /// not exceed the model limit. An out-of-range preference is treated as
        /// the old default first. A pack below the lowest preset has no legal
        /// choice; keep the default slot so preset paths stay stable, and let
        /// the UI show the real limit while launch clamps max-context.
        /// </summary>
        internal static int Correct(BasaltModelInfo info, int requested)
        {
            if (requested < 0 || requested >= Count)
            {
                requested = SetupWizardForm.DefaultContextIndex;
            }
            long limit;
            if (!TryLimit(info, out limit))
            {
                return requested;
            }
            for (int i = requested; i >= 0; i--)
            {
                if (SetupWizardForm.ContextTokens[i] <= limit)
                {
                    return i;
                }
            }
            return SetupWizardForm.DefaultContextIndex;
        }

        internal static long EffectiveTokens(BasaltModelInfo info, int index)
        {
            if (index < 0 || index >= Count)
            {
                return 0;
            }
            return BasaltModelInspector.ClampContext(info, SetupWizardForm.ContextTokens[index]);
        }

        /// <summary>
        /// Largest preset not above the reported token count. Never rounds up:
        /// a service that reports 200000 tokens maps to 192K, not 256K.
        /// </summary>
        internal static int IndexForTokens(BasaltModelInfo info, long tokens)
        {
            if (tokens <= 0)
            {
                return -1;
            }
            long allowed = tokens;
            long limit;
            if (TryLimit(info, out limit) && allowed > limit)
            {
                allowed = limit;
            }
            for (int i = Count - 1; i >= 0; i--)
            {
                if (SetupWizardForm.ContextTokens[i] <= allowed)
                {
                    return i;
                }
            }
            return -1;
        }

        internal static string Label(BasaltModelInfo info, int index)
        {
            if (index < 0 || index >= Count)
            {
                return "";
            }
            long limit;
            if (TryLimit(info, out limit) &&
                limit < SetupWizardForm.ContextTokens[0])
            {
                return FormatTokens(limit);
            }
            return SetupWizardForm.ContextLabels[index];
        }

        internal static string ChipText(BasaltModelInfo info, int index, long runningTokens)
        {
            // Callers normally pass a corrected slot, but keep this display
            // helper safe if a stale preference reaches it directly. A running
            // service is stronger evidence than a stale slot: map its reported
            // tokens downward so the chip never claims a larger tier.
            long actual = runningTokens;
            long limit;
            bool hasLimit = TryLimit(info, out limit);
            if (actual > 0 && hasLimit && actual > limit)
            {
                // The service can report a larger engine value than the pack
                // declares (for example after an external config edit). The
                // pack limit is the verified ceiling, so show the effective
                // value that can actually be used.
                actual = limit;
            }
            if (actual > 0)
            {
                if (actual < SetupWizardForm.ContextTokens[0])
                {
                    // The service is running below the smallest preset. Showing
                    // a model or preset label here would claim more context than
                    // it has; the actual value wins even when the pack is 64K.
                    return FormatTokens(actual);
                }
                int runningIndex = IndexForTokens(info, actual);
                if (runningIndex >= 0)
                {
                    index = runningIndex;
                }
                else
                {
                    index = Correct(info, index);
                }
            }
            else
            {
                index = Correct(info, index);
            }
            if (hasLimit && limit < SetupWizardForm.ContextTokens[0])
            {
                return FormatTokens(limit);
            }
            if (index < 0 || index >= Count) return "";
            string label = SetupWizardForm.ContextLabels[index];
            return info != null && info.MetadataTruncated && !hasLimit && runningTokens <= 0
                ? label + "?" : label;
        }

        internal static string LimitText(BasaltModelInfo info)
        {
            long limit;
            return TryLimit(info, out limit) ? FormatTokens(limit) : null;
        }

        internal static string FooterText(BasaltModelInfo info)
        {
            long limit;
            if (!TryLimit(info, out limit))
            {
                if (info != null && info.MetadataTruncated)
                {
                    return UiLanguage.T("模型上限无法验证：元数据未读完整",
                        "Model limit unverified: metadata was not fully read");
                }
                return UiLanguage.T("模型上限未知，请核对所选档位",
                    "Model limit unknown. Check the selected context.");
            }
            if (limit < SetupWizardForm.ContextTokens[0])
            {
                string lowest = SetupWizardForm.ContextLabels[0];
                return UiLanguage.T("模型上限 " + FormatTokens(limit) + "，低于最低预设 " + lowest,
                    "Model limit " + FormatTokens(limit) + " is below the " + lowest + " preset");
            }
            return UiLanguage.T("模型上限 " + FormatTokens(limit),
                "Model limit " + FormatTokens(limit));
        }

        internal static string FormatTokens(long tokens)
        {
            if (tokens <= 0)
            {
                return "";
            }
            const long kilo = 1024;
            const long mega = 1024 * 1024;
            if (tokens % mega == 0)
            {
                return (tokens / mega).ToString(CultureInfo.InvariantCulture) + "M";
            }
            if (tokens % kilo == 0)
            {
                return (tokens / kilo).ToString(CultureInfo.InvariantCulture) + "K";
            }
            if (tokens % 1000 == 0)
            {
                return (tokens / 1000).ToString(CultureInfo.InvariantCulture) + "K";
            }
            // Truncate instead of rounding up so a display never promises more
            // context than the service reported.
            double value = Math.Floor(tokens / 100.0) / 10.0;
            return value.ToString("0.#", CultureInfo.InvariantCulture) + "K";
        }

        // The section table and the scanned meta bytes can be gigabytes apart.
        // Hash both ranges without reading the intervening weights.
        private static string FileStamp(FileStream stream, BasaltModelInfo info, int partIndex)
        {
            using (var hash = SHA256.Create())
            {
                var buffer = new byte[BasaltModelInspector.HeaderBytes];
                HashRange(stream, hash, buffer, 0, buffer.Length);
                if (partIndex == info.MetaPartIndex && info.MetaBytesRead > 0)
                {
                    HashRange(stream, hash, buffer, info.MetaOffset, info.MetaBytesRead);
                }
                hash.TransformFinalBlock(buffer, 0, 0);
                return Convert.ToBase64String(hash.Hash);
            }
        }

        private static void HashRange(FileStream stream, HashAlgorithm hash, byte[] buffer,
            long offset, int count)
        {
            stream.Position = offset;
            while (count > 0)
            {
                int read = stream.Read(buffer, 0, Math.Min(buffer.Length, count));
                if (read == 0) throw new EndOfStreamException();
                hash.TransformBlock(buffer, 0, read, null, 0);
                count -= read;
            }
        }

        private sealed class CachedPart
        {
            internal string Path;
            internal long Length;
            internal DateTime WriteUtc;
            internal DateTime CreationUtc;
            internal string Stamp;
        }

        private sealed class CachedInspection
        {
            internal CachedPart[] Parts;
            internal BasaltModelInfo Info;
        }

        private static readonly object cacheLock = new object();
        private static readonly Dictionary<string, CachedInspection> cache =
            new Dictionary<string, CachedInspection>(StringComparer.OrdinalIgnoreCase);

        private static CachedPart[] CaptureParts(BasaltModelInfo info)
        {
            var parts = new CachedPart[info.PartPaths.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                string partPath = info.PartPaths[i];
                var file = new FileInfo(partPath);
                using (var stream = new FileStream(file.FullName, FileMode.Open,
                    FileAccess.Read, FileShare.Read))
                {
                    parts[i] = new CachedPart
                    {
                        Path = file.FullName,
                        Length = stream.Length,
                        WriteUtc = file.LastWriteTimeUtc,
                        CreationUtc = file.CreationTimeUtc,
                        Stamp = FileStamp(stream, info, i)
                    };
                }
            }
            return parts;
        }

        private static bool PartsMatch(CachedInspection hit)
        {
            if (hit == null || hit.Info == null || hit.Parts == null) return false;
            for (int i = 0; i < hit.Parts.Length; i++)
            {
                CachedPart cached = hit.Parts[i];
                var file = new FileInfo(cached.Path);
                if (!file.Exists || file.Length != cached.Length ||
                    file.LastWriteTimeUtc != cached.WriteUtc ||
                    file.CreationTimeUtc != cached.CreationUtc) return false;
                try
                {
                    using (var stream = new FileStream(file.FullName, FileMode.Open,
                        FileAccess.Read, FileShare.ReadWrite))
                    {
                        if (FileStamp(stream, hit.Info, i) != cached.Stamp) return false;
                    }
                }
                catch
                {
                    return false;
                }
            }
            return true;
        }

        internal static BasaltModelInfo Inspect(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists) return null;
                // Hold a shared read lock across inspection and hashing so
                // both see the same file, even during model replacement.
                using (var stream = new FileStream(file.FullName, FileMode.Open,
                    FileAccess.Read, FileShare.Read))
                {
                    CachedInspection hit;
                    lock (cacheLock)
                    {
                        cache.TryGetValue(file.FullName, out hit);
                    }
                    if (hit != null && PartsMatch(hit))
                    {
                        return hit.Info;
                    }

                    BasaltModelInfo info = BasaltModelInspector.Inspect(file.FullName);
                    if (!info.Valid) return info;
                    var entry = new CachedInspection
                    {
                        Parts = CaptureParts(info),
                        Info = info
                    };
                    lock (cacheLock)
                    {
                        if (cache.Count >= 64) cache.Clear();
                        cache[file.FullName] = entry;
                    }
                    return info;
                }
            }
            catch (IOException)
            {
                // A writer may allow shared reads. Skip caching that snapshot.
                return BasaltModelInspector.Inspect(path);
            }
            catch
            {
                return null;
            }
        }
    }
}
