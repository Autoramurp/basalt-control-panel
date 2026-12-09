using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class EngineTuning
    {
        public string Kv = "int8";
        public int VramReserveMib = 1024;
        public int RamReserveMib = 2048;
        public int Spec = 8;
        public int SuffixDraft = 3;
        public string Prefill = "auto";
        public int MaxRunning = 1;
        public int PrefillCpuSharePercent;
        public bool SupportsPrefillCpuShare;
        public bool KvResidentAuto = true;
        public int KvResidentTokens = -1;

        public static int LoadAutoStopMinutes()
        {
            string raw = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, "auto_stop_minutes");
            int minutes;
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes))
            {
                return 0;
            }
            return Math.Max(0, Math.Min(10080, minutes));
        }

        public static void SaveAutoStopMinutes(int minutes)
        {
            int value = Math.Max(0, Math.Min(10080, minutes));
            if (!LauncherStorage.WriteValue(LauncherStorage.PrefsWritePath,
                    "auto_stop_minutes", value.ToString(CultureInfo.InvariantCulture)))
            {
                throw new IOException("无法保存自动停止设置，请检查控制台目录写入权限。");
            }
        }

        public static void SaveKvResidentMode(bool auto)
        {
            if (!LauncherStorage.WriteValue(LauncherStorage.PrefsWritePath,
                    "kv_resident_mode", auto ? "auto" : "fixed"))
            {
                throw new IOException("无法保存 KV 驻留设置，请检查控制台目录写入权限。");
            }
        }

        public int ResolveKvResidentTokens(string kv)
        {
            if (KvResidentAuto)
            {
                return GpuMemory.RecommendKvResidentTokens(kv);
            }
            return Math.Max(0, KvResidentTokens);
        }

        public static EngineTuning Load(string root)
        {
            var tuning = new EngineTuning();
            string path = FindConfig(root);
            if (path == null) return tuning;
            var doc = LauncherConfig.Read(path);
            var engine = LauncherConfig.Section(doc, "engine");
            var model = (Dictionary<string, object>)((IList)doc["models"])[0];
            BasaltModelInfo modelInfo = BasaltModelInspector.Inspect(
                ResolveModel(root, Convert.ToString(model["model"])));
            tuning.SupportsPrefillCpuShare = BasaltModelInspector.IsFlashNext(modelInfo);
            var effective = new Dictionary<string, object>(engine);
            foreach (var pair in model) effective[pair.Key] = pair.Value;
            string residentMode = LauncherStorage.ReadValue(
                LauncherStorage.PrefsReadPath, "kv_resident_mode").Trim();
            object residentValue;
            bool hasResident = effective.TryGetValue("kv-resident", out residentValue);
            if (string.Equals(residentMode, "auto", StringComparison.OrdinalIgnoreCase))
            {
                tuning.KvResidentAuto = true;
            }
            else if (string.Equals(residentMode, "fixed", StringComparison.OrdinalIgnoreCase))
            {
                tuning.KvResidentAuto = false;
            }
            else
            {
                // Existing configs without a saved mode are treated as fixed so
                // opening the panel does not silently change their behavior.
                tuning.KvResidentAuto = !hasResident;
            }
            if (hasResident)
            {
                int resident;
                if (int.TryParse(Convert.ToString(residentValue), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out resident))
                {
                    tuning.KvResidentTokens = Math.Max(0, resident);
                }
                else
                {
                    tuning.KvResidentTokens = 0;
                }
            }
            else
            {
                tuning.KvResidentTokens = tuning.KvResidentAuto ? -1 : 0;
            }
            object value;
            if (effective.TryGetValue("kv", out value))
            {
                tuning.Kv = Convert.ToString(value);
            }
            else
            {
                string modelPath = ResolveModel(root, Convert.ToString(((IDictionary)model)["model"]));
                string fallback = BasaltModelInspector.DefaultKv(BasaltModelInspector.Inspect(modelPath));
                if (!string.IsNullOrWhiteSpace(fallback)) tuning.Kv = fallback;
            }
            if (effective.TryGetValue("prefill", out value)) tuning.Prefill = Convert.ToString(value);
            if (effective.TryGetValue("vram-reserve-mib", out value)) tuning.VramReserveMib = Convert.ToInt32(value);
            if (effective.TryGetValue("ram-reserve-mib", out value)) tuning.RamReserveMib = Convert.ToInt32(value);
            if (effective.TryGetValue("spec", out value)) tuning.Spec = Convert.ToInt32(value);
            if (effective.TryGetValue("suffix-draft", out value)) tuning.SuffixDraft = Convert.ToInt32(value);
            if (model.TryGetValue("max-running", out value))
            {
                int maxRunning;
                if (int.TryParse(Convert.ToString(value), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out maxRunning))
                {
                    tuning.MaxRunning = Math.Max(1, Math.Min(64, maxRunning));
                }
            }
            if (effective.TryGetValue("prefill-cpu-share", out value))
            {
                double share;
                if (double.TryParse(Convert.ToString(value), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out share))
                {
                    // The engine uses 0..1. Older hand-written configs may use
                    // a percentage; accepting both avoids turning 0.6 into 60.
                    double percent = share <= 1.0001 ? share * 100.0 : share;
                    tuning.PrefillCpuSharePercent = Math.Max(0,
                        Math.Min(100, (int)Math.Round(percent)));
                }
            }
            return tuning;
        }

        public static EngineTuning CreateDefaults(string root)
        {
            var tuning = new EngineTuning();
            string path = FindConfig(root);
            if (path == null)
            {
                return tuning;
            }
            var doc = LauncherConfig.Read(path);
            var models = (IList)doc["models"];
            if (models == null || models.Count == 0)
            {
                return tuning;
            }
            var model = (Dictionary<string, object>)models[0];
            BasaltModelInfo info = BasaltModelInspector.Inspect(
                ResolveModel(root, Convert.ToString(model["model"])));
            if (info != null && info.Valid)
            {
                string kv = BasaltModelInspector.DefaultKv(info);
                if (!string.IsNullOrWhiteSpace(kv))
                {
                    tuning.Kv = kv;
                }
                tuning.SupportsPrefillCpuShare = BasaltModelInspector.IsFlashNext(info);
                if (!info.HasDrafter)
                {
                    tuning.Spec = 0;
                    tuning.SuffixDraft = 0;
                }
            }
            // The recommended default is adaptive: the card decides how much KV
            // stays resident, capped per context config when saved.
            tuning.KvResidentAuto = true;
            tuning.KvResidentTokens = -1;
            return tuning;
        }

        public int Save(string root)
        {
            int prefill;
            var values = new Dictionary<string, object>
            {
                { "vram-reserve-mib", VramReserveMib }, { "ram-reserve-mib", RamReserveMib },
                { "spec", Spec }, { "suffix-draft", SuffixDraft },
                { "prefill", int.TryParse(Prefill, out prefill) ? (object)prefill : "auto" }
            };
            var previous = new Dictionary<string, string>();
            var pending = new Dictionary<string, string>();
            foreach (string name in SetupWizardForm.ContextConfigs)
            {
                string path = Path.Combine(root, name);
                if (!File.Exists(path)) continue;
                previous[path] = File.ReadAllText(path);
                var doc = LauncherConfig.Read(path);
                var engine = LauncherConfig.Section(doc, "engine");
                foreach (var pair in values) engine[pair.Key] = pair.Value;
                foreach (Dictionary<string, object> model in (IList)doc["models"])
                {
                    string kv = Kv;
                    string modelPath = ResolveModel(root, Convert.ToString(model["model"]));
                    BasaltModelInfo info = BasaltModelInspector.Inspect(modelPath);
                    bool known = BasaltModelInspector.IsKnownArchitecture(info);
                    if (known && !BasaltModelInspector.SupportsKv(info, kv))
                    {
                        string fallback = BasaltModelInspector.DefaultKv(info);
                        if (!string.IsNullOrWhiteSpace(fallback)) kv = fallback;
                    }
                    if (known)
                    {
                        int resident = ResolveKvResidentTokens(kv);
                        long cap = ContextCap(name, model);
                        if (resident > 0 && cap > 0)
                        {
                            resident = (int)Math.Min((long)resident, cap);
                        }
                        if (BasaltModelInspector.CanUseKvResident(info, kv) && resident > 0)
                        {
                            engine["kv-resident"] = resident;
                            model.Remove("kv-resident");
                        }
                        else
                        {
                            engine.Remove("kv-resident");
                            model.Remove("kv-resident");
                        }
                    }
                    if (known && !info.HasDrafter)
                    {
                        engine.Remove("spec");
                        engine.Remove("suffix-draft");
                        model.Remove("spec");
                        model.Remove("suffix-draft");
                    }
                    else if (known && !BasaltModelInspector.SupportsSuffixDraft(info))
                    {
                        engine.Remove("suffix-draft");
                        model.Remove("suffix-draft");
                    }
                    model["max-running"] = Math.Max(1, Math.Min(64, MaxRunning));
                    if (known)
                    {
                        if (BasaltModelInspector.IsFlashNext(info))
                        {
                            engine["prefill-cpu-share"] = PrefillCpuSharePercent <= 0
                                ? (object)0
                                : Math.Round(PrefillCpuSharePercent / 100.0, 2);
                        }
                        else
                        {
                            engine.Remove("prefill-cpu-share");
                        }
                    }
                    if (known)
                    {
                        if (string.IsNullOrWhiteSpace(BasaltModelInspector.DefaultKv(info)))
                        {
                            model.Remove("kv");
                            engine.Remove("kv");
                        }
                        else
                        {
                            model["kv"] = kv;
                        }
                    }
                    foreach (var pair in values)
                        if (model.ContainsKey(pair.Key)) model[pair.Key] = pair.Value;
                }
                pending[path] = LauncherConfig.Serialize(doc);
            }
            var written = new List<string>();
            try
            {
                foreach (var pair in pending)
                {
                    LauncherConfig.Write(pair.Key, pair.Value);
                    written.Add(pair.Key);
                }
            }
            catch
            {
                foreach (string path in written) LauncherConfig.Write(path, previous[path]);
                throw;
            }
            if (written.Count > 0)
            {
                SaveKvResidentMode(KvResidentAuto);
            }
            return written.Count;
        }

        private static string ResolveModel(string root, string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return null;
            try
            {
                return Path.GetFullPath(Path.Combine(root, model));
            }
            catch
            {
                return model;
            }
        }

        private static long ContextCap(string configName, Dictionary<string, object> model)
        {
            object value;
            if (model != null && model.TryGetValue("max-context", out value))
            {
                long parsed;
                if (long.TryParse(Convert.ToString(value), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out parsed) && parsed > 0)
                {
                    return parsed;
                }
            }
            return SetupWizardForm.ContextTokensForConfig(configName);
        }

        private static string FindConfig(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return null;
            }
            string preferred = Path.Combine(root, "basalt_config.json");
            if (File.Exists(preferred))
            {
                return preferred;
            }
            for (int i = 0; i < SetupWizardForm.ContextConfigs.Length; i++)
            {
                string path = Path.Combine(root, SetupWizardForm.ContextConfigs[i]);
                if (File.Exists(path))
                {
                    return path;
                }
            }
            return null;
        }

    }

    internal sealed class EngineTuningForm : ScaledForm
    {
        private static readonly string[] KvLabels =
            { "int8（推荐）", "fp16（更高质量）", "fp8（省显存）", "nvfp4（更省显存）", "q4_0（更省显存）" };
        private static readonly string[] KvValues =
            { "int8", "fp16", "fp8", "nvfp4", "q4_0" };
        private static readonly string[] ResidentLabels =
            { "动态分配（按显存）", "关闭", "16K", "32K", "64K", "128K", "256K", "512K", "1M" };
        private static readonly int[] ResidentValues =
            { -1, 0, 16384, 32768, 65536, 131072, 262144, 524288, 1048576 };
        private static readonly string[] SpecLabels =
            { "关闭", "默认 · 8 / 3", "更激进 · 12 / 4" };
        private static readonly int[] SpecValues = { 0, 8, 12 };
        private static readonly int[] SuffixValues = { 0, 3, 4 };
        private static readonly string[] PrefillLabels =
            { "动态分配", "8K", "16K", "32K" };
        private static readonly string[] PrefillValues =
            { "auto", "8192", "16384", "32768" };

        private readonly string root;
        private readonly Action ensureConfigs;
        private readonly SetupSelect kvSelect;
        private readonly SetupSelect residentSelect;
        private readonly Label residentDetailLabel;
        private readonly SetupInput vramInput;
        private readonly SetupInput ramInput;
        private readonly SetupSelect specSelect;
        private readonly SetupSelect prefillSelect;
        private readonly Label prefillDetailLabel;
        private readonly SetupInput prefillCpuShareInput;
        private readonly SetupInput maxRunningInput;
        private readonly Label statusLabel;
        private int kvIndex;
        private int residentIndex;
        private int specIndex;
        private int prefillIndex;
        private OptionPopup activePopup;

        public EngineTuningForm(string root, Action ensureConfigs = null)
        {
            this.root = root;
            this.ensureConfigs = ensureConfigs;
            Text = UiLanguage.T("性能调优", "Performance tuning");
            ClientSize = new Size(680, 470);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(12, 16, 22);
            ForeColor = Color.FromArgb(235, 239, 244);
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
            }

            var accent = new Panel();
            accent.Dock = DockStyle.Top;
            accent.Height = 3;
            accent.BackColor = Color.FromArgb(240, 166, 58);
            Controls.Add(accent);

            AddLabel(this, UiLanguage.T("性能调优", "Performance tuning"),
                18, 8, 400, 30, 15.5F, Color.FromArgb(246, 248, 251), true);
            AddLabel(this,
                UiLanguage.T("显存、解码、预填充和并发分组；保存后下次启动生效。",
                    "Memory, decode, prompt and concurrency; applied on the next start."),
                22, 38, 640, 18, 7.4F, Color.FromArgb(126, 139, 153), false);

            var memoryCard = new CardPanel();
            memoryCard.Location = new Point(18, 64);
            memoryCard.Size = new Size(314, 292);
            memoryCard.BackColor = Color.FromArgb(19, 25, 33);
            memoryCard.BorderColor = Color.FromArgb(40, 51, 63);
            memoryCard.Radius = 14;
            Controls.Add(memoryCard);

            var speedCard = new CardPanel();
            speedCard.Location = new Point(344, 64);
            speedCard.Size = new Size(314, 292);
            speedCard.BackColor = Color.FromArgb(19, 25, 33);
            speedCard.BorderColor = Color.FromArgb(40, 51, 63);
            speedCard.Radius = 14;
            Controls.Add(speedCard);

            AddLabel(memoryCard, UiLanguage.T("显存与上下文", "Memory & context"),
                14, 6, 286, 20, 9.4F, Color.FromArgb(240, 166, 58), true);
            AddLabel(speedCard, UiLanguage.T("速度与并发", "Speed & concurrency"),
                14, 6, 286, 20, 9.4F, Color.FromArgb(240, 166, 58), true);

            var tuning = EngineTuning.Load(root);
            kvIndex = IndexOf(KvValues, tuning.Kv);
            residentIndex = IndexOfResident(tuning.KvResidentTokens, tuning.KvResidentAuto);
            specIndex = IndexOfSpec(tuning.Spec, tuning.SuffixDraft);
            prefillIndex = IndexOf(PrefillValues, NormalizePrefill(tuning.Prefill));

            AddLabel(memoryCard, UiLanguage.T("KV 精度", "KV precision"),
                14, 40, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            kvSelect = new SetupSelect();
            kvSelect.Location = new Point(14, 62);
            kvSelect.Size = new Size(132, 30);
            kvSelect.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular, GraphicsUnit.Point);
            kvSelect.Text = KvLabel(kvIndex);
            kvSelect.MouseUp += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button == MouseButtons.Left)
                {
                    ShowChoiceMenu(kvSelect, KvLabels,
                        delegate(int i)
                        {
                            kvIndex = i;
                            kvSelect.Text = KvLabel(i);
                            UpdateKvResidentUi();
                        });
                }
            };
            memoryCard.Controls.Add(kvSelect);
            AddLabel(memoryCard, UiLanguage.T("质量 / 显存取舍", "Quality vs VRAM"),
                154, 63, 146, 30, 6.8F, Color.FromArgb(106, 119, 133), false);

            AddLabel(memoryCard, UiLanguage.T("KV 驻留", "KV resident"),
                14, 102, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            residentSelect = new SetupSelect();
            residentSelect.Location = new Point(14, 124);
            residentSelect.Size = new Size(132, 30);
            residentSelect.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular, GraphicsUnit.Point);
            residentSelect.Text = ResidentDisplayLabel(residentIndex);
            residentSelect.MouseUp += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button != MouseButtons.Left || !residentSelect.Enabled)
                {
                    return;
                }
                ShowChoiceMenu(residentSelect, ResidentLabelsForMenu(),
                    delegate(int i)
                    {
                        residentIndex = i;
                        residentSelect.Text = ResidentDisplayLabel(i);
                        UpdateResidentDetail();
                    });
            };
            memoryCard.Controls.Add(residentSelect);
            residentDetailLabel = AddLabel(memoryCard, "", 154, 125, 146, 30, 6.8F,
                Color.FromArgb(106, 119, 133), false);

            AddLabel(memoryCard, UiLanguage.T("显存预留 (MiB)", "VRAM reserve (MiB)"),
                14, 164, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            vramInput = new SetupInput();
            vramInput.Location = new Point(14, 186);
            vramInput.Size = new Size(132, 30);
            vramInput.Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular, GraphicsUnit.Point);
            vramInput.Text = tuning.VramReserveMib.ToString(CultureInfo.InvariantCulture);
            memoryCard.Controls.Add(vramInput);
            AddLabel(memoryCard, UiLanguage.T("越低越偏向专家缓存", "Lower favors expert cache"),
                154, 187, 146, 30, 6.8F, Color.FromArgb(106, 119, 133), false);

            AddLabel(memoryCard, UiLanguage.T("内存预留 (MiB)", "RAM reserve (MiB)"),
                14, 226, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            ramInput = new SetupInput();
            ramInput.Location = new Point(14, 248);
            ramInput.Size = new Size(132, 30);
            ramInput.Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular, GraphicsUnit.Point);
            ramInput.Text = tuning.RamReserveMib.ToString(CultureInfo.InvariantCulture);
            memoryCard.Controls.Add(ramInput);
            AddLabel(memoryCard, UiLanguage.T("给系统和浏览器留出", "RAM left for apps"),
                154, 249, 146, 30, 6.8F, Color.FromArgb(106, 119, 133), false);

            AddLabel(speedCard, UiLanguage.T("投机解码", "Speculative decoding"),
                14, 40, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            specSelect = new SetupSelect();
            specSelect.Location = new Point(14, 62);
            specSelect.Size = new Size(132, 30);
            specSelect.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular, GraphicsUnit.Point);
            specSelect.Text = SpecLabel(specIndex);
            specSelect.MouseUp += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button == MouseButtons.Left)
                {
                    ShowChoiceMenu(specSelect, SpecLabels,
                        delegate(int i) { specIndex = i; specSelect.Text = SpecLabel(i); });
                }
            };
            speedCard.Controls.Add(specSelect);
            AddLabel(speedCard, UiLanguage.T("解码吞吐 / 验证开销", "Decode / verification"),
                154, 63, 146, 30, 6.8F, Color.FromArgb(106, 119, 133), false);

            AddLabel(speedCard, UiLanguage.T("Prefill 分块", "Prefill chunk"),
                14, 102, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            prefillSelect = new SetupSelect();
            prefillSelect.Location = new Point(14, 124);
            prefillSelect.Size = new Size(132, 30);
            prefillSelect.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular, GraphicsUnit.Point);
            prefillSelect.Text = PrefillLabel(prefillIndex);
            prefillSelect.MouseUp += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button == MouseButtons.Left)
                {
                    ShowChoiceMenu(prefillSelect, PrefillLabels,
                        delegate(int i)
                        {
                            prefillIndex = i;
                            prefillSelect.Text = PrefillLabel(i);
                            UpdatePrefillDetail();
                        });
                }
            };
            speedCard.Controls.Add(prefillSelect);
            prefillDetailLabel = AddLabel(speedCard, "", 154, 125, 146, 30, 6.8F,
                Color.FromArgb(106, 119, 133), false);
            UpdatePrefillDetail();

            AddLabel(speedCard, UiLanguage.T("Prefill CPU 分担 (%)", "Prefill CPU share (%)"),
                14, 164, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            prefillCpuShareInput = new SetupInput();
            prefillCpuShareInput.Location = new Point(14, 186);
            prefillCpuShareInput.Size = new Size(132, 30);
            prefillCpuShareInput.Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular, GraphicsUnit.Point);
            prefillCpuShareInput.Text = tuning.PrefillCpuSharePercent.ToString(CultureInfo.InvariantCulture);
            prefillCpuShareInput.Enabled = tuning.SupportsPrefillCpuShare;
            speedCard.Controls.Add(prefillCpuShareInput);
            AddLabel(speedCard, tuning.SupportsPrefillCpuShare
                    ? UiLanguage.T("0–100；0 = 全 GPU", "0–100; 0 = all GPU")
                    : UiLanguage.T("仅 Flash-Next 可用", "Flash-Next only"),
                154, 187, 146, 30, 6.8F, Color.FromArgb(106, 119, 133), false);

            AddLabel(speedCard, UiLanguage.T("最大并发", "Max running"),
                14, 226, 214, 16, 9.2F, Color.FromArgb(226, 233, 241), true);
            maxRunningInput = new SetupInput();
            maxRunningInput.Location = new Point(14, 248);
            maxRunningInput.Size = new Size(132, 30);
            maxRunningInput.Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular, GraphicsUnit.Point);
            maxRunningInput.Text = tuning.MaxRunning.ToString(CultureInfo.InvariantCulture);
            speedCard.Controls.Add(maxRunningInput);
            AddLabel(speedCard, UiLanguage.T("1–64；同时请求", "1–64; simultaneous"),
                154, 249, 146, 30, 6.8F, Color.FromArgb(106, 119, 133), false);

            UpdateKvResidentUi();
            statusLabel = AddLabel(this, "", 18, 364, 644, 18,
                7.4F, Color.FromArgb(219, 132, 132), false);
            AddLabel(this,
                UiLanguage.T("写入 7 个上下文配置；KV 驻留按 max-context 封顶；自动停止服务在主界面。",
                    "Written to all 7 context configs; KV capped by max-context. Auto-stop is on the main window."),
                18, 384, 644, 18, 6.8F, Color.FromArgb(106, 119, 133), false);

            var reset = MakeButton(UiLanguage.T("恢复默认", "Reset"), 18, 416, 112, 32, false);
            reset.Click += delegate { ResetDefaults(); };
            Controls.Add(reset);

            var cancel = MakeButton(UiLanguage.T("取消", "Cancel"), 492, 416, 80, 32, false);
            cancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(cancel);

            var save = MakeButton(UiLanguage.T("保存", "Save"), 584, 416, 80, 32, true);
            save.Click += delegate { SaveAndClose(); };
            Controls.Add(save);

            SyncButtonBackgrounds(this);
            UiLanguage.Apply(this);
        }

        private void ResetDefaults()
        {
            EngineTuning defaults = EngineTuning.CreateDefaults(root);
            kvIndex = IndexOf(KvValues, defaults.Kv);
            residentIndex = IndexOfResident(defaults.KvResidentTokens, defaults.KvResidentAuto);
            specIndex = IndexOfSpec(defaults.Spec, defaults.SuffixDraft);
            prefillIndex = IndexOf(PrefillValues, NormalizePrefill(defaults.Prefill));

            kvSelect.Text = KvLabel(kvIndex);
            residentSelect.Text = ResidentDisplayLabel(residentIndex);
            specSelect.Text = SpecLabel(specIndex);
            prefillSelect.Text = PrefillLabel(prefillIndex);
            vramInput.Text = defaults.VramReserveMib.ToString(CultureInfo.InvariantCulture);
            ramInput.Text = defaults.RamReserveMib.ToString(CultureInfo.InvariantCulture);
            prefillCpuShareInput.Text = defaults.PrefillCpuSharePercent.ToString(CultureInfo.InvariantCulture);
            prefillCpuShareInput.Enabled = defaults.SupportsPrefillCpuShare;
            maxRunningInput.Text = defaults.MaxRunning.ToString(CultureInfo.InvariantCulture);

            UpdateKvResidentUi();
            UpdatePrefillDetail();
            ShowStatus(UiLanguage.T("已恢复默认值，点击“保存”后生效。",
                "Defaults restored. Save to apply."), false);
        }

        private void ShowStatus(string text, bool error)
        {
            statusLabel.Text = text;
            statusLabel.ForeColor = error
                ? Color.FromArgb(219, 132, 132)
                : Color.FromArgb(126, 139, 153);
        }

        private void SaveAndClose()
        {
            int vram;
            if (!int.TryParse(vramInput.Text.Trim(), out vram) || vram < 256 || vram > 4096)
            {
                ShowStatus(UiLanguage.T("显存预留请输入 256–4096 MiB。",
                    "VRAM reserve must be 256–4096 MiB."), true);
                return;
            }
            int ram;
            if (!int.TryParse(ramInput.Text.Trim(), out ram) || ram < 512 || ram > 32768)
            {
                ShowStatus(UiLanguage.T("内存预留请输入 512–32768 MiB。",
                    "RAM reserve must be 512–32768 MiB."), true);
                return;
            }
            int maxRunning;
            if (!int.TryParse(maxRunningInput.Text.Trim(), out maxRunning) ||
                maxRunning < 1 || maxRunning > 64)
            {
                ShowStatus(UiLanguage.T("最大并发请输入 1–64。",
                    "Max running must be 1–64."), true);
                return;
            }
            int prefillCpuShare;
            if (!int.TryParse(prefillCpuShareInput.Text.Trim(), out prefillCpuShare) ||
                prefillCpuShare < 0 || prefillCpuShare > 100)
            {
                ShowStatus(UiLanguage.T("Prefill CPU 分担请输入 0–100。",
                    "Prefill CPU share must be 0–100."), true);
                return;
            }

            var tuning = new EngineTuning();
            tuning.Kv = KvValues[Math.Max(0, Math.Min(KvValues.Length - 1, kvIndex))];
            tuning.VramReserveMib = vram;
            tuning.RamReserveMib = ram;
            tuning.Spec = SpecValues[Math.Max(0, Math.Min(SpecValues.Length - 1, specIndex))];
            tuning.SuffixDraft = SuffixValues[Math.Max(0, Math.Min(SuffixValues.Length - 1, specIndex))];
            tuning.Prefill = PrefillValues[Math.Max(0, Math.Min(PrefillValues.Length - 1, prefillIndex))];
            tuning.MaxRunning = maxRunning;
            tuning.PrefillCpuSharePercent = prefillCpuShare;
            tuning.SupportsPrefillCpuShare = prefillCpuShareInput.Enabled;
            tuning.KvResidentAuto = residentIndex == 0;
            tuning.KvResidentTokens = residentIndex == 0
                ? -1
                : ResidentValues[Math.Max(0, Math.Min(ResidentValues.Length - 1, residentIndex))];

            int count;
            try
            {
                if (ensureConfigs != null) ensureConfigs();
                count = tuning.Save(root);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (count == 0)
            {
                ShowStatus(UiLanguage.T("没有找到可写入的配置文件，请先保存运行环境。",
                    "No config file to update. Save the runtime folder first."), true);
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }

        private static string NormalizePrefill(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "auto";
            }
            return value.Trim();
        }

        private static int IndexOf(string[] values, string value)
        {
            for (int i = 0; i < values.Length; i++)
            {
                if (string.Equals(values[i], value, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return 0;
        }

        private static int IndexOfSpec(int spec, int suffix)
        {
            for (int i = 0; i < SpecValues.Length; i++)
            {
                if (SpecValues[i] == spec && SuffixValues[i] == suffix)
                {
                    return i;
                }
            }
            return 1;
        }

        private string KvLabel(int index)
        {
            int normalized = Math.Max(0, Math.Min(KvLabels.Length - 1, index));
            if (normalized == 0)
            {
                return UiLanguage.English ? "int8" : "int8 推荐";
            }
            return KvValues[normalized];
        }

        private string SpecLabel(int index)
        {
            if (!UiLanguage.English)
            {
                return SpecLabels[Math.Max(0, Math.Min(SpecLabels.Length - 1, index))];
            }
            return index == 0 ? "Off" : index == 1 ? "Default · 8 / 3" : "Aggressive · 12 / 4";
        }

        private string PrefillLabel(int index)
        {
            if (index == 0)
            {
                return UiLanguage.English ? "Dynamic" : "动态分配";
            }
            if (!UiLanguage.English)
            {
                return PrefillLabels[Math.Max(0, Math.Min(PrefillLabels.Length - 1, index))];
            }
            return index == 1 ? "8K" : index == 2 ? "16K" : "32K";
        }

        private void UpdatePrefillDetail()
        {
            if (prefillDetailLabel == null)
            {
                return;
            }
            prefillDetailLabel.Text = prefillIndex == 0
                ? UiLanguage.T("按长度/显存动态分配", "Dynamic by length and VRAM")
                : UiLanguage.T("固定分块，方便对比", "Fixed chunk for comparison");
        }

        private string ResidentDisplayLabel(int index)
        {
            int normalized = Math.Max(0, Math.Min(ResidentLabels.Length - 1, index));
            if (normalized == 0)
            {
                int tokens = GpuMemory.RecommendKvResidentTokens(
                    KvValues[Math.Max(0, Math.Min(KvValues.Length - 1, kvIndex))]);
                return UiLanguage.English
                    ? "Dynamic " + TokenLabel(tokens)
                    : "动态分配 " + TokenLabel(tokens);
            }
            return ResidentLabel(normalized);
        }

        private string ResidentLabel(int index)
        {
            int normalized = Math.Max(0, Math.Min(ResidentLabels.Length - 1, index));
            if (normalized == 0)
            {
                int tokens = GpuMemory.RecommendKvResidentTokens(
                    KvValues[Math.Max(0, Math.Min(KvValues.Length - 1, kvIndex))]);
                return UiLanguage.English
                    ? "Dynamic (" + TokenLabel(tokens) + ")"
                    : "动态分配（" + TokenLabel(tokens) + "）";
            }
            if (UiLanguage.English)
            {
                switch (normalized)
                {
                    case 1: return "Off";
                    case 2: return "16K";
                    case 3: return "32K";
                    case 4: return "64K";
                    case 5: return "128K";
                    case 6: return "256K";
                    case 7: return "512K";
                    default: return "1M";
                }
            }
            return ResidentLabels[normalized];
        }

        private string[] ResidentLabelsForMenu()
        {
            var labels = new string[ResidentLabels.Length];
            for (int i = 0; i < labels.Length; i++)
            {
                labels[i] = ResidentLabel(i);
            }
            return labels;
        }

        private string[] ResidentDetails()
        {
            int precisionIndex = Math.Max(0, Math.Min(KvValues.Length - 1, kvIndex));
            string precision = KvValues[precisionIndex];
            string vram = GpuMemory.FormatVram(GpuMemory.TotalMib());
            var details = new string[ResidentLabels.Length];
            for (int i = 0; i < details.Length; i++)
            {
                if (i == 0)
                {
                    details[i] = UiLanguage.English
                        ? vram + "; dynamic by VRAM"
                        : vram + "，按显存动态分配";
                }
                else if (i == 1)
                {
                    details[i] = UiLanguage.T("不预留 KV 驻留", "No resident KV");
                }
                else
                {
                    int mib = GpuMemory.EstimatedKvResidentMib(ResidentValues[i], precision);
                    details[i] = (UiLanguage.English ? "" : "约 ") +
                        mib + " MiB (" + precision + ")";
                }
            }
            return details;
        }

        private int EffectiveResidentTokens()
        {
            if (residentIndex <= 0)
            {
                return GpuMemory.RecommendKvResidentTokens(
                    KvValues[Math.Max(0, Math.Min(KvValues.Length - 1, kvIndex))]);
            }
            return ResidentValues[Math.Max(0, Math.Min(ResidentValues.Length - 1, residentIndex))];
        }

        private void UpdateKvResidentUi()
        {
            if (residentSelect == null)
            {
                return;
            }
            bool packed = BasaltModelInspector.IsPackedKv(
                KvValues[Math.Max(0, Math.Min(KvValues.Length - 1, kvIndex))]);
            residentSelect.Enabled = !packed;
            residentSelect.Cursor = packed ? Cursors.Default : Cursors.Hand;
            residentSelect.Text = packed
                ? UiLanguage.T("不可用", "Unavailable")
                : ResidentDisplayLabel(residentIndex);
            UpdateResidentDetail();
        }

        private void UpdateResidentDetail()
        {
            if (residentDetailLabel == null)
            {
                return;
            }
            string precision = KvValues[Math.Max(0, Math.Min(KvValues.Length - 1, kvIndex))];
            if (BasaltModelInspector.IsPackedKv(precision))
            {
                residentDetailLabel.Text = UiLanguage.T("打包 KV 不支持", "Not with packed KV");
                residentDetailLabel.ForeColor = Color.FromArgb(106, 119, 133);
                return;
            }
            int tokens = EffectiveResidentTokens();
            if (tokens <= 0)
            {
                residentDetailLabel.Text = UiLanguage.T("不预留 KV 驻留", "No resident KV");
                residentDetailLabel.ForeColor = Color.FromArgb(106, 119, 133);
                return;
            }
            int mib = GpuMemory.EstimatedKvResidentMib(tokens, precision);
            int recommended = GpuMemory.RecommendKvResidentTokens(precision);
            bool aboveRecommended = recommended > 0 && tokens > recommended;
            residentDetailLabel.Text = GpuMemory.FormatVram(GpuMemory.TotalMib()) +
                " · " + mib + " MiB (" + precision + ")" +
                (aboveRecommended
                    ? UiLanguage.T(" · 偏高", " · high")
                    : "");
            residentDetailLabel.ForeColor = aboveRecommended
                ? Color.FromArgb(219, 132, 132)
                : Color.FromArgb(106, 119, 133);
        }

        private static int IndexOfResident(int tokens, bool auto)
        {
            if (auto)
            {
                return 0;
            }
            if (tokens <= 0)
            {
                return 1;
            }
            for (int i = 2; i < ResidentValues.Length; i++)
            {
                if (ResidentValues[i] == tokens)
                {
                    return i;
                }
            }
            return 0;
        }

        private static string TokenLabel(int tokens)
        {
            if (tokens <= 0) return UiLanguage.T("关闭", "Off");
            if (tokens >= 1048576) return "1M";
            return (tokens / 1024) + "K";
        }

        private void ShowChoiceMenu(SetupSelect anchor, string[] labels, Action<int> chosen)
        {
            if (activePopup != null && !activePopup.IsDisposed)
            {
                activePopup.Close();
                activePopup = null;
                return;
            }

            int selected = anchor == kvSelect
                ? kvIndex
                : (anchor == residentSelect
                    ? residentIndex
                    : (anchor == specSelect ? specIndex : prefillIndex));
            string[] details;
            if (anchor == kvSelect)
            {
                details = UiLanguage.English
                    ? new[] { "Balanced quality and VRAM", "Higher quality, more VRAM", "8-bit float, less VRAM", "4-bit, lower VRAM", "4-bit, lower VRAM" }
                    : new[] { "质量与显存平衡", "质量更高，显存占用更多", "8-bit 浮点，更省显存", "4-bit，更省显存", "4-bit，更省显存" };
            }
            else if (anchor == residentSelect)
            {
                details = ResidentDetails();
            }
            else if (anchor == specSelect)
            {
                details = UiLanguage.English
                    ? new[] { "Disable speculative decoding", "Recommended balance", "More aggressive, faster decode" }
                    : new[] { "关闭投机解码", "推荐的吞吐与显存平衡", "更激进，显存换速度" };
            }
            else
            {
                details = UiLanguage.English
                    ? new[] { "Dynamic by length and VRAM", "8K prompt chunks", "16K prompt chunks", "32K prompt chunks" }
                    : new[] { "按长度/显存动态分配", "8K 预填充分块", "16K 预填充分块", "32K 预填充分块" };
            }

            var popup = new OptionPopup(anchor, labels, details, selected, delegate(int index)
            {
                chosen(index);
            });
            popup.FormClosed += delegate
            {
                if (activePopup == popup)
                {
                    activePopup = null;
                }
            };
            activePopup = popup;
            Form owner = anchor.FindForm();
            if (owner != null)
            {
                popup.Show(owner);
            }
            else
            {
                popup.Show();
            }
            popup.BringToFront();
            popup.Activate();
        }

        private Label AddLabel(Control parent, string text, int x, int y, int w, int h,
            float size, Color color, bool bold)
        {
            var label = new Label();
            label.AutoSize = false;
            label.Location = new Point(x, y);
            label.Size = new Size(w, h);
            label.Font = new Font("Microsoft YaHei UI", size,
                bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            label.ForeColor = color;
            label.BackColor = Color.Transparent;
            label.Text = text;
            label.UseMnemonic = false;
            label.AutoEllipsis = true;
            label.TextAlign = ContentAlignment.MiddleLeft;
            parent.Controls.Add(label);
            return label;
        }

        private FlatButton MakeButton(string text, int x, int y, int w, int h, bool accent)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(w, h);
            button.Font = new Font("Microsoft YaHei UI", 8.1F,
                accent ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            if (accent)
            {
                button.NormalBack = Color.FromArgb(240, 166, 58);
                button.HoverBack = Color.FromArgb(247, 183, 89);
                button.PressedBack = Color.FromArgb(219, 148, 46);
                button.BorderColor = Color.Transparent;
                button.ForeColor = Color.FromArgb(27, 20, 9);
            }
            else
            {
                button.NormalBack = Color.FromArgb(29, 37, 46);
                button.HoverBack = Color.FromArgb(42, 53, 65);
                button.PressedBack = Color.FromArgb(23, 30, 38);
                button.BorderColor = Color.FromArgb(44, 55, 68);
                button.ForeColor = Color.FromArgb(190, 200, 211);
            }
            button.BackColor = Color.Transparent;
            button.Cursor = Cursors.Hand;
            return button;
        }

        private static void SyncButtonBackgrounds(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                var button = child as FlatButton;
                if (button != null && button.Parent != null)
                {
                    button.BackColor = button.Parent.BackColor;
                }
                SyncButtonBackgrounds(child);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(
                ClientRectangle, Color.FromArgb(11, 15, 21),
                Color.FromArgb(16, 22, 30), 90f))
            {
                e.Graphics.FillRectangle(brush, ClientRectangle);
            }
        }
    }

    internal static class GpuMemory
    {
        private static int cachedTotalMib = int.MinValue;

        internal static int TotalMib()
        {
            if (cachedTotalMib != int.MinValue)
            {
                return cachedTotalMib;
            }
            int total = QueryNvidiaSmi();
            cachedTotalMib = total > 0 ? total : 0;
            return cachedTotalMib;
        }

        internal static int RecommendKvResidentTokens(string kv)
        {
            if (BasaltModelInspector.IsPackedKv(kv))
            {
                return 0;
            }
            int mib = TotalMib();
            int tokens;
            if (mib <= 0)
            {
                // Without a reliable driver query, use the 16 GB default.
                tokens = 32768;
            }
            else if (mib < 13 * 1024)
            {
                tokens = 16384;
            }
            else if (mib < 20 * 1024)
            {
                tokens = 32768;
            }
            else if (mib < 24 * 1024)
            {
                tokens = 65536;
            }
            else if (mib < 30 * 1024)
            {
                tokens = 131072;
            }
            else if (mib < 40 * 1024)
            {
                tokens = 262144;
            }
            else if (mib < 80 * 1024)
            {
                tokens = 524288;
            }
            else
            {
                tokens = 1048576;
            }
            if (IsFp16(kv))
            {
                tokens /= 2;
            }
            return tokens;
        }

        internal static int EstimatedKvResidentMib(int tokens, string kv)
        {
            if (tokens <= 0)
            {
                return 0;
            }
            double factor = IsFp16(kv) ? 2.0 : (BasaltModelInspector.IsPackedKv(kv) ? 0.5 : 1.0);
            return Math.Max(0, (int)Math.Round(tokens / 1024.0 * 2.0 * factor));
        }

        internal static string FormatVram(int mib)
        {
            if (mib <= 0)
            {
                return UiLanguage.T("显存未知", "VRAM unknown");
            }
            if (mib >= 1024)
            {
                return ((int)Math.Round(mib / 1024.0)) + "GB";
            }
            return mib + "MiB";
        }

        private static bool IsFp16(string kv)
        {
            return string.Equals((kv ?? "").Trim(), "fp16", StringComparison.OrdinalIgnoreCase);
        }

        private static int QueryNvidiaSmi()
        {
            string system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string[] candidates =
            {
                "nvidia-smi",
                "nvidia-smi.exe",
                Path.Combine(system32, "nvidia-smi.exe"),
                Path.Combine(programFiles, "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe")
            };
            foreach (string candidate in candidates)
            {
                try
                {
                    var psi = new ProcessStartInfo(candidate,
                        "--query-gpu=memory.total --format=csv,noheader,nounits")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    using (var process = Process.Start(psi))
                    {
                        if (process == null)
                        {
                            continue;
                        }
                        if (!process.WaitForExit(1500))
                        {
                            try { process.Kill(); } catch { }
                            continue;
                        }
                        string text = process.StandardOutput.ReadToEnd();
                        Match match = Regex.Match(text, @"\d+");
                        int value;
                        if (match.Success && int.TryParse(match.Value, out value) && value > 0)
                        {
                            return value;
                        }
                    }
                }
                catch
                {
                }
            }
            return 0;
        }
    }

    internal sealed class OptionPopup : Form
    {
        private readonly string[] labels;
        private readonly string[] details;
        private readonly int selected;
        private readonly Action<int> chosen;
        private readonly Control anchorControl;
        private readonly float scale;
        private readonly Font itemFont;
        private readonly Font detailFont;
        private int hover = -1;
        private bool readyToClose;

        public OptionPopup(Control anchor, string[] labels, string[] details,
            int selected, Action<int> chosen)
        {
            this.labels = labels ?? new string[0];
            this.details = details ?? new string[0];
            this.selected = selected;
            this.chosen = chosen;
            this.anchorControl = anchor;
            scale = UiScale.For(anchor);

            Text = "选择";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(13, 18, 24);
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw, true);

            itemFont = UiScale.CreateFont("Microsoft YaHei UI", 8.6F, FontStyle.Bold, scale);
            detailFont = UiScale.CreateFont("Microsoft YaHei UI", 6.7F, FontStyle.Regular, scale);

            int rowHeight = S(44);
            ClientSize = new Size(
                Math.Max(S(190), anchor.Width),
                S(8) + rowHeight * Math.Max(1, this.labels.Length) + S(8));
            UpdateRegion();

            Point below = anchor.PointToScreen(new Point(0, anchor.Height + S(4)));
            Point above = anchor.PointToScreen(new Point(0, -Height - S(4)));
            Rectangle work = Screen.FromControl(anchor).WorkingArea;
            int x = Math.Max(work.Left + S(4),
                Math.Min(below.X, work.Right - Width - S(4)));
            int y = below.Y;
            if (y + Height > work.Bottom - S(4))
            {
                y = above.Y;
            }
            Location = new Point(x, Math.Max(work.Top + S(4), y));

            Shown += delegate
            {
                readyToClose = true;
                Activate();
            };
            UiMotion.FadeInPopup(this);
        }

        private int S(int value)
        {
            return Math.Max(1, (int)Math.Round(value * scale));
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000;
                return cp;
            }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (readyToClose && !IsCursorOverAnchor())
            {
                Close();
            }
        }

        private bool IsCursorOverAnchor()
        {
            if (anchorControl == null || anchorControl.IsDisposed)
            {
                return false;
            }
            try
            {
                return anchorControl.RectangleToScreen(anchorControl.ClientRectangle)
                    .Contains(Cursor.Position);
            }
            catch
            {
                return false;
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateRegion();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void UpdateRegion()
        {
            if (Width <= 0 || Height <= 0)
            {
                return;
            }
            using (GraphicsPath path = CardPanel.RoundRect(
                       new Rectangle(0, 0, Width, Height), S(13)))
            {
                Region old = Region;
                Region = new Region(path);
                if (old != null)
                {
                    old.Dispose();
                }
            }
        }

        private int RowAt(Point point)
        {
            int top = S(8);
            int rowHeight = S(44);
            if (point.Y < top || point.Y >= top + rowHeight * labels.Length)
            {
                return -1;
            }
            return (point.Y - top) / rowHeight;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int next = RowAt(e.Location);
            if (next != hover)
            {
                hover = next;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != -1)
            {
                hover = -1;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left)
            {
                return;
            }
            int index = RowAt(e.Location);
            if (index < 0)
            {
                return;
            }
            Close();
            if (chosen != null)
            {
                chosen(index);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            e.Graphics.Clear(BackColor);

            Rectangle bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = CardPanel.RoundRect(bounds, S(13)))
            using (var fill = new System.Drawing.Drawing2D.LinearGradientBrush(
                       bounds, Color.FromArgb(29, 36, 46),
                       Color.FromArgb(13, 18, 24), 90f))
            using (var border = new Pen(Color.FromArgb(62, 76, 91), Math.Max(1f, scale * 0.8f)))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(border, path);
            }

            using (var topLight = new Pen(Color.FromArgb(44, 55, 68), Math.Max(1f, scale * 0.7f)))
            {
                e.Graphics.DrawLine(topLight, S(16), S(1), Width - S(16), S(1));
            }

            int top = S(8);
            int rowHeight = S(44);
            for (int i = 0; i < labels.Length; i++)
            {
                Rectangle row = new Rectangle(S(5), top + rowHeight * i,
                    Width - S(10), rowHeight - S(2));
                bool active = i == hover;
                bool isSelected = i == selected;

                if (active || isSelected)
                {
                    using (GraphicsPath rowPath = CardPanel.RoundRect(row, S(8)))
                    using (var rowFill = new System.Drawing.Drawing2D.LinearGradientBrush(
                               row, active ? Color.FromArgb(51, 42, 27) : Color.FromArgb(33, 38, 35),
                               active ? Color.FromArgb(34, 30, 23) : Color.FromArgb(22, 28, 32), 0f))
                    {
                        e.Graphics.FillPath(rowFill, rowPath);
                    }
                    using (var accent = new SolidBrush(isSelected
                               ? Color.FromArgb(240, 166, 58)
                               : Color.FromArgb(132, 103, 60)))
                    {
                        e.Graphics.FillRectangle(accent, row.X + S(1), row.Y + S(9),
                            S(2), row.Height - S(18));
                    }
                }

                int textX = row.X + S(16);
                int textWidth = row.Width - S(54);
                string detail = i < details.Length ? details[i] : null;
                if (!string.IsNullOrEmpty(detail))
                {
                    TextRenderer.DrawText(e.Graphics, labels[i], itemFont,
                        new Rectangle(textX, row.Y + S(5), textWidth, S(20)),
                        active || isSelected
                            ? Color.FromArgb(255, 244, 225)
                            : Color.FromArgb(229, 235, 242),
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    TextRenderer.DrawText(e.Graphics, detail, detailFont,
                        new Rectangle(textX, row.Y + S(23), textWidth, S(15)),
                        active || isSelected
                            ? Color.FromArgb(191, 172, 141)
                            : Color.FromArgb(126, 141, 156),
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }
                else
                {
                    TextRenderer.DrawText(e.Graphics, labels[i], itemFont,
                        new Rectangle(textX, row.Y, textWidth, row.Height),
                        active || isSelected
                            ? Color.FromArgb(255, 244, 225)
                            : Color.FromArgb(229, 235, 242),
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }

                if (isSelected)
                {
                    int cx = row.Right - S(17);
                    int cy = row.Top + row.Height / 2;
                    using (var check = new Pen(Color.FromArgb(240, 166, 58), Math.Max(1.6f, scale * 1.4f)))
                    {
                        check.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                        check.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                        e.Graphics.DrawLine(check, cx - S(5), cy, cx - S(1), cy + S(4));
                        e.Graphics.DrawLine(check, cx - S(1), cy + S(4), cx + S(5), cy - S(4));
                    }
                }

                if (i < labels.Length - 1)
                {
                    using (var sep = new Pen(Color.FromArgb(36, 45, 56), Math.Max(1f, scale * 0.7f)))
                    {
                        e.Graphics.DrawLine(sep, row.X + S(14), row.Bottom + S(1),
                            row.Right - S(14), row.Bottom + S(1));
                    }
                }
            }
        }
    }
}
