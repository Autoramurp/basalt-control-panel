using System;
using System.Collections;
using System.Collections.Generic;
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

        public static EngineTuning Load(string root)
        {
            var tuning = new EngineTuning();
            string path = FindConfig(root);
            if (path == null) return tuning;
            var doc = LauncherConfig.Read(path);
            var engine = LauncherConfig.Section(doc, "engine");
            var model = (Dictionary<string, object>)((IList)doc["models"])[0];
            var effective = new Dictionary<string, object>(engine);
            foreach (var pair in model) effective[pair.Key] = pair.Value;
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
                    if (known && !BasaltModelInspector.CanUseKvResident(info, kv))
                    {
                        engine.Remove("kv-resident");
                        model.Remove("kv-resident");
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
        private static readonly string[] SpecLabels =
            { "关闭", "默认 · 8 / 3", "更激进 · 12 / 4" };
        private static readonly int[] SpecValues = { 0, 8, 12 };
        private static readonly int[] SuffixValues = { 0, 3, 4 };
        private static readonly string[] PrefillLabels =
            { "auto（引擎决定）", "8K", "16K", "32K" };
        private static readonly string[] PrefillValues =
            { "auto", "8192", "16384", "32768" };

        private readonly string root;
        private readonly Action ensureConfigs;
        private readonly SetupSelect kvSelect;
        private readonly SetupInput vramInput;
        private readonly SetupInput ramInput;
        private readonly SetupSelect specSelect;
        private readonly SetupSelect prefillSelect;
        private readonly Label statusLabel;
        private int kvIndex;
        private int specIndex;
        private int prefillIndex;
        private OptionPopup activePopup;

        public EngineTuningForm(string root, Action ensureConfigs = null)
        {
            this.root = root;
            this.ensureConfigs = ensureConfigs;
            Text = UiLanguage.T("性能调优", "Performance tuning");
            ClientSize = new Size(520, 404);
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
                20, 10, 300, 30, 15.5F, Color.FromArgb(246, 248, 251), true);
            AddLabel(this,
                UiLanguage.T("只保留最影响显存、解码和预填充的几项；保存后下次启动服务生效。",
                    "Only the settings that matter most for memory, decode and prefill; applied on the next service start."),
                22, 40, 476, 18, 7.2F, Color.FromArgb(126, 139, 153), false);

            var card = new CardPanel();
            card.Location = new Point(18, 70);
            card.Size = new Size(484, 238);
            card.BackColor = Color.FromArgb(19, 25, 33);
            card.BorderColor = Color.FromArgb(40, 51, 63);
            card.Radius = 14;
            Controls.Add(card);

            var tuning = EngineTuning.Load(root);
            kvIndex = IndexOf(KvValues, tuning.Kv);
            specIndex = IndexOfSpec(tuning.Spec, tuning.SuffixDraft);
            prefillIndex = IndexOf(PrefillValues, NormalizePrefill(tuning.Prefill));

            AddLabel(card, UiLanguage.T("KV 精度", "KV precision"),
                16, 12, 82, 32, 8.8F, Color.FromArgb(226, 233, 241), true);
            kvSelect = new SetupSelect();
            kvSelect.Location = new Point(104, 12);
            kvSelect.Size = new Size(180, 30);
            kvSelect.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Regular, GraphicsUnit.Point);
            kvSelect.Text = KvLabel(kvIndex);
            kvSelect.MouseUp += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button == MouseButtons.Left)
                {
                    ShowChoiceMenu(kvSelect, KvLabels,
                        delegate(int i) { kvIndex = i; kvSelect.Text = KvLabel(i); });
                }
            };
            card.Controls.Add(kvSelect);
            AddLabel(card, UiLanguage.T("质量 / 显存取舍", "Quality vs VRAM"),
                324, 12, 150, 32, 6.8F, Color.FromArgb(106, 119, 133), false);

            AddLabel(card, UiLanguage.T("显存预留", "VRAM reserve"),
                16, 58, 82, 32, 8.8F, Color.FromArgb(226, 233, 241), true);
            vramInput = new SetupInput();
            vramInput.Location = new Point(104, 58);
            vramInput.Size = new Size(180, 30);
            vramInput.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Regular, GraphicsUnit.Point);
            vramInput.Text = tuning.VramReserveMib.ToString(CultureInfo.InvariantCulture);
            card.Controls.Add(vramInput);
            AddLabel(card, "MiB", 290, 58, 28, 32, 7.6F, Color.FromArgb(126, 139, 153), false);
            AddLabel(card, UiLanguage.T("越低越偏向专家缓存，过低会爆显存", "Lower favors expert cache; too low may OOM"),
                324, 58, 150, 32, 6.7F, Color.FromArgb(106, 119, 133), false);

            AddLabel(card, UiLanguage.T("内存预留", "RAM reserve"),
                16, 104, 82, 32, 8.8F, Color.FromArgb(226, 233, 241), true);
            ramInput = new SetupInput();
            ramInput.Location = new Point(104, 104);
            ramInput.Size = new Size(180, 30);
            ramInput.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Regular, GraphicsUnit.Point);
            ramInput.Text = tuning.RamReserveMib.ToString(CultureInfo.InvariantCulture);
            card.Controls.Add(ramInput);
            AddLabel(card, "MiB", 290, 104, 28, 32, 7.6F, Color.FromArgb(126, 139, 153), false);
            AddLabel(card, UiLanguage.T("给系统和浏览器留出的内存", "RAM left for apps"),
                324, 104, 150, 32, 6.7F, Color.FromArgb(106, 119, 133), false);

            AddLabel(card, UiLanguage.T("投机解码", "Speculative decoding"),
                16, 150, 82, 32, 8.8F, Color.FromArgb(226, 233, 241), true);
            specSelect = new SetupSelect();
            specSelect.Location = new Point(104, 150);
            specSelect.Size = new Size(180, 30);
            specSelect.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Regular, GraphicsUnit.Point);
            specSelect.Text = SpecLabel(specIndex);
            specSelect.MouseUp += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button == MouseButtons.Left)
                {
                    ShowChoiceMenu(specSelect, SpecLabels,
                        delegate(int i) { specIndex = i; specSelect.Text = SpecLabel(i); });
                }
            };
            card.Controls.Add(specSelect);
            AddLabel(card, UiLanguage.T("解码吞吐 / 验证开销", "Decode throughput / verification"),
                324, 150, 150, 32, 6.7F, Color.FromArgb(106, 119, 133), false);

            AddLabel(card, UiLanguage.T("Prefill 分块", "Prefill chunk"),
                16, 196, 82, 32, 8.8F, Color.FromArgb(226, 233, 241), true);
            prefillSelect = new SetupSelect();
            prefillSelect.Location = new Point(104, 196);
            prefillSelect.Size = new Size(180, 30);
            prefillSelect.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Regular, GraphicsUnit.Point);
            prefillSelect.Text = PrefillLabel(prefillIndex);
            prefillSelect.MouseUp += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button == MouseButtons.Left)
                {
                    ShowChoiceMenu(prefillSelect, PrefillLabels,
                        delegate(int i) { prefillIndex = i; prefillSelect.Text = PrefillLabel(i); });
                }
            };
            card.Controls.Add(prefillSelect);
            AddLabel(card, UiLanguage.T("首 token 速度 / 显存峰值", "Time to first token / VRAM peak"),
                324, 196, 150, 32, 6.7F, Color.FromArgb(106, 119, 133), false);

            statusLabel = AddLabel(this, "", 20, 312, 360, 20,
                7.2F, Color.FromArgb(219, 132, 132), false);
            AddLabel(this,
                UiLanguage.T("会写入全部上下文配置文件；KV 会按每个模型支持的格式自动校正。",
                    "Written to all context configs; KV is corrected to each model's supported format."),
                20, 332, 480, 18, 6.9F, Color.FromArgb(106, 119, 133), false);

            var cancel = MakeButton(UiLanguage.T("取消", "Cancel"), 326, 356, 84, 30, false);
            cancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(cancel);

            var save = MakeButton(UiLanguage.T("保存", "Save"), 420, 356, 84, 30, true);
            save.Click += delegate { SaveAndClose(); };
            Controls.Add(save);

            SyncButtonBackgrounds(this);
            UiLanguage.Apply(this);
        }

        private void SaveAndClose()
        {
            int vram;
            if (!int.TryParse(vramInput.Text.Trim(), out vram) || vram < 256 || vram > 4096)
            {
                statusLabel.Text = UiLanguage.T("显存预留请输入 256–4096 MiB。",
                    "VRAM reserve must be 256–4096 MiB.");
                return;
            }
            int ram;
            if (!int.TryParse(ramInput.Text.Trim(), out ram) || ram < 512 || ram > 32768)
            {
                statusLabel.Text = UiLanguage.T("内存预留请输入 512–32768 MiB。",
                    "RAM reserve must be 512–32768 MiB.");
                return;
            }

            var tuning = new EngineTuning();
            tuning.Kv = KvValues[Math.Max(0, Math.Min(KvValues.Length - 1, kvIndex))];
            tuning.VramReserveMib = vram;
            tuning.RamReserveMib = ram;
            tuning.Spec = SpecValues[Math.Max(0, Math.Min(SpecValues.Length - 1, specIndex))];
            tuning.SuffixDraft = SuffixValues[Math.Max(0, Math.Min(SuffixValues.Length - 1, specIndex))];
            tuning.Prefill = PrefillValues[Math.Max(0, Math.Min(PrefillValues.Length - 1, prefillIndex))];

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
                statusLabel.Text = UiLanguage.T("没有找到可写入的配置文件，请先保存运行环境。",
                    "No config file to update. Save the runtime folder first.");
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
            return UiLanguage.English
                ? (index == 0 ? "int8 (recommended)" :
                   index == 1 ? "fp16 (higher quality)" :
                   index == 2 ? "fp8 (less VRAM)" :
                   index == 3 ? "nvfp4 (less VRAM)" : "q4_0 (less VRAM)")
                : KvLabels[Math.Max(0, Math.Min(KvLabels.Length - 1, index))];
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
            if (!UiLanguage.English)
            {
                return PrefillLabels[Math.Max(0, Math.Min(PrefillLabels.Length - 1, index))];
            }
            return index == 0 ? "auto (engine decides)" :
                index == 1 ? "8K" : index == 2 ? "16K" : "32K";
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
                : (anchor == specSelect ? specIndex : prefillIndex);
            string[] details;
            if (anchor == kvSelect)
            {
                details = UiLanguage.English
                    ? new[] { "Balanced quality and VRAM", "Higher quality, more VRAM", "8-bit float, less VRAM", "4-bit, lower VRAM", "4-bit, lower VRAM" }
                    : new[] { "质量与显存平衡", "质量更高，显存占用更多", "8-bit 浮点，更省显存", "4-bit，更省显存", "4-bit，更省显存" };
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
                    ? new[] { "Engine chooses automatically", "8K prompt chunks", "16K prompt chunks", "32K prompt chunks" }
                    : new[] { "由引擎自动选择", "8K 预填充分块", "16K 预填充分块", "32K 预填充分块" };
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
