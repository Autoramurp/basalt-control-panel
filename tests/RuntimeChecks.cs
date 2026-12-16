using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using BasaltLauncher;

internal static class RuntimeChecks
{
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static List<string> LayoutProblems(Control root)
    {
        var problems = new List<string>();
        foreach (Control parent in Descendants(root))
        {
            var children = new List<Control>();
            foreach (Control child in parent.Controls)
            {
                if (!child.Visible) continue;
                children.Add(child);
                if (child.Left < 0 || child.Top < 0 ||
                    child.Right > parent.ClientSize.Width ||
                    child.Bottom > parent.ClientSize.Height)
                {
                    problems.Add(child.GetType().Name + " outside " +
                        (parent is Form ? "window" : parent.GetType().Name) +
                        ": " + child.Bounds);
                }
            }
            for (int i = 0; i < children.Count; i++)
            {
                for (int j = i + 1; j < children.Count; j++)
                {
                    Control first = children[i];
                    Control second = children[j];
                    bool interactive = first is SetupSelect || first is SetupInput ||
                        first is FlatButton || second is SetupSelect ||
                        second is SetupInput || second is FlatButton;
                    if (interactive && first.Bounds.IntersectsWith(second.Bounds))
                    {
                        problems.Add("overlap " + first.GetType().Name + " / " +
                            second.GetType().Name + ": " + first.Bounds + " vs " +
                            second.Bounds);
                    }
                }
            }
            foreach (Control child in children)
            {
                if (child.Text.Length == 0) continue;
                if (child is SetupSelect || child is FlatButton)
                {
                    Size text = TextRenderer.MeasureText(child.Text, child.Font);
                    if (text.Width > child.Width - 10)
                    {
                        problems.Add("text clipped " + child.Text + " (" +
                            text.Width + " > " + (child.Width - 10) + ")");
                    }
                }
            }
        }
        return problems;
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
        {
            foreach (Control nested in Descendants(child))
            {
                yield return nested;
            }
        }
    }

