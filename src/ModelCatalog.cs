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
        internal string UpdatedAt;
        internal long Length;
        internal bool UpdateAvailable;

        internal ModelCatalogEntry(
            string key, string displayName, string fileName, string repository,
            string revision, long length, string digest, string description, string fitNote,
            string updatedAt)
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
            UpdatedAt = updatedAt;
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
                // Hubs occasionally republish a model with only a few bytes of
                // metadata difference. Do not turn that into a 32 GB update.
                long difference = Math.Abs(new FileInfo(path).Length - Length);
                return difference <= 1024 * 1024;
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
                "2026-11-28"),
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
                "2026-11-30"),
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
                "2026-11-30"),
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
                "2026-12-09"),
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
                "2026-12-09")
        };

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

            string modelJson = GetText("https://huggingface.co/api/models/" + entry.Repository);
            var model = new JavaScriptSerializer().DeserializeObject(modelJson) as Dictionary<string, object>;
            if (model == null) return false;
            string updatedAt = LocalDateValue(model, "lastModified");
            if (!string.IsNullOrWhiteSpace(updatedAt))
            {
                entry.UpdatedAt = updatedAt;
            }
            string revision = StringValue(model, "sha");
            if (string.IsNullOrWhiteSpace(revision) || revision == entry.Revision)
            {
                return false;
            }

            string treeJson = GetText(
                "https://huggingface.co/api/models/" + entry.Repository + "/tree/" + revision);
            var files = new JavaScriptSerializer().DeserializeObject(treeJson) as ArrayList;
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

        private static string LocalDateValue(Dictionary<string, object> map, string key)
        {
            string text = StringValue(map, key);
            DateTime parsed;
            if (string.IsNullOrWhiteSpace(text) ||
                !DateTime.TryParse(text, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed))
            {
                return null;
            }
            return parsed.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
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
