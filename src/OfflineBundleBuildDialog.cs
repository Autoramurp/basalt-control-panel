using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class OfflineBundleBuildDialog : ScaledForm, IB3ThemedForm
    {
        private readonly string currentRoot;
        private readonly string currentModelsDir;
        private readonly Label titleLabel;
        private readonly Label subtitleLabel;
        private readonly CardPanel targetCard;
        private readonly Label archLabel;
        private readonly B3SegmentedPicker archPicker;
        private readonly Label channelLabel;
        private readonly SetupSelect channelSelect;
        private readonly Label versionLabel;
        private readonly SetupInput versionBox;
        private readonly FlatButton fetchLatestButton;
        private readonly Label prereqLabel;
        private readonly CardPanel outputCard;
        private readonly Label outputLabel;
        private readonly SetupInput outputBox;
        private readonly FlatButton browseOutputButton;
        private readonly Label includeModelsHeading;
        private readonly B3ToggleSwitch includeModelsSwitch;
        private readonly CheckedListBox modelList;
        private readonly Label archiveLabel;
        private readonly Label estimateLabel;
        private readonly SetupProgressBar progressBar;
        private readonly Label progressLabel;
        private readonly ToolTip statusToolTip;
        private readonly FlatButton openOutputButton;
        private readonly FlatButton closeButton;
        private readonly FlatButton buildButton;
        private OptionPopup activePopup;

        private WindowsArchitectureKind selectedArch = WindowsArchitectureKind.X64;
        private EngineChannelKind selectedChannel = EngineChannelKind.OfficialBlackwell;
        private bool building;
        private CancellationTokenSource cts;
        private string lastOutputDir = "";
        private readonly List<SetupModelEntry> availableModels = new List<SetupModelEntry>();

        protected override bool EnableDarkAmberGlow { get { return true; } }
        protected override Color WindowCaptionBackColor { get { return DashboardPalette.WorkspaceBack; } }
        protected override Color WindowCaptionTextColor { get { return DashboardPalette.Ink; } }
        protected override Color WindowCaptionBorderColor { get { return DashboardPalette.Line; } }

        internal OfflineBundleBuildDialog(string root, string modelsDir)
        {
            currentRoot = root ?? "";
            currentModelsDir = modelsDir ?? "";
            selectedArch = WindowsArchitecture.CurrentOs == WindowsArchitectureKind.Arm64
                ? WindowsArchitectureKind.Arm64 : WindowsArchitectureKind.X64;

            Text = UiLanguage.T("制作离线部署包", "Build offline bundle");
            ClientSize = new Size(700, 520);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = B3Fonts.TextPx(12.5f, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            titleLabel = AddLabel(this, Text, 20, 14, 460, 28, 17f, true, DashboardPalette.Ink);
            subtitleLabel = AddLabel(this,
                UiLanguage.T("在联网电脑上收集目标平台引擎、Python、依赖 wheel 与运行库（不含个人配置与凭据）。",
                    "Collect engine, Python, wheels, and runtimes for an air-gapped target PC (no personal settings or keys)."),
                20, 42, 660, 20, 11.2f, false, DashboardPalette.Muted);

            // Target card
            targetCard = MakeCard(this, 20, 68, 660, 148);
            archLabel = AddLabel(targetCard, UiLanguage.T("目标架构", "Target architecture"), 16, 12, 130, 28, 12f, false, DashboardPalette.Ink);
            archPicker = new B3SegmentedPicker("Windows x64", "Windows ARM64");
            archPicker.Location = new Point(156, 12);
            archPicker.Size = new Size(256, 28);
            archPicker.SetSelected(selectedArch == WindowsArchitectureKind.Arm64 ? 1 : 0, false);
            archPicker.SelectedIndexChanged += delegate
            {
                selectedArch = archPicker.SelectedIndex == 1
                    ? WindowsArchitectureKind.Arm64 : WindowsArchitectureKind.X64;
                if (selectedArch == WindowsArchitectureKind.Arm64 &&
                    EngineChannelSnapshot.IsCommunityKind(selectedChannel))
                {
                    selectedChannel = EngineChannelKind.OfficialBlackwell;
                    versionBox.Text = "";
                }
                UpdateChannelText();
                UpdatePrereqAndEstimate();
            };
            targetCard.Controls.Add(archPicker);

            channelLabel = AddLabel(targetCard, UiLanguage.T("引擎渠道", "Engine channel"), 16, 48, 130, 28, 12f, false, DashboardPalette.Ink);
            channelSelect = new SetupSelect();
            channelSelect.UseButtonSurface = true;
            channelSelect.Location = new Point(156, 48);
            channelSelect.Size = new Size(256, 28);
            channelSelect.Font = B3Fonts.TextPx(12f, FontStyle.Regular);
            channelSelect.Click += delegate { ShowChannelMenu(); };
            targetCard.Controls.Add(channelSelect);

            versionLabel = AddLabel(targetCard, UiLanguage.T("目标版本", "Engine version"), 16, 84, 130, 28, 12f, false, DashboardPalette.Ink);
            versionBox = new SetupInput();
            versionBox.Location = new Point(156, 84);
            versionBox.Size = new Size(256, 28);
            versionBox.Font = B3Fonts.TextPx(12f, FontStyle.Regular);
            versionBox.Text = "";
            targetCard.Controls.Add(versionBox);

            fetchLatestButton = MakeButton(UiLanguage.T("获取最新", "Fetch latest"), 422, 84, 108, 28, B3ButtonVariant.Secondary);
            fetchLatestButton.Click += async delegate { await FetchLatestVersionAsync(); };
            targetCard.Controls.Add(fetchLatestButton);

            prereqLabel = AddLabel(targetCard, "", 16, 118, 628, 22, 11f, false, DashboardPalette.Muted);

            // Output & optional models card
            outputCard = MakeCard(this, 20, 226, 660, 202);
            outputLabel = AddLabel(outputCard, UiLanguage.T("输出目录", "Output folder"), 16, 12, 130, 28, 12f, false, DashboardPalette.Ink);
            outputBox = new SetupInput();
            outputBox.Location = new Point(156, 12);
            outputBox.Size = new Size(376, 28);
            outputBox.Font = B3Fonts.TextPx(12f, FontStyle.Regular);
            outputBox.Text = DefaultOutputDirectory();
            outputBox.TextChanged += delegate { UpdatePrereqAndEstimate(); };
            outputCard.Controls.Add(outputBox);

            browseOutputButton = MakeButton(UiLanguage.T("选择目录…", "Browse…"), 540, 12, 104, 28, B3ButtonVariant.Secondary);
            browseOutputButton.Click += delegate
            {
                string picked = FolderPicker.PickFolder(this,
                    UiLanguage.T("选择离线部署包输出目录", "Choose offline bundle output folder"),
                    outputBox.Text.Trim());
                if (!string.IsNullOrWhiteSpace(picked)) outputBox.Text = picked;
            };
            outputCard.Controls.Add(browseOutputButton);

            archiveLabel = AddLabel(outputCard, "", 16, 43, 628, 22, 11.5f, false, DashboardPalette.Ink);
            archiveLabel.AutoEllipsis = true;
            includeModelsHeading = AddLabel(outputCard,
                UiLanguage.T("同时打包本地模型（可选，默认关闭）", "Include local models (optional, off by default)"),
                16, 68, 380, 26, 12f, false, DashboardPalette.Ink);
            includeModelsSwitch = new B3ToggleSwitch();
            includeModelsSwitch.ShowStateLabel = false;
            includeModelsSwitch.SetLabels(UiLanguage.T("开启", "On"), UiLanguage.T("关闭", "Off"));
            includeModelsSwitch.Location = new Point(594, 69);
            includeModelsSwitch.Size = new Size(50, 24);
            includeModelsSwitch.CheckedChanged += delegate
            {
                modelList.Enabled = includeModelsSwitch.Checked;
                UpdatePrereqAndEstimate();
            };
            outputCard.Controls.Add(includeModelsSwitch);

            modelList = new CheckedListBox();
            modelList.Location = new Point(16, 98);
            modelList.Size = new Size(628, 70);
            modelList.BorderStyle = BorderStyle.FixedSingle;
            modelList.CheckOnClick = true;
            modelList.Enabled = false;
            modelList.ItemCheck += delegate
            {
                if (IsHandleCreated) BeginInvoke(new Action(UpdatePrereqAndEstimate));
            };
            outputCard.Controls.Add(modelList);

            estimateLabel = AddLabel(outputCard, "", 16, 174, 628, 22, 11f, false, DashboardPalette.Muted);

            // Progress row
            progressBar = new SetupProgressBar();
            progressBar.Location = new Point(20, 440);
            progressBar.Size = new Size(660, 6);
            progressBar.Visible = false;
            Controls.Add(progressBar);

            progressLabel = AddLabel(this, "", 20, 450, 660, 20, 11f, false, DashboardPalette.Muted);
            progressLabel.AutoEllipsis = true;
            statusToolTip = new ToolTip();
            statusToolTip.AutoPopDelay = 20000;
            statusToolTip.InitialDelay = 300;
            statusToolTip.ReshowDelay = 100;
            statusToolTip.ShowAlways = true;

            openOutputButton = MakeButton(UiLanguage.T("打开输出位置", "Open output"), 20, 478, 124, 30, B3ButtonVariant.Secondary);
            openOutputButton.Visible = false;
            openOutputButton.Click += delegate
            {
                if (!string.IsNullOrWhiteSpace(lastOutputDir))
                {
                    try
                    {
                        if (File.Exists(lastOutputDir))
                        {
                            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + lastOutputDir + "\"") { UseShellExecute = true });
                        }
                        else if (Directory.Exists(lastOutputDir))
                        {
                            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + lastOutputDir + "\"") { UseShellExecute = true });
                        }
                    }
                    catch { }
                }
            };
            Controls.Add(openOutputButton);

            closeButton = MakeButton(UiLanguage.T("关闭", "Close"), 476, 478, 86, 30, B3ButtonVariant.Secondary);
            closeButton.Click += delegate
            {
                if (building && cts != null)
                {
                    cts.Cancel();
                    progressLabel.Text = UiLanguage.T("正在取消制作…", "Cancelling build…");
                    return;
                }
                Close();
            };
            Controls.Add(closeButton);

            buildButton = MakeButton(UiLanguage.T("开始制作", "Build bundle"), 572, 478, 108, 30, B3ButtonVariant.Primary);
            buildButton.Click += async delegate { await StartBuildAsync(); };
            Controls.Add(buildButton);

            versionBox.TextChanged += delegate { UpdateArchivePreview(); };
            LoadAvailableModels();
            UpdateChannelText();
            UpdatePrereqAndEstimate();
            ApplyB3Theme();

            if (OfflineMode.IsEnabled)
            {
                buildButton.Enabled = false;
                fetchLatestButton.Enabled = false;
                SetStatusText(UiLanguage.T(
                    "已开启离线模式，制作离线部署包需先在设置中关闭离线模式。",
                    "Offline mode is enabled. Disable offline mode in Settings to build a bundle."),
                    DashboardPalette.Warning);
            }
        }

        private void SetStatusText(string text, Color color)
        {
            string value = text ?? "";
            progressLabel.ForeColor = color;
            progressLabel.Text = value;
            if (statusToolTip != null)
            {
                statusToolTip.SetToolTip(progressLabel, value.Length > 0 ? value : null);
            }
        }

        private string DefaultOutputDirectory()
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (!string.IsNullOrWhiteSpace(desktop))
                    return desktop;
            }
            catch { }
            return Path.GetTempPath();
        }

        private void LoadAvailableModels()
        {
            modelList.Items.Clear();
            availableModels.Clear();
            try
            {
                List<SetupModelEntry> found = SetupWizardForm.ScanModels(currentRoot, currentModelsDir);
                for (int i = 0; i < found.Count; i++)
                {
                    SetupModelEntry m = found[i];
                    availableModels.Add(m);
                    long bytes = 0;
                    foreach (string p in OfflineBundleBuilder.ExpandModelParts(m.Path))
                    {
                        try { bytes += new FileInfo(p).Length; } catch { }
                    }
                    modelList.Items.Add(Path.GetFileName(m.Path) + "  (" + SetupFormat.Bytes(bytes) + ")", false);
                }
                if (availableModels.Count == 0)
                {
                    modelList.Items.Add(UiLanguage.T("当前未检测到本地 .basalt 模型", "No local .basalt models found"), false);
                    modelList.Enabled = false;
                    includeModelsSwitch.Enabled = false;
                }
            }
            catch
            {
            }
        }

        private void ShowChannelMenu()
        {
            var kinds = new List<EngineChannelKind> { EngineChannelKind.OfficialBlackwell };
            var labels = new List<string> { selectedArch == WindowsArchitectureKind.Arm64
                ? UiLanguage.T("官方 Basalt (ARM64)", "Official Basalt (ARM64)")
                : UiLanguage.T("官方 Basalt (RTX 50)", "Official Basalt (RTX 50)") };
            if (selectedArch == WindowsArchitectureKind.X64)
            {
                kinds.Add(EngineChannelKind.BasaltAda);
                labels.Add(UiLanguage.T("Basalt-Ada (社区 · RTX 40)", "Basalt-Ada (Community · RTX 40)"));
                kinds.Add(EngineChannelKind.BasaltRtx40);
                labels.Add(UiLanguage.T("Basalt-RTX40 (社区 · RTX 40)", "Basalt-RTX40 (Community · RTX 40)"));
                kinds.Add(EngineChannelKind.BasaltAmpere);
                labels.Add(UiLanguage.T("Basalt-Ampere (社区 · RTX 30)", "Basalt-Ampere (Community · RTX 30)"));
                kinds.Add(EngineChannelKind.BasaltAmpereNext);
                labels.Add(UiLanguage.T("Basalt-Ampere-Next (社区 · RTX 30/40)", "Basalt-Ampere-Next (Community · RTX 30/40)"));
            }
            int current = Math.Max(0, kinds.IndexOf(selectedChannel));
            activePopup = OptionPopup.ShowToggle(channelSelect, labels.ToArray(), null, current, delegate(int idx)
            {
                if (idx >= 0 && idx < kinds.Count)
                {
                    if (selectedChannel != kinds[idx]) versionBox.Text = "";
                    selectedChannel = kinds[idx];
                    UpdateChannelText();
                    UpdatePrereqAndEstimate();
                }
            }, this);
            if (activePopup != null)
            {
                OptionPopup opened = activePopup;
                opened.FormClosed += delegate { if (activePopup == opened) activePopup = null; };
            }
        }

        private void UpdateChannelText()
        {
            if (selectedChannel == EngineChannelKind.BasaltAda)
                channelSelect.Text = "Basalt-Ada (RTX 40)";
            else if (selectedChannel == EngineChannelKind.BasaltRtx40)
                channelSelect.Text = "Basalt-RTX40 (RTX 40)";
            else if (selectedChannel == EngineChannelKind.BasaltAmpere)
                channelSelect.Text = "Basalt-Ampere (RTX 30)";
            else if (selectedChannel == EngineChannelKind.BasaltAmpereNext)
                channelSelect.Text = "Basalt-Ampere-Next (RTX 30/40)";
            else
                channelSelect.Text = selectedArch == WindowsArchitectureKind.Arm64
                    ? UiLanguage.T("官方 Basalt (ARM64)", "Official Basalt (ARM64)")
                    : UiLanguage.T("官方 Basalt (RTX 50)", "Official Basalt (RTX 50)");
        }

        private void UpdateArchivePreview()
        {
            string name = OfflineBundleBuilder.ArchiveName(OfflineBundleBuilder.ArchitectureKey(selectedArch),
                selectedChannel, versionBox.Text.Trim(), includeModelsSwitch.Checked && modelList.CheckedIndices.Count > 0);
            string output = outputBox.Text.Trim();
            if (output.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                try { name = Path.GetFileName(output); } catch (ArgumentException) { }
            }
            archiveLabel.Text = UiLanguage.T("文件名预览  ", "Filename preview  ") + name;
            statusToolTip.SetToolTip(archiveLabel, name + Environment.NewLine + UiLanguage.T(
                "Auto 将替换为实际版本。同名文件自动编号。", "Auto becomes the resolved version. Duplicates are numbered."));
        }

        private void UpdatePrereqAndEstimate()
        {
            UpdateArchivePreview();
            string driverReq = OfflineBundleBuilder.DefaultDriverRequirement(selectedArch);
            prereqLabel.Text = UiLanguage.T("目标机要求：" + driverReq + " · 若留空版本号则自动获取最新正式版",
                "Target requires: " + driverReq + " · Leave version blank for latest release");

            long modelBytes = 0;
            if (includeModelsSwitch.Checked)
            {
                foreach (int idx in modelList.CheckedIndices)
                {
                    if (idx < 0 || idx >= availableModels.Count) continue;
                    foreach (string p in OfflineBundleBuilder.ExpandModelParts(availableModels[idx].Path))
                    {
                        try { modelBytes += new FileInfo(p).Length; } catch { }
                    }
                }
            }
            long baseEst = selectedArch == WindowsArchitectureKind.Arm64 ? 520L * 1024 * 1024 : 760L * 1024 * 1024;
            long totalEst = baseEst + modelBytes;
            estimateLabel.Text = UiLanguage.T(
                "预计输出约 " + SetupFormat.Bytes(totalEst) + "（含临时空间建议预留 " + SetupFormat.Bytes(totalEst + 1024L * 1024 * 1024) + "）",
                "Estimated output ~" + SetupFormat.Bytes(totalEst) + " (recommend " + SetupFormat.Bytes(totalEst + 1024L * 1024 * 1024) + " free)");
        }

        private async Task FetchLatestVersionAsync()
        {
            if (OfflineMode.IsEnabled || building) return;
            fetchLatestButton.Enabled = false;
            SetStatusText(UiLanguage.T("正在查询最新正式版本…", "Fetching latest release…"), DashboardPalette.Muted);
            try
            {
                EngineChannelKind ch = selectedChannel;
                string tag = await Task.Run(delegate
                {
                    if (ch == EngineChannelKind.OfficialBlackwell)
                    {
                        return BasaltUpdateChecker.FetchLatestRelease(CancellationToken.None).Tag;
                    }
                    return CommunityUpdates.Latest(ch, CancellationToken.None).Tag;
                });
                if (!IsDisposed && !building && ch == selectedChannel && !string.IsNullOrWhiteSpace(tag))
                {
                    versionBox.Text = tag;
                    SetStatusText(UiLanguage.T("已获取最新版本：" + tag, "Latest release: " + tag), DashboardPalette.Green);
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    SetStatusText(UiLanguage.T("查询失败：", "Lookup failed: ") + ex.Message, DashboardPalette.Warning);
                }
            }
            finally
            {
                if (!IsDisposed) fetchLatestButton.Enabled = !OfflineMode.IsEnabled;
            }
        }

        private async Task StartBuildAsync()
        {
            if (building || OfflineMode.IsEnabled) return;
            var spec = new OfflineBundleBuildSpec
            {
                TargetArchitecture = selectedArch,
                TargetGpuSummary = OfflineBundleBuilder.DefaultGpuSummary(selectedArch, selectedChannel),
                EngineChannel = selectedChannel,
                EngineTag = versionBox.Text.Trim(),
                OutputDirectory = outputBox.Text.Trim(),
                ExportAsZip = true,
                IncludeModels = includeModelsSwitch.Checked
            };
            if (spec.IncludeModels)
            {
                foreach (int idx in modelList.CheckedIndices)
                {
                    if (idx >= 0 && idx < availableModels.Count)
                        spec.SelectedModelPaths.Add(availableModels[idx].Path);
                }
            }

            string err;
            if (!OfflineBundleBuilder.ValidateSpec(spec, out err))
            {
                SetStatusText(err, DashboardPalette.Red);
                return;
            }

            building = true;
            buildButton.Enabled = false;
            archPicker.Enabled = false;
            channelSelect.Enabled = false;
            versionBox.Enabled = false;
            fetchLatestButton.Enabled = false;
            outputBox.Enabled = false;
            browseOutputButton.Enabled = false;
            includeModelsSwitch.Enabled = false;
            modelList.Enabled = false;
            openOutputButton.Visible = false;
            closeButton.Text = UiLanguage.T("取消", "Cancel");
            progressBar.Visible = true;
            progressBar.ShowProgress(2);
            cts = new CancellationTokenSource();

            IDisposable reg = null;
            try
            {
                CancellationToken token = cts.Token;
                Task<OfflineBundleBuildResult> task = Task.Run(delegate
                {
                    return OfflineBundleBuilder.Build(spec, delegate(OfflineBundleBuildProgress p)
                    {
                        if (IsDisposed) return;
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                if (IsDisposed) return;
                                progressBar.ShowProgress(p.Percent);
                                SetStatusText("[" + p.Step + "/" + p.TotalSteps + "] " + p.Message +
                                    (string.IsNullOrWhiteSpace(p.Detail) ? "" : " · " + p.Detail),
                                    DashboardPalette.Muted);
                            }));
                        }
                        catch { }
                    }, token);
                });
                reg = OfflineMode.RegisterActiveTask("offline-bundle-build", cts, task, false);
                OfflineBundleBuildResult res = await task;
                if (IsDisposed) return;

                if (res.Success)
                {
                    lastOutputDir = !string.IsNullOrWhiteSpace(res.ArchivePath)
                        ? res.ArchivePath : res.BundleDirectory;
                    progressBar.ShowProgress(100);
                    string outName = !string.IsNullOrWhiteSpace(res.ArchivePath)
                        ? Path.GetFileName(res.ArchivePath) + " · " : "";
                    SetStatusText(UiLanguage.T(
                        "制作完成：" + outName + res.FileCount + " 个文件，共 " + SetupFormat.Bytes(res.TotalBytes) +
                        " · " + OfflineBundleManifest.ProvenanceLabel(res.Provenance),
                        "Done: " + outName + res.FileCount + " files, " + SetupFormat.Bytes(res.TotalBytes) +
                        " · " + OfflineBundleManifest.ProvenanceLabel(res.Provenance)),
                        DashboardPalette.Green);
                    openOutputButton.Visible = true;
                }
                else
                {
                    SetStatusText(UiLanguage.T("制作失败：", "Build failed: ") + res.Error, DashboardPalette.Red);
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    SetStatusText(UiLanguage.T("制作失败：", "Build failed: ") + ex.Message, DashboardPalette.Red);
                }
            }
            finally
            {
                if (reg != null) reg.Dispose();
                if (cts != null) { cts.Dispose(); cts = null; }
                building = false;
                if (!IsDisposed)
                {
                    buildButton.Enabled = !OfflineMode.IsEnabled;
                    archPicker.Enabled = true;
                    channelSelect.Enabled = true;
                    versionBox.Enabled = true;
                    fetchLatestButton.Enabled = !OfflineMode.IsEnabled;
                    outputBox.Enabled = true;
                    browseOutputButton.Enabled = true;
                    includeModelsSwitch.Enabled = availableModels.Count > 0;
                    modelList.Enabled = includeModelsSwitch.Checked && availableModels.Count > 0;
                    closeButton.Text = UiLanguage.T("关闭", "Close");
                }
            }
        }

        public void ApplyB3Theme()
        {
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            titleLabel.ForeColor = DashboardPalette.Ink;
            subtitleLabel.ForeColor = DashboardPalette.Muted;
            archLabel.ForeColor = DashboardPalette.Ink;
            channelLabel.ForeColor = DashboardPalette.Ink;
            versionLabel.ForeColor = DashboardPalette.Ink;
            outputLabel.ForeColor = DashboardPalette.Ink;
            includeModelsHeading.ForeColor = DashboardPalette.Ink;
            prereqLabel.ForeColor = DashboardPalette.Muted;
            archiveLabel.ForeColor = DashboardPalette.Ink;
            estimateLabel.ForeColor = DashboardPalette.Muted;
            modelList.BackColor = DashboardPalette.CardBack;
            modelList.ForeColor = DashboardPalette.Ink;
            ApplyWindowTheme(true);
            Invalidate(true);
        }

        private static CardPanel MakeCard(Control parent, int x, int y, int w, int h)
        {
            var card = new CardPanel();
            card.B3Style = true;
            card.Radius = 9;
            card.Location = new Point(x, y);
            card.Size = new Size(w, h);
            card.BackColor = Color.Transparent;
            parent.Controls.Add(card);
            return card;
        }

        private static Label AddLabel(Control parent, string text, int x, int y, int w, int h,
            float px, bool bold, Color color)
        {
            var lbl = new Label();
            lbl.AutoSize = false;
            lbl.Location = new Point(x, y);
            lbl.Size = new Size(w, h);
            lbl.Font = B3Fonts.TextPx(px, bold ? FontStyle.Bold : FontStyle.Regular);
            lbl.ForeColor = color;
            lbl.BackColor = Color.Transparent;
            lbl.TextAlign = ContentAlignment.MiddleLeft;
            lbl.UseMnemonic = false;
            lbl.Text = text;
            parent.Controls.Add(lbl);
            return lbl;
        }

        private static FlatButton MakeButton(string text, int x, int y, int w, int h, B3ButtonVariant variant)
        {
            var btn = new FlatButton();
            btn.Text = text;
            btn.Location = new Point(x, y);
            btn.Size = new Size(w, h);
            btn.B3Variant = variant;
            btn.BackColor = Color.Transparent;
            btn.Cursor = Cursors.Hand;
            return btn;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (building)
            {
                e.Cancel = true;
                if (cts != null) cts.Cancel();
                return;
            }
            if (activePopup != null && !activePopup.IsDisposed)
            {
                try { activePopup.Close(); } catch { }
            }
            if (statusToolTip != null)
            {
                try { statusToolTip.Dispose(); } catch { }
            }
            base.OnFormClosing(e);
        }
    }
}