    private static void AuditChecks(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "serve"));
        File.WriteAllText(Path.Combine(root, "basalt.exe"), "fixture");
        Assert(!RuntimeLayout.IsRoot(root) && !RuntimeEnvironment.Inspect(root,root,false).HasServe,
            "Empty serve folder is not a server");
        string zip = Path.Combine(root, "手动 解压.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (string name in new[] { "bin/basalt.exe", "serve/server.py", "requirements.txt" })
                using (var writer = new StreamWriter(archive.CreateEntry("nested/release/" + name).Open()))
                    writer.Write("fixture");
        }
        var package = LocalBasaltPackage.Find(zip);
        string destination = Path.Combine(root, "指定目录");
        string modernZip = Path.Combine(root, "basalt-v0.8.0-windows-x64.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(modernZip, System.IO.Compression.ZipArchiveMode.Create))
            foreach (string name in new[] { "bin/basalt.exe", "serve/server.py", "pyproject.toml", "uv.lock" })
                using (var writer = new StreamWriter(archive.CreateEntry("modern/" + name).Open()))
                    writer.Write("fixture");
        var modern = LocalBasaltPackage.Find(modernZip);
        Assert(modern != null, "Accept Basalt 0.8 ZIP without requirements.txt");
        string extracted = modern.Extract(destination);
        Assert(RuntimeEnvironment.Inspect(extracted, extracted, false).HasRequirements,
            "Recognize Python dependencies after extraction");
        string first = package.Extract(destination);
        string second = package.Extract(destination);
        Assert(first != second && RuntimeLayout.IsRoot(first) && RuntimeLayout.IsRoot(second),
            "Nested ZIP installs into independently selected folders without replacing earlier installs");
        var model = CreateModel(Path.Combine(root, "models", "chosen.basalt"), "qwen4exp", 131072, false, true, true);
        SetupWizardForm.EnsureConfigs(root, model, "chosen");
        string preset = "basalt_config_128k.json";
        string file = Path.Combine(root, preset);
        var doc = LauncherConfig.Read(file);
        LauncherConfig.Section(doc, "engine")["vram-reserve-mib"] = 1024;
        LauncherConfig.Write(file, LauncherConfig.Serialize(doc));
        var launch = LauncherConfig.DocumentForLaunch(root, preset, model, "chosen", 8081);
        Assert(Convert.ToInt32(LauncherConfig.Section(launch, "engine")["vram-reserve-mib"]) == 1024,
            "Never rewrite an explicit VRAM reserve");
        using (var stream = File.OpenWrite(model))
        {
            stream.Position = 64 + 128 + 64;
            stream.Write(BitConverter.GetBytes(65536L), 0, 8);
        }
        Assert(!BasaltModelInspector.Inspect(model).Valid && !BasaltModelValidator.IsUsable(model) &&
            SetupWizardForm.ScanModels(root).Count == 0, "Overlapping sections rejected at every stage");
        var view = GpuDeviceView.Create(new List<GpuReading> {
            new GpuReading { Index=0, MemoryTotalMib=32768 }, new GpuReading { Index=1, MemoryTotalMib=16384 }
        }, "1,0");
        Assert(LauncherConfig.PrimaryMemory(view, new[] { 0 }) == 16384, "Use the selected CUDA ordinal");
        Assert(ControlForm.PlanFailureReason("mapping", "unrelated", "Blackwell CUDA", 0) == "mapping" &&
            ControlForm.PlanFailureReason("", "invalid KV", "GPU memory CUDA", 1) == "invalid KV",
            "Use the plan error instead of guessing from device names");
        Assert(!ControlForm.IsReadyForLaunch("unloaded", false, false) &&
            ControlForm.IsReadyForLaunch("unloaded", false, true) &&
            !ControlForm.IsReadyForLaunch("failed", true, false) &&
            ControlForm.IsReadyForLaunch("loaded", false, false), "Eager and lazy readiness");
        string log = Path.Combine(root, "launcher_run.log");
        File.WriteAllText(log, "kv=fp8\n[server] error: gemma4: the KV pool's 737 MiB do not hold one conversation of the whole context (1062 MiB); lower --max-context");
        var shortage = StartupFailure.FromLog(root, "gemma", "128K", false, 1);
        Assert(shortage.Cause.Contains("737") && shortage.Cause.Contains("1062") &&
            !string.Join(" ",shortage.Advice).Contains("fp8"), "Accurate KV pool and no duplicate advice");
        File.WriteAllText(log, "CUDA_VISIBLE_DEVICES=0\nengine version 0.7.3\nresident-budget=0\n[server] error: disk full");
        string actual = StartupFailure.FromLog(root,"","",false,1).Cause;
        File.WriteAllText(log, "[server] error: disk full");
        Assert(StartupFailure.FromLog(root,"","",false,1).Cause == actual,
            "Normal status fields do not hide the disk error");
        File.WriteAllText(log, "ModuleNotFoundError: No module named 'model_file'");
        Assert(StartupFailure.FromLog(root, "", "", false, 1).Cause.Contains("model_file"),
            "Missing model reader should not be reported as an external Python package");
        var pack = ModelCatalog.All[0].Snapshot();
        string other = pack.FullPath(root) + ".other.part";
        File.WriteAllText(other, "keep");
        Assert(!pack.HasPartial(root), "Different revision does not imply a resumable download");
        string part = pack.DownloadPath(root) + ".part";
        File.WriteAllText(part, "part");
        File.WriteAllText(part + ".meta", "sha256=stale");
        Assert(!pack.HasPartial(root) && File.Exists(part), "Stale resume metadata is not usable or deleted by scanning");
        File.WriteAllText(part + ".meta", "sha256=" + pack.Digest + "\nlength=" + pack.Length);
        Assert(pack.HasPartial(root) && ModelDownload.DiscardPartial(pack, root) &&
            File.Exists(other) && !File.Exists(part) && !File.Exists(part + ".meta"),
            "Cancelling removes only the selected revision");
    }

    private static void ExportChecks(string root)
    {
        Directory.CreateDirectory(root);
        var trace = new ServiceDiagnostics();
        Assert(trace.Id != new ServiceDiagnostics().Id, "Independent launch attempts");
        trace.State("loaded", "reading", 131072, 2048, 1, 5, new List<GpuReading> {
            new GpuReading { Name = "sample-card", MemoryUsedMib = 900, MemoryTotalMib = 1200 }
        });
        string snapshot = trace.Snapshot();
        Assert(snapshot.Contains("最低提交余量") && snapshot.Contains("sample-card") &&
            snapshot.Contains("2048/131072"), "Failure retains memory, GPU and last known state");
        string raw = "Authorization: Bearer hidden-value\n" +
            "{\"api_key\":\"hidden-value\"}\n--api-key hidden-value\nCookie: a=b; s=hidden-value\n" +
            @"C:\Users\Private Name\AppData\Local\Basalt\engine.log";
        string path = Path.Combine(root, "launcher_run.log");
        File.WriteAllText(path, "basalt load: fatal earliest-marker\n" +
            new string('a', 30000) + "\n" + string.Concat(System.Linq.Enumerable.Repeat("progress\n", 120)) +
            "last-marker\n");
        var failure = StartupFailure.FromLog(root, "test", "128K", false, 1);
        Assert(failure.Detail.Contains("earliest-marker") && failure.Detail.Contains("last-marker"),
            "An earlier load error and the tail both survive");
        string enginePath = Path.Combine(root, "engine.log");
        File.WriteAllText(enginePath, "12-13 10:00:00 old-marker\n12-13 11:10:02 engine-marker\n");
        File.WriteAllText(path, "[server] engine log: " + enginePath + "\n" +
            string.Concat(System.Linq.Enumerable.Repeat("normal progress\n", 18000)), Encoding.Default);
        var extended = StartupFailure.FromLog(root, "", "", false, 1, 0, new DateTime(2026,12,13,11,10,1));
        Assert(extended.Detail.Contains("engine-marker") && !extended.Detail.Contains("old-marker"),
            "Long launcher logs retain current engine evidence only");
        var entry = new DiagnosticsEntry { Area = DiagnosticsArea.Service, Level = "ERROR",
            OperationId = trace.Id, Message = "=1+1", Detail = snapshot + "\n" + failure.Detail + "\n" + raw,
            Stack = DiagnosticsLog.DescribeExceptionTree(new Exception("outer", new IOException("inner-marker"))) };
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        using (var form = new LogTableForm("", ""))
        {
            var type = typeof(LogTableForm);
            var row = type.GetNestedType("LogRow", System.Reflection.BindingFlags.NonPublic)
                .GetMethod("From", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                .Invoke(null, new object[] { entry });
            var grid = (DataGridView)type.GetField("grid", flags).GetValue(form);
            grid.Rows[grid.Rows.Add()].Tag = row;
            foreach (string method in new[] { "WriteText", "WriteCsv" })
            {
                string output = Path.Combine(root, method);
                type.GetMethod(method, flags).Invoke(form, new object[] { output });
                string text = File.ReadAllText(output);
                Assert(text.Contains("earliest-marker") && text.Contains("last-marker") &&
                    text.Contains(trace.Id) && text.Contains("inner-marker") && text.Contains("HRESULT") &&
                    !text.Contains("hidden-value") && !text.Contains("Private Name") &&
                    text.Contains("<user>") && (method != "WriteCsv" || text.Contains("'=1+1")),
                    "Export keeps evidence and removes secrets: " + method);
                if (method == "WriteText")
                    Console.WriteLine(ServiceDiagnostics.CrashEvidence(new List<DateTime> { entry.TimeUtc.ToLocalTime() })[entry.TimeUtc.ToLocalTime()]);
            }
        }
    }

    private static void StartupDiagnosisChecks(string root)
    {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "launcher_run.log");
        string old = "12-13 11:00:09 basalt: CUDA error: illegal memory access\n";
        string current = "12-13 11:03:44 basalt generate: GPU cache; adaptive swaps exchange them with the GPU cache\n";
        var start = new DateTime(2026, 12, 13, 11, 3, 42);
        Assert(StartupFailure.CurrentEngineLog(old + current, start).Trim() == current.Trim(), "Ignore prior engine attempts");
        File.WriteAllText(path, current + "basalt verify: captured (upload no error, sync no error)\n[server] error: the SSD is kept awake while rows are read: one page\n");
        var silent = StartupFailure.FromLog(root, "Qwen4", "128K", false, 1);
        Assert(silent.Cause.Contains("1") && !silent.Cause.Contains("CUDA") && !silent.Cause.Contains("SSD") && !silent.Cause.Contains("no error"), "Issue 2 progress is not a CUDA error");
        File.AppendAllText(path, "CUDA error: illegal memory access");
        Assert(StartupFailure.FromLog(root, "", "", false, 1).Cause.Contains("CUDA"), "Keep explicit CUDA error");
        File.WriteAllText(path, "[server] error: could not check this model's flags (exit code 4294967295)\n[server] error: no model passed its checks");
        Assert(StartupFailure.FromLog(root, "", "", false, 2).Cause.Contains("4294967295"), "Preserve model check exit code");
        Assert(StartupFailure.FromException("", "", new Exception("GPU 预检失败，请降低显存占用")).Cause.Contains("GPU"), "VRAM usage is not port conflict");
        Assert(StartupFailure.FromException("", "", new Exception("端口 8081 已占用")).Cause ==
            StartupFailure.FromException("", "", new Exception("address already in use")).Cause, "Keep port conflicts");
        var missingModelFile = InstallFailureClassifier.Classify(
            new FileNotFoundException("Missing model", "model.basalt"), SetupStage.Check);
        Assert(missingModelFile.Kind != InstallFailureKind.CorruptEnvironment,
            "Non-runtime FileNotFoundException must not claim Python environment corruption");
        var cudaDll = StartupFailure.FromLog(root, "", "", false, unchecked((int)0xC000007B));
        Assert(cudaDll.Cause.Contains("0xC000007B") && string.Join(" ", cudaDll.Advice).Contains("在线修复"),
            "0xC000007B gives architecture mismatch repair advice");
        var accessDenied = StartupFailure.FromException("", "", new UnauthorizedAccessException("denied"));
        Assert(string.Join(" ", accessDenied.Advice).Contains("权限"),
            "UnauthorizedAccessException provides permission advice");
        var planKv = StartupFailure.FromException("gemma", "256K", new InvalidOperationException(
            "GPU 预检失败：gemma4: the KV pool's 737 MiB do not hold one conversation of the whole context (1062 MiB)。\n\n引擎输出：{}"));
        Assert(planKv.Cause.Contains("737") && !string.Join(" ", planKv.Advice).Contains("多卡配置"),
            "Preflight KV shortage gives KV advice rather than multi-GPU mapping advice");
        var planArg = StartupFailure.FromException("qwen", "128K", new InvalidOperationException(
            "GPU 预检失败：unknown argument --pool-workers。\n\n引擎输出：usage"));
        Assert(planArg.Cause.Contains("参数") && !string.Join(" ", planArg.Advice).Contains("多卡配置"),
            "Preflight unknown argument gives flag/engine advice rather than multi-GPU mapping advice");
        var planMap = StartupFailure.FromException("qwen", "128K", new InvalidOperationException(
            "GPU 预检失败：设备序号 0 对应 GPU 1，与所选 GPU 0 不一致。\n\n引擎输出：{}"));
        Assert(string.Join(" ", planMap.Advice).Contains("多卡配置"),
            "Preflight card mismatch keeps multi-GPU mapping advice");
    }

    private static void LayoutChecks(string parent)
    {
        string root = Path.Combine(parent, "整合包", "release", "AI-Qwen4-35B-A3B-Basalt");
        Directory.CreateDirectory(Path.Combine(parent, "其他目录"));
        Directory.CreateDirectory(Path.Combine(root, "serve"));
        File.WriteAllText(Path.Combine(root, "serve", "server.py"), "# test");
        string models = Directory.CreateDirectory(Path.Combine(root, "models")).FullName;
        string python = Path.Combine(root, "venv", "Scripts", "python.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(python));
        File.WriteAllText(python, "");
        File.WriteAllText(Path.Combine(root, "venv", "pyvenv.cfg"), "");
        var partial = BasaltLauncher.RuntimeEnvironment.Inspect(root, root, false);
        Assert(partial.HasServe && partial.HasPython && !partial.HasEngine && !RuntimeLayout.IsRoot(root),
            "Detect individual components even without the engine");
        string flat = Path.Combine(root, "basalt.exe");
        File.WriteAllText(flat, "");
        bool ambiguous;
        Assert(RuntimeLayout.Find(parent, out ambiguous) == root && !ambiguous &&
            RuntimeLayout.Find(models, out ambiguous) == root &&
            RuntimeLayout.Find(flat, out ambiguous) == root &&
            BasaltLauncher.RuntimeEnvironment.Python(root) == python &&
            RuntimeLayout.Engine(root) == flat, "Nested manual install without requirements");
        string standard = Path.Combine(root, "bin", "basalt.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(standard));
        File.WriteAllText(standard, "");
        Assert(RuntimeLayout.Engine(root) == standard, "Prefer standard engine");
        string other = Path.Combine(parent, "Basalt");
        Directory.CreateDirectory(Path.Combine(other, "serve"));
        File.WriteAllText(Path.Combine(other, "serve", "server.py"), "# test");
        File.WriteAllText(Path.Combine(other, "basalt.exe"), "");
        Assert(RuntimeLayout.Find(parent, out ambiguous) == null && ambiguous,
            "Do not guess between multiple installs");
    }

    private static void Configs(string root)
    {
        Directory.CreateDirectory(root);
        string model = Path.Combine(root, "models", "sample.basalt");
        CreateModel(model, "qwen4exp", 1048576, true, true, true);
        Assert(SetupWizardForm.EnsureConfigs(root, model, "sample") == 7, "Generate all seven presets");
        Assert(SetupWizardForm.EnsureConfigs(root, model, "sample") == 0, "Existing presets preserved");
        var tuning = new EngineTuning { Prefill = "8192", VramReserveMib = 1280, RamReserveMib = 2560, Spec = 12, SuffixDraft = 4 };
        Assert(tuning.Save(root) == 7 && EngineTuning.Load(root).Prefill == "8192", "Numeric prefill round trip");
        var profileTuning = EngineTuning.Load(root);
        EngineTuning.SaveAutoProfileSelection(root, profileTuning.ModelInfo,
            profileTuning.ModelAlias, "balanced", profileTuning);
        Assert(EngineTuning.ReadSavedAutoProfile(root, profileTuning.ModelInfo,
                profileTuning.ModelAlias, profileTuning) == "balanced",
            "Auto profile label persists with its tuning signature");
        var changedProfile = profileTuning.Copy();
        changedProfile.AdaptSwaps += 1;
        Assert(EngineTuning.ReadSavedAutoProfile(root, changedProfile.ModelInfo,
                changedProfile.ModelAlias, changedProfile) == "",
            "Auto profile label drops out when the saved values changed");
        EngineTuning.SaveAutoProfileSelection(root, changedProfile.ModelInfo,
            changedProfile.ModelAlias, "custom", changedProfile);
        Assert(EngineTuning.ReadSavedAutoProfile(root, changedProfile.ModelInfo,
                changedProfile.ModelAlias, changedProfile) == "custom",
            "Custom auto profile survives a restart with matching values");
        tuning.Prefill = "auto";
        tuning.Save(root);
        for (int i = 0; i < SetupWizardForm.ContextConfigs.Length; i++)
        {
            var doc = LauncherConfig.Read(Path.Combine(root, SetupWizardForm.ContextConfigs[i]));
            var entry = (Dictionary<string, object>)((IList)doc["models"])[0];
            var engine = LauncherConfig.Section(doc, "engine");
            Assert(Convert.ToInt64(entry["max-context"]) == SetupWizardForm.ContextTokens[i], "Preset context");
            object specValue = entry.ContainsKey("spec")
                ? entry["spec"] : engine.ContainsKey("spec") ? engine["spec"] : null;
            object suffixValue = entry.ContainsKey("suffix-draft")
                ? entry["suffix-draft"] : engine.ContainsKey("suffix-draft")
                    ? engine["suffix-draft"] : null;
            Assert(Equals(engine["prefill"], "auto") && Equals(engine["vram-reserve-mib"], 1280)
                && Equals(engine["ram-reserve-mib"], 2560) && Equals(specValue, 12)
                && Equals(suffixValue, 4), "Effective tuning " + i);
        }
        string first = Path.Combine(root, SetupWizardForm.ContextConfigs[0]);
        string old = File.ReadAllText(first);
        File.WriteAllText(Path.Combine(root, SetupWizardForm.ContextConfigs[6]), "{");
        bool failed = false;
        try { tuning.Save(root); } catch { failed = true; }
        Assert(failed && File.ReadAllText(first) == old, "Malformed preset leaves others intact");
    }

    private static void TuningSemantics(string root)
    {
        Directory.CreateDirectory(root);
        string model = CreateModel(Path.Combine(root, "models", "qwen.basalt"),
            "qwen4exp", 1048576, true, true, true);
        BasaltModelInfo info = BasaltModelInspector.Inspect(model);
        Assert(SetupWizardForm.EnsureConfigs(root, model, "qwen") == 7,
            "Tuning semantics presets");

        var fixedResident = new EngineTuning
        {
            ModelInfo = info,
            Kv = "int8",
            KvResidentAuto = false,
            KvResidentTokens = 1048576,
            Prefill = "auto",
            VramReserveMib = 1024,
            RamReserveMib = 2048,
            Spec = 8,
            SuffixDraft = 3
        };
        fixedResident.Save(root);
        var defaultDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        var oneMDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config_1m.json"));
        Assert(Convert.ToInt64(LauncherConfig.Section(defaultDoc, "engine")["kv-resident"]) == 524288,
            "Fixed 1M still caps the 512K preset");
        Assert(Convert.ToInt64(LauncherConfig.Section(oneMDoc, "engine")["kv-resident"]) == 1048576,
            "Fixed 1M keeps the 1M preset");
        var reloadedResident = EngineTuning.Load(root, model);
        Assert(!reloadedResident.KvResidentAuto &&
            reloadedResident.KvResidentTokens == 1048576,
            "Fixed custom KV value survives reopening: " +
            reloadedResident.KvResidentTokens);
        reloadedResident.Save(root);
        oneMDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config_1m.json"));
        defaultDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        Assert(Convert.ToInt64(LauncherConfig.Section(oneMDoc, "engine")["kv-resident"]) == 1048576 &&
            Convert.ToInt64(LauncherConfig.Section(defaultDoc, "engine")["kv-resident"]) == 524288,
            "Saving a reopened fixed value does not shrink the 1M preset");

        fixedResident.KvResidentTokens = 600000;
        fixedResident.Save(root);
        var customResident = EngineTuning.Load(root, model);
        Assert(!customResident.KvResidentAuto && customResident.KvResidentTokens == 600000,
            "A custom fixed KV value outside the presets survives reopening: " +
            customResident.KvResidentTokens);

        // Switching to a precision that cannot stay resident must not erase the
        // user's fixed maximum; switching back has to write it again. Qwen4
        // streams every layout, so the round trip runs on Qwen3.8-27B, which
        // refuses packed residency.
        string packedRoot = Path.Combine(root, "packed-switch");
        Directory.CreateDirectory(packedRoot);
        string packedModel = CreateModel(Path.Combine(packedRoot, "models", "q35.basalt"),
            "qwen35", 1048576, false, false, true);
        BasaltModelInfo packedInfo = BasaltModelInspector.Inspect(packedModel);
        Assert(SetupWizardForm.EnsureConfigs(packedRoot, packedModel, "q35") == 7,
            "Packed-switch presets");
        var packedSwitch = new EngineTuning
        {
            ModelInfo = packedInfo,
            ModelAlias = "q35",
            Kv = "nvfp4",
            KvResidentAuto = false,
            KvResidentTokens = 600000,
            Prefill = "auto",
            VramReserveMib = 1024,
            RamReserveMib = 2048,
            Spec = 8,
            SuffixDraft = 3
        };
        packedSwitch.Save(packedRoot);
        var packedSwitchDoc = LauncherConfig.Read(Path.Combine(packedRoot, "basalt_config_1m.json"));
        Assert(!LauncherConfig.Section(packedSwitchDoc, "engine").ContainsKey("kv-resident") &&
            EngineTuning.Load(packedRoot, packedModel, "q35").KvResidentTokens == 600000,
            "NVFP4 drops the incompatible preset flag but keeps the fixed 600000 choice");
        var backToInt8 = new EngineTuning
        {
            ModelInfo = packedInfo,
            ModelAlias = "q35",
            Kv = "int8",
            KvResidentAuto = false,
            KvResidentTokens = 600000,
            Prefill = "auto",
            VramReserveMib = 1024,
            RamReserveMib = 2048,
            Spec = 8,
            SuffixDraft = 3
        };
        backToInt8.Save(packedRoot);
        var backOneM = LauncherConfig.Read(Path.Combine(packedRoot, "basalt_config_1m.json"));
        var backDefault = LauncherConfig.Read(Path.Combine(packedRoot, "basalt_config.json"));
        Assert(Convert.ToInt64(LauncherConfig.Section(backOneM, "engine")["kv-resident"]) == 600000 &&
            Convert.ToInt64(LauncherConfig.Section(backDefault, "engine")["kv-resident"]) == 524288,
            "Switching back to INT8 restores 600000 and still caps the 512K preset");

        var mmap = new EngineTuning
        {
            ModelInfo = info,
            Kv = "int8",
            ResidentExperts = false,
            Prefill = "auto",
            VramReserveMib = 1024,
            RamReserveMib = 2048,
            Spec = 8,
            SuffixDraft = 3
        };
        mmap.Save(root);
        var mmapDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        var mmapEntry = (Dictionary<string, object>)((IList)mmapDoc["models"])[0];
        var mmapEngine = LauncherConfig.Section(mmapDoc, "engine");
        object mmapEntryValue = mmapEntry.ContainsKey("mmap-experts")
            ? mmapEntry["mmap-experts"]
            : mmapEngine.ContainsKey("mmap-experts") ? mmapEngine["mmap-experts"] : null;
        object mmapResidentValue = mmapEntry.ContainsKey("resident-experts")
            ? mmapEntry["resident-experts"]
            : mmapEngine.ContainsKey("resident-experts") ? mmapEngine["resident-experts"] : null;
        Assert(Equals(mmapResidentValue, false) &&
            Equals(mmapEntryValue, true),
            "File-mapped experts write an explicit resident opt-out; got resident=" +
            Convert.ToString(mmapResidentValue) + ", mmap=" + Convert.ToString(mmapEntryValue));
        string mmapLaunch = LauncherConfig.ForLaunch(root, "basalt_config.json",
            model, "qwen", 8081, false);
        var mmapLaunchDoc = LauncherConfig.Read(mmapLaunch);
        var mmapLaunchEngine = LauncherConfig.Section(mmapLaunchDoc, "engine");
        var mmapLaunchEntry = (Dictionary<string, object>)
            ((IList)mmapLaunchDoc["models"])[0];
        object mmapLaunchValue = mmapLaunchEntry.ContainsKey("mmap-experts")
            ? mmapLaunchEntry["mmap-experts"]
            : mmapLaunchEngine.ContainsKey("mmap-experts") ? mmapLaunchEngine["mmap-experts"] : null;
        object residentLaunchValue = mmapLaunchEntry.ContainsKey("resident-experts")
            ? mmapLaunchEntry["resident-experts"]
            : mmapLaunchEngine.ContainsKey("resident-experts")
                ? mmapLaunchEngine["resident-experts"] : null;
        Assert(Equals(residentLaunchValue, false) &&
            Equals(mmapLaunchValue, true),
            "File-mapped expert mode reaches the final launch config; got resident=" +
            Convert.ToString(residentLaunchValue) + ", mmap=" + Convert.ToString(mmapLaunchValue));
        Assert(!EngineTuning.Load(root, model).ResidentExperts,
            "File-mapped expert mode reopens as file mapping");
        mmap.ResidentExperts = true;
        mmap.Save(root);
        Assert(EngineTuning.Load(root, model).ResidentExperts,
            "Resident expert mode reopens as resident");

        // A legacy engine->mmap-experts=false is a request for the default
        // resident path, not an explicit opt-in to file mapping.
        string legacyPath = Path.Combine(root, "basalt_config.json");
        var legacyDoc = LauncherConfig.Read(legacyPath);
        var legacyEntry = (Dictionary<string, object>)((IList)legacyDoc["models"])[0];
        var legacyEngine = LauncherConfig.Section(legacyDoc, "engine");
        legacyEntry.Remove("resident-experts");
        legacyEntry.Remove("mmap-experts");
        legacyEngine.Remove("resident-experts");
        legacyEngine["mmap-experts"] = false;
        LauncherConfig.Write(legacyPath, LauncherConfig.Serialize(legacyDoc));
        string legacyLaunch = LauncherConfig.ForLaunch(root, "basalt_config.json",
            model, "qwen", 8081, false);
        var legacyLaunchDoc = LauncherConfig.Read(legacyLaunch);
        var legacyLaunchEntry = (Dictionary<string, object>)
            ((IList)legacyLaunchDoc["models"])[0];
        var legacyLaunchEngine = LauncherConfig.Section(legacyLaunchDoc, "engine");
        Assert(!legacyLaunchEntry.ContainsKey("mmap-experts") &&
            !legacyLaunchEngine.ContainsKey("mmap-experts"),
            "Legacy mmap-experts=false stays on the default resident path");

        legacyEntry["resident-experts"] = false;
        legacyEntry["mmap-experts"] = false;
        legacyEngine["resident-experts"] = true;
        LauncherConfig.Write(legacyPath, LauncherConfig.Serialize(legacyDoc));
        string rowOverrideLaunch = LauncherConfig.ForLaunch(root, "basalt_config.json",
            model, "qwen", 8081, false);
        var rowOverrideDoc = LauncherConfig.Read(rowOverrideLaunch);
        var rowOverrideEntry = (Dictionary<string, object>)
            ((IList)rowOverrideDoc["models"])[0];
        var rowOverrideEngine = LauncherConfig.Section(rowOverrideDoc, "engine");
        object rowResident = rowOverrideEntry.ContainsKey("resident-experts")
            ? rowOverrideEntry["resident-experts"]
            : rowOverrideEngine.ContainsKey("resident-experts")
                ? rowOverrideEngine["resident-experts"] : null;
        object rowMmap = rowOverrideEntry.ContainsKey("mmap-experts")
            ? rowOverrideEntry["mmap-experts"]
            : rowOverrideEngine.ContainsKey("mmap-experts")
                ? rowOverrideEngine["mmap-experts"] : null;
        Assert(Equals(rowResident, false) && Equals(rowMmap, true),
            "A model-row resident=false overrides a shared resident=true");

        foreach (string prefill in new[]
                 { "auto", "auto:8192", "auto:16384", "auto:32768", "8192", "16384", "32768" })
        {
            var tuning = new EngineTuning
            {
                ModelInfo = info,
                Kv = "int8",
                Prefill = prefill,
                VramReserveMib = 1024,
                RamReserveMib = 2048,
                Spec = 8,
                SuffixDraft = 3
            };
            tuning.Save(root);
            Assert(EngineTuning.Load(root, model).Prefill == prefill,
                "Prefill semantics round trip: " + prefill);
        }

        var qwen38 = new BasaltModelInfo
        {
            Valid = true,
            Architecture = "qwen35",
            Path = "qwen38-27b.basalt"
        };
        Assert(GpuMemory.EstimatedKvResidentMib(32768, "fp16", qwen38) == 2048,
            "Qwen3.8-27B 32K FP16 KV estimate matches 64 KiB/position");
        Assert(info.KvAttentionLayers == 10,
            "Qwen4 meta exposes its 10 KV-bearing QSA layers");
        Assert(GpuMemory.EstimatedKvResidentMib(20480, "int8", info) == 206,
            "Qwen4 20K INT8 residency counts all ten QSA layers, not one: " +
            GpuMemory.EstimatedKvResidentMib(20480, "int8", info));
        var unknown = new BasaltModelInfo
        {
            Valid = true,
            Architecture = "futurearch",
            Path = "future.basalt"
        };
        Assert(GpuMemory.EstimatedKvResidentMib(32768, "fp16", unknown) == -1,
            "Unknown models show positions instead of inventing MiB");

        var followTuning = new EngineTuning
        {
            ModelInfo = info,
            Kv = "int8",
            Prefill = "auto",
            VramReserveMib = 1024,
            RamReserveMib = 2048,
            Spec = -1,
            SuffixDraft = 0
        };
        followTuning.Save(root);
        var followDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        var followEntry = (Dictionary<string, object>)((IList)followDoc["models"])[0];
        var followEngine = LauncherConfig.Section(followDoc, "engine");
        Assert(!followEntry.ContainsKey("spec") && !followEngine.ContainsKey("spec") &&
            !followEntry.ContainsKey("suffix-draft") &&
            !followEngine.ContainsKey("suffix-draft"),
            "Following the engine writes no speculative override");

        followTuning.Spec = 0;
        followTuning.SuffixDraft = 0;
        followTuning.Save(root);
        var offDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        var offEntry = (Dictionary<string, object>)((IList)offDoc["models"])[0];
        var offEngine = LauncherConfig.Section(offDoc, "engine");
        object offSpec = offEntry.ContainsKey("spec")
            ? offEntry["spec"] : offEngine.ContainsKey("spec") ? offEngine["spec"] : null;
        Assert(Equals(offSpec, 0), "Explicit spec=0 stays disabled instead of following");

        followTuning.Spec = 8;
        followTuning.SuffixDraft = 3;
        followTuning.Save(root);
        var explicitDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        var explicitEntry = (Dictionary<string, object>)((IList)explicitDoc["models"])[0];
        var explicitEngine = LauncherConfig.Section(explicitDoc, "engine");
        object explicitSpec = explicitEntry.ContainsKey("spec")
            ? explicitEntry["spec"] : explicitEngine.ContainsKey("spec")
                ? explicitEngine["spec"] : null;
        Assert(Equals(explicitSpec, 8), "Explicit speculative settings survive");

        using (var form = new EngineTuningForm(root, model))
        {
            List<string> layout = LayoutProblems(form);
            Assert(layout.Count == 0,
                "Performance tuning window has no clipped or overlapping controls: " +
                string.Join("; ", layout.ToArray()));
        }

        using (var autoStopOff = new AutoStopForm(0))
        {
            autoStopOff.CreateControl();
            Assert(LayoutProblems(autoStopOff).Count == 0,
                "Auto-stop off dialog keeps its mode buttons and input unclipped");
        }
        using (var autoStopOn = new AutoStopForm(30))
        {
            autoStopOn.CreateControl();
            Assert(LayoutProblems(autoStopOn).Count == 0,
                "Auto-stop minutes dialog keeps its mode buttons and input unclipped");
            var flags = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic;
            var input = (SetupInput)typeof(AutoStopForm).GetField("minutesInput", flags)
                .GetValue(autoStopOn);
            var off = (FlatButton)typeof(AutoStopForm).GetField("offButton", flags)
                .GetValue(autoStopOn);
            var minutes = (FlatButton)typeof(AutoStopForm).GetField("minutesButton", flags)
                .GetValue(autoStopOn);
            Assert(input.Enabled, "Auto-stop starts with the minute field enabled");
            off.PerformClick();
            Assert(!input.Enabled, "Choosing Off disables the minute field");
            minutes.PerformClick();
            Assert(input.Enabled, "Choosing minutes re-enables the minute field");
        }

        string switchRoot = Path.Combine(root, "switch");
        Directory.CreateDirectory(switchRoot);
        string switchQwen = CreateModel(Path.Combine(switchRoot, "models", "qwen.basalt"),
            "qwen4exp", 262144, true, true, true);
        string switchDeep = CreateModel(Path.Combine(switchRoot, "models", "deep.basalt"),
            "deepseek41", 131072, false, true, false);
        SetupWizardForm.EnsureConfigs(switchRoot, switchQwen, "qwen");
        var deepDefaults = EngineTuning.Load(switchRoot, switchDeep);
        Assert(deepDefaults.ModelInfo != null &&
            deepDefaults.ModelInfo.Architecture == "deepseek41" &&
            deepDefaults.Kv == "fp8",
            "Tuning window follows the selected model before presets exist");
    }

    private static void ScopedTuningChecks(string root)
    {
        Directory.CreateDirectory(root);
        string model = CreateModel(Path.Combine(root, "models", "qwen.basalt"),
            "qwen4exp", 262144, true, true, true, null, true);
        BasaltModelInfo info = BasaltModelInspector.Inspect(model);
        Assert(info.HasDmtp && info.HasMtp && info.HasDflash2 &&
            BasaltModelInspector.SupportsDrafterChoice(info) &&
            BasaltModelInspector.SupportsMtpMaxT(info),
            "DMTP pack exposes all three drafters and stays MTP-capable");
        Assert(SetupWizardForm.EnsureConfigs(root, model, "qwen") == 7,
            "Scoped tuning presets");

        var doc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        var engine = LauncherConfig.Section(doc, "engine");
        engine["drafter"] = "dmtp";
        engine["mtp-max-t"] = 0;
        engine["mtp-window"] = 16384;
        LauncherConfig.Write(Path.Combine(root, "basalt_config.json"),
            LauncherConfig.Serialize(doc));
        var loaded = EngineTuning.Load(root, model, "qwen");
        Assert(loaded.Drafter == "dmtp", "Existing drafter=dmtp is read back as dmtp");
        Assert(loaded.MtpMaxT == 0, "mtp-max-t=0 is read as the documented follow-spec value");
        loaded.Save(root, model, "qwen");
        doc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        engine = LauncherConfig.Section(doc, "engine");
        Assert(Equals(engine["drafter"], "dmtp"),
            "Saving an unrelated field keeps drafter=dmtp");
        Assert(Convert.ToInt32(engine["mtp-max-t"]) == 0 &&
            Convert.ToInt32(engine["mtp-window"]) == 16384,
            "Saving keeps mtp-max-t=0 and the MTP attention window");
        string dmtpLaunch = LauncherConfig.ForLaunch(root, "basalt_config.json",
            model, "qwen", 8081, false);
        var dmtpLaunchEngine = LauncherConfig.Section(
            LauncherConfig.Read(dmtpLaunch), "engine");
        Assert(Equals(dmtpLaunchEngine["drafter"], "dmtp") &&
            Convert.ToInt32(dmtpLaunchEngine["mtp-max-t"]) == 0 &&
            Convert.ToInt32(dmtpLaunchEngine["mtp-window"]) == 16384,
            "A DMTP preset reaches the final launch config with both MTP values");

        var splitDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config_1m.json"));
        var splitEntry = (Dictionary<string, object>)
            ((IList)splitDoc["models"])[0];
        splitEntry["gpu-mode"] = "split";
        splitEntry["drafter"] = "dflash2";
        splitEntry["mtp-max-t"] = 4;
        LauncherConfig.Write(Path.Combine(root, "basalt_config_1m.json"),
            LauncherConfig.Serialize(splitDoc));
        string splitLaunch = LauncherConfig.ForLaunch(root, "basalt_config_1m.json",
            model, "qwen", 8081, false);
        var splitEngine = LauncherConfig.Section(LauncherConfig.Read(splitLaunch), "engine");
        Assert(!splitEngine.ContainsKey("drafter"),
            "DFlash2 is removed from a layer-split launch instead of being rejected");

        loaded.Drafter = "";
        loaded.MtpMaxT = 12;
        loaded.Save(root, model, "qwen");
        doc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        engine = LauncherConfig.Section(doc, "engine");
        Assert(!engine.ContainsKey("drafter") && Convert.ToInt32(engine["mtp-max-t"]) == 12,
            "Turning the drafter off removes it; MTP cap is still written");
        Assert(EngineTuning.Load(root, model, "qwen").MtpMaxT == 12,
            "MTP draft cap round trips");

        string deep = CreateModel(Path.Combine(root, "models", "deep.basalt"),
            "deepseek41", 131072, false, true, false);
        doc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        var models = (IList)doc["models"];
        var first = (Dictionary<string, object>)models[0];
        first["idle-unload"] = 111;
        first["kv"] = "int8";
        first["prefill"] = "auto:16384";
        var second = new Dictionary<string, object>(first);
        second["alias"] = "deep";
        second["model"] = "models/deep.basalt";
        second["idle-unload"] = 222;
        second["kv"] = "fp16";
        second["prefill"] = 8192;
        models.Add(second);
        // Give the shared engine a drafter and spec that the second entry
        // inherits; removing them for the selected entry must push the
        // inherited values down instead of changing the second model.
        engine = LauncherConfig.Section(doc, "engine");
        engine["drafter"] = "dflash2";
        engine["spec"] = 8;
        engine["resident-experts"] = true;
        engine["adapt-swaps"] = 32;
        first.Remove("drafter");
        first.Remove("spec");
        first.Remove("resident-experts");
        first.Remove("adapt-swaps");
        second.Remove("drafter");
        second.Remove("spec");
        second.Remove("resident-experts");
        second.Remove("adapt-swaps");
        LauncherConfig.Write(Path.Combine(root, "basalt_config.json"),
            LauncherConfig.Serialize(doc));

        var scoped = new EngineTuning
        {
            ModelInfo = info,
            ModelAlias = "qwen",
            Kv = "int8",
            Prefill = "auto",
            VramReserveMib = 1024,
            RamReserveMib = 2048,
            Spec = 0,
            SuffixDraft = 3,
            Drafter = ""
        };
        scoped.Save(root, model, "qwen");
        doc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        models = (IList)doc["models"];
        first = (Dictionary<string, object>)models[0];
        second = (Dictionary<string, object>)models[1];
        engine = LauncherConfig.Section(doc, "engine");
        object deepSpec = second.ContainsKey("spec") ? second["spec"] : engine["spec"];
        Assert(Equals(second["alias"], "deep") &&
            Equals(second["drafter"], "dflash2") &&
            Convert.ToInt32(deepSpec) == 8,
            "Multi-model preset keeps the other entry's inherited drafter and spec");
        Assert(!first.ContainsKey("drafter") && !engine.ContainsKey("drafter"),
            "Selected entry can turn its drafter off in a multi-model preset");
        Assert(Equals(second["model"], "models/deep.basalt"),
            "Multi-model save does not rewrite the other model's path");
        Assert(Equals(second["kv"], "fp16") && Convert.ToInt32(second["prefill"]) == 8192,
            "Multi-model save keeps the other entry's KV and fixed prefill");
        object otherResident = second.ContainsKey("resident-experts")
            ? second["resident-experts"]
            : engine.ContainsKey("resident-experts") ? engine["resident-experts"] : null;
        object otherAdapt = second.ContainsKey("adapt-swaps")
            ? second["adapt-swaps"]
            : engine.ContainsKey("adapt-swaps") ? engine["adapt-swaps"] : null;
        Assert(Equals(otherResident, true) && Convert.ToInt32(otherAdapt) == 32,
            "Multi-model save keeps the other entry's inherited expert cache settings");

        var custom = new EngineTuning
        {
            ModelInfo = info,
            ModelAlias = "qwen",
            Kv = "int8",
            Prefill = "12288",
            VramReserveMib = 1024,
            RamReserveMib = 2048,
            Spec = 8,
            SuffixDraft = 3
        };
        custom.Save(root, model, "qwen");
        Assert(EngineTuning.Load(root, model, "qwen").Prefill == "12288",
            "A fixed 12288 prefill survives reopening and saving");
        using (var form = new EngineTuningForm(root, model, null, "qwen"))
        {
            List<string> layout = LayoutProblems(form);
            Assert(layout.Count == 0,
                "Tuning form keeps a custom prefill visible without overlap: " +
                string.Join("; ", layout.ToArray()));
        }

        using (var advanced = new AdvancedTuningForm(info, "dmtp", 0, 0, 32768,
                   true, 32, 0, "direct", 2, 512, 0, true))
        {
            List<string> layout = LayoutProblems(advanced);
            Assert(layout.Count == 0,
                "Advanced tuning page keeps the DMTP row unclipped: " +
                string.Join("; ", layout.ToArray()));
        }

        var prefs = Path.Combine(root, "control_prefs.ini");
        File.WriteAllLines(prefs, new[]
        {
            "open_web_on_start=1",
            "kv_resident_mode_abc=1",
            "kv_resident_mode_override=auto",
            "kv_resident_mode=auto",
            "language=zh"
        });
        var updates = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("open_web_on_start", "0"),
            new KeyValuePair<string, string>("language", "en")
        };
        Assert(LauncherStorage.UpdateValues(prefs, updates), "Merged preference update");
        string prefsText = File.ReadAllText(prefs);
        Assert(prefsText.Contains("open_web_on_start=0") &&
            prefsText.Contains("language=en") &&
            prefsText.Contains("kv_resident_mode_abc=1") &&
            prefsText.Contains("kv_resident_mode_override=auto") &&
            prefsText.Contains("kv_resident_mode=auto"),
            "Global preference write preserves every scoped KV key");
    }

    private static void AliasChecks(string root)
    {
        Directory.CreateDirectory(root);
        string model = CreateModel(Path.Combine(root, "models", "qwen.basalt"),
            "qwen4exp", 262144, true, true, true);
        Assert(SetupWizardForm.EnsureConfigs(root, model, "alpha") == 7,
            "Alias presets use the first alias");
        var doc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        var models = (IList)doc["models"];
        var first = (Dictionary<string, object>)models[0];
        first["alias-marker"] = 111;
        ((Dictionary<string, object>)doc["engine"])["idle-unload"] = 300;
        first["idle-unload"] = 300;
        var second = new Dictionary<string, object>(first);
        second["alias"] = "beta";
        second["alias-marker"] = 222;
        second["idle-unload"] = 300;
        models.Add(second);
        LauncherConfig.Write(Path.Combine(root, "basalt_config.json"),
            LauncherConfig.Serialize(doc));

        var scanned = SetupWizardForm.ScanModels(root);
        Assert(scanned.Exists(x => x.Alias == "alpha") &&
            scanned.Exists(x => x.Alias == "beta"),
            "One model file expands into every alias the presets use");

        string alphaLaunch = LauncherConfig.ForLaunch(root, "basalt_config.json",
            model, "alpha", 8081, false);
        var alphaEntry = (Dictionary<string, object>)
            ((IList)LauncherConfig.Read(alphaLaunch)["models"])[0];
        Assert(Convert.ToInt32(alphaEntry["alias-marker"]) == 111,
            "Launching alias alpha picks alpha's entry, not the first path match");
        Assert(!((Dictionary<string, object>)LauncherConfig.Read(alphaLaunch)["engine"]).ContainsKey("idle-unload"),
            "Launch config drops legacy engine idle-unload");
        Assert(!alphaEntry.ContainsKey("idle-unload"),
            "Launch config drops the engine idle-unload key");
        string betaLaunch = LauncherConfig.ForLaunch(root, "basalt_config.json",
            model, "beta", 8081, false);
        var betaEntry = (Dictionary<string, object>)
            ((IList)LauncherConfig.Read(betaLaunch)["models"])[0];
        Assert(Convert.ToInt32(betaEntry["alias-marker"]) == 222,
            "Launching alias beta picks beta's entry");
        string gammaLaunch = LauncherConfig.ForLaunch(root, "basalt_config.json",
            model, "gamma", 8081, false);
        var gammaEntry = (Dictionary<string, object>)
            ((IList)LauncherConfig.Read(gammaLaunch)["models"])[0];
        Assert(!gammaEntry.ContainsKey("alias-marker") &&
            string.Equals(Convert.ToString(gammaEntry["alias"]), "gamma"),
            "A new alias gets a fresh entry instead of a copy of the first model");
        Assert(!gammaEntry.ContainsKey("idle-unload"),
            "A fresh alias does not write an engine idle-unload key");

        Assert(SetupWizardForm.EnsureConfigs(root, model, "beta") >= 1,
            "Same file under a new alias rebuilds the presets for that alias");
        Assert(EngineTuning.Load(root, model, "beta").ModelAlias == "beta",
            "Tuning loads the alias-specific preset");

        var alphaResident = EngineTuning.Load(root, model, "alpha");
        Assert(alphaResident.ModelAlias == "alpha", "Alpha tuning identity");
        alphaResident.KvResidentAuto = false;
        alphaResident.KvResidentTokens = 600000;
        alphaResident.Save(root, model, "alpha");
        var betaResident = EngineTuning.Load(root, model, "beta");
        Assert(!(betaResident.KvResidentAuto == false &&
            betaResident.KvResidentTokens == 600000),
            "A fixed KV ceiling saved for alpha does not leak into beta");
        betaResident.KvResidentAuto = false;
        betaResident.KvResidentTokens = 700000;
        betaResident.Save(root, model, "beta");
        Assert(EngineTuning.Load(root, model, "alpha").KvResidentTokens == 600000 &&
            EngineTuning.Load(root, model, "beta").KvResidentTokens == 700000,
            "Fixed KV ceilings are stored and read back per alias");
        var implicitAlias = EngineTuning.Load(root, model, null);
        Assert(!string.IsNullOrWhiteSpace(implicitAlias.ModelAlias),
            "Tuning without an explicit alias resolves the preset's default alias");
        implicitAlias.KvResidentAuto = false;
        implicitAlias.KvResidentTokens = 650000;
        implicitAlias.Save(root, model);
        Assert(EngineTuning.Load(root, model, implicitAlias.ModelAlias)
                .KvResidentTokens == 650000,
            "Saving without an explicit alias uses the resolved default alias");

        using (var picker = new ModelPickerForm(model, "beta", root))
        {
            List<string> layout = LayoutProblems(picker);
            Assert(layout.Count == 0,
                "Model picker shows aliased rows without clipping: " +
                string.Join("; ", layout.ToArray()));
        }
    }

    private static void ConfigRollbackChecks(string root)
    {
        Directory.CreateDirectory(root);
        string model = CreateModel(Path.Combine(root, "models", "qwen.basalt"),
            "qwen4exp", 262144, true, true, true);
        Assert(SetupWizardForm.EnsureConfigs(root, model, "qwen") == 7,
            "Rollback presets");
        string first = Path.Combine(root, "basalt_config.json");
        string old = File.ReadAllText(first);
        string blocked = Path.Combine(root, "basalt_config_128k.json");
        File.Delete(blocked);
        Directory.CreateDirectory(blocked);
        bool failed = false;
        try
        {
            SetupWizardForm.EnsureConfigs(root, model, "qwen");
        }
        catch
        {
            failed = true;
        }
        Assert(failed && File.ReadAllText(first) == old,
            "A failed preset write restores every file already written");
        Directory.Delete(blocked, true);
        Assert(SetupWizardForm.EnsureConfigs(root, model, "qwen") == 1,
            "The missing preset is rebuilt after the obstruction is gone");

        // Snapshot restore must be byte-for-byte and must include files that
        // were absent before the switch. Regenerating defaults here would
        // silently lose prefill/custom fields.
        for (int i = 0; i < SetupWizardForm.ContextConfigs.Length; i++)
        {
            string preset = Path.Combine(root, SetupWizardForm.ContextConfigs[i]);
            var presetDoc = LauncherConfig.Read(preset);
            LauncherConfig.Section(presetDoc, "engine")["fixture-roundtrip"] = 12288 + i;
            LauncherConfig.Write(preset, LauncherConfig.Serialize(presetDoc));
        }
        var snapshots = ControlForm.CapturePresetSnapshots(root);
        foreach (string name in SetupWizardForm.ContextConfigs)
        {
            File.WriteAllText(Path.Combine(root, name), "{\"changed\":true}");
        }
        string restoreError;
        Assert(ControlForm.RestorePresetSnapshots(snapshots, out restoreError),
            "Preset snapshots restore all seven files: " + restoreError);
        foreach (string name in SetupWizardForm.ContextConfigs)
        {
            string preset = Path.Combine(root, name);
            var restored = LauncherConfig.Read(preset);
            Assert(Convert.ToInt64(LauncherConfig.Section(restored, "engine")
                    ["fixture-roundtrip"]) == 12288 +
                Array.IndexOf(SetupWizardForm.ContextConfigs, name),
                "Snapshot restores custom preset fields without regenerating defaults");
        }

        // A later preset being unreadable must not make an earlier damaged
        // preset disappear during the prepare phase.
        string damaged = Path.Combine(root, SetupWizardForm.ContextConfigs[0]);
        string locked = Path.Combine(root, SetupWizardForm.ContextConfigs[1]);
        File.WriteAllText(damaged, "{");
        bool lockFailed = false;
        using (var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite,
                   FileShare.None))
        {
            try
            {
                SetupWizardForm.EnsureConfigs(root, model, "qwen");
            }
            catch
            {
                lockFailed = true;
            }
        }
        Assert(lockFailed && File.ReadAllText(damaged) == "{",
            "Prepare failure leaves an earlier damaged preset at its original path");
        File.Delete(damaged);
    }

    private static void AdvancedRoundTripChecks(string root)
    {
        Directory.CreateDirectory(root);
        string qwen = CreateModel(Path.Combine(root, "models", "qwen.basalt"),
            "qwen4exp", 262144, true, true, true);
        string deep = CreateModel(Path.Combine(root, "models", "deep.basalt"),
            "deepseek41", 131072, false, true, true);
        BasaltModelInfo qwenInfo = BasaltModelInspector.Inspect(qwen);
        BasaltModelInfo deepInfo = BasaltModelInspector.Inspect(deep);
        Assert(SetupWizardForm.EnsureConfigs(root, qwen, "qwen") == 7,
            "Advanced round-trip presets");

        var qwenTuning = new EngineTuning
        {
            ModelInfo = qwenInfo,
            ModelAlias = "qwen",
            Kv = "int8",
            Prefill = "auto",
            ResidentExperts = true,
            AdaptSwaps = 48,
            ResidentBudgetGib = 12,
            PleIo = "direct",
            PleInflight = 128,
            ConversationCacheMib = 1024,
            ConversationCacheDiskMib = 2048,
            DraftExperts = 64
        };
        qwenTuning.Save(root, qwen, "qwen");
        var reloadedQwen = EngineTuning.Load(root, qwen, "qwen");
        Assert(reloadedQwen.ResidentExperts && reloadedQwen.AdaptSwaps == 48 &&
            reloadedQwen.ResidentBudgetGib == 12 &&
            reloadedQwen.PleInflight == 128 &&
            reloadedQwen.ConversationCacheMib == 1024 &&
            reloadedQwen.ConversationCacheDiskMib == 2048,
            "Expert cache, PLE inflight and conversation cache round trip");
        var qwenDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        Assert(!LauncherConfig.Section(qwenDoc, "engine").ContainsKey("draft-experts"),
            "Qwen4 never receives deepseek's draft-experts flag");

        var deepTuning = new EngineTuning
        {
            ModelInfo = deepInfo,
            ModelAlias = "deep",
            Kv = "fp8",
            Prefill = "auto",
            DraftExperts = 64,
            PleIo = "ram",
            PleInflight = 128,
            ConversationCacheMib = 512,
            ConversationCacheDiskMib = 0
        };
        Assert(SetupWizardForm.EnsureConfigs(root, deep, "deep") == 7,
            "DeepSeek presets for the advanced round trip");
        deepTuning.Save(root, deep, "deep");
        var reloadedDeep = EngineTuning.Load(root, deep, "deep");
        Assert(reloadedDeep.DraftExperts == 64 && reloadedDeep.PleIo == "ram" &&
            reloadedDeep.ConversationCacheMib == 512 &&
            reloadedDeep.ConversationCacheDiskMib == 0,
            "DeepSeek draft experts, PLE RAM mode and caches round trip");
        var deepDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        Assert(!LauncherConfig.Section(deepDoc, "engine").ContainsKey("ple-inflight"),
            "DeepSeek never receives Qwen4's PLE inflight flag");
        deepTuning.ResidentExperts = false;
        deepTuning.PleIo = "direct";
        deepTuning.Save(root, deep, "deep");
        var mmapDoc = LauncherConfig.Read(Path.Combine(root, "basalt_config.json"));
        var mmapEntry = (Dictionary<string, object>)((IList)mmapDoc["models"])[0];
        var mmapEngine = LauncherConfig.Section(mmapDoc, "engine");
        Assert(!mmapEntry.ContainsKey("mmap-experts") &&
            !mmapEngine.ContainsKey("resident-experts") &&
            Equals(mmapEngine["ple-io"], "direct") &&
            !mmapEngine.ContainsKey("ple-inflight"),
            "DeepSeek drops unsupported residency and PLE RAM flags");

        // The explicit spec tier is a fixed window, not the engine's own
        // default; "follow engine" stays a separate option.
        var specSpecs = new List<int>();
        var specSuffixes = new List<int>();
        var specLabels = new List<string>();
        EngineTuningForm.BuildSpecOptions(new EngineTuning { Spec = 8, SuffixDraft = 3 },
            qwenInfo, specSpecs, specSuffixes, specLabels);
        string fixedPrefix = UiLanguage.T("固定窗口 ", "Fixed window ");
        bool hasFixed = false;
        bool hasFollow = false;
        foreach (string label in specLabels)
        {
            if (label.StartsWith(fixedPrefix, StringComparison.Ordinal)) hasFixed = true;
            if (label == UiLanguage.T("跟随引擎", "Follow engine")) hasFollow = true;
        }
        Assert(hasFixed && hasFollow,
            "Explicit spec tier is labelled fixed window beside follow-engine");
        Assert(EngineTuningForm.SpecDetail(4, 0).Contains(
                UiLanguage.T("固定验证窗口", "Fixed verify window")),
            "Explicit spec detail says the window is fixed, not the engine default");
        Assert(EngineTuningForm.SpecDetail(-1, 0).Contains(
                UiLanguage.T("不写入 spec", "Omit spec")),
            "Follow-engine detail keeps the omit-spec wording");

        // Advanced draft rows keep the user's values but say when the current
        // execution path will not use them.
        using (var specOff = new AdvancedTuningForm(qwenInfo, "", 0, 0, 32768,
                   true, 96, 0, "direct", 256, 0, 0, true, null, -1, -1, -1, 0))
        {
            Assert(!specOff.DrafterRowEnabled && !specOff.MtpRowsEnabled,
                "Spec-off disables the draft rows");
            Assert(specOff.MtpWindowValue == 32768,
                "Spec-off keeps the user's MTP window value");
            Assert(LayoutProblems(specOff).Count == 0,
                "Spec-off hints keep the advanced page unclipped: " +
                string.Join("; ", LayoutProblems(specOff).ToArray()));
        }
        using (var dflash = new AdvancedTuningForm(qwenInfo, "dflash2", 0, 0, 32768,
                   true, 96, 0, "direct", 256, 0, 0, true, null, -1, -1, -1, 8))
        {
            Assert(dflash.DrafterRowEnabled && !dflash.MtpRowsEnabled,
                "DFlash2 marks the MTP rows inactive while spec is on");
            Assert(LayoutProblems(dflash).Count == 0,
                "DFlash2 hints keep the advanced page unclipped: " +
                string.Join("; ", LayoutProblems(dflash).ToArray()));
        }
        using (var mtpOn = new AdvancedTuningForm(qwenInfo, "mtp", 0, 0, 32768,
                   true, 96, 0, "direct", 256, 0, 0, true, null, -1, -1, -1, 8))
        {
            Assert(mtpOn.DrafterRowEnabled && mtpOn.MtpRowsEnabled,
                "MTP drafter keeps the MTP rows active");
        }
    }

    private static void SettingsSafetyChecks(string root)
    {
        Directory.CreateDirectory(root);
        string a = CreateModel(Path.Combine(root, "models", "a.basalt"), "qwen4exp", 1048576, true, true, true);
        string b = CreateModel(Path.Combine(root, "models", "b.basalt"), "qwen4exp", 1048576, true, true, true);
        SetupWizardForm.EnsureConfigs(root, a, "first");
        var tuning = EngineTuning.Load(root, a, "first");
        tuning.VramReserveMib = 1777;
        tuning.RamReserveMib = 5555;
        Assert(tuning.Save(root, a, "first") == 7, "Save all context presets for A");
        var before = ControlForm.CapturePresetSnapshots(root);
        for (int pass = 0; pass < 2; pass++)
        {
            SetupWizardForm.EnsureConfigs(root, b, "second");
            Assert(EngineTuning.Load(root, a, "first").VramReserveMib == 1777,
                "Wizard reads inactive model tuning before switching");
            SetupWizardForm.EnsureConfigs(root, a, "alternate");
            Assert(EngineTuning.Load(root, a, "alternate").RamReserveMib != 5555, "Aliases stay isolated");
            SetupWizardForm.EnsureConfigs(root, a, "first");
            foreach (var snapshot in before)
                Assert(Convert.ToBase64String(snapshot.Bytes) == Convert.ToBase64String(File.ReadAllBytes(snapshot.Path)),
                    "Each model preset is restored after a round trip");
        }
        Assert(Directory.GetFiles(root, "*.previous-*").Length == 0 &&
            Directory.GetFiles(Path.Combine(root, "console-profiles"), "*.json", SearchOption.AllDirectories).Length == 21,
            "One archive per model, alias and context");
        Assert(ControlForm.SameGpuSelection(new[] { 1, 0 }, new[] { 1, 0 }) &&
            !ControlForm.SameGpuSelection(new[] { 0, 1 }, new[] { 1, 0 }), "GPU roles are ordered");

        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        string dsh = Path.Combine(root, "demo.yaml");
        string managed = "    baseURL: 'http://127.0.0.1:8081/v1'";
        string yaml = "providers:\r\n  basalt-qwen:\r\n    apiKeyEnv: BASALT_API_KEY\r\n" + managed +
            "\r\n    note: localhost:8081\r\n  other:\r\n    baseURL: http://localhost:8081/v1\r\n";
        File.WriteAllText(dsh, yaml);
        typeof(AgentPresets).GetMethod("RetargetFile", flags).Invoke(null, new object[] { dsh, 8081, 8082 });
        Assert(File.ReadAllText(dsh) == yaml.Replace(managed, managed.Replace("8081","8082")),
            "Update only the managed DSH provider URL");
        string wb = Path.Combine(root, "models.json");
        File.WriteAllText(wb, "[{\"url\":\"http://localhost:8081/v1\"}," +
            "{\"_basaltConsoleManaged\":true,\"url\":\"http://localhost:8081/v1\",\"note\":\"localhost:8081\"}]");
        typeof(AgentPresets).GetMethod("RetargetWorkBuddy", flags).Invoke(null, new object[] { wb, 8081, 8082 });
        var entries = (IList)new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(File.ReadAllText(wb));
        Assert((string)((IDictionary)entries[0])["url"] == "http://localhost:8081/v1" &&
            (string)((IDictionary)entries[1])["url"] == "http://localhost:8082/v1" &&
            (string)((IDictionary)entries[1])["note"] == "localhost:8081", "Respect unrelated WorkBuddy entries");

        // Agent configuration detection for WorkBuddy (when _basaltConsoleManaged is stripped) and DSH
        var isWbConfigured = typeof(AgentPresets).GetMethod("IsWorkBuddyConfigured", flags, null,
            new[] { typeof(string), typeof(bool).MakeByRefType() }, null);
        string wbRealLike = Path.Combine(root, "models-real.json");
        File.WriteAllText(wbRealLike,
            "[{\"id\":\"other\",\"url\":\"https://example.com\"}," +
            "{\"id\":\"Qwen4-35B-A3B\",\"url\":\"http://127.0.0.1:" + ServerEndpoint.Port + "/v1\"," +
            "\"supportsImages\":true,\"supportsReasoning\":true," +
            "\"reasoning\":{\"defaultEffort\":\"max\",\"supportedEfforts\":[\"low\",\"high\",\"max\"]}}]");
        object[] wbArgs1 = { wbRealLike, false };
        Assert((bool)isWbConfigured.Invoke(null, wbArgs1) && (bool)wbArgs1[1],
            "WorkBuddy detection recognizes configured Basalt entry even without _basaltConsoleManaged");

        string wbOldPort = Path.Combine(root, "models-old.json");
        File.WriteAllText(wbOldPort,
            "[{\"id\":\"Qwen4-35B-A3B\",\"url\":\"http://127.0.0.1:8082/v1\"," +
            "\"supportsImages\":true,\"supportsReasoning\":true," +
            "\"reasoning\":{\"defaultEffort\":\"max\",\"supportedEfforts\":[\"low\",\"high\",\"max\"]}}]");
        object[] wbArgs2 = { wbOldPort, false };
        Assert(!(bool)isWbConfigured.Invoke(null, wbArgs2) && (bool)wbArgs2[1],
            "WorkBuddy detection reports pending update when Basalt entry uses a stale port");

        var inspectDsh = typeof(AgentPresets).GetMethod("InspectDshState", flags);
        string dshOk = Path.Combine(root, "dsh-ok.yml");
        File.WriteAllText(dshOk,
            "- id: llm-pi-ai\r\n  config:\r\n    providers:\r\n      basalt-qwen:\r\n" +
            "        apiKeyEnv: BASALT_API_KEY\r\n        baseURL: http://127.0.0.1:" + ServerEndpoint.Port + "/v1\r\n" +
            "        models:\r\n        - id: Qwen4-35B-A3B\r\n          input: [ text, image ]\r\n" +
            "          reasoningEfforts:\r\n            max: max\r\n" +
            "- id: agent-default-model\r\n  config:\r\n    provider: basalt-qwen\r\n    model: Qwen4-35B-A3B\r\n");
        object[] dshArgs1 = { dshOk, false, false, false };
        inspectDsh.Invoke(null, dshArgs1);
        Assert((bool)dshArgs1[1] && (bool)dshArgs1[2] && (bool)dshArgs1[3],
            "DSH detection recognizes CRLF config with basalt-qwen as default model");

        string dshNonDefault = Path.Combine(root, "dsh-nondefault.yml");
        File.WriteAllText(dshNonDefault,
            "- id: llm-pi-ai\n  config:\n    providers:\n      basalt-qwen:\n" +
            "        apiKeyEnv: BASALT_API_KEY\n        baseURL: http://127.0.0.1:" + ServerEndpoint.Port + "/v1\n" +
            "        models:\n        - id: Qwen4-35B-A3B\n          input: [text, image]\n" +
            "          reasoningEfforts:\n            max: max\n" +
            "- id: agent-default-model\n  config:\n    provider: deepseek\n    model: deepseek-reasoner\n");
        object[] dshArgs2 = { dshNonDefault, false, false, false };
        inspectDsh.Invoke(null, dshArgs2);
        Assert((bool)dshArgs2[1] && (bool)dshArgs2[2] && !(bool)dshArgs2[3],
            "DSH detection marks ready even if default model points to another provider");

        // SettingsForm clicking Save persists settings without closing the dialog
        string realPrefs = LauncherStorage.PrefsWritePath;
        bool hadRealPrefs = File.Exists(realPrefs);
        byte[] realPrefsBackup = hadRealPrefs ? File.ReadAllBytes(realPrefs) : null;
        bool origLang = UiLanguage.English;
        int origZoom = UiZoom.Percent;
        UiThemeMode origTheme = UiTheme.Mode;
        bool origOverlay = PerformanceOverlayPreference.Enabled;
        int origOpacity = PerformanceOverlayPreference.Opacity;
        PerformanceOverlayMode origMode = PerformanceOverlayPreference.Mode;
        bool origTray = TrayHost.CloseToTray;
        bool origTrayKnown = TrayHost.ClosePreferenceKnown;
        try
        {
            Assert(UiTheme.Save(UiThemeMode.Light), "UiTheme persists Light mode");
            UiTheme.Load();
            Assert(UiTheme.Mode == UiThemeMode.Light && UiTheme.IsLight,
                "UiTheme loads Light mode cleanly");
            Assert(UiTheme.Save(UiThemeMode.Dark), "UiTheme persists Dark mode");
            UiTheme.Load();
            Assert(UiTheme.Mode == UiThemeMode.Dark && !UiTheme.IsLight,
                "UiTheme loads Dark mode cleanly");
            Assert(UiTheme.Save(UiThemeMode.System), "UiTheme persists System mode");
            UiTheme.Load();
            Assert(UiTheme.Mode == UiThemeMode.System && UiTheme.IsLight == UiTheme.ReadSystemLight(),
                "UiTheme follows Windows system setting when set to System");
            UiTheme.Save(UiThemeMode.Dark);
            UiTheme.Load();

            using (var tri = new CapsuleChoice("System", "Light", "Dark"))
            {
                tri.SetSelected(2, true);
                Assert(tri.SelectedIndex == 2, "CapsuleChoice supports 3-option selection");
                tri.SetSelected(1, true);
                Assert(tri.SelectedIndex == 1, "CapsuleChoice switches to middle option");
            }

            UiZoom.Save(90);
            using (var autoStop = new AutoStopForm(0))
            using (var settings = new SettingsForm(false, false, 90, false))
            {
                autoStop.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                autoStop.Location = new System.Drawing.Point(-3200, -3200);
                autoStop.ShowInTaskbar = false;
                settings.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                settings.Location = new System.Drawing.Point(-3200, -3200);
                settings.ShowInTaskbar = false;
                autoStop.Show();
                settings.Show();

                List<string> settingsLayout = LayoutProblems(settings);
                Assert(settingsLayout.Count == 0,
                    "SettingsForm renders all cards cleanly without overlap or clipping: " +
                    string.Join("; ", settingsLayout.ToArray()));

                float beforeAuto = autoStop.EffectiveScale;
                float beforeSettings = settings.EffectiveScale;
                var instFlags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                float uiZoomFactor = (float)typeof(ScaledForm).GetProperty("UiZoomFactor",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .GetValue(settings, null);
                Assert(Math.Abs(uiZoomFactor - UiZoom.Factor) < 0.0001f,
                    "SettingsForm uses the active UiZoom factor");

                bool savedFired = false;
                settings.SettingsSaved += delegate { savedFired = true; };
                typeof(SettingsForm).GetMethod("SetZoomChoice", instFlags).Invoke(settings, new object[] { 100 });
                typeof(SettingsForm).GetMethod("SetThemeChoice", instFlags).Invoke(settings, new object[] { UiThemeMode.Light });
                typeof(SettingsForm).GetMethod("SaveSettings", instFlags).Invoke(settings, null);
                Assert(savedFired && settings.HasSaved && !settings.IsDisposed &&
                    settings.DialogResult == System.Windows.Forms.DialogResult.None,
                    "SettingsForm stays open on Save and notifies listener");
                Assert(autoStop.EffectiveScale > beforeAuto && settings.EffectiveScale > beforeSettings,
                    "Saving zoom rescales every open ScaledForm immediately together");
                Assert(UiTheme.Mode == UiThemeMode.Light && UiTheme.IsLight &&
                    autoStop.BackColor.GetBrightness() > 0.7f && settings.BackColor.GetBrightness() > 0.7f,
                    "Saving Light theme switches all open ScaledForms to Light mode");

                typeof(SettingsForm).GetMethod("SetThemeChoice", instFlags).Invoke(settings, new object[] { UiThemeMode.Dark });
                typeof(SettingsForm).GetMethod("SaveSettings", instFlags).Invoke(settings, null);
                Assert(UiTheme.Mode == UiThemeMode.Dark && !UiTheme.IsLight &&
                    autoStop.BackColor.GetBrightness() < 0.25f && settings.BackColor.GetBrightness() < 0.25f,
                    "Saving Dark theme restores all open ScaledForms cleanly to Dark mode");

                var statusLbl = (System.Windows.Forms.Label)typeof(SettingsForm).GetField("statusLabel", instFlags).GetValue(settings);
                Assert(!string.IsNullOrWhiteSpace(statusLbl.Text),
                    "SettingsForm displays saved status confirmation");
            }
        }
        finally
        {
            if (hadRealPrefs) File.WriteAllBytes(realPrefs, realPrefsBackup);
            else if (File.Exists(realPrefs)) File.Delete(realPrefs);
            UiLanguage.English = origLang;
            UiZoom.Save(origZoom);
            UiTheme.Save(origTheme);
            UiTheme.Load();
            UiTheme.ApplyToAllOpenForms();
            PerformanceOverlayPreference.Save(origOverlay, origOpacity, origMode);
            if (origTrayKnown) TrayHost.SetClosePreference(origTray);
        }

        flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var type = typeof(ControlForm);
        using (var form = new ControlForm())
        {
            Action<string, object> set = (field, value) => type.GetField(field, flags).SetValue(form, value);
            Func<string, object> get = field => type.GetField(field, flags).GetValue(form);
            ((System.Windows.Forms.Timer)get("pollTimer")).Stop();
            string prefs = Path.Combine(root, "isolated.ini");
            File.WriteAllText(prefs, LanCredentials.ProtectedKey + "=invalid-test-key\n");
            set("prefsPath", prefs);
            set("root", root);
            set("selectedModelPath", a);
            set("selectedModelAlias", "first");
            set("selectedContext", 0);
            string warning;
            set("lanApiKey", LanCredentials.LoadFromPreferences(prefs, prefs, out warning));
            set("unreadableLanKey", !string.IsNullOrEmpty(warning));
            Assert((bool)type.GetMethod("SavePreferences", flags).Invoke(form, null) &&
                LauncherStorage.ReadValue(prefs, LanCredentials.ProtectedKey) == "invalid-test-key",
                "Saving unrelated preferences preserves an unreadable credential");
            set("running", true);
            int stops = 0, starts = 0, notices = 0;
            string lastNotice = "";
            set("lastStartupFailure", new StartupFailure { Cause = "Simulated startup failure" });
            form.ChangeSettingsAsync("context", () => set("selectedContext", 2),
                () => set("selectedContext", 0),
                delegate { stops++; return System.Threading.Tasks.Task.FromResult(true); },
                delegate(bool restoring)
                {
                    starts++;
                    Assert((int)get("selectedContext") == (restoring ? 0 : 2), "Start uses expected context");
                    Assert(LauncherStorage.ReadValue(prefs,"selected_context") == "0", "Pending context is not committed");
                    set("running", restoring);
                    return System.Threading.Tasks.Task.FromResult(restoring);
                }, message => { notices++; lastNotice = message ?? ""; }).GetAwaiter().GetResult();
            Assert(stops == 1 && starts == 2 && notices == 1 && (bool)get("running") &&
                (int)get("selectedContext") == 0 && !(bool)get("busy"), "Failed startup restores the original service once");
            Assert(lastNotice.Contains("Simulated startup failure") && !lastNotice.Contains("（Simulated startup failure）"),
                "Rollback notice does not duplicate the same cause");
            var stageActionFor = typeof(FailureDialog).GetMethod("StageActionFor",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert((string)stageActionFor.Invoke(null, new object[] { "打开模型目录失败", DiagnosticsArea.Model }) == "打开模型目录" &&
                (string)stageActionFor.Invoke(null, new object[] { "模型下载失败", DiagnosticsArea.Model }) == "下载模型",
                "FailureDialog derives accurate stage action from title");
            type.GetMethod("SetError", flags).Invoke(form, new object[] { "test" });
            Assert(((Control)get("startButton")).Text == UiLanguage.T("停止服务", "Stop service"),
                "A restored service retains its Stop action");
            type.GetMethod("SetOperationBusy", flags).Invoke(form, new object[] { true });
            Assert(!((Control)get("openWebToggle")).Enabled && !((Control)get("autoStopButton")).Enabled &&
                !((Control)get("lanShareButton")).Enabled, "Conflicting controls stay disabled during changes");
            type.GetMethod("SetOperationBusy", flags).Invoke(form, new object[] { false });
            var stateType = type.GetNestedType("ServerState", System.Reflection.BindingFlags.NonPublic);
            var ready = Activator.CreateInstance(stateType, true);
            stateType.GetField("Status").SetValue(ready, "loaded");
            var applyState = type.GetMethod("ApplyServerState", flags);
            type.GetMethod("ShowServiceRestart", flags).Invoke(form, new object[] { true });
            type.GetMethod("ShowStartupProgress", flags).Invoke(form, new object[] { 61.0, "load" });
            Assert(((Control)get("detailLabel")).Text.Contains(UiLanguage.T("正在恢复服务", "Restoring")),
                "Recovery progress is distinct from an ordinary restart");
            applyState.Invoke(form, new object[] { ready, false });
            Assert(((Control)get("footerLabel")).Text == "" && ((Control)get("startButton")).Enabled,
                "Recovery progress ends when the service is ready");
            ((Control)get("footerLabel")).Text = "saved";
            applyState.Invoke(form, new object[] { ready, true });
            Assert(((Control)get("footerLabel")).Text == "saved", "Polling preserves new notices");
            set("running", true);
            stops = starts = notices = 0;
            set("lastStartupFailure", new StartupFailure { Cause = "Simulated startup failure" });
            form.ChangeSettingsAsync("context", () => set("selectedContext", 3),
                () => set("selectedContext", 0),
                delegate { stops++; return System.Threading.Tasks.Task.FromResult(true); },
                delegate(bool restoring)
                {
                    starts++;
                    set("running", true);
                    return System.Threading.Tasks.Task.FromResult(true);
                }, delegate { notices++; }).GetAwaiter().GetResult();
            Assert(stops == 1 && starts == 1 && notices == 0 &&
                LauncherStorage.ReadValue(prefs, "selected_context") == "3",
                "Successful startup commits the new selection exactly once");
            using (var wizard = new SetupWizardForm(root, 0))
            {
                var operation = (System.Threading.Tasks.Task)type.GetMethod("ApplyWizardAsync", flags)
                    .Invoke(form, new object[] { wizard, root, true });
                operation.GetAwaiter().GetResult();
                Assert((bool)get("running"), "Missing model never stops the current service");
            }
        }
    }

    private static void WizardRestartDisplayChecks()
    {
        var type = typeof(ControlForm);
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        using (var form = new ControlForm())
        {
            ((System.Windows.Forms.Timer)type.GetField("pollTimer", flags).GetValue(form)).Stop();
            Func<string, Control> control = name => (Control)type.GetField(name, flags).GetValue(form);
            type.GetField("setupOpen", flags).SetValue(form, true);
            type.GetField("busy", flags).SetValue(form, true);
            type.GetMethod("SetStopped", flags).Invoke(form, null);
            control("footerLabel").Text = "配置完成 · 可以启动服务";
            type.GetMethod("ShowServiceRestart", flags).Invoke(form, new object[] { false });
            type.GetMethod("ShowStartupProgress", flags).Invoke(form, new object[] { 61.0, "模型加载中" });
            Assert(control("detailLabel").Text.Contains("61%") &&
                control("detailLabel").Text.Contains(UiLanguage.T("服务重启中", "Restarting")) &&
                control("startButton").Text == UiLanguage.T("重启中…", "Restarting…") &&
                !control("startButton").Enabled &&
                control("footerLabel").Text == UiLanguage.T("正在应用新配置", "Applying settings"),
                "Wizard restart synchronizes progress, button and footer while the model loads");
        }
    }

    private static void WizardTuningChecks(string root)
    {
        string path = Path.Combine(root, "models", "sample.basalt");
        CreateModel(path, "qwen4exp", 1048576, true, true, true);
        SetupWizardForm.EnsureConfigs(root, path, "sample");
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var before = ControlForm.CapturePresetSnapshots(root);
        int prompts = 0;
        Func<string, bool> discard = delegate { return ++prompts >= 2; };
        EngineTuning initial, draft;
        using (var editor = new EngineTuningForm(root, path, null, "sample"))
        {
            initial = editor.InitialValues;
            var input = (SetupInput)typeof(EngineTuningForm).GetField("vramInput", flags).GetValue(editor);
            input.Text = initial.VramReserveMib == 1536 ? "1280" : "1536";
            typeof(EngineTuningForm).GetMethod("SaveAndClose", flags).Invoke(editor, null);
            draft = editor.EditedValues;
            Assert(!initial.SameSettings(draft), "Changing reserve stages an edit");
        }
        using (var wizard = new SetupWizardForm(root, 0, path, "sample", discard))
        {
            wizard.StageTuning(root, path, "sample", initial, initial.Copy());
            Assert(!wizard.TuningChanged, "Unchanged settings do not prompt");
            wizard.StageTuning(root, path, "sample", initial, draft);
            using (var reopened = new EngineTuningForm(root, path, draft, "sample"))
            {
                Assert(reopened.InitialValues.SameSettings(draft), "Reopening retains staged values");
                wizard.StageTuning(root, path, "sample", reopened.InitialValues, initial.Copy());
                Assert(!wizard.TuningChanged, "Reverting the edit clears the prompt");
            }
            wizard.StageTuning(root, path, "sample", initial, draft);
            bool stayed = false;
            wizard.Opacity = 0;
            wizard.ShowInTaskbar = false;
            wizard.Shown += delegate
            {
                wizard.BeginInvoke(new Action(delegate
                {
                    wizard.Close();
                    stayed = wizard.Visible && wizard.DialogResult == DialogResult.None &&
                        wizard.TuningChanged && prompts == 1;
                    wizard.Close();
                }));
            };
            Assert(wizard.ShowDialog() == DialogResult.Cancel && stayed && prompts == 2,
                "Close asks once per attempt, supports staying and discarding");
        }
        using (var wizard = new SetupWizardForm(root, 0, path, "sample", discard))
        {
            wizard.StageTuning(root, path, "sample", initial, draft);
            wizard.Opacity = 0;
            wizard.ShowInTaskbar = false;
            wizard.Shown += delegate
            {
                wizard.BeginInvoke(new Action(delegate
                {
                    typeof(SetupWizardForm).GetMethod("FinishSetup", flags).Invoke(wizard, null);
                    if (wizard.DialogResult == DialogResult.None) wizard.Close();
                }));
            };
            Assert(wizard.ShowDialog() == DialogResult.OK && wizard.TuningChanged && prompts == 2,
                "Save configuration skips discard confirmation");
            foreach (var item in before)
                Assert(Convert.ToBase64String(item.Bytes) == Convert.ToBase64String(File.ReadAllBytes(item.Path)),
                    "No preset writes before restart consent or on discard");
            wizard.ApplyConfiguration();
            Assert(EngineTuning.Load(root, path, "sample").VramReserveMib == draft.VramReserveMib,
                "Approved settings persist");
        }
    }

    private static void WizardCacheChecks(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        Directory.CreateDirectory(Path.Combine(root, "serve"));
        File.WriteAllText(Path.Combine(root, "serve", "server.py"), "# test");
        Directory.CreateDirectory(Path.Combine(root, ".venv", "Scripts"));
        string python = Path.Combine(root, ".venv", "Scripts", "python.exe");
        foreach (string name in new[] { "bin\\basalt.exe", "requirements.txt", ".venv\\pyvenv.cfg" })
            File.WriteAllText(Path.Combine(root, name), "");
        File.WriteAllText(python, "");
        var type = typeof(SetupWizardForm);
        var flags = System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
        var status = new RuntimeEnvironmentStatus {
            PythonCompatible = true, CudaReady = true, EngineReady = true, PythonVersion = "3.12"
        };
        Action cache = () => type.GetMethod("StoreRuntimeStatusCache", flags)
            .Invoke(null, new object[] { root, status });
        cache();
        WizardTuningChecks(root);
        WizardRestartDisplayChecks();
        using (var form = new SetupWizardForm(root, 0))
        {
            var save = (Control)type.GetField("finishButton", flags).GetValue(form);
            var library = (Control)type.GetField("downloadButton", flags).GetValue(form);
            var label = (Control)type.GetField("venvStatus", flags).GetValue(form);
            Action<bool> refresh = force => type.GetMethod("RefreshEnvironment", flags)
                .Invoke(form, new object[] { force });
            Assert(save.Enabled && library.Enabled, "Fresh successful cache enables both actions");
            type.GetField("runtimeStatusCacheUtc", flags).SetValue(null, DateTime.UtcNow.AddMinutes(-6));
            refresh(false);
            Assert(!save.Enabled && library.Enabled && label.Text.Contains("3.12"), "Expired result is display only");
            cache();
            File.Delete(python);
            refresh(false);
            Assert(!save.Enabled && !library.Enabled && !label.Text.Contains("3.12"), "Missing Python overrides cache");
            File.WriteAllText(python, "");
            refresh(false);
            Assert(!save.Enabled && library.Enabled, "Restored Python requires a new probe");
            cache();
            refresh(true);
            refresh(false);
            Assert(!save.Enabled && library.Enabled, "Forced check discards old success");
            cache();
            type.GetField("installPaused", flags).SetValue(form, true);
            refresh(false);
            Assert(!save.Enabled && !library.Enabled, "Paused installation blocks actions");
            type.GetMethod("CompleteCancel", flags).Invoke(form, null);
            Assert(!save.Enabled && library.Enabled, "Cancelling pause restores only eligible actions");
            cache();
            File.Delete(Path.Combine(root, "requirements.txt"));
            refresh(false);
            Assert(!save.Enabled && library.Enabled && !label.Text.Contains("3.12"),
                "Missing requirements invalidates cached verification but keeps local deployment");
            cache();
            File.Delete(Path.Combine(root, "bin", "basalt.exe"));
            refresh(false);
            Assert(!save.Enabled && !library.Enabled && !label.Text.Contains("3.12"), "Missing engine overrides cache");
        }
    }

    private static void ModelCatalogChecks()
    {
        Assert(ModelCatalog.All.Length >= 12, "official catalog includes every published model");
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in ModelCatalog.Entries)
        {
            var copy = entry.Snapshot();
            string commit = new string('a', 40);
            var last = new Dictionary<string, object> { { "id", commit }, { "date", "2026-12-07T22:08:16Z" } };
            var file = new Dictionary<string, object> {
                { "path", "README.md" }, { "size", entry.Length },
                { "lfs", new Dictionary<string, object> { { "oid", entry.Digest } } },
                { "lastCommit", last }
            };
            Assert(!ModelCatalog.ApplyFile(copy, file, entry.Revision, false), "Ignore README");
            file["path"] = entry.FileName;
            Assert(ModelCatalog.ApplyFile(copy, file, entry.Revision, false) &&
                copy.UpdatedAt == "2026-12-07" && copy.NotesUrl.EndsWith("/commit/" + commit),
                "Exact file commit and UTC date for " + entry.Key);
            last.Remove("date");
            Assert(!ModelCatalog.ApplyFile(copy, file, entry.Revision, false),
                "Incomplete metadata must trigger fallback");
            Assert(!string.IsNullOrWhiteSpace(entry.Key) &&
                !string.IsNullOrWhiteSpace(entry.DisplayName) &&
                !string.IsNullOrWhiteSpace(entry.FileName) &&
                !string.IsNullOrWhiteSpace(entry.Repository) &&
                entry.Length > 0 &&
                !string.IsNullOrWhiteSpace(entry.Revision) &&
                !string.IsNullOrWhiteSpace(entry.Digest),
                "catalog entry " + entry.Key + " has complete metadata");
            Assert(keys.Add(entry.Key), "catalog key unique: " + entry.Key);
            Assert(files.Add(entry.FileName), "catalog file unique: " + entry.FileName);
        }
        var sample = ModelCatalog.All[0].Snapshot();
        string folder = Path.Combine(Path.GetTempPath(), "basalt-digest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string local = sample.FullPath(folder);
        string cache = Path.Combine(LauncherStorage.FallbackDirectory,
            "sha256-" + RuntimeEnvironment.HashText(local) + ".txt");
        try
        {
            File.WriteAllBytes(local, new byte[] { 1, 2, 3 });
            sample.Length = 3;
            sample.Digest = RuntimeEnvironment.Hash(local);
            Assert(!ModelCatalog.LocalDiffers(sample, folder), "Matching local digest");
            sample.Digest = new string('a', 64);
            Assert(ModelCatalog.LocalDiffers(sample, folder), "Same size with different remote digest");
            sample.Digest = RuntimeEnvironment.Hash(local);
            File.WriteAllBytes(local, new byte[] { 3, 2, 1 });
            File.SetLastWriteTimeUtc(local, DateTime.UtcNow.AddMinutes(-10));
            Assert(ModelCatalog.LocalDiffers(sample, folder), "Recheck modified local files");
        }
        finally
        {
            File.Delete(cache);
            File.Delete(local);
            Directory.Delete(folder);
        }
        var gemma26 = ModelCatalog.Find("gemma-4-26b-a4b");
        Assert(gemma26 != null &&
            gemma26.FileName == "Gemma-4-26B-A4B-it-NVFP4-F8.basalt" &&
            gemma26.Length == 18425226881L,
            "Gemma 4 26B A4B catalog entry");
        var qwen38 = ModelCatalog.Find("qwen3.8-27b");
        Assert(qwen38 != null &&
            qwen38.FileName == "Qwen3.8-27B-QUASAR-NVFP4.basalt" &&
            qwen38.Length == 21149505930L,
            "Qwen3.8 27B catalog entry");
        var deepseek = ModelCatalog.Find("deepseek-v4.1-flash");
        Assert(deepseek != null &&
            deepseek.Repository == "jesdga/DeepSeek-V4.1-Flash-1017-Basalt" &&
            deepseek.FileName == "DeepSeek-V4.1-Flash-1017-UD-IQ1_M.basalt",
            "DeepSeek V4.1 Flash catalog entry");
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

    private static void ContextLimitChecks(string root)
    {
        Directory.CreateDirectory(root);
        var expected = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
        {
            { "gemma-4-12b", 262144 },
            { "gemma-4-26b-a4b", 262144 },
            { "gemma-4-31b", 262144 },
            { "inkling-2-mini", 1048576 },
            { "qwen3.6-35b-a3b", 262144 },
            { "qwen4-35b-a3b", 1048576 },
            { "qwen4-35b-a3b-mxfp8", 1048576 },
            { "qwen3.8-27b", 262144 },
            { "qwen3.8-flash-next", 262144 },
            { "deepseek-v4.1-flash", 1048576 },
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
        int catalogCount = 0;
        foreach (var entry in ModelCatalog.Entries)
        {
            catalogCount++;
            long limit;
            Assert(expected.TryGetValue(entry.Key, out limit),
                "Every catalog entry has a verified context limit: " + entry.Key);
            Assert(entry.ContextLimit == limit,
                "Catalog context limit for " + entry.Key + " is " + entry.ContextLimit +
                ", expected " + limit);
            Assert(entry.Snapshot().ContextLimit == limit,
                "Snapshot keeps the verified context limit: " + entry.Key);
        }
        Assert(catalogCount == 19 && expected.Count == 19,
            "Catalog covers all 19 packages; actual " + catalogCount);
        Assert(ModelCatalog.FormatContext(262144) == "256K" &&
            ModelCatalog.FormatContext(1048576) == "1M" &&
            ModelCatalog.FormatContext(200000) == "200K",
            "Catalog context labels stay compact and do not round up");
        Assert(ModelLibraryRow.ContextNote("MoE · 1M context", 0) == "MoE" &&
            ModelLibraryRow.ContextNote("MoE · 1M context · text", 0) == "MoE · text" &&
            ModelLibraryRow.ContextNote("MoE · 1M context", 262144) == "最大上下文 256K · MoE",
            "Legacy context notes are removed when the local limit is unknown or smaller");
        foreach (ModelCatalogEntry entry in ModelCatalog.Entries)
        {
            Assert(ModelLibraryRow.ContextNote(entry.FitNote, 0)
                    .IndexOf(" context", StringComparison.OrdinalIgnoreCase) < 0,
                "No catalog entry keeps a legacy numeric context claim when the local limit is unknown");
        }
        bool wasEnglish = UiLanguage.English;
        try
        {
            UiLanguage.English = true;
            Assert(ModelLibraryRow.ContextNote("MoE · 1M context", 1048576) ==
                "Max context 1M · MoE",
                "Model library note is localized in English");
        }
        finally
        {
            UiLanguage.English = wasEnglish;
        }

        // The verified value is bound to the exact package file, not to a
        // repository revision. A README-only commit keeps it; a different LFS
        // digest or length must clear it.
        var revisionSample = ModelCatalog.Find("qwen3.8-27b").Snapshot();
        long originalLimit = revisionSample.ContextLimit;
        var file = new Dictionary<string, object> {
            { "path", revisionSample.FileName }, { "size", revisionSample.Length },
            { "lfs", new Dictionary<string, object> { { "oid", revisionSample.Digest } } },
            { "lastCommit", new Dictionary<string, object> {
                { "id", new string('a', 40) }, { "date", "2026-12-07T22:08:16Z" } } }
        };
        Assert(ModelCatalog.ApplyFile(revisionSample, file, revisionSample.Revision, false) &&
            revisionSample.ContextLimit == originalLimit,
            "Same revision keeps the verified context limit");
        var revisionOnly = revisionSample.Snapshot();
        Assert(ModelCatalog.ApplyFile(revisionOnly, file, new string('b', 40), false) &&
            revisionOnly.ContextLimit == originalLimit,
            "A metadata-only commit keeps the limit when digest and length match");
        var replacement = revisionSample.Snapshot();
        var replacementFile = new Dictionary<string, object> {
            { "path", replacement.FileName }, { "size", replacement.Length + 1 },
            { "lfs", new Dictionary<string, object> { { "oid", new string('c', 64) } } },
            { "lastCommit", new Dictionary<string, object> {
                { "id", new string('d', 40) }, { "date", "2026-12-08T22:08:16Z" } } }
        };
        Assert(ModelCatalog.ApplyFile(replacement, replacementFile, new string('d', 40), false) &&
            replacement.ContextLimit == 0,
            "A changed package digest or length drops the old context limit");

        string m256 = CreateModel(Path.Combine(root, "models", "m256.basalt"),
            "qwen4exp", 262144, true, true, true);
        string m1m = CreateModel(Path.Combine(root, "models", "m1m.basalt"),
            "qwen4exp", 1048576, true, true, true);
        string m200 = CreateModel(Path.Combine(root, "models", "m200.basalt"),
            "qwen4exp", 200000, true, true, true);
        string m100 = CreateModel(Path.Combine(root, "models", "m100.basalt"),
            "qwen4exp", 100000, true, true, true);
        BasaltModelInfo info256 = ContextPresets.Inspect(m256);
        BasaltModelInfo info1m = ContextPresets.Inspect(m1m);
        BasaltModelInfo info200 = ContextPresets.Inspect(m200);
        BasaltModelInfo info100 = ContextPresets.Inspect(m100);
        Assert(info256.Valid && info256.ContextLength == 262144 &&
            info1m.Valid && info1m.ContextLength == 1048576,
            "Inspector reads the declared context limits");
        Assert(string.Join(",", ContextPresets.Indexes(info256)) == "0,1,2",
            "256K model exposes only 128K, 192K and 256K");
        Assert(ContextPresets.Correct(info256, 4) == 2 &&
            ContextPresets.Correct(info256, 6) == 2 &&
            ContextPresets.Correct(info256, -1) == 2,
            "512K/1M/out-of-range preferences clamp to 256K");
        Assert(ContextPresets.EffectiveTokens(info256, 4) == 262144 &&
            ContextPresets.EffectiveTokens(info256, 2) == 262144,
            "512K and 256K are the same engine value on a 256K model");
        Assert(ContextPresets.Indexes(info1m).Length == 7 &&
            ContextPresets.Correct(info1m, 4) == 4,
            "1M model keeps all seven presets and the 512K choice");
        Assert(string.Join(",", ContextPresets.Indexes(info200)) == "0,1" &&
            ContextPresets.Correct(info200, 4) == 1 &&
            ContextPresets.FooterText(info200).Contains("200K"),
            "200K model exposes only 128K and 192K without rounding up");
        Assert(ContextPresets.Indexes(info100).Length == 0 &&
            ContextPresets.Correct(info100, 4) == SetupWizardForm.DefaultContextIndex &&
            ContextPresets.ChipText(info100, 4, 0) == "100K" &&
            ContextPresets.FooterText(info100).Contains("低于最低预设"),
            "100K model shows the real limit, disables tiers and never fakes 128K");
        Assert(ContextPresets.ChipText(info256, 4, 524288) == "256K" &&
            ContextPresets.ChipText(info200, 4, 200000) == "192K",
            "A running service never makes a stale chip claim a larger tier");

        string m64 = CreateModel(Path.Combine(root, "models", "m64.basalt"),
            "qwen4exp", 65536, true, true, true);
        BasaltModelInfo info64 = ContextPresets.Inspect(m64);
        Assert(ContextPresets.ChipText(info64, 4, 32768) == "32K" &&
            ContextPresets.ChipText(info64, 4, 0) == "64K",
            "A small model shows the actual running value before its declared ceiling");

        // A legal JSON field larger than the old 64 KiB prefix must not hide
        // the architecture or context declaration.
        string late = CreateModel(Path.Combine(root, "models", "late.basalt"),
            "qwen4exp", 262144, true, true, true, null, false, 70000);
        BasaltModelInfo lateInfo = ContextPresets.Inspect(late);
        Assert(lateInfo.Valid && lateInfo.ContextLength == 262144 &&
            !lateInfo.MetadataTruncated && ContextPresets.Correct(lateInfo, 6) == 2,
            "Late metadata is read past the old 64 KiB prefix and clamps to 256K");

        // The context key starts at 65,528 bytes, so its numeric value crosses
        // the old 64 KiB read boundary. The old reader saw the key but not the
        // value; the extended reader must return the declaration.
        string boundary = CreateModel(Path.Combine(root, "models", "boundary.basalt"),
            "qwen4exp", 262144, true, true, true, null, false, 63420);
        BasaltModelInfo boundaryInfo = ContextPresets.Inspect(boundary);
        Assert(boundaryInfo.Valid && boundaryInfo.ContextLength == 262144 &&
            !boundaryInfo.MetadataTruncated,
            "A context value crossing the old 64 KiB boundary is read completely");

        // Split the six-digit limit after each possible digit, including
        // the case where only its closing delimiter is in the next block.
        const int mib = 1024 * 1024;
        string split = Path.Combine(root, "models", "split.basalt");
        for (int digits = 1; digits <= 6; digits++)
        {
            CreateContextAt(split, mib - digits, 262144);
            var splitInfo = ContextPresets.Inspect(split);
            Assert(splitInfo.Valid && splitInfo.ContextLength == 262144 &&
                !splitInfo.MetadataTruncated && ContextPresets.Indexes(splitInfo).Length == 3,
                "Complete a split integer after digit " + digits);
        }

        string capPath = Path.Combine(root, "models", "cap.basalt");
        CreateContextAt(capPath, 16 * mib - 3, 262144);
        var capInfo = ContextPresets.Inspect(capPath);
        Assert(capInfo.Valid && capInfo.MetadataTruncated && capInfo.ContextLength == 0 &&
            ContextPresets.ChipText(capInfo, 6, 0) == "1M?" &&
            ContextPresets.ChipText(capInfo, 6, 262144) == "256K",
            "A partial number at the scan cap cannot become a 262-token limit");

        // Beyond the scan cap, zero is explicitly unverified rather than a
        // claim that the pack has no limit.
        string truncated = CreateModel(Path.Combine(root, "models", "truncated.basalt"),
            "qwen4exp", 262144, true, true, true, null, false, 17 * 1024 * 1024);
        BasaltModelInfo truncatedInfo = ContextPresets.Inspect(truncated);
        Assert(truncatedInfo.Valid && truncatedInfo.ContextLength == 0 &&
            truncatedInfo.MetadataTruncated &&
            (ContextPresets.FooterText(truncatedInfo).Contains("无法验证") ||
             ContextPresets.FooterText(truncatedInfo).Contains("unverified")),
            "Truncated metadata is reported as unverified, not as no limit");

        // A temporary sharing lock must not poison the cache after release.
        string lockedPath = CreateModel(Path.Combine(root, "models", "locked.basalt"),
            "qwen4exp", 262144, true, true, true);
        using (var exclusive = new FileStream(lockedPath, FileMode.Open,
            FileAccess.Read, FileShare.None))
        {
            BasaltModelInfo lockedInfo = ContextPresets.Inspect(lockedPath);
            Assert(lockedInfo == null || !lockedInfo.Valid,
                "A locked model is not reported as a valid inspection");
        }
        BasaltModelInfo unlockedInfo = ContextPresets.Inspect(lockedPath);
        Assert(unlockedInfo.Valid && unlockedInfo.ContextLength == 262144,
            "Releasing the lock re-inspects instead of returning the failed result");

        string replacedPath = CreateModel(Path.Combine(root, "models", "replaced.basalt"),
            "qwen4exp", 262144, true, true, true);
        Assert(ContextPresets.Inspect(replacedPath).ContextLength == 262144,
            "Initial replacement fixture is 256K");
        CreateModel(replacedPath, "qwen4exp", 1048576, true, true, true);
        Assert(ContextPresets.Inspect(replacedPath).ContextLength == 1048576,
            "Replacing the model file invalidates the cached context");

        string sameStamp = Path.Combine(root, "models", "same-stamp.basalt");
        CreateContextAt(sameStamp, mib + 300, 786432);
        DateTime originalWrite = File.GetLastWriteTimeUtc(sameStamp);
        var cached = ContextPresets.Inspect(sameStamp);
        Assert(cached.ContextLength == 786432 &&
            object.ReferenceEquals(cached, ContextPresets.Inspect(sameStamp)),
            "Unchanged model reuses its inspection");
        using (var stream = File.OpenWrite(sameStamp))
        {
            stream.Position = cached.MetaOffset + mib + 300;
            byte[] updated = Encoding.ASCII.GetBytes("262144");
            stream.Write(updated, 0, updated.Length);
        }
        File.SetLastWriteTimeUtc(sameStamp, originalWrite);
        var refreshed = ContextPresets.Inspect(sameStamp);
        Assert(refreshed.ContextLength == 262144 && ContextPresets.Correct(refreshed, 5) == 2,
            "A late edit with preserved file length and timestamps invalidates the cache");

        // DeepSeek Harness must receive the actual/corrected window, not 512K.
        string dsh128 = AgentPresets.BuildDshProviderBlock("", "http://127.0.0.1:8081/v1",
            "Gemma-4-12B-it-F8", 131072);
        string dsh256 = AgentPresets.BuildDshProviderBlock("", "http://127.0.0.1:8081/v1",
            "Gemma-4-12B-it-F8", 262144);
        string dsh1m = AgentPresets.BuildDshProviderBlock("", "http://127.0.0.1:8081/v1",
            "Qwen4-35B-A3B-NVFP4", 1048576);
        Assert(dsh128.Contains("contextWindow: 131072") &&
            dsh256.Contains("contextWindow: 262144") &&
            dsh1m.Contains("contextWindow: 1048576") &&
            !dsh128.Contains("contextWindow: 524288"),
            "DSH provider uses Gemma 128K/256K and Qwen4 1M");
        string existingDsh = "providers:\n" + dsh128;
        string movedDsh = AgentPresets.PatchDshProvider(existingDsh,
            "http://127.0.0.1:8081/v1", "Gemma-4-12B-it-F8", 262144);
        Assert(Regex.Matches(movedDsh, "contextWindow:").Count == 1 &&
            movedDsh.Contains("contextWindow: 262144"),
            "Changing tiers replaces the existing DSH context window once");

        string unknown = CreateModel(Path.Combine(root, "models", "unknown.basalt"),
            "unknownarch", 0, false, false, false);
        BasaltModelInfo unknownInfo = ContextPresets.Inspect(unknown);
        Assert(unknownInfo.Valid && unknownInfo.ContextLength == 0 &&
            ContextPresets.Indexes(unknownInfo).Length == 7 &&
            ContextPresets.FooterText(unknownInfo).Contains("上限未知"),
            "Unknown limit keeps seven tiers and says the limit is unknown");
        string corrupt = Path.Combine(root, "models", "corrupt.basalt");
        File.WriteAllText(corrupt, "not a model");
        BasaltModelInfo corruptInfo = ContextPresets.Inspect(corrupt);
        Assert((corruptInfo == null || !corruptInfo.Valid) &&
            ContextPresets.Indexes(corruptInfo).Length == 7,
            "Corrupt file never hides the compatibility path");

        // The launch document, the runtime clamp and the GPU preflight all use
        // the same effective token count.
        string launchRoot = Path.Combine(root, "launch");
        Directory.CreateDirectory(launchRoot);
        Assert(SetupWizardForm.EnsureConfigs(launchRoot, m256, "m256") == 7,
            "Generate all presets for the 256K model");
        var launch256 = LauncherConfig.DocumentForLaunch(launchRoot,
            SetupWizardForm.ContextConfigs[2], m256, "m256", 8081);
        var entry256 = (Dictionary<string, object>)((IList)launch256["models"])[0];
        Assert(Convert.ToInt64(entry256["max-context"]) == 262144,
            "Launch uses 262144 for the 256K model");
        Assert(SetupWizardForm.EnsureConfigs(launchRoot, m1m, "m1m") == 7,
            "Regenerate presets for the 1M model");
        var launch1m = LauncherConfig.DocumentForLaunch(launchRoot,
            SetupWizardForm.ContextConfigs[6], m1m, "m1m", 8081);
        var entry1m = (Dictionary<string, object>)((IList)launch1m["models"])[0];
        Assert(Convert.ToInt64(entry1m["max-context"]) == 1048576,
            "Launch uses 1048576 for the 1M model");
        Assert(SetupWizardForm.EnsureConfigs(launchRoot, late, "late") == 7,
            "Generate presets for the late-metadata model");
        var launchLate = LauncherConfig.DocumentForLaunch(launchRoot,
            SetupWizardForm.ContextConfigs[6], late, "late", 8081);
        var entryLate = (Dictionary<string, object>)((IList)launchLate["models"])[0];
        Assert(Convert.ToInt64(entryLate["max-context"]) == 262144,
            "A late 256K declaration still clamps a 1M launch to 262144");

        CreateContextAt(split, mib - 3, 262144);
        SetupWizardForm.EnsureConfigs(launchRoot, split, "split");
        var splitLaunch = LauncherConfig.DocumentForLaunch(launchRoot,
            SetupWizardForm.ContextConfigs[6], split, "split", 8081);
        var splitEntry = (Dictionary<string, object>)((IList)splitLaunch["models"])[0];
        Assert(Convert.ToInt64(splitEntry["max-context"]) == 262144,
            "A split 256K declaration clamps the 1M launch to 262144");

        var flags = System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance;
        var controlType = typeof(ControlForm);
        using (var form = new ControlForm())
        {
            ((System.Windows.Forms.Timer)controlType.GetField("pollTimer", flags).GetValue(form)).Stop();
            string prefs = Path.Combine(root, "control-prefs.ini");
            controlType.GetField("prefsPath", flags).SetValue(form, prefs);
            controlType.GetField("root", flags).SetValue(form, launchRoot);
            controlType.GetField("selectedModelPath", flags).SetValue(form, m256);
            controlType.GetField("selectedModelAlias", flags).SetValue(form, "m256");
            controlType.GetField("selectedContext", flags).SetValue(form, 4);
            controlType.GetField("running", flags).SetValue(form, false);
            controlType.GetField("busy", flags).SetValue(form, false);
            controlType.GetMethod("UpdateContextSelection", flags).Invoke(form, null);
            var chip = (Control)controlType.GetField("contextChip", flags).GetValue(form);
            Assert(chip.Text == "256K" && (int)controlType.GetField("selectedContext", flags).GetValue(form) == 2,
                "Home chip shows 256K and stores the corrected slot");
            var items = form.BuildContextItems(info256);
            Assert(items.Count == 3 && items[0].Index == 0 && items[2].Index == 2,
                "Home popup receives the real three menu options");

            // Selecting the same effective value only repairs the slot; it must
            // not stop or restart the running service.
            controlType.GetField("selectedContext", flags).SetValue(form, 4);
            controlType.GetField("running", flags).SetValue(form, true);
            var task = (System.Threading.Tasks.Task)controlType.GetMethod(
                "OnContextClickedAsync", flags).Invoke(form, new object[] { 2 });
            task.GetAwaiter().GetResult();
            Assert((bool)controlType.GetField("running", flags).GetValue(form) &&
                (int)controlType.GetField("selectedContext", flags).GetValue(form) == 2,
                "Same effective context does not restart the service");
        }

        string switchRoot = Path.Combine(root, "switch");
        Directory.CreateDirectory(switchRoot);
        Assert(SetupWizardForm.EnsureConfigs(switchRoot, m1m, "m1m") == 7,
            "Prepare the 1M starting model");
        using (var form = new ControlForm())
        {
            ((System.Windows.Forms.Timer)controlType.GetField("pollTimer", flags).GetValue(form)).Stop();
            string prefs = Path.Combine(switchRoot, "switch-prefs.ini");
            controlType.GetField("prefsPath", flags).SetValue(form, prefs);
            controlType.GetField("root", flags).SetValue(form, switchRoot);
            controlType.GetField("selectedModelPath", flags).SetValue(form, m1m);
            controlType.GetField("selectedModelAlias", flags).SetValue(form, "m1m");
            controlType.GetField("selectedContext", flags).SetValue(form, 4);
            controlType.GetField("running", flags).SetValue(form, false);
            controlType.GetField("busy", flags).SetValue(form, false);
            var snapshots = ControlForm.CapturePresetSnapshots(switchRoot);
            var switchTask = (System.Threading.Tasks.Task)controlType.GetMethod(
                "SwitchModelAsync", flags).Invoke(form, new object[] { m256, "m256" });
            switchTask.GetAwaiter().GetResult();
            Assert(Equals(controlType.GetField("selectedModelPath", flags).GetValue(form), m256) &&
                (int)controlType.GetField("selectedContext", flags).GetValue(form) == 2 &&
                LauncherStorage.ReadValue(prefs, "selected_context") == "2",
                "Stopped switch to 256K keeps 256K without starting the service");
            var restoreTask = (System.Threading.Tasks.Task)controlType.GetMethod(
                "RestorePreviousModelAsync", flags).Invoke(form,
                    new object[] { m1m, "m1m", false, 4, snapshots });
            restoreTask.GetAwaiter().GetResult();
            Assert(Equals(controlType.GetField("selectedModelPath", flags).GetValue(form), m1m) &&
                (int)controlType.GetField("selectedContext", flags).GetValue(form) == 4 &&
                LauncherStorage.ReadValue(prefs, "selected_context") == "4",
                "Failed switch restore brings back model, context and preference");
        }

        string wizardRoot = Path.Combine(root, "wizard");
        Directory.CreateDirectory(Path.Combine(wizardRoot, "bin"));
        Directory.CreateDirectory(Path.Combine(wizardRoot, "serve"));
        File.WriteAllText(Path.Combine(wizardRoot, "serve", "server.py"), "# test");
        Directory.CreateDirectory(Path.Combine(wizardRoot, ".venv", "Scripts"));
        foreach (string name in new[] { "bin\\basalt.exe", "requirements.txt", ".venv\\pyvenv.cfg" })
            File.WriteAllText(Path.Combine(wizardRoot, name), "");
        File.WriteAllText(Path.Combine(wizardRoot, ".venv", "Scripts", "python.exe"), "");
        string wizardModel = CreateModel(Path.Combine(wizardRoot, "models", "wizard.basalt"),
            "qwen4exp", 262144, true, true, true);
        using (var wizard = new SetupWizardForm(wizardRoot, 4, wizardModel, "wiz", null))
        {
            var wizardType = typeof(SetupWizardForm);
            wizardType.GetField("selectedModel", flags).SetValue(wizard,
                new SetupModelEntry(wizardModel, "wiz", new FileInfo(wizardModel).Length));
            var finishButton = (Control)wizardType.GetField("finishButton", flags).GetValue(wizard);
            finishButton.Enabled = true;
            wizardType.GetMethod("FinishSetup", flags).Invoke(wizard, null);
            Assert(wizard.SelectedContextIndex == 2,
                "Wizard finish corrects 512K to 256K for a 256K model");
        }

        // Menu rows are scaled as one block. Last row and footer always stay
        // inside the popup at 100%, 150% and 200%.
        var menuItems = new List<ContextSelectorItem>();
        for (int i = 0; i < 7; i++)
        {
            menuItems.Add(new ContextSelectorItem(i,
                SetupWizardForm.ContextLabels[i], SetupWizardForm.ContextTokens[i]));
        }
        foreach (float scale in new[] { 1f, 1.5f, 2f })
        {
            using (var popup = new ContextSelectorPopup(menuItems, 4, 524288,
                "模型上限 1M", scale, null))
            {
                int expectedHeight = (int)Math.Round((6 + 46 * 7 + 30) * scale);
                Assert(popup.ClientSize.Height == expectedHeight &&
                    popup.ActiveIndex == 4 &&
                    popup.FooterText.Contains("1M"),
                    "Popup keeps height, current row and footer at " + scale + "x");
                Assert(popup.RowBounds(6).Bottom <= popup.ClientSize.Height &&
                    popup.RowBounds(0).Top >= 0 &&
                    popup.RowBounds(6).Right <= popup.ClientSize.Width,
                    "Popup rows stay inside the client area at " + scale + "x");
                var hit = (int)typeof(ContextSelectorPopup).GetMethod(
                    "HitTest", flags).Invoke(popup, new object[] {
                        new Point(popup.RowBounds(1).Left + 20,
                            popup.RowBounds(1).Top + popup.RowBounds(1).Height / 2) });
                Assert(hit == 1, "Mouse hit test returns the row under the pointer");
            }
        }
        using (var fitted = new ContextSelectorPopup(menuItems, 4, 524288,
            "模型上限 1M", 2f, null, 400))
        {
            Assert(fitted.ClientSize.Height <= 400 &&
                fitted.RowBounds(6).Bottom <= fitted.ClientSize.Height &&
                fitted.RowBounds(0).Top >= 0,
                "A short work area shrinks the popup instead of clipping rows");
        }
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
            && !engine.ContainsKey("spec") && !engine.ContainsKey("suffix-draft")
            && Equals(engine["ple-io"], "direct"), "Qwen engine profile follows engine drafter defaults");

        var defaults = EngineTuning.CreateDefaults(root);
        Assert(defaults.Kv == "int8" && defaults.KvResidentAuto && defaults.KvResidentTokens == -1,
            "Reset defaults keep adaptive KV resident");
        int largest = 0;
        foreach (var card in GpuInfo.Read()) largest = Math.Max(largest, (int)Math.Round(card.MemoryTotalMib));
        int expectedReserve = largest > 0 && largest <= 20480 ? 512 : 1024;
        Assert(defaults.VramReserveMib == expectedReserve && defaults.RamReserveMib == 2048 &&
            defaults.Prefill == "auto" && defaults.Spec == -1 && defaults.SuffixDraft == 0 &&
            defaults.MaxRunning == 1 && defaults.PrefillCpuSharePercent == 60,
            "Reset defaults match the recommended tuning");

        string flashNext = CreateModel(Path.Combine(root, "models", "qwen-flash-next.basalt"),
            "qwen4exp", 262144, true, true, true);
        var flashInfo = BasaltModelInspector.Inspect(flashNext);
        Assert(BasaltModelInspector.DefaultKv(flashInfo) == "fp16" &&
            BasaltModelInspector.DefaultVramReserve(flashInfo) == 700,
            "Flash-Next keeps fp16 KV and its 700 MiB reserve");

        string launch = LauncherConfig.ForLaunch(root, "basalt_config_1m.json", qwen, "qwen", 8081, false);
        var launched = LauncherConfig.Read(launch);
        var launchedEntry = (Dictionary<string, object>)((IList)launched["models"])[0];
        var launchedServer = LauncherConfig.Section(launched, "server");
        Assert(Convert.ToInt64(launchedEntry["max-context"]) == 262144, "Launch clamps stale context");
        Assert(Convert.ToInt32(launchedServer["port"]) == 8081 &&
            Convert.ToBoolean(launchedServer["open"]) == false &&
            Equals(launchedServer["host"], "127.0.0.1"),
            "Launch forces local 8081 without opening a second browser tab");

        string lanLaunch = LauncherConfig.ForLaunch(root, "basalt_config_1m.json", qwen, "qwen", 8081, true);
        var lanServer = LauncherConfig.Section(LauncherConfig.Read(lanLaunch), "server");
        Assert(Equals(lanServer["host"], "0.0.0.0") &&
            Convert.ToInt32(lanServer["port"]) == 8081,
            "LAN launch binds 0.0.0.0 on 8081");

        string deep = CreateModel(Path.Combine(root, "models", "deep.basalt"),
            "deepseek41", 131072, false, true, false);
        string deepLaunch = LauncherConfig.ForLaunch(root, "basalt_config_1m.json", deep, "deep", 8081, false);
        var deepDoc = LauncherConfig.Read(deepLaunch);
        var deepEntry = (Dictionary<string, object>)((IList)deepDoc["models"])[0];
        var deepEngine = LauncherConfig.Section(deepDoc, "engine");
        Assert(Equals(deepEntry["kv"], "fp8"), "DeepSeek gets fp8, not int8");
        Assert(Equals(deepEntry["vision"], "off"), "Text-only model disables vision");
        Assert(Convert.ToInt64(deepEntry["max-context"]) == 131072, "DeepSeek context clamped");
        Assert(!deepEngine.ContainsKey("kv-resident") && !deepEngine.ContainsKey("spec") &&
            !deepEngine.ContainsKey("prefill") && !deepEngine.ContainsKey("prefill-cpu-share"),
            "DeepSeek refuses prefill and draft flags; only supported keys remain");
        Assert(Equals(deepEngine["ple-io"], "direct"), "DeepSeek keeps its n-gram table mode");
        Assert(BasaltModelInspector.SupportsExpertCache(BasaltModelInspector.Inspect(deep)) &&
            !BasaltModelInspector.SupportsExpertResidency(BasaltModelInspector.Inspect(deep)),
            "DeepSeek has expert-cache quantity but not resident/mmap controls");

        string qwen36 = CreateModel(Path.Combine(root, "models", "qwen36-resident.basalt"),
            "qwen35moe", 131072, true, true, false);
        var qwen36Info = BasaltModelInspector.Inspect(qwen36);
        Assert(BasaltModelInspector.SupportsKvResident(qwen36Info) &&
            BasaltModelInspector.CanUseKvResident(qwen36Info, "fp16") &&
            BasaltModelInspector.CanUseKvResident(qwen36Info, "int8") &&
            !BasaltModelInspector.CanUseKvResident(qwen36Info, "k8v5"),
            "Qwen3.6 keeps fp16/int8 resident but refuses packed k8v5");

        string inkling = CreateModel(Path.Combine(root, "models", "inkling-resident.basalt"),
            "inkling2", 131072, false, true, true);
        Assert(BasaltModelInspector.SupportsExpertCache(BasaltModelInspector.Inspect(inkling)),
            "Inkling exposes the shared expert cache");

        string ernie = CreateModel(Path.Combine(root, "models", "ernie-reserve.basalt"),
            "ernie55", 262144, false, true, true);
        Assert(BasaltModelInspector.DefaultRamReserve(BasaltModelInspector.Inspect(ernie)) == 24576,
            "ERNIE reserves 24 GiB of host RAM");
        string ernieLaunch = LauncherConfig.ForLaunch(root, "basalt_config_1m.json", ernie,
            "ernie", 8081, false);
        var ernieDoc = LauncherConfig.Read(ernieLaunch);
        var ernieEntry = (Dictionary<string, object>)((IList)ernieDoc["models"])[0];
        Assert(Convert.ToInt32(ernieEntry["ram-reserve-mib"]) == 24576,
            "ERNIE launch carries the 24 GiB host-RAM reserve");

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
        string cappedLaunch = LauncherConfig.ForLaunch(root, "basalt_config_1m.json", qwen, "qwen", 8081, false);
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
        Assert(Convert.ToInt64(packedEngine["kv-resident"]) == 65536,
            "Qwen4 streams packed nvfp4 KV from pinned RAM (resident kept)");
        var q4ResidentInfo = new BasaltModelInfo { Valid = true, Architecture = "qwen4exp" };
        Assert(BasaltModelInspector.CanUseKvResident(q4ResidentInfo, "nvfp4") &&
            BasaltModelInspector.CanUseKvResident(q4ResidentInfo, "q4_0") &&
            BasaltModelInspector.CanUseKvResident(q4ResidentInfo, "k8v4") &&
            BasaltModelInspector.CanUseKvResident(q4ResidentInfo, "k8v5") &&
            BasaltModelInspector.CanUseKvResident(q4ResidentInfo, "fp16") &&
            BasaltModelInspector.CanUseKvResident(q4ResidentInfo, "int8"),
            "Qwen4 can stream every KV layout from pinned RAM");
        Assert(GpuMemory.RecommendKvResidentTokens("nvfp4", q4ResidentInfo) > 0 &&
            GpuMemory.RecommendKvResidentTokens("q4_0", q4ResidentInfo) > 0 &&
            GpuMemory.RecommendKvResidentTokens("k8v4", q4ResidentInfo) > 0 &&
            GpuMemory.RecommendKvResidentTokens("nvfp4") == 0,
            "Packed KV gets a resident suggestion on Qwen4 only");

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
        int q35ExpectedResident = Math.Min(
            GpuMemory.RecommendKvResidentTokens("int8"), 131072);
        Assert(Equals(q35entry["kv"], "int8") &&
            Convert.ToInt64(q35engine["kv-resident"]) == q35ExpectedResident,
            "Qwen35 int8 keeps resident KV, capped at the preset context");
        string q35Launch = LauncherConfig.ForLaunch(q35root, "basalt_config.json",
            q35, "q35", 8081, false);
        var q35LaunchDoc = LauncherConfig.Read(q35Launch);
        Assert(Convert.ToInt64(LauncherConfig.Section(q35LaunchDoc, "engine")["kv-resident"]) ==
            q35ExpectedResident,
            "Qwen35 int8 residency survives a single-card launch");
        var q35OneM = LauncherConfig.Read(Path.Combine(q35root, "basalt_config_1m.json"));
        LauncherConfig.Section(q35OneM, "engine")["kv-resident"] = 32768;
        LauncherConfig.Write(Path.Combine(q35root, "basalt_config_1m.json"),
            LauncherConfig.Serialize(q35OneM));
        string q35PeerLaunch = LauncherConfig.ForLaunch(q35root, "basalt_config_1m.json",
            q35, "q35", 8081, false, new[] { 0, 1 });
        var q35PeerDoc = LauncherConfig.Read(q35PeerLaunch);
        Assert(!LauncherConfig.Section(q35PeerDoc, "engine").ContainsKey("kv-resident"),
            "Qwen35 peer mode drops a residency shorter than the full context");
        string q35SinglePartial = LauncherConfig.ForLaunch(q35root, "basalt_config_1m.json",
            q35, "q35", 8081, false);
        Assert(Convert.ToInt64(LauncherConfig.Section(
                LauncherConfig.Read(q35SinglePartial), "engine")["kv-resident"]) == 32768,
            "Qwen35 single-card keeps a partial residency");

        // nvfp4/k8v5 are one-card formats on Qwen3.8-27B: a peer launch falls
        // back to the dialect default while the saved preset keeps the choice.
        var q35Info = BasaltModelInspector.Inspect(q35);
        Assert(!BasaltModelInspector.SupportsKvOnSecondCard(q35Info, "nvfp4") &&
            !BasaltModelInspector.SupportsKvOnSecondCard(q35Info, "k8v5") &&
            BasaltModelInspector.SupportsKvOnSecondCard(q35Info, "int8") &&
            BasaltModelInspector.SupportsKvOnSecondCard(q35Info, "fp16") &&
            BasaltModelInspector.SupportsKvOnSecondCard(q4ResidentInfo, "nvfp4") &&
            BasaltModelInspector.SupportsKvOnSecondCard(q4ResidentInfo, "k8v5"),
            "One-card KV capability follows the architecture");
        Assert(!BasaltModelInspector.CanUseKvResident(q35Info, "nvfp4") &&
            !BasaltModelInspector.CanUseKvResident(q35Info, "k8v5"),
            "Qwen3.8-27B keeps the packed-KV resident restriction");
        string q35PackedPreset = Path.Combine(q35root, "basalt_config_1m.json");
        var q35PackedDoc = LauncherConfig.Read(q35PackedPreset);
        ((Dictionary<string, object>)((IList)q35PackedDoc["models"])[0])["kv"] = "nvfp4";
        LauncherConfig.Write(q35PackedPreset, LauncherConfig.Serialize(q35PackedDoc));
        string q35PackedPeer = LauncherConfig.ForLaunch(q35root, "basalt_config_1m.json",
            q35, "q35", 8081, false, new[] { 0, 1 });
        var q35PackedPeerDoc = LauncherConfig.Read(q35PackedPeer);
        var q35PackedPeerEntry = (Dictionary<string, object>)((IList)q35PackedPeerDoc["models"])[0];
        Assert(Equals(q35PackedPeerEntry["kv"], "fp16") &&
            Equals(q35PackedPeerEntry["gpu-mode"], "peer") &&
            Equals(q35PackedPeerEntry["gpu"], "0,1"),
            "Qwen35 peer launch falls back from one-card nvfp4 to fp16");
        Assert(!LauncherConfig.Section(q35PackedPeerDoc, "engine").ContainsKey("kv-resident"),
            "The fp16 fallback peer launch still drops a partial residency");
        string q35PackedSingle = LauncherConfig.ForLaunch(q35root, "basalt_config_1m.json",
            q35, "q35", 8081, false);
        Assert(Equals(((Dictionary<string, object>)((IList)LauncherConfig.Read(q35PackedSingle)["models"])[0])["kv"],
            "nvfp4"),
            "Qwen35 single-card launch keeps the saved nvfp4");
        Assert(Equals(((Dictionary<string, object>)((IList)LauncherConfig.Read(q35PackedPreset)["models"])[0])["kv"],
            "nvfp4"),
            "The saved preset keeps the user's precision for single-card use");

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

    private static void YarnChecks(string root)
    {
        string engine = Path.Combine(root, "bin", "basalt.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(engine));
        File.Copy(typeof(RuntimeChecks).Assembly.Location, engine);
        string[] architectures = { "qwen35", "qwen35moe", "qwen4exp" };
        string[] names = { "Qwen3.8-27B QUASAR NVFP4", "Qwen3.6-35B-A3B NVFP4",
            "Qwen3.8-Flash-Next Uncensored NVFP4" };
        int[] blocks = { 64, 40, 48 };
        decimal[] factors = { 1.5m, 2m, 3m, 4m };
        var appendFlags = typeof(ControlForm).GetMethod("AppendPlanFlags",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static,
            null, new[] { typeof(StringBuilder), typeof(Dictionary<string, object>) }, null);
        string model = null;
        for (int family = 0; family < architectures.Length; family++)
        {
            model = CreateModel(Path.Combine(root, "models", "renamed" + family + ".basalt"),
                architectures[family], 262144, true, family != 0, true,
                packName: names[family], blocks: blocks[family]);
            var info = ContextPresets.Inspect(model);
            Assert(ContextPresets.SupportsYarn(info) && ContextPresets.Correct(info, 4) == 2,
                "Eligible model keeps native limit without consent");
            SetupWizardForm.EnsureConfigs(root, model, "test");
            for (int i = 3; i < 7; i++)
            {
                string preset = SetupWizardForm.ContextConfigs[i];
                string original = File.ReadAllText(Path.Combine(root, preset));
                var doc = LauncherConfig.DocumentForLaunch(root, preset, model, "test",
                    8081, false, new[] { 0 }, true);
                var row = (IDictionary)((IList)doc["models"])[0];
                long tokens = SetupWizardForm.ContextTokens[i];
                Assert(Convert.ToInt64(row["max-context"]) == tokens &&
                    (string)row["rope-scaling"] == "yarn" &&
                    Convert.ToDecimal(row["rope-scale"]) == factors[i-3] &&
                    ((string)row["conversation-cache-dir"]).EndsWith("yarn-" + tokens),
                    "Scaled launch context and separate conversation cache");
                var args = new StringBuilder();
                appendFlags.Invoke(null, new object[] { args, doc });
                string plan = args.ToString().Replace("\"", "");
                Assert(plan.Contains("--rope-scaling yarn") && plan.Contains("--max-context " + tokens) &&
                    plan.Contains("--rope-scale " + factors[i-3].ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    "GPU plan agrees with the scaled launch");
                string path = LauncherConfig.ForLaunch(root, preset, model, "test", 8081, false, null, true);
                Assert(Convert.ToInt64(((IDictionary)((IList)LauncherConfig.Read(path)["models"])[0])["max-context"]) == tokens,
                    "Serialized launch uses the extended tier");
                LauncherConfig.ForLaunch(root, preset, model, "test", 8081);
                Assert(!File.ReadAllText(path).Contains("rope-scal") &&
                    Convert.ToInt64(((IDictionary)((IList)LauncherConfig.Read(path)["models"])[0])["max-context"]) == 262144 &&
                    File.ReadAllText(Path.Combine(root, preset)) == original,
                    "Native launch clears scaling without editing presets");
            }
        }
        foreach (var other in new[] {
            new BasaltModelInfo { Valid=true, Name=names[2], Architecture="qwen4exp", BlockCount=40, ContextLength=262144 },
            new BasaltModelInfo { Valid=true, Name=names[2], Architecture="qwen4exp", BlockCount=48, ContextLength=1048576 },
            new BasaltModelInfo { Valid=true, Name=names[0], Architecture="gemma4", BlockCount=64, ContextLength=262144 },
            new BasaltModelInfo { Valid=true, Name="Unknown", Architecture="qwen35", BlockCount=64, ContextLength=262144 }
        }) Assert(!ContextPresets.SupportsYarn(other), "Do not infer YaRN from name or architecture alone");

        string nativePreset = SetupWizardForm.ContextConfigs[2];
        string nativePath = Path.Combine(root, nativePreset);
        var stale = LauncherConfig.Read(nativePath);
        LauncherConfig.Section(stale, "engine")["rope_scaling"] = "yarn";
        LauncherConfig.Section(stale, "engine")["yarn-orig-ctx"] = 131072;
        ((IDictionary)((IList)stale["models"])[0])["rope-scale"] = 4;
        string manual = LauncherConfig.Serialize(stale);
        LauncherConfig.Write(nativePath, manual);
        string cleaned = LauncherConfig.Serialize(LauncherConfig.DocumentForLaunch(
            root, nativePreset, model, "test", 8081));
        Assert(!cleaned.Contains("rope_scaling") && !cleaned.Contains("rope-scale") &&
            !cleaned.Contains("yarn-orig-ctx") && File.ReadAllText(nativePath) == manual,
            "Native launch ignores stale scaling in both sections and preserves the original preset");

        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var type = typeof(ControlForm);
        using (var form = new ControlForm())
        {
            Action<string, object> set = (field, value) => type.GetField(field, flags).SetValue(form, value);
            Func<string, object> get = field => type.GetField(field, flags).GetValue(form);
            ((System.Windows.Forms.Timer)get("pollTimer")).Stop();
            string prefs = Path.Combine(root, "yarn.ini");
            set("prefsPath", prefs);
            set("root", root);
            set("selectedModelPath", model);
            set("selectedModelAlias", "test");
            set("running", false);
            set("selectedContext", 2);
            var info = ContextPresets.Inspect(model);
            var items = form.BuildContextItems(info);
            Assert(items.Count == 7 && items[2].Label == "256K" && items[3].Label.Contains("YaRN 1.5") &&
                items[6].Label.Contains("YaRN 4"), "Native and extended rows are distinct");
            var key = type.GetMethod("YarnKey", flags).Invoke(form, new object[] { info, 4 });
            var apply = type.GetMethod("ApplyContextChoiceAsync", flags);
            ((System.Threading.Tasks.Task)apply.Invoke(form, new object[] { 4, key })).GetAwaiter().GetResult();
            Assert(((ContextChip)get("contextChip")).Text == "512K" && ((ContextChip)get("contextChip")).Yarn &&
                LauncherStorage.ReadValue(prefs, "yarn_selection") == (string)key &&
                (int)type.GetMethod("ContextIndexFor", flags).Invoke(form, new object[] { 524288L }) == 4,
                "Saved tier, home chip and running context agree");
            int attempts = 0;
            set("running", true);
            set("lastStartupFailure", new StartupFailure { Cause = "Simulated startup failure" });
            form.ChangeSettingsAsync("context",
                () => { set("selectedContext", 2); set("yarnSelection", ""); },
                () => { set("selectedContext", 4); set("yarnSelection", key); },
                () => System.Threading.Tasks.Task.FromResult(true),
                restoring => {
                    attempts++;
                    Assert((long)type.GetMethod("SelectedTokens", flags).Invoke(form, new object[] { info })
                        == (restoring ? 524288L : 262144L), "Rollback uses the approved YaRN window");
                    set("running", restoring);
                    return System.Threading.Tasks.Task.FromResult(restoring);
                }, message => { }).GetAwaiter().GetResult();
            Assert(attempts == 2 && (bool)get("running") &&
                LauncherStorage.ReadValue(prefs, "yarn_selection") == (string)key,
                "Failed restart preserves the previous YaRN selection");
            set("running", false);
            set("selectedModelAlias", "another");
            Assert((int)type.GetMethod("CorrectSelectedContext", flags).Invoke(form, new object[] { info }) == 2,
                "Another alias cannot inherit expansion");
            set("selectedModelAlias", "test");
            ((System.Threading.Tasks.Task)apply.Invoke(form, new object[] { 2, "" })).GetAwaiter().GetResult();
            Assert(!((ContextChip)get("contextChip")).Yarn && ((ContextChip)get("contextChip")).Text == "256K" &&
                LauncherStorage.ReadValue(prefs, "yarn_selection") == "", "Returning to native clears consent");
            File.WriteAllText(engine + ".legacy", "");
            File.SetLastWriteTimeUtc(engine, File.GetLastWriteTimeUtc(engine).AddSeconds(3));
            Assert(form.BuildContextItems(info).Count == 3, "Legacy engine hides expansion");
            bool refused = false;
            try { LauncherConfig.DocumentForLaunch(root, SetupWizardForm.ContextConfigs[4], model,
                "test", 8081, false, null, true); }
            catch (InvalidDataException) { refused = true; }
            Assert(refused, "Legacy engine cannot receive an expanded launch");
        }
    }

    private static void CreateContextAt(string path, int offset, long context)
    {
        const string prefix = "{\"padding\":\"\",\"gguf_kv\":{\"general.architecture\":\"qwen4exp\",\"qwen4exp.context_length\":";
        CreateModel(path, "qwen4exp", context, true, true, true, null, false,
            offset - prefix.Length - 2048);
    }

    private static string CreateModel(string path, string architecture, long context,
        bool vision, bool experts, bool drafter, string expertFormat = null,
        bool dmtp = false, int prefixPadding = 0, string packName = null, int blocks = 0)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string meta = "{\"padding\":\"" +
            new string(' ', 2048 + Math.Max(0, prefixPadding)) +
            "\",\"gguf_kv\":{\"general.architecture\":\"" + architecture +
            "\",\"" + architecture + ".context_length\":" + context + "},\"padding2\":\"" +
            new string(' ', 2048) + "\"";
        if (packName != null)
        {
            meta += ",\"name\":\"" + packName + "\",\"" + architecture + ".block_count\":" + blocks;
        }
        else if (string.Equals(architecture, "qwen4exp", StringComparison.OrdinalIgnoreCase))
        {
            // Qwen4 / Flash-Next keep KV on every fourth block: 40 blocks,
            // 10 full-attention (QSA) layers with KV.
            meta += ",\"qwen4exp.block_count\":40,\"qwen4exp.full_attention_interval\":4";
        }
        if (!string.IsNullOrWhiteSpace(expertFormat))
        {
            meta += ",\"checkpoint\":{\"experts\":{\"format\":\"" + expertFormat + "\"}}";
        }
        meta += "}";
        byte[] metaBytes = Encoding.UTF8.GetBytes(meta);
        var sections = new List<string> { "meta", "gguf", "tokenizer/tokenizer.json" };
        if (vision) sections.Add("vision/mmproj");
        if (experts) sections.Add("experts");
        if (drafter)
        {
            sections.Add("mtp/dense");
            sections.Add("dflash2");
        }
        if (dmtp) sections.Add("dmtp");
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

    private static void AutoTuningChecks(string root)
    {
        Directory.CreateDirectory(root);
        var flags = System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance;

        Func<string, double, int, string, bool, bool, bool, bool, int, long, string, BasaltModelInfo> makeModel =
            (name, sizeGib, ctx, arch, experts, drafter, mtp, dflash2, kvLayers, lenOverride, expFmt) =>
            new BasaltModelInfo
            {
                Valid = true,
                Name = name,
                Path = Path.Combine(root, name + ".basalt"),
                Architecture = arch,
                ContextLength = ctx,
                HasExperts = experts,
                HasDrafter = drafter,
                HasMtp = mtp,
                HasDflash2 = dflash2,
                DrafterBlockCount = drafter ? 8 : 0,
                BlockCount = 40,
                KvAttentionLayers = kvLayers,
                ExpertFormat = expFmt,
                Length = lenOverride > 0 ? lenOverride : (long)(sizeGib * 1073741824.0)
            };

        var models = new[]
        {
            makeModel("Gemma-4-12B-it-F8", 13.4, 262144, "gemma4", false, true, false, false, 8, 0, ""),
            makeModel("Gemma-4-26B-A4B-it-NVFP4-F8", 17.2, 262144, "gemma4", true, true, false, false, 5, 0, ""),
            makeModel("Gemma-4-31B-it-NVFP4-F8", 24.3, 262144, "gemma4", false, true, false, false, 10, 0, ""),
            makeModel("Qwen4-35B-A3B-NVFP4", 32.0, 1048576, "qwen4exp", true, true, true, true, 10, 0, "nvfp4"),
            makeModel("Qwen4-35B-A3B-MXFP8", 57.6, 1048576, "qwen4exp", true, true, true, true, 10, 0, "mxfp8"),
            makeModel("Qwen4-35B-A3B-Uncensored-NVFP4", 41.8, 1048576, "qwen4exp", true, true, true, true, 10, 0, "nvfp4"),
            makeModel("Qwen4-35B-A3B-STQ-2.500bpw-8GB", 24.7, 1048576, "qwen4exp", true, true, true, true, 10, 0, "stq"),
            makeModel("Qwen3.8-FN-NVFP4-DQ6_K", 122.6, 262144, "qwen4exp", true, true, true, false, 12, 0, "nvfp4"),
            makeModel("Qwen3.6-35B-A3B-NVFP4", 21.1, 262144, "qwen35moe", true, true, true, false, 10, 0, "nvfp4"),
            makeModel("Qwen3.8-27B-QUASAR-NVFP4", 19.7, 262144, "qwen35", false, true, true, true, 16, 0, ""),
            makeModel("DeepSeek-V4.1-Flash-1017-UD-IQ1_M", 242.1, 1048576, "deepseek41", true, true, false, false, 40, 0, ""),
            makeModel("ERNIE-5.5-Flash-Preview-MXFP4", 155.3, 1048576, "ernie55", true, true, false, false, 6, 0, "")
        };

        models[9].HasVision = true;
        models[9].BlockCount = 64;
        models[4].ExpertBytes = 33218887680L;
        models[4].GgufBytes = 25144217600L;
        models[4].HasHc8 = true;
        Assert(GpuInfo.SelectionLimit(models[4]) == 2 && BasaltModelInspector.SupportsPeerMode(models[4]),
            "Full Q8 MXFP8 pack offers peer mode while expert-only splices remain restricted");
        Func<string, int, int, int, GpuReading> gpu = (name, mib, powerLimit, index) => new GpuReading
        {
            Index = index,
            Uuid = "GPU-00000000-0000-0000-0000-" + index.ToString("D12"),
            Name = name,
            MemoryTotalMib = mib,
            PowerLimit = powerLimit,
            ComputeCapability = 12.0
        };

        var gpuConfigs = new[]
        {
            new[] { gpu("NVIDIA GeForce RTX 5060", 8151, 145, 0) },
            new[] { gpu("NVIDIA GeForce RTX 5060 Ti", 8151, 180, 0) },
            new[] { gpu("NVIDIA GeForce RTX 5060 Ti", 16303, 180, 0) },
            new[] { gpu("NVIDIA GeForce RTX 5070", 12227, 250, 0) },
            new[] { gpu("NVIDIA GeForce RTX 5070 Ti", 16303, 300, 0) },
            new[] { gpu("NVIDIA GeForce RTX 5080", 16303, 360, 0) },
            new[] { gpu("NVIDIA GeForce RTX 5090 D", 24455, 575, 0) },
            new[] { gpu("NVIDIA GeForce RTX 5090", 32607, 575, 0) },
            new[] { gpu("NVIDIA GeForce RTX 5080 Laptop GPU", 16303, 150, 0) },
            new[] { gpu("NVIDIA GeForce RTX 5090 Laptop GPU", 24455, 175, 0) },
            new[] { gpu("NVIDIA RTX PRO 6000 Blackwell Workstation Edition", 98304, 600, 0) },
            new[]
            {
                gpu("NVIDIA GeForce RTX 5070 Ti", 16303, 300, 0),
                gpu("NVIDIA GeForce RTX 5060 Ti", 16303, 180, 1)
            }
        };

        double[] ramTiersMib = { 16384, 24576, 32768, 48900, 65536, 131072, 262144 };
        AutoTuningProfile[] profiles =
        {
            AutoTuningProfile.Quality,
            AutoTuningProfile.Balanced,
            AutoTuningProfile.Speed
        };

        int totalCases = 0;
        foreach (BasaltModelInfo info in models)
        {
            var baseline = new EngineTuning
            {
                ModelInfo = info,
                ModelAlias = info.Name,
                Kv = BasaltModelInspector.DefaultKv(info) ?? "int8",
                MaxRunningLimit = BasaltModelInspector.MaxRunning(info),
                DefaultSpecValue = BasaltModelInspector.DefaultSpec(info),
                DefaultSuffixValue = BasaltModelInspector.DefaultSuffix(info),
                DefaultVramReserveMib = 512,
                MinKvResidentTokens = BasaltModelInspector.MinKvResident(info),
                SupportsPrefillCpuShare = BasaltModelInspector.SupportsPrefillCpuShare(info),
                SupportsDrafterChoice = BasaltModelInspector.SupportsDrafterChoice(info),
                SupportsDraftExperts = BasaltModelInspector.SupportsDraftExperts(info),
                DefaultDraftExperts = BasaltModelInspector.DefaultDraftExperts(info),
                SupportsMtpMaxT = BasaltModelInspector.SupportsMtpMaxT(info),
                SupportsMtpWindow = BasaltModelInspector.SupportsMtpWindow(info),
                SupportsExpertCache = BasaltModelInspector.SupportsExpertResidency(info),
                SupportsPleIo = BasaltModelInspector.SupportsPleIo(info),
                SupportsPleInflight = BasaltModelInspector.SupportsPleInflight(info),
                SupportsConversationCache = true
            };

            using (var form = new EngineTuningForm(root, null, baseline, info.Name))
            {
                var statusField = (Label)typeof(EngineTuningForm).GetField("statusLabel", flags).GetValue(form);
                var getStateMethod = typeof(Control).GetMethod("GetState", flags);
                bool statusStateVisible = statusField != null && getStateMethod != null &&
                    (bool)getStateMethod.Invoke(statusField, new object[] { 2 });
                Assert(statusField != null && statusStateVisible &&
                    statusField.Width > 200 && statusField.Height >= 24,
                    "EngineTuningForm statusLabel must be visible and properly sized");
                var applyPlanMethod = typeof(EngineTuningForm).GetMethod("ApplyPlanToCopy", flags);
                var applyControlsMethod = typeof(EngineTuningForm).GetMethod("ApplyTuningToControls", flags);
                var readValuesMethod = typeof(EngineTuningForm).GetMethod("ReadValues", flags);

                foreach (GpuReading[] cards in gpuConfigs)
                {
                    foreach (double ramMib in ramTiersMib)
                    {
                        foreach (AutoTuningProfile profile in profiles)
                        {
                            totalCases++;
                            AutoTuningPlan plan = AutoTuning.Recommend(baseline, cards, ramMib, profile);
                            Assert(plan.CanApply, "Matrix plan applicable: " + info.Name + " / " + profile);
                            Assert(Array.IndexOf(BasaltModelInspector.SupportedKvValues(info), plan.Kv) >= 0,
                                "Legal KV for " + info.Name + ": " + plan.Kv);
                            if (!BasaltModelInspector.CanUseKvResident(info, plan.Kv))
                            {
                                Assert(plan.KvResidentTokens == 0,
                                    "I-2 invariant: incompatible KV disables resident tokens on " + info.Name);
                            }
                            if (info.Name.Contains("IQ1_M"))
                            {
                                Assert(!string.Equals(plan.Kv, "nvfp4", StringComparison.OrdinalIgnoreCase) &&
                                    !string.Equals(plan.Kv, "q4_0", StringComparison.OrdinalIgnoreCase),
                                    "I-3 invariant: IQ1_M never uses 4-bit KV");
                            }
                            if (info.Architecture == "ernie55")
                            {
                                Assert(plan.RamReserveMib >= 24576,
                                    "ERNIE 5.5 retains >=24 GiB RAM reserve across profiles");
                            }
                            if (baseline.SupportsExpertCache && !plan.ResidentExperts)
                            {
                                Assert(plan.Spec == 0 && plan.SuffixDraft == 0,
                                    "I-4 invariant: mmap mode disables speculative decoding");
                            }
                            if (cards.Length >= 2 && GpuInfo.SelectionLimit(info) >= 2)
                            {
                                Assert(BasaltModelInspector.SupportsKvOnSecondCard(info, plan.Kv),
                                    "Peer-pair KV compatibility on " + info.Name);
                            }

                            var copy = (EngineTuning)applyPlanMethod.Invoke(form, new object[] { baseline, plan });
                            applyControlsMethod.Invoke(form, new object[] { copy, plan.KvResidentTokens });
                            var roundTrip = (EngineTuning)readValuesMethod.Invoke(form,
                                new object[] { copy.VramReserveMib, copy.RamReserveMib, copy.MaxRunning, copy.PrefillCpuSharePercent });
                            Assert(string.Equals(roundTrip.Kv, copy.Kv, StringComparison.OrdinalIgnoreCase),
                                "Form retains Kv on " + info.Name);
                            Assert(roundTrip.Spec == copy.Spec && roundTrip.SuffixDraft == copy.SuffixDraft,
                                "Form retains Spec/Suffix (" + copy.Spec + "/" + copy.SuffixDraft + ") on " + info.Name + " / " + profile);
                            Assert(roundTrip.KvResidentAuto == copy.KvResidentAuto &&
                                roundTrip.KvResidentTokens == copy.KvResidentTokens,
                                "Form retains KvResident on " + info.Name);
                            Assert(string.Equals(roundTrip.Prefill, copy.Prefill, StringComparison.OrdinalIgnoreCase),
                                "Form retains Prefill on " + info.Name);
                            Assert(string.Equals(roundTrip.Drafter ?? "", copy.Drafter ?? "",
                                    StringComparison.OrdinalIgnoreCase) &&
                                roundTrip.DraftExperts == copy.DraftExperts &&
                                roundTrip.MtpMaxT == copy.MtpMaxT &&
                                roundTrip.MtpWindow == copy.MtpWindow &&
                                roundTrip.PoolWorkers == copy.PoolWorkers &&
                                roundTrip.ConversationCacheMib == copy.ConversationCacheMib &&
                                roundTrip.ConversationCacheDiskMib == copy.ConversationCacheDiskMib,
                                "Form retains automatic advanced settings on " + info.Name +
                                " / " + profile);
                        }
                    }
                }
            }
        }
        Assert(totalCases == 3024, "Covered all 3024 synthetic matrix cases");

        // Targeted regression assertions
        BasaltModelInfo qwen4Info = models[3];
        BasaltModelInfo stq8Info = models[6];
        BasaltModelInfo qwen38Info = models[9];
        var q4Base = new EngineTuning
        {
            ModelInfo = qwen4Info,
            ModelAlias = "qwen4",
            Kv = "int8",
            MaxRunningLimit = 64,
            DefaultSpecValue = 8,
            DefaultSuffixValue = 3,
            SupportsPrefillCpuShare = true,
            SupportsDrafterChoice = true,
            SupportsMtpMaxT = true,
            SupportsMtpWindow = true,
            SupportsExpertCache = true,
            SupportsPleIo = true,
            SupportsPleInflight = true,
            SupportsConversationCache = true
        };

        var ablated = q4Base.Copy();
        ablated.ModelInfo = makeModel("Qwen4-35B-A3B", 32, 1048576, "qwen4exp", true, true, true, true, 10, 0, "nvfp4");
        ablated.ModelInfo.ExpertBytes = 18119557120L;
        ablated.ModelInfo.GgufBytes = 12060602368L;
        var uncensored = q4Base.Copy();
        uncensored.ModelInfo = models[5];
        uncensored.ModelInfo.ExpertBytes = 18119557120L;
        uncensored.ModelInfo.GgufBytes = 22841176064L;
        Assert(AutoTuning.Recommend(ablated, gpuConfigs[4], 65536, AutoTuningProfile.Balanced, null, 56320).PleIo == "ram" &&
            AutoTuning.Recommend(uncensored, gpuConfigs[4], 65536, AutoTuningProfile.Balanced, null, 56320).PleIo == "ram" &&
            AutoTuning.Recommend(uncensored, gpuConfigs[4], 49152, AutoTuningProfile.Balanced, null, 45056).PleIo == "direct",
            "PLE locking follows free RAM: 64GB pins even the larger table, 48GB keeps it on direct reads");
        foreach (string denseFormat in new[] { "DQ6_K", "DQ8" })
        {
            var flash = q4Base.Copy();
            flash.TuningContext = 262144;
            flash.ModelInfo = makeModel("Qwen3.8-FN-Uncensored-NVFP4-" + denseFormat, 123, 262144,
                "qwen4exp", true, true, true, false, 12, 0, "nvfp4");
            flash.ModelInfo.ExpertBytes = 67948118016L;
            flash.ModelInfo.GgufBytes = denseFormat == "DQ8" ? 60381535232L : 59696258048L;
            var fast = AutoTuning.Recommend(flash, gpuConfigs[7], 65536, AutoTuningProfile.Speed, null, 49152);
            var mid = AutoTuning.Recommend(flash, gpuConfigs[7], 65536, AutoTuningProfile.Balanced, null, 49152);
            var high = AutoTuning.Recommend(flash, gpuConfigs[7], 65536, AutoTuningProfile.Quality, null, 49152);
            Assert(fast.ResidentExperts && fast.ResidentBudgetGib == 0 &&
                fast.Spec >= mid.Spec && mid.Spec >= high.Spec &&
                fast.Kv == "nvfp4" && mid.Kv == "int8" && high.Kv == "fp16",
                "Use automatic partial expert residency and distinct speed tiers for " + denseFormat);
            Assert(mid.VramReserveMib == (denseFormat == "DQ8" ? 1152 : 1280) &&
                mid.RamReserveMib == 4608 && mid.MaxRunning == 1,
                "Flash-Next accounts for the larger Q8 dense projections before sizing KV");
            var smallPair = AutoTuning.Recommend(flash, gpuConfigs[11], 131072, AutoTuningProfile.Balanced, new[] { 0, 1 }, -1);
            Assert(smallPair.Severity == AutoTuningSeverity.Error && smallPair.Spec == 0,
                "Flash-Next must fit its base weights on the main card");
            var low = AutoTuning.Recommend(flash, gpuConfigs[6], 32768, AutoTuningProfile.Quality, null, 8192);
            var lowFull = AutoTuning.Recommend(flash, gpuConfigs[6], 32768, AutoTuningProfile.Quality);
            Assert(low.ResidentExperts && low.Spec == lowFull.Spec && low.PleIo == lowFull.PleIo &&
                low.Kv == lowFull.Kv && low.KvResidentTokens == lowFull.KvResidentTokens &&
                low.MaxRunning == lowFull.MaxRunning,
                "Flash-Next plan follows installed RAM instead of live free memory");
        }

        // 1. 5060 Ti 16G Speed keeps Spec=4 & Suffix=4 (never falls back to 0)
        foreach (var profile in profiles)
        {
            int offset = profile == AutoTuningProfile.Speed ? -1 : profile == AutoTuningProfile.Quality ? 1 : 0;
            int[] memory = { 24400, 32600, 48900, 65536, 131072, 262144 };
            int[] floors = { 2560, 2560, 3584, 5120, 9728, 19456 };
            int[] devices = { 0, 3, 4, 6, 7, 10 };
            int[] graphics = { 640, 768, 896, 1152, 1408, 3072 };
            for (int i = 0; i < memory.Length; i++)
            {
                var recommendation = AutoTuning.Recommend(q4Base, gpuConfigs[devices[i]], memory[i], profile);
                int expectedRam = floors[i] - 512 * offset;
                if (memory[i] >= 30 * 1024 && memory[i] < 40 * 1024 &&
                    (profile == AutoTuningProfile.Balanced || profile == AutoTuningProfile.Speed))
                {
                    expectedRam += 100;
                }
                Assert(recommendation.RamReserveMib == expectedRam,
                    "Host reserve for " + memory[i] + " MiB / " + profile);
                Assert(recommendation.VramReserveMib == graphics[i] + 128 * offset,
                    "Main GPU reserve for " + devices[i] + " / " + profile);
            }
        }
        foreach (int ram in new[] { 16384, 24576, 32768, 49152, 65536, 131072, 262144, 524288 })
        {
            int speedRam = AutoTuning.Recommend(q4Base, gpuConfigs[4], ram, AutoTuningProfile.Speed).RamReserveMib;
            int balancedRam = AutoTuning.Recommend(q4Base, gpuConfigs[4], ram, AutoTuningProfile.Balanced).RamReserveMib;
            int qualityRam = AutoTuning.Recommend(q4Base, gpuConfigs[4], ram, AutoTuningProfile.Quality).RamReserveMib;
            Assert(speedRam > balancedRam && balancedRam > qualityRam && speedRam <= Math.Min(20480, ram / 4),
                "RAM headroom order and ceiling at " + ram);
        }
        foreach (var profile in profiles)
        {
            var tight = AutoTuning.Recommend(q4Base, gpuConfigs[4], 32768, profile, null, 8192);
            int expected = profile == AutoTuningProfile.Speed ? 3172 :
                profile == AutoTuningProfile.Balanced ? 2660 : 2048;
            Assert(tight.RamReserveMib == expected, "32 GiB RAM reserve / " + profile);
            var comfortable = AutoTuning.Recommend(q4Base, gpuConfigs[4], 32768, profile, null, 24576);
            Assert(comfortable.ResidentExperts && comfortable.RamReserveMib == expected,
                "32 GiB with space for experts retains normal caching / " + profile);
            Assert(tight.ResidentExperts == comfortable.ResidentExperts &&
                tight.Spec == comfortable.Spec &&
                tight.PleIo == comfortable.PleIo &&
                tight.MaxRunning == comfortable.MaxRunning &&
                tight.KvResidentTokens == comfortable.KvResidentTokens &&
                tight.Prefill == comfortable.Prefill &&
                tight.AdaptSwaps == comfortable.AdaptSwaps &&
                tight.ConversationCacheMib == comfortable.ConversationCacheMib,
                "32 GiB plan ignores live free RAM / " + profile);
        }
        Assert(AutoTuning.Recommend(q4Base, gpuConfigs[4], 16384, AutoTuningProfile.Quality).RamReserveMib == 1536 &&
            AutoTuning.Recommend(q4Base, gpuConfigs[4], 16384, AutoTuningProfile.Balanced).RamReserveMib == 2048 &&
            AutoTuning.Recommend(q4Base, gpuConfigs[4], 16384, AutoTuningProfile.Speed).RamReserveMib == 2560,
            "16 GiB RAM uses a leaner Quality/Balanced/Speed reserve");
        Assert(AutoTuning.Recommend(q4Base, gpuConfigs[4], 24576, AutoTuningProfile.Speed).RamReserveMib == 3072 &&
            AutoTuning.Recommend(q4Base, gpuConfigs[4], 24576, AutoTuningProfile.Balanced).RamReserveMib == 2560,
            "24 GiB RAM keeps the existing 2/2.5/3 GiB reserve");
        AutoTuningPlan p5060TiSpeed = AutoTuning.Recommend(q4Base, gpuConfigs[2], 65536, AutoTuningProfile.Speed);
        Assert(p5060TiSpeed.Spec == 4 && p5060TiSpeed.SuffixDraft == 4,
            "5060 Ti 16G Qwen4 Speed keeps Spec=4/Suffix=4 instead of collapsing to 0");
        AutoTuningPlan p5070TiSpeed = AutoTuning.Recommend(q4Base, gpuConfigs[4], 65536, AutoTuningProfile.Speed);
        Assert(p5070TiSpeed.Spec == 8 && p5070TiSpeed.KvResidentTokens > p5060TiSpeed.KvResidentTokens,
            "5070 Ti 16G differentiates from 5060 Ti 16G in Speed mode");

        // 2. 5060 8G (7.96 GiB) + 16G RAM + STQ 8G is green Ok (no 18GB false RAM warning)
        var stqBase = q4Base.Copy();
        stqBase.ModelInfo = stq8Info;
        AutoTuningPlan pStq8 = AutoTuning.Recommend(stqBase, gpuConfigs[0], 16384, AutoTuningProfile.Balanced);
        Assert(pStq8.Severity == AutoTuningSeverity.Ok,
            "8GB card (7.96 GiB) + 16GB RAM + Qwen4 STQ 8GB pack is green Ok");
        Assert(BasaltModelInspector.IsStqOrExl3(stq8Info) && GpuInfo.PeerCardLimit(stq8Info) == 1,
            "STQ pack enforces single-card peer limit");

        // 3. Standalone RTX 4090 reports Error (not green Ok)
        var rtx4090 = new[]
        {
            new GpuReading { Index = 0, Name = "NVIDIA GeForce RTX 4090", MemoryTotalMib = 24564, PowerLimit = 450, ComputeCapability = 8.9 }
        };
        AutoTuningPlan p4090 = AutoTuning.Recommend(q4Base, rtx4090, 65536, AutoTuningProfile.Balanced);
        Assert(p4090.Severity == AutoTuningSeverity.Error,
            "Unsupported pre-Blackwell main card reports Error");

        // 4. RTX PRO 6000 96G gets full flagship score (>= 100) and large Speed residency
        Assert(AutoTuning.GpuPerformanceScore(gpuConfigs[10]) >= 100,
            "RTX PRO 6000 Blackwell scores >= 100");
        AutoTuningPlan pPro6000 = AutoTuning.Recommend(q4Base, gpuConfigs[10], 131072, AutoTuningProfile.Speed);
        Assert(pPro6000.KvResidentTokens >= 131072,
            "RTX PRO 6000 Speed mode keeps >= 128K resident KV");
        AutoTuningPlan pPro6000Q = AutoTuning.Recommend(q4Base, gpuConfigs[10], 131072, AutoTuningProfile.Quality);
        AutoTuningPlan pPro6000B = AutoTuning.Recommend(q4Base, gpuConfigs[10], 131072, AutoTuningProfile.Balanced);

        // 5. Preferred card selection overrides automatic dual-GPU summation
        AutoTuningPlan pPrefSingle = AutoTuning.Recommend(q4Base, gpuConfigs[11], 65536,
            AutoTuningProfile.Balanced, new[] { 0 }, -1);
        AutoTuningPlan pPrefDual = AutoTuning.Recommend(q4Base, gpuConfigs[11], 65536,
            AutoTuningProfile.Balanced, new[] { 0, 1 }, -1);
        Assert(pPrefDual.KvResidentTokens > pPrefSingle.KvResidentTokens,
            "Preferred single card vs dual card changes available VRAM budget");
        var mixed = new[] { gpu("RTX 5090", 32607, 575, 5), gpu("RTX 5060", 8151, 145, 2) };
        foreach (var order in new[] { new[] { 5, 2 }, new[] { 2, 5 } })
        {
            var pair = AutoTuning.Recommend(q4Base, mixed, 32768, AutoTuningProfile.Balanced, order, -1);
            Assert(pair.VramReserveMib == (order[0] == 5 ? 1408 : 640) &&
                AutoTuning.SelectedPeerReserve(mixed, order) == (order[1] == 5 ? 1024 : 640),
                "Mixed pair uses physical card roles independently");
            if (order[0] == 2)
                Assert(pair.KvResidentTokens <= 32768 && pair.MaxRunning == 1 &&
                    pair.Spec <= 2 && pair.PleInflight <= 512 && pair.Kv == "nvfp4",
                    "A large peer cannot supply the small primary's KV workspace (tokens=" +
                    pair.KvResidentTokens + ", max=" + pair.MaxRunning + ", spec=" + pair.Spec +
                    ", inflight=" + pair.PleInflight + ", kv=" + pair.Kv + ")");
        }
        var limitedQuality = AutoTuning.Recommend(q4Base, gpuConfigs[4], 24576,
            AutoTuningProfile.Quality, null, 14336);
        Assert(limitedQuality.Kv != "fp16" && limitedQuality.PleIo == "direct",
            "512K Qwen4 cannot pin 10 GiB of FP16 KV beside host buffers and RAM reserve");
        var ampleQuality = AutoTuning.Recommend(q4Base, gpuConfigs[4], 49152,
            AutoTuningProfile.Quality, null, 34816);
        Assert(ampleQuality.Kv == "fp16" && ampleQuality.ResidentExperts,
            "48 GiB Qwen4 keeps the high quality path when the measured footprint fits");

        // 6. Dual-card Qwen3.8-27B in Speed mode never picks nvfp4/k8v5
        var q38Base = new EngineTuning
        {
            ModelInfo = qwen38Info,
            ModelAlias = "qwen38",
            Kv = "int8",
            MaxRunningLimit = 64,
            DefaultSpecValue = 16,
            SupportsDrafterChoice = true,
            SupportsMtpWindow = true
        };
        AutoTuningPlan pQ38Dual = AutoTuning.Recommend(q38Base, gpuConfigs[11], 65536,
            AutoTuningProfile.Speed, new[] { 0, 1 }, -1);
        Assert(BasaltModelInspector.SupportsKvOnSecondCard(qwen38Info, pQ38Dual.Kv),
            "Dual-card Qwen3.8 Speed never chooses single-card-only KV");
        Assert(pQ38Dual.Severity == AutoTuningSeverity.Error && pQ38Dual.KvResidentTokens == 0,
            "Two 16 GiB peer cards cannot pool memory to load the dense 27B");
        var q38Speed = AutoTuning.Recommend(q38Base, gpuConfigs[7], 32768, AutoTuningProfile.Speed);
        var q38Balance = AutoTuning.Recommend(q38Base, gpuConfigs[7], 32768, AutoTuningProfile.Balanced);
        var q38Quality = AutoTuning.Recommend(q38Base, gpuConfigs[7], 32768, AutoTuningProfile.Quality);
        Assert(q38Speed.Kv == "nvfp4" && q38Speed.KvResidentTokens == 0 &&
            q38Balance.Kv == "int8" && q38Balance.KvResidentTokens == 0 &&
            q38Quality.Kv == "fp16" && q38Quality.KvResidentTokens > 0 &&
            q38Speed.Spec > q38Balance.Spec && q38Balance.Spec > q38Quality.Spec,
            "32 GiB dense 27B prioritizes on-device KV for speed and balance, streams FP16 for quality");
        var q38Small = AutoTuning.Recommend(q38Base, gpuConfigs[6], 32768, AutoTuningProfile.Speed);
        Assert(q38Small.Kv == "nvfp4" && q38Small.KvResidentTokens == 0 && q38Small.Spec == 0 &&
            q38Small.VramReserveMib < 1152 && q38Small.MaxRunning == 1,
            "24 GiB 27B fits 5 GiB NVFP4 on device by releasing the 2 GiB draft weights");
        var q38SmallBalanced = AutoTuning.Recommend(q38Base, gpuConfigs[6], 32768, AutoTuningProfile.Balanced);
        Assert(q38SmallBalanced.Kv == "int8" && q38SmallBalanced.KvResidentTokens > 0,
            "24 GiB 27B streams INT8 KV when its 8.25 GiB pool cannot fit");
        var q38Pair = AutoTuning.Recommend(q38Base, new[] { gpuConfigs[7][0], gpuConfigs[11][1] },
            49152, AutoTuningProfile.Quality, new[] {0, 1}, -1);
        Assert(q38Pair.Kv == "int8" && q38Pair.KvResidentTokens == 0,
            "Peer 27B needs full KV on the main card even with a large secondary");
        var mxBase = q4Base.Copy();
        mxBase.ModelInfo = models[4];
        var mxSpeed = AutoTuning.Recommend(mxBase, gpuConfigs[7], 65536, AutoTuningProfile.Speed, null, 45056);
        var mxBalanced = AutoTuning.Recommend(mxBase, gpuConfigs[7], 65536, AutoTuningProfile.Balanced, null, 45056);
        var mxQuality = AutoTuning.Recommend(mxBase, gpuConfigs[7], 65536, AutoTuningProfile.Quality, null, 45056);
        Assert(mxSpeed.ResidentExperts && mxSpeed.PleIo == "ram" && mxBalanced.PleIo == "ram" &&
            mxSpeed.Spec >= mxBalanced.Spec && mxBalanced.Spec > mxQuality.Spec &&
            mxSpeed.Kv == "nvfp4" && mxBalanced.Kv == "int8" && mxQuality.Kv == "fp16",
            "MXFP8 budgets the Q8 PLE table separately and differentiates three decode paths");
        var mxTight = AutoTuning.Recommend(mxBase, gpuConfigs[4], 32768, AutoTuningProfile.Quality, null, 10240);
        Assert(mxTight.PleIo == "direct" && mxTight.MaxRunning == 1 && mxTight.Kv != "fp16",
            "MXFP8 under memory pressure avoids full FP16 pinned KV");
        foreach (var mode in profiles)
        {
            int expected = mode == AutoTuningProfile.Speed ? 3172 :
                mode == AutoTuningProfile.Balanced ? 2660 : 2048;
            Assert(AutoTuning.Recommend(mxBase, gpuConfigs[7], 32768, mode).RamReserveMib == expected &&
                AutoTuning.Recommend(q38Base, gpuConfigs[7], 32768, mode).RamReserveMib == expected,
                "Both model families preserve the 32 GiB RAM policy");
        }
        Assert(AutoTuning.Recommend(mxBase, gpuConfigs[7], 65536, AutoTuningProfile.Balanced).RamReserveMib == 4608 &&
            AutoTuning.Recommend(q38Base, gpuConfigs[7], 65536, AutoTuningProfile.Balanced).RamReserveMib == 5632,
            "64 GiB RAM profiles account for the MXFP8 host expert tier");

        // 7. JSON Export & Import round-trip and cross-model adaptation
        var fullQ4 = q4Base.Copy();
        fullQ4.Kv = "nvfp4";
        fullQ4.KvResidentAuto = false;
        fullQ4.KvResidentTokens = 65536;
        fullQ4.VramReserveMib = 512;
        fullQ4.RamReserveMib = 4096;
        fullQ4.Spec = 4;
        fullQ4.SuffixDraft = 4;
        fullQ4.Prefill = "auto:16384";
        fullQ4.PrefillCpuSharePercent = 25;
        fullQ4.MaxRunning = 2;
        fullQ4.Drafter = "dflash2";
        fullQ4.MtpMaxT = 4;
        fullQ4.MtpWindow = 65536;
        fullQ4.ResidentExperts = true;
        fullQ4.AdaptSwaps = 128;
        fullQ4.ResidentBudgetGib = 24;
        fullQ4.PleIo = "ram";
        fullQ4.PleInflight = 512;
        fullQ4.PoolWorkers = 8;
        fullQ4.ConversationCacheMib = 1024;
        fullQ4.ConversationCacheDiskMib = 4096;
        fullQ4.ConversationSlots = 4;
        fullQ4.ConversationMinFreeMib = 3072;

        string json = fullQ4.ExportJson();
        EngineTuning importedSame;
        int adaptedSame;
        string importErr;
        Assert(EngineTuning.ImportJson(json, q4Base, out importedSame, out adaptedSame, out importErr),
            "Import valid Qwen4 tuning JSON: " + importErr);
        Assert(adaptedSame == 0 && fullQ4.SameSettings(importedSame),
            "JSON export/import preserves all 22+ fields losslessly on same model");

        var gemmaBase = new EngineTuning
        {
            ModelInfo = models[0],
            ModelAlias = "gemma12b",
            Kv = "fp8",
            MaxRunningLimit = 64,
            DefaultSpecValue = 4
        };
        EngineTuning importedGemma;
        int adaptedGemma;
        Assert(EngineTuning.ImportJson(json, gemmaBase, out importedGemma, out adaptedGemma, out importErr),
            "Cross-model JSON import succeeds with adaptation");
        Assert(adaptedGemma > 0 && importedGemma.Prefill == "auto" &&
            !importedGemma.ResidentExperts && importedGemma.PleIo == "direct",
            "Cross-model JSON import clamps unsupported Qwen4 fields for Gemma 4 12B");

        EngineTuning badOut;
        int badAdapted;
        Assert(!EngineTuning.ImportJson("{\"unrelated\": 123}", q4Base, out badOut, out badAdapted, out importErr) &&
            !string.IsNullOrWhiteSpace(importErr),
            "Unrecognized JSON fails cleanly with an error message");

        // 8. ChoosePleIo keeps PLE on DirectIO when experts spill on 48GB desktop RAM,
        //    and switches to RAM when 64GB+ host RAM or all experts fit in 32GB VRAM.
        foreach (AutoTuningProfile prof in new[]
        {
            AutoTuningProfile.Quality,
            AutoTuningProfile.Balanced,
            AutoTuningProfile.Speed
        })
        {
            AutoTuningPlan p48 = AutoTuning.Recommend(q4Base, gpuConfigs[4], 49152, prof);
            Assert(p48.ResidentExperts && p48.PleIo == "direct",
                "5070 Ti 16G + 48GB RAM + Qwen4 NVFP4 keeps experts resident and PLE on direct (" + prof + ")");
        }
        AutoTuningPlan p64 = AutoTuning.Recommend(q4Base, gpuConfigs[4], 65536, AutoTuningProfile.Balanced);
        Assert(p64.PleIo == "ram",
            "5070 Ti 16G + 64GB RAM + Qwen4 NVFP4 locks PLE table in RAM");
        AutoTuningPlan p5090_32 = AutoTuning.Recommend(q4Base, gpuConfigs[7], 32768, AutoTuningProfile.Balanced);
        Assert(p5090_32.PleIo == "direct" && p5090_32.ResidentExperts,
            "32 GiB host keeps space for pinned KV before locking another 10.73 GiB of PLE");
        var shortQwen = q4Base.Copy();
        shortQwen.TuningContext = 131072;
        var longQwen = q4Base.Copy();
        longQwen.TuningContext = 1048576;
        var shortPlan = AutoTuning.Recommend(shortQwen, gpuConfigs[4], 32768,
            AutoTuningProfile.Quality, null, 24576);
        var longPlan = AutoTuning.Recommend(longQwen, gpuConfigs[4], 32768,
            AutoTuningProfile.Quality, null, 24576);
        Assert(shortPlan.Kv == "fp16" && longPlan.Kv != "fp16",
            "Qwen4 budgets the selected context rather than the model maximum");

        // 9. End-to-end JSON file export -> BOM import -> EngineTuningForm -> Save -> Load verification
        string jsonRoot = Path.Combine(root, "json-e2e");
        Directory.CreateDirectory(jsonRoot);
        string e2eModel = CreateModel(Path.Combine(jsonRoot, "models", "qwen4e2e.basalt"),
            "qwen4exp", 1048576, true, true, true);
        SetupWizardForm.EnsureConfigs(jsonRoot, e2eModel, "q4e2e");
        string realPrefsPath = LauncherStorage.PrefsWritePath;
        bool hadPrefs = File.Exists(realPrefsPath);
        byte[] prefsBackup = hadPrefs ? File.ReadAllBytes(realPrefsPath) : null;
        try
        {
            EngineTuning diskBaseline = EngineTuning.Load(jsonRoot, e2eModel, "q4e2e");
            EngineTuning desired = diskBaseline.Copy();
            desired.Kv = "nvfp4";
            desired.KvResidentAuto = false;
            desired.KvResidentTokens = 32768;
            desired.VramReserveMib = 512;
            desired.RamReserveMib = 3712;
            desired.Spec = 8;
            desired.SuffixDraft = 4;
            desired.Prefill = "auto:32768";
            desired.PrefillCpuSharePercent = 25;
            desired.MaxRunning = 1;
            desired.ResidentExperts = true;
            desired.AdaptSwaps = 64;
            desired.PleIo = "direct";
            desired.PleInflight = 1024;
            desired.ConversationCacheMib = 1024;
            desired.ConversationCacheDiskMib = 4096;

            string jsonFile = Path.Combine(jsonRoot, "exported.json");
            File.WriteAllText(jsonFile, desired.ExportJson(), new UTF8Encoding(true));
            string readBackJson = File.ReadAllText(jsonFile, Encoding.UTF8);
            EngineTuning e2eImported;
            int e2eAdapted;
            string e2eErr;
            Assert(EngineTuning.ImportJson(readBackJson, diskBaseline, out e2eImported, out e2eAdapted, out e2eErr),
                "End-to-end JSON import handles UTF-8 BOM files: " + e2eErr);

            using (var e2eForm = new EngineTuningForm(jsonRoot, e2eModel, null, "q4e2e"))
            {
                typeof(EngineTuningForm).GetMethod("ApplyTuningToControls", flags)
                    .Invoke(e2eForm, new object[] { e2eImported, 0 });
                var readValues = (EngineTuning)typeof(EngineTuningForm).GetMethod("ReadValues", flags)
                    .Invoke(e2eForm, new object[] { e2eImported.VramReserveMib, e2eImported.RamReserveMib,
                        e2eImported.MaxRunning, e2eImported.PrefillCpuSharePercent });
                Assert(readValues.SameSettings(e2eImported),
                    "EngineTuningForm retains all imported JSON parameters");
                readValues.Save(jsonRoot, e2eModel, "q4e2e");
            }
            EngineTuning reloadedE2e = EngineTuning.Load(jsonRoot, e2eModel, "q4e2e");
            Assert(reloadedE2e.SameSettings(desired),
                "Imported JSON tuning survives full form -> Save -> Load persistence");
        }
        finally
        {
            if (hadPrefs) File.WriteAllBytes(realPrefsPath, prefsBackup);
            else if (File.Exists(realPrefsPath)) File.Delete(realPrefsPath);
        }

        // 10. 5070 Ti 16G + 48GB RAM Qwen4 3-tier convergence (Spec 4/6/8, Prefill capped at auto:16384, cpu-share 15/20/20 on a 14-core AVX2 CPU)
        var strongCpu = new AutoTuning.CpuProfile
        {
            PhysicalCores = 14,
            LogicalCores = 20,
            HasAvx2 = true
        };
        AutoTuningPlan p5070TiQ = AutoTuning.Recommend(q4Base, gpuConfigs[4], 49152, AutoTuningProfile.Quality, null, -1, -1, -1, strongCpu);
        AutoTuningPlan p5070TiB = AutoTuning.Recommend(q4Base, gpuConfigs[4], 49152, AutoTuningProfile.Balanced, null, -1, -1, -1, strongCpu);
        AutoTuningPlan p5070TiS = AutoTuning.Recommend(q4Base, gpuConfigs[4], 49152, AutoTuningProfile.Speed, null, -1, -1, -1, strongCpu);
        Assert(p5070TiQ.Spec == 4 && p5070TiQ.Prefill == "auto:16384" &&
            p5070TiQ.PrefillCpuSharePercent == 15 && p5070TiQ.PleIo == "direct",
            "5070 Ti 16G Quality keeps the quality tier with a 16K prefill chunk");
        Assert(p5070TiQ.Kv == "fp16" && p5070TiB.Kv == "int8" && p5070TiS.Kv == "nvfp4" &&
            p5070TiQ.KvResidentTokens == 262144 && p5070TiB.KvResidentTokens == 131072 &&
            p5070TiS.KvResidentTokens == 65536,
            "5070 Ti 16G + 48GB uses fp16/int8/nvfp4 KV with a 256K / 128K / 64K KV residency ladder");
        AutoTuningPlan p5090Q = AutoTuning.Recommend(q4Base, gpuConfigs[7], 49152, AutoTuningProfile.Quality);
        AutoTuningPlan p5090B = AutoTuning.Recommend(q4Base, gpuConfigs[7], 49152, AutoTuningProfile.Balanced);
        AutoTuningPlan p5090S = AutoTuning.Recommend(q4Base, gpuConfigs[7], 49152, AutoTuningProfile.Speed);
        Assert(p5090Q.KvResidentTokens == 524288 && p5090B.KvResidentTokens == 262144 &&
            p5090S.KvResidentTokens == 131072,
            "32GB 5090 + 48GB RAM separates Quality/Balanced/Speed residency as 512K / 256K / 128K");
        AutoTuningPlan p5090DQ = AutoTuning.Recommend(q4Base, gpuConfigs[6], 49152, AutoTuningProfile.Quality);
        AutoTuningPlan p5090DB = AutoTuning.Recommend(q4Base, gpuConfigs[6], 49152, AutoTuningProfile.Balanced);
        AutoTuningPlan p5090DS = AutoTuning.Recommend(q4Base, gpuConfigs[6], 49152, AutoTuningProfile.Speed);
        Assert(p5090DQ.KvResidentTokens == 524288 && p5090DB.KvResidentTokens == 262144 &&
            p5090DS.KvResidentTokens == 131072,
            "24GB 5090 D + 48GB RAM separates Quality/Balanced/Speed residency as 512K / 256K / 128K");
        Assert(pPro6000Q.KvResidentTokens > pPro6000B.KvResidentTokens &&
            pPro6000B.KvResidentTokens > pPro6000.KvResidentTokens,
            "96GB card keeps three distinct KV residency tiers");
        Assert(p5070TiQ.VramReserveMib == 1024 && p5070TiB.VramReserveMib == 896 &&
            p5070TiS.VramReserveMib == 768 &&
            p5070TiQ.RamReserveMib == 3072 && p5070TiB.RamReserveMib == 3584 &&
            p5070TiS.RamReserveMib == 4096,
            "5070 Ti 16G + 48GB keeps lean reserves (Speed: 768 MiB VRAM / 4 GiB RAM)");
        Assert(p5070TiB.Spec == 6 && p5070TiB.Prefill == "auto:16384" &&
            p5070TiB.PrefillCpuSharePercent == 20 && p5070TiB.PleIo == "direct",
            "5070 Ti 16G Balanced keeps Spec=6 and Prefill=auto:16384 with a clear gap to Speed Spec=8");
        Assert(p5070TiS.Spec == 8 && p5070TiS.Prefill == "auto:16384" &&
            p5070TiS.PrefillCpuSharePercent == 20 && p5070TiS.PleIo == "direct",
            "5070 Ti 16G Speed caps Prefill at auto:16384 and cpu-share at 20%");
        Assert(AutoTuning.CapPrefillShareForCpu(20,
                new AutoTuning.CpuProfile { PhysicalCores = 4, LogicalCores = 8, HasAvx2 = true }) == 10 &&
            AutoTuning.CapPrefillShareForCpu(20,
                new AutoTuning.CpuProfile { PhysicalCores = 6, LogicalCores = 12, HasAvx2 = true }) == 15 &&
            AutoTuning.CapPrefillShareForCpu(20,
                new AutoTuning.CpuProfile { PhysicalCores = 14, LogicalCores = 20, HasAvx2 = true }) == 20 &&
            AutoTuning.CapPrefillShareForCpu(20,
                new AutoTuning.CpuProfile { PhysicalCores = 14, LogicalCores = 20, HasAvx2 = false }) == 15,
            "Prefill CPU share is capped from the detected physical cores and AVX2 support");
        Assert(EngineTuningForm.ResidentSafeCeiling(q4Base, p5070TiB.Kv, 0, gpuConfigs[4], 49152) ==
                p5070TiB.KvResidentTokens &&
            EngineTuningForm.ResidentSafeCeiling(q4Base, p5070TiQ.Kv, 0, gpuConfigs[4], 49152) ==
                p5070TiQ.KvResidentTokens,
            "Saved auto recommendations (including Balanced 128K int8) stay within the resident ceiling");
        Assert(EngineTuningForm.ResidentSafeCeiling(q4Base, "int8", 32768, gpuConfigs[4], 16384) ==
                32768,
            "16GB RAM does not treat 128K int8 as a recommended resident ceiling");

        // 10b. 12GB VRAM Quality can hold 64K when host RAM has room; low RAM keeps 32K.
        AutoTuningPlan p5070Q = AutoTuning.Recommend(q4Base, gpuConfigs[3], 49152,
            AutoTuningProfile.Quality);
        AutoTuningPlan p5070B = AutoTuning.Recommend(q4Base, gpuConfigs[3], 49152,
            AutoTuningProfile.Balanced);
        AutoTuningPlan p5070S = AutoTuning.Recommend(q4Base, gpuConfigs[3], 49152,
            AutoTuningProfile.Speed);
        Assert(p5070Q.Kv == "int8" && p5070Q.KvResidentTokens == 65536 &&
            p5070B.KvResidentTokens == 32768 && p5070S.KvResidentTokens == 32768,
            "12GB Quality holds 64K resident KV when RAM allows; Balanced/Speed stay 32K");
        AutoTuningPlan p5070Q16 = AutoTuning.Recommend(q4Base, gpuConfigs[3], 16384,
            AutoTuningProfile.Quality);
        Assert(p5070Q16.KvResidentTokens == 32768,
            "12GB Quality falls back to 32K on a 16GB host");
        AutoTuningPlan p5070QPressure = AutoTuning.Recommend(q4Base, gpuConfigs[3], 49152,
            AutoTuningProfile.Quality, null, 8192);
        Assert(p5070QPressure.KvResidentTokens == p5070Q.KvResidentTokens,
            "12GB Quality uses installed RAM, not live free memory");

        // 10c. Automatic profiles also drive the advanced settings dialog.
        Assert(p5070TiQ.Drafter == "" && p5070TiB.Drafter == "" &&
            p5070TiS.Drafter == "" &&
            p5070TiQ.MtpMaxT == 4 && p5070TiB.MtpMaxT == 6 && p5070TiS.MtpMaxT == 8 &&
            p5070TiQ.MtpWindow == 32768 && p5070TiB.MtpWindow == 32768 &&
            p5070TiS.MtpWindow == 32768,
            "Automatic profiles keep the engine drafter choice and compact MTP windows");
        Assert(p5070TiQ.AdaptSwaps == 96 && p5070TiB.AdaptSwaps == 96 &&
            p5070TiS.AdaptSwaps == 128 &&
            p5070TiQ.ConversationCacheMib == 512 && p5070TiB.ConversationCacheMib == 512 &&
            p5070TiS.ConversationCacheMib == 512 &&
            p5070TiQ.ConversationCacheDiskMib == 4096 &&
            p5070TiB.ConversationCacheDiskMib == 2048 &&
            p5070TiS.ConversationCacheDiskMib == 1024 &&
            p5070TiQ.PoolWorkers == -1 &&
            p5070TiQ.ResidentBudgetGib == 0 && p5070TiS.ResidentBudgetGib == 0,
            "Quality/Balanced/Speed also drive swap batch, session cache and CPU threads");
        AutoTuningPlan p5070TiQ16Ram = AutoTuning.Recommend(q4Base, gpuConfigs[4], 16384,
            AutoTuningProfile.Quality);
        Assert(p5070TiQ16Ram.ConversationCacheMib == 0 && p5070TiQ16Ram.MtpWindow == 32768,
            "Low-RAM hosts keep conversation RAM cache off and the MTP window conservative");
        AutoTuningPlan p5070TiS16Ram = AutoTuning.Recommend(q4Base, gpuConfigs[4], 16384,
            AutoTuningProfile.Speed);
        Assert(p5070TiS16Ram.Spec == 0 && p5070TiS16Ram.Drafter == "" &&
            p5070TiS16Ram.MtpMaxT == 0 && p5070TiS16Ram.MtpWindow == 32768,
            "Low-RAM mmap hosts close speculative drafting and reset advanced draft settings");

        // 10d. Every VRAM tier (8/12/16/24/32/48/96GB) + RAM combination drives
        // the advanced dialog, not just the 16GB reference card.
        AutoTuningPlan p5060Q = AutoTuning.Recommend(q4Base, gpuConfigs[0], 49152,
            AutoTuningProfile.Quality);
        AutoTuningPlan p5060B = AutoTuning.Recommend(q4Base, gpuConfigs[0], 49152,
            AutoTuningProfile.Balanced);
        AutoTuningPlan p5060S = AutoTuning.Recommend(q4Base, gpuConfigs[0], 49152,
            AutoTuningProfile.Speed);
        Assert(p5060Q.Spec == 2 && p5060B.Spec == 2 && p5060S.Spec == 4 &&
            p5060Q.Drafter == "" && p5060B.Drafter == "" && p5060S.Drafter == "" &&
            p5060Q.MtpMaxT == 2 && p5060S.MtpMaxT == 4 &&
            p5060Q.MtpWindow == 8192 && p5060B.MtpWindow == 8192 &&
            p5060S.MtpWindow == 8192 &&
            p5060Q.AdaptSwaps == 48 && p5060B.AdaptSwaps == 48 &&
            p5060S.AdaptSwaps == 64 &&
            p5060Q.ResidentBudgetGib == 0 &&
            p5060Q.PleInflight == 128 && p5060B.PleInflight == 256 &&
            p5060S.PleInflight == 512 &&
            p5060Q.ConversationCacheMib == 256 &&
            p5060B.ConversationCacheMib == 256 &&
            p5060S.ConversationCacheMib == 256,
            "8GB + 48GB gets a tight but complete Quality/Balanced/Speed advanced ladder");
        AutoTuningPlan p5060Q16 = AutoTuning.Recommend(q4Base, gpuConfigs[0], 16384,
            AutoTuningProfile.Quality);
        Assert(!p5060Q16.ResidentExperts && p5060Q16.Spec == 0 &&
            p5060Q16.AdaptSwaps == 0 && p5060Q16.ResidentBudgetGib == 0 &&
            p5060Q16.ConversationCacheMib == 0,
            "8GB + 16GB RAM switches to file mapping and disables swap/draft budgets");
        AutoTuningPlan p5060Q24 = AutoTuning.Recommend(q4Base, gpuConfigs[0], 24576,
            AutoTuningProfile.Quality);
        Assert(p5060Q24.Spec == 0 && p5060Q24.PleInflight == 128,
            "8GB + 24GB RAM still keeps the low PLE queue while avoiding speculation");

        AutoTuningPlan p5070Q48 = AutoTuning.Recommend(q4Base, gpuConfigs[3], 49152,
            AutoTuningProfile.Quality);
        AutoTuningPlan p5070B48 = AutoTuning.Recommend(q4Base, gpuConfigs[3], 49152,
            AutoTuningProfile.Balanced);
        AutoTuningPlan p5070S48 = AutoTuning.Recommend(q4Base, gpuConfigs[3], 49152,
            AutoTuningProfile.Speed);
        Assert(p5070Q48.Drafter == "" && p5070S48.Drafter == "" &&
            p5070Q48.MtpWindow == 32768 && p5070B48.MtpWindow == 32768 &&
            p5070S48.MtpWindow == 32768 &&
            p5070Q48.AdaptSwaps == 96 && p5070B48.AdaptSwaps == 96 &&
            p5070S48.AdaptSwaps == 128 &&
            p5070Q48.PleInflight == 256 && p5070B48.PleInflight == 512 &&
            p5070S48.PleInflight == 768 &&
            p5070Q48.ConversationCacheMib == 512 &&
            p5070B48.ConversationCacheMib == 256 &&
            p5070S48.ConversationCacheMib == 512 &&
            p5070Q48.ResidentBudgetGib == 0,
            "12GB + 48GB drives drafter, MTP window, swap batch, PLE and session cache");

        var gpu48 = new[] { gpu("NVIDIA RTX PRO 5000 Blackwell", 49152, 300, 0) };
        int[] ladderDevices = { 6, 7, 10 };
        int[] qualityWindows = { 32768, 32768, 32768 };
        int[] balancedWindows = { 32768, 32768, 32768 };
        int[] speedWindows = { 32768, 32768, 32768 };
        int[] qualityCache = { 768, 1024, 1024 };
        int[] speedCache = { 1024, 1024, 1024 };
        int[] qualityPle = { 1024, 1536, 1536 };
        for (int i = 0; i < ladderDevices.Length; i++)
        {
            AutoTuningPlan q = AutoTuning.Recommend(q4Base,
                gpuConfigs[ladderDevices[i]], 49152, AutoTuningProfile.Quality);
            AutoTuningPlan b = AutoTuning.Recommend(q4Base,
                gpuConfigs[ladderDevices[i]], 49152, AutoTuningProfile.Balanced);
            AutoTuningPlan s = AutoTuning.Recommend(q4Base,
                gpuConfigs[ladderDevices[i]], 49152, AutoTuningProfile.Speed);
            Assert(q.MtpWindow == qualityWindows[i] &&
                b.MtpWindow == balancedWindows[i] && s.MtpWindow == speedWindows[i],
                "VRAM tier " + i + " scales the MTP attention window per profile");
            Assert(q.ConversationCacheMib == qualityCache[i] &&
                s.ConversationCacheMib == speedCache[i] &&
                q.PleInflight == qualityPle[i],
                "VRAM tier " + i + " scales session RAM cache and PLE parallel reads");
            Assert(q.MtpMaxT == q.Spec && s.MtpMaxT == s.Spec,
                "MTP draft cap follows the profile spec on every VRAM tier");
        }
        AutoTuningPlan pPro5000Q = AutoTuning.Recommend(q4Base, gpu48, 49152,
            AutoTuningProfile.Quality);
        AutoTuningPlan pPro5000B = AutoTuning.Recommend(q4Base, gpu48, 49152,
            AutoTuningProfile.Balanced);
        AutoTuningPlan pPro5000S = AutoTuning.Recommend(q4Base, gpu48, 49152,
            AutoTuningProfile.Speed);
        Assert(pPro5000Q.MtpWindow == 32768 && pPro5000B.MtpWindow == 32768 &&
            pPro5000S.MtpWindow == 32768 &&
            pPro5000Q.ConversationCacheMib == 1024 &&
            pPro5000S.ConversationCacheMib == 1024 &&
            pPro5000Q.ConversationCacheDiskMib == 16384 &&
            pPro5000Q.PleInflight == 1536 &&
            pPro5000Q.AdaptSwaps > 0 && pPro5000B.AdaptSwaps > 0 &&
            pPro5000S.AdaptSwaps >= pPro5000B.AdaptSwaps &&
            pPro5000Q.ResidentBudgetGib == 0,
            "48GB VRAM keeps a non-zero memory-scaled swap batch even when all experts fit on the card");
        AutoTuningPlan pPro5000Q96Ram = AutoTuning.Recommend(q4Base, gpu48, 98304,
            AutoTuningProfile.Quality);
        AutoTuningPlan pPro5000Q256Ram = AutoTuning.Recommend(q4Base, gpu48, 262144,
            AutoTuningProfile.Quality);
        Assert(pPro5000Q96Ram.AdaptSwaps > pPro5000Q.AdaptSwaps &&
            pPro5000Q256Ram.AdaptSwaps >= pPro5000Q96Ram.AdaptSwaps,
            "48GB VRAM swap batch scales up with host RAM instead of collapsing to zero");
        Assert(AutoTuning.Recommend(q4Base, gpuConfigs[6], 49152, AutoTuningProfile.Speed).AdaptSwaps > 0 &&
            AutoTuning.Recommend(q4Base, gpuConfigs[7], 49152, AutoTuningProfile.Balanced).AdaptSwaps > 0 &&
            AutoTuning.Recommend(q4Base, gpuConfigs[7], 49152, AutoTuningProfile.Speed).AdaptSwaps > 0,
            "24GB/32GB VRAM keep a non-zero swap batch on 48GB RAM");
        AutoTuningPlan pPro6000Q48 = AutoTuning.Recommend(q4Base, gpuConfigs[10], 49152,
            AutoTuningProfile.Quality);
        AutoTuningPlan pPro6000B48 = AutoTuning.Recommend(q4Base, gpuConfigs[10], 49152,
            AutoTuningProfile.Balanced);
        AutoTuningPlan pPro6000S48 = AutoTuning.Recommend(q4Base, gpuConfigs[10], 49152,
            AutoTuningProfile.Speed);
        Assert(pPro6000Q48.MtpWindow == 32768 && pPro6000B48.MtpWindow == 32768 &&
            pPro6000S48.MtpWindow == 32768 &&
            pPro6000Q48.PleInflight == 1536 &&
            pPro6000S48.ConversationCacheMib == 1024,
            "96GB VRAM keeps the largest PLE tier and a compact MTP window");

        // 11. Virtual memory (pagefile) adaptation & Laptop bandwidth scaling
        var q4UncBase = q4Base.Copy();
        q4UncBase.ModelInfo = models[5]; // Qwen4-35B-A3B-Uncensored-NVFP4 (41.8 GiB)
        AutoTuningPlan vmCushion = AutoTuning.Recommend(q4UncBase, gpuConfigs[4], 16384,
            AutoTuningProfile.Balanced, null, 8192, 49152, 32768);
        Assert(!vmCushion.ResidentExperts && vmCushion.PleIo == "direct" &&
            vmCushion.Severity == AutoTuningSeverity.Notice && vmCushion.Warning.Contains("虚拟内存"),
            "Low physical RAM + large pagefile keeps mmap/direct without pagefile thrashing and notes virtual memory");

        AutoTuningPlan vmTight = AutoTuning.Recommend(q4UncBase, gpuConfigs[4], 16384,
            AutoTuningProfile.Balanced, null, 8192, 18432, 6144);
        Assert(vmTight.Severity == AutoTuningSeverity.Notice && vmTight.Warning.Contains("虚拟内存"),
            "Tight physical RAM + tight commit limit warns to enlarge Windows virtual memory");

        var staticFlags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var bwMethod = typeof(AutoTuning).GetMethod("GpuCardBandwidth", staticFlags);
        int desktop5080Bw = (int)bwMethod.Invoke(null, new object[] { gpuConfigs[5][0] });
        int laptop5080Bw = (int)bwMethod.Invoke(null, new object[] { gpuConfigs[8][0] });
        Assert(laptop5080Bw < desktop5080Bw,
            "RTX 5080 Laptop scales bandwidth below desktop RTX 5080");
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
        Assert(RuntimeEnvironment.Python(root) == null, "A stray python.exe is not a venv");
        Assert(!RuntimeEnvironment.ValidUv(venv), "Corrupt uv cache rejected");
        foreach (int minor in new[] { 12, 13, 14 })
            Assert(RuntimeEnvironment.CompatiblePython(3, minor, 64), "Python 3." + minor);
        Assert(!RuntimeEnvironment.CompatiblePython(3, 11, 64) &&
            !RuntimeEnvironment.CompatiblePython(3, 14, 32), "Reject old or 32-bit Python");
        File.WriteAllText(Path.Combine(root, ".venv", "pyvenv.cfg"), "fixture");
        File.WriteAllText(Path.Combine(root, "requirements.txt"), "fixture");
        Assert(string.Equals(Path.GetFullPath(RuntimeEnvironment.Python(root)),
            Path.GetFullPath(venv), StringComparison.OrdinalIgnoreCase),
            "Broken managed runtime falls back to .venv");
        string req = Path.Combine(root, "requirements.txt");
        string managed = RuntimeEnvironment.ManagedDirectory(root, req) + "-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.Combine(managed, "Scripts"));
        string exe = Path.Combine(managed, "Scripts", "python.exe");
        File.WriteAllText(exe, "fixture");
        File.WriteAllText(Path.Combine(managed, "pyvenv.cfg"), "fixture");
        File.WriteAllText(Path.Combine(root, RuntimeEnvironment.Selector), RuntimeEnvironment.Selection(exe));
        Assert(RuntimeEnvironment.Python(root) == venv, "Incomplete environment never selected");
        File.WriteAllText(Path.Combine(managed, "ready"), "1");
        Assert(RuntimeEnvironment.Python(root) == exe, "Select verified side-by-side runtime");
        File.WriteAllText(req, "changed");
        Assert(RuntimeEnvironment.Python(root) == venv, "Different requirements invalidate old selection");
        string layout = Path.Combine(root, "layout");
        Directory.CreateDirectory(layout);
        string models = RuntimeEnvironment.EnsureModelsFolder(layout);
        Assert(Directory.Exists(models) &&
            string.Equals(Path.GetFileName(models), "models", StringComparison.OrdinalIgnoreCase),
            "Environment setup creates the models folder");
    }

    private static string FindProbePython()
    {
        var candidates = new List<string>();
        string configured = Environment.GetEnvironmentVariable("BASALT_TEST_PYTHON");
        if (!string.IsNullOrWhiteSpace(configured)) candidates.Add(configured);
        string path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string entry in path.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(entry)) continue;
            try
            {
                string candidate = Path.Combine(entry.Trim().Trim('"'), "python.exe");
                if (File.Exists(candidate)) candidates.Add(candidate);
            }
            catch
            {
            }
        }
        foreach (string candidate in candidates)
        {
            try
            {
                var probe = RuntimeEnvironment.RunCommand(candidate,
                    "-c \"import sys; print(sys.version_info[0] * 100 + sys.version_info[1])\"",
                    Path.GetTempPath(), null, 15000, null);
                int version;
                if (!probe.TimedOut && probe.ExitCode == 0 &&
                    int.TryParse(probe.Output.ToString().Trim(), out version) && version >= 311)
                    return candidate;
            }
            catch
            {
            }
        }
        return null;
    }

    private static void WriteProbeStub(string root, string relative)
    {
        string file = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, "");
    }

    private static void RuntimeManifestChecks(string root)
    {
        string identityRoot = Path.Combine(root, "identity");
        Directory.CreateDirectory(identityRoot);
        string manifest = Path.Combine(identityRoot, "pyproject.toml");
        string lockPath = Path.Combine(identityRoot, "uv.lock");
        File.WriteAllText(manifest, "[project]\ndependencies = []\n");
        string manifestOnly = RuntimeEnvironment.ManagedDirectory(identityRoot, manifest);
        File.WriteAllText(lockPath, "version = 1\n");
        string locked = RuntimeEnvironment.ManagedDirectory(identityRoot, manifest);
        Assert(manifestOnly != locked, "Adding uv.lock changes the managed environment folder");
        string selected = locked + "-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(identityRoot, RuntimeEnvironment.Selector),
            Path.GetFileName(selected));
        Assert(RuntimeEnvironment.ManagedDirectory(identityRoot, manifest) == selected,
            "Selected environment matches pyproject plus uv.lock identity");
        File.WriteAllText(lockPath, "version = 2\n");
        string updated = RuntimeEnvironment.ManagedDirectory(identityRoot, manifest);
        Assert(updated != locked && updated != selected,
            "Changing uv.lock invalidates the selected environment");
        File.Delete(lockPath);
        Assert(RuntimeEnvironment.ManagedDirectory(identityRoot, manifest) == manifestOnly,
            "Removing uv.lock returns to the manifest-only identity");

        string python = FindProbePython();
        if (python == null)
        {
            Console.WriteLine("SKIP module probe checks: no Python 3.11+ interpreter on PATH");
            return;
        }
        string fixture = Path.Combine(root, "probe");
        Directory.CreateDirectory(fixture);
        foreach (string module in new[] { "jinja2", "numpy", "PIL", "pypdf", "psutil", "regex",
            "yaml", "serve" })
            WriteProbeStub(fixture, Path.Combine(module, "__init__.py"));
        WriteProbeStub(fixture, Path.Combine("serve", "server.py"));
        string dist = Path.Combine(fixture, "demo-1.2.3.dist-info");
        Directory.CreateDirectory(dist);
        File.WriteAllText(Path.Combine(dist, "METADATA"),
            "Metadata-Version: 2.1\nName: demo\nVersion: 1.2.3\n");

        string detail;
        string probeManifest = Path.Combine(fixture, "pyproject.toml");
        File.WriteAllText(probeManifest, "[project]\nname = \"basalt\"\ndependencies = [\n" +
            "  \"demo==1.2.3\",\n" +
            "  \"demo[standard]==1.2.3\",\n" +
            "  \"other>=1.0; python_version == '3.12'\",\n" +
            "  \"demo==9.9.9; sys_platform == 'win32'\",\n" +
            "]\n");
        Assert(RuntimeEnvironment.ProbeModules(python, fixture, out detail),
            "pyproject pins tolerate extras and environment markers: " + detail);

        File.WriteAllText(probeManifest, "[project]\ndependencies = [\"demo==9.9.9\"]\n");
        Assert(!RuntimeEnvironment.ProbeModules(python, fixture, out detail) &&
            detail.Contains("Version mismatch: demo==9.9.9 (found 1.2.3)"),
            "Pinned version mismatch reports the installed version");

        File.WriteAllText(probeManifest, "[project]\ndependencies = [\"ghost==1.0\"]\n");
        Assert(!RuntimeEnvironment.ProbeModules(python, fixture, out detail) &&
            detail.Contains("ghost==1.0 (not installed)") && !detail.Contains("Traceback"),
            "Missing distribution reports a clean hint instead of a traceback: " + detail);

        File.WriteAllText(probeManifest, "[tool.other]\nkey = 1\n");
        Assert(RuntimeEnvironment.ProbeModules(python, fixture, out detail),
            "Minimal pyproject without a project table passes: " + detail);
        File.WriteAllText(probeManifest, "[project]\nname = \"basalt\"\n");
        Assert(RuntimeEnvironment.ProbeModules(python, fixture, out detail),
            "pyproject without dependencies passes: " + detail);

        File.Delete(probeManifest);
        File.WriteAllText(Path.Combine(fixture, "requirements.txt"),
            "# comment\ndemo[standard]==1.2.3  # inline comment\nloose>=1.0\n");
        Assert(RuntimeEnvironment.ProbeModules(python, fixture, out detail),
            "Legacy requirements.txt fallback ignores comments, extras and ranges: " + detail);
    }

    private static void Update(string root)
    {
        string pkg = Path.Combine(root, "package");
        Directory.CreateDirectory(Path.Combine(pkg, "bin"));
        Directory.CreateDirectory(Path.Combine(pkg, "serve"));
        Directory.CreateDirectory(Path.Combine(pkg, "data"));
        File.WriteAllText(Path.Combine(pkg, "data", "new-data"), "new");
        File.WriteAllText(Path.Combine(pkg, "pyproject.toml"), "new");
        File.WriteAllText(Path.Combine(pkg, "uv.lock"), "locked");
        File.WriteAllText(Path.Combine(root, "requirements.txt"), "old");
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        Directory.CreateDirectory(Path.Combine(root, "data", "profiles"));
        File.WriteAllText(Path.Combine(root, "data", "profiles", "user.json"), "custom");
        File.WriteAllText(Path.Combine(pkg, "bin", "new"), "new");
        File.WriteAllText(Path.Combine(root, "bin", "old"), "old");
        string sentinel = Path.Combine(root, "models", "user-file");
        Directory.CreateDirectory(Path.GetDirectoryName(sentinel));
        File.WriteAllText(sentinel, "keep");
        string selection = Path.Combine(root, RuntimeEnvironment.Selector);
        File.WriteAllText(selection, "original");
        var update = new BasaltPreparedUpdate { RuntimeSelection = ".venv", PackageDirectory = pkg, Tag = "fixture", Sha256 = "fixture" };
        bool failed = false;
        try
        {
            BasaltUpdater.Install(update, root, message =>
            {
                if (message.EndsWith("serve", StringComparison.Ordinal)) throw new IOException("fixture interruption");
            });
        }
        catch (IOException) { failed = true; }
        Assert(File.ReadAllText(selection) == "original", "Failed update retains previous Python");
        Assert(File.ReadAllText(Path.Combine(root, "requirements.txt")) == "old",
            "Interrupted upgrade restores the old dependency manifest");
        Assert(failed && File.Exists(Path.Combine(root, "bin", "old")) &&
            !File.Exists(Path.Combine(root, "bin", "new")), "Rollback restores exact directory contents");
        BasaltUpdater.Install(update, root, null);
        Assert(File.ReadAllText(selection) == ".venv", "Update commits Python selection with files");
        Assert(File.ReadAllText(Path.Combine(root, "pyproject.toml")) == "new" &&
            File.ReadAllText(Path.Combine(root, "uv.lock")) == "locked" &&
            !File.Exists(Path.Combine(root, "requirements.txt")), "Replace legacy manifest with 0.8 files");
        Assert(File.Exists(Path.Combine(root, "bin", "new")) && !File.Exists(Path.Combine(root, "bin", "old"))
            && File.ReadAllText(sentinel) == "keep", "Retry updates engine and preserves user files");
        Assert(File.ReadAllText(Path.Combine(root, "data", "profiles", "user.json")) == "custom" &&
            File.Exists(Path.Combine(root, "data", "new-data")), "Update merges new data without deleting profiles");
        BasaltUpdater.Install(update, root, null);
        Assert(Directory.GetDirectories(Path.Combine(root, "updates"), "backup-*").Length <= 2,
            "Old update backups are pruned");
    }

    private static void KvLegacyMigrationChecks(string root)
    {
        Directory.CreateDirectory(root);
        string model = CreateModel(Path.Combine(root, "models", "solo.basalt"),
            "qwen4exp", 262144, true, true, true);
        Assert(SetupWizardForm.EnsureConfigs(root, model, "solo") == 7,
            "Legacy KV migration presets");
        BasaltModelInfo info = BasaltModelInspector.Inspect(model);
        string prefs = LauncherStorage.PrefsWritePath;
        if (File.Exists(prefs))
        {
            var kept = new List<string>();
            foreach (string line in File.ReadAllLines(prefs))
            {
                if (!line.TrimStart().StartsWith("kv_resident_",
                        StringComparison.OrdinalIgnoreCase))
                {
                    kept.Add(line);
                }
            }
            File.WriteAllLines(prefs, kept.ToArray());
        }
        string legacyScope = EngineTuning.LegacyKvResidentScope(root, info);
        Assert(LauncherStorage.UpdateValues(prefs, new[]
        {
            new KeyValuePair<string, string>("kv_resident_mode_" + legacyScope, "fixed"),
            new KeyValuePair<string, string>("kv_resident_fixed_tokens_" + legacyScope,
                "222222")
        }), "Write legacy path-scoped KV preference");
        Assert(EngineTuning.Load(root, model, "solo").KvResidentTokens == 222222,
            "Single alias adopts a legacy path-scoped KV preference");
        string scoped = EngineTuning.KvResidentScope(root, info, "solo");
        Assert(LauncherStorage.ReadValue(prefs, "kv_resident_mode_" + scoped) == "fixed",
            "Legacy KV preference migrates to the alias-scoped key");

        // Add a second alias for the same file. The old path-only value is now
        // ambiguous and must not be applied to either alias.
        string first = Path.Combine(root, "basalt_config.json");
        var doc = LauncherConfig.Read(first);
        var models = (IList)doc["models"];
        var beta = new Dictionary<string, object>(
            (Dictionary<string, object>)models[0]);
        beta["alias"] = "beta";
        models.Add(beta);
        LauncherConfig.Write(first, LauncherConfig.Serialize(doc));
        string prefs2 = LauncherStorage.PrefsWritePath;
        if (File.Exists(prefs2))
        {
            var kept = new List<string>();
            foreach (string line in File.ReadAllLines(prefs2))
            {
                if (!line.TrimStart().StartsWith("kv_resident_",
                        StringComparison.OrdinalIgnoreCase))
                {
                    kept.Add(line);
                }
            }
            File.WriteAllLines(prefs2, kept.ToArray());
        }
        string legacy2 = EngineTuning.LegacyKvResidentScope(root, info);
        LauncherStorage.UpdateValues(prefs2, new[]
        {
            new KeyValuePair<string, string>("kv_resident_mode_" + legacy2, "fixed"),
            new KeyValuePair<string, string>("kv_resident_fixed_tokens_" + legacy2,
                "333333")
        });
        Assert(EngineTuning.Load(root, model, "solo").KvResidentTokens != 333333 &&
            EngineTuning.Load(root, model, "beta").KvResidentTokens != 333333,
            "An ambiguous legacy KV value is not applied to either alias");
    }

    private static void LanShareChecks(string root)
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
        Assert(LanShareNetwork.KeyProblem(key) == null, "auto-generated LAN key is valid");
        Assert(LanShareNetwork.KeyProblem("") == "empty", "empty LAN key is reported");
        Assert(LanShareNetwork.KeyProblem("abcd") == "short", "four-character LAN key is rejected");
        Assert(LanShareNetwork.KeyProblem("abcde") == null,
            "five-character custom LAN key is accepted");
        Assert(LanShareNetwork.KeyProblem("bad key!") == "chars",
            "LAN key rejects spaces and punctuation");
        Assert(LanShareNetwork.KeyProblem("my-lan-key-2026") == null,
            "custom LAN key with letters, digits and dashes is valid");
        Assert(LanShareNetwork.KeyProblem(new string('a', LanShareNetwork.MaxKeyLength + 1)) ==
            "long", "oversized LAN key is rejected");
        Assert(!LanShareNetwork.ShouldPromptCredential("local", "local", true, false),
            "same local key with sharing on stays silent");
        Assert(!LanShareNetwork.ShouldPromptCredential("local", "old-key", true, false),
            "switching the LAN key back to local stays silent");
        Assert(!LanShareNetwork.ShouldPromptCredential("local", "local", false, true),
            "closing LAN sharing with local key stays silent");
        Assert(LanShareNetwork.ShouldPromptCredential("my-key", "my-key", false, true),
            "closing sharing with a non-local key prompts");
        Assert(LanShareNetwork.ShouldPromptCredential("local", "my-key", false, true),
            "closing a non-local share to local prompts");
        Assert(!LanShareNetwork.ShouldPromptCredential("local", "old-key", true, true),
            "opening sharing with a local key stays silent");
        Assert(LanShareNetwork.ShouldPromptCredential("my-key", "old-key", true, false),
            "changing to a non-local key prompts");
        Assert(LanShareNetwork.ShouldPromptCredential("my-key", "my-key", true, true),
            "enabling sharing with a non-local key prompts");
        Assert(!LanShareNetwork.ShouldPromptCredential("my-key", "my-key", true, false),
            "saving an unchanged non-local key stays silent");
        Assert(!LanShareNetwork.ShouldPromptCredential("my-key", "old-key", false, false),
            "saving a non-local key while sharing is off stays silent");
        Assert(LanShareNetwork.ChatPath == "/chat/completions", "LAN chat path");
        string host = LanShareNetwork.BaseUrl();
        if (!string.IsNullOrWhiteSpace(host))
        {
            Assert(host.StartsWith("http://", StringComparison.Ordinal) &&
                host.EndsWith(":8081/v1", StringComparison.Ordinal),
                "LAN base URL shape");
            Assert(LanShareNetwork.BaseUrl(9123).EndsWith(":9123/v1",
                    StringComparison.Ordinal),
                "LAN base URL follows the actual service port");
        }

        string prefs = Path.Combine(root, "control_prefs.ini");
        Directory.CreateDirectory(root);
        File.WriteAllLines(prefs, new[]
        {
            "lan_share=1",
            "lan_api_key=legacy-plain-key",
            "language=zh"
        });
        string warning;
        string loaded = LanCredentials.LoadFromPreferences(prefs, prefs, out warning);
        string migrated = File.ReadAllText(prefs);
        Assert(loaded == "legacy-plain-key",
            "Legacy plaintext API key is preserved after migration");
        Assert(migrated.Contains(LanCredentials.ProtectedKey + "=") &&
            !migrated.Contains("lan_api_key=legacy-plain-key"),
            "Legacy plaintext API key is replaced by a protected value: " + warning);
        Assert(LanCredentials.LoadFromPreferences(prefs, prefs, out warning) ==
            "legacy-plain-key", "Protected API key decrypts for the same Windows user");
        string protectedValue = LauncherStorage.ReadValue(prefs, LanCredentials.ProtectedKey);
        Assert(!string.IsNullOrWhiteSpace(protectedValue) &&
            !protectedValue.Contains("legacy-plain-key"),
            "Protected preference is not the plaintext key");
        File.WriteAllText(prefs, LanCredentials.ProtectedKey + "=not-base64\r\n");
        Assert(LanCredentials.LoadFromPreferences(prefs, prefs, out warning) == "" &&
            !string.IsNullOrWhiteSpace(warning),
            "Corrupt protected API key reports a decrypt warning");

        using (var pending = new LanShareForm(true, key, true, "fixture", 9123,
                   false, true))
        {
            Assert(!pending.StatusText.Contains("已确认对外监听") &&
                !pending.StatusText.Contains("listening on the LAN") &&
                !pending.HostCopyEnabled && !pending.KeyCopyEnabled,
                "LAN dialog does not present a reachable address when the running service is local-only");
            Assert(LayoutProblems(pending).Count == 0,
                "LAN pending-state dialog has no overlapping controls");
        }
        using (var stopped = new LanShareForm(true, key, false, "fixture", 9123,
                   false, false))
        {
            Assert(stopped.StatusText.Contains("待保存") ||
                stopped.StatusText.Contains("Pending"),
                "LAN dialog labels saved-but-not-running sharing as pending");
            Assert(!stopped.HostCopyEnabled,
                "A stopped service has no copyable LAN address");
        }
        using (var custom = new LanShareForm(true, "my-lan-key-2026", true, "fixture", 9123,
                   true, true))
        {
            Assert(custom.KeyText == "my-lan-key-2026" && custom.KeyValid,
                "LAN dialog accepts a custom API key");
            Assert(LayoutProblems(custom).Count == 0,
                "LAN custom-key dialog has no overlapping controls");
        }
        using (var invalid = new LanShareForm(true, "bad key", true, "fixture", 9123,
                   true, true))
        {
            Assert(!invalid.KeyValid && !invalid.SaveEnabled,
                "Invalid custom API key blocks saving");
        }
        using (var prepared = new LanShareForm(false, "my-lan-key-2026", true, "fixture", 9123,
                   false, true))
        {
            Assert(prepared.KeyValid && prepared.SaveEnabled,
                "Custom API key can be prepared while sharing stays off");
        }
        using (var preparedInvalid = new LanShareForm(false, "bad key!", true, "fixture", 9123,
                   false, true))
        {
            Assert(!preparedInvalid.SaveEnabled,
                "Invalid custom API key cannot be saved while sharing is off");
        }
    }

    private static void GpuChecks(string root)
    {
        var parsed = GpuInfo.Parse(
            "0, NVIDIA GeForce RTX 5070 Ti, 16303, 2310, 7, 41, 43.2, 300, 12.0\r\n" +
            "1, NVIDIA GeForce RTX 5070 Ti, 16303, 1100, 2, 35, 28.5, 300, 12.0");
        Assert(parsed.Count == 2 && parsed[0].Index == 0 && parsed[1].Index == 1,
            "nvidia-smi rows keep card indexes");
        Assert(Math.Abs(parsed[0].MemoryTotalMib - 16303) < 0.1 &&
            Math.Abs(parsed[1].Power - 28.5) < 0.1 && parsed[1].ComputeCapability == 12.0,
            "nvidia-smi rows parse memory, power and compute capability");

        var parsedUuid = GpuInfo.Parse(
            "1, GPU-12345678-1234-1234-1234-123456789abc, NVIDIA GeForce RTX 5070 Ti, " +
            "16303, 2310, 7, 41, 43.2, 300, 12.0, 00000000:02:00.0");
        Assert(parsedUuid.Count == 1 && parsedUuid[0].Index == 1 &&
            parsedUuid[0].Uuid == "GPU-12345678-1234-1234-1234-123456789abc" &&
            parsedUuid[0].PciBus == "00000000:02:00.0" &&
            parsedUuid[0].ComputeCapability == 12.0,
            "nvidia-smi rows keep the GPU UUID and PCI address");

        var dialogGpus = new List<GpuReading>
        {
            new GpuReading
            {
                Index = 0, TaskManagerIndex = 0,
                Uuid = "GPU-00000000-0000-0000-0000-000000000000",
                PciBus = "00000000:01:00.0",
                Name = "NVIDIA GeForce RTX 5070 Ti",
                MemoryTotalMib = 16303, ComputeCapability = 12.0
            },
            new GpuReading
            {
                Index = 1, TaskManagerIndex = 1,
                Uuid = "GPU-11111111-1111-1111-1111-111111111111",
                PciBus = "00000000:02:00.0",
                Name = "NVIDIA GeForce RTX 5070 Ti",
                MemoryTotalMib = 16303, ComputeCapability = 12.0
            }
        };
        using (var dialog = new GpuConfigForm(dialogGpus, new[] { 0, 1 },
                   new BasaltModelInfo { Valid = true, Architecture = "qwen4exp" }))
        {
            List<string> layoutProblems = dialog.LayoutProblems();
            Assert(layoutProblems.Count == 0,
                "GPU dialog has no overlapping or cramped controls: " +
                string.Join("; ", layoutProblems.ToArray()));
            Assert(dialog.BuildSelection().Count == 2,
                "two-card peer selection can keep both GPUs enabled");
            Assert(dialog.SelectedUuids.Count == 2 &&
                dialog.SelectedUuids[0] == dialogGpus[0].Uuid,
                "GPU selection returns stable UUID identities");
            Assert(dialog.KeyboardNavigationReady(),
                "GPU dialog buttons are reachable by keyboard");
        }

        using (var singleDialog = new GpuConfigForm(new[] { dialogGpus[0] }, null,
                   new BasaltModelInfo { Valid = true, Architecture = "qwen4exp" }))
        {
            Assert(singleDialog.BuildSelection().Count == 1,
                "single-GPU selection stays enabled");
            Assert(singleDialog.LayoutProblems().Count == 0,
                "single-GPU dialog has no overlapping controls");
            Assert(singleDialog.KeyboardNavigationReady(),
                "single-GPU dialog keeps keyboard focus chain");
        }

        using (var reversed = new GpuConfigForm(dialogGpus, new[] { 1, 0 },
                   new BasaltModelInfo { Valid = true, Architecture = "qwen4exp" }))
        {
            List<int> ordered = reversed.BuildSelection();
            Assert(ordered.Count == 2 && ordered[0] == 1,
                "the saved first card remains the chosen main card");
        }

        var roleInfo = new BasaltModelInfo { Valid = true, Architecture = "qwen4exp" };
        using (var roles = new GpuConfigForm(dialogGpus, new[] { 0, 1 }, roleInfo))
        {
            roles.SuppressRoleConfirmation = true;
            Assert(roles.RoleSelected(0, "main") && roles.RoleSelected(1, "peer"),
                "two-card dialog starts with one main and one peer");
            roles.ActivateRole(1, "main");
            List<int> swapped = roles.BuildSelection();
            Assert(swapped.Count == 2 && swapped[0] == 1 && swapped[1] == 0,
                "choosing main on the peer swaps the two roles atomically");
            Assert(roles.SelectedUuids.Count == 2 &&
                roles.SelectedUuids[0] == dialogGpus[1].Uuid,
                "role swap persists the new main UUID first");
            roles.ActivateRole(1, "peer");
            Assert(roles.MainCardIndex == 0 && roles.PeerCardIndex == 1,
                "choosing peer on the main swaps back without dropping either card");
            roles.ActivateRole(0, "off");
            List<int> promoted = roles.BuildSelection();
            Assert(promoted.Count == 1 && promoted[0] == 1 &&
                roles.MainCardIndex == 1 && roles.PeerCardIndex == -1,
                "stopping the main promotes its eligible peer");
            Assert(roles.RoleEnabled(1, "off"),
                "a second eligible card can take over when the main is stopped");
            roles.ActivateRole(1, "off");
            List<int> switched = roles.BuildSelection();
            Assert(switched.Count == 1 && switched[0] == 0 &&
                roles.MainCardIndex == 0 && roles.PeerCardIndex == -1,
                "stopping the remaining main promotes the other eligible card");
        }

        using (var singleDialog = new GpuConfigForm(new[] { dialogGpus[0] }, null,
                   new BasaltModelInfo { Valid = true, Architecture = "qwen4exp" }))
        {
            Assert(!singleDialog.RoleEnabled(0, "off"),
                "a single available card cannot be stopped");
        }

        using (var restricted = new GpuConfigForm(dialogGpus, new[] { 1 }, roleInfo,
                   GpuDeviceView.Create(dialogGpus, "1")))
        {
            Assert(restricted.BuildSelection().Count == 1 &&
                restricted.BuildSelection()[0] == 1 &&
                !restricted.RoleEnabled(0, "main"),
                "a card hidden by CUDA_VISIBLE_DEVICES cannot become main");
            Assert(restricted.LayoutProblems().Count == 0,
                "restricted CUDA view keeps the dialog unclipped");
        }

        var orderedView = GpuDeviceView.Create(dialogGpus,
            dialogGpus[1].Uuid + "," + dialogGpus[0].Uuid);
        Assert(orderedView.Visible.Count == 2 &&
            orderedView.OrdinalOf(dialogGpus[1]) == 0 &&
            orderedView.OrdinalOf(dialogGpus[0]) == 1,
            "CUDA_VISIBLE_DEVICES UUID order maps to engine ordinals");
        var hiddenView = GpuDeviceView.Create(dialogGpus, "-1");
        Assert(hiddenView.NoDevices && hiddenView.Visible.Count == 0,
            "CUDA_VISIBLE_DEVICES=-1 exposes no device");
        var partialView = GpuDeviceView.Create(dialogGpus, "1");
        Assert(partialView.Visible.Count == 1 &&
            partialView.OrdinalOf(dialogGpus[1]) == 0 &&
            !partialView.Contains(dialogGpus[0]),
            "a partial CUDA view exposes only the requested physical card");
        var invalidView = GpuDeviceView.Create(dialogGpus, "0,99");
        Assert(invalidView.Invalid &&
            invalidView.Visible.Count == 1 &&
            invalidView.OrdinalOf(dialogGpus[0]) == 0,
            "unknown CUDA_VISIBLE_DEVICES entries are reported without losing known cards");

        var eightGpus = new List<GpuReading>();
        for (int i = 0; i < 8; i++)
        {
            eightGpus.Add(new GpuReading
            {
                Index = i,
                TaskManagerIndex = i,
                Uuid = "GPU-00000000-0000-0000-0000-" + i.ToString("000000000000"),
                PciBus = "00000000:" + (i + 1).ToString("00") + ":00.0",
                Name = "NVIDIA GeForce RTX 5070 Ti",
                MemoryTotalMib = 16303,
                ComputeCapability = 12.0
            });
        }
        using (var many = new GpuConfigForm(eightGpus, null,
                   new BasaltModelInfo { Valid = true, Architecture = "qwen4exp" }))
        {
            Assert(many.BuildSelection().Count == 2,
                "eight compatible cards still select at most two");
            Assert(many.LayoutProblems().Count == 0,
                "eight-card dialog keeps rows and buttons unclipped: " +
                string.Join("; ", many.LayoutProblems().ToArray()));
            Assert(many.ClientSize.Height <= 560,
                "eight-card dialog fits a short work area: " + many.ClientSize.Height);
            Assert(many.KeyboardNavigationReady(),
                "eight-card dialog keeps keyboard focus chain");
            many.SuppressRoleConfirmation = true;
            many.ActivateRole(2, "peer");
            List<int> thirdPeer = many.BuildSelection();
            Assert(thirdPeer.Count == 2 && thirdPeer[0] == 0 && thirdPeer[1] == 2,
                "a third card replaces the peer instead of selecting three cards");
            many.ActivateRole(2, "main");
            List<int> thirdMain = many.BuildSelection();
            Assert(thirdMain.Count == 2 && thirdMain[0] == 2 && thirdMain[1] == 0,
                "a third card made main keeps the old main as peer and never selects three");
        }

        var unknownPeers = new List<GpuReading>
        {
            new GpuReading { Index = 0, Uuid = "GPU-0", Name = "RTX 5070 Ti",
                ComputeCapability = 12.0 },
            new GpuReading { Index = 1, Uuid = "GPU-1", Name = "Unknown",
                ComputeCapability = -1 },
            new GpuReading { Index = 2, Uuid = "GPU-2", Name = "RTX 5070 Ti",
                ComputeCapability = 12.0 }
        };
        List<int> autoUnknown = GpuInfo.AutomaticCards(
            new BasaltModelInfo { Valid = true, Architecture = "qwen4exp" }, unknownPeers);
        Assert(autoUnknown.Count == 2 && autoUnknown[0] == 0 && autoUnknown[1] == 2,
            "automatic selection never mixes an unverified card into peer mode");

        Directory.CreateDirectory(root);
        string qwen = CreateModel(Path.Combine(root, "models", "qwen.basalt"),
            "qwen4exp", 262144, true, true, true);
        SetupWizardForm.EnsureConfigs(root, qwen, "qwen");
        string dual = LauncherConfig.ForLaunch(root, "basalt_config_1m.json", qwen, "qwen",
            8081, false, new[] { 0, 1 });
        var dualEntry = (Dictionary<string, object>)((IList)LauncherConfig.Read(dual)["models"])[0];
        Assert(Equals(dualEntry["gpu"], "0,1") && Equals(dualEntry["gpu-mode"], "peer"),
            "A peer model launches on both cards");
        var pairDoc = LauncherConfig.DocumentForLaunch(root, "basalt_config_1m.json", qwen, "qwen",
            8081, false, new[] { 1, 0 }, false, 768);
        var pairFlags = new StringBuilder();
        ControlForm.AppendPlanFlags(pairFlags, pairDoc);
        Assert(Convert.ToInt32(LauncherConfig.Section(pairDoc, "engine")["peer-reserve-mib"]) == 768 &&
            pairFlags.ToString().Contains("--peer-reserve-mib \"768\""), "Peer reserve reaches GPU preflight");
        var manual = LauncherConfig.Read(Path.Combine(root, "basalt_config_1m.json"));
        LauncherConfig.Section(manual, "engine")["peer-reserve-mib"] = 1408;
        LauncherConfig.Write(Path.Combine(root, "manual-peer.json"), LauncherConfig.Serialize(manual));
        var manualPair = LauncherConfig.DocumentForLaunch(root, "manual-peer.json", qwen, "qwen",
            8081, false, new[] { 1, 0 }, false, 768);
        var manualSingle = LauncherConfig.DocumentForLaunch(root, "manual-peer.json", qwen, "qwen",
            8081, false, new[] { 0 });
        Assert(Convert.ToInt32(LauncherConfig.Section(manualPair, "engine")["peer-reserve-mib"]) == 1408 &&
            !LauncherConfig.Section(manualSingle, "engine").ContainsKey("peer-reserve-mib"),
            "Explicit peer reserve survives on dual GPU only");

        string capped = LauncherConfig.ForLaunch(root, "basalt_config_1m.json", qwen, "qwen",
            8081, false, new[] { 2, 0, 1 });
        var cappedEntry = (Dictionary<string, object>)((IList)LauncherConfig.Read(capped)["models"])[0];
        Assert(Equals(cappedEntry["gpu"], "2,0"),
            "The final JSON never silently grows past the two visible slots");

        string mx = CreateModel(Path.Combine(root, "models", "qwen-mxfp8.basalt"),
            "qwen4exp", 262144, true, true, true, "mxfp8");
        BasaltModelInfo mxInfo = BasaltModelInspector.Inspect(mx);
        Assert(BasaltModelInspector.HasMxfp8Experts(mxInfo) &&
            GpuInfo.SelectionLimit(mxInfo) == 1,
            "MXFP8 expert packs are detected and limited to one card");
        string mxLaunch = LauncherConfig.ForLaunch(root, "basalt_config_1m.json", mx, "mx",
            8081, false, new[] { 0, 1 });
        var mxEntry = (Dictionary<string, object>)((IList)LauncherConfig.Read(mxLaunch)["models"])[0];
        Assert(Equals(mxEntry["gpu"], "0") && !mxEntry.ContainsKey("gpu-mode"),
            "An MXFP8 pack drops peer mode and its gpu-mode field");
        using (var mxDialog = new GpuConfigForm(dialogGpus, new[] { 0, 1 }, mxInfo))
        {
            Assert(mxDialog.BuildSelection().Count == 1,
                "MXFP8 dialog keeps one main card even when two are selected");
            Assert(mxDialog.LayoutProblems().Count == 0,
                "MXFP8 dialog keeps the reserved second slot without overlap");
        }

        string future = CreateModel(Path.Combine(root, "models", "future.basalt"),
            "futurearch", 131072, false, false, false);
        string futureLaunch = LauncherConfig.ForLaunch(root, "basalt_config_1m.json", future,
            "future", 8081, false, new[] { 0 });
        var futureEntry = (Dictionary<string, object>)
            ((IList)LauncherConfig.Read(futureLaunch)["models"])[0];
        Assert(Equals(futureEntry["gpu"], "0") && !futureEntry.ContainsKey("gpu-mode"),
            "An unknown architecture never inherits a stale peer mode");

        string singleOnly = CreateModel(Path.Combine(root, "models", "qwen36.basalt"),
            "qwen35moe", 131072, true, true, false);
        string single = LauncherConfig.ForLaunch(root, "basalt_config_1m.json", singleOnly, "q36",
            8081, false, new[] { 0, 1 });
        var singleEntry = (Dictionary<string, object>)((IList)LauncherConfig.Read(single)["models"])[0];
        Assert(Equals(singleEntry["gpu"], "0") && !singleEntry.ContainsKey("gpu-mode"),
            "A one-card model drops a stale peer selection (gpu=" +
            Convert.ToString(singleEntry["gpu"]) + ", mode=" +
            (singleEntry.ContainsKey("gpu-mode") ? Convert.ToString(singleEntry["gpu-mode"]) : "none") + ")");

        // The preflight whitelist must cover every plan-stage launch flag and
        // leave serve-stage keys out (verified against basalt 0.7.3 --gpu-plan:
        // --draft-experts, --vision <value> and --fit-max-tokens are refused).
        string[] planFlags = { "vram-reserve-mib", "max-running", "pool-workers", "drafter",
            "mtp-max-t", "mtp-window", "ple-inflight", "conversation-cache-mib",
            "conversation-cache-slots", "conversation-cache-min-free-mib" };
        foreach (string flag in planFlags)
        {
            Assert(ControlForm.IsPlanFlag(flag), "Preflight rehearses --" + flag);
        }
        Assert(!ControlForm.IsPlanFlag("draft-experts") && !ControlForm.IsPlanFlag("vision") &&
            !ControlForm.IsPlanFlag("fit-max-tokens") &&
            !ControlForm.IsPlanFlag("conversation-cache-dir"),
            "Serve-stage keys stay out of the GPU preflight");
        var syntheticPlan = new Dictionary<string, object>
        {
            { "models", new List<object> { new Dictionary<string, object> {
                { "kv", "nvfp4" }, { "max-running", 2 }, { "drafter", "mtp" },
                { "mtp-window", 32768 }, { "draft-experts", 128 }, { "vision", "dynamic" },
                { "fit-max-tokens", true } } } },
            { "engine", new Dictionary<string, object> {
                { "vram-reserve-mib", 1024 }, { "pool-workers", 8 }, { "ple-inflight", 256 },
                { "conversation-cache-mib", 1024 }, { "conversation-cache-slots", 4 },
                { "conversation-cache-min-free-mib", 2560 }, { "mtp-max-t", 8 } } }
        };
        var planArgs = new StringBuilder();
        ControlForm.AppendPlanFlags(planArgs, syntheticPlan);
        string planText = planArgs.ToString();
        Assert(planText.Contains("--max-running \"2\"") &&
            planText.Contains("--drafter \"mtp\"") &&
            planText.Contains("--mtp-window \"32768\"") &&
            planText.Contains("--mtp-max-t \"8\"") &&
            planText.Contains("--vram-reserve-mib \"1024\"") &&
            planText.Contains("--pool-workers \"8\"") &&
            planText.Contains("--ple-inflight \"256\"") &&
            planText.Contains("--conversation-cache-mib \"1024\"") &&
            planText.Contains("--conversation-cache-slots \"4\"") &&
            planText.Contains("--conversation-cache-min-free-mib \"2560\""),
            "Preflight passes every plan-stage tuning flag: " + planText);
        Assert(!planText.Contains("draft-experts") && !planText.Contains("--vision") &&
            !planText.Contains("fit-max-tokens"),
            "Preflight omits serve-stage keys the plan parser rejects");
    }

    private static void DiagnosticsChecks(string root)
    {
        Directory.CreateDirectory(root);
        string redacted = DiagnosticsLog.Redact(
            "api_key=abc123 token=zzz Bearer qqq https://user:pass@example.com/x " +
            "sk-ABCDEFGHIJKLMNOPQRSTUV hf_ABCDEFGHIJKLMNOPQRSTUV " +
            "github_pat_ABCDEFGHIJKLMNOPQRSTUV");
        Assert(redacted.IndexOf("abc123") < 0 && redacted.IndexOf("zzz") < 0 &&
            redacted.IndexOf("pass@") < 0 &&
            redacted.IndexOf("sk-ABCDEF", StringComparison.Ordinal) < 0 &&
            redacted.IndexOf("hf_ABCDEF", StringComparison.Ordinal) < 0 &&
            redacted.IndexOf("github_pat_ABCDEF", StringComparison.Ordinal) < 0,
            "Diagnostics redacts keys, bearers, URL passwords and token forms: " + redacted);

        string sample =
            "[2026-12-11 10:11:12.123] ERROR  env.install  op=fixture-op\r\n" +
            "  operation: 安装 Basalt 环境\r\n" +
            "  stage: 下载显卡加速组件\r\n" +
            "  source: mirrors.tuna.tsinghua.edu.cn\r\n" +
            "  code: Timeout\r\n" +
            "  message: 连接下载服务器超时\r\n" +
            "  detail:\r\n" +
            "    第一行详情\r\n" +
            "    第二行详情\r\n" +
            "  stack:\r\n" +
            "    at BasaltLauncher.RuntimeEnvironment.Install()\r\n\r\n";
        var parsed = DiagnosticsLog.ParseEntries(sample);
        Assert(parsed.Count == 1, "One diagnostics block parses into one log row");
        Assert(parsed[0].Level == "ERROR" && parsed[0].Area == "env.install" &&
            parsed[0].OperationId == "fixture-op" &&
            parsed[0].Operation == "安装 Basalt 环境" &&
            parsed[0].Stage == "下载显卡加速组件" &&
            parsed[0].Code == "Timeout" &&
            parsed[0].TimeUtc != DateTime.MinValue &&
            parsed[0].Detail.IndexOf("第二行详情", StringComparison.Ordinal) >= 0 &&
            parsed[0].Stack.IndexOf("RuntimeEnvironment.Install", StringComparison.Ordinal) >= 0,
            "Diagnostics table keeps every field, detail line and stack");

        bool original = DownloadMirrors.PreferOfficial;
        try
        {
            DownloadMirrors.PreferOfficial = false;
            foreach (var model in ModelCatalog.Entries)
            {
                var sources = DownloadMirrors.Model(model);
                string path = model.Repository + "/resolve/" + model.Revision + "/" + model.FileName;
                Assert(sources.Count == 2 && sources[0].Mirror && !sources[1].Mirror &&
                    sources[0].Url == DownloadMirrors.HfMirror + path &&
                    sources[1].Url == DownloadMirrors.HfOfficial + path,
                    "Both sources pin the same model, mirror first: " + model.Key);
            }
            var auto = DownloadMirrors.PypiIndexes();
            Assert(auto.Count == 3 && auto[0].Mirror && auto[1].Mirror &&
                auto[2].Url == DownloadMirrors.OfficialPypiIndex,
                "Automatic source prefers domestic mirrors and keeps the official fallback");
            Assert(DownloadMirrors.UvWheel("packages/x", "https://example/uv.whl").Count == 2,
                "uv wheel tries the mirror before the official host");
            Assert(DownloadMirrors.GitHub("https://github.com/x", "GitHub").Count == 1,
                "Engine packages only use the verified GitHub source");
            var cudaIndexes = DownloadMirrors.CudaPypiIndexes();
            Assert(cudaIndexes.Count == 6 &&
                cudaIndexes[0].Url == DownloadMirrors.UstcPypiIndex &&
                cudaIndexes[1].Url == DownloadMirrors.AliyunPypiIndex &&
                cudaIndexes[2].Url == DownloadMirrors.TencentPypiIndex &&
                cudaIndexes[3].Url == DownloadMirrors.HuaweiPypiIndex &&
                cudaIndexes[4].Url == DownloadMirrors.NvidiaPypiIndex &&
                cudaIndexes[5].Url == DownloadMirrors.OfficialPypiIndex,
                "CUDA uses verified domestic mirrors, NVIDIA's index and official PyPI");
            Assert(cudaIndexes[0].Url != DownloadMirrors.TunaPypiIndex &&
                cudaIndexes[1].Url != DownloadMirrors.TunaPypiIndex &&
                cudaIndexes[2].Url != DownloadMirrors.TunaPypiIndex,
                "CUDA avoids the TUNA package path that rejects NVIDIA wheels");
            var vc = DownloadMirrors.VcRedist();
            Assert(vc.Count == 2 && !vc[0].Mirror && !vc[1].Mirror &&
                vc[0].Url.StartsWith("https://aka.ms/", StringComparison.Ordinal) &&
                vc[1].Url.StartsWith("https://aka.ms/", StringComparison.Ordinal),
                "VC++ uses two Microsoft-owned fallback endpoints, not repacks");

            DownloadMirrors.PreferOfficial = true;
            var official = DownloadMirrors.PypiIndexes();
            Assert(official.Count == 1 && !official[0].Mirror &&
                DownloadMirrors.UvWheel("packages/x", "https://example/uv.whl").Count == 1,
                "Official-only mode never uses a mirror");
            var officialCuda = DownloadMirrors.CudaPypiIndexes();
            Assert(officialCuda.Count == 1 && !officialCuda[0].Mirror &&
                officialCuda[0].Url == DownloadMirrors.OfficialPypiIndex,
                "Official-only CUDA mode never uses a mirror or NVIDIA index");
        }
        finally
        {
            DownloadMirrors.PreferOfficial = original;
        }

        var tracker = new SetupProgressTracker();
        tracker.SetRange(0, 100);
        int last = 0;
        for (int step = 1; step <= SetupSteps.Count; step++)
        {
            SetupProgressSnapshot snapshot = tracker.Apply(new SetupProgressUpdate
            {
                Step = step,
                SubProgress = 1
            });
            Assert(snapshot.Percent >= last, "Progress never moves backwards");
            last = snapshot.Percent;
            if (step < SetupSteps.Count)
            {
                Assert(snapshot.Percent < 100, "Progress stays below 100 before the last step");
            }
        }
        Assert(last == 100, "The last step reaches exactly 100");
        Assert(tracker.Apply(new SetupProgressUpdate { Step = 3, SubProgress = 0 }).Percent >= last,
            "A late lower step cannot reduce the bar");

        var sliced = new SetupProgressTracker();
        sliced.SetRange(26, 74);
        SetupProgressSnapshot middle = sliced.Apply(new SetupProgressUpdate
        {
            Step = 5,
            SubProgress = 0.5
        });
        Assert(middle.Percent > 26 && middle.Percent < 100,
            "Online setup maps environment steps into the 26-100 range");
        SetupProgressSnapshot failed = sliced.Fail(6, "测试失败");
        Assert(failed.Failed && failed.Percent == middle.Percent,
            "A failure keeps the percentage reached at that moment");
        sliced.Complete();
        Assert(sliced.Snapshot().Percent == 100, "Complete reaches exactly 100");

        InstallFailure cuda = InstallFailureClassifier.Classify(
            new SetupException(InstallFailureKind.CudaLoad, SetupStage.Cuda, "load", null),
            SetupStage.Check);
        Assert(cuda.PopupText == "安装 CUDA 组件时，CUDA 库无法加载。",
            "CUDA failure uses a short stage sentence: " + cuda.PopupText);
        InstallFailure timeout = InstallFailureClassifier.Classify(
            new WebException("t", WebExceptionStatus.Timeout), SetupStage.Dependencies);
        Assert(timeout.Kind == InstallFailureKind.DownloadTimeout &&
            timeout.PopupText == "下载 Python 依赖时，连接下载服务器超时。",
            "Timeout names the failed stage: " + timeout.PopupText);
        InstallFailure missing = InstallFailureClassifier.Classify(
            new SetupException(InstallFailureKind.MissingFiles, SetupStage.Check, "x", null),
            SetupStage.Check);
        Assert(missing.PopupText.IndexOf("requirements.txt", StringComparison.Ordinal) >= 0,
            "Missing files explain what is absent: " + missing.PopupText);
        InstallFailure corrupt = InstallFailureClassifier.Classify(
            new SetupException(InstallFailureKind.CorruptEnvironment, SetupStage.Python, "x", null),
            SetupStage.Check);
        Assert(corrupt.PopupText == "Python 环境缺少必要文件，需要修复。",
            "Corrupt environment uses the required short sentence");

        var monitor = new DownloadSpeedMonitor();
        monitor.Reset(0);
        Assert(monitor.Evaluate(true, true) == DownloadSlowState.Measuring,
            "Slow state waits for a measurement window");
        Assert(monitor.Evaluate(false, true) == DownloadSlowState.Unknown,
            "No reminder when nothing is downloading");
        long bytes = 0;
        for (int i = 0; i < 22; i++)
        {
            Thread.Sleep(300);
            bytes += 1024;
            monitor.Report(bytes);
        }
        Assert(monitor.Evaluate(true, true) == DownloadSlowState.Slow,
            "A link below 200 KB/s is flagged after six seconds");
        for (int i = 0; i < 6; i++)
        {
            Thread.Sleep(120);
            bytes += 2 * 1024 * 1024;
            monitor.Report(bytes);
        }
        Assert(monitor.Evaluate(true, true) == DownloadSlowState.Normal,
            "The reminder clears once the speed recovers");

        DownloadFallback(root);
        ModelInstallChecks(Path.Combine(root, "model-install"));
    }

    private static void ModelInstallChecks(string root)
    {
        var pack = ModelCatalog.All[0].Snapshot();
        string folder = Path.Combine(root, "models");
        Directory.CreateDirectory(folder);
        string target = pack.FullPath(folder);
        string staged = target + "." + pack.Revision + ".download";
        var progress = new Progress<ModelDownloadProgress>();
        CreateModel(staged, "gemma4", 131072, true, false, false);
        pack.Length = new FileInfo(staged).Length;
        pack.Digest = RuntimeEnvironment.Hash(staged);
        ModelDownload.Fetch(pack, folder, CancellationToken.None, progress, false);
        Assert(SetupWizardForm.ScanModels(root).Exists(m => m.Path == target),
            "A newly installed pack appears in the setup wizard");
        string previous = pack.Digest;
        File.WriteAllText(staged, "Not a model");
        pack.Length = new FileInfo(staged).Length;
        pack.Digest = RuntimeEnvironment.Hash(staged);
        bool rejected = false;
        try { ModelDownload.Fetch(pack, folder, CancellationToken.None, progress, true); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected && RuntimeEnvironment.Hash(target) == previous,
            "Even a matching digest must not install an invalid pack over a working one");
        CreateModel(staged, "gemma4", 262144, true, false, false);
        pack.Length = new FileInfo(staged).Length;
        pack.Digest = RuntimeEnvironment.Hash(staged);
        ModelDownload.Fetch(pack, folder, CancellationToken.None, progress, true);
        string[] backups = Directory.GetFiles(folder, pack.FileName + ".previous-*");
        Assert(backups.Length == 1 && RuntimeEnvironment.Hash(backups[0]) == previous &&
            RuntimeEnvironment.Hash(target) == pack.Digest && SetupWizardForm.ScanModels(root).Count == 1,
            "Verified update keeps a backup and exposes only the installed pack");
    }

    private static void DownloadFallback(string root)
    {
        byte[] payload = Encoding.UTF8.GetBytes("basalt download fixture");
        string hash;
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            var text = new StringBuilder();
            foreach (byte value in sha.ComputeHash(payload)) text.Append(value.ToString("x2"));
            hash = text.ToString();
        }

        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
        listener.Start();
        bool stop = false;
        var worker = new Thread(delegate()
        {
            while (!stop)
            {
                HttpListenerContext context;
                try { context = listener.GetContext(); }
                catch { return; }
                try
                {
                    if (context.Request.Url.AbsolutePath == "/redirect")
                    {
                        context.Response.StatusCode = 308;
                        context.Response.RedirectLocation = "/cdn";
                    }
                    else if (context.Request.Url.AbsolutePath == "/cdn" &&
                        context.Request.Headers["Range"] == "bytes=4-")
                    {
                        context.Response.StatusCode = 206;
                        context.Response.AddHeader("Content-Range", "bytes 4-" +
                            (payload.Length - 1) + "/" + payload.Length);
                        context.Response.ContentLength64 = payload.Length - 4;
                        context.Response.OutputStream.Write(payload, 4, payload.Length - 4);
                    }
                    else if (context.Request.Url.AbsolutePath == "/good")
                    {
                        context.Response.StatusCode = 200;
                        context.Response.ContentLength64 = payload.Length;
                        context.Response.OutputStream.Write(payload, 0, payload.Length);
                    }
                    else
                    {
                        context.Response.StatusCode = 404;
                    }
                }
                catch
                {
                }
                finally
                {
                    try { context.Response.Close(); } catch { }
                }
            }
        });
        worker.IsBackground = true;
        worker.Start();
        try
        {
            string target = Path.Combine(root, "file.bin");
            File.WriteAllBytes(target + ".part", new byte[] { payload[0], payload[1], payload[2], payload[3] });
            File.WriteAllText(target + ".part.meta", "sha256=" + hash + Environment.NewLine +
                "length=" + payload.Length);
            var resumed = FileDownloader.Download(new[] {
                new DownloadEndpoint("国内镜像", "http://127.0.0.1:" + port + "/redirect", true)
            }, target, hash, payload.Length, CancellationToken.None, null);
            Assert(resumed.Mirror && RuntimeEnvironment.Hash(target) == hash,
                "HTTP 308 preserves Range and verifies the reassembled file");
            var endpoints = new List<DownloadEndpoint>
            {
                new DownloadEndpoint("国内镜像", "http://127.0.0.1:" + port + "/missing", true),
                new DownloadEndpoint("官方源", "http://127.0.0.1:" + port + "/good", false)
            };
            DownloadOutcome outcome = FileDownloader.Download(endpoints, target, hash,
                payload.Length, CancellationToken.None, null);
            Assert(!outcome.Mirror && outcome.SourceName == "官方源" &&
                File.ReadAllBytes(target).Length == payload.Length,
                "Download falls back to the official source");
            Assert(outcome.Attempts.Count == 1 &&
                outcome.Attempts[0].IndexOf("404", StringComparison.Ordinal) >= 0,
                "Fallback records why the mirror failed: " +
                string.Join("; ", outcome.Attempts.ToArray()));

            int validated = 0;
            var verifiedEndpoints = new List<DownloadEndpoint>
            {
                new DownloadEndpoint("主官方源", "http://127.0.0.1:" + port + "/good", false),
                new DownloadEndpoint("备用官方源", "http://127.0.0.1:" + port + "/good", false)
            };
            DownloadOutcome verified = FileDownloader.Download(verifiedEndpoints, target, hash,
                payload.Length, CancellationToken.None, null,
                delegate(string path)
                {
                    validated++;
                    return validated > 1;
                });
            Assert(verified.SourceName == "备用官方源" && validated == 2,
                "A file that fails post-download validation falls back to the next official source");

            string bad = Path.Combine(root, "bad.bin");
            bool rejected = false;
            try
            {
                FileDownloader.Download(
                    new List<DownloadEndpoint> { endpoints[1] }, bad, new string('0', 64),
                    payload.Length, CancellationToken.None, null);
            }
            catch (DownloadFailedException ex)
            {
                rejected = ex.Attempts.Count == 1 &&
                    ex.Attempts[0].IndexOf("校验", StringComparison.Ordinal) >= 0;
            }
            Assert(rejected, "A hash mismatch is rejected and the bad file is deleted");
        }
        finally
        {
            stop = true;
            try { listener.Stop(); } catch { }
            worker.Join(2000);
        }
    }

    private static void UpdateDownloadChecks(string root)
    {
        Directory.CreateDirectory(root);
        byte[] payload = new byte[512 * 1024];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 31 + 7);
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
        listener.Start();
        int requests = 0;
        int resumedAt = -1;
        bool stop = false;
        int split = payload.Length / 2;
        var worker = new Thread(delegate()
        {
            while (!stop)
            {
                HttpListenerContext context;
                try { context = listener.GetContext(); }
                catch { return; }
                try
                {
                    string range = context.Request.Headers["Range"] ?? "";
                    if (requests == 0)
                    {
                        // Drop the first attempt halfway, like a GitHub CDN EOF.
                        requests++;
                        context.Response.StatusCode = 200;
                        context.Response.ContentLength64 = payload.Length;
                        context.Response.OutputStream.Write(payload, 0, split);
                        context.Response.OutputStream.Flush();
                        context.Response.Abort();
                        continue;
                    }
                    int offset = -1;
                    if (range.StartsWith("bytes=", StringComparison.Ordinal) &&
                        range.EndsWith("-", StringComparison.Ordinal))
                    {
                        int.TryParse(range.Substring(6, range.Length - 7), out offset);
                    }
                    if (offset > 0 && offset < payload.Length)
                    {
                        resumedAt = offset;
                        context.Response.StatusCode = 206;
                        context.Response.AddHeader("Content-Range",
                            "bytes " + offset + "-" + (payload.Length - 1) + "/" + payload.Length);
                        context.Response.ContentLength64 = payload.Length - offset;
                        context.Response.OutputStream.Write(payload, offset, payload.Length - offset);
                    }
                    else
                    {
                        context.Response.StatusCode = 200;
                        context.Response.ContentLength64 = payload.Length;
                        context.Response.OutputStream.Write(payload, 0, payload.Length);
                    }
                    requests++;
                }
                catch
                {
                }
                finally
                {
                    try { context.Response.Close(); } catch { }
                }
            }
        });
        worker.IsBackground = true;
        worker.Start();
        try
        {
            string target = Path.Combine(root, "update.zip");
            int lastPercent = -1;
            Exception failure = null;
            try
            {
                BasaltUpdater.DownloadFile("http://127.0.0.1:" + port + "/asset", target,
                    delegate(int percent, long received, long total) { lastPercent = percent; },
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            string expected = Path.Combine(root, "expected.bin");
            File.WriteAllBytes(expected, payload);
            Assert(failure == null && File.Exists(target) &&
                RuntimeEnvironment.Hash(target) == RuntimeEnvironment.Hash(expected),
                "Interrupted update download resumes and completes: " +
                (failure == null ? "content mismatch" : failure.ToString()));
            Assert(resumedAt > 0 && resumedAt <= split && requests == 2 && lastPercent == 100,
                "Resume sends Range for the remaining bytes and reports 100% (resumedAt=" +
                resumedAt + ", requests=" + requests + ", percent=" + lastPercent + ")");
        }
        finally
        {
            stop = true;
            try { listener.Stop(); } catch { }
            worker.Join(2000);
        }
    }

    private static void UpdateNoticeLinkChecks()
    {
        Assert(BasaltUpdateChecker.IsReleaseTagUrl(
            BasaltUpdateChecker.RepositoryUrl + "/releases/tag/" + Uri.EscapeDataString("v0.8.0-test.vmm1")),
            "Basalt notice links are routed to the in-app update flow");
        Assert(!BasaltUpdateChecker.IsReleaseTagUrl(
            "https://github.com/BasaltLauncher/Basalt-Control-Panel/releases/tag/v3.1.16") &&
            !BasaltUpdateChecker.IsReleaseTagUrl(null) &&
            !BasaltUpdateChecker.IsReleaseTagUrl("models"),
            "Console and model links keep their own handlers");

        Assert(SetupWizardForm.BuildBrowserArguments("--single-argument %1",
                "file:///C:/guide.html") == "--single-argument \"file:///C:/guide.html\"",
            "Default-browser command substitutes the quoted URL for %1");
        Assert(SetupWizardForm.BuildBrowserArguments("", "https://example.com") ==
            "\"https://example.com\"",
            "Default-browser command without a placeholder appends the quoted URL");
        string browserExe;
        string browserArgs;
        if (SetupWizardForm.TryResolveDefaultBrowserCommand(out browserExe, out browserArgs))
        {
            Assert(File.Exists(browserExe),
                "Resolved default web browser exists: " + browserExe);
        }
    }

    private static void UpdateSourceFallbackChecks()
    {
        Assert(RuntimeEnvironment.ShouldTryNextIndex(
            "Because foo was not found in the package registry and you require foo==1.0"),
            "Missing package on a domestic mirror falls through to the next index");
        Assert(RuntimeEnvironment.ShouldTryNextIndex(
            "Because there is no version of numpy==2.5.3 and you require numpy==2.5.3"),
            "Missing pinned version on a mirror falls through to the next index");
        Assert(RuntimeEnvironment.ShouldTryNextIndex("error sending request for url"),
            "Network failures still fall through to the next index");
        Assert(!RuntimeEnvironment.ShouldTryNextIndex(
            "error: Failed to parse `pyproject.toml`\n  TOML parse error"),
            "Invalid project files fail immediately instead of retrying every mirror");
    }

    private static void LogRetention(string root)
    {
        Directory.CreateDirectory(root);
        DateTime today = new DateTime(2026, 12, 11);
        for (int i = 0; i <= 8; i++)
        {
            string day = today.AddDays(-i).ToString("yyyy-MM-dd");
            File.WriteAllText(Path.Combine(root, "diagnostics-" + day + ".log"), "x");
        }
        string legacy = Path.Combine(root, "diagnostics.log");
        File.WriteAllText(legacy, "old");
        File.SetLastWriteTime(legacy, today.AddDays(-10));
        int deleted = DiagnosticsLog.CleanupFolder(root, today, 7);
        Assert(deleted == 3, "Retention deletes the two extra days and the legacy old file");
        for (int i = 0; i <= 6; i++)
        {
            string day = today.AddDays(-i).ToString("yyyy-MM-dd");
            Assert(File.Exists(Path.Combine(root, "diagnostics-" + day + ".log")),
                "Retention keeps day " + day);
        }
        Assert(!File.Exists(Path.Combine(root, "diagnostics-2026-12-04.log")),
            "Retention removes the eighth day");
        Assert(!File.Exists(legacy), "Retention removes a legacy file older than a week");
    }

    private static void SetupWizardLayout(string root)
    {
        Directory.CreateDirectory(root);
        string model = CreateModel(Path.Combine(root, "models", "sample.basalt"),
            "qwen4exp", 262144, true, true, true);
        SetupWizardForm.EnsureConfigs(root, model, "sample");
        using (var form = new SetupWizardForm(root, 0))
        {
            form.CreateControl();
            List<string> layout = LayoutProblems(form);
            Assert(layout.Count == 0,
                "Setup wizard has no clipped or overlapping controls: " +
                string.Join("; ", layout.ToArray()));

            var field = typeof(SetupWizardForm).GetField("progressPanel",
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance);
            var panel = (Control)field.GetValue(form);
            var progress = (SetupProgressPanel)panel;
            progress.ShowContent(
                "失败于第 6 / 8 步　下载显卡加速组件（cuBLAS）　约 62%",
                "连接下载服务器超时", "请检查网络连接，或换一个网络后重试。",
                "第 5 步已完成", 62, true, false, true);
            List<string> panelProblems = LayoutProblems(panel);
            Assert(panelProblems.Count == 0,
                "Progress panel has no clipped or overlapping controls: " +
                string.Join("; ", panelProblems.ToArray()));
        }

        InstallFailure failure = InstallFailureClassifier.Classify(
            new WebException("t", WebExceptionStatus.Timeout), SetupStage.Cuda);
        using (var dialog = new FailureDialog(failure,
            "失败于第 6 / 8 步　下载显卡加速组件（cuBLAS）　约 62%", "fixture",
            Path.Combine(root, "launcher_run.log")))
        {
            dialog.CreateControl();
            List<string> dialogProblems = LayoutProblems(dialog);
            Assert(dialogProblems.Count == 0,
                "Failure dialog has no clipped or overlapping controls: " +
                string.Join("; ", dialogProblems.ToArray()));
            Assert(!dialog.MinimizeBox && !dialog.ShowInTaskbar,
                "Failure dialog stays a fixed dialog without a tray/taskbar duplicate");
        }

        using (var compact = new NoticeDialog(470, 204, "测试报错", "子标题", "",
            new string('A', 260) + "\n" + string.Concat(System.Linq.Enumerable.Repeat("详细排错建议内容。", 15)), null))
        {
            compact.CreateControl();
            Assert(compact.Body.LineCount > 6 &&
                Math.Round(compact.ClientSize.Width / compact.EffectiveScale) == 470 &&
                Math.Round(compact.ClientSize.Height / compact.EffectiveScale) == 204,
                "Long error text wraps without growing compact NoticeDialog or crashing on null advice");
            Assert(LayoutProblems(compact).Count == 0, "Compact NoticeDialog layout clean");
        }

        using (var log = new LogTableForm("fixture", Path.Combine(root, "launcher_run.log")))
        {
            log.CreateControl();
            List<string> logProblems = LayoutProblems(log);
            Assert(logProblems.Count == 0,
                "Log table has no clipped or overlapping controls: " +
                string.Join("; ", logProblems.ToArray()));
            Assert(!log.MinimizeBox && !log.ShowInTaskbar,
                "Log table stays a fixed child dialog without a tray/taskbar duplicate");
        }
    }

    private static void AdvancedEngineOptions(string root)
    {
        string engine = Path.Combine(root, "bin", "basalt.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(engine));
        File.Copy(typeof(RuntimeChecks).Assembly.Location, engine);
        string model = CreateModel(Path.Combine(root, "models", "expert.basalt"),
            "qwen4exp", 262144, true, true, true);
        string dense = CreateModel(Path.Combine(root, "models", "dense.basalt"),
            "gemma4", 32768, false, false, false);
        SetupWizardForm.EnsureConfigs(root, model, "expert");
        var tuning = EngineTuning.Load(root, model, "expert");
        tuning.PoolWorkers = 2;
        tuning.ConversationSlots = 3;
        tuning.ConversationMinFreeMib = 3072;
        tuning.PrefillCpuSharePercent = 37;
        tuning.Save(root, model, "expert");
        tuning = EngineTuning.Load(root, model, "expert");
        Assert(tuning.PoolWorkers == 2 && tuning.ConversationSlots == 3 &&
            tuning.ConversationMinFreeMib == 3072 && tuning.PrefillCpuSharePercent == 37,
            "All advanced options round trip");
        var launch = LauncherConfig.DocumentForLaunch(root, "basalt_config.json", model, "expert", 8081);
        var options = LauncherConfig.Section(launch, "engine");
        Assert(options.ContainsKey("pool-workers") && options.ContainsKey("conversation-cache-slots") &&
            options.ContainsKey("conversation-cache-min-free-mib"), "Supported launch carries the advanced options");
        launch = LauncherConfig.DocumentForLaunch(root, "basalt_config.json", dense, "dense", 8081);
        Assert(!LauncherConfig.Section(launch, "engine").ContainsKey("pool-workers"),
            "Dense launch drops the inherited expert pool parameter");
        foreach (string path in new[] { model, dense })
        {
            using (var form = new EngineTuningForm(root, path, null, path == model ? "expert" : "dense"))
            {
                form.Show();
                var field = typeof(EngineTuningForm).GetField("prefillCpuShareInput",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var share = (Control)field.GetValue(form);
                Assert(share.Visible && share.Enabled == (path == model),
                    "Prefill share row is visible and enabled only on supported models");
                if (path == model) Assert(share.Text == "37", "Main page loads the saved CPU share");
                var layout = LayoutProblems(form);
                Assert(layout.Count == 0, "Four-row main page layout: " + string.Join("; ", layout.ToArray()));
            }
        }
        using (var dialog = new AdvancedTuningForm(BasaltModelInspector.Inspect(model), "",
            0, 0, 32768, true, 96, 0, "direct", 256, 512, 4096, true,
            root, 2, 3, 3072))
        {
            dialog.Show();
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var pages = (IList)typeof(AdvancedTuningForm).GetField("pages", flags).GetValue(dialog);
            var showPage = typeof(AdvancedTuningForm).GetMethod("ShowPage", flags);
            int inputs = 0;
            for (int i = 0; i < pages.Count; i++)
            {
                showPage.Invoke(dialog, new object[] { i });
                foreach (Control child in ((Panel)pages[i]).Controls)
                    if (child.Visible && child is SetupInput) inputs++;
                var layout = LayoutProblems(dialog);
                Assert(layout.Count == 0, "Advanced category layout: " + string.Join("; ", layout.ToArray()));
            }
            Assert(inputs == 3, "Supported advanced categories show all three advanced numeric controls");
        }
        using (var budget = new AdvancedTuningForm(BasaltModelInspector.Inspect(model), "",
            0, 0, 32768, true, 96, 4, "direct", 256, 512, 4096, true,
            root, 2, 3, 3072))
        {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var values = (int[])typeof(AdvancedTuningForm)
                .GetField("residentBudgetValues", flags).GetValue(budget);
            Assert(Array.IndexOf(values, 4) >= 0 && Array.IndexOf(values, 12) >= 0 &&
                Array.IndexOf(values, 96) >= 0 && budget.ResidentBudgetGibValue == 4,
                "Expert cache resident cap offers finer 4/12/96 GiB options");
        }
        var advanceFlags = System.Reflection.BindingFlags.Static |
            System.Reflection.BindingFlags.NonPublic;
        Func<string, int[]> preset = name =>
            (int[])typeof(AdvancedTuningForm).GetField(name, advanceFlags).GetValue(null);
        Assert(Array.IndexOf(preset("DraftExpertBase"), 16) >= 0 &&
            Array.IndexOf(preset("DraftExpertBase"), 48) >= 0 &&
            Array.IndexOf(preset("DraftExpertBase"), 112) >= 0 &&
            Array.IndexOf(preset("MtpMaxTBase"), 2) >= 0 &&
            Array.IndexOf(preset("MtpMaxTBase"), 14) >= 0 &&
            Array.IndexOf(preset("MtpWindowBase"), 4096) >= 0 &&
            Array.IndexOf(preset("MtpWindowBase"), 8192) >= 0 &&
            Array.IndexOf(preset("AdaptSwapBase"), 16) >= 0 &&
            Array.IndexOf(preset("AdaptSwapBase"), 256) >= 0 &&
            Array.IndexOf(preset("PleInflightBase"), 384) >= 0 &&
            Array.IndexOf(preset("PleInflightBase"), 1536) >= 0 &&
            Array.IndexOf(preset("ConversationRamBase"), 256) >= 0 &&
            Array.IndexOf(preset("ConversationRamBase"), 6144) >= 0 &&
            Array.IndexOf(preset("ConversationDiskBase"), 512) >= 0 &&
            Array.IndexOf(preset("ConversationDiskBase"), 65536) >= 0,
            "Advanced dropdowns expose finer presets for every VRAM/compute tier");
        Assert(EngineTuning.IsDraftExpertsChoice(16) &&
            EngineTuning.IsDraftExpertsChoice(48) &&
            EngineTuning.IsDraftExpertsChoice(80) &&
            EngineTuning.IsDraftExpertsChoice(112) &&
            EngineTuning.IsDraftExpertsChoice(128) &&
            !EngineTuning.IsDraftExpertsChoice(12) &&
            !EngineTuning.IsDraftExpertsChoice(136) &&
            !EngineTuning.IsDraftExpertsChoice(-16),
            "Draft experts accept 16-step choices between 0 and 128");
        DateTime engineTime = File.GetLastWriteTimeUtc(engine);
        File.WriteAllText(engine + ".legacy", "");
        File.SetLastWriteTimeUtc(engine, engineTime.AddSeconds(2));
        launch = LauncherConfig.DocumentForLaunch(root, "basalt_config.json", model, "expert", 8081);
        options = LauncherConfig.Section(launch, "engine");
        Assert(!options.ContainsKey("pool-workers") && !options.ContainsKey("conversation-cache-slots") &&
            !options.ContainsKey("conversation-cache-min-free-mib"), "Legacy engine omits unsupported flags at launch");
        File.Delete(engine + ".legacy");
        File.SetLastWriteTimeUtc(engine, engineTime);
        tuning.PoolWorkers = tuning.ConversationSlots = tuning.ConversationMinFreeMib = -1;
        tuning.Save(root, model, "expert");
        tuning = EngineTuning.Load(root, model, "expert");
        Assert(tuning.PoolWorkers == -1 && tuning.ConversationSlots == -1 &&
            tuning.ConversationMinFreeMib == -1, "Follow engine removes explicit options");
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetErrorMode();

    private static void TuningProbe(string root)
    {
        string engine = Path.Combine(root, "bin", "basalt.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(engine));
        File.Copy(typeof(RuntimeChecks).Assembly.Location, engine);
        string env = Path.Combine(root, ".venv");
        Directory.CreateDirectory(Path.Combine(env, "Scripts"));
        File.WriteAllText(Path.Combine(env, "Scripts", "python.exe"), "");
        File.WriteAllText(Path.Combine(env, "pyvenv.cfg"), "fixture");
        string bin = Path.Combine(env, @"Lib\site-packages\nvidia\cublas\bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "cublas64_13.dll"), "");
        File.WriteAllText(engine + ".probe", bin);
        uint mode = GetErrorMode();
        Assert(EngineCapabilities.SupportsFlag(root, "pool-workers"),
            "Help probe uses runtime DLL path, engine root and silent loader errors");
        Assert(GetErrorMode() == mode, "Probe restores console error mode");
        File.WriteAllText(engine + ".probe", "missing");
        File.SetLastWriteTimeUtc(engine, File.GetLastWriteTimeUtc(engine).AddSeconds(2));
        Assert(EngineCapabilities.SupportsDmtp(root), "Failed probe preserves pack fallback");
        Assert(!EngineCapabilities.SupportsFlag(root, "pool-workers"), "Failed probe hides optional flags");
        string model = CreateModel(Path.Combine(root, "models", "probe.basalt"),
            "qwen4exp", 262144, true, true, true);
        using (var dialog = new AdvancedTuningForm(BasaltModelInspector.Inspect(model), "",
            0, 0, 32768, true, 96, 0, "direct", 256, 512, 4096, true, root))
        {
            dialog.Show();
            Assert(dialog.Visible, "Advanced dialog opens after probe failure");
        }
        Assert(File.ReadAllLines(engine + ".calls").Length == 2, "One attempt per engine during dialog open");
    }

    private static void CudaChecks(string root)
    {
        string previous = Environment.GetEnvironmentVariable("CUDA_PATH");
        try
        {
            Environment.SetEnvironmentVariable("CUDA_PATH", root);
            string bin = Path.Combine(root, "bin", "x86_64");
            Directory.CreateDirectory(bin);
            string python = Path.Combine(root, ".venv", "Scripts", "python.exe");
            File.WriteAllText(Path.Combine(bin, "cudart64_13.dll"), "");
            File.WriteAllText(Path.Combine(bin, "cublas64_12.dll"), "");
            var check = RuntimeEnvironment.CheckCuda(python, root);
            Assert(!check.Ready && check.Detail.Contains("cublas64_13.dll") &&
                check.Detail.Contains("cublasLt64_13.dll") && !check.Detail.Contains("cudart64_13.dll"),
                "Incomplete toolkit or wrong major must trigger CUDA repair");
            var start = new System.Diagnostics.ProcessStartInfo { UseShellExecute = false };
            RuntimeEnvironment.SetLibraryPath(start, python);
            Assert(start.EnvironmentVariables["PATH"].StartsWith(bin + ";"), "Toolkit x64 path");
            string exe = Path.Combine(root, "basalt.exe");
            File.Copy(typeof(RuntimeChecks).Assembly.Location, exe);
            Assert(BasaltUpdateChecker.ReadVersionFromExe(exe, root, python) == null,
                "Ignore version text from a failing process");
            bool diagnosed = false;
            try { BasaltUpdateChecker.ReadVersionFromExe(exe, root, python, true); }
            catch (InvalidOperationException e) { diagnosed = e.Message.Contains("0xC0000135"); }
            Assert(diagnosed, "Update distinguishes missing DLL from version mismatch");
        }
        finally { Environment.SetEnvironmentVariable("CUDA_PATH", previous); }
    }

    private static void RepairAndCancelChecks(string root)
    {
        string bin = Path.Combine(root, "bin");
        Directory.CreateDirectory(bin);
        string exe = Path.Combine(bin, "basalt.exe");
        File.Copy(typeof(RuntimeChecks).Assembly.Location, exe);
        string bad = Path.Combine(bin, "cublas64_13.dll");
        string good = Path.Combine(bin, "cudart64_13.dll");
        File.WriteAllText(bad, "bad");
        File.WriteAllText(good, "good");
        bool failed = false;
        try
        {
            using (var check = new EngineRuntimeCheck(root)) check.Validate(null, true);
        }
        catch (EngineLoadException) { failed = true; }
        Assert(failed && File.ReadAllText(bad) == "bad" && File.ReadAllText(good) == "good",
            "Unrelated engine failure restores all DLLs");
        File.WriteAllText(exe + ".repair", "");
        using (var check = new EngineRuntimeCheck(root)) check.Validate(null, true);
        Assert(File.Exists(bad), "Cancel before commit restores the conflicting file");
        using (var check = new EngineRuntimeCheck(root))
        {
            check.Validate(null, true);
            check.Commit();
        }
        string home = RuntimeEnvironment.RuntimeRoot(root);
        string[] backups = Directory.GetFiles(home, "*.dll", SearchOption.AllDirectories);
        Assert(!File.Exists(bad) && File.ReadAllText(good) == "good" && backups.Length == 1 &&
            File.ReadAllText(backups[0]) == "bad", "Only the confirmed conflict stays backed up");
        var update = new BasaltPreparedUpdate();
        string pending = Path.Combine(home, "v1-1234567890abcdef-" + Guid.NewGuid().ToString("N"));
        update.TrackRuntime(root, pending);
        Directory.CreateDirectory(pending);
        File.WriteAllText(Path.Combine(pending, "ready"), "1");
        update.Cleanup();
        update.Cleanup();
        Assert(!Directory.Exists(pending) && File.Exists(backups[0]), "Cancel cleans only the new runtime");
        update.TrackRuntime(root, pending);
        Directory.CreateDirectory(pending);
        update.CommitRuntime();
        update.Cleanup();
        Assert(Directory.Exists(pending), "Committed runtime survives staging cleanup");
    }

    private sealed class TrayTestWindow : ScaledForm { }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr handle);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr handle);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr handle, int msg, IntPtr wParam, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr handle, int command);

    private static void TrayChecks(string folder)
    {
        Application.EnableVisualStyles();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        bool prevSuppress = TrayHost.SuppressNotifications;
        bool prevCloseToTray = TrayHost.CloseToTray;
        TrayHost.SuppressNotifications = true;
        try
        {
            using (var main = new TrayTestWindow())
            using (var tray = new TrayHost(main))
            using (var wizard = new SetupWizardForm(folder, 0))
            using (var library = new ModelLibraryForm(folder))
            using (var cancel = new CancellationTokenSource())
            using (var timer = new System.Windows.Forms.Timer { Interval = 160 })
            using (var notice = new StartupFailureDialog(new StartupFailure { Title = "测试失败", Cause = "test" }))
            {
                TrayHost.CloseToTray = true;
                var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var download = library.GetType().GetField("download", flags);
                library.GetType().GetField("busy", flags).SetValue(library, true);
                download.SetValue(library, cancel);
                int step = 0;
                System.Threading.Tasks.Task transfer = null;
                timer.Tick += delegate
                {
                    switch (step++)
                    {
                        case 0: wizard.ShowDialog(main); break;
                        case 1: library.ShowDialog(wizard); break;
                        case 2:
                            Assert(library.MinimizeBox && wizard.MinimizeBox && notice.MinimizeBox, "Minimize buttons on child windows");
                            SendMessage(library.Handle, 0x112, (IntPtr)0xf020, IntPtr.Zero);
                            break;
                        case 3:
                            Assert(!TrayHost.Background && library.Modal && wizard.Modal,
                                "Minimize button goes to taskbar, not tray");
                            ShowWindow(main.Handle, 9);
                            SendMessage(library.Handle, 0x112, (IntPtr)0xf060, IntPtr.Zero);
                            transfer = System.Threading.Tasks.Task.Run(() => DownloadFallback(folder));
                            break;
                        case 4:
                            Assert(TrayHost.Background && library.Modal && wizard.Modal &&
                                !IsWindowVisible(main.Handle) && !IsWindowVisible(wizard.Handle) &&
                                !IsWindowVisible(library.Handle) && !cancel.IsCancellationRequested,
                                "Closing downloading library hides to tray and keeps modal state and download");
                            if (!transfer.IsCompleted) { step--; return; }
                            transfer.GetAwaiter().GetResult();
                            notice.ShowDialog(library);
                            break;
                        case 5:
                            Assert(notice.Modal && !IsWindowVisible(notice.Handle), "New notices stay in background");
                            SendMessage(main.Handle, TrayHost.RestoreMessage, IntPtr.Zero, IntPtr.Zero);
                            break;
                        case 6:
                            Assert(IsWindowVisible(notice.Handle) && IsWindowVisible(library.Handle) &&
                                IsWindowVisible(wizard.Handle) && IsWindowVisible(main.Handle) &&
                                IsWindowEnabled(notice.Handle) && !IsWindowEnabled(library.Handle) && !cancel.IsCancellationRequested,
                                "Restore through existing-instance signal");
                            notice.Close();
                            break;
                        case 7:
                            Assert(IsWindowEnabled(library.Handle) && !IsWindowEnabled(wizard.Handle) && library.Modal, "Back to the same library");
                            download.SetValue(library, null);
                            library.Close();
                            break;
                        case 8: wizard.Close(); break;
                        case 9:
                            Assert(IsWindowEnabled(main.Handle) && !TrayHost.Background, "Modal loop ended normally");
                            SendMessage(main.Handle, 0x112, (IntPtr)0xf020, IntPtr.Zero);
                            break;
                        case 10:
                            Assert(!TrayHost.Background, "Main window minimize goes to taskbar, not tray");
                            ShowWindow(main.Handle, 9);
                            SendMessage(main.Handle, 0x112, (IntPtr)0xf060, IntPtr.Zero);
                            break;
                        case 11:
                            Assert(TrayHost.Background && !IsWindowVisible(main.Handle), "Close main window hides to tray");
                            TrayHost.Update(main, "Basalt · 错误");
                            var trayIcon = (NotifyIcon)typeof(TrayHost).GetField("icon", flags).GetValue(tray);
                            Assert(trayIcon.Text == "Basalt · 错误", "Tray tooltip avoids duplicate Basalt prefix");
                            tray.Restore();
                            Assert(!TrayHost.Background && IsWindowVisible(main.Handle), "Restore main window");
                            timer.Stop();
                            tray.ExitFromTray();
                            break;
                    }
                };
                timer.Start();
                Application.Run(main);
                Assert(step == 12, "All tray stages ran");
            }
        }
        finally
        {
            TrayHost.SuppressNotifications = prevSuppress;
            TrayHost.CloseToTray = prevCloseToTray;
        }
    }

    private static void CustomModelsDirChecks(string root)
    {
        string engineRoot = Path.Combine(root, "engine");
        string defaultModel = CreateModel(Path.Combine(engineRoot, "models", "default.basalt"),
            "qwen4exp", 262144, true, true, true);
        string externalDir = Path.Combine(root, "external-models");
        string externalModel = CreateModel(Path.Combine(externalDir, "external.basalt"),
            "qwen4exp", 262144, true, true, true);

        string prevOverride = LauncherStorage.CustomModelsDirectoryOverride;
        try
        {
            LauncherStorage.CustomModelsDirectoryOverride = "";
            Assert(string.Equals(
                Path.GetFullPath(SetupWizardForm.FindModelsFolder(engineRoot, false)),
                Path.GetFullPath(Path.Combine(engineRoot, "models")),
                StringComparison.OrdinalIgnoreCase),
                "Default models folder stays under runtime root");
            var defScanned = SetupWizardForm.ScanModels(engineRoot);
            Assert(defScanned.Count == 1 &&
                string.Equals(defScanned[0].Path, Path.GetFullPath(defaultModel),
                    StringComparison.OrdinalIgnoreCase),
                "Default scan returns models inside runtime root");

            LauncherStorage.CustomModelsDirectoryOverride = externalDir;
            Assert(string.Equals(
                Path.GetFullPath(SetupWizardForm.FindModelsFolder(engineRoot, false)),
                Path.GetFullPath(externalDir),
                StringComparison.OrdinalIgnoreCase),
                "Custom models_dir overrides default runtime models folder");
            var extScanned = SetupWizardForm.ScanModels(engineRoot);
            Assert(extScanned.Count == 1 &&
                string.Equals(extScanned[0].Path, Path.GetFullPath(externalModel),
                    StringComparison.OrdinalIgnoreCase),
                "Custom models_dir scan reads external .basalt model");

            Assert(SetupWizardForm.EnsureConfigs(engineRoot, externalModel, "external") == 7,
                "Generate presets for model in custom models_dir");
            var launch = LauncherConfig.DocumentForLaunch(
                engineRoot, SetupWizardForm.ContextConfigs[4], externalModel, "external", 8081);
            var row = (Dictionary<string, object>)((IList)launch["models"])[0];
            Assert(string.Equals(
                Path.GetFullPath(Convert.ToString(row["model"])),
                Path.GetFullPath(externalModel),
                StringComparison.OrdinalIgnoreCase),
                "Launch config writes absolute path for external model");

            string pathsFile = Path.Combine(root, "launcher_paths.ini");
            Assert(LauncherStorage.UpdateValues(pathsFile, new[]
                {
                    new KeyValuePair<string, string>("models_dir", externalDir)
                }),
                "Write models_dir into launcher_paths.ini");
            Assert(LauncherStorage.UpdateValues(pathsFile, new[]
                {
                    new KeyValuePair<string, string>("basalt_root", engineRoot)
                }),
                "Write basalt_root into launcher_paths.ini");
            Assert(LauncherStorage.ReadValue(pathsFile, "models_dir") == externalDir &&
                LauncherStorage.ReadValue(pathsFile, "basalt_root") == engineRoot,
                "Updating basalt_root preserves models_dir in launcher_paths.ini");

            string presetFile = Path.Combine(engineRoot, SetupWizardForm.ContextConfigs[4]);
            string presetErr;
            Assert(LauncherConfig.IsUsableConfig(presetFile, out presetErr),
                "External model preset is usable: " + presetErr);
            var presetDoc = LauncherConfig.Read(presetFile);
            var presetRow = (Dictionary<string, object>)((IList)presetDoc["models"])[0];
            Assert(string.Equals(
                ModelIdentity.FullPath(engineRoot, Convert.ToString(presetRow["model"])),
                Path.GetFullPath(externalModel),
                StringComparison.OrdinalIgnoreCase),
                "Preset resolves external model absolute path");

            LauncherStorage.CustomModelsDirectoryOverride = "";
            using (var wizard = new SetupWizardForm(engineRoot, 4))
            {
                wizard.CreateControl();
                var flags = System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Instance;
                var selectedModelField = typeof(SetupWizardForm).GetField("selectedModel", flags);
                var customDirField = typeof(SetupWizardForm).GetField("customModelsDir", flags);
                wizard.SetCustomModelsDir(externalDir);
                var current = (SetupModelEntry)selectedModelField.GetValue(wizard);
                Assert(string.Equals((string)customDirField.GetValue(wizard),
                        Path.GetFullPath(externalDir), StringComparison.OrdinalIgnoreCase) &&
                    current != null &&
                    string.Equals(current.Path, Path.GetFullPath(externalModel),
                        StringComparison.OrdinalIgnoreCase),
                    "Wizard switches to external models directory and selects external model");
                wizard.ResetModelsFolder();
                current = (SetupModelEntry)selectedModelField.GetValue(wizard);
                Assert(string.IsNullOrEmpty((string)customDirField.GetValue(wizard)) &&
                    current != null &&
                    string.Equals(current.Path, Path.GetFullPath(defaultModel),
                        StringComparison.OrdinalIgnoreCase),
                    "Wizard reset restores default runtime models folder");
            }
        }
        finally
        {
            LauncherStorage.CustomModelsDirectoryOverride = prevOverride;
        }
    }

    private static void ImportedZipTargetChecks(string root)
    {
        string targetDir = Path.Combine(root, "rdf");
        Directory.CreateDirectory(targetDir);
        string zipSourceDir = Path.Combine(root, "downloads");
        Directory.CreateDirectory(zipSourceDir);
        string zipPath = Path.Combine(zipSourceDir, "basalt-v0.7.3-windows-x64.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zipPath,
            System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (string name in new[] { "bin/basalt.exe", "serve/server.py", "requirements.txt" })
            {
                using (var writer = new StreamWriter(
                    archive.CreateEntry("basalt-v0.7.3-windows-x64/" + name).Open()))
                {
                    writer.Write("fixture");
                }
            }
        }

        using (var wizard = new SetupWizardForm(targetDir, 0))
        {
            wizard.CreateControl();
            string display = wizard.SetImportedPackageForDestination(zipPath, targetDir);
            Assert(string.Equals(display,
                Path.Combine(targetDir, "basalt-v0.7.3-windows-x64.zip"),
                StringComparison.OrdinalIgnoreCase),
                "Imported ZIP display path preserves selected target folder");

            var flags = System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance;
            var rootBoxField = typeof(SetupWizardForm).GetField("rootBox", flags);
            var importedField = typeof(SetupWizardForm).GetField("importedPackage", flags);
            var targetField = typeof(SetupWizardForm).GetField("importedTargetDir", flags);
            var rootBox = (Control)rootBoxField.GetValue(wizard);
            rootBox.Text = display;

            var pkg = (LocalBasaltPackage)importedField.GetValue(wizard);
            string dest = (string)targetField.GetValue(wizard);
            Assert(pkg != null && string.Equals(dest, Path.GetFullPath(targetDir),
                StringComparison.OrdinalIgnoreCase),
                "Wizard retains imported package and selected destination folder");

            string extracted = pkg.Extract(dest);
            Assert(extracted.StartsWith(Path.GetFullPath(targetDir) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) && RuntimeLayout.IsRoot(extracted),
                "Extracted runtime lives under the selected target folder");
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--tray")
        {
            string folder = Path.Combine(Path.GetTempPath(), "basalt-tray-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try { TrayChecks(folder); Console.WriteLine("PASS tray, modal windows and loopback download"); return 0; }
            catch (Exception e) { Console.WriteLine(e.Message + "\n" + e.StackTrace); return 1; }
            finally { Directory.Delete(folder, true); }
        }
        if (args.Length == 1 && args[0] == "--version")
        {
            string exe = typeof(RuntimeChecks).Assembly.Location;
            if (File.Exists(exe + ".repair"))
            {
                if (File.Exists(Path.Combine(Path.GetDirectoryName(exe), "cublas64_13.dll")))
                    return unchecked((int)0xC000012F);
                Console.WriteLine("v0.7.3");
                return 0;
            }
            Console.Error.WriteLine("CUDA 13.0");
            return unchecked((int)0xC0000135);
        }
        if (args.Length == 1 && args[0] == "--help")
        {
            string exe = typeof(RuntimeChecks).Assembly.Location;
            if (File.Exists(exe + ".probe"))
            {
                File.AppendAllText(exe + ".calls", "help\n");
                if (Array.IndexOf(Environment.GetEnvironmentVariable("PATH").Split(';'), File.ReadAllText(exe + ".probe")) < 0 ||
                    Environment.CurrentDirectory != Path.GetDirectoryName(Path.GetDirectoryName(exe)) ||
                    (GetErrorMode() & 1) == 0) return 1;
            }
            if (File.Exists(typeof(RuntimeChecks).Assembly.Location + ".legacy"))
            {
                Console.WriteLine("  --model FILE");
                return 0;
            }
            Console.WriteLine("  --rope-scaling T");
            Console.WriteLine("  --rope-scale F");
            Console.WriteLine("  --pool-workers N");
            Console.WriteLine("  --conversation-cache-slots N");
            Console.WriteLine("  --conversation-cache-min-free-mib N");
            return 0;
        }
        if (args.Length >= 4 && args[0] == "launch")
        {
            Console.WriteLine(LauncherConfig.ForLaunch(args[1], args[2], args[3], "real", 8081, false));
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
                " expertFormat=" + info.ExpertFormat + " length=" + info.Length);
            return info.Valid ? 0 : 2;
        }
        string root = Path.Combine(Path.GetTempPath(), "basalt-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Failed downloads, rollback and startup are deliberate fixtures.
            // Never append them to the user's live diagnostic history.
            var logs = Directory.CreateDirectory(Path.Combine(root, "test-logs"));
            typeof(DiagnosticsLog).GetField("directory", System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static).SetValue(null, logs.FullName);
            LauncherStorage.CustomModelsDirectoryOverride = "";
            AuditChecks(Path.Combine(root, "audit"));
            ExportChecks(Path.Combine(root, "export"));
            StartupDiagnosisChecks(Path.Combine(root, "startup"));
            LayoutChecks(Path.Combine(root, "自定义 部署"));
            if (Environment.GetEnvironmentVariable("BASALT_TEST_LAYOUT_ONLY") == "1")
            {
                DiagnosticsChecks(Path.Combine(root, "diagnostics"));
                LogRetention(Path.Combine(root, "retention"));
                RuntimeFallback(Path.Combine(root, "runtime"));
                RuntimeManifestChecks(Path.Combine(root, "manifest"));
                UpdateDownloadChecks(Path.Combine(root, "update-download"));
                UpdateNoticeLinkChecks();
                UpdateSourceFallbackChecks();
                Update(Path.Combine(root, "update"));
                SetupWizardLayout(Path.Combine(root, "wizard"));
                WizardCacheChecks(Path.Combine(root, "wizard-cache"));
                Console.WriteLine("PASS startup diagnostics, layout, runtime, update and wizard");
                return 0;
            }
            Configs(Path.Combine(root, "configs"));
            ModelCatalogChecks();
            ContextLimitChecks(Path.Combine(root, "context-limit"));
            YarnChecks(Path.Combine(root, "yarn"));
            ModelProfiles(Path.Combine(root, "profiles"));
            TuningSemantics(Path.Combine(root, "tuning"));
            RepairAndCancelChecks(Path.Combine(root, "repair and cancel"));
            CudaChecks(Path.Combine(root, "cuda"));
            TuningProbe(Path.Combine(root, "probe test"));
            AdvancedEngineOptions(Path.Combine(root, "advanced-engine"));
            ScopedTuningChecks(Path.Combine(root, "scoped"));
            KvLegacyMigrationChecks(Path.Combine(root, "kv-legacy"));
            AdvancedRoundTripChecks(Path.Combine(root, "advanced"));
            AliasChecks(Path.Combine(root, "alias"));
            ConfigRollbackChecks(Path.Combine(root, "rollback"));
            GpuChecks(Path.Combine(root, "gpu"));
            AutoTuningChecks(Path.Combine(root, "autotune"));
            NetworkFailures();
            DiagnosticsChecks(Path.Combine(root, "diagnostics"));
            LogRetention(Path.Combine(root, "retention"));
            SetupWizardLayout(Path.Combine(root, "wizard"));
            CustomModelsDirChecks(Path.Combine(root, "custom-models"));
            ImportedZipTargetChecks(Path.Combine(root, "imported-zip"));
            WizardCacheChecks(Path.Combine(root, "wizard-cache"));
            SettingsSafetyChecks(Path.Combine(root, "settings"));
            LanShareChecks(Path.Combine(root, "lan"));
            RuntimeFallback(Path.Combine(root, "runtime"));
            RuntimeManifestChecks(Path.Combine(root, "manifest"));
            UpdateDownloadChecks(Path.Combine(root, "update-download"));
            UpdateNoticeLinkChecks();
            UpdateSourceFallbackChecks();
            Update(Path.Combine(root, "update"));
            Assert(DiagnosticsLog.FilePath.StartsWith(logs.FullName + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase), "Diagnostics isolated from the real profile");
            Console.WriteLine("PASS full suite: runtime, downloads, model profiles, tuning, startup, diagnostics and rollback");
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
