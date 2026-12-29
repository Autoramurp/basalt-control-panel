using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class OfflineBundleImportDialog : ScaledForm, IB3ThemedForm
    {
        private readonly Label titleLabel;
        private readonly Label subtitleLabel;
        private readonly CardPanel bundleCard;
        private readonly Label bundleLabel;
        private readonly SetupInput bundleBox;
        private readonly FlatButton browseZipButton;
        private readonly Label provenanceBadge;
        private readonly Label infoArchLabel;
        private readonly Label infoChannelLabel;
        private readonly Label infoDriverLabel;
        private readonly Label infoVcLabel;
        private readonly Label infoSpaceLabel;
        private readonly Label warningLabel;

        private readonly CardPanel targetCard;
        private readonly Label targetLabel;
        private readonly SetupInput targetBox;
        private readonly FlatButton browseTargetButton;
        private readonly Label modeLabel;
        private readonly B3SegmentedPicker modelModePicker;
        private readonly SetupInput existingModelsBox;
        private readonly FlatButton browseModelsButton;

        private readonly SetupProgressBar progressBar;
        private readonly Label progressLabel;
        private readonly FlatButton closeButton;
        private readonly FlatButton importButton;

        private OfflineBundlePreflight currentPreflight;
        private bool importing;
        private CancellationTokenSource cts;

        internal bool ImportSucceeded { get; private set; }
        internal string ImportedTargetDirectory { get; private set; }
        internal string ImportedModelsDirectory { get; private set; }

        protected override bool EnableDarkAmberGlow { get { return true; } }
        protected override Color WindowCaptionBackColor { get { return DashboardPalette.WorkspaceBack; } }
        protected override Color WindowCaptionTextColor { get { return DashboardPalette.Ink; } }
        protected override Color WindowCaptionBorderColor { get { return DashboardPalette.Line; } }

        internal OfflineBundleImportDialog(string initialBundleDir, string initialTargetDir)
        {
            Text = UiLanguage.T("导入离线部署包", "Import offline bundle");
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
            AllowDrop = true;
            DragEnter += delegate(object sender, DragEventArgs e)
            {
                if (!importing && !ImportSucceeded && e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    e.Effect = DragDropEffects.Copy;
                }
            };
            DragDrop += delegate(object sender, DragEventArgs e)
            {
                if (importing || ImportSucceeded || e.Data == null) return;
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null && paths.Length > 0 && !string.IsNullOrWhiteSpace(paths[0]))
                {
                    bundleBox.Text = paths[0];
                    RunPreflight();
                }
            };
            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            titleLabel = AddLabel(this, Text, 20, 14, 460, 28, 17f, true, DashboardPalette.Ink);
            subtitleLabel = AddLabel(this,
                UiLanguage.T("全程零外网请求：先校验完整性与来源签名，再安装并在最终路径重建环境。",
                    "Runs completely offline with zero outbound requests; verifies integrity & provenance before installing."),
                20, 42, 660, 20, 11.2f, false, DashboardPalette.Muted);

            // Bundle & preflight card
            bundleCard = MakeCard(this, 20, 68, 660, 210);
            bundleLabel = AddLabel(bundleCard, UiLanguage.T("离线部署包", "Offline bundle"), 16, 12, 110, 28, 12f, false, DashboardPalette.Ink);
            bundleBox = new SetupInput();
            bundleBox.Location = new Point(132, 12);
            bundleBox.Size = new Size(400, 28);
            bundleBox.Font = B3Fonts.TextPx(12f, FontStyle.Regular);
            bundleBox.Text = initialBundleDir ?? "";
            bundleBox.Leave += delegate { RunPreflight(); };
            bundleCard.Controls.Add(bundleBox);

            browseZipButton = MakeButton(UiLanguage.T("选择压缩包…", "Select ZIP…"), 540, 12, 104, 28, B3ButtonVariant.Secondary);
            browseZipButton.Click += delegate
            {
                using (var ofd = new OpenFileDialog())
                {
                    ofd.Title = UiLanguage.T("选择离线部署压缩包 (.zip)", "Choose offline bundle ZIP");
                    ofd.Filter = UiLanguage.T("离线部署包 (*.zip)|*.zip|所有文件 (*.*)|*.*", "Offline bundle (*.zip)|*.zip|All files (*.*)|*.*");
                    ofd.CheckFileExists = true;
                    string cur = bundleBox.Text.Trim();
                    try
                    {
                        if (File.Exists(cur)) ofd.InitialDirectory = Path.GetDirectoryName(cur);
                        else if (Directory.Exists(cur)) ofd.InitialDirectory = cur;
                    }
                    catch { }
                    if (ofd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(ofd.FileName))
                    {
                        bundleBox.Text = ofd.FileName;
                        RunPreflight();
                    }
                }
            };
            bundleCard.Controls.Add(browseZipButton);

            provenanceBadge = AddLabel(bundleCard,
                UiLanguage.T("来源：待检测", "Provenance: Pending"),
                16, 48, 628, 22, 11.8f, true, DashboardPalette.Muted);
            infoArchLabel = AddLabel(bundleCard, UiLanguage.T("架构：—", "Architecture: —"), 16, 76, 308, 20, 11.2f, false, DashboardPalette.Ink);
            infoChannelLabel = AddLabel(bundleCard, UiLanguage.T("引擎：—", "Engine: —"), 334, 76, 310, 20, 11.2f, false, DashboardPalette.Ink);
            infoDriverLabel = AddLabel(bundleCard, UiLanguage.T("驱动：—", "Driver: —"), 16, 100, 308, 20, 11.2f, false, DashboardPalette.Ink);
            infoVcLabel = AddLabel(bundleCard, UiLanguage.T("VC++ 运行库：—", "VC++ runtime: —"), 334, 100, 310, 20, 11.2f, false, DashboardPalette.Ink);
            infoSpaceLabel = AddLabel(bundleCard, UiLanguage.T("磁盘空间 / 模式：—", "Disk / mode: —"), 16, 124, 628, 20, 11.2f, false, DashboardPalette.Ink);
            warningLabel = AddLabel(bundleCard, "", 16, 148, 628, 52, 10.8f, false, DashboardPalette.Warning);
            warningLabel.TextAlign = ContentAlignment.TopLeft;

            // Target & model attach card
            targetCard = MakeCard(this, 20, 288, 660, 142);
            targetLabel = AddLabel(targetCard, UiLanguage.T("安装目录", "Target folder"), 16, 12, 110, 28, 12f, false, DashboardPalette.Ink);
            targetBox = new SetupInput();
            targetBox.Location = new Point(132, 12);
            targetBox.Size = new Size(400, 28);
            targetBox.Font = B3Fonts.TextPx(12f, FontStyle.Regular);
            targetBox.Text = string.IsNullOrWhiteSpace(initialTargetDir) ? DefaultTargetDir() : initialTargetDir;
            targetBox.Leave += delegate { RunPreflight(); };
            targetCard.Controls.Add(targetBox);

            browseTargetButton = MakeButton(UiLanguage.T("选择目录…", "Browse…"), 540, 12, 104, 28, B3ButtonVariant.Secondary);
            browseTargetButton.Click += delegate
            {
                string picked = FolderPicker.PickFolder(this,
                    UiLanguage.T("选择 Basalt 运行安装目录", "Choose Basalt install directory"),
                    targetBox.Text.Trim());
                if (!string.IsNullOrWhiteSpace(picked))
                {
                    targetBox.Text = picked;
                    RunPreflight();
                }
            };
            targetCard.Controls.Add(browseTargetButton);

            modeLabel = AddLabel(targetCard, UiLanguage.T("模型来源", "Models"), 16, 52, 110, 28, 12f, false, DashboardPalette.Ink);
            modelModePicker = new B3SegmentedPicker(
                UiLanguage.T("暂不配置", "None"),
                UiLanguage.T("使用已有目录", "Existing folder"),
                UiLanguage.T("复制随包模型", "Copy bundled"));
            modelModePicker.Location = new Point(132, 52);
            modelModePicker.Size = new Size(340, 28);
            modelModePicker.SetSelected(0, false);
            modelModePicker.SelectedIndexChanged += delegate { UpdateModelModeControls(); };
            targetCard.Controls.Add(modelModePicker);

            existingModelsBox = new SetupInput();
            existingModelsBox.Location = new Point(132, 92);
            existingModelsBox.Size = new Size(400, 28);
            existingModelsBox.Font = B3Fonts.TextPx(12f, FontStyle.Regular);
            existingModelsBox.Enabled = false;
            targetCard.Controls.Add(existingModelsBox);

            browseModelsButton = MakeButton(UiLanguage.T("选择目录…", "Browse…"), 540, 92, 104, 28, B3ButtonVariant.Secondary);
            browseModelsButton.Enabled = false;
            browseModelsButton.Click += delegate
            {
                string picked = FolderPicker.PickFolder(this,
                    UiLanguage.T("选择已有 .basalt 模型目录", "Choose existing .basalt models folder"),
                    existingModelsBox.Text.Trim());
                if (!string.IsNullOrWhiteSpace(picked)) existingModelsBox.Text = picked;
            };
            targetCard.Controls.Add(browseModelsButton);

            // Progress & actions
            progressBar = new SetupProgressBar();
            progressBar.Location = new Point(20, 442);
            progressBar.Size = new Size(660, 6);
            progressBar.Visible = false;
            Controls.Add(progressBar);

            progressLabel = AddLabel(this, "", 20, 452, 660, 20, 11f, false, DashboardPalette.Muted);
            progressLabel.AutoEllipsis = true;

            closeButton = MakeButton(UiLanguage.T("关闭", "Close"), 476, 478, 86, 30, B3ButtonVariant.Secondary);
            closeButton.Click += delegate
            {
                if (importing && cts != null)
                {
                    cts.Cancel();
                    progressLabel.Text = UiLanguage.T("正在取消并回滚…", "Cancelling and rolling back…");
                    return;
                }
                if (ImportSucceeded) DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(closeButton);

            importButton = MakeButton(UiLanguage.T("开始导入", "Start import"), 572, 478, 108, 30, B3ButtonVariant.Primary);
            importButton.Enabled = false;
            importButton.Click += async delegate
            {
                if (ImportSucceeded)
                {
                    DialogResult = DialogResult.OK;
                    Close();
                    return;
                }
                await StartImportAsync();
            };
            Controls.Add(importButton);

            ApplyB3Theme();
            if (!string.IsNullOrWhiteSpace(bundleBox.Text))
            {
                RunPreflight();
            }
        }

        private static string DefaultTargetDir()
        {
            try
            {
                var d = new DriveInfo("D");
                if (d.IsReady && d.DriveType == DriveType.Fixed) return @"D:\Basalt";
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Basalt");
        }

        private void UpdateModelModeControls()
        {
            bool useExisting = modelModePicker.SelectedIndex == 1;
            existingModelsBox.Enabled = useExisting && !importing;
            browseModelsButton.Enabled = useExisting && !importing;
        }

        internal void RunPreflight()
        {
            string bundleDir = bundleBox.Text.Trim();
            string targetDir = targetBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(bundleDir))
            {
                currentPreflight = null;
                importButton.Enabled = false;
                return;
            }
            OfflineBundlePreflight pf = OfflineBundleImporter.InspectBundle(bundleDir, targetDir);
            currentPreflight = pf;

            if (!pf.Valid)
            {
                provenanceBadge.ForeColor = DashboardPalette.Red;
                provenanceBadge.Text = UiLanguage.T("预检未通过", "Preflight failed");
                infoArchLabel.Text = UiLanguage.T("架构：—", "Architecture: —");
                infoChannelLabel.Text = UiLanguage.T("引擎：—", "Engine: —");
                infoDriverLabel.Text = UiLanguage.T("驱动：—", "Driver: —");
                infoVcLabel.Text = UiLanguage.T("VC++ 运行库：—", "VC++ runtime: —");
                infoSpaceLabel.Text = UiLanguage.T("磁盘空间 / 模式：—", "Disk / mode: —");
                warningLabel.ForeColor = DashboardPalette.Red;
                warningLabel.Text = pf.Error;
                importButton.Enabled = false;
                return;
            }

            provenanceBadge.ForeColor = pf.Provenance == OfflineBundleProvenance.OfficialSigned
                ? DashboardPalette.Green : DashboardPalette.Warning;
            provenanceBadge.Text = UiLanguage.T("来源：", "Provenance: ") + pf.ProvenanceSummary;
            infoArchLabel.Text = UiLanguage.T("架构：", "Architecture: ") +
                WindowsArchitecture.Label(pf.Manifest.ParseArchitecture()) +
                UiLanguage.T("（匹配）", " (matched)");
            infoChannelLabel.Text = UiLanguage.T("引擎：", "Engine: ") +
                pf.Manifest.EngineChannel + " " + pf.Manifest.EngineTag;
            infoDriverLabel.Text = UiLanguage.T("驱动：", "Driver: ") + pf.DriverSummary;
            infoVcLabel.Text = UiLanguage.T("VC++ 运行库：", "VC++ runtime: ") +
                (pf.VcRuntimeInstalled
                    ? UiLanguage.T("已就绪", "Ready")
                    : UiLanguage.T("缺失（将尝试随包安装）", "Missing (bundled copy ready)"));
            infoSpaceLabel.Text = UiLanguage.T("模式：", "Mode: ") +
                (pf.IsUpgrade
                    ? UiLanguage.T("并行离线升级（保留模型与配置）", "Side-by-side upgrade (keeps models & configs)")
                    : UiLanguage.T("全新离线安装", "Fresh offline install")) +
                "  ·  " + UiLanguage.T("可用 ", "Free ") + SetupFormat.Bytes(pf.AvailableBytes) +
                " / " + UiLanguage.T("需约 ", "Need ~") + SetupFormat.Bytes(pf.RequiredBytes);

            var extraWarnings = new System.Collections.Generic.List<string>();
            for (int i = 0; i < pf.Warnings.Count; i++)
            {
                string w = pf.Warnings[i];
                if (!string.IsNullOrWhiteSpace(w) &&
                    !string.Equals(w.Trim(), (pf.ProvenanceSummary ?? "").Trim(), StringComparison.Ordinal))
                {
                    extraWarnings.Add(w);
                }
            }
            if (extraWarnings.Count > 0)
            {
                warningLabel.ForeColor = DashboardPalette.Warning;
                warningLabel.Text = string.Join(Environment.NewLine, extraWarnings.ToArray());
            }
            else if (pf.Provenance == OfflineBundleProvenance.OfficialSigned)
            {
                warningLabel.ForeColor = DashboardPalette.Green;
                warningLabel.Text = UiLanguage.T(
                    "预检通过：架构、官方签名与空间均满足要求，可以开始离线导入。",
                    "Preflight passed: ready for offline import.");
            }
            else
            {
                warningLabel.ForeColor = DashboardPalette.Muted;
                warningLabel.Text = UiLanguage.T(
                    "预检通过：请确认该离线包来源可信，然后点击「开始导入」。",
                    "Preflight passed: confirm you trust this bundle source, then click Start import.");
            }
            if (pf.BundledModels.Count > 0)
            {
                modelModePicker.SetSelected(2, false);
            }
            importButton.Enabled = !importing;
            UpdateModelModeControls();
        }

        private async Task StartImportAsync()
        {
            if (importing) return;
            RunPreflight();
            if (currentPreflight == null || !currentPreflight.Valid) return;
            if (!string.IsNullOrEmpty(currentPreflight.GpuWarning) &&
                UiPrompt.Show(this, currentPreflight.GpuWarning + UiLanguage.T(
                    "。\n安装后可能无法启动模型。仍继续导入吗？",
                    ".\nThe model may not start. Continue importing?"),
                    UiLanguage.T("请确认显卡兼容性", "Check GPU compatibility"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            var mode = modelModePicker.SelectedIndex == 1
                ? OfflineModelAttachMode.UseExistingDirectory
                : (modelModePicker.SelectedIndex == 2
                    ? OfflineModelAttachMode.CopyBundledModels
                    : OfflineModelAttachMode.None);
            if (mode == OfflineModelAttachMode.UseExistingDirectory &&
                string.IsNullOrWhiteSpace(existingModelsBox.Text.Trim()))
            {
                progressLabel.ForeColor = DashboardPalette.Red;
                progressLabel.Text = UiLanguage.T("请选择已有的模型目录。", "Choose an existing models folder.");
                return;
            }

            var options = new OfflineBundleImportOptions
            {
                BundleDirectory = bundleBox.Text.Trim(),
                TargetDirectory = targetBox.Text.Trim(),
                ModelMode = mode,
                ExistingModelsDirectory = existingModelsBox.Text.Trim(),
                OverwriteExistingModels = false,
                PersistOfflineMode = false
            };

            importing = true;
            importButton.Enabled = false;
            bundleBox.Enabled = false;
            browseZipButton.Enabled = false;
            targetBox.Enabled = false;
            browseTargetButton.Enabled = false;
            modelModePicker.Enabled = false;
            existingModelsBox.Enabled = false;
            browseModelsButton.Enabled = false;
            closeButton.Text = UiLanguage.T("取消", "Cancel");
            progressBar.Visible = true;
            progressBar.ShowProgress(2);
            cts = new CancellationTokenSource();

            try
            {
                CancellationToken token = cts.Token;
                OfflineBundleImportResult res = await Task.Run(delegate
                {
                    return OfflineBundleImporter.Import(options, delegate(OfflineBundleImportProgress p)
                    {
                        if (IsDisposed) return;
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                if (IsDisposed) return;
                                progressBar.ShowProgress(p.Percent);
                                progressLabel.ForeColor = DashboardPalette.Muted;
                                progressLabel.Text = "[" + p.Step + "/" + p.TotalSteps + "] " + p.Message +
                                    (string.IsNullOrWhiteSpace(p.Detail) ? "" : " · " + p.Detail);
                            }));
                        }
                        catch { }
                    }, token);
                });
                if (IsDisposed) return;

                if (res.Success)
                {
                    ImportSucceeded = true;
                    ImportedTargetDirectory = res.TargetDirectory;
                    ImportedModelsDirectory = res.ModelsDirectory;
                    progressBar.ShowProgress(100);
                    progressLabel.ForeColor = DashboardPalette.Green;
                    progressLabel.Text = UiLanguage.T(
                        "离线部署成功！已完成环境重建与深度自检。",
                        "Offline deployment complete! Environment rebuilt and verified.");
                }
                else
                {
                    progressLabel.ForeColor = DashboardPalette.Red;
                    progressLabel.Text = UiLanguage.T("导入失败：", "Import failed: ") + res.Error +
                        (res.RolledBack ? UiLanguage.T("（已回滚）", " (rolled back)") : "");
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    progressLabel.ForeColor = DashboardPalette.Red;
                    progressLabel.Text = UiLanguage.T("导入失败：", "Import failed: ") + ex.Message;
                }
            }
            finally
            {
                if (cts != null) { cts.Dispose(); cts = null; }
                importing = false;
                if (!IsDisposed)
                {
                    if (ImportSucceeded)
                    {
                        closeButton.Visible = false;
                        importButton.Text = UiLanguage.T("完成配置", "Finish setup");
                        importButton.Enabled = true;
                        AcceptButton = importButton;
                        importButton.Focus();
                    }
                    else
                    {
                        bundleBox.Enabled = true;
                        browseZipButton.Enabled = true;
                        targetBox.Enabled = true;
                        browseTargetButton.Enabled = true;
                        modelModePicker.Enabled = true;
                        importButton.Enabled = currentPreflight != null && currentPreflight.Valid;
                        closeButton.Text = UiLanguage.T("关闭", "Close");
                        UpdateModelModeControls();
                    }
                }
            }
        }

        public void ApplyB3Theme()
        {
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            titleLabel.ForeColor = DashboardPalette.Ink;
            subtitleLabel.ForeColor = DashboardPalette.Muted;
            bundleLabel.ForeColor = DashboardPalette.Ink;
            infoArchLabel.ForeColor = DashboardPalette.Ink;
            infoChannelLabel.ForeColor = DashboardPalette.Ink;
            infoDriverLabel.ForeColor = DashboardPalette.Ink;
            infoVcLabel.ForeColor = DashboardPalette.Ink;
            infoSpaceLabel.ForeColor = DashboardPalette.Ink;
            targetLabel.ForeColor = DashboardPalette.Ink;
            modeLabel.ForeColor = DashboardPalette.Ink;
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
            if (importing)
            {
                e.Cancel = true;
                if (cts != null) cts.Cancel();
                return;
            }
            if (ImportSucceeded)
            {
                DialogResult = DialogResult.OK;
            }
            base.OnFormClosing(e);
        }
    }
}
