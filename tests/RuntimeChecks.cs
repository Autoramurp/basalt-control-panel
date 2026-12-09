using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using BasaltLauncher;

internal static class RuntimeChecks
{
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Configs(string root)
    {
        Directory.CreateDirectory(root);
        string model = Path.Combine(root, "models", "sample.basalt");
        Assert(SetupWizardForm.EnsureConfigs(root, model, "sample") == 7, "Generate all seven presets");
        Assert(SetupWizardForm.EnsureConfigs(root, model, "sample") == 0, "Existing presets preserved");
        var tuning = new EngineTuning { Prefill = "8192", VramReserveMib = 1280, RamReserveMib = 2560, Spec = 12, SuffixDraft = 4 };
        Assert(tuning.Save(root) == 7 && EngineTuning.Load(root).Prefill == "8192", "Numeric prefill round trip");
        tuning.Prefill = "auto";
        tuning.Save(root);
        for (int i = 0; i < SetupWizardForm.ContextConfigs.Length; i++)
        {
            var doc = LauncherConfig.Read(Path.Combine(root, SetupWizardForm.ContextConfigs[i]));
            var entry = (Dictionary<string, object>)((IList)doc["models"])[0];
            var engine = LauncherConfig.Section(doc, "engine");
            Assert(Convert.ToInt64(entry["max-context"]) == SetupWizardForm.ContextTokens[i], "Preset context");
            Assert(Equals(engine["prefill"], "auto") && Equals(engine["vram-reserve-mib"], 1280)
                && Equals(engine["ram-reserve-mib"], 2560) && Equals(engine["spec"], 12)
                && Equals(engine["suffix-draft"], 4), "Effective tuning " + i);
        }
        string first = Path.Combine(root, SetupWizardForm.ContextConfigs[0]);
        string old = File.ReadAllText(first);
        File.WriteAllText(Path.Combine(root, SetupWizardForm.ContextConfigs[6]), "{");
        bool failed = false;
        try { tuning.Save(root); } catch { failed = true; }
        Assert(failed && File.ReadAllText(first) == old, "Malformed preset leaves others intact");
    }

    private static void ModelCatalogChecks()
    {
        var mxfp8 = ModelCatalog.Find("qwen4-35b-a3b-mxfp8");
        Assert(mxfp8 != null &&
            mxfp8.FileName == "Qwen4-35B-A3B-MXFP8.basalt" &&
            mxfp8.Repository == "jesdga/Qwen4-35B-A3B-Basalt" &&
            mxfp8.Length == 61871688510L &&
            mxfp8.Digest == "70435cdeaa6df633b8244d4b0ae115926338e8c713f7007f22d8def74e6b73c6",
            "MXFP8 catalog entry");
        var nvfp4 = ModelCatalog.Find("qwen4-35b-a3b");
        Assert(nvfp4 != null && nvfp4.FileName == "Qwen4-35B-A3B-NVFP4.basalt",
            "NVFP4 catalog entry remains available");
    }

