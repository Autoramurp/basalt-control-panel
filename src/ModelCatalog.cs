using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Linq;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Text;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    internal sealed class ModelCatalogPart
    {
        internal readonly string FileName;
        internal long Length;
        internal string Digest;
        internal string LastCommitId;
        internal string UpdatedAt;

        internal ModelCatalogPart(string fileName, long length, string digest)
        {
            FileName = fileName;
            Length = length;
            Digest = digest;
        }

        internal ModelCatalogPart Clone()
        {
            return new ModelCatalogPart(FileName, Length, Digest)
            {
                LastCommitId = LastCommitId,
                UpdatedAt = UpdatedAt
            };
        }
    }

    internal sealed class ModelCatalogEntry
    {
        internal readonly string Key;
        internal readonly string DisplayName;
        internal readonly string FileName;
        internal readonly string Repository;
        internal readonly string Description;
        internal readonly string FitNote;
        internal ModelCatalogPart[] ExtraParts;
        internal readonly bool ModelScopeMaster;
        internal string Revision;
        internal string Digest;
        internal long PrimaryLength;
        internal string PublishedAt;
        /// <summary>Total bytes of every file in the package (single file: its size).</summary>
        internal long Length;
        /// <summary>
        /// Context declared by the pinned package metadata. Zero means the
        /// catalog has no verified value; the installed file is authoritative.
        /// The value is bound to the exact file digest and length, not to a
        /// repository commit, so a README-only or metadata-only revision keeps
        /// the verified limit while an actual weight change clears it.
        /// </summary>
        internal long ContextLimit;
        internal string ContextLimitDigest;
        internal long ContextLimitLength;
        internal string ContextLimitSignature;
        internal bool UpdateAvailable;
        internal bool CheckFailed;
        internal bool MirrorOnly;
        internal string CheckedFolder;
        internal bool[] ScanMatched;
        internal ModelCatalogEntry Snapshot()
        {
            var copy = (ModelCatalogEntry)MemberwiseClone();
            if (ExtraParts != null)
            {
                copy.ExtraParts = new ModelCatalogPart[ExtraParts.Length];
                for (int i = 0; i < ExtraParts.Length; i++)
                    copy.ExtraParts[i] = ExtraParts[i].Clone();
            }
            copy.ScanMatched = new bool[FileCount];
            copy.CheckedFolder = CheckedFolder;
            return copy;
        }

        internal bool HasUpdate(string folder)
        {
            return UpdateAvailable && string.Equals(CheckedFolder, folder, StringComparison.OrdinalIgnoreCase);
        }
        internal string UpdatedAt;
        internal string LastCommitId;

        internal ModelCatalogEntry(
            string key, string displayName, string fileName, string repository,
            string revision, long length, string digest, string description, string fitNote,
            string publishedAt, ModelCatalogPart[] extraParts = null, bool modelScopeMaster = false)
        {
            Key = key;
            DisplayName = displayName;
            FileName = fileName;
            Repository = repository;
            Revision = revision;
            PrimaryLength = Math.Max(0, length - ExtraPartTotal(extraParts));
            Length = length;
            Digest = digest;
            Description = description;
            FitNote = fitNote;
            PublishedAt = publishedAt;
            ExtraParts = extraParts ?? new ModelCatalogPart[0];
            ModelScopeMaster = modelScopeMaster;
            ScanMatched = new bool[1 + ExtraParts.Length];
        }

        internal int FileCount
        {
            get { return 1 + (ExtraParts == null ? 0 : ExtraParts.Length); }
        }

        private static long ExtraPartTotal(ModelCatalogPart[] parts)
        {
            long total = 0;
            if (parts == null) return total;
            for (int i = 0; i < parts.Length; i++) total += Math.Max(0, parts[i].Length);
            return total;
        }

        internal void RecalculateLength()
        {
            Length = PrimaryLength + ExtraPartTotal(ExtraParts);
        }

        internal string FileNameAt(int index)
        {
            return index == 0 ? FileName : ExtraParts[index - 1].FileName;
        }

        internal long LengthAt(int index)
        {
            return index == 0 ? PrimaryLength : ExtraParts[index - 1].Length;
        }

        internal string DigestAt(int index)
        {
            return index == 0 ? Digest : ExtraParts[index - 1].Digest;
        }

        internal int FindFileName(string fileName)
        {
            if (string.Equals(FileName, fileName, StringComparison.Ordinal)) return 0;
            if (ExtraParts != null)
            {
                for (int i = 0; i < ExtraParts.Length; i++)
                {
                    if (string.Equals(ExtraParts[i].FileName, fileName, StringComparison.Ordinal))
                        return i + 1;
                }
            }
            return -1;
        }

        internal bool AllScanMatched
        {
            get
            {
                if (ScanMatched == null || ScanMatched.Length != FileCount) return false;
                for (int i = 0; i < ScanMatched.Length; i++)
                    if (!ScanMatched[i]) return false;
                return true;
            }
        }

        internal string PackageSignature()
        {
            var builder = new StringBuilder();
            for (int i = 0; i < FileCount; i++)
            {
                builder.Append(FileNameAt(i)).Append('|').Append(LengthAt(i))
                    .Append('|').Append(DigestAt(i) ?? "").Append(';');
            }
            return builder.ToString();
        }

        internal string SourceUrl
        {
            get { return DownloadMirrors.HfMirror + Repository; }
        }

        /// <summary>
        /// The changelog for this model is the commit that last changed its
        /// own weight file, not the repository head (which often moves for
        /// README or website edits). Fall back to the file history when the
        /// exact commit is not known yet.
        /// </summary>
        internal string NotesUrl
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(LastCommitId))
                {
                    return (MirrorOnly ? SourceUrl : DownloadMirrors.HfOfficial + Repository) + "/commit/" + LastCommitId;
                }
                return SourceUrl + "/commits/main/" + Uri.EscapeDataString(FileName);
            }
        }

        internal string SizeText
        {
            get { return ModelCatalog.FormatSize(Length); }
        }

        internal string FullPath(string modelsFolder)
        {
            return Path.Combine(modelsFolder, FileName);
        }

        internal string FullPath(string modelsFolder, string fileName)
        {
            return Path.Combine(modelsFolder, fileName);
        }

        internal bool IsInstalled(string modelsFolder)
        {
            try
            {
                string path = FullPath(modelsFolder);
                if (!File.Exists(path)) return false;
                for (int i = 1; i < FileCount; i++)
                    if (!File.Exists(FullPath(modelsFolder, FileNameAt(i)))) return false;
                return BasaltModelValidator.IsUsable(path);
            }
            catch
            {
                return false;
            }
        }

        internal bool MatchesInstalledSize(string modelsFolder)
        {
            try
            {
                for (int i = 0; i < FileCount; i++)
                {
                    string path = FullPath(modelsFolder, FileNameAt(i));
                    if (!File.Exists(path)) return false;
                    if (new FileInfo(path).Length != LengthAt(i)) return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal string DownloadPath(string folder)
        {
            return FullPath(folder) + "." + Revision + ".download";
        }

        internal string DownloadPath(string folder, int index)
        {
            return FullPath(folder, FileNameAt(index)) + "." + Revision + ".download";
        }

        internal bool HasPartial(string modelsFolder)
        {
            try
            {
                if (!Directory.Exists(modelsFolder)) return false;
                for (int i = 0; i < FileCount; i++)
                {
                    string path = DownloadPath(modelsFolder, i);
                    long length = LengthAt(i);
                    string digest = DigestAt(i);
                    if (File.Exists(path) && new FileInfo(path).Length == length) return true;
                    string partial = path + ".part";
                    if (!File.Exists(partial)) continue;
                    long partialLength = new FileInfo(partial).Length;
                    if (partialLength == length) return true;
                    if (partialLength > 0 && partialLength < length &&
                        FileDownloader.PreparePartial(partial, partial + ".meta", digest, length, false) == partialLength)
                        return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }
    }

    internal static class ModelCatalog
    {
        // Length and Digest always describe the exact pinned Basalt file.
        // PublishedAt is the first public weight release of the upstream
        // model or the community variant. Use null if unverified.
        internal static readonly ModelCatalogEntry[] All =
        {
            new ModelCatalogEntry(
                "gemma-4-12b",
                "Gemma 4 12B",
                "Gemma-4-12B-it-F8.basalt",
                "jesdga/Gemma-4-Basalt",
                "aec7c37c4ed2c0066d56d8597aa064f0114c81e6",
                14386134288L,
                "d6d9f4bcf403670d2de631fb151ddc48d4d4dc3308c34c98248938675188d2b8",
                "12B · F8 · 单文件 Basalt 模型",
                "F8 · 8-bit",
                "2026-06-03",
                null,
                true),
            new ModelCatalogEntry(
                "gemma-4-26b-a4b",
                "Gemma 4 26B A4B",
                "Gemma-4-26B-A4B-it-NVFP4-F8.basalt",
                "jesdga/Gemma-4-Basalt",
                "aec7c37c4ed2c0066d56d8597aa064f0114c81e6",
                18425226881L,
                "47b5c5a4fcabee663544a4a6b1f7551bfe780b4925b02b6f1cd0ff5ae8e2db9d",
                "26B MoE · 4B 激活 · NVFP4-F8 · 带视觉",
                "26B A4B · NVFP4",
                "2026-04-02",
                null,
                true),
            new ModelCatalogEntry(
                "gemma-4-31b",
                "Gemma 4 31B",
                "Gemma-4-31B-it-NVFP4-F8.basalt",
                "jesdga/Gemma-4-Basalt",
                "aec7c37c4ed2c0066d56d8597aa064f0114c81e6",
                26128119876L,
                "acafc6548e0ce2ca604c5940c961d114fa126100c2a74376312ced42b0040e2c",
                "31B dense · NVFP4-F8 · 带视觉",
                "31B · dense",
                "2026-04-02",
                null,
                true),
            new ModelCatalogEntry(
                "muse-glimmer-1.5-30b", "Muse Glimmer 1.5 30B",
                "Muse-Glimmer-1.5-30B-NVFP4.basalt",
                "jesdga/Muse-Glimmer-1.5-Basalt",
                "cc9927ff66a17699b784c3840ca2537e61a841d3",
                19307681408L,
                "81e22de281e86879333edc91f5a0b1c9e0bbd98c58f9a6da013921260cab385e",
                "Muse Glimmer 1.5 30B · NVFP4", "NVFP4", "2026-12-19", null, true),
            new ModelCatalogEntry(
                "mistral-5-nano", "Mistral 5 Nano Preview",
                "Mistral-5-Nano-Preview-MXFP4.basalt",
                "jesdga/Mistral-5-Nano-Basalt",
                "3a5683425369909fd2b9cb48fb8793567c6e156b",
                59214119810L,
                "a4112e8130f4ac34979a4e3b41ef93327786e5cb85a8ccc64d8a25a653fcc200",
                "Mistral 5 Nano Preview · MXFP4", "MXFP4", "2026-12-19", null, true),
            new ModelCatalogEntry(
                "inkling-2-mini",
                "Inkling 2 Mini",
                "Inkling-2-Mini-NVFP4-MX8.basalt",
                "jesdga/Inkling-2-Mini-Basalt",
                "9a5ef396a53796613dac88d671324d4d987e349c",
                19606374189L,
                "28ec70723feaa037942a02f55b9d5e898276f3e62a3b1fa083745f932a041b99",
                "Inkling 2 Mini · NVFP4-MX8",
                "NVFP4-MX8",
                "2026-11-20",
                null,
                true),
            new ModelCatalogEntry(
                "qwen3.6-35b-a3b",
                "Qwen3.6-35B-A3B",
                "Qwen3.6-35B-A3B-NVFP4.basalt",
                "jesdga/Qwen3.6-35B-A3B-Basalt",
                "6db0622af0e2027f6537c9e5d48ee537d429d63c",
                22642604981L,
                "57fca1e920fce077e917c5a9d3b9e9f7052a2d94c627d67a8c26ef6472bbd536",
                "35B MoE · 3B 激活 · NVFP4",
                "NVFP4 · 4-bit",
                "2026-04-16",
                null,
                true),
            new ModelCatalogEntry(
                "qwen4-35b-a3b",
                "Qwen4-35B-A3B · NVFP4",
                "Qwen4-35B-A3B-NVFP4.basalt",
                "jesdga/Qwen4-35B-A3B-Basalt",
                "4fb875b2d5464e9e0db9071a43d78f9786720b03",
                34384266513L,
                "09bc931b1a7b8e2544fcc2b9d8c567f72e778fd4b4cbad0d7c21f7a74e3d07c0",
                "35B MoE · 3B 激活 · NVFP4 · 速度优先",
                "NVFP4 · 4-bit",
                "2026-12-04",
                null,
                true),
            new ModelCatalogEntry(
                "qwen4-35b-a3b-mxfp8",
                "Qwen4-35B-A3B · MXFP8",
                "Qwen4-35B-A3B-MXFP8.basalt",
                "jesdga/Qwen4-35B-A3B-Basalt",
                "4fb875b2d5464e9e0db9071a43d78f9786720b03",
                61871688510L,
                "70435cdeaa6df633b8244d4b0ae115926338e8c713f7007f22d8def74e6b73c6",
                "35B MoE · 3B 激活 · MXFP8 · 质量优先",
                "MXFP8 · 8-bit",
                "2026-12-04",
                null,
                true),
            new ModelCatalogEntry(
                "qwen3.8-27b",
                "Qwen3.8-27B",
                "Qwen3.8-27B-QUASAR-NVFP4.basalt",
                "jesdga/Qwen3.8-27B-Basalt",
                "10c9a90e0bf9e0809c37ae439c735647b835b74e",
                21149505930L,
                "5ec89e71b4bd461a5abf607825d3cd99e74d2476b8ba087fd690f09a067919ba",
                "27B dense · QUASAR NVFP4 · 带视觉",
                "27B · dense",
                "2026-08-14",
                null,
                true),
            new ModelCatalogEntry(
                "qwen3.8-flash-next",
                "Qwen3.8 Flash-Next",
                "Qwen3.8-FN-NVFP4-DQ6_K.basalt",
                "jesdga/Qwen3.8-Flash-Next-Basalt",
                "ba4f945556ceab750076bdbea8b1b3a7b8bf34a8",
                131681979197L,
                "177f9b70c63ecd7efd17fc705ad85a8c8253d59e4f04dd10a001b556d15fad33",
                "Qwen3.8 Flash-Next · 长上下文 MoE · NVFP4",
                "MoE · 长上下文",
                "2026-08-26",
                null,
                true),
            new ModelCatalogEntry(
                "deepseek-v4.1-flash",
                "DeepSeek V4.1 Flash",
                "DeepSeek-V4.1-Flash-1017-UD-IQ1_M.basalt",
                "jesdga/DeepSeek-V4.1-Flash-1017-Basalt",
                "621661e913cb76e363bf14235667d3b5c0f787d4",
                259973824987L,
                "1cd706a3de0dca2623e7461c9eb2f4c916aa26a3ad9e3d90ee10e5730f8ae942",
                "DeepSeek V4.1 Flash · 长上下文 MoE · IQ1_M",
                "MoE · 1M context",
                "2026-10-17",
                null,
                true),
            new ModelCatalogEntry(
                "deepseek-v4.1-flash-1214-iq1-m",
                "DeepSeek V4.1 Flash 1214 · UD-IQ1_M",
                "DeepSeek-V4.1-Flash-1214-UD-IQ1_M.basalt",
                "jesdga/DeepSeek-V4.1-Flash-1214-Basalt",
                "2370588d40897ed5d0c189e4bfad05edb5fddba0",
                259957052610L,
                "2417c22e6485749cff27a308d6816ef6a02f1ca95412877e2110f5709846b4c3",
                "DeepSeek V4.1 Flash 1214 · 长上下文 MoE · UD-IQ1_M 单文件",
                "MoE · IQ1_M · 单文件",
                "2026-12-14",
                null,
                true),
            new ModelCatalogEntry(
                "deepseek-v4.1-flash-1214-mxfp4",
                "DeepSeek V4.1 Flash 1214 · 原生 MXFP4",
                "DeepSeek-V4.1-Flash-1214-01.basalt",
                "jesdga/DeepSeek-V4.1-Flash-1214-Basalt",
                "2370588d40897ed5d0c189e4bfad05edb5fddba0",
                510747237457L,
                "8e4eff92411240ae426dbc2a4712b610317f6a013017bd6c6290af20fef9ad5c",
                "DeepSeek V4.1 Flash 1214 · 长上下文 MoE · 原生 MXFP4 双分片",
                "MoE · MXFP4 · 双分片",
                "2026-12-14",
                new[]
                {
                    new ModelCatalogPart(
                        "DeepSeek-V4.1-Flash-1214-02.basalt",
                        221954725700L,
                        "4ec246e59ccaec4e13e7825b71a477fcd34aeac5be2af86850e11d5b912b82e9")
                },
                true),
            new ModelCatalogEntry(
                "hy4-flash",
                "Hy4-flash",
                "Hy4-flash-NVFP4.basalt",
                "jesdga/Hy4-flash-Basalt",
                "598f2ceedba9e1e5821dcb1c83e8530707069928",
                158746168309L,
                "f719c779ed92235e74c40cbb5b1555d6007cf51c073d43ca8ff4eb7e9b340178",
                "Hy4-flash · MoE · NVFP4 · 带视觉",
                "MoE · 1M context",
                "2026-11-18",
                null,
                true),
            new ModelCatalogEntry(
                "ernie-5.5-flash",
                "ERNIE 5.5 Flash",
                "ERNIE-5.5-Flash-Preview-MXFP4.basalt",
                "florian862-art/ERNIE-5.5-Flash-Preview-Basalt",
                "6f4da56e8b04b66800708620dc9d8d2f621dd047",
                166719235602L,
                "7af8cd7a90ce86c269c4fbe5a24f0b5f40266d5f72d054ba9999a7edda088728",
                "ERNIE 5.5 Flash Preview · MXFP4 · 文本模型",
                "MoE · 1M context · text",
                "2026-11-23")
        };

        // Third-party builds published by the community. They use the same
        // Basalt v2 container and downloader, but they are not official
        // releases: show a clear warning and keep the source repository visible.
        internal static readonly ModelCatalogEntry[] Community =
        {
            new ModelCatalogEntry(
                "community-qwen4-35b-abliterated",
                "Qwen4-35B-A3B Abliterated",
                "Qwen4-35B-A3B-abliterated-NVFP4.basalt",
                "SC117/Qwen4-35B-A3B-abliterated-Basalt",
                "7128ed3fd8ca1e1de5fda770f5a7eaeadaf0f41c",
                34384266513L,
                "75c5399dafda59944137ffc470882b0e9fb006957697ee32deadefb84ed36edf",
                "社区 Qwen4 35B · 非官方 abliterated 版本",
                "NVFP4 · 社区包",
                "2026-12-04"),
            new ModelCatalogEntry(
                "community-qwen4-35b-uncensored",
                "Qwen4-35B-A3B Uncensored",
                "Qwen4-35B-A3B-Uncensored-NVFP4.basalt",
                "Shockem/Qwen4-35B-A3B-Uncensored-NVFP4-Basalt",
                "9502d598e5b5d6daf6a52e1d3a4c971a4371f1b1",
                44880788958L,
                "431352ddd13caeceae9613a6f33ddb7cff24a68b182b0bc177c85ac479b6bc20",
                "社区 Qwen4 35B · 非官方 uncensored 版本",
                "NVFP4 · 社区包",
                "2026-12-04"),
            new ModelCatalogEntry(
                "community-qwen38-fn-uncensored-dq6",
                "Qwen3.8 Flash-Next Uncensored · DQ6_K",
                "Qwen3.8-FN-Uncensored-NVFP4-DQ6_K.basalt",
                "klee100/Qwen3.8-Flash-Next-Uncensored-Basalt",
                "946f814d5e4152433186af4aacb3ad4d497691f4",
                131682014461L,
                "3fda8f4c1b1399bdd2502c66c8c5d1129fe0edccc5fb4963fd69f5a8174e9b33",
                "社区 Flash-Next · 非官方 uncensored · DQ6_K",
                "MoE · 长上下文 · 社区包",
                "2026-08-26"),
            new ModelCatalogEntry(
                "community-qwen38-fn-uncensored-dq8",
                "Qwen3.8 Flash-Next Uncensored · DQ8",
                "Qwen3.8-FN-Uncensored-NVFP4-DQ8.basalt",
                "klee100/Qwen3.8-Flash-Next-Uncensored-Basalt",
                "946f814d5e4152433186af4aacb3ad4d497691f4",
                132367782911L,
                "d7a0bcf4c7831c7ce8cae387d316f7db48e5c46007141f6b58ba2053b9be9f05",
                "社区 Flash-Next · 非官方 uncensored · DQ8",
                "MoE · 长上下文 · 社区包",
                "2026-08-26"),
            new ModelCatalogEntry(
                "community-gemma4-26b-heretic",
                "Gemma 4 26B A4B Uncensored (Heretic)",
                "Gemma-4-26B-A4B-it-ultra-uncensored-heretic-NVFP4-F8.basalt",
                "reah74/Gemma-4-26B-A4B-it-ultra-uncensored-heretic-Basalt",
                "836ff388a188a4f812f47a27b69dea9f8172d6c5",
                18425225562L,
                "4bff20da720b02746495d25fb4b764c4cce611265e9c8b4f537deedc9726be42",
                "社区 Gemma 4 26B A4B · 非官方 uncensored heretic",
                "26B A4B · NVFP4 · 社区包",
                "2026-04-07"),
            new ModelCatalogEntry(
                "community-inkling2-mini-uncensored",
                "Inkling 2 Mini Uncensored",
                "Inkling-2-Mini-Uncensored-NVFP4-MX8-DFlash2.basalt",
                "ykarout/Inkling-2-Mini-Uncensored-Basalt",
                "520be7e287f52ca33282d540cd667fffeb16003f",
                19591697847L,
                "765a43b7047e9bdbb2a27bd624c5200feeb5d0ed63ec65dfd1f093da85af3c36",
                "社区 Inkling 2 Mini · 非官方 uncensored · DFlash2",
                "NVFP4-MX8 · 社区包",
                "2026-11-20"),
            new ModelCatalogEntry(
                "community-gemma4-31b-heretic",
                "Gemma 4 31B Uncensored (Heretic v2)",
                "gemma-4-31B-it-uncensored-heretic-v2.basalt",
                "aoleg/gemma-4-31B-it-uncensored-heretic-v2.basalt",
                "f374d9820141954fe68f86cbd28d2dbb798158ec",
                26128122029L,
                "b6b316ab0b9bba0cbd15238975b0a66c5c5c486a809d0a3000c14bcc15e9b126",
                "社区 Gemma 4 31B · 非官方 uncensored heretic v2",
                "31B dense · 社区包",
                "2026-10-17")
        };

        internal static ModelCatalogEntry[] ForPage(bool community)
        {
            return community ? Community : All;
        }

        internal static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "—";
            double gb = bytes / (1024.0 * 1024.0 * 1024.0);
            return gb.ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        }

        internal static ModelCatalogEntry Find(string key)
        {
            for (int i = 0; i < All.Length; i++)
            {
                if (string.Equals(All[i].Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    return All[i];
                }
            }
            return null;
        }

        internal static IEnumerable<ModelCatalogEntry> Entries
        {
            get { return All.Concat(Community); }
        }

        /// <summary>
        /// Context limits verified for the pinned package files. The values live
        /// beside the catalog instead of in the download row so the three
        /// places that show them (library, context menu, launch) all read one
        /// number. Each value is bound to the file digest and byte length; a
        /// repository revision that leaves both unchanged keeps the value, and
        /// a changed weights file drops it until inspected locally.
        /// </summary>
        private static readonly Dictionary<string, long> VerifiedContextLimits =
            new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
        {
            { "gemma-4-12b", 262144 },
            { "gemma-4-26b-a4b", 262144 },
            { "gemma-4-31b", 262144 },
            { "muse-glimmer-1.5-30b", 1048576 },
            { "mistral-5-nano", 1048576 },
            { "inkling-2-mini", 1048576 },
            { "qwen3.6-35b-a3b", 262144 },
            { "qwen4-35b-a3b", 1048576 },
            { "qwen4-35b-a3b-mxfp8", 1048576 },
            { "qwen3.8-27b", 262144 },
            { "qwen3.8-flash-next", 262144 },
            { "deepseek-v4.1-flash", 1048576 },
            { "deepseek-v4.1-flash-1214-iq1-m", 1048576 },
            { "deepseek-v4.1-flash-1214-mxfp4", 1048576 },
            { "hy4-flash", 1048576 },
            { "ernie-5.5-flash", 1048576 },
            { "community-qwen4-35b-abliterated", 1048576 },
            { "community-qwen4-35b-uncensored", 1048576 },
            { "community-qwen38-fn-uncensored-dq6", 262144 },
            { "community-qwen38-fn-uncensored-dq8", 262144 },
            { "community-gemma4-26b-heretic", 262144 },
            { "community-inkling2-mini-uncensored", 1048576 },
            { "community-gemma4-31b-heretic", 262144 }
        };

        static ModelCatalog()
        {
            foreach (ModelCatalogEntry entry in Entries)
            {
                long limit;
                if (VerifiedContextLimits.TryGetValue(entry.Key, out limit) && limit > 0)
                {
                    entry.ContextLimit = limit;
                    entry.ContextLimitDigest = entry.Digest;
                    entry.ContextLimitLength = entry.Length;
                    entry.ContextLimitSignature = entry.PackageSignature();
                }
            }
        }

        internal static string FormatContext(long tokens)
        {
            return ContextPresets.FormatTokens(tokens);
        }

        private static Task pending;
        private static string pendingFolder;
        private static DateTime lastCheck;
        // UI callers share one check. Only detached copies are touched by workers.
        internal static async Task CheckAsync(string folder, bool force)
        {
            if (pending != null && !pending.IsCompleted)
            {
                bool same = pendingFolder == folder;
                await pending;
                if (same) return;
            }
            if (!force && pendingFolder == folder &&
                DateTime.UtcNow - lastCheck < TimeSpan.FromMinutes(5)) return;
            pendingFolder = folder;
            lastCheck = DateTime.MinValue;
            pending = ScanAsync(folder);
            await pending;
        }

        private static async Task ScanAsync(string folder)
        {
            var items = Entries.Select(e => e.Snapshot()).ToArray();
            await Task.Run(delegate
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                // Follow the same source order as downloads. The official API
                // is often unreachable from mainland networks; trying it first
                // made every repository wait for its timeout before falling
                // back to the mirror.
                string[] hosts = DownloadMirrors.PreferOfficial
                    ? new[] { DownloadMirrors.HfOfficial, DownloadMirrors.HfMirror }
                    : new[] { DownloadMirrors.HfMirror, DownloadMirrors.HfOfficial };
                Parallel.ForEach(items.GroupBy(e => e.Repository),
                    new ParallelOptions { MaxDegreeOfParallelism = 8 }, group =>
                {
                    var missing = group.ToList();
                    foreach (string host in hosts)
                    {
                        try { ReadRepository(host, group.Key, missing); }
                        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
                        if (missing.Count == 0) break;
                    }
                    foreach (var e in missing)
                    {
                        e.CheckFailed = true;
                        e.MirrorOnly = false;
                        e.UpdatedAt = e.LastCommitId = null;
                    }
                });
                // Read at most one large local weight at a time.
                foreach (var e in items)
                {
                    e.CheckedFolder = folder;
                    e.UpdateAvailable = false;
                    if (e.CheckFailed || !e.IsInstalled(folder)) continue;
                    try { e.UpdateAvailable = LocalDiffers(e, folder); }
                    catch (Exception) { e.CheckFailed = true; }
                }
            });
            int index = 0;
            foreach (var entry in Entries)
            {
                var e = items[index++];
                entry.CheckFailed = e.CheckFailed;
                entry.MirrorOnly = e.MirrorOnly;
                entry.LastCommitId = e.LastCommitId;
                entry.UpdatedAt = e.UpdatedAt;
                entry.Digest = e.Digest;
                entry.Length = e.Length;
                entry.Revision = e.Revision;
                for (int part = 0; part < entry.ExtraParts.Length && part < e.ExtraParts.Length; part++)
                {
                    entry.ExtraParts[part].Length = e.ExtraParts[part].Length;
                    entry.ExtraParts[part].Digest = e.ExtraParts[part].Digest;
                    entry.ExtraParts[part].LastCommitId = e.ExtraParts[part].LastCommitId;
                    entry.ExtraParts[part].UpdatedAt = e.ExtraParts[part].UpdatedAt;
                }
                entry.PrimaryLength = e.PrimaryLength;
                entry.RecalculateLength();
                entry.ContextLimit = e.ContextLimit;
                entry.ContextLimitDigest = e.ContextLimitDigest;
                entry.ContextLimitLength = e.ContextLimitLength;
                entry.ContextLimitSignature = e.ContextLimitSignature;
                entry.CheckedFolder = folder;
                entry.UpdateAvailable = e.UpdateAvailable;
            }
            lastCheck = DateTime.UtcNow;
        }

        internal static bool LocalDiffers(ModelCatalogEntry e, string folder)
        {
            for (int i = 0; i < e.FileCount; i++)
            {
                if (LocalFileDiffers(e.FullPath(folder, e.FileNameAt(i)), e.LengthAt(i), e.DigestAt(i)))
                    return true;
            }
            return false;
        }

        private static bool LocalFileDiffers(string fullPath, long expectedLength, string expectedDigest)
        {
            var file = new FileInfo(fullPath);
            if (!file.Exists) return true;
            if (file.Length != expectedLength) return true;
            string cache = Path.Combine(LauncherStorage.FallbackDirectory,
                "sha256-" + RuntimeEnvironment.HashText(file.FullName) + ".txt");
            string stamp = file.Length + "-" + file.LastWriteTimeUtc.Ticks + "-" + file.CreationTimeUtc.Ticks + ":";
            string value = "";
            try { if (File.Exists(cache)) value = File.ReadAllText(cache); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (!value.StartsWith(stamp, StringComparison.Ordinal) ||
                !Regex.IsMatch(value.Substring(stamp.Length), "^[0-9a-f]{64}$"))
            {
                value = stamp + RuntimeEnvironment.Hash(file.FullName);
                var after = new FileInfo(file.FullName);
                if (after.Length != file.Length || after.LastWriteTimeUtc != file.LastWriteTimeUtc ||
                    after.CreationTimeUtc != file.CreationTimeUtc) throw new IOException("Model changed during check");
                try { File.WriteAllText(cache, value); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return !string.Equals(value, stamp + expectedDigest, StringComparison.OrdinalIgnoreCase);
        }

        private static void ReadRepository(string host, string repo, List<ModelCatalogEntry> missing)
        {
            var parser = new JavaScriptSerializer { MaxJsonLength = 8388608 };
            string api = host + "api/models/" + repo;
            string next;
            var model = parser.DeserializeObject(GetText(api, out next)) as Dictionary<string, object>;
            string revision = StringValue(model, "sha");
            if (!Regex.IsMatch(revision ?? "", "^[0-9a-f]{40}$")) return;
            string tree = api + "/tree/" + revision;
            next = tree + "?expand=true";
            for (int page = 0; page < 100 && next != null && missing.Count > 0; page++)
            {
                if (!next.StartsWith(tree + "?", StringComparison.Ordinal)) break;
                var files = parser.DeserializeObject(GetText(next, out next)) as IList;
                if (files == null) break;
                foreach (var item in files)
                {
                    var file = item as Dictionary<string, object>;
                    string path = StringValue(file, "path");
                    for (int i = missing.Count - 1; i >= 0; i--)
                    {
                        var entry = missing[i];
                        int index = entry.FindFileName(path);
                        if (index < 0) continue;
                        if (ApplyFile(entry, file, revision, host == DownloadMirrors.HfMirror) &&
                            entry.AllScanMatched)
                        {
                            missing.RemoveAt(i);
                        }
                    }
                }
            }
        }

        internal static bool ApplyFile(ModelCatalogEntry entry, Dictionary<string, object> file,
            string revision, bool mirror)
        {
            int partIndex = entry.FindFileName(StringValue(file, "path"));
            if (partIndex < 0) return false;
            object lfs, commit;
            if (!file.TryGetValue("lfs", out lfs) || !file.TryGetValue("lastCommit", out commit)) return false;
            string digest = StringValue(lfs as Dictionary<string, object>, "oid");
            var last = commit as Dictionary<string, object>;
            string id = StringValue(last, "id");
            string date = FormatModelDate(StringValue(last, "date"));
            long length = LongValue(file, "size");
            if (length <= 0 || !Regex.IsMatch(digest ?? "", "^[0-9a-f]{64}$") ||
                !Regex.IsMatch(id ?? "", "^[0-9a-f]{40}$") || date == null) return false;
            if (partIndex == 0)
            {
                entry.LastCommitId = id;
                entry.UpdatedAt = date;
                entry.Revision = revision;
                entry.PrimaryLength = length;
                entry.Digest = digest;
                entry.RecalculateLength();
            }
            else
            {
                ModelCatalogPart part = entry.ExtraParts[partIndex - 1];
                part.Length = length;
                part.Digest = digest;
                part.LastCommitId = id;
                part.UpdatedAt = date;
                entry.RecalculateLength();
            }
            if (entry.ScanMatched != null && partIndex < entry.ScanMatched.Length)
                entry.ScanMatched[partIndex] = true;
            // The verified context limit belongs to the exact package files.
            // A new repository commit that leaves the LFS digest and byte
            // length unchanged (README-only update) keeps the verified value;
            // a different digest or length is a different weights file and
            // must drop the old claim until it is inspected locally.
            if (entry.ContextLimit > 0 &&
                (string.IsNullOrWhiteSpace(entry.ContextLimitDigest) ||
                 entry.ContextLimitLength <= 0 ||
                 !string.Equals(entry.ContextLimitDigest, entry.Digest,
                     StringComparison.OrdinalIgnoreCase) ||
                 entry.ContextLimitLength != entry.Length ||
                 (!string.IsNullOrEmpty(entry.ContextLimitSignature) &&
                  !string.Equals(entry.ContextLimitSignature, entry.PackageSignature(),
                      StringComparison.OrdinalIgnoreCase))))
            {
                entry.ContextLimit = 0;
                entry.ContextLimitDigest = null;
                entry.ContextLimitLength = 0;
                entry.ContextLimitSignature = null;
            }
            entry.CheckFailed = false;
            entry.MirrorOnly = mirror;
            return true;
        }

        private static string GetText(string url, out string next)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Basalt-Control-Panel/3.1";
            request.Accept = "application/json";
            request.Timeout = request.ReadWriteTimeout = 8000;
            request.CachePolicy = new System.Net.Cache.RequestCachePolicy(
                System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                var match = Regex.Match(response.Headers["Link"] ?? "", "<([^>]+)>;\\s*rel=\"next\"");
                next = match.Success ? match.Groups[1].Value : null;
                return reader.ReadToEnd();
            }
        }

        private static string FormatModelDate(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }
            DateTimeOffset parsed;
            // Hub commit timestamps are UTC. The commit page and its title use
            // that same calendar date, so keep it instead of shifting by the
            // viewer's timezone (which can move it to the next day).
            return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out parsed)
                ? parsed.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : null;
        }

        private static string StringValue(Dictionary<string, object> map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) && value != null
                ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;
        }

        private static long LongValue(Dictionary<string, object> map, string key)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value) || value == null) return 0;
            long parsed;
            return long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) ? parsed : 0;
        }
    }
}



