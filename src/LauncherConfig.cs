using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    internal static class LauncherConfig
    {
        internal static Dictionary<string, object> Read(string file)
        {
            var doc = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
            if (doc == null || !doc.ContainsKey("models") || !(doc["models"] is IList) || ((IList)doc["models"]).Count == 0)
                throw new InvalidDataException("配置缺少 models：" + file);
            foreach (object entry in (IList)doc["models"])
                if (!(entry is Dictionary<string, object>)) throw new InvalidDataException("模型配置格式错误：" + file);
            return doc;
        }

        internal static bool IsUsableConfig(string file, out string error)
        {
            error = null;
            try
            {
                var doc = Read(file);
                var models = doc["models"] as IList;
                if (models == null || models.Count == 0)
                {
                    error = "配置没有 models";
                    return false;
                }
                foreach (object item in models)
                {
                    var entry = item as Dictionary<string, object>;
                    if (entry == null)
                    {
                        error = "模型配置格式错误";
                        return false;
                    }
                    object model;
                    if (!entry.TryGetValue("model", out model) ||
                        !(model is string) ||
                        string.IsNullOrWhiteSpace((string)model))
                    {
                        error = "模型路径为空或不是字符串";
                        return false;
                    }
                    object context;
                    if (entry.TryGetValue("max-context", out context))
                    {
                        long value;
                        if (!long.TryParse(Convert.ToString(context), out value) || value <= 0)
                        {
                            error = "max-context 无效";
                            return false;
                        }
                    }
                }
                object engine;
                if (doc.TryGetValue("engine", out engine) &&
                    !(engine is Dictionary<string, object>))
                {
                    error = "engine 段格式错误";
                    return false;
                }
                object server;
                if (doc.TryGetValue("server", out server) &&
                    server != null &&
                    !(server is Dictionary<string, object>))
                {
                    error = "server 段格式错误";
                    return false;
                }
                var serverValues = server as Dictionary<string, object>;
                if (serverValues != null)
                {
                    object port;
                    if (serverValues.TryGetValue("port", out port) &&
                        Convert.ToInt32(port) != 8081)
                    {
                        error = "server.port 必须是 8081";
                        return false;
                    }
                    object host;
                    if (serverValues.TryGetValue("host", out host) &&
                        !string.Equals(Convert.ToString(host), "127.0.0.1",
                            StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(Convert.ToString(host), "localhost",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        error = "server.host 必须是本机地址";
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        internal static Dictionary<string, object> Section(Dictionary<string, object> doc, string name)
        {
            object value;
            if (!doc.TryGetValue(name, out value))
            {
                value = new Dictionary<string, object>();
                doc[name] = value;
            }
            var section = value as Dictionary<string, object>;
            if (section == null) throw new InvalidDataException("配置段格式错误：" + name);
            return section;
        }

        internal static string Serialize(object doc) { return new JavaScriptSerializer().Serialize(doc); }

        internal static void Write(string file, string text)
        {
            string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, text, new UTF8Encoding(false));
                if (File.Exists(file))
                {
                    try
                    {
                        File.Replace(tmp, file, null);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        // FAT32/exFAT and some network shares do not implement ReplaceFile.
                        File.Copy(tmp, file, true);
                        File.Delete(tmp);
                    }
                    catch (IOException)
                    {
                        // ReplaceFile can also fail with a plain IOException on
                        // removable and network volumes; a copy is still atomic
                        // enough for a small settings file.
                        File.Copy(tmp, file, true);
                        File.Delete(tmp);
                    }
                }
                else File.Move(tmp, file);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        internal static string ForLaunch(string root, string preset, string model, string alias,
            bool lanShare = false)
        {
            var doc = Read(Path.Combine(root, preset));
            if (string.IsNullOrEmpty(model) || !BasaltModelValidator.IsUsable(model))
                throw new InvalidDataException("请选择可用的 .basalt 模型。");
            var models = (IList)doc["models"];
            Dictionary<string, object> selected = null;
            foreach (Dictionary<string, object> item in models)
            {
                object path;
                if (item.TryGetValue("model", out path) && path is string &&
                    string.Equals(Path.GetFullPath(Path.Combine(root, (string)path)), Path.GetFullPath(model),
                        StringComparison.OrdinalIgnoreCase)) { selected = item; break; }
            }
            if (selected == null)
            {
                selected = (Dictionary<string, object>)models[0];
                selected["conversation-cache-dir"] = Path.Combine(root, "cache", "conversations", Path.GetFileNameWithoutExtension(model));
            }
            selected["model"] = Path.GetFullPath(model);
            selected["alias"] = string.IsNullOrWhiteSpace(alias) ? Path.GetFileNameWithoutExtension(model) : alias;
            selected["conversation-cache-dir"] = Path.Combine(root, "cache", "conversations",
                CacheName(Convert.ToString(selected["alias"])));
            var engine = Section(doc, "engine");
            ApplyModelProfile(preset, selected, engine, Path.GetFullPath(model));
            doc["models"] = new[] { selected };
            var server = Section(doc, "server");
            string configuredHost = server.ContainsKey("host") ? Convert.ToString(server["host"]).Trim() : "";
            bool loopbackHost = string.Equals(configuredHost, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(configuredHost, "localhost", StringComparison.OrdinalIgnoreCase);
            if ((server.ContainsKey("port") && Convert.ToInt32(server["port"]) != 8081) ||
                (server.ContainsKey("host") && !loopbackHost &&
                 !(lanShare && string.Equals(configuredHost, "0.0.0.0", StringComparison.Ordinal))))
                throw new InvalidDataException("控制台需要 127.0.0.1:8081；开启局域网共享时允许 0.0.0.0:8081，请检查所选配置的 server.host 和 port。");
            server["port"] = 8081;
            server["host"] = lanShare ? "0.0.0.0" : "127.0.0.1";
            server["open"] = false;
            string file = Path.Combine(root, ".basalt-launch.json");
            Write(file, Serialize(doc));
            return file;
        }

        private static string CacheName(string alias)
        {
            string text = string.IsNullOrWhiteSpace(alias) ? "local-model" : alias.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                text = text.Replace(c, '-');
            }
            text = text.Replace(' ', '-').ToLowerInvariant();
            if (text == "." || text == ".." || text.Length == 0)
            {
                return "local-model";
            }
            return text;
        }

        /// <summary>
        /// A config generated for one model can outlive that model's selection.
        /// Enforce the requested context and the selected model's dialect at
        /// launch so switching models cannot leave a KV format the engine
        /// refuses, a vision flag without a projector, or flash-only flags on
        /// a dense model.
        /// </summary>
        private static void ApplyModelProfile(string preset,
            Dictionary<string, object> selected, Dictionary<string, object> engine,
            string modelPath)
        {
            BasaltModelInfo info = BasaltModelInspector.Inspect(modelPath);
            if (!info.Valid) return;

            long requested = SetupWizardForm.ContextTokensForConfig(preset);
            if (requested > 0)
            {
                selected["max-context"] = BasaltModelInspector.ClampContext(info, requested);
            }
            if (!BasaltModelInspector.IsKnownArchitecture(info)) return;

            object value;
            string kv = null;
            if (selected.TryGetValue("kv", out value)) kv = Convert.ToString(value);
            else if (engine.TryGetValue("kv", out value)) kv = Convert.ToString(value);
            string fallback = BasaltModelInspector.DefaultKv(info);
            if (string.IsNullOrWhiteSpace(fallback))
            {
                // GLM-5.3 and future dialects may not take a KV selector at all.
                selected.Remove("kv");
                engine.Remove("kv");
                kv = null;
            }
            else if (string.IsNullOrWhiteSpace(kv) || !BasaltModelInspector.SupportsKv(info, kv))
            {
                selected["kv"] = fallback;
                kv = fallback;
            }

            object visionValue;
            string vision = selected.TryGetValue("vision", out visionValue)
                ? Convert.ToString(visionValue)
                : null;
            if (!info.HasVision)
            {
                selected["vision"] = "off";
            }
            else if (string.IsNullOrWhiteSpace(vision) ||
                !(string.Equals(vision, "off", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(vision, "dynamic", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(vision, "static", StringComparison.OrdinalIgnoreCase)))
            {
                selected["vision"] = "dynamic";
            }

            if (!info.HasExperts)
            {
                selected.Remove("mmap-experts");
                engine.Remove("mmap-experts");
                engine.Remove("resident-experts");
            }
            if (!BasaltModelInspector.IsFlashNext(info))
            {
                engine.Remove("resident-experts");
                engine.Remove("prefill-cpu-share");
                engine.Remove("adapt-swaps");
            }
            if (!BasaltModelInspector.SupportsPleIo(info))
            {
                engine.Remove("ple-io");
            }
            if (!info.HasDrafter)
            {
                engine.Remove("spec");
                engine.Remove("suffix-draft");
            }
            else if (!BasaltModelInspector.SupportsSuffixDraft(info))
            {
                engine.Remove("suffix-draft");
            }

            if (!BasaltModelInspector.CanUseKvResident(info, kv))
            {
                selected.Remove("kv-resident");
                engine.Remove("kv-resident");
            }
            else
            {
                object residentValue;
                bool hasResident = selected.TryGetValue("kv-resident", out residentValue);
                if (!hasResident)
                {
                    hasResident = engine.TryGetValue("kv-resident", out residentValue);
                }
                if (hasResident)
                {
                    int resident;
                    if (int.TryParse(Convert.ToString(residentValue), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out resident) && resident > 0)
                    {
                        long maxContext = 0;
                        object contextValue;
                        if (selected.TryGetValue("max-context", out contextValue))
                        {
                            long.TryParse(Convert.ToString(contextValue), NumberStyles.Integer,
                                CultureInfo.InvariantCulture, out maxContext);
                        }
                        if (maxContext <= 0)
                        {
                            maxContext = requested;
                        }
                        if (maxContext > 0 && resident > maxContext)
                        {
                            resident = (int)Math.Min(maxContext, int.MaxValue);
                        }
                        engine["kv-resident"] = resident;
                        selected.Remove("kv-resident");
                    }
                    else
                    {
                        selected.Remove("kv-resident");
                        engine.Remove("kv-resident");
                    }
                }
            }
        }
    }
}