    private static void ModelProfiles(string root)
    {
        Directory.CreateDirectory(root);
        string qwen = CreateModel(Path.Combine(root, "models", "qwen.basalt"),
            "qwen4exp", 262144, true, true, true);
        Assert(BasaltModelInspector.Inspect(qwen).Valid, "Inspect qwen header");
        Assert(SetupWizardForm.EnsureConfigs(root, qwen, "qwen") == 7, "Generate qwen presets");
        var doc = LauncherConfig.Read(Path.Combine(root, "basalt_config_1m.json"));
        var entry = (Dictionary<string, object>)((IList)doc["models"])[0];
        var engine = LauncherConfig.Section(doc, "engine");
        Assert(Convert.ToInt64(entry["max-context"]) == 262144, "Context clamped to model limit");
        Assert(Equals(entry["kv"], "int8") && Equals(entry["vision"], "dynamic"), "Qwen KV and vision");
        Assert(Equals(engine["resident-experts"], true) && Equals(engine["kv-resident"], 32768)
            && Equals(engine["spec"], 8) && Equals(engine["ple-io"], "direct"), "Qwen engine profile");

        var defaults = EngineTuning.CreateDefaults(root);
        Assert(defaults.Kv == "int8" && defaults.KvResidentAuto && defaults.KvResidentTokens == -1,
            "Reset defaults keep adaptive KV resident");
        Assert(defaults.VramReserveMib == 1024 && defaults.RamReserveMib == 2048 &&
            defaults.Prefill == "auto" && defaults.Spec == 8 && defaults.SuffixDraft == 3 &&
            defaults.MaxRunning == 1 && defaults.PrefillCpuSharePercent == 0,
            "Reset defaults match the recommended tuning");

        string launch = LauncherConfig.ForLaunch(root, "basalt_config_1m.json", qwen, "qwen");
        var launched = LauncherConfig.Read(launch);
        var launchedEntry = (Dictionary<string, object>)((IList)launched["models"])[0];
        var launchedServer = LauncherConfig.Section(launched, "server");
        Assert(Convert.ToInt64(launchedEntry["max-context"]) == 262144, "Launch clamps stale context");
        Assert(Convert.ToInt32(launchedServer["port"]) == 8081 &&
            Convert.ToBoolean(launchedServer["open"]) == false &&
            Equals(launchedServer["host"], "127.0.0.1"),
            "Launch forces local 8081 without opening a second browser tab");

        string lanLaunch = LauncherConfig.ForLaunch(root, "basalt_config_1m.json", qwen, "qwen", true);
        var lanServer = LauncherConfig.Section(LauncherConfig.Read(lanLaunch), "server");
        Assert(Equals(lanServer["host"], "0.0.0.0") &&
            Convert.ToInt32(lanServer["port"]) == 8081,
            "LAN launch binds 0.0.0.0 on 8081");

        string deep = CreateModel(Path.Combine(root, "models", "deep.basalt"),
            "deepseek41", 131072, false, true, false);
        string deepLaunch = LauncherConfig.ForLaunch(root, "basalt_config_1m.json", deep, "deep");
        var deepDoc = LauncherConfig.Read(deepLaunch);
        var deepEntry = (Dictionary<string, object>)((IList)deepDoc["models"])[0];
        var deepEngine = LauncherConfig.Section(deepDoc, "engine");
        Assert(Equals(deepEntry["kv"], "fp8"), "DeepSeek gets fp8, not int8");
        Assert(Equals(deepEntry["vision"], "off"), "Text-only model disables vision");
        Assert(Convert.ToInt64(deepEntry["max-context"]) == 131072, "DeepSeek context clamped");
        Assert(!deepEngine.ContainsKey("kv-resident") && !deepEngine.ContainsKey("resident-experts") &&
            !deepEngine.ContainsKey("spec") && !deepEngine.ContainsKey("prefill-cpu-share"),
            "Flash-only flags removed for DeepSeek");
        Assert(Equals(deepEngine["ple-io"], "direct"), "DeepSeek keeps its n-gram table mode");

        var resident = new EngineTuning
        {
            Kv = "int8",
            KvResidentAuto = false,
            KvResidentTokens = 524288,
            Prefill = "auto",
            VramReserveMib = 1024,
            RamReserveMib = 2048,
            Spec = 8,
            SuffixDraft = 3
        };
        Assert(resident.Save(root) == 7, "Write resident KV to all presets");
        var smallResidentDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config_128k.json"));
        var smallResidentEngine = LauncherConfig.Section(smallResidentDoc, "engine");
        Assert(Convert.ToInt64(smallResidentEngine["kv-resident"]) == 131072,
            "Resident KV is capped by the 128K preset");
        var largeResidentDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config_1m.json"));
        var largeResidentEngine = LauncherConfig.Section(largeResidentDoc, "engine");
        Assert(Convert.ToInt64(largeResidentEngine["kv-resident"]) == 262144,
            "Resident KV is capped by the model context");

        var concurrency = new EngineTuning
        {
            Kv = "int8",
            KvResidentAuto = false,
            KvResidentTokens = 32768,
            Prefill = "auto",
            VramReserveMib = 1024,
            RamReserveMib = 2048,
            Spec = 8,
            SuffixDraft = 3,
            MaxRunning = 4,
            PrefillCpuSharePercent = 60
        };
        Assert(concurrency.Save(root) == 7, "Write concurrency and prefill share");
        var concurrencyDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config_1m.json"));
        var concurrencyEntry = (Dictionary<string, object>)((IList)concurrencyDoc["models"])[0];
        var concurrencyEngine = LauncherConfig.Section(concurrencyDoc, "engine");
        Assert(Convert.ToInt32(concurrencyEntry["max-running"]) == 4,
            "max-running is written to the model entry");
        Assert(Math.Abs(Convert.ToDouble(concurrencyEngine["prefill-cpu-share"]) - 0.6) < 0.001,
            "prefill-cpu-share is written as a 0..1 fraction");
        var reloaded = EngineTuning.Load(root);
        Assert(reloaded.MaxRunning == 4 && reloaded.PrefillCpuSharePercent == 60,
            "Concurrency and prefill share round trip");

        largeResidentEngine["kv-resident"] = 524288;
        LauncherConfig.Write(Path.Combine(root, "basalt_config_1m.json"),
            LauncherConfig.Serialize(largeResidentDoc));
        string cappedLaunch = LauncherConfig.ForLaunch(root, "basalt_config_1m.json", qwen, "qwen");
        var cappedLaunchDoc = LauncherConfig.Read(cappedLaunch);
        var cappedLaunchEngine = LauncherConfig.Section(cappedLaunchDoc, "engine");
        Assert(Convert.ToInt64(cappedLaunchEngine["kv-resident"]) == 262144,
            "Launch clamps resident KV to the model context");

        var packed = new EngineTuning
        {
            Kv = "nvfp4",
            KvResidentAuto = false,
            KvResidentTokens = 65536,
            Prefill = "auto",
            VramReserveMib = 1024,
            RamReserveMib = 2048,
            Spec = 8,
            SuffixDraft = 3
        };
        Assert(packed.Save(root) == 7, "Write packed KV to all presets");
        var packedDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config_128k.json"));
        var packedEngine = LauncherConfig.Section(packedDoc, "engine");
        Assert(!packedEngine.ContainsKey("kv-resident"), "Packed KV disables resident KV");

        string q35root = Path.Combine(root, "q35");
        Directory.CreateDirectory(q35root);
        string q35 = CreateModel(Path.Combine(q35root, "models", "q35.basalt"),
            "qwen35", 131072, false, false, true);
        Assert(SetupWizardForm.EnsureConfigs(q35root, q35, "q35") == 7, "Generate qwen35 presets");
        var q35doc = LauncherConfig.Read(Path.Combine(q35root, "basalt_config.json"));
        var q35entry = (Dictionary<string, object>)((IList)q35doc["models"])[0];
        var q35engine = LauncherConfig.Section(q35doc, "engine");
        Assert(Equals(q35entry["kv"], "fp16") && Equals(q35engine["kv-resident"], 32768),
            "Qwen35 defaults to fp16 with resident KV");
        new EngineTuning { Kv = "int8", Prefill = "auto", VramReserveMib = 1024, RamReserveMib = 2048,
            Spec = 8, SuffixDraft = 3 }.Save(q35root);
        q35doc = LauncherConfig.Read(Path.Combine(q35root, "basalt_config.json"));
        q35entry = (Dictionary<string, object>)((IList)q35doc["models"])[0];
        q35engine = LauncherConfig.Section(q35doc, "engine");
        Assert(Equals(q35entry["kv"], "int8") && !q35engine.ContainsKey("kv-resident"),
            "Qwen35 int8 must not keep resident KV");

        File.WriteAllText(Path.Combine(root, "basalt_config_128k.json"), "{");
        Assert(SetupWizardForm.EnsureConfigs(root, qwen, "qwen") == 1, "Broken config is rebuilt");
        string ignored;
        Assert(LauncherConfig.IsUsableConfig(Path.Combine(root, "basalt_config_128k.json"), out ignored),
            "Rebuilt config is valid");
        Assert(Directory.GetFiles(root, "basalt_config_128k.json.invalid-*").Length == 1,
            "Broken config is backed up");

        string switchRoot = Path.Combine(root, "switch");
        Directory.CreateDirectory(switchRoot);
        string switchQwen = CreateModel(Path.Combine(switchRoot, "models", "qwen.basalt"),
            "qwen4exp", 262144, true, true, true);
        string switchDeep = CreateModel(Path.Combine(switchRoot, "models", "deep.basalt"),
            "deepseek41", 131072, false, true, false);
        Assert(SetupWizardForm.EnsureConfigs(switchRoot, switchQwen, "qwen") == 7,
            "Generate first model presets");
        Assert(SetupWizardForm.EnsureConfigs(switchRoot, switchDeep, "deep") == 7,
            "Changed model rebuilds presets");
        var switchDoc = LauncherConfig.Read(Path.Combine(switchRoot, "basalt_config.json"));
        var switchEntry = (Dictionary<string, object>)((IList)switchDoc["models"])[0];
        Assert(Convert.ToString(switchEntry["model"]).EndsWith("deep.basalt", StringComparison.OrdinalIgnoreCase),
            "Rebuilt preset points at the new model");
        Assert(SetupWizardForm.EnsureConfigs(switchRoot, switchDeep, "deep") == 0,
            "Same model presets are preserved");
    }

