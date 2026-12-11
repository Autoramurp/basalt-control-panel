using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    internal sealed class ModelCatalogEntry
    {
        internal readonly string Key;
        internal readonly string DisplayName;
        internal readonly string FileName;
        internal readonly string Repository;
        internal readonly string Description;
        internal readonly string FitNote;
        internal string Revision;
        internal string Digest;
        internal string PublishedAt;
        internal long Length;
        internal bool UpdateAvailable;

        internal ModelCatalogEntry(
            string key, string displayName, string fileName, string repository,
            string revision, long length, string digest, string description, string fitNote,
            string publishedAt)
        {
            Key = key;
            DisplayName = displayName;
            FileName = fileName;
            Repository = repository;
            Revision = revision;
            Length = length;
            Digest = digest;
            Description = description;
            FitNote = fitNote;
            PublishedAt = publishedAt;
        }

        internal string SourceUrl
        {
            get { return "https://huggingface.co/" + Repository; }
        }

        internal string SizeText
        {
            get { return ModelCatalog.FormatSize(Length); }
        }

        internal string FullPath(string modelsFolder)
        {
            return Path.Combine(modelsFolder, FileName);
        }

        internal bool IsInstalled(string modelsFolder)
        {
            try
            {
                string path = FullPath(modelsFolder);
                return File.Exists(path) && BasaltModelValidator.IsUsable(path);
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
                string path = FullPath(modelsFolder);
                if (!File.Exists(path)) return false;
                return new FileInfo(path).Length == Length;
            }
            catch
            {
                return false;
            }
        }

        internal bool HasPartial(string modelsFolder)
        {
            try
            {
                if (!Directory.Exists(modelsFolder)) return false;
                string pattern = Path.GetFileName(FullPath(modelsFolder)) + ".*.part";
                return Directory.GetFiles(modelsFolder, pattern).Length > 0;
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
        // For official entries PublishedAt is the base model's open-weight
        // release date, not the later Basalt repack date. For community
        // entries it is the first commit of that exact third-party pack.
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
                "2026-06-03"),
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
                "2026-03-31"),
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
                "2026-03-31"),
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
                "2026-11-20"),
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
                "2026-04-16"),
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
                "2026-12-04"),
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
                "2026-12-04"),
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
                "2026-08-14"),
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
                "2026-08-26"),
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
                "2026-10-17"),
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
                "2026-11-17"),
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
                "2026-12-08"),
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
                "2026-12-08"),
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
                "2026-11-05"),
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
                "2026-11-05"),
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
                "2026-11-29"),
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
                "2026-11-30"),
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
                "2026-12-08")
        };

        internal static ModelCatalogEntry[] ForPage(bool community)
        {
            return community ? Community : All;
        }

        internal static bool IsCommunity(ModelCatalogEntry entry)
        {
            for (int i = 0; i < Community.Length; i++)
            {
                if (ReferenceEquals(Community[i], entry)) return true;
            }
            return false;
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

        /// <summary>
        /// Reads the current repository revision and file metadata. Returns true
        /// when the repository moved to a newer revision than the pinned copy.
        /// The caller can then offer an update instead of a fresh install.
        /// </summary>
        internal static bool RefreshLatest(ModelCatalogEntry entry)
        {
            if (entry == null) return false;
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            string modelJson = GetModelApiText("api/models/" + entry.Repository);
            var model = new JavaScriptSerializer().DeserializeObject(modelJson) as Dictionary<string, object>;
            if (model == null) return false;
            string revision = StringValue(model, "sha");
            if (string.IsNullOrWhiteSpace(revision) || revision == entry.Revision)
            {
                return false;
            }

            string treeJson = GetModelApiText(
                "api/models/" + entry.Repository + "/tree/" + revision);
            var files = new JavaScriptSerializer().DeserializeObject(treeJson) as IList;
            if (files == null) return false;

            for (int i = 0; i < files.Count; i++)
            {
                var file = files[i] as Dictionary<string, object>;
                if (file == null || StringValue(file, "path") != entry.FileName)
                {
                    continue;
                }
                long length = LongValue(file, "size");
                var lfs = file.ContainsKey("lfs")
                    ? file["lfs"] as Dictionary<string, object> : null;
                string digest = lfs == null ? null : StringValue(lfs, "oid");
                if (length <= 0 || string.IsNullOrWhiteSpace(digest))
                {
                    return false;
                }
                string previousDigest = entry.Digest;
                long previousLength = entry.Length;
                entry.Revision = revision;
                entry.Length = length;
                entry.Digest = digest;
                // A repository revision can move because a README or another
                // file changed. Only flag the model when its own file changed.
                bool changed = previousLength != length ||
                    !string.Equals(previousDigest, digest, StringComparison.OrdinalIgnoreCase);
                entry.UpdateAvailable = changed;
                return changed;
            }
            return false;
        }

        /// <summary>
        /// The hub API is consulted through the domestic mirror first. The
        /// official API stays as a fallback; if both fail the caller keeps the
        /// pinned metadata instead of showing an unverified revision.
        /// </summary>
        private static string GetModelApiText(string relative)
        {
            Exception mirrorError = null;
            try
            {
                return GetText(DownloadMirrors.HfMirror + relative);
            }
            catch (Exception ex)
            {
                mirrorError = ex;
            }

            try
            {
                return GetText(DownloadMirrors.HfOfficial + relative);
            }
            catch (Exception officialError)
            {
                throw new InvalidOperationException("模型仓库接口不可用。",
                    new AggregateException(mirrorError, officialError));
            }
        }

        private static string GetText(string url)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Basalt-Control-Panel/3.1";
            request.Accept = "application/json";
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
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



