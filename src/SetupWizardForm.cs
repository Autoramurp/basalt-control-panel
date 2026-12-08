using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class SetupWizardForm : ScaledForm
    {
        internal static readonly string[] ContextLabels =
            { "128K", "192K", "256K", "384K", "512K", "768K", "1M" };
        internal static readonly string[] ContextConfigs =
        {
            "basalt_config_128k.json",
            "basalt_config_192k.json",
            "basalt_config_256k.json",
            "basalt_config_384k.json",
            "basalt_config.json",
            "basalt_config_768k.json",
            "basalt_config_1m.json"
        };
        internal static readonly long[] ContextTokens =
            { 131072, 196608, 262144, 393216, 524288, 786432, 1048576 };
        internal const int DefaultContextIndex = 4;

        internal static long ContextTokensForConfig(string config)
        {
            if (string.IsNullOrWhiteSpace(config)) return 0;
            for (int i = 0; i < ContextConfigs.Length; i++)
            {
                if (string.Equals(ContextConfigs[i], config, StringComparison.OrdinalIgnoreCase))
                {
                    return ContextTokens[i];
                }
            }
            return 0;
        }

        private readonly string launcherDir;
        private readonly SetupInput rootBox;
        private readonly Label exeStatus;
        private readonly Label serveStatus;
        private readonly Label venvStatus;
        private readonly Label configStatus;
        private readonly SetupSelect modelSelect;
        private readonly SetupSelect contextSelect;
        private readonly Label contextHint;
        private readonly Label modelStatus;
        private readonly Label progressLabel;
        private readonly SetupProgressBar progressBar;
        private readonly FlatButton installButton;
        private readonly FlatButton finishButton;
        private readonly FlatButton browseButton;
        private readonly FlatButton rescanButton;
        private readonly FlatButton openRootButton;
        private readonly FlatButton openModelsButton;
        private readonly FlatButton langButton;
        private readonly FlatButton tuningButton;
        private List<SetupModelEntry> models = new List<SetupModelEntry>();
        private SetupModelEntry selectedModel;
        private string preferredModel;
        private int selectedContext;
        private bool installing;
        private CancellationTokenSource modelDownload;
        public bool TuningChanged { get; private set; }
        private OptionPopup modelMenu;
        private OptionPopup contextMenu;

        public string SelectedRoot { get; private set; }
        public string SelectedModelPath { get; private set; }
        public string SelectedModelAlias { get; private set; }
        public int SelectedContextIndex { get; private set; }
        public bool HasModel { get; private set; }
        public int GeneratedConfigCount { get; private set; }

        public SetupWizardForm(string initialRoot, int initialContext, string initialModel = null)
        {
            launcherDir = LauncherStorage.LauncherDirectory;
            SelectedRoot = initialRoot;
            preferredModel = initialModel;
            SelectedContextIndex = initialContext;

            Text = "配置 Basalt";
            ClientSize = new Size(760, 560);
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

            AddLabel(this, "配置 Basalt", 28, 14, 420, 38, 20F,
                Color.FromArgb(246, 248, 251), true);
            AddLabel(this, "BASALT CONTROL PANEL", 430, 22, 180, 18,
                7.0F, Color.FromArgb(94, 107, 121), true).TextAlign = ContentAlignment.MiddleRight;

            langButton = MakeLanguageButton("中文", 650, 17, 64);
            langButton.Click += delegate { SetLanguage(!UiLanguage.English); };
            Controls.Add(langButton);

            var envCard = new CardPanel();
            envCard.Location = new Point(28, 62);
            envCard.Size = new Size(704, 184);
            envCard.BackColor = Color.FromArgb(19, 25, 33);
            envCard.BorderColor = Color.FromArgb(40, 51, 63);
            envCard.Radius = 16;
            Controls.Add(envCard);

            AddStep(envCard, "1", 22, 14);
            AddLabel(envCard, "运行环境", 56, 12, 240, 28, 11.5F,
                Color.FromArgb(239, 243, 247), true);
            var envHelpLink = AddLabel(envCard, "手动配置说明  ›", 520, 15, 156, 22,
                7.4F, Color.FromArgb(201, 161, 96), false);
            envHelpLink.Cursor = Cursors.Hand;
            envHelpLink.Click += delegate { ShowManualSetupHelp(); };
            AddLabel(envCard, "解压官方 ZIP 后选择根目录；也可以直接在线配置。", 56, 40, 620, 18,
                7.7F, Color.FromArgb(126, 139, 153), false);

            rootBox = new SetupInput();
            rootBox.Location = new Point(56, 66);
            rootBox.Size = new Size(498, 30);
            rootBox.Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular, GraphicsUnit.Point);
            rootBox.Text = initialRoot ?? "";
            envCard.Controls.Add(rootBox);

            browseButton = MakeButton("选择目录…", 566, 66, 112, 30, false);
            browseButton.Click += delegate { BrowseRoot(); };
            envCard.Controls.Add(browseButton);

            exeStatus = AddStatus(envCard, "bin\\basalt.exe", 56, 100, 148);
            serveStatus = AddStatus(envCard, "serve", 212, 100, 92);
            venvStatus = AddStatus(envCard, ".venv", 312, 100, 110);
            configStatus = AddStatus(envCard, "配置文件", 430, 100, 224);

            installButton = MakeButton("立即在线配置", 56, 128, 154, 30, true);
            installButton.Click += async delegate { await InstallEnvironmentAsync(); };
            envCard.Controls.Add(installButton);

            var checkButton = MakeButton("重新检查", 220, 128, 96, 30, false);
            checkButton.Click += delegate { RefreshEnvironment(); };
            envCard.Controls.Add(checkButton);

            openRootButton = MakeButton("打开目录", 326, 128, 92, 30, false);
            openRootButton.Click += delegate { OpenFolder(rootBox.Text.Trim()); };
            envCard.Controls.Add(openRootButton);

            progressLabel = AddLabel(envCard, "", 430, 132, 248, 20,
                7.2F, Color.FromArgb(106, 119, 133), false);
            progressLabel.TextAlign = ContentAlignment.MiddleRight;

            progressBar = new SetupProgressBar();
            progressBar.Location = new Point(430, 158);
            progressBar.Size = new Size(248, 8);
            progressBar.Visible = false;
            envCard.Controls.Add(progressBar);

            AddLabel(envCard, "只替换引擎，不会动 models 和模型。", 56, 166, 236, 18,
                7.1F, Color.FromArgb(96, 109, 123), false);
            var envDownloadLink = AddLabel(envCard, "官方下载：github.com/jesdga95/basalt/releases  ›",
                300, 166, 360, 18, 7.1F, Color.FromArgb(201, 161, 96), false);
            envDownloadLink.Cursor = Cursors.Hand;
            envDownloadLink.Click += delegate { OpenExternal("https://github.com/jesdga95/basalt/releases"); };

            var modelCard = new CardPanel();
            modelCard.Location = new Point(28, 256);
            modelCard.Size = new Size(704, 156);
            modelCard.BackColor = Color.FromArgb(19, 25, 33);
            modelCard.BorderColor = Color.FromArgb(40, 51, 63);
            modelCard.Radius = 16;
            Controls.Add(modelCard);

            AddStep(modelCard, "2", 22, 14);
            AddLabel(modelCard, "模型", 56, 12, 240, 28, 11.5F,
                Color.FromArgb(239, 243, 247), true);
            AddLabel(modelCard, "支持 Basalt 模型；可下载 Qwen4-35B-A3B-NVFP4.basalt 等文件，放入 models 文件夹。", 56, 40, 640, 18,
                7.7F, Color.FromArgb(126, 139, 153), false);

            modelSelect = new SetupSelect();
            modelSelect.Location = new Point(56, 66);
            modelSelect.Size = new Size(498, 30);
            modelSelect.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Regular, GraphicsUnit.Point);
            modelSelect.Text = "正在扫描模型…";
            modelSelect.Click += delegate { ShowModelMenu(); };
            modelCard.Controls.Add(modelSelect);

            rescanButton = MakeButton("重新扫描", 566, 65, 112, 30, false);
            rescanButton.Click += delegate { RefreshModelChoices(); };
            modelCard.Controls.Add(rescanButton);

            modelStatus = AddLabel(modelCard, "", 56, 96, 640, 28,
                7.4F, Color.FromArgb(126, 139, 153), false);

            openModelsButton = MakeButton("打开模型文件夹", 56, 126, 128, 26, false);
            openModelsButton.Click += delegate { OpenModelsFolder(); };
            modelCard.Controls.Add(openModelsButton);

            var downloadLink = AddLabel(modelCard, "Hugging Face  ›", 196, 128, 160, 22,
                7.5F, Color.FromArgb(201, 161, 96), false);
            downloadLink.Cursor = Cursors.Hand;
            downloadLink.Click += async delegate { await DownloadModelAsync(downloadLink); };

            var modelScopeLink = AddLabel(modelCard, "ModelScope  ›", 376, 128, 164, 22,
                7.5F, Color.FromArgb(201, 161, 96), false);
            modelScopeLink.Cursor = Cursors.Hand;
            modelScopeLink.Click += delegate { OpenExternal("https://www.modelscope.cn/models"); };

            var contextCard = new CardPanel();
            contextCard.Location = new Point(28, 422);
            contextCard.Size = new Size(704, 76);
            contextCard.BackColor = Color.FromArgb(19, 25, 33);
            contextCard.BorderColor = Color.FromArgb(40, 51, 63);
            contextCard.Radius = 16;
            Controls.Add(contextCard);

            AddStep(contextCard, "3", 22, 12);
            AddLabel(contextCard, "上下文", 56, 10, 240, 28, 11.5F,
                Color.FromArgb(239, 243, 247), true);
            contextHint = AddLabel(contextCard, "128K–1M；512K 推荐；1M 需要更多内存。", 300, 42, 380, 18,
                7.5F, Color.FromArgb(126, 139, 153), false);
            tuningButton = MakeButton("性能调优", 534, 10, 144, 26, false);
            tuningButton.Font = new Font("Microsoft YaHei UI", 7.6F, FontStyle.Regular, GraphicsUnit.Point);
            tuningButton.Click += delegate { ShowEngineTuning(); };
            contextCard.Controls.Add(tuningButton);

            int requestedContext = (initialContext >= 0 && initialContext < ContextLabels.Length)
                ? initialContext : DefaultContextIndex;
            selectedContext = requestedContext;

            contextSelect = new SetupSelect();
            contextSelect.Location = new Point(56, 38);
            contextSelect.Size = new Size(220, 28);
            contextSelect.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Regular, GraphicsUnit.Point);
            contextSelect.Text = ContextLabels[selectedContext] + "  ·  " +
                ContextTokens[selectedContext].ToString("N0") + " tokens";
            contextSelect.Click += delegate { ShowContextMenu(); };
            contextCard.Controls.Add(contextSelect);

            var log = MakeButton("打开日志", 28, 514, 100, 30, false);
            log.Icon = FlatIcon.Document;
            log.Click += delegate { OpenLog(); };
            Controls.Add(log);

            var cancel = MakeButton("取消", 482, 514, 80, 30, false);
            cancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(cancel);

            finishButton = MakeButton("保存配置", 574, 513, 158, 32, true);
            finishButton.Click += delegate
            {
                try { FinishSetup(); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            Controls.Add(finishButton);

            rootBox.TextChanged += delegate { RefreshEnvironment(); RefreshModelChoices(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e) { if (installing) { e.Cancel = true; if (modelDownload != null) modelDownload.Cancel(); } };

            RefreshEnvironment();
            RefreshModelChoices();
            SyncButtonBackgrounds(this);
            UiLanguage.Apply(this);
            UpdateLanguageButton();
            Shown += delegate
            {
                Activate();
                BringToFront();
                if (rootBox != null)
                {
                    rootBox.SelectionStart = rootBox.Text.Length;
                    rootBox.SelectionLength = 0;
                }
                BeginInvoke(new Action(delegate
                {
                    Activate();
                    BringToFront();
                }));
            };
        }

        internal static bool HasUsableModel(string root)
        {
            return ScanModels(root).Count > 0;
        }

        internal static string FindModelsFolder(string root, bool create)
        {
            try
            {
                string folder = Path.Combine(root, "models");
                if (Directory.Exists(folder))
                {
                    return folder;
                }
                string upper = Path.Combine(root, "Models");
                if (Directory.Exists(upper))
                {
                    return upper;
                }
                if (create)
                {
                    Directory.CreateDirectory(folder);
                    return folder;
                }
                return folder;
            }
            catch
            {
                return Path.Combine(root, "models");
            }
        }

        internal static List<SetupModelEntry> ScanModels(string root)
        {
            var result = new List<SetupModelEntry>();
            try
            {
                string folder = FindModelsFolder(root, false);
                if (!Directory.Exists(folder))
                {
                    return result;
                }
                foreach (string path in Directory.GetFiles(folder, "*.basalt", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        string full = Path.GetFullPath(path);
                        if (!BasaltModelValidator.IsUsable(full))
                        {
                            continue;
                        }
                        var info = new FileInfo(full);
                        result.Add(new SetupModelEntry(
                            full,
                            Path.GetFileNameWithoutExtension(full),
                            info.Length));
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
            result.Sort(delegate(SetupModelEntry a, SetupModelEntry b)
            {
                return string.Compare(a.Alias, b.Alias, StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }

        private void RefreshEnvironment()
        {
            if (rootBox == null || exeStatus == null)
            {
                return;
            }

            string root = rootBox.Text.Trim();
            bool valid = IsBasaltRoot(root);
            bool hasServe = valid && Directory.Exists(Path.Combine(root, "serve"));
            bool hasVenv = valid && File.Exists(RuntimeEnvironment.Python(root));
            int configs = 0;
            int invalid = 0;
            if (valid)
            {
                foreach (string name in ContextConfigs)
                {
                    string path = Path.Combine(root, name);
                    if (!File.Exists(path)) continue;
                    string reason;
                    if (LauncherConfig.IsUsableConfig(path, out reason)) configs++;
                    else invalid++;
                }
            }

            SetStatus(exeStatus, valid, "bin\\basalt.exe", true);
            SetStatus(serveStatus, hasServe, "serve", true);
            SetStatus(venvStatus, hasVenv, UiLanguage.T("Python 环境", "Python runtime"), true);

            if (configs >= ContextConfigs.Length)
            {
                configStatus.Text = UiLanguage.English
                    ? "✓ " + ContextConfigs.Length + " context configs"
                    : "✓ " + ContextConfigs.Length + " 个上下文配置";
                configStatus.ForeColor = Color.FromArgb(78, 211, 154);
            }
            else if (configs > 0 || invalid > 0)
            {
                int missing = ContextConfigs.Length - configs - invalid;
                configStatus.Text = UiLanguage.English
                    ? "△ " + configs + "/" + ContextConfigs.Length + " usable; " +
                      invalid + " broken, " + missing + " missing"
                    : "△ " + configs + "/" + ContextConfigs.Length + " 可用；" +
                      invalid + " 个损坏，" + missing + " 个缺失";
                configStatus.ForeColor = Color.FromArgb(240, 188, 116);
            }
            else
            {
                configStatus.Text = valid
                    ? UiLanguage.T("△ 将生成 7 个配置",
                        "△ " + ContextConfigs.Length + " configs will be created")
                    : UiLanguage.T("✗ 配置文件", "✗ Config files");
                configStatus.ForeColor = valid
                    ? Color.FromArgb(240, 188, 116)
                    : Color.FromArgb(224, 132, 132);
            }

            installButton.Text = valid
                ? (hasServe && !hasVenv
                    ? UiLanguage.T("安装 Python 环境", "Install Python runtime")
                    : UiLanguage.T("修复 / 更新引擎", "Repair / update engine"))
                : UiLanguage.T("立即在线配置", "Install online");
            finishButton.Enabled = valid && hasServe && hasVenv && !installing;
            if (!valid)
            {
                progressLabel.Text = UiLanguage.T("请选择有效目录，或立即在线配置。",
                    "Choose a valid folder, or install online.");
                progressLabel.ForeColor = Color.FromArgb(224, 158, 126);
            }
            else if (progressLabel.Text.IndexOf("请选择", StringComparison.Ordinal) >= 0)
            {
                progressLabel.Text = "";
            }

            if (valid && (configs < ContextConfigs.Length || invalid > 0))
            {
                progressLabel.Text = invalid > 0
                    ? UiLanguage.T("保存时会备份并修复无效配置，再补齐缺失项",
                        "Broken configs are backed up and rebuilt; missing ones are added on save.")
                    : UiLanguage.T("保存时会补齐缺失的上下文配置",
                        "Missing context configs will be added on save.");
                progressLabel.ForeColor = Color.FromArgb(150, 162, 176);
            }
        }

        private void RefreshModelChoices()
        {
            if (modelSelect == null)
            {
                return;
            }

            string root = rootBox.Text.Trim();
            models = ScanModels(root);
            selectedModel = models.Find(delegate(SetupModelEntry item)
            {
                return string.Equals(item.Path, preferredModel, StringComparison.OrdinalIgnoreCase);
            }) ?? (models.Count > 0 ? models[0] : null);
            modelSelect.Text = selectedModel == null
                ? UiLanguage.T("未找到可用模型", "No usable model found")
                : selectedModel.ToString();

            string folder = FindModelsFolder(root, IsBasaltRoot(root));
            if (!IsBasaltRoot(root))
            {
                modelStatus.Text = UiLanguage.T(
                    "选择运行目录后，这里会自动读取 models 文件夹。",
                    "Choose the runtime folder to scan the models folder automatically.");
                modelStatus.ForeColor = Color.FromArgb(126, 139, 153);
                return;
            }
            if (models.Count > 0)
            {
                modelStatus.Text = UiLanguage.English
                    ? "✓ Found " + models.Count + " usable model(s)."
                    : "✓ 已找到 " + models.Count + " 个可用模型。";
                modelStatus.ForeColor = Color.FromArgb(78, 211, 154);
                return;
            }

            bool hadFiles = false;
            try
            {
                hadFiles = Directory.Exists(folder) &&
                    Directory.GetFiles(folder, "*.basalt", SearchOption.TopDirectoryOnly).Length > 0;
            }
            catch
            {
            }
            if (hadFiles)
            {
                modelStatus.Text = UiLanguage.T(
                    "△ models 里有 .basalt 文件，但没有通过 Basalt v2 文件头校验。",
                    "△ The models folder has .basalt files, but none passed the Basalt v2 header check.");
                modelStatus.ForeColor = Color.FromArgb(240, 188, 116);
            }
            else
            {
                modelStatus.Text = UiLanguage.T(
                    "△ 还没有模型。请把 .basalt 放到：",
                    "△ No model yet. Put a .basalt file in: ") + folder;
                modelStatus.ForeColor = Color.FromArgb(240, 188, 116);
            }
        }

        private void ShowModelMenu()
        {
            if (installing)
            {
                return;
            }
            if (modelMenu != null && !modelMenu.IsDisposed)
            {
                modelMenu.Close();
                modelMenu = null;
                return;
            }

            string[] labels;
            string[] details;
            int selectedIndex = -1;
            if (models.Count == 0)
            {
                labels = new[] { UiLanguage.T("没有可用模型", "No model available") };
                details = new[] { UiLanguage.T("把 .basalt 文件放进 models 文件夹", "Put a .basalt file in the models folder") };
            }
            else
            {
                labels = new string[models.Count];
                details = new string[models.Count];
                for (int i = 0; i < models.Count; i++)
                {
                    labels[i] = models[i].ToString();
                    details[i] = string.Empty;
                    if (models[i] == selectedModel)
                    {
                        selectedIndex = i;
                    }
                }
            }

            var popup = new OptionPopup(modelSelect, labels, details, selectedIndex,
                delegate(int index)
                {
                    if (index >= 0 && index < models.Count)
                    {
                        selectedModel = models[index];
                        preferredModel = selectedModel.Path;
                        modelSelect.Text = models[index].ToString();
                    }
                });
            popup.FormClosed += delegate
            {
                if (modelMenu == popup)
                {
                    modelMenu = null;
                }
            };
            modelMenu = popup;
            popup.Show(this);
            popup.BringToFront();
            popup.Activate();
        }

        private void ShowContextMenu()
        {
            if (installing)
            {
                return;
            }
            if (contextMenu != null && !contextMenu.IsDisposed)
            {
                contextMenu.Close();
                contextMenu = null;
                return;
            }

            string[] labels = new string[ContextLabels.Length];
            string[] details = new string[ContextLabels.Length];
            for (int i = 0; i < ContextLabels.Length; i++)
            {
                labels[i] = ContextLabels[i];
                details[i] = ContextTokens[i].ToString("N0") + " tokens";
            }

            var popup = new OptionPopup(contextSelect, labels, details, selectedContext,
                delegate(int index) { SelectContext(index); });
            popup.FormClosed += delegate
            {
                if (contextMenu == popup)
                {
                    contextMenu = null;
                }
            };
            contextMenu = popup;
            popup.Show(this);
            popup.BringToFront();
            popup.Activate();
        }

        private void SelectContext(int index)
        {
            if (index < 0 || index >= ContextLabels.Length)
            {
                return;
            }
            selectedContext = index;
            contextSelect.Text = ContextLabels[selectedContext] + "  ·  " +
                ContextTokens[selectedContext].ToString("N0") + " tokens";
            contextSelect.Invalidate();
        }

        private void BrowseRoot()
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择 Basalt 根目录（包含 bin\\basalt.exe）或新的安装目录";
                dialog.ShowNewFolderButton = true;
                dialog.SelectedPath = rootBox.Text.Trim();
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    rootBox.Text = dialog.SelectedPath;
                    RefreshEnvironment();
                    RefreshModelChoices();
                }
            }
        }

        private void OpenModelsFolder()
        {
            string root = rootBox.Text.Trim();
            if (!IsBasaltRoot(root))
            {
                MessageBox.Show(this, "请先选择有效的 Basalt 目录。", "配置 Basalt",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string folder = FindModelsFolder(root, true);
            OpenFolder(folder);
        }

        private void FinishSetup()
        {
            string root = rootBox.Text.Trim();
            if (!IsBasaltRoot(root))
            {
                MessageBox.Show(this,
                    "这个目录还不是 Basalt 运行目录。\n请选择包含 bin\\basalt.exe 的目录，或点“立即在线配置”。",
                    "配置 Basalt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            SetupModelEntry entry = selectedModel;
            if (entry == null)
            {
                DialogResult answer = MessageBox.Show(this,
                    "还没有找到可用的 .basalt 模型。\n可以先保存目录，之后再把模型放进 models；现在保存吗？",
                    "配置 Basalt", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes)
                {
                    return;
                }
            }

            string modelPath = entry == null ? null : entry.Path;
            string alias = entry == null ? "local-model" : entry.Alias;

            int contextIndex = selectedContext;
            BasaltModelInfo info = modelPath == null ? null : BasaltModelInspector.Inspect(modelPath);
            if (info != null && info.Valid && info.ContextLength > 0)
            {
                while (contextIndex > 0 && ContextTokens[contextIndex] > info.ContextLength)
                {
                    contextIndex--;
                }
            }
            if (contextIndex != selectedContext)
            {
                selectedContext = contextIndex;
                contextSelect.Text = ContextLabels[contextIndex] + "  ·  " +
                    ContextTokens[contextIndex].ToString("N0") + " tokens";
            }
            int generated = modelPath == null ? 0 : EnsureConfigs(root, modelPath, alias);

            SelectedRoot = Path.GetFullPath(root);
            SelectedModelPath = modelPath;
            SelectedModelAlias = modelPath == null ? null : alias;
            HasModel = modelPath != null;
            SelectedContextIndex = contextIndex;
            if (SelectedContextIndex < 0 || SelectedContextIndex >= ContextLabels.Length)
            {
                SelectedContextIndex = DefaultContextIndex;
            }
            GeneratedConfigCount = generated;

            DialogResult = DialogResult.OK;
            Close();
        }

        private void ShowEngineTuning()
        {
            string target = rootBox == null ? SelectedRoot : rootBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(target))
            {
                target = SelectedRoot;
            }
            try
            {
                using (var dialog = new EngineTuningForm(target, delegate
                {
                    if (selectedModel != null) EnsureConfigs(target, selectedModel.Path, selectedModel.Alias);
                }))
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        TuningChanged = true;
                        progressLabel.Text = UiLanguage.T("性能参数已保存，下次启动服务生效。",
                            "Performance settings saved; restart the service to apply.");
                        progressLabel.ForeColor = Color.FromArgb(78, 211, 154);
                    }
                }
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private async Task DownloadModelAsync(Label link)
        {
            if (modelDownload != null) { modelDownload.Cancel(); return; }
            if (installing) return;
            string root = rootBox.Text.Trim();
            if (!IsBasaltRoot(root))
            {
                MessageBox.Show(this, UiLanguage.T("请先完成上方运行环境安装。", "Install the runtime first."), Text);
                return;
            }
            string folder = FindModelsFolder(root, true);
            if (!File.Exists(Path.Combine(folder, ModelDownload.Name)) &&
                MessageBox.Show(this, UiLanguage.T("从 Hugging Face 下载 " + ModelDownload.DisplayName + "？需要约 34.4 GB 磁盘空间。",
                    "Download " + ModelDownload.DisplayName + " from Hugging Face? It requires about 34.4 GB of disk space.") +
                    Environment.NewLine + folder, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            installing = true;
            SetInstalling(true);
            modelDownload = new CancellationTokenSource();
            var token = modelDownload.Token;
            string label = link.Text;
            link.Text = UiLanguage.T("暂停下载", "Pause download");
            var progress = new Progress<int>(p => {
                modelStatus.Text = p < 0
                    ? UiLanguage.T("正在校验模型…", "Verifying model…") : p + "%";
                ShowProgress(p >= 0 ? (int?)p : null);
            });
            try
            {
                preferredModel = await Task.Run(() => ModelDownload.Fetch(folder, token, progress));
                ShowProgress(100);
                RefreshModelChoices();
            }
            catch (Exception ex)
            {
                modelStatus.Text = token.IsCancellationRequested ? UiLanguage.T("下载已暂停", "Download paused") : ex.Message;
                if (!token.IsCancellationRequested) MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                modelDownload.Dispose();
                modelDownload = null;
                link.Text = label;
                installing = false;
                SetInstalling(false);
                RefreshEnvironment();
            }
        }

        internal static int EnsureConfigs(string root, string modelPath, string alias)
        {
            int written = 0;
            string modelRelative = ModelRelative(root, modelPath);
            string cacheDir = CacheDir(root, alias);
            BasaltModelInfo info = BasaltModelInspector.Inspect(modelPath);
            for (int i = 0; i < ContextConfigs.Length; i++)
            {
                string path = Path.Combine(root, ContextConfigs[i]);
                if (File.Exists(path))
                {
                    string reason;
                    bool usable = LauncherConfig.IsUsableConfig(path, out reason);
                    if (usable && ConfigUsesModel(root, path, modelPath,
                            BasaltModelInspector.ClampContext(info, ContextTokens[i])))
                    {
                        continue;
                    }
                    if (usable)
                    {
                        // Keep a copy before replacing a valid config that
                        // belongs to another model; never delete user edits.
                        try
                        {
                            File.Copy(path, path + ".previous-" + Guid.NewGuid().ToString("N"));
                        }
                        catch (IOException)
                        {
                        }
                        catch (UnauthorizedAccessException)
                        {
                        }
                    }
                    else
                    {
                        string backup = path + ".invalid-" + Guid.NewGuid().ToString("N");
                        bool backedUp = false;
                        try
                        {
                            File.Move(path, backup);
                            backedUp = true;
                        }
                        catch
                        {
                            try
                            {
                                File.Copy(path, backup, true);
                                backedUp = true;
                            }
                            catch
                            {
                            }
                        }
                        if (!backedUp)
                        {
                            throw new IOException("无法备份损坏的配置：" + path);
                        }
                    }
                }
                LauncherConfig.Write(path, BuildConfig(
                    modelRelative, alias, cacheDir,
                    BasaltModelInspector.ClampContext(info, ContextTokens[i]), info));
                written++;
            }
            return written;
        }

        private static bool ConfigUsesModel(string root, string configPath, string modelPath,
            long expectedContext)
        {
            try
            {
                var doc = LauncherConfig.Read(configPath);
                var models = doc["models"] as IList;
                if (models == null || models.Count != 1)
                {
                    // Multi-model configs are intentionally left alone; the
                    // launch adapter applies the selected model capability
                    // profile without discarding the other entries.
                    return true;
                }
                var entry = models[0] as Dictionary<string, object>;
                if (entry == null)
                {
                    return false;
                }
                string configured = Convert.ToString(entry["model"]);
                if (string.IsNullOrWhiteSpace(configured))
                {
                    return false;
                }
                string full = Path.GetFullPath(Path.Combine(root, configured.Replace('/', '\\')));
                if (!string.Equals(full, Path.GetFullPath(modelPath),
                    StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                object context;
                if (entry.TryGetValue("max-context", out context) &&
                    Convert.ToInt64(context) != expectedContext)
                {
                    return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string ModelRelative(string root, string modelPath)
        {
            if (string.IsNullOrWhiteSpace(modelPath))
            {
                return "models/your-model.basalt";
            }
            string rootFull = Path.GetFullPath(root).TrimEnd('\\') + "\\";
            string modelFull = Path.GetFullPath(modelPath);
            if (modelFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            {
                return modelFull.Substring(rootFull.Length).Replace('\\', '/');
            }
            return modelFull.Replace('\\', '/');
        }

        private static string CacheDir(string root, string alias)
        {
            return Path.Combine(root, "cache", "conversations", SafeName(alias));
        }

        private static string BuildConfig(string model, string alias, string cacheDir,
            long context, BasaltModelInfo info)
        {
            long maxContext = BasaltModelInspector.ClampContext(info, context);
            string kv = BasaltModelInspector.DefaultKv(info);
            bool flash = BasaltModelInspector.IsFlashNext(info);
            bool experts = info != null && info.Valid && info.HasExperts;
            bool drafter = info != null && info.Valid && info.HasDrafter;
            bool vision = info != null && info.Valid && info.HasVision;

            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"version\": 2,");
            sb.AppendLine("  \"models\": [");
            sb.AppendLine("    {");

            var modelLines = new List<string>();
            modelLines.Add("      \"model\": " + JsonText(model));
            modelLines.Add("      \"alias\": " + JsonText(alias));
            modelLines.Add("      \"gpu\": \"0\"");
            modelLines.Add("      \"max-context\": " + maxContext);
            modelLines.Add("      \"max-running\": 1");
            if (!string.IsNullOrWhiteSpace(kv))
            {
                modelLines.Add("      \"kv\": " + JsonText(kv));
            }
            if (experts)
            {
                modelLines.Add("      \"mmap-experts\": true");
            }
            modelLines.Add("      \"vision\": " + JsonText(vision ? "dynamic" : "off"));
            modelLines.Add("      \"fit-max-tokens\": true");
            modelLines.Add("      \"idle-unload\": 300");
            modelLines.Add("      \"conversation-cache-dir\": " + JsonText(cacheDir));
            sb.AppendLine(string.Join(",\r\n", modelLines.ToArray()));
            sb.AppendLine("    }");
            sb.AppendLine("  ],");
            sb.AppendLine("  \"engine\": {");

            var engineLines = new List<string>();
            if (experts && flash)
            {
                engineLines.Add("    \"resident-experts\": true");
            }
            engineLines.Add("    \"vram-reserve-mib\": 1024");
            engineLines.Add("    \"ram-reserve-mib\": 2048");
            engineLines.Add("    \"prefill\": \"auto\"");
            if (flash)
            {
                engineLines.Add("    \"prefill-cpu-share\": 0");
                engineLines.Add("    \"adapt-swaps\": 96");
                engineLines.Add("    \"ple-io\": \"direct\"");
            }
            if (drafter)
            {
                engineLines.Add("    \"spec\": 8");
                if (BasaltModelInspector.SupportsSuffixDraft(info))
                {
                    engineLines.Add("    \"suffix-draft\": 3");
                }
            }
            if (!string.IsNullOrWhiteSpace(kv) &&
                BasaltModelInspector.CanUseKvResident(info, kv))
            {
                long resident = Math.Min(32768L, maxContext);
                if (resident > 0)
                {
                    engineLines.Add("    \"kv-resident\": " + resident);
                }
            }
            engineLines.Add("    \"conversation-cache-disk-mib\": 4096");
            sb.AppendLine(string.Join(",\r\n", engineLines.ToArray()));
            sb.AppendLine("  },");
            sb.AppendLine("  \"server\": {");
            sb.AppendLine("    \"host\": \"127.0.0.1\",");
            sb.AppendLine("    \"port\": 8081,");
            sb.AppendLine("    \"lazy\": false,");
            sb.AppendLine("    \"open\": false");
            sb.AppendLine("  }");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string JsonText(string value)
        {
            string text = value ?? "";
            return "\"" + text
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n") + "\"";
        }

        private static string SafeName(string value)
        {
            string text = string.IsNullOrWhiteSpace(value) ? "local-model" : value.Trim();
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

        private async Task InstallEnvironmentAsync()
        {
            string target = rootBox == null ? null : rootBox.Text.Trim();
            bool canUsePython = IsBasaltRoot(target) &&
                Directory.Exists(Path.Combine(target, "serve")) &&
                File.Exists(Path.Combine(target, "requirements.txt")) &&
                !File.Exists(RuntimeEnvironment.Python(target));
            if (!canUsePython)
            {
                await InstallOnlineAsync();
                return;
            }
            if (installing) return;

            DialogResult answer = MessageBox.Show(this,
                "将为现有 Basalt 目录创建独立 Python 环境：\n" + target +
                "\n\n会下载 Python 3.13、服务依赖和 CUDA 运行库（首次数百 MB），" +
                "不会修改 bin、serve、models 或已有配置。\n\n继续吗？",
                "配置 Basalt · Python 环境",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;

            installing = true;
            SetInstalling(true);
            try
            {
                progressLabel.Text = "正在准备 Python 环境…";
                progressLabel.ForeColor = Color.FromArgb(201, 161, 96);
                ShowProgress(null);
                await Task.Run(() => RuntimeEnvironment.Prepare(target, target,
                    delegate(string message)
                    {
                        if (IsDisposed) return;
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                progressLabel.Text = message;
                                ShowProgress(null);
                            }));
                        }
                        catch
                        {
                        }
                    }));
                RefreshEnvironment();
                ShowProgress(100);
                progressLabel.Text = "✓ Python 环境已就绪";
                progressLabel.ForeColor = Color.FromArgb(78, 211, 154);
                MessageBox.Show(this,
                    "Python 环境已就绪。下一步：选择模型和上下文，然后点“保存配置”。",
                    "配置 Basalt", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                string reason = DescribeInstallError(ex);
                progressLabel.Text = "Python 环境安装失败";
                progressLabel.ForeColor = Color.FromArgb(224, 132, 132);
                MessageBox.Show(this,
                    "Python 环境安装失败：" + reason +
                    "\n\n也可以手动下载官方 ZIP 并用其中的 .venv，或检查网络后重试。",
                    "配置 Basalt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                installing = false;
                SetInstalling(false);
                RefreshEnvironment();
            }
        }

        private async Task InstallOnlineAsync()
        {
            if (installing)
            {
                return;
            }

            string target = ResolveInstallTarget();
            if (string.IsNullOrWhiteSpace(target))
            {
                return;
            }
            if (PortOpen())
            {
                MessageBox.Show(this,
                    "8081 端口上已有 Basalt 服务在运行。\n请先在主窗口点“停止服务”，再回来在线安装或更新。",
                    "配置 Basalt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            installing = true;
            SetInstalling(true);
            BasaltPreparedUpdate prepared = null;
            try
            {
                progressLabel.Text = "正在读取官方最新版本…";
                progressLabel.ForeColor = Color.FromArgb(201, 161, 96);
                BasaltReleaseInfo release = await Task.Run(
                    () => BasaltUpdateChecker.FetchLatestRelease());

                bool isUpdate = IsBasaltRoot(target);
                string action = isUpdate ? "更新 / 修复" : "安装";
                DialogResult answer = MessageBox.Show(this,
                    "将" + action + " Basalt " + release.Tag + " 到：\n" + target +
                    "\n\n将校验官方引擎包，并下载独立 Python、服务依赖和 CUDA 运行库（首次下载数百 MB）。" +
                    "\n只替换 bin、serve 等引擎文件，不会修改 models、模型文件或已有配置。" +
                    "\n模型可在向导第二步下载，也可使用本地模型。缺少 Microsoft VC++ 运行库时会提示安装。\n\n继续吗？",
                    "配置 Basalt · 在线安装",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes)
                {
                    return;
                }

                Action<int, long, long> progress = delegate(int percent, long received, long total)
                {
                    if (IsDisposed)
                    {
                        return;
                    }
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            if (percent >= 0)
                            {
                                progressLabel.Text = "下载 " + percent + "%  ·  " +
                                    (received / 1048576.0).ToString("0.0") + " / " +
                                    (total <= 0 ? "?" : (total / 1048576.0).ToString("0.0")) + " MB";
                            }
                            else
                            {
                                progressLabel.Text = "已下载 " +
                                    (received / 1048576.0).ToString("0.0") + " MB";
                            }
                            progressLabel.ForeColor = Color.FromArgb(201, 161, 96);
                            ShowProgress(percent >= 0 ? (int?)percent : null);
                        }));
                    }
                    catch
                    {
                    }
                };

                prepared = await Task.Run(
                    () => BasaltUpdater.Prepare(release.Tag, progress, target, message => BeginInvoke(new Action(() =>
                    {
                        progressLabel.Text = message;
                        ShowProgress(null);
                    }))));

                progressLabel.Text = "正在安装 " + release.Tag + "…";
                ShowProgress(null);
                BasaltPreparedUpdate pending = prepared;
                await Task.Run(() => BasaltUpdater.Install(
                    pending,
                    target,
                    delegate(string message)
                    {
                        if (IsDisposed)
                        {
                            return;
                        }
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                progressLabel.Text = message;
                            }));
                        }
                        catch
                        {
                        }
                    }));

                rootBox.Text = target;
                RefreshEnvironment();
                RefreshModelChoices();
                ShowProgress(100);
                progressLabel.Text = "✓ 已安装 " + release.Tag;
                progressLabel.ForeColor = Color.FromArgb(78, 211, 154);
                MessageBox.Show(this,
                    "已安装 Basalt " + release.Tag + " 到：\n" + target +
                    "\n\n下一步：在“模型”里下载或选择本地模型，然后点“保存配置”。",
                    "配置 Basalt", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                string reason = DescribeInstallError(ex);
                progressLabel.Text = "安装失败";
                progressLabel.ForeColor = Color.FromArgb(224, 132, 132);
                MessageBox.Show(this,
                    "在线安装失败：" + reason +
                    "\n\n如果网络无法访问 GitHub，可以手动下载 Windows x64 Release，" +
                    "解压后在上方选择包含 bin\\basalt.exe 的目录。",
                    "配置 Basalt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                if (prepared != null)
                {
                    prepared.Cleanup();
                }
                installing = false;
                SetInstalling(false);
                RefreshEnvironment();
            }
        }

        private string ResolveInstallTarget()
        {
            string target = rootBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(target))
            {
                using (var dialog = new FolderBrowserDialog())
                {
                    dialog.Description = "选择 Basalt 安装目录（建议空目录）";
                    dialog.ShowNewFolderButton = true;
                    dialog.SelectedPath = launcherDir;
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                    {
                        return null;
                    }
                    target = dialog.SelectedPath;
                    rootBox.Text = target;
                }
            }

            try
            {
                target = Path.GetFullPath(target);
                if (File.Exists(target))
                {
                    MessageBox.Show(this, "这个路径是文件，不是目录。", "配置 Basalt",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }
                if (Directory.Exists(target) && !IsBasaltRoot(target))
                {
                    int entries = Directory.GetFileSystemEntries(target).Length;
                    if (entries > 0)
                    {
                        DialogResult answer = MessageBox.Show(this,
                            "所选目录不是空的，也不是 Basalt 目录：\n" + target +
                            "\n\n是否在它下面创建 Basalt 子目录再安装？",
                            "配置 Basalt", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                        if (answer == DialogResult.Cancel)
                        {
                            return null;
                        }
                        if (answer == DialogResult.No)
                        {
                            return null;
                        }
                        target = Path.Combine(target, "Basalt");
                    }
                }
                Directory.CreateDirectory(target);
                return target;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法使用这个目录：" + ex.Message, "配置 Basalt",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
        }

        private void SetInstalling(bool value)
        {
            if (browseButton != null) browseButton.Enabled = !value;
            if (installButton != null) installButton.Enabled = !value;
            if (rescanButton != null) rescanButton.Enabled = !value;
            if (openRootButton != null) openRootButton.Enabled = !value;
            if (openModelsButton != null) openModelsButton.Enabled = !value;
            if (modelSelect != null) modelSelect.Enabled = !value;
            if (contextSelect != null) contextSelect.Enabled = !value;
            if (finishButton != null) finishButton.Enabled = !value;
            if (rootBox != null) rootBox.ReadOnly = value;
            if (tuningButton != null) tuningButton.Enabled = !value;
            if (langButton != null) langButton.Enabled = !value;
            if (progressBar != null)
            {
                progressBar.Visible = value;
                progressBar.Value = 0;
                progressBar.Indeterminate = value;
            }
        }

        private void ShowProgress(int? percent)
        {
            if (progressBar == null)
            {
                return;
            }
            progressBar.Visible = true;
            if (percent.HasValue)
            {
                progressBar.Indeterminate = false;
                progressBar.Value = Math.Max(0, Math.Min(100, percent.Value));
            }
            else
            {
                progressBar.Indeterminate = true;
            }
        }

        private static void SetStatus(Label label, bool ok, string text, bool required)
        {
            if (label == null)
            {
                return;
            }
            if (ok)
            {
                label.Text = "✓ " + text;
                label.ForeColor = Color.FromArgb(78, 211, 154);
            }
            else
            {
                label.Text = (required ? "✗ " : "○ ") + text;
                label.ForeColor = required
                    ? Color.FromArgb(224, 132, 132)
                    : Color.FromArgb(150, 162, 176);
            }
        }

        private static bool IsBasaltRoot(string path)
        {
            try
            {
                return !string.IsNullOrWhiteSpace(path) &&
                    File.Exists(Path.Combine(Path.GetFullPath(path), "bin", "basalt.exe"));
            }
            catch
            {
                return false;
            }
        }

        private static bool PortOpen()
        {
            try
            {
                using (var client = new TcpClient())
                {
                    IAsyncResult ar = client.BeginConnect("127.0.0.1", 8081, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(700))
                    {
                        return false;
                    }
                    client.EndConnect(ar);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private void ShowManualSetupHelp()
        {
            string root = rootBox.Text.Trim();
            string models = string.IsNullOrWhiteSpace(root)
                ? "<Basalt 根目录>\\models"
                : Path.Combine(root, "models");
            MessageBox.Show(this,
                "手动配置只需要三步：\n\n" +
                "1. 下载 Basalt Windows x64 压缩包并解压到任意目录。\n" +
                "   确认目录里有 bin\\basalt.exe。\n\n" +
                "2. 把 .basalt 模型文件放进该目录的 models 文件夹。\n" +
                "   不需要手动修改 JSON 配置。\n\n" +
                "3. 回到本窗口，选择这个目录；\n" +
                "   模型会自动出现在列表里，保存配置即可。\n\n" +
                "当前模型目录：\n" + models,
                "手动配置说明", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static void OpenExternal(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        private void OpenLog()
        {
            try
            {
                string root = rootBox == null ? "" : rootBox.Text.Trim();
                string log = Path.Combine(root, "launcher_run.log");
                if (!string.IsNullOrWhiteSpace(root) && File.Exists(log))
                {
                    Process.Start(new ProcessStartInfo(log) { UseShellExecute = true });
                }
                else
                {
                    MessageBox.Show(this, "还没有生成日志文件。", "Basalt 控制台",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Basalt 控制台",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OpenFolder(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                {
                    MessageBox.Show(this, "目录不存在。", "配置 Basalt",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "配置 Basalt",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static string DescribeInstallError(Exception exception)
        {
            Exception current = exception;
            while (current != null)
            {
                var web = current as WebException;
                if (web != null)
                {
                    var response = web.Response as HttpWebResponse;
                    if (response != null && response.StatusCode == HttpStatusCode.Forbidden)
                    {
                        return "GitHub 请求受限（403，匿名限流）";
                    }
                    if (web.Status == WebExceptionStatus.Timeout)
                    {
                        return "连接 GitHub 超时";
                    }
                    if (web.Status == WebExceptionStatus.NameResolutionFailure ||
                        web.Status == WebExceptionStatus.ConnectFailure ||
                        web.Status == WebExceptionStatus.ProxyNameResolutionFailure)
                    {
                        return "网络不可达，无法连接 GitHub";
                    }
                    return "无法连接 GitHub";
                }
                current = current.InnerException;
            }
            return exception == null ? "未知错误" : exception.Message;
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

        private Label AddStatus(Control parent, string text, int x, int y, int w)
        {
            return AddLabel(parent, text, x, y, w, 20, 7.3F,
                Color.FromArgb(126, 139, 153), false);
        }

        private void AddStep(Control parent, string number, int x, int y)
        {
            Label label = AddLabel(parent, number, x, y, 24, 24, 12F,
                Color.FromArgb(240, 166, 58), true);
            label.TextAlign = ContentAlignment.MiddleCenter;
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
            Rectangle rect = ClientRectangle;
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return;
            }
            using (var backdrop = new LinearGradientBrush(rect,
                       Color.FromArgb(11, 15, 21), Color.FromArgb(16, 22, 30), 90f))
            {
                e.Graphics.FillRectangle(backdrop, rect);
            }
            using (var glowPath = new GraphicsPath())
            {
                glowPath.AddEllipse(-210, -260, 760, 560);
                using (var glow = new PathGradientBrush(glowPath))
                {
                    glow.CenterColor = Color.FromArgb(26, 240, 166, 58);
                    glow.SurroundColors = new[] { Color.Transparent };
                    e.Graphics.FillPath(glow, glowPath);
                }
            }
        }

        private FlatButton MakeLanguageButton(string text, int x, int y, int width)
        {
            var button = new FlatButton();
            button.Location = new Point(x, y);
            button.Size = new Size(width, 24);
            button.Font = new Font("Microsoft YaHei UI", 8.1F,
                FontStyle.Bold, GraphicsUnit.Point);
            button.NormalBack = Color.FromArgb(15, 21, 29);
            button.HoverBack = Color.FromArgb(29, 38, 48);
            button.PressedBack = Color.FromArgb(12, 17, 23);
            button.BorderColor = Color.FromArgb(44, 55, 68);
            button.ForeColor = Color.FromArgb(150, 162, 175);
            button.Text = text;
            button.Cursor = Cursors.Hand;
            return button;
        }

        private void SetLanguage(bool english)
        {
            if (UiLanguage.English == english)
            {
                return;
            }
            UiLanguage.English = english;
            UiLanguage.Apply(this);
            RefreshEnvironment();
            RefreshModelChoices();
            UpdateLanguageButton();
            UiLanguage.Save(LauncherStorage.PrefsWritePath);
        }

        private void UpdateLanguageButton()
        {
            if (langButton == null)
            {
                return;
            }
            langButton.Text = UiLanguage.English ? "EN" : "中文";
            langButton.NormalBack = Color.FromArgb(240, 166, 58);
            langButton.HoverBack = Color.FromArgb(247, 181, 80);
            langButton.PressedBack = Color.FromArgb(224, 150, 43);
            langButton.BorderColor = Color.FromArgb(246, 181, 84);
            langButton.ForeColor = Color.FromArgb(27, 20, 9);
            langButton.Invalidate();
        }
    }

    internal sealed class SetupSelect : Control
    {
        private bool hover;
        private bool pressed;

        public SetupSelect()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            TabStop = true;
            Cursor = Cursors.Hand;
            Size = new Size(240, 30);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            pressed = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            if (mevent.Button == MouseButtons.Left)
            {
                pressed = true;
                Invalidate();
            }
            base.OnMouseDown(mevent);
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            if (mevent.Button == MouseButtons.Left)
            {
                pressed = false;
                Invalidate();
            }
            base.OnMouseUp(mevent);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            float scale = UiScale.For(this);
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(7, (int)Math.Round(9 * scale));
            Color back = !Enabled
                ? Color.FromArgb(20, 26, 33)
                : (pressed
                    ? Color.FromArgb(23, 31, 40)
                    : (hover ? Color.FromArgb(22, 30, 39) : Color.FromArgb(13, 19, 26)));
            Color border = !Enabled
                ? Color.FromArgb(37, 46, 57)
                : (hover ? Color.FromArgb(74, 92, 111) : Color.FromArgb(48, 61, 75));

            using (GraphicsPath path = CardPanel.RoundRect(rect, radius))
            using (var fill = new SolidBrush(back))
            using (var pen = new Pen(border, Math.Max(1f, scale * 0.9f)))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(pen, path);
            }

            int arrowWidth = (int)Math.Round(28 * scale);
            Rectangle textRect = new Rectangle(
                (int)Math.Round(12 * scale),
                (int)Math.Round(2 * scale),
                Math.Max(10, Width - arrowWidth - (int)Math.Round(16 * scale)),
                Height - (int)Math.Round(4 * scale));
            TextRenderer.DrawText(e.Graphics, Text, Font, textRect,
                Enabled ? Color.FromArgb(231, 237, 243) : Color.FromArgb(96, 108, 122),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                TextFormatFlags.SingleLine);

            int cx = Width - (int)Math.Round(14 * scale);
            int cy = Height / 2;
            int half = Math.Max(3, (int)Math.Round(4 * scale));
            using (var pen = new Pen(Enabled ? Color.FromArgb(174, 186, 199) : Color.FromArgb(88, 100, 114),
                       Math.Max(1.4f, scale * 1.1f)))
            {
                e.Graphics.DrawLine(pen, cx - half, cy - half / 2, cx, cy + half / 2 + 1);
                e.Graphics.DrawLine(pen, cx, cy + half / 2 + 1, cx + half, cy - half / 2);
            }
        }
    }

    internal sealed class SetupProgressBar : Control
    {
        private readonly System.Windows.Forms.Timer timer;
        private int value;
        private bool indeterminate;
        private int phase;

        public SetupProgressBar()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Height = 8;
            timer = new System.Windows.Forms.Timer();
            timer.Interval = 30;
            timer.Tick += delegate
            {
                phase += Math.Max(4, Width / 48);
                Invalidate();
            };
        }

        public int Value
        {
            get { return value; }
            set
            {
                int next = Math.Max(0, Math.Min(100, value));
                if (this.value == next)
                {
                    return;
                }
                this.value = next;
                Invalidate();
            }
        }

        public bool Indeterminate
        {
            get { return indeterminate; }
            set
            {
                if (indeterminate == value)
                {
                    return;
                }
                indeterminate = value;
                phase = 0;
                if (indeterminate && Visible)
                {
                    timer.Start();
                }
                else
                {
                    timer.Stop();
                }
                Invalidate();
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (indeterminate && Visible)
            {
                timer.Start();
            }
            else
            {
                timer.Stop();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(3, Height / 2);
            using (GraphicsPath path = CardPanel.RoundRect(rect, radius))
            using (var track = new SolidBrush(Color.FromArgb(36, 46, 58)))
            {
                e.Graphics.FillPath(track, path);
                e.Graphics.SetClip(path);

                int segment = indeterminate
                    ? Math.Max(30, (int)Math.Round(Width * 0.28))
                    : Math.Max(0, (int)Math.Round(Width * (value / 100f)));
                int x = indeterminate
                    ? (phase % (Width + segment)) - segment
                    : 1;
                if (segment > 0)
                {
                    Rectangle fill = new Rectangle(x, 1, segment, Math.Max(1, Height - 2));
                    using (var brush = new LinearGradientBrush(
                        new Rectangle(0, 0, Math.Max(1, Width), Math.Max(1, Height)),
                        Color.FromArgb(201, 161, 96),
                        Color.FromArgb(240, 183, 92),
                        LinearGradientMode.Horizontal))
                    {
                        e.Graphics.FillRectangle(brush, fill);
                    }
                }
                e.Graphics.ResetClip();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && timer != null)
            {
                timer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class SetupInput : Control
    {
        private static readonly Color InputBack = Color.FromArgb(22, 30, 39);
        private readonly TextBox textBox;        private bool hover;
        private bool focused;

        public SetupInput()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            TabStop = true;
            Cursor = Cursors.IBeam;
            Size = new Size(240, 30);

            textBox = new TextBox();
            textBox.AutoSize = false;
            textBox.BorderStyle = BorderStyle.None;
            textBox.BackColor = InputBack;
            textBox.ForeColor = Color.FromArgb(231, 237, 243);
            textBox.Font = new Font("Microsoft YaHei UI", 8.8F,
                FontStyle.Regular, GraphicsUnit.Point);
            textBox.TabStop = true;
            textBox.GotFocus += delegate { focused = true; Invalidate(); };
            textBox.LostFocus += delegate
            {
                focused = false;
                Invalidate();
            };
            textBox.TextChanged += delegate { OnTextChanged(EventArgs.Empty); Invalidate(); };
            Controls.Add(textBox);
            textBox.Visible = true;
        }

        public override string Text
        {
            get { return textBox.Text; }
            set { textBox.Text = value; }
        }

        public int SelectionStart
        {
            get { return textBox.SelectionStart; }
            set { textBox.SelectionStart = value; }
        }

        public int SelectionLength
        {
            get { return textBox.SelectionLength; }
            set { textBox.SelectionLength = value; }
        }

        public bool ReadOnly
        {
            get { return textBox.ReadOnly; }
            set { textBox.ReadOnly = value; }
        }

        public void RefreshLayout()
        {
            LayoutTextBox();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (textBox != null)
            {
                textBox.Font = Font;
                LayoutTextBox();
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutTextBox();
        }

        protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
        {
            base.ScaleControl(factor, specified);
            if (textBox != null)
            {
                LayoutTextBox();
            }
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (textBox != null)
            {
                textBox.Enabled = Enabled;
                textBox.BackColor = Enabled
                    ? InputBack
                    : Color.FromArgb(20, 26, 33);
            }
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            textBox.Visible = true;
            textBox.Focus();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = UiScale.For(this);
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(7, (int)Math.Round(9 * scale));
            Color back = !Enabled
                ? Color.FromArgb(20, 26, 33)
                : InputBack;
            Color border = !Enabled
                ? Color.FromArgb(37, 46, 57)
                : (focused
                    ? Color.FromArgb(201, 161, 96)
                    : (hover ? Color.FromArgb(74, 92, 111) : Color.FromArgb(48, 61, 75)));

            using (GraphicsPath path = CardPanel.RoundRect(rect, radius))
            using (var fill = new SolidBrush(back))
            using (var pen = new Pen(border, Math.Max(1f, scale * 0.9f)))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(pen, path);
            }
        }

        private void LayoutTextBox()
        {
            if (textBox == null || Width <= 0 || Height <= 0)
            {
                return;
            }
            float scale = UiScale.For(this);
            int pad = Math.Max(8, (int)Math.Round(8 * scale));
            int maxBoxHeight = Math.Max(20, Height - Math.Max(2, (int)Math.Round(2 * scale)));
            int boxHeight = Math.Min(Math.Max(20, textBox.PreferredHeight + 2), maxBoxHeight);
            textBox.Height = boxHeight;
            int top = Math.Max(0, (Height - boxHeight) / 2);
            textBox.Location = new Point(pad, top);
            textBox.Width = Math.Max(10, Width - pad * 2 - Math.Max(2, (int)Math.Round(2 * scale)));
        }
    }

    internal sealed class SetupModelEntry
    {
        public readonly string Path;
        public readonly string Alias;
        public readonly long Size;

        public SetupModelEntry(string path, string alias, long size)
        {
            Path = path;
            Alias = alias;
            Size = size;
        }

        public override string ToString()
        {
            double gib = Size / 1024d / 1024d / 1024d;
            string size = gib >= 1 ? gib.ToString("F1") + " GB" : (Size / 1048576d).ToString("F0") + " MB";
            return Alias + "   ·   " + size;
        }
    }
}
