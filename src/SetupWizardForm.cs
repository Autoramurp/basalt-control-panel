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
using Microsoft.Win32;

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
        private readonly SetupInput modelsDirBox;
        private readonly Label modelStatus;
        private readonly Label progressLabel;
        private readonly Label progressDetailLabel;
        private readonly SetupProgressBar progressBar;
        private readonly FlatButton inlinePauseButton;
        private readonly FlatButton inlineCancelButton;
        private readonly SetupProgressPanel progressPanel;
        private FlatButton checkButton;
        private SetupOperation setupOperation;
        private bool installPaused;
        private bool installCanceled;
        private int pausedInstallKind;
        private string pausedTarget;
        private Label envNoteLabel;
        private Label envDownloadLink;
        private Label importZipLink;
        private readonly FlatButton installButton;
        private readonly FlatButton finishButton;
        private readonly FlatButton browseButton;
        private readonly FlatButton browseModelsButton;
        private readonly FlatButton resetModelsDirButton;
        private readonly FlatButton rescanButton;
        private readonly FlatButton openRootButton;
        private readonly FlatButton settingsButton;
        private readonly ToolTip settingsTip;
        private readonly FlatButton tuningButton;
        private readonly FlatButton downloadButton;
        private readonly System.Windows.Forms.Timer resultTimer;
        private List<SetupModelEntry> models = new List<SetupModelEntry>();
        private SetupModelEntry selectedModel;
        private string preferredModel;
        private string preferredAlias;
        private int selectedContext;
        private bool installing;
        private bool committingEngine;
        private bool resolvingRootFolder;
        private LocalBasaltPackage localPackage;
        private LocalBasaltPackage importedPackage;
        private string importedTargetDir;
        private bool installCompleted;
        private SetupProgressTracker tracker;
        private InstallFailure lastInstallFailure;
        private string lastInstallOperationId = "";
        private string lastFailureHeader = "";
        private int lastInstallStep = 1;
        private int currentEnginePercent;
        private string installTarget = "";
        private readonly Func<string, bool> confirmDiscard;
        private EngineTuning originalTuning;
        private EngineTuning pendingTuning;
        private string tuningRoot, tuningModel, tuningAlias;
        public bool TuningChanged { get { return pendingTuning != null; } }
        private string customModelsDir;
        private bool updatingModelsDirBox;
        private OptionPopup modelMenu;

        public string SelectedRoot { get; private set; }
        public string SelectedModelsDir { get; private set; }
        public string SelectedModelPath { get; private set; }
        public string SelectedModelAlias { get; private set; }
        public int SelectedContextIndex { get; private set; }
        public bool HasModel { get; private set; }
        public int GeneratedConfigCount { get; private set; }

        public SetupWizardForm(string initialRoot, int initialContext, string initialModel = null,
            string initialAlias = null, Func<string, bool> discardPrompt = null)
        {
            confirmDiscard = discardPrompt ?? ConfirmDiscard;
            launcherDir = LauncherStorage.LauncherDirectory;
            DownloadMirrors.UseAutomatic();
            SelectedRoot = initialRoot;
            customModelsDir = LauncherStorage.NormalizeConfiguredDirectory(LauncherStorage.ReadModelsDirectory());
            SelectedModelsDir = customModelsDir;
            preferredModel = initialModel;
            preferredAlias = initialAlias;
            SelectedContextIndex = initialContext;

            Text = "配置 Basalt";
            ClientSize = new Size(760, 512);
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

            settingsButton = MakeGearButton(696, 18);
            settingsButton.Click += delegate { OpenSettings(); };
            settingsTip = new ToolTip();
            settingsTip.SetToolTip(settingsButton, UiLanguage.T("设置", "Settings"));
            Controls.Add(settingsButton);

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
            importZipLink = AddLabel(envCard, "导入本地 ZIP  ›", 396, 15, 116, 22,
                7.4F, Color.FromArgb(201, 161, 96), false);
            importZipLink.TextAlign = ContentAlignment.MiddleRight;
            importZipLink.Cursor = Cursors.Hand;
            importZipLink.Click += delegate { ImportLocalZip(); };
            var envHelpLink = AddExternalLink(envCard, "手动配置说明", 520, 15, 156, 22,
                7.4F, Color.FromArgb(201, 161, 96));
            envHelpLink.TextAlign = ContentAlignment.MiddleRight;
            envHelpLink.Click += delegate { ShowManualSetupHelp(); };
            AddLabel(envCard, "选择已有 Basalt 目录，或选一个空目录在线配置。", 56, 40, 620, 18,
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

            var checkButtonLocal = MakeButton("重新检查", 220, 128, 96, 30, false);
            checkButton = checkButtonLocal;
            checkButton.Click += delegate { RefreshEnvironment(true); RefreshModelChoices(); };
            envCard.Controls.Add(checkButton);

            openRootButton = MakeButton("打开目录", 326, 128, 92, 30, false);
            openRootButton.Click += delegate { OpenFolder(EffectiveRootDirectory(rootBox.Text.Trim())); };
            envCard.Controls.Add(openRootButton);

            progressLabel = AddLabel(envCard, "", 56, 123, 464, 18,
                7.5F, Color.FromArgb(198, 209, 222), false);
            progressLabel.TextAlign = ContentAlignment.MiddleLeft;
            progressLabel.AutoEllipsis = true;
            progressLabel.Visible = false;

            progressDetailLabel = AddLabel(envCard, "", 56, 142, 464, 16,
                7.1F, Color.FromArgb(126, 139, 153), false);
            progressDetailLabel.AutoEllipsis = true;
            progressDetailLabel.Visible = false;

            progressBar = new SetupProgressBar();
            progressBar.Location = new Point(56, 159);
            progressBar.Size = new Size(464, 6);
            progressBar.Visible = false;
            envCard.Controls.Add(progressBar);

            inlinePauseButton = MakeButton("暂停", 536, 122, 64, 26, false);
            inlinePauseButton.Font = new Font("Microsoft YaHei UI", 7.4F,
                FontStyle.Regular, GraphicsUnit.Point);
            inlinePauseButton.Visible = false;
            inlinePauseButton.Click += async delegate
            {
                if (installPaused)
                {
                    await ResumeInstallAsync();
                }
                else
                {
                    PauseInstall();
                }
            };
            envCard.Controls.Add(inlinePauseButton);

            inlineCancelButton = MakeButton("取消", 608, 122, 64, 26, false);
            inlineCancelButton.Font = new Font("Microsoft YaHei UI", 7.4F,
                FontStyle.Regular, GraphicsUnit.Point);
            inlineCancelButton.Visible = false;
            inlineCancelButton.Click += delegate { CancelInstall(); };
            envCard.Controls.Add(inlineCancelButton);

            progressPanel = new SetupProgressPanel();
            // Kept as a state helper for the old failure copy, but deliberately
            // not added to the form: progress is now inline in the environment
            // card instead of a floating window.

            progressLabel.Cursor = Cursors.Hand;
            progressLabel.Click += delegate
            {
                if (lastInstallFailure != null)
                {
                    OpenLog();
                }
            };

            resultTimer = new System.Windows.Forms.Timer();
            resultTimer.Interval = 3200;
            resultTimer.Tick += delegate
            {
                resultTimer.Stop();
                if (!installing) HideProgressPanel();
            };

            envNoteLabel = AddLabel(envCard, "修复环境会保留模型和模型配置。", 56, 166, 236, 18,
                7.1F, Color.FromArgb(96, 109, 123), false);
            envDownloadLink = AddLabel(envCard,
                "官方下载：github.com/jesdga95/basalt/releases",
                300, 166, 360, 18, 7.1F, Color.FromArgb(201, 161, 96), false);
            envDownloadLink.Cursor = Cursors.Hand;
            envDownloadLink.Click += delegate { OpenExternal("https://github.com/jesdga95/basalt/releases"); };

            var modelCard = new CardPanel();
            modelCard.Location = new Point(28, 256);
            modelCard.Size = new Size(704, 198);
            modelCard.BackColor = Color.FromArgb(19, 25, 33);
            modelCard.BorderColor = Color.FromArgb(40, 51, 63);
            modelCard.Radius = 16;
            Controls.Add(modelCard);

            AddStep(modelCard, "2", 22, 14);
            AddLabel(modelCard, "模型", 56, 12, 240, 28, 11.5F,
                Color.FromArgb(239, 243, 247), true);
            AddLabel(modelCard, "默认扫描运行目录下的 models 文件夹，也可以自定义模型存放目录。", 56, 40, 640, 18,
                7.7F, Color.FromArgb(126, 139, 153), false);

            modelsDirBox = new SetupInput();
            modelsDirBox.Location = new Point(56, 66);
            modelsDirBox.Size = new Size(388, 30);
            modelsDirBox.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Regular, GraphicsUnit.Point);
            modelsDirBox.Leave += delegate { ApplyModelsDirInput(); };
            modelsDirBox.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    ApplyModelsDirInput();
                }
            };
            modelCard.Controls.Add(modelsDirBox);

            browseModelsButton = MakeButton("选择目录…", 452, 66, 110, 30, false);
            browseModelsButton.Click += delegate { BrowseModelsFolder(); };
            modelCard.Controls.Add(browseModelsButton);

            resetModelsDirButton = MakeButton("恢复默认", 570, 66, 108, 30, false);
            resetModelsDirButton.Click += delegate { ResetModelsFolder(); };
            modelCard.Controls.Add(resetModelsDirButton);

            modelSelect = new SetupSelect();
            modelSelect.Location = new Point(56, 106);
            modelSelect.Size = new Size(498, 30);
            modelSelect.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Regular, GraphicsUnit.Point);
            modelSelect.Text = "正在扫描模型…";
            modelSelect.Click += delegate { ShowModelMenu(); };
            modelCard.Controls.Add(modelSelect);

            rescanButton = MakeButton("重新扫描", 566, 105, 112, 30, false);
            rescanButton.Click += delegate
            {
                ApplyModelsDirInput();
                RefreshModelChoices(true);
            };
            modelCard.Controls.Add(rescanButton);

            modelStatus = AddLabel(modelCard, "", 56, 138, 624, 24,
                7.4F, Color.FromArgb(126, 139, 153), false);

            downloadButton = MakeButton("模型库", 56, 166, 128, 26, false);
            downloadButton.Font = new Font("Microsoft YaHei UI", 7.6F, FontStyle.Regular, GraphicsUnit.Point);
            downloadButton.Click += delegate { ShowModelLibrary(); };
            modelCard.Controls.Add(downloadButton);

            AddLabel(modelCard, "推荐模型下载：", 272, 168, 80, 22,
                7.5F, Color.FromArgb(126, 139, 153), false);

            var downloadLink = AddLabel(modelCard, "Hugging Face", 360, 168, 86, 22,
                7.5F, Color.FromArgb(201, 161, 96), false);
            downloadLink.Cursor = Cursors.Hand;
            downloadLink.Click += delegate { OpenExternal("https://huggingface.co/jesdga/Qwen4-35B-A3B-Basalt"); };

            var modelScopeLink = AddLabel(modelCard, "ModelScope", 454, 168, 80, 22,
                7.5F, Color.FromArgb(201, 161, 96), false);
            modelScopeLink.Cursor = Cursors.Hand;
            modelScopeLink.Click += delegate { OpenExternal("https://www.modelscope.cn/models"); };

            tuningButton = MakeButton("性能调优", 540, 164, 140, 28, false);
            tuningButton.Font = new Font("Microsoft YaHei UI", 7.6F, FontStyle.Regular, GraphicsUnit.Point);
            tuningButton.Click += delegate { ShowEngineTuning(); };
            modelCard.Controls.Add(tuningButton);

            int requestedContext = (initialContext >= 0 && initialContext < ContextLabels.Length)
                ? initialContext : DefaultContextIndex;
            selectedContext = requestedContext;

            var log = MakeButton("运行日志", 28, 466, 112, 30, false);
            log.Icon = FlatIcon.Document;
            log.Click += delegate { OpenLog(); };
            Controls.Add(log);

            var cancel = MakeButton("取消", 482, 466, 80, 30, false);
            cancel.Click += delegate { Close(); };
            Controls.Add(cancel);

            finishButton = MakeButton("保存配置", 574, 465, 158, 32, true);
            finishButton.Click += delegate
            {
                try { FinishSetup(); }
                catch (Exception ex) { FailureDialog.ShowError(this, "保存配置失败", "", ex, DiagnosticsArea.Config, null); }
            };
            Controls.Add(finishButton);
            AcceptButton = finishButton;
            CancelButton = cancel;

            rootBox.TextChanged += delegate { if (!resolvingRootFolder) { RefreshEnvironment(); RefreshModelChoices(); } };
            rootBox.Leave += delegate { RefreshEnvironment(true); RefreshModelChoices(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (installing)
                {
                    e.Cancel = true;
                    if (TrayHost.IsUserClose(e.CloseReason) && TrayHost.CloseToTray)
                        TrayHost.HideToTray(this);
                    return;
                }
                if (DialogResult == DialogResult.OK || !TuningChanged) return;
                if (!confirmDiscard(UiLanguage.T(
                    "确定放弃性能调优的修改并退出吗？\n\n确定：退出向导，不保存修改，也不重启服务。\n取消：返回向导，点击“保存配置”后应用修改。",
                    "Discard tuning changes and exit?\n\nOK exits without saving or restarting.\nCancel returns to the wizard so you can click Save.")))
                {
                    e.Cancel = true;
                    DialogResult = DialogResult.None;
                }
            };

            RefreshEnvironment();
            RefreshModelChoices();
            SyncButtonBackgrounds(this);
            UiLanguage.Apply(this);
            Shown += delegate
            {
                RefreshEnvironment();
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
            return FindModelsFolder(root, null, create);
        }

        internal static string FindModelsFolder(string root, string customModelsDir, bool create)
        {
            string effective = customModelsDir == null
                ? LauncherStorage.ReadModelsDirectory()
                : customModelsDir;
            return LauncherStorage.ResolveModelsDirectory(root, effective, create);
        }

        internal static List<SetupModelEntry> ScanModels(string root)
        {
            return ScanModels(root, null);
        }

        internal static List<SetupModelEntry> ScanModels(string root, string customModelsDir)
        {
            var result = new List<SetupModelEntry>();
            try
            {
                string folder = FindModelsFolder(root, customModelsDir, false);
                if (!Directory.Exists(folder))
                {
                    return result;
                }
                var aliases = ReadModelAliases(root);
                var files = new List<KeyValuePair<string, long>>();
                foreach (string path in Directory.GetFiles(folder, "*.basalt", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        string full = Path.GetFullPath(path);
                        if (!BasaltModelValidator.IsUsable(full))
                        {
                            continue;
                        }
                        files.Add(new KeyValuePair<string, long>(full,
                            new FileInfo(full).Length));
                    }
                    catch
                    {
                    }
                }
                files.Sort(delegate(KeyValuePair<string, long> a, KeyValuePair<string, long> b)
                {
                    return string.Compare(Path.GetFileName(a.Key), Path.GetFileName(b.Key),
                        StringComparison.OrdinalIgnoreCase);
                });
                foreach (var file in files)
                {
                    List<string> names;
                    if (!aliases.TryGetValue(file.Key, out names) || names.Count == 0)
                    {
                        names = new List<string>
                        {
                            Path.GetFileNameWithoutExtension(file.Key)
                        };
                    }
                    foreach (string alias in names)
                    {
                        result.Add(new SetupModelEntry(file.Key, alias, file.Value));
                    }
                }
            }
            catch
            {
            }
            result.Sort(delegate(SetupModelEntry a, SetupModelEntry b)
            {
                int byName = string.Compare(a.Alias, b.Alias, StringComparison.OrdinalIgnoreCase);
                if (byName != 0) return byName;
                return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }

        /// <summary>
        /// Reads the aliases each model file already uses in the context
        /// presets. A file referenced under two aliases is two selectable
        /// identities, each with its own conversation cache and tuning.
        /// </summary>
        internal static Dictionary<string, List<string>> ReadModelAliases(string root)
        {
            var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(root)) return result;
            foreach (string name in ContextConfigs)
            {
                string path = Path.Combine(root, name);
                if (!File.Exists(path)) continue;
                try
                {
                    var doc = LauncherConfig.Read(path);
                    foreach (object item in (IList)doc["models"])
                    {
                        var entry = item as Dictionary<string, object>;
                        if (entry == null) continue;
                        object model;
                        if (!entry.TryGetValue("model", out model)) continue;
                        string full = ModelIdentity.FullPath(root, Convert.ToString(model));
                        if (string.IsNullOrWhiteSpace(full)) continue;
                        string alias = ModelIdentity.AliasOf(entry, root);
                        if (string.IsNullOrWhiteSpace(alias)) continue;
                        List<string> list;
                        if (!result.TryGetValue(full, out list))
                        {
                            list = new List<string>();
                            result[full] = list;
                        }
                        if (list.FindIndex(x => string.Equals(x, alias,
                                StringComparison.OrdinalIgnoreCase)) < 0)
                        {
                            list.Add(alias);
                        }
                    }
                }
                catch
                {
                }
            }
            return result;
        }

        internal static bool HasAliasForModel(string root, string modelPath, string alias)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(modelPath) ||
                string.IsNullOrWhiteSpace(alias))
            {
                return false;
            }
            string target = ModelIdentity.FullPath(root, modelPath);
            var aliases = ReadModelAliases(root);
            List<string> list;
            if (!aliases.TryGetValue(target, out list)) return false;
            return list.Exists(x => string.Equals(x, alias.Trim(),
                StringComparison.OrdinalIgnoreCase));
        }

        internal static string FindAliasForModel(string root, string modelPath)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(modelPath))
            {
                return "";
            }
            string target = ModelIdentity.FullPath(root, modelPath);
            var aliases = ReadModelAliases(root);
            List<string> list;
            if (aliases.TryGetValue(target, out list) && list.Count > 0)
            {
                return list[0];
            }
            return Path.GetFileNameWithoutExtension(modelPath);
        }

        private int environmentGeneration;
        private const int RuntimeStatusRecheckSeconds = 300;
        private static string runtimeStatusCacheRoot;
        private static RuntimeEnvironmentStatus runtimeStatusCache;
        private static DateTime runtimeStatusCacheUtc;
        private static string runtimeStatusFiles;

        private static string RuntimeFiles(string root)
        {
            try
            {
                string key = "";
                foreach (string file in new[] { RuntimeLayout.Engine(root), RuntimeEnvironment.Python(root),
                    RuntimeEnvironment.RequirementsPath(root), Path.Combine(root, "uv.lock"), Path.Combine(root, "serve", "server.py"), Path.Combine(root, "serve", "server", "__main__.py"),
                    Path.Combine(root, "tools", "model_file.py"), Path.Combine(root, "serve", "engine", "modelfile.py") })
                {
                    if (File.Exists(file)) key += "|" + file + ":" + File.GetLastWriteTimeUtc(file).Ticks;
                }
                return key;
            }
            catch { return null; }
        }

        private static bool TryGetRuntimeStatusCache(string root,
            out RuntimeEnvironmentStatus status, out int ageSeconds)
        {
            status = null;
            ageSeconds = 0;
            if (string.IsNullOrWhiteSpace(root) || runtimeStatusCache == null ||
                string.IsNullOrWhiteSpace(runtimeStatusCacheRoot))
            {
                return false;
            }
            bool same;
            try
            {
                same = string.Equals(
                    Path.GetFullPath(root).TrimEnd('\\'),
                    Path.GetFullPath(runtimeStatusCacheRoot).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                same = string.Equals(root.Trim(), runtimeStatusCacheRoot.Trim(),
                    StringComparison.OrdinalIgnoreCase);
            }
            if (!same || runtimeStatusFiles == null || runtimeStatusFiles != RuntimeFiles(root)) return false;
            status = runtimeStatusCache;
            ageSeconds = Math.Max(0, (int)(DateTime.UtcNow - runtimeStatusCacheUtc).TotalSeconds);
            return true;
        }

        private static void StoreRuntimeStatusCache(string root, RuntimeEnvironmentStatus status)
        {
            if (string.IsNullOrWhiteSpace(root) || status == null) return;
            runtimeStatusCacheRoot = root.Trim();
            runtimeStatusFiles = RuntimeFiles(root);
            runtimeStatusCache = status;
            runtimeStatusCacheUtc = DateTime.UtcNow;
        }

        private static void InvalidateRuntimeStatusCache()
        {
            runtimeStatusCacheRoot = null;
            runtimeStatusCache = null;
            runtimeStatusCacheUtc = default(DateTime);
        }

        private async void CheckEnvironmentAsync(string root, int generation, bool silent)
        {
            await Task.Delay(silent ? 120 : 350);
            if (IsDisposed || Disposing || installing || installPaused || generation != environmentGeneration) return;
            var status = await Task.Run(() => RuntimeEnvironment.Inspect(root, root, true));
            if (IsDisposed || Disposing || installing || installPaused || generation != environmentGeneration) return;
            if (!RuntimeLayout.IsRoot(root) || !File.Exists(RuntimeEnvironment.Python(root)))
            {
                RefreshEnvironment();
                return;
            }
            if (!status.EngineReady)
                DiagnosticsLog.Error(DiagnosticsArea.Environment, "检查运行环境", "验证失败",
                    status.MissingModelReader ? "缺少模型读取模块" : "环境检查未通过", status.Note);
            StoreRuntimeStatusCache(root, status);
            ApplyEnvironmentStatus(status, true);
        }

        private void ApplyEnvironmentStatus(RuntimeEnvironmentStatus status, bool fresh)
        {
            if (status == null) return;
            bool ok = status.PythonCompatible && status.CudaReady && status.EngineReady;
            SetStatus(venvStatus, ok, ok ? "Python " + status.PythonVersion :
                UiLanguage.T("环境需要修复", "Repair needed"), true);
            finishButton.Enabled = ok && fresh;
            if (!ok)
            {
                if (status.MissingModelReader)
                {
                    SetStatus(serveStatus, false, "serve", true);
                    installButton.Text = UiLanguage.T("在线补齐运行包", "Repair online");
                }
                envNoteLabel.Text = status.MissingModelReader
                    ? UiLanguage.T("请补齐 tools/model_file.py", "Restore tools/model_file.py")
                    : !status.PythonCompatible
                    ? UiLanguage.T("请修复 Python 环境（需 3.12+ x64）", "Repair Python (3.12+ x64 required)")
                    : !status.CudaReady
                        ? UiLanguage.T("请修复依赖或 CUDA 运行库", "Repair dependencies or CUDA")
                        : UiLanguage.T("引擎无法启动，请修复环境", "Engine failed. Repair runtime.");
                envNoteLabel.ForeColor = Color.FromArgb(240, 188, 116);
            }
            else if (envNoteLabel.Text.StartsWith("引擎无法启动") || envNoteLabel.Text.StartsWith("Engine failed.") || envNoteLabel.Text.StartsWith("请修复") || envNoteLabel.Text.StartsWith("Repair "))
                envNoteLabel.Text = "";
        }

        private string ImportedDisplayPath()
        {
            if (importedPackage == null || string.IsNullOrWhiteSpace(importedTargetDir))
            {
                return null;
            }
            return Path.Combine(importedTargetDir, importedPackage.FileName);
        }

        private bool IsImportedDisplayPath(string text)
        {
            string display = ImportedDisplayPath();
            if (string.IsNullOrWhiteSpace(display) || string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            return string.Equals(text.Trim(), display, StringComparison.OrdinalIgnoreCase);
        }

        private string EffectiveRootDirectory(string text)
        {
            return IsImportedDisplayPath(text) ? importedTargetDir : (text ?? "");
        }

        private void ClearImportedPackage()
        {
            importedPackage = null;
            importedTargetDir = null;
        }

        internal string SetImportedPackageForDestination(string zipPath, string targetDirectory)
        {
            LocalBasaltPackage package = LocalBasaltPackage.Find(zipPath);
            if (package == null)
            {
                return null;
            }
            string dest = null;
            if (!string.IsNullOrWhiteSpace(targetDirectory))
            {
                try
                {
                    string candidate = Path.GetFullPath(targetDirectory.Trim().Trim('"'));
                    if (File.Exists(candidate) ||
                        string.Equals(Path.GetExtension(candidate), ".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        candidate = Path.GetDirectoryName(candidate);
                    }
                    if (!string.IsNullOrWhiteSpace(candidate))
                    {
                        dest = candidate.Length > 3 ? candidate.TrimEnd('\\') : candidate;
                    }
                }
                catch
                {
                    dest = null;
                }
            }
            if (string.IsNullOrWhiteSpace(dest))
            {
                dest = package.Destination(zipPath);
            }
            importedPackage = package;
            importedTargetDir = dest;
            return Path.Combine(dest, package.FileName);
        }

        private void RefreshEnvironment(bool forceCheck = false)
        {
            if (rootBox == null || exeStatus == null || resolvingRootFolder)
            {
                return;
            }

            string root = rootBox.Text.Trim();
            bool importedMatch = IsImportedDisplayPath(root);
            if (!importedMatch)
            {
                ClearImportedPackage();
            }

            bool valid = !importedMatch && RuntimeLayout.IsRoot(root);
            bool ambiguous = false;
            bool editing = rootBox.ContainsFocus && !forceCheck;
            if (!importedMatch && !valid && !editing)
            {
                string nested = RuntimeLayout.Find(root, out ambiguous);
                if (!string.IsNullOrWhiteSpace(nested))
                {
                    resolvingRootFolder = true;
                    try
                    {
                        rootBox.Text = nested;
                    }
                    finally
                    {
                        resolvingRootFolder = false;
                    }
                    root = nested;
                    valid = true;
                }
            }
            var basic = importedMatch
                ? new RuntimeEnvironmentStatus()
                : RuntimeEnvironment.Inspect(root, root, false);
            if (!installing && !installPaused) installButton.Enabled = !ambiguous;
            bool hasServe = basic.HasServe;
            int generation = ++environmentGeneration;
            bool hasVenv = basic.HasPython;
            localPackage = importedMatch
                ? importedPackage
                : (valid || editing || ambiguous ? null : LocalBasaltPackage.Find(root));
            int configs = 0;
            int invalid = 0;
            if (basic.RootExists)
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

            SetStatus(exeStatus, basic.HasEngine, "basalt.exe", true);
            SetStatus(serveStatus, hasServe, "serve", true);
            SetStatus(venvStatus, hasVenv, UiLanguage.T("Python 环境", "Python runtime"), true);
            if (!valid && localPackage != null && !basic.HasEngine && !hasServe && !hasVenv)
            {
                exeStatus.Text = "○ 待解压 ZIP";
                exeStatus.ForeColor = Color.FromArgb(240, 188, 116);
                serveStatus.Text = "○ 解压后检查";
                serveStatus.ForeColor = Color.FromArgb(150, 162, 176);
                venvStatus.Text = "○ 解压后检查";
                venvStatus.ForeColor = Color.FromArgb(150, 162, 176);
            }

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

            installButton.Text = valid && !basic.HasRequirements
                ? UiLanguage.T("在线补齐运行包", "Repair online")
                : valid
                ? (hasServe && !hasVenv
                    ? UiLanguage.T("安装 Python 环境", "Install Python runtime")
                    : UiLanguage.T("修复 / 更新环境", "Repair / update runtime"))
                : (localPackage != null
                    ? UiLanguage.T("解压本地包并配置", "Extract local ZIP")
                    : UiLanguage.T("立即在线配置", "Install online"));
            finishButton.Enabled = false;
            bool readyForCheck = valid && hasServe && hasVenv && !installing && !installPaused;
            if (downloadButton != null)
            {
                // The model library only needs a usable runtime folder, not the
                // deep CUDA/engine probe below. Keeping it enabled avoids the
                // button flashing grey every time this page is opened.
                downloadButton.Enabled = readyForCheck;
            }

            RuntimeEnvironmentStatus cachedStatus;
            int cacheAgeSeconds;
            bool hasCachedStatus = TryGetRuntimeStatusCache(root, out cachedStatus, out cacheAgeSeconds);

            if (hasCachedStatus && (!readyForCheck || forceCheck))
            {
                InvalidateRuntimeStatusCache();
                hasCachedStatus = false;
            }
            bool fresh = hasCachedStatus && cacheAgeSeconds < RuntimeStatusRecheckSeconds;
            if (readyForCheck)
            {
                if (forceCheck)
                {
                    // Only an explicit re-check shows the probing state; opening
                    // the page keeps the last known (or basic) status on screen.
                    venvStatus.Text = UiLanguage.T("正在检查环境…", "Checking runtime…");
                    venvStatus.ForeColor = Color.FromArgb(150, 162, 176);
                }
                else if (!hasCachedStatus)
                {
                    venvStatus.Text = UiLanguage.T("验证中…", "Verifying…");
                    venvStatus.ForeColor = Color.FromArgb(240, 188, 116);
                }
                if (Visible && !fresh)
                {
                    // A cached result is refreshed quietly in the background:
                    // the old value stays on screen until a new one arrives.
                    CheckEnvironmentAsync(root, generation, hasCachedStatus);
                }
            }
            if (envNoteLabel != null)
            {
                if (!valid)
                {
                    if (localPackage != null)
                    {
                        envNoteLabel.Text = importedMatch && !string.IsNullOrWhiteSpace(importedTargetDir)
                            ? UiLanguage.T("将解压至 ", "Will extract to ") + importedTargetDir
                            : UiLanguage.T("已检测到 ZIP，点左侧按钮解压",
                                "ZIP found; use the button on the left.");
                        envNoteLabel.ForeColor = Color.FromArgb(240, 188, 116);
                    }
                    else
                    {
                        envNoteLabel.Text = ambiguous
                            ? UiLanguage.T("请直接选择具体的部署目录", "Select a specific installation")
                            : basic.HasEngine ? UiLanguage.T("缺少 serve/server.py 服务入口", "Missing serve/server.py")
                            : UiLanguage.T("未找到 basalt.exe，请检查目录", "No basalt.exe found");
                        envNoteLabel.ForeColor = Color.FromArgb(224, 158, 126);
                    }
                }
                else
                {
                    envNoteLabel.Text = "";
                    if (!basic.HasRequirements && !hasVenv)
                    {
                        envNoteLabel.Text = UiLanguage.T("缺少 Python 和依赖清单", "Missing Python and dependency manifest");
                        envNoteLabel.ForeColor = Color.FromArgb(240, 188, 116);
                    }
                    else if (configs < ContextConfigs.Length || invalid > 0)
                    {
                        envNoteLabel.Text = invalid > 0
                            ? UiLanguage.T("保存时修复无效配置并补齐缺失项",
                                "Broken configs are rebuilt and missing ones added on save.")
                            : UiLanguage.T("保存时补齐缺失的上下文配置",
                                "Missing context configs will be added on save.");
                        envNoteLabel.ForeColor = Color.FromArgb(150, 162, 176);
                    }
                }
            }

            if (readyForCheck && hasCachedStatus)
            {
                // Reuse the last result so reopening the page paints the final
                // state immediately instead of showing a grey "checking" line.
                // Applied after the notes above so a repair warning stays visible.
                ApplyEnvironmentStatus(cachedStatus, fresh);
            }
        }

        private void RefreshModelChoices(bool syncModelsDirBox = false)
        {
            if (modelSelect == null)
            {
                return;
            }

            string root = EffectiveRootDirectory(rootBox.Text.Trim());
            bool createDefault = RuntimeLayout.IsRoot(root) && string.IsNullOrWhiteSpace(customModelsDir);
            string folder = FindModelsFolder(root, customModelsDir, createDefault);
            if (modelsDirBox != null && !updatingModelsDirBox &&
                (syncModelsDirBox || !modelsDirBox.ContainsFocus))
            {
                updatingModelsDirBox = true;
                try
                {
                    modelsDirBox.Text = string.IsNullOrWhiteSpace(root) && string.IsNullOrWhiteSpace(customModelsDir)
                        ? ""
                        : folder;
                }
                finally
                {
                    updatingModelsDirBox = false;
                }
            }
            if (resetModelsDirButton != null)
            {
                resetModelsDirButton.Enabled = !installing && !string.IsNullOrWhiteSpace(customModelsDir);
            }

            models = ScanModels(root, customModelsDir);
            selectedModel = null;
            if (!string.IsNullOrWhiteSpace(preferredModel))
            {
                foreach (SetupModelEntry item in models)
                {
                    if (!string.Equals(item.Path, preferredModel,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(preferredAlias) ||
                        string.Equals(item.Alias, preferredAlias,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        selectedModel = item;
                        if (!string.IsNullOrWhiteSpace(preferredAlias)) break;
                    }
                }
            }
            if (selectedModel == null && models.Count > 0)
            {
                selectedModel = models[0];
            }
            modelSelect.Text = selectedModel == null
                ? UiLanguage.T("未找到可用模型", "No usable model found")
                : selectedModel.ToString();

            if (!RuntimeLayout.IsRoot(root) && string.IsNullOrWhiteSpace(customModelsDir))
            {
                modelStatus.Text = UiLanguage.T(
                    "模型与运行环境分开检测，请先确认运行目录。",
                    "Models are scanned separately. Check the runtime folder.");
                modelStatus.ForeColor = Color.FromArgb(126, 139, 153);
                return;
            }
            if (models.Count > 0)
            {
                modelStatus.Text = UiLanguage.English
                    ? "✓ Found " + models.Count + " model entr" + (models.Count == 1 ? "y" : "ies") + "."
                    : "✓ 已找到 " + models.Count + " 个模型条目。";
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
                        preferredAlias = selectedModel.Alias;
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

        private void BrowseRoot()
        {
            string picked = FolderPicker.PickFolder(this,
                UiLanguage.T("选择 Basalt 运行目录（已有部署或空目录）",
                    "Choose Basalt runtime folder (existing or empty)"),
                EffectiveRootDirectory(rootBox.Text.Trim()));
            if (string.IsNullOrWhiteSpace(picked))
            {
                return;
            }
            ClearImportedPackage();
            rootBox.Text = picked;
            RefreshEnvironment(true);
            RefreshModelChoices();
        }

        private void ImportLocalZip()
        {
            if (installing)
            {
                return;
            }
            using (var zip = new OpenFileDialog { Filter = "Basalt ZIP (*.zip)|*.zip" })
            {
                if (zip.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
                string currentTarget = EffectiveRootDirectory(rootBox.Text.Trim());
                string display = SetImportedPackageForDestination(zip.FileName, currentTarget);
                if (string.IsNullOrWhiteSpace(display))
                {
                    MessageBox.Show(this,
                        UiLanguage.T("所选压缩包不是有效的 Basalt 安装包（缺少 bin\\basalt.exe、serve 或 Python 依赖清单）。",
                            "The selected ZIP is not a valid Basalt package (missing bin\\basalt.exe, serve, or Python dependency manifest)."),
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                resolvingRootFolder = true;
                try
                {
                    rootBox.Text = display;
                }
                finally
                {
                    resolvingRootFolder = false;
                }
                RefreshEnvironment(true);
                RefreshModelChoices();
            }
        }

        private void BrowseModelsFolder()
        {
            if (installing)
            {
                return;
            }
            string root = EffectiveRootDirectory(rootBox.Text.Trim());
            string current = FindModelsFolder(root, customModelsDir, false);
            string picked = FolderPicker.PickFolder(this,
                UiLanguage.T("选择模型存放目录", "Choose models folder"),
                Directory.Exists(current) ? current : root);
            if (string.IsNullOrWhiteSpace(picked))
            {
                return;
            }
            SetCustomModelsDir(picked);
        }

        internal void ResetModelsFolder()
        {
            if (installing)
            {
                return;
            }
            customModelsDir = "";
            RefreshModelChoices(true);
        }

        private void ApplyModelsDirInput()
        {
            if (updatingModelsDirBox || modelsDirBox == null)
            {
                return;
            }
            SetCustomModelsDir(modelsDirBox.Text);
        }

        internal void SetCustomModelsDir(string path)
        {
            string normalized = LauncherStorage.NormalizeConfiguredDirectory(path);
            string root = EffectiveRootDirectory(rootBox.Text.Trim());
            string defaultDir = LauncherStorage.NormalizeConfiguredDirectory(
                LauncherStorage.DefaultModelsDirectory(root));
            if (string.IsNullOrWhiteSpace(normalized) ||
                (!string.IsNullOrWhiteSpace(root) &&
                 string.Equals(normalized, defaultDir, StringComparison.OrdinalIgnoreCase)))
            {
                customModelsDir = "";
            }
            else
            {
                customModelsDir = normalized;
            }
            RefreshModelChoices(true);
        }

        private void OpenModelsFolder()
        {
            string root = EffectiveRootDirectory(rootBox.Text.Trim());
            if (string.IsNullOrWhiteSpace(customModelsDir) && !RuntimeLayout.IsRoot(root))
            {
                MessageBox.Show(this, "请先选择有效的 Basalt 目录。", "配置 Basalt",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            ApplyModelsDirInput();
            string folder = FindModelsFolder(root, customModelsDir, true);
            OpenFolder(folder);
        }

        private void FinishSetup()
        {
            if (installing || installPaused || !finishButton.Enabled) return;
            ApplyModelsDirInput();
            if (!string.IsNullOrWhiteSpace(customModelsDir) && File.Exists(customModelsDir))
            {
                MessageBox.Show(this,
                    UiLanguage.T("所选模型目录路径是一个文件，请改为文件夹路径。",
                        "The selected models path is a file. Choose a folder instead."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string root = rootBox.Text.Trim();
            if (!RuntimeLayout.IsRoot(root) || !File.Exists(RuntimeEnvironment.Python(root)))
            {
                RefreshEnvironment();
                MessageBox.Show(this,
                    UiLanguage.T("运行目录或 Python 环境已发生变化，请重新检查或修复环境。",
                        "The runtime folder or Python environment has changed. Recheck or repair it."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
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

            BasaltModelInfo info = modelPath == null ? null : ContextPresets.Inspect(modelPath);
            int contextIndex = ContextPresets.Correct(info, selectedContext);
            if (contextIndex != selectedContext)
            {
                selectedContext = contextIndex;
            }
            if (!CheckTuningTarget(root, modelPath, alias)) return;

            SelectedRoot = Path.GetFullPath(root);
            SelectedModelsDir = customModelsDir ?? "";
            SelectedModelPath = modelPath;
            SelectedModelAlias = modelPath == null ? null : alias;
            HasModel = modelPath != null;
            SelectedContextIndex = contextIndex;
            if (SelectedContextIndex < 0 || SelectedContextIndex >= ContextLabels.Length)
            {
                SelectedContextIndex = DefaultContextIndex;
            }

            DialogResult = DialogResult.OK;
            Close();
        }

        // Called only after the main window has obtained any required restart consent.
        internal void ApplyConfiguration()
        {
            if (!HasModel) return;
            GeneratedConfigCount = EnsureConfigs(SelectedRoot, SelectedModelPath, SelectedModelAlias);
            if (TuningChanged && pendingTuning.Save(SelectedRoot, SelectedModelPath, SelectedModelAlias) == 0)
                throw new IOException(UiLanguage.T("没有找到可写入的性能配置。", "No matching performance configuration."));
        }

        private bool ConfirmDiscard(string message)
        {
            return MessageBox.Show(this, message, UiLanguage.T("尚未保存配置", "Unsaved configuration"),
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;
        }

        private bool CheckTuningTarget(string target, string path, string alias)
        {
            if (!TuningChanged || (string.Equals(tuningRoot, Path.GetFullPath(target).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(tuningModel, path, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(tuningAlias, alias, StringComparison.OrdinalIgnoreCase))) return true;
            if (!confirmDiscard(UiLanguage.T(
                "运行目录或模型已切换。确定放弃此前暂存的性能调优修改吗？",
                "The runtime or model changed. Discard the previous tuning changes?"))) return false;
            pendingTuning = originalTuning = null;
            UpdateTuningButton();
            return true;
        }

        private void UpdateTuningButton()
        {
            tuningButton.Text = TuningChanged ? UiLanguage.T("性能调优 · 待保存", "Tuning · pending")
                : UiLanguage.T("性能调优", "Performance tuning");
        }

        internal void StageTuning(string target, string path, string alias, EngineTuning initial, EngineTuning edited)
        {
            if (!TuningChanged) originalTuning = initial;
            tuningRoot = Path.GetFullPath(target).TrimEnd('\\');
            tuningModel = path;
            tuningAlias = alias;
            pendingTuning = originalTuning.SameSettings(edited) ? null : edited;
            UpdateTuningButton();
        }

        private void ShowEngineTuning()
        {
            string target = rootBox == null ? SelectedRoot : rootBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(target)) target = SelectedRoot;
            try
            {
                if (selectedModel == null)
                {
                    MessageBox.Show(this, UiLanguage.T("请先选择模型。", "Select a model first."), Text);
                    return;
                }
                string path = selectedModel.Path, alias = selectedModel.Alias;
                if (!CheckTuningTarget(target, path, alias)) return;
                var tuning = pendingTuning == null ? EngineTuning.Load(target, path, alias) : pendingTuning.Copy();
                tuning.TuningContext = ContextTokens[ContextPresets.Correct(tuning.ModelInfo, selectedContext)];
                using (var dialog = new EngineTuningForm(target, path, tuning, alias))
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                        StageTuning(target, path, alias, dialog.InitialValues, dialog.EditedValues);
                }
            }
            catch (Exception ex) { FailureDialog.ShowError(this, "性能调优失败", "", ex, DiagnosticsArea.Config, null); }
        }

        private void ShowModelLibrary()
        {
            string root = rootBox.Text.Trim();
            string reason = null;
            if (!RuntimeLayout.IsRoot(root))
            {
                reason = UiLanguage.T("请先选择有效的 Basalt 运行目录。",
                    "Choose a valid Basalt runtime folder first.");
            }
            else if (!RuntimeLayout.HasServer(root))
            {
                reason = UiLanguage.T("运行环境缺少 serve 目录，请先完成在线配置。",
                    "The runtime is missing the serve folder; finish the online setup first.");
            }
            else if (!File.Exists(RuntimeEnvironment.Python(root)))
            {
                reason = UiLanguage.T("运行环境缺少 Python 环境，请先完成在线配置。",
                    "The runtime is missing Python; finish the online setup first.");
            }
            if (reason != null)
            {
                MessageBox.Show(this, reason + Environment.NewLine +
                    UiLanguage.T("环境就绪后才能下载模型。",
                        "Models can be downloaded after the runtime is ready."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            ApplyModelsDirInput();
            string folder = FindModelsFolder(root, customModelsDir, true);
            ModelLibraryForm.ShowLibrary(folder, delegate
            {
                if (!IsDisposed) RefreshModelChoices();
            });
        }

        // Keep one current copy per model, alias and context. Active presets
        // stay authoritative; the archive is used only when leaving a model.
        internal static string ProfilePath(string root, string model, string alias, string name)
        {
            string identity = Path.GetFullPath(model).ToLowerInvariant() + "|" +
                (string.IsNullOrWhiteSpace(alias) ? Path.GetFileNameWithoutExtension(model) : alias.Trim()).ToLowerInvariant();
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                string key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-", "").Substring(0, 24);
                return Path.Combine(root, "console-profiles", key, name);
            }
        }

        private static void ArchivePreset(string root, string path, string previous)
        {
            var models = LauncherConfig.Read(path)["models"] as IList;
            if (models == null || models.Count != 1) return;
            var entry = (Dictionary<string, object>)models[0];
            string model = Path.GetFullPath(Path.Combine(root, Convert.ToString(entry["model"])));
            string archive = ProfilePath(root, model, ModelIdentity.AliasOf(entry, root), Path.GetFileName(path));
            Directory.CreateDirectory(Path.GetDirectoryName(archive));
            LauncherConfig.Write(archive, previous);
        }

        internal static string SavedPreset(string root, string model, string alias, int index)
        {
            string file = ProfilePath(root, model, alias, ContextConfigs[index]);
            if (!File.Exists(file)) return null;
            string error;
            string expected = string.IsNullOrWhiteSpace(alias) ? Path.GetFileNameWithoutExtension(model) : alias.Trim();
            if (!LauncherConfig.IsUsableConfig(file, out error) ||
                ((IList)LauncherConfig.Read(file)["models"]).Count != 1 ||
                !ConfigUsesModel(root, file, model,
                    BasaltModelInspector.ClampContext(BasaltModelInspector.Inspect(model), ContextTokens[index]), expected))
                return null;
            return file;
        }

        internal static int EnsureConfigs(string root, string modelPath, string alias)
        {
            string modelRelative = ModelRelative(root, modelPath);
            string expectedAlias = string.IsNullOrWhiteSpace(alias)
                ? Path.GetFileNameWithoutExtension(modelPath)
                : alias.Trim();
            string cacheDir = CacheDir(root, expectedAlias);
            BasaltModelInfo info = BasaltModelInspector.Inspect(modelPath);
            var planned = new List<PlannedConfig>();
            for (int i = 0; i < ContextConfigs.Length; i++)
            {
                string path = Path.Combine(root, ContextConfigs[i]);
                string previous = null;
                if (File.Exists(path))
                {
                    // Keep the exact bytes, valid or not: a failed write must
                    // put the original file back, not leave a gap.
                    previous = File.ReadAllText(path);
                    string reason;
                    bool usable = LauncherConfig.IsUsableConfig(path, out reason);
                    if (usable && ConfigUsesModel(root, path, modelPath,
                            BasaltModelInspector.ClampContext(info, ContextTokens[i]),
                            expectedAlias))
                    {
                        continue;
                    }
                    if (usable)
                    {
                        // Abort before changing active files if the archive cannot be written.
                        ArchivePreset(root, path, previous);
                    }
                    else
                    {
                        string backup = path + ".invalid-" + Guid.NewGuid().ToString("N");
                        bool backedUp = false;
                        try
                        {
                            // Prepare only: copy the damaged preset aside and
                            // leave its original path in place until the whole
                            // batch commits. A later read failure must not make
                            // an earlier preset disappear.
                            File.Copy(path, backup, true);
                            backedUp = true;
                        }
                        catch
                        {
                        }
                        if (!backedUp)
                        {
                            throw new IOException("无法备份损坏的配置：" + path);
                        }
                    }
                }
                string saved = SavedPreset(root, modelPath, expectedAlias, i);
                planned.Add(new PlannedConfig(path, previous, saved != null ? File.ReadAllText(saved) : BuildConfig(
                    modelRelative, expectedAlias, cacheDir,
                    BasaltModelInspector.ClampContext(info, ContextTokens[i]), info)));
            }

            // Write only after every preset has been built and read. A failure
            // halfway through restores the previous bytes, so a model switch
            // can never leave the seven presets in a mixed state.
            var written = new List<PlannedConfig>();
            try
            {
                foreach (PlannedConfig item in planned)
                {
                    // Include the file before writing: a failed WriteAllText
                    // may already have truncated it, and that file needs the
                    // same byte-for-byte rollback as the earlier ones.
                    written.Add(item);
                    LauncherConfig.Write(item.Path, item.Text);
                }
            }
            catch
            {
                foreach (PlannedConfig item in written)
                {
                    try
                    {
                        if (item.Previous == null) File.Delete(item.Path);
                        else LauncherConfig.Write(item.Path, item.Previous);
                    }
                    catch
                    {
                    }
                }
                throw;
            }
            return planned.Count;
        }

        private sealed class PlannedConfig
        {
            internal readonly string Path;
            internal readonly string Previous;
            internal readonly string Text;

            internal PlannedConfig(string path, string previous, string text)
            {
                Path = path;
                Previous = previous;
                Text = text;
            }
        }

        private static bool ConfigUsesModel(string root, string configPath, string modelPath,
            long expectedContext, string alias)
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
                string currentAlias = ModelIdentity.AliasOf(entry, root);
                if (!string.Equals(currentAlias, alias,
                        StringComparison.OrdinalIgnoreCase))
                {
                    // Same file under another alias is a different identity:
                    // it needs its own cache directory and preset text.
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
            bool vision = info != null && info.Valid && info.HasVision;
            bool expertProfile = BasaltModelInspector.SupportsExpertResidency(info);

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
            if (BasaltModelInspector.MaxRunning(info) > 1)
            {
                modelLines.Add("      \"max-running\": 1");
            }
            if (!string.IsNullOrWhiteSpace(kv))
            {
                modelLines.Add("      \"kv\": " + JsonText(kv));
            }
            modelLines.Add("      \"vision\": " + JsonText(vision ? "dynamic" : "off"));
            modelLines.Add("      \"fit-max-tokens\": true");
            modelLines.Add("      \"conversation-cache-dir\": " + JsonText(cacheDir));
            sb.AppendLine(string.Join(",\r\n", modelLines.ToArray()));
            sb.AppendLine("    }");
            sb.AppendLine("  ],");
            sb.AppendLine("  \"engine\": {");

            var engineLines = new List<string>();
            if (expertProfile)
            {
                engineLines.Add("    \"resident-experts\": true");
                engineLines.Add("    \"adapt-swaps\": 96");
            }
            engineLines.Add("    \"vram-reserve-mib\": " +
                BasaltModelInspector.DefaultVramReserve(info));
            engineLines.Add("    \"ram-reserve-mib\": " +
                BasaltModelInspector.DefaultRamReserve(info));
            if (BasaltModelInspector.SupportsPleIo(info))
            {
                engineLines.Add("    \"ple-io\": \"direct\"");
            }
            if (BasaltModelInspector.SupportsPrefill(info))
            {
                engineLines.Add("    \"prefill\": \"auto\"");
                if (BasaltModelInspector.SupportsPrefillCpuShare(info))
                {
                    engineLines.Add("    \"prefill-cpu-share\": 0.6");
                }
            }
            if (!string.IsNullOrWhiteSpace(kv) &&
                BasaltModelInspector.CanUseKvResident(info, kv))
            {
                long resident = Math.Min(32768L, maxContext);
                int minimum = BasaltModelInspector.MinKvResident(info);
                if (minimum > 0 && resident < minimum)
                {
                    resident = 0;
                }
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
            sb.AppendLine("    \"port\": " + ServerEndpoint.Port + ",");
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

        private async Task<bool> ExtractLocalPackageAsync(LocalBasaltPackage package)
        {
            if (package == null) return false;
            string selected = rootBox == null ? "" : rootBox.Text.Trim();
            string destination;
            try
            {
                if (importedPackage != null && ReferenceEquals(package, importedPackage) &&
                    !string.IsNullOrWhiteSpace(importedTargetDir))
                {
                    destination = importedTargetDir;
                }
                else
                {
                    destination = package.Destination(selected);
                }
                if (string.IsNullOrWhiteSpace(destination))
                {
                    destination = FolderPicker.PickFolder(this,
                        UiLanguage.T("选择解压位置，将新建独立子目录", "Choose where to create the installation folder"),
                        launcherDir);
                    if (string.IsNullOrWhiteSpace(destination)) return false;
                }
            }
            catch (Exception ex)
            {
                FailureDialog.ShowError(this, UiLanguage.T("无法确定解压目录", "Cannot determine extraction folder"),
                    selected, ex, DiagnosticsArea.Environment, DiagnosticsLog.LauncherLogPath(selected));
                return false;
            }

            DialogResult answer = MessageBox.Show(this,
                "检测到本地 Basalt 安装包：\n" + package.FileName +
                "\n\n将解压到：\n" + destination +
                "\n\n解压后会继续配置 Python 和 CUDA 环境，不会重新下载 Basalt 引擎。继续吗？",
                "配置 Basalt · 本地安装包",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes || installing) return false;

            installing = true;
            installCompleted = false;
            installPaused = false;
            installCanceled = false;
            installTarget = destination;
            currentEnginePercent = 0;
            lastInstallFailure = null;
            lastFailureHeader = "";
            lastInstallOperationId = "";
            SetInstalling(true);
            if (envNoteLabel != null)
            {
                envNoteLabel.Text = UiLanguage.T("正在解压本地 Basalt 安装包…",
                    "Extracting the local Basalt ZIP…");
                envNoteLabel.ForeColor = Color.FromArgb(198, 209, 222);
            }

            try
            {
                string root = await Task.Run(delegate
                {
                    return package.Extract(destination);
                });
                ClearImportedPackage();
                if (rootBox != null) rootBox.Text = root;
                RefreshEnvironment();
                RefreshModelChoices();
                return RuntimeLayout.IsRoot(root);
            }
            catch (Exception ex)
            {
                ShowFailure(ex, SetupStage.Check, "解压本地 Basalt 安装包", null);
                return false;
            }
            finally
            {
                installing = false;
                if (!installPaused) SetInstalling(false);
                InvalidateRuntimeStatusCache();
                RefreshEnvironment();
            }
        }

        private async Task InstallEnvironmentAsync()
        {
            await InstallEnvironmentAsync(false);
        }

        private async Task InstallEnvironmentAsync(bool resume)
        {
            string target = rootBox == null ? null : rootBox.Text.Trim();
            bool extractedLocal = false;
            if (!resume && !RuntimeLayout.IsRoot(target))
            {
                LocalBasaltPackage package = localPackage ?? LocalBasaltPackage.Find(target);
                if (package != null)
                {
                    if (!await ExtractLocalPackageAsync(package))
                    {
                        return;
                    }
                    extractedLocal = true;
                }
                target = rootBox == null ? null : rootBox.Text.Trim();
            }

            bool canUsePython = RuntimeLayout.IsRoot(target) &&
                Directory.Exists(Path.Combine(target, "serve")) &&
                File.Exists(RuntimeEnvironment.RequirementsPath(target));
            RuntimeEnvironmentStatus checkedStatus;
            int age;
            bool missingReader = !resume && TryGetRuntimeStatusCache(target, out checkedStatus, out age) &&
                checkedStatus.MissingModelReader;
            if (!canUsePython || missingReader)
            {
                await InstallOnlineAsync(resume);
                return;
            }
            if (installing)
            {
                return;
            }

            if (!resume && !extractedLocal)
            {
                DialogResult answer = MessageBox.Show(this,
                    "将检查并配置这个 Basalt 目录的 Python 与 CUDA 环境：\n" + target +
                    "\n\n会检查 Python、服务依赖和 CUDA。环境不兼容时将另建独立环境（可能下载数百 MB），" +
                    "会验证引擎启动。如发现引擎目录内有冲突的 CUDA 13 DLL，将移至 .basalt-runtime\\dll-backups 备份。修复失败会尝试还原。\n\n保留你的 .venv、模型和模型配置。\n\n继续吗？",
                    "配置 Basalt · Python 环境",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return;
            }

            installTarget = target;
            pausedInstallKind = 1;
            BeginInstall(0, 100);
            ShowInlineProgress("第 1 / 8 步 · 检查安装目录和已有环境 · 0%",
                "正在检查已有组件", null, 0, false, false);
            try
            {
                SetupOperation operation = setupOperation;
                string python = await Task.Run(delegate
                {
                    return RuntimeEnvironment.Prepare(target, target,
                        delegate(SetupProgressUpdate update) { PostSetupUpdate(update); },
                        operation == null ? CancellationToken.None : operation.Token);
                });
                if (tracker != null) tracker.Complete();
                ShowCompleted("环境已就绪，引擎启动验证通过",
                    "下一步：选择模型，然后点“保存配置”。");
                lastInstallFailure = null;
                lastFailureHeader = "";
                DiagnosticsLog.Info(DiagnosticsArea.Environment, "安装 Basalt 环境", "完成",
                    "python=" + python);
                resultTimer.Start();
            }
            catch (OperationCanceledException)
            {
                if (installCanceled)
                {
                    CompleteCancel();
                }
                else if (installPaused)
                {
                    ShowPausedState();
                }
                else
                {
                    ShowFailure(new OperationCanceledException("环境配置已取消。"),
                        SetupStage.Check, null, null);
                }
            }
            catch (Exception ex)
            {
                ShowFailure(ex, SetupStage.Check, null, null);
            }
            finally
            {
                installing = false;
                if (!installPaused) SetInstalling(false);
                InvalidateRuntimeStatusCache();
                RefreshEnvironment();
                RefreshModelChoices();
            }
        }

        private async Task InstallOnlineAsync()
        {
            await InstallOnlineAsync(false);
        }

        private async Task InstallOnlineAsync(bool resume)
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
                    "端口 " + ServerEndpoint.Port + " 上已有程序在监听。\n如果这是正在运行的 Basalt，请先在主窗口点“停止服务”；否则请先关闭占用该端口的程序，再回来在线安装或更新。",
                    "配置 Basalt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            installTarget = target;
            lastFailureHeader = "";
            currentEnginePercent = 0;
            tracker = null;
            progressPanel.ShowContent("正在读取官方最新版本", "连接 GitHub 发布页", null, null,
                null, false, false, false);
            ShowInlineProgress("正在读取官方最新版本", "连接 GitHub 发布页", null, null, false, false);

            BasaltReleaseInfo release;
            try
            {
                release = await Task.Run(() => BasaltUpdateChecker.FetchLatestRelease());
            }
            catch (Exception ex)
            {
                ShowReleaseFailure(ex);
                return;
            }

            bool isUpdate = RuntimeLayout.IsRoot(target);
            string action = isUpdate ? "更新 / 修复" : "安装";
            if (!resume)
            {
                DialogResult answer = MessageBox.Show(this,
                    "将" + action + " Basalt " + release.Tag + " 到：\n" + target +
                    "\n\n将校验官方引擎包，并检查已有的 Python、CUDA 环境；只下载缺失的组件（首次数百 MB）。" +
                    "\n只替换 bin、serve 等引擎文件，不会修改 models、模型文件或已有配置。" +
                    "\n模型可在向导第二步下载，也可使用本地模型。\n\n继续吗？",
                    "配置 Basalt · 在线安装",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes)
                {
                    RestoreEnvironmentActions();
                    return;
                }
            }

            pausedInstallKind = 2;
            BeginInstall(26, 74);
            currentEnginePercent = 0;
            BasaltPreparedUpdate prepared = null;
            var engineMonitor = new DownloadSpeedMonitor();
            try
            {
                engineMonitor.Reset(0);
                progressPanel.ShowContent("正在下载 Basalt 引擎 " + release.Tag + "　约 0%",
                    "准备连接 GitHub", null, null, 0, false, false, false);
                ShowInlineProgress("正在下载 Basalt 引擎 " + release.Tag + " · 0%",
                    "准备连接 GitHub", null, 0, false, false);

                Action<int, long, long> progress = delegate(int percent, long received, long total)
                {
                    if (IsDisposed) return;
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            if (committingEngine || installPaused || installCanceled) return;
                            progressPanel.SetPausable(percent >= 0 && percent < 100);
                            engineMonitor.Report(received);
                            DownloadSlowState slow = engineMonitor.Evaluate(percent >= 0, received >= 0);
                            if (percent >= 100)
                            {
                                currentEnginePercent = 24;
                                progressPanel.ShowContent(
                                    "正在校验并解压 Basalt 引擎 " + release.Tag + "　约 24%",
                                    "下载完成 " + SetupFormat.Bytes(received), null, null, 24,
                                    false, false, false);
                                ShowInlineProgress("正在校验并解压 Basalt 引擎 · 24%",
                                    "下载完成 " + SetupFormat.Bytes(received), null, 24,
                                    false, false);
                                return;
                            }
                            int mapped = percent >= 0 ? (int)Math.Round(percent * 0.22) : currentEnginePercent;
                            currentEnginePercent = Math.Max(currentEnginePercent, mapped);
                            string hint = slow == DownloadSlowState.Slow
                                ? "当前下载速度较慢。可换个网络，或开启网络加速工具后重试。"
                                : "";
                            progressPanel.ShowContent(
                                "正在下载 Basalt 引擎 " + release.Tag + "　约 " + mapped + "%",
                                "更新包 " + SetupFormat.Bytes(received) +
                                (total > 0 ? " / " + SetupFormat.Bytes(total) : "") +
                                " · 来源 GitHub",
                                hint, null, mapped, false, false, false);
                            ShowInlineProgress("正在下载 Basalt 引擎 " + release.Tag + " · " + mapped + "%",
                                "更新包 " + SetupFormat.Bytes(received) +
                                (total > 0 ? " / " + SetupFormat.Bytes(total) : "") +
                                " · 来源 GitHub",
                                hint, mapped, false, true);
                        }));
                    }
                    catch
                    {
                    }
                };

                Action<SetupProgressUpdate> dependencyProgress = delegate(SetupProgressUpdate update)
                {
                    PostSetupUpdate(update);
                };

                prepared = await Task.Run(
                    () => BasaltUpdater.Prepare(release.Tag, progress, target, dependencyProgress,
                        setupOperation == null ? CancellationToken.None : setupOperation.Token));

                setupOperation.Token.ThrowIfCancellationRequested();
                committingEngine = true;
                ShowInlineProgress("正在写入 Basalt 引擎文件 · 98%",
                    "正在完成安装，请稍候。", null, 98, false, false);
                Action<string> status = delegate(string message)
                {
                    if (IsDisposed || string.IsNullOrWhiteSpace(message)) return;
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            progressPanel.ShowContent("正在写入 Basalt 引擎文件　约 98%", message,
                                null, "环境配置已完成", 98, false, false, false);
                            ShowInlineProgress("正在写入 Basalt 引擎文件 · 98%", message,
                                null, 98, false, false);
                        }));
                    }
                    catch
                    {
                    }
                };
                BasaltPreparedUpdate pending = prepared;
                await Task.Run(() => BasaltUpdater.Install(pending, target, status));

                rootBox.Text = target;
                RefreshEnvironment();
                RefreshModelChoices();
                if (tracker != null) tracker.Complete();
                ShowCompleted("已安装 Basalt " + release.Tag,
                    "下一步：在“模型”里下载或选择本地模型，然后点“保存配置”。");
                lastInstallFailure = null;
                lastFailureHeader = "";
                resultTimer.Start();
            }
            catch (OperationCanceledException)
            {
                if (installCanceled)
                {
                    CompleteCancel();
                }
                else if (installPaused)
                {
                    ShowPausedState();
                }
                else
                {
                    ShowFailure(new OperationCanceledException("在线安装已取消。"),
                        SetupStage.Check, "下载 Basalt 引擎", null);
                }
            }
            catch (Exception ex)
            {
                bool environmentRun = lastInstallStep > 0 && tracker != null;
                if (environmentRun)
                {
                    ShowFailure(ex, SetupStage.Check, null, null);
                }
                else
                {
                    ShowFailure(ex, SetupStage.Check, "下载 Basalt 引擎", null);
                }
            }
            finally
            {
                committingEngine = false;
                if (prepared != null)
                {
                    prepared.Cleanup();
                }
                installing = false;
                if (!installPaused) SetInstalling(false);
                InvalidateRuntimeStatusCache();
                RefreshEnvironment();
            }
        }

        private void ShowInlineProgress(string header, string detail, string hint,
            int? percent, bool paused, bool pausable)
        {
            if (progressLabel == null) return;
            TrayHost.Update(this, header);
            installButton.Visible = false;
            if (checkButton != null) checkButton.Visible = false;
            if (openRootButton != null) openRootButton.Visible = false;
            if (envNoteLabel != null) envNoteLabel.Visible = false;
            if (envDownloadLink != null) envDownloadLink.Visible = false;

            progressLabel.Visible = true;
            progressLabel.Text = header ?? "";
            progressLabel.ForeColor = paused
                ? Color.FromArgb(226, 180, 108)
                : Color.FromArgb(198, 209, 222);
            progressDetailLabel.Visible = true;
            progressDetailLabel.Text = string.IsNullOrWhiteSpace(hint) ? (detail ?? "") : hint;
            progressDetailLabel.ForeColor = string.IsNullOrWhiteSpace(hint)
                ? Color.FromArgb(126, 139, 153)
                : Color.FromArgb(224, 180, 114);
            progressBar.Visible = true;
            progressBar.ShowProgress(percent);
            inlinePauseButton.Visible = pausable;
            inlinePauseButton.Text = paused ? "继续" : "暂停";
            inlineCancelButton.Visible = !committingEngine;
        }

        private void ShowInlineSnapshot(SetupProgressSnapshot snapshot, bool pausable)
        {
            if (snapshot == null) return;
            if (snapshot.Failed || snapshot.Completed)
            {
                return;
            }
            string action = snapshot.Header ?? "";
            int stepMark = action.IndexOf("步　", StringComparison.Ordinal);
            if (stepMark >= 0) action = action.Substring(stepMark + 2);
            int percentMark = action.LastIndexOf("　约 ", StringComparison.Ordinal);
            if (percentMark > 0) action = action.Substring(0, percentMark);
            string header = "第 " + snapshot.Step + " / " + SetupSteps.Count +
                " 步 · " + action.Trim() + " · " + snapshot.Percent + "%";
            ShowInlineProgress(header, snapshot.Detail, snapshot.Hint,
                snapshot.BarPercent, false, pausable);
            inlinePauseButton.Visible = pausable;
            inlineCancelButton.Visible = !committingEngine;
        }

        private void RestoreEnvironmentActions()
        {
            if (!installing && !installPaused) TrayHost.Update(this, Text);
            if (progressLabel != null) progressLabel.Visible = false;
            if (progressDetailLabel != null) progressDetailLabel.Visible = false;
            if (progressBar != null)
            {
                progressBar.Visible = false;
                progressBar.HideProgress();
            }
            if (inlinePauseButton != null) inlinePauseButton.Visible = false;
            if (inlineCancelButton != null) inlineCancelButton.Visible = false;
            if (installButton != null) installButton.Visible = true;
            if (checkButton != null) checkButton.Visible = true;
            if (openRootButton != null) openRootButton.Visible = true;
            if (envNoteLabel != null) envNoteLabel.Visible = true;
            if (envDownloadLink != null) envDownloadLink.Visible = true;
        }

        private void BeginInstall(double offset, double span)
        {
            installing = true;
            installCompleted = false;
            installPaused = false;
            installCanceled = false;
            if (setupOperation != null)
            {
                setupOperation.Dispose();
            }
            setupOperation = new SetupOperation();
            SetInstalling(true);
            resultTimer.Stop();
            tracker = new SetupProgressTracker();
            tracker.SetRange(offset, span);
            lastInstallStep = 0;
            lastInstallFailure = null;
            lastInstallOperationId = "";
            ShowInlineProgress("正在准备配置…", "读取安装目标与已有环境", null, null, false, false);
        }

        private void PostSetupUpdate(SetupProgressUpdate update)
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke(new Action(delegate { ApplySetupUpdate(update); }));
            }
            catch
            {
            }
        }

        private void ApplySetupUpdate(SetupProgressUpdate update)
        {
            if (IsDisposed || tracker == null || lastInstallFailure != null ||
                installCompleted || committingEngine || installPaused || installCanceled) return;
            SetupProgressSnapshot snapshot = tracker.Apply(update);
            lastInstallStep = snapshot.Step;
            currentEnginePercent = Math.Max(currentEnginePercent, snapshot.Percent);
            ShowInlineSnapshot(snapshot, update.Received >= 0 && !update.Paused);
        }

        private void ShowCompleted(string detail, string nextStep)
        {
            installCompleted = true;
            ShowInlineProgress("配置完成 · 100%", detail, null, 100, false, false);
            TrayHost.Notify(UiLanguage.T("Basalt 环境配置已完成。", "Basalt setup completed."));
            progressBar.ShowProgress(100);
            inlinePauseButton.Visible = false;
            inlineCancelButton.Visible = false;
            progressLabel.ForeColor = Color.FromArgb(78, 211, 154);
            progressDetailLabel.ForeColor = Color.FromArgb(126, 139, 153);
        }

        private void ShowReleaseFailure(Exception ex)
        {
            InstallFailure failure = InstallFailureClassifier.Classify(ex, SetupStage.Check);
            failure.StageAction = "读取官方版本信息";
            lastInstallFailure = failure;
            lastInstallOperationId = DiagnosticsLog.LastOperationId;
            lastFailureHeader = "失败于读取官方版本信息";
            DiagnosticsLog.Error(DiagnosticsArea.Environment, "在线安装", "读取官方版本",
                failure.PopupText, ex, failure.Domain, failure.Code, failure.DiagnosticSummary(),
                lastInstallOperationId);
            FailureDialog.Show(this, failure, lastFailureHeader, lastInstallOperationId,
                DiagnosticsLog.LauncherLogPath(installTarget));
            RestoreEnvironmentActions();
        }

        private void ShowFailure(Exception ex, SetupStage fallbackStage, string actionOverride,
            int? stepOverride)
        {
            InstallFailure failure = InstallFailureClassifier.Classify(ex, fallbackStage);
            if (!string.IsNullOrWhiteSpace(actionOverride))
            {
                failure.StageAction = actionOverride;
            }
            if (stepOverride.HasValue)
            {
                failure.Stage = (SetupStage)stepOverride.Value;
            }

            lastInstallFailure = failure;
            if (string.IsNullOrWhiteSpace(lastInstallOperationId))
            {
                lastInstallOperationId = DiagnosticsLog.LastOperationId;
            }
            int percent = currentEnginePercent;
            string previous = null;
            bool environmentFailure = string.IsNullOrWhiteSpace(actionOverride);
            if (environmentFailure && tracker != null)
            {
                SetupProgressSnapshot snapshot = tracker.Fail((int)failure.Stage, failure.PopupText);
                percent = snapshot.Percent;
                previous = snapshot.Previous;
                lastInstallStep = (int)failure.Stage;
            }
            string header = environmentFailure
                ? "失败于第 " + (int)failure.Stage + " / " + SetupSteps.Count + " 步　" +
                    SetupSteps.FailedAction((int)failure.Stage) + "　约 " + percent + "%"
                : "失败于" + actionOverride + "　约 " + percent + "%";
            lastFailureHeader = header;
            DiagnosticsLog.Error(DiagnosticsArea.Environment,
                environmentFailure ? "安装 Basalt 环境" : "在线安装",
                failure.StageTitle, failure.PopupText, ex, failure.Domain, failure.Code,
                failure.DiagnosticSummary(), lastInstallOperationId);
            FailureDialog.Show(this, failure, header, lastInstallOperationId,
                DiagnosticsLog.LauncherLogPath(installTarget));
            RestoreEnvironmentActions();
        }

        private void PauseInstall()
        {
            if (!installing || committingEngine || setupOperation == null || installPaused || installCanceled) return;
            installPaused = true;
            pausedTarget = installTarget;
            setupOperation.Pause();
            ShowInlineProgress("正在暂停 · " + currentEnginePercent + "%",
                "正在停止接收数据，已下载的部分会保留。", null,
                currentEnginePercent, false, false);
        }

        private async Task ResumeInstallAsync()
        {
            if (!installPaused || installing) return;
            installPaused = false;
            if (installButton != null) installButton.Enabled = true;
            if (!string.IsNullOrWhiteSpace(pausedTarget) && rootBox != null)
            {
                rootBox.Text = pausedTarget;
            }
            ShowInlineProgress("正在继续配置…", "重新连接下载源", null,
                currentEnginePercent, false, false);
            if (pausedInstallKind == 1)
            {
                await InstallEnvironmentAsync(true);
            }
            else
            {
                await InstallOnlineAsync(true);
            }
        }

        private void ShowPausedState()
        {
            installing = false;
            installPaused = true;
            SetInstalling(false);
            if (installButton != null) installButton.Enabled = false;
            ShowInlineProgress("配置已暂停 · " + currentEnginePercent + "%",
                "下载进度会保留。点“继续”从当前步骤重新开始，点“取消”放弃本次配置。",
                null, currentEnginePercent, true, true);
        }

        private void CancelInstall()
        {
            if (committingEngine || (!installing && !installPaused)) return;
            installCanceled = true;
            installPaused = false;
            if (setupOperation != null) setupOperation.Cancel();
            ShowInlineProgress("正在取消配置…", "正在停止任务并清理临时文件", null,
                null, false, false);
            if (!installing)
            {
                CompleteCancel();
            }
        }

        private void CompleteCancel()
        {
            bool wasRunning = installing;
            installCanceled = false;
            installPaused = false;
            installing = false;
            SetInstalling(false);
            if (installButton != null) installButton.Enabled = true;
            RestoreEnvironmentActions();
            // Active installs refresh in finally. Cancelling a paused install has no pending finally.
            if (!wasRunning) RefreshEnvironment();
            if (progressLabel != null) progressLabel.Visible = false;
            if (progressBar != null) progressBar.Visible = false;
            lastInstallFailure = null;
            lastFailureHeader = "";
            if (!string.IsNullOrWhiteSpace(installTarget))
            {
                BasaltUpdater.DiscardStaging(installTarget);
            }
            DiagnosticsLog.Info(DiagnosticsArea.Environment, "配置 Basalt", "取消",
                string.IsNullOrWhiteSpace(installTarget) ? "用户取消了本次配置" : installTarget);
        }

        private void HideProgressPanel()
        {
            if (!installing && !installPaused)
            {
                RestoreEnvironmentActions();
            }
        }

        private string ResolveInstallTarget()
        {
            string target = rootBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(target))
            {
                string picked = FolderPicker.PickFolder(this,
                    UiLanguage.T("选择 Basalt 安装目录（建议空目录）",
                        "Choose Basalt installation folder (empty folder recommended)"),
                    launcherDir);
                if (string.IsNullOrWhiteSpace(picked))
                {
                    return null;
                }
                target = picked;
                rootBox.Text = target;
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
                if (Directory.Exists(target) && !RuntimeLayout.IsRoot(target))
                {
                    bool ambiguous;
                    string nested = RuntimeLayout.Find(target, out ambiguous);
                    if (ambiguous) return null;
                    if (!string.IsNullOrWhiteSpace(nested))
                    {
                        target = nested;
                        resolvingRootFolder = true;
                        try
                        {
                            rootBox.Text = nested;
                        }
                        finally
                        {
                            resolvingRootFolder = false;
                        }
                    }
                    else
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
                }
                Directory.CreateDirectory(target);
                return target;
            }
            catch (Exception ex)
            {
                FailureDialog.ShowError(this, UiLanguage.T("无法使用目标目录", "Cannot use target folder"),
                    target, ex, DiagnosticsArea.Environment, DiagnosticsLog.LauncherLogPath(target));
                return null;
            }
        }

        private void SetInstalling(bool value)
        {
            if (browseButton != null) browseButton.Enabled = !value;
            if (importZipLink != null) importZipLink.Enabled = !value;
            if (browseModelsButton != null) browseModelsButton.Enabled = !value;
            if (resetModelsDirButton != null)
            {
                resetModelsDirButton.Enabled = !value && !string.IsNullOrWhiteSpace(customModelsDir);
            }
            if (modelsDirBox != null) modelsDirBox.ReadOnly = value;
            if (installButton != null) installButton.Enabled = !value;
            if (rescanButton != null) rescanButton.Enabled = !value;
            if (openRootButton != null) openRootButton.Enabled = !value;
            if (modelSelect != null) modelSelect.Enabled = !value;
            if (value)
            {
                ++environmentGeneration;
                InvalidateRuntimeStatusCache();
            }
            if (downloadButton != null) downloadButton.Enabled = false;
            if (finishButton != null) finishButton.Enabled = false;
            if (rootBox != null) rootBox.ReadOnly = value;
            if (tuningButton != null) tuningButton.Enabled = !value;
            if (settingsButton != null) settingsButton.Enabled = !value;
            if (progressBar != null)
            {
                if (value) progressBar.ShowProgress(null);
                else if (!installCompleted && !installPaused) progressBar.HideProgress();
            }
        }

        private void ShowProgress(int? percent)
        {
            if (progressBar == null)
            {
                return;
            }
            progressBar.ShowProgress(percent);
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

        private static bool PortOpen()
        {
            try
            {
                using (var client = new TcpClient())
                {
                    IAsyncResult ar = client.BeginConnect("127.0.0.1", ServerEndpoint.Port, null, null);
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

        private const string ManualSetupGuideUrl =
            "https://github.com/Autoramurp/basalt-control-panel";

        private void ShowManualSetupHelp()
        {
            string guide = FindManualSetupGuide();
            string detail;
            if (!string.IsNullOrEmpty(guide) && TryOpenLocalFile(guide, out detail))
            {
                DiagnosticsLog.Info(DiagnosticsArea.Ui, "打开使用说明", "完成",
                    "已交给系统默认程序打开：" + guide);
                return;
            }
            if (TryOpenExternal(ManualSetupGuideUrl, out detail))
            {
                return;
            }
            DiagnosticsLog.Warn(DiagnosticsArea.Ui, "打开使用说明", "失败",
                "无法打开默认浏览器", detail ?? "");
            MessageBox.Show(this,
                UiLanguage.T(
                    "无法自动打开浏览器。请手动打开下面的页面：\n" +
                    (string.IsNullOrEmpty(guide) ? ManualSetupGuideUrl : guide),
                    "Could not open the default browser. Open this page manually:\n" +
                    (string.IsNullOrEmpty(guide) ? ManualSetupGuideUrl : guide)),
                UiLanguage.T("手动配置说明", "Manual setup guide"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static string FindManualSetupGuide()
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string installedAscii = Path.Combine(baseDir, "guide.html");
                if (File.Exists(installedAscii))
                {
                    return installedAscii;
                }
                string installed = Path.Combine(baseDir, "使用说明.html");
                if (File.Exists(installed))
                {
                    return installed;
                }
                string localDocs = Path.Combine(baseDir, "docs", "guide.html");
                if (File.Exists(localDocs))
                {
                    return localDocs;
                }
                using (Stream stream = typeof(SetupWizardForm).Assembly
                    .GetManifestResourceStream("BasaltLauncher.guide.html"))
                {
                    if (stream == null)
                    {
                        return null;
                    }
                    string dir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Basalt", "guide");
                    Directory.CreateDirectory(dir);
                    // ASCII name avoids quoting issues in shell handlers.
                    string target = Path.Combine(dir, "guide.html");
                    byte[] bytes;
                    using (var memory = new MemoryStream())
                    {
                        stream.CopyTo(memory);
                        bytes = memory.ToArray();
                    }
                    if (!SameFileBytes(target, bytes))
                    {
                        try
                        {
                            File.WriteAllBytes(target, bytes);
                        }
                        catch
                        {
                            // The old copy may still be open in the browser;
                            // write a fresh sibling instead of failing to open.
                            target = Path.Combine(dir,
                                "guide-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".html");
                            File.WriteAllBytes(target, bytes);
                        }
                    }
                    return target;
                }
            }
            catch
            {
                return null;
            }
        }

        private static bool SameFileBytes(string path, byte[] bytes)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return false;
                }
                byte[] existing = File.ReadAllBytes(path);
                if (existing.Length != bytes.Length)
                {
                    return false;
                }
                for (int i = 0; i < bytes.Length; i++)
                {
                    if (existing[i] != bytes[i])
                    {
                        return false;
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        // Open the local HTML exactly the way double-clicking it in Explorer
        // does: ask the shell for the per-user .html handler. Do not force the
        // http/https handler for a local file; that bypasses the user's real
        // browser choice and can open the page blank.
        private static bool TryOpenLocalFile(string path, out string error)
        {
            error = "";
            try
            {
                string full = Path.GetFullPath(path);
                if (!File.Exists(full))
                {
                    error = UiLanguage.T("找不到文件：", "File not found: ") + full;
                    return false;
                }
                Process.Start(new ProcessStartInfo(full)
                {
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private void OpenExternal(string url)
        {
            string detail;
            if (TryOpenExternal(url, out detail))
            {
                return;
            }
            DiagnosticsLog.Warn(DiagnosticsArea.Ui, "打开网页", "失败",
                "无法打开默认浏览器", url + Environment.NewLine + detail);
        }

        internal static bool TryOpenExternal(string target, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(target))
            {
                error = "链接为空";
                return false;
            }
            try
            {
                bool web = target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    target.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                if (web)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                        return true;
                    }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                    }
                    if (TryLaunchDefaultBrowser(target, out error))
                    {
                        return true;
                    }
                    return TryLaunchKnownBrowser(target, out error);
                }

                string full = Path.GetFullPath(target);
                if (!File.Exists(full))
                {
                    error = UiLanguage.T("找不到文件：", "File not found: ") + full;
                    return false;
                }
                // Same as double-clicking the local file in Explorer.
                if (TryOpenLocalFile(full, out error))
                {
                    return true;
                }
                string url = new Uri(full).AbsoluteUri;
                // Fallback when the .html association is missing or broken.
                if (TryLaunchDefaultBrowser(url, out error))
                {
                    return true;
                }
                return TryLaunchKnownBrowser(url, out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        internal static bool TryResolveDefaultBrowserCommand(out string executable,
            out string arguments)
        {
            executable = "";
            arguments = "";
            string progId = ReadUserChoice("http") ?? ReadUserChoice("https");
            if (string.IsNullOrEmpty(progId))
            {
                return false;
            }
            string command = ReadRegistryDefault(Registry.ClassesRoot,
                progId + @"\shell\open\command");
            if (string.IsNullOrWhiteSpace(command))
            {
                command = ReadRegistryDefault(Registry.CurrentUser,
                    @"Software\Classes\" + progId + @"\shell\open\command");
            }
            if (string.IsNullOrWhiteSpace(command))
            {
                command = ReadRegistryDefault(Registry.LocalMachine,
                    @"Software\Classes\" + progId + @"\shell\open\command");
            }
            if (string.IsNullOrWhiteSpace(command))
            {
                return false;
            }
            command = Environment.ExpandEnvironmentVariables(command.Trim());
            string exe;
            string args;
            if (!SplitCommandLine(command, out exe, out args) || !File.Exists(exe))
            {
                return false;
            }
            executable = exe;
            arguments = args;
            return true;
        }

        internal static string BuildBrowserArguments(string template, string url)
        {
            string quoted = "\"" + url + "\"";
            if (string.IsNullOrWhiteSpace(template))
            {
                return quoted;
            }
            if (template.IndexOf("%1", StringComparison.OrdinalIgnoreCase) >= 0 ||
                template.IndexOf("%l", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return Regex.Replace(template, "%[1l]", quoted,
                    RegexOptions.IgnoreCase);
            }
            return (template.Trim() + " " + quoted).Trim();
        }

        private static string ReadUserChoice(string scheme)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\" +
                    scheme + @"\UserChoice"))
                {
                    return key == null ? null : key.GetValue("ProgId") as string;
                }
            }
            catch
            {
                return null;
            }
        }

        private static string ReadRegistryDefault(RegistryKey root, string subKey)
        {
            try
            {
                using (RegistryKey key = root.OpenSubKey(subKey))
                {
                    return key == null ? null : key.GetValue("") as string;
                }
            }
            catch
            {
                return null;
            }
        }

        private static bool SplitCommandLine(string command, out string executable,
            out string arguments)
        {
            executable = "";
            arguments = "";
            if (string.IsNullOrWhiteSpace(command))
            {
                return false;
            }
            if (command[0] == '"')
            {
                int end = command.IndexOf('"', 1);
                if (end <= 1)
                {
                    return false;
                }
                executable = command.Substring(1, end - 1);
                arguments = command.Substring(end + 1).Trim();
                return true;
            }
            int space = command.IndexOf(' ');
            if (space < 0)
            {
                executable = command;
                return true;
            }
            executable = command.Substring(0, space);
            arguments = command.Substring(space + 1).Trim();
            return true;
        }

        private static bool TryLaunchDefaultBrowser(string url, out string error)
        {
            error = "";
            string exe;
            string template;
            if (!TryResolveDefaultBrowserCommand(out exe, out template))
            {
                error = UiLanguage.T("未找到默认浏览器", "Default browser not found");
                return false;
            }
            try
            {
                string args = BuildBrowserArguments(template, url);
                // UseShellExecute=false would bypass file associations entirely;
                // running the default browser exe directly with the URL keeps
                // the API/shortcut semantics identical to Windows itself.
                Process.Start(new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false
                });
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool TryLaunchKnownBrowser(string url, out string error)
        {
            error = "";
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string local = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(pf86)) candidates.Add(Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"));
            if (!string.IsNullOrEmpty(pf)) candidates.Add(Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"));
            if (!string.IsNullOrEmpty(pf)) candidates.Add(Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"));
            if (!string.IsNullOrEmpty(pf86)) candidates.Add(Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"));
            if (!string.IsNullOrEmpty(local)) candidates.Add(Path.Combine(local, @"Google\Chrome\Application\chrome.exe"));
            if (!string.IsNullOrEmpty(pf)) candidates.Add(Path.Combine(pf, @"Mozilla Firefox\firefox.exe"));
            if (!string.IsNullOrEmpty(pf86)) candidates.Add(Path.Combine(pf86, @"Mozilla Firefox\firefox.exe"));
            var failures = new StringBuilder();
            foreach (string candidate in candidates)
            {
                if (!File.Exists(candidate))
                {
                    continue;
                }
                try
                {
                    Process.Start(new ProcessStartInfo(candidate, "\"" + url + "\"")
                    {
                        UseShellExecute = false
                    });
                    return true;
                }
                catch (Exception ex)
                {
                    if (failures.Length > 0) failures.Append("; ");
                    failures.Append(Path.GetFileName(candidate) + ": " + ex.Message);
                }
            }
            error = failures.Length > 0
                ? failures.ToString()
                : UiLanguage.T("没有可用的浏览器", "No browser available");
            return false;
        }

        private void OpenLog()
        {
            try
            {
                string root = rootBox == null ? "" : rootBox.Text.Trim();
                LogTableForm.Show(this, null, DiagnosticsLog.LauncherLogPath(root));
            }
            catch (Exception ex)
            {
                string root = rootBox == null ? "" : rootBox.Text.Trim();
                FailureDialog.ShowError(this, UiLanguage.T("打开运行日志失败", "Failed to open log"),
                    root, ex, DiagnosticsArea.Ui, DiagnosticsLog.LauncherLogPath(root));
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
                FailureDialog.ShowError(this, UiLanguage.T("打开目录失败", "Failed to open folder"),
                    path, ex, DiagnosticsArea.Ui, null);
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

        private ExternalLinkLabel AddExternalLink(Control parent, string text, int x, int y,
            int w, int h, float size, Color color)
        {
            var label = new ExternalLinkLabel();
            label.Location = new Point(x, y);
            label.Size = new Size(w, h);
            label.Font = new Font("Microsoft YaHei UI", size, FontStyle.Regular,
                GraphicsUnit.Point);
            label.ForeColor = color;
            label.Text = text;
            label.UseMnemonic = false;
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
                       UiTheme.WindowBack,
                       UiTheme.IsLight ? Color.FromArgb(236, 241, 248) : Color.FromArgb(16, 22, 30),
                       90f))
            {
                e.Graphics.FillRectangle(backdrop, rect);
            }
            using (var glowPath = new GraphicsPath())
            {
                glowPath.AddEllipse(-210, -260, 760, 560);
                using (var glow = new PathGradientBrush(glowPath))
                {
                    glow.CenterColor = UiTheme.IsLight
                        ? Color.FromArgb(20, 232, 162, 54)
                        : Color.FromArgb(26, 240, 166, 58);
                    glow.SurroundColors = new[] { Color.Transparent };
                    e.Graphics.FillPath(glow, glowPath);
                }
            }
        }

        private FlatButton MakeGearButton(int x, int y)
        {
            var button = new FlatButton();
            button.Location = new Point(x, y);
            button.Size = new Size(32, 28);
            button.Font = new Font("Microsoft YaHei UI", 8.1F,
                FontStyle.Bold, GraphicsUnit.Point);
            button.NormalBack = Color.FromArgb(15, 21, 29);
            button.HoverBack = Color.FromArgb(29, 38, 48);
            button.PressedBack = Color.FromArgb(12, 17, 23);
            button.BorderColor = Color.FromArgb(44, 55, 68);
            button.ForeColor = Color.FromArgb(201, 161, 96);
            button.Icon = FlatIcon.Gear;
            button.Text = "";
            button.Cursor = Cursors.Hand;
            button.AccessibleName = UiLanguage.T("设置", "Settings");
            return button;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // Showing this modal wizard disables the other top-level windows.
            // The model library is a background tool and stays usable.
            ModelLibraryForm library = ModelLibraryForm.Current;
            if (library != null)
            {
                library.EnsureEnabled();
            }
        }

        private void OpenSettings()
        {
            using (var settings = new SettingsForm(UiLanguage.English,
                TrayHost.CloseToTray, UiZoom.Percent, PerformanceOverlayPreference.Enabled))
            {
                settings.SettingsSaved += delegate(SettingsForm saved)
                {
                    SetLanguage(saved.SelectedEnglish, true);
                };
                settings.ShowDialog(this);
                if (!settings.HasSaved)
                {
                    return;
                }
                SetLanguage(settings.SelectedEnglish, true);
            }
        }

        private void SetLanguage(bool english, bool force = false)
        {
            if (!force && UiLanguage.English == english)
            {
                return;
            }
            UiLanguage.English = english;
            UiLanguage.Apply(this);
            RefreshEnvironment();
            RefreshModelChoices();
            if (settingsButton != null)
            {
                settingsButton.AccessibleName = UiLanguage.T("设置", "Settings");
            }
            if (settingsTip != null)
            {
                settingsTip.SetToolTip(settingsButton, UiLanguage.T("设置", "Settings"));
            }
            UiLanguage.Save(LauncherStorage.PrefsWritePath);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (resultTimer != null)
                {
                    resultTimer.Stop();
                    resultTimer.Dispose();
                }
                if (setupOperation != null)
                {
                    setupOperation.Dispose();
                    setupOperation = null;
                }
                if (settingsTip != null)
                {
                    settingsTip.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Text link with an external-page glyph (a box with an arrow leaving the
    /// top-right corner) so it reads as "open in browser" rather than "next".
    /// </summary>
    internal sealed class ExternalLinkLabel : Label
    {
        private bool hover;

        public ExternalLinkLabel()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            AutoSize = false;
            BackColor = Color.Transparent;
            UseMnemonic = false;
            Cursor = Cursors.Hand;
            TextAlign = ContentAlignment.MiddleLeft;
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

        protected override void OnTextChanged(EventArgs e)
        {
            Invalidate();
            base.OnTextChanged(e);
        }

        protected override void OnFontChanged(EventArgs e)
        {
            Invalidate();
            base.OnFontChanged(e);
        }

        protected override void OnForeColorChanged(EventArgs e)
        {
            Invalidate();
            base.OnForeColorChanged(e);
        }

        protected override void OnResize(EventArgs e)
        {
            Invalidate();
            base.OnResize(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            if (string.IsNullOrEmpty(Text))
            {
                return;
            }
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float icon = Math.Max(10f, (float)Math.Round(Font.Height * 0.84f));
            const float gap = 4f;
            Font drawFont = Font;
            Font underlined = null;
            if (hover)
            {
                underlined = new Font(Font, Font.Style | FontStyle.Underline);
                drawFont = underlined;
            }
            try
            {
                Size textSize = TextRenderer.MeasureText(Text, drawFont,
                    new Size(2048, 64),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix);
                float total = textSize.Width + gap + icon;
                float x = 0f;
                if (TextAlign == ContentAlignment.TopRight ||
                    TextAlign == ContentAlignment.MiddleRight ||
                    TextAlign == ContentAlignment.BottomRight)
                {
                    x = ClientSize.Width - total;
                }
                else if (TextAlign == ContentAlignment.TopCenter ||
                         TextAlign == ContentAlignment.MiddleCenter ||
                         TextAlign == ContentAlignment.BottomCenter)
                {
                    x = (ClientSize.Width - total) / 2f;
                }
                if (x < 0f)
                {
                    x = 0f;
                }
                float textY = (ClientSize.Height - textSize.Height) / 2f;
                var textRect = new Rectangle((int)Math.Round(x),
                    (int)Math.Round(textY), textSize.Width + 1, textSize.Height);
                TextRenderer.DrawText(g, Text, drawFont, textRect, ForeColor,
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix);
                DrawExternalGlyph(g, x + textSize.Width + gap,
                    (ClientSize.Height - icon) / 2f, icon);
            }
            finally
            {
                if (underlined != null)
                {
                    underlined.Dispose();
                }
            }
        }

        private void DrawExternalGlyph(Graphics g, float x, float y, float size)
        {
            using (var pen = new Pen(ForeColor, Math.Max(1.2f, size * 0.12f)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, new[]
                {
                    new PointF(x + size * 0.10f, y + size * 0.38f),
                    new PointF(x + size * 0.10f, y + size * 0.90f),
                    new PointF(x + size * 0.62f, y + size * 0.90f),
                    new PointF(x + size * 0.62f, y + size * 0.60f)
                });
                g.DrawLine(pen,
                    x + size * 0.40f, y + size * 0.62f,
                    x + size * 0.90f, y + size * 0.12f);
                g.DrawLines(pen, new[]
                {
                    new PointF(x + size * 0.58f, y + size * 0.12f),
                    new PointF(x + size * 0.90f, y + size * 0.12f),
                    new PointF(x + size * 0.90f, y + size * 0.44f)
                });
            }
        }
    }

    internal sealed class SetupSelect : Control
    {
        private bool pressed;
        private float hoverT;
        private float pressT;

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
            AccessibleRole = AccessibleRole.ComboBox;
            Cursor = Cursors.Hand;
            Size = new Size(240, 30);
        }

        // Keyboard activation must take the same path as a click so every
        // caller keeps its existing option-popup wiring.
        internal void RequestOpen()
        {
            if (Enabled) OnClick(EventArgs.Empty);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            if (keyData == Keys.Up || keyData == Keys.Down ||
                keyData == Keys.Left || keyData == Keys.Right)
            {
                return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled) return;
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter ||
                e.KeyCode == Keys.Down || e.KeyCode == Keys.F4 ||
                (e.Alt && e.KeyCode == Keys.Down))
            {
                RequestOpen();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            UiMotion.Animate(this, "select-hover", hoverT, 1f, 140, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pressed = false;
            UiMotion.Animate(this, "select-hover", hoverT, 0f, 180, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            UiMotion.Animate(this, "select-press", pressT, 0f, 110, delegate(float value)
            {
                pressT = value;
                Invalidate();
            });
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            if (mevent.Button == MouseButtons.Left)
            {
                if (CanFocus) Focus();
                pressed = true;
                UiMotion.Animate(this, "select-press", pressT, 1f, 80, delegate(float value)
                {
                    pressT = value;
                    Invalidate();
                });
            }
            base.OnMouseDown(mevent);
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            if (mevent.Button == MouseButtons.Left)
            {
                pressed = false;
                UiMotion.Animate(this, "select-press", pressT, 0f, 130, delegate(float value)
                {
                    pressT = value;
                    Invalidate();
                });
            }
            base.OnMouseUp(mevent);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture && (pressed || pressT > 0.01f))
            {
                pressed = false;
                UiMotion.Animate(this, "select-press", pressT, 0f, 130, delegate(float value)
                {
                    pressT = value;
                    Invalidate();
                });
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            float scale = UiScale.For(this);
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(7, (int)Math.Round(9 * scale));
            Color back;
            Color border;
            if (!Enabled)
            {
                back = UiTheme.Surface(Color.FromArgb(20, 26, 33));
                border = UiTheme.Border(Color.FromArgb(37, 46, 57));
            }
            else
            {
                back = UiMotion.Blend(
                    UiTheme.Surface(Color.FromArgb(13, 19, 26)),
                    UiTheme.Surface(Color.FromArgb(22, 30, 39)), hoverT);
                if (pressT > 0f)
                {
                    back = UiMotion.Blend(back, UiTheme.Surface(Color.FromArgb(23, 31, 40)), pressT);
                }
                border = UiMotion.Blend(
                    UiTheme.Border(Color.FromArgb(48, 61, 75)),
                    UiTheme.Border(Color.FromArgb(74, 92, 111)), hoverT);
                if (pressT > 0f)
                {
                    border = UiMotion.Blend(border, UiTheme.Border(Color.FromArgb(58, 73, 90)), pressT);
                }
            }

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
                Enabled ? UiTheme.Ink(Color.FromArgb(231, 237, 243)) : UiTheme.Ink(Color.FromArgb(96, 108, 122)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                TextFormatFlags.SingleLine);

            int cx = Width - (int)Math.Round(14 * scale);
            int cy = Height / 2;
            int half = Math.Max(3, (int)Math.Round(4 * scale));
            using (var pen = new Pen(
                       Enabled ? UiTheme.Ink(Color.FromArgb(174, 186, 199)) : UiTheme.Ink(Color.FromArgb(88, 100, 114)),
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
        private const int SweepDuration = 1400;
        private long sweepTick;
        private double sweepElapsed;
        private int? percent;
        private float displayValue;

        internal bool FailureTint { get; set; }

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
            timer.Interval = 16;
            timer.Tick += delegate
            {
                long now = Stopwatch.GetTimestamp();
                double step = (now - sweepTick) * 1000.0 / Stopwatch.Frequency;
                sweepTick = now;
                sweepElapsed = (sweepElapsed + Math.Min(step, 26)) % SweepDuration;
                Invalidate();
            };
        }

        internal void ShowProgress(int? next)
        {
            if (next.HasValue) next = Math.Max(0, Math.Min(100, next.Value));
            bool modeChanged = next.HasValue != percent.HasValue;
            bool valueChanged = next != percent;
            bool firstFrame = !Visible;
            percent = next;
            if (modeChanged || firstFrame)
            {
                UiMotion.Stop(this, "setup-progress");
                displayValue = next.GetValueOrDefault();
                sweepElapsed = 0;
                Visible = true;
                SyncSweep();
                Invalidate();
            }
            else if (next.HasValue && valueChanged)
            {
                UiMotion.Animate(this, "setup-progress", displayValue, next.Value, 190,
                    delegate(float progress)
                    {
                        displayValue = progress;
                        Invalidate();
                    });
            }
        }

        internal void HideProgress()
        {
            UiMotion.Stop(this, "setup-progress");
            Visible = false;
            percent = null;
            displayValue = 0;
            sweepElapsed = 0;
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                UiMotion.Stop(this, "setup-progress");
                displayValue = percent.GetValueOrDefault();
            }
            SyncSweep();
        }

        private void SyncSweep()
        {
            if (timer == null) return;
            if (!percent.HasValue && Visible && UiMotion.Enabled)
            {
                sweepTick = Stopwatch.GetTimestamp();
                timer.Start();
            }
            else
            {
                timer.Stop();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 1 || Height <= 1) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(3, Height / 2);
            using (GraphicsPath path = CardPanel.RoundRect(rect, radius))
            using (var track = new SolidBrush(UiTheme.IsLight
                ? Color.FromArgb(224, 230, 238)
                : Color.FromArgb(36, 46, 58)))
            {
                e.Graphics.FillPath(track, path);
                e.Graphics.SetClip(path);

                float segment = percent.HasValue
                    ? (Width - 1) * (displayValue / 100f)
                    : Math.Min(Width - 1, Math.Max(30f, Width * 0.28f));
                float x = 0;
                if (!percent.HasValue)
                {
                    x = timer.Enabled
                        ? (float)(sweepElapsed / SweepDuration) * (Width + segment) - segment
                        : (Width - segment) / 2f;
                }
                if (segment > 0)
                {
                    var fill = new RectangleF(x, 1, segment, Math.Max(1, Height - 2));
                    using (var brush = new LinearGradientBrush(
                        new Rectangle(0, 0, Math.Max(1, Width), Math.Max(1, Height)),
                        FailureTint ? Color.FromArgb(170, 92, 92) : Color.FromArgb(201, 161, 96),
                        FailureTint ? Color.FromArgb(214, 122, 122) : Color.FromArgb(240, 183, 92),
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
                UiMotion.Stop(this, "setup-progress");
                timer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class SetupInput : Control
    {
        private static readonly Color InputBack = Color.FromArgb(22, 30, 39);
        private readonly TextBox textBox;
        private float hoverT;
        private float focusT;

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
            textBox.GotFocus += delegate
            {
                UiMotion.Animate(this, "input-focus", focusT, 1f, 160, delegate(float value)
                {
                    focusT = value;
                    Invalidate();
                });
            };
            textBox.LostFocus += delegate
            {
                UiMotion.Animate(this, "input-focus", focusT, 0f, 200, delegate(float value)
                {
                    focusT = value;
                    Invalidate();
                });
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

        public int MaxLength
        {
            get { return textBox.MaxLength; }
            set { textBox.MaxLength = value; }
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
            UiMotion.Animate(this, "input-hover", hoverT, 1f, 140, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            UiMotion.Animate(this, "input-hover", hoverT, 0f, 180, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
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
                ? UiTheme.Surface(Color.FromArgb(20, 26, 33))
                : UiTheme.Surface(InputBack);
            Color border;
            if (!Enabled)
            {
                border = UiTheme.Border(Color.FromArgb(37, 46, 57));
            }
            else
            {
                border = UiMotion.Blend(
                    UiTheme.Border(Color.FromArgb(48, 61, 75)),
                    UiTheme.Border(Color.FromArgb(74, 92, 111)), hoverT);
                border = UiMotion.Blend(border,
                    UiTheme.IsLight ? Color.FromArgb(209, 134, 24) : Color.FromArgb(201, 161, 96), focusT);
            }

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