    private static string CreateModel(string path, string architecture, long context,
        bool vision, bool experts, bool drafter)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string meta = "{\"gguf_kv\":{\"general.architecture\":\"" + architecture +
            "\",\"" + architecture + ".context_length\":" + context + "},\"padding\":\"" +
            new string(' ', 2048) + "\"}";
        byte[] metaBytes = Encoding.UTF8.GetBytes(meta);
        var sections = new List<string> { "meta", "gguf", "tokenizer/tokenizer.json" };
        if (vision) sections.Add("vision/mmproj");
        if (experts) sections.Add("experts");
        if (drafter) sections.Add("mtp/dense");
        long offset = 65536;
        var offsets = new Dictionary<string, long[]>();
        offsets["meta"] = new[] { offset, (long)metaBytes.Length };
        offset += metaBytes.Length;
        foreach (string name in sections)
        {
            if (name == "meta") continue;
            long size = name == "gguf" ? 1024 * 1024 + 1 : 1;
            offsets[name] = new[] { offset, size };
            offset += size;
        }
        long length = Math.Max(offset, 2L * 1024 * 1024);
        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
        {
            var header = new byte[65536];
            Encoding.ASCII.GetBytes("BASALTMF").CopyTo(header, 0);
            BitConverter.GetBytes(2).CopyTo(header, 8);
            BitConverter.GetBytes(sections.Count).CopyTo(header, 12);
            BitConverter.GetBytes(sections.Count).CopyTo(header, 16);
            for (int i = 0; i < sections.Count; i++)
            {
                int position = 64 + i * 128;
                byte[] name = Encoding.ASCII.GetBytes(sections[i]);
                Array.Copy(name, 0, header, position, Math.Min(name.Length, 63));
                BitConverter.GetBytes(offsets[sections[i]][0]).CopyTo(header, position + 64);
                BitConverter.GetBytes(offsets[sections[i]][1]).CopyTo(header, position + 72);
            }
            stream.Write(header, 0, header.Length);
            stream.Write(metaBytes, 0, metaBytes.Length);
            stream.SetLength(length);
        }
        return path;
    }

    private static void NetworkFailures()
    {
        Assert(ModelDownload.LooksLikeNetworkFailure(
            new WebException("timeout", WebExceptionStatus.Timeout)), "Web timeout is a network failure");
        Assert(ModelDownload.LooksLikeNetworkFailure(
            new WebException("connect", WebExceptionStatus.ConnectFailure)), "Connect failure is a network failure");
        Assert(ModelDownload.LooksLikeNetworkFailure(
            new EndOfStreamException("interrupted")), "Truncated download is a network failure");
        Assert(ModelDownload.LooksLikeNetworkFailure(
            new IOException("socket", new SocketException(10054))), "Socket IO failure is a network failure");
        Assert(!ModelDownload.LooksLikeNetworkFailure(
            new IOException("disk full")), "Local disk failure is not a network failure");
    }

    private static void RuntimeFallback(string root)
    {
        Directory.CreateDirectory(root);
        string venv = Path.Combine(root, ".venv", "Scripts", "python.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(venv));
        File.WriteAllText(venv, "fixture");
        File.WriteAllText(Path.Combine(root, "requirements.txt"), "fixture");
        Assert(string.Equals(Path.GetFullPath(RuntimeEnvironment.Python(root)),
            Path.GetFullPath(venv), StringComparison.OrdinalIgnoreCase),
            "Broken managed runtime falls back to .venv");
        string layout = Path.Combine(root, "layout");
        Directory.CreateDirectory(layout);
        string models = RuntimeEnvironment.EnsureModelsFolder(layout);
        Assert(Directory.Exists(models) &&
            string.Equals(Path.GetFileName(models), "models", StringComparison.OrdinalIgnoreCase),
            "Environment setup creates the models folder");
    }

    private static void Update(string root)
    {
        string pkg = Path.Combine(root, "package");
        Directory.CreateDirectory(Path.Combine(pkg, "bin"));
        Directory.CreateDirectory(Path.Combine(pkg, "serve"));
        Directory.CreateDirectory(Path.Combine(pkg, "data"));
        File.WriteAllText(Path.Combine(pkg, "data", "new-data"), "new");
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        Directory.CreateDirectory(Path.Combine(root, "data", "profiles"));
        File.WriteAllText(Path.Combine(root, "data", "profiles", "user.json"), "custom");
        File.WriteAllText(Path.Combine(pkg, "bin", "new"), "new");
        File.WriteAllText(Path.Combine(root, "bin", "old"), "old");
        string sentinel = Path.Combine(root, "models", "user-file");
        Directory.CreateDirectory(Path.GetDirectoryName(sentinel));
        File.WriteAllText(sentinel, "keep");
        var update = new BasaltPreparedUpdate { PackageDirectory = pkg, Tag = "fixture", Sha256 = "fixture" };
        bool failed = false;
        try
        {
            BasaltUpdater.Install(update, root, message =>
            {
                if (message.EndsWith("serve", StringComparison.Ordinal)) throw new IOException("fixture interruption");
            });
        }
        catch (IOException) { failed = true; }
        Assert(failed && File.Exists(Path.Combine(root, "bin", "old")) &&
            !File.Exists(Path.Combine(root, "bin", "new")), "Rollback restores exact directory contents");
        BasaltUpdater.Install(update, root, null);
        Assert(File.Exists(Path.Combine(root, "bin", "new")) && !File.Exists(Path.Combine(root, "bin", "old"))
            && File.ReadAllText(sentinel) == "keep", "Retry updates engine and preserves user files");
        Assert(File.ReadAllText(Path.Combine(root, "data", "profiles", "user.json")) == "custom" &&
            File.Exists(Path.Combine(root, "data", "new-data")), "Update merges new data without deleting profiles");
        BasaltUpdater.Install(update, root, null);
        Assert(Directory.GetDirectories(Path.Combine(root, "updates"), "backup-*").Length <= 2,
            "Old update backups are pruned");
    }

    private static void LanShareChecks()
    {
        string key = LanShareNetwork.NewKey();
        Assert(key.Length == 32, "LAN key is 32 characters");
        foreach (char c in key)
        {
            Assert((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                (c >= '0' && c <= '9') || c == '-' || c == '_',
                "LAN key is URL-safe");
        }
        Assert(!string.Equals(key, LanShareNetwork.NewKey(), StringComparison.Ordinal),
            "LAN keys are random");
        Assert(LanShareNetwork.ChatPath == "/chat/completions", "LAN chat path");
        string host = LanShareNetwork.BaseUrl();
        if (!string.IsNullOrWhiteSpace(host))
        {
            Assert(host.StartsWith("http://", StringComparison.Ordinal) &&
                host.EndsWith(":8081/v1", StringComparison.Ordinal),
                "LAN base URL shape");
        }
    }

    static int Main(string[] args)
    {
        if (args.Length >= 4 && args[0] == "launch")
        {
            Console.WriteLine(LauncherConfig.ForLaunch(args[1], args[2], args[3], "real"));
            return 0;
        }
        if (args.Length >= 3 && args[0] == "configs")
        {
            Directory.CreateDirectory(args[1]);
            Console.WriteLine("written=" + SetupWizardForm.EnsureConfigs(args[1], args[2], "real"));
            return 0;
        }
        if (args.Length > 0)
        {
            var info = BasaltModelInspector.Inspect(args[0]);
            Console.WriteLine("valid=" + info.Valid + " arch=" + info.Architecture +
                " context=" + info.ContextLength + " vision=" + info.HasVision +
                " experts=" + info.HasExperts + " drafter=" + info.HasDrafter +
                " length=" + info.Length);
            return info.Valid ? 0 : 2;
        }
        string root = Path.Combine(Path.GetTempPath(), "basalt-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Configs(Path.Combine(root, "configs"));
            ModelCatalogChecks();
            ModelProfiles(Path.Combine(root, "profiles"));
            NetworkFailures();
            LanShareChecks();
            RuntimeFallback(Path.Combine(root, "runtime"));
            Update(Path.Combine(root, "update"));
            Console.WriteLine("PASS model profiles, tuning, repair, rollback and retry");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL " + ex.GetType().FullName + ": " + ex.Message);
            Console.WriteLine(ex.StackTrace);
            throw;
        }
        finally { Directory.Delete(root, true); }
    }
}
