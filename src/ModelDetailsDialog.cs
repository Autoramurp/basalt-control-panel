using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Detailed view of a model family/package: source & license, architecture
    /// & capabilities, hardware fit assessment, quantization comparison,
    /// verified sourced benchmark references, changelog, and local rollback.
    /// </summary>
    internal sealed class ModelDetailsDialog : ScaledForm
    {
        private readonly ModelFamilyGroup group;
        private readonly string modelsFolder;
        private readonly IList<string> modelFolders;
        private readonly string engineRoot;
        private readonly ModelFitHardwareContext fitContext;
        private readonly Action<ModelCatalogEntry> onChanged;

        private readonly Panel contentHost;
        private readonly Panel scrollSurface;
        private readonly DarkScrollBar scrollBar;
        private readonly Label headerTitle;
        private readonly Label headerBadge;
        private readonly FlatButton variantPickerButton;
        private readonly FlatButton closeButton;
        private OptionPopup activePopup;
        private int scrollOffset;
        private int contentHeight;

        internal ModelCatalogEntry SelectedEntry
        {
            get { return group != null ? group.SelectedEntry : null; }
        }

        internal ModelDetailsDialog(
            ModelFamilyGroup group,
            string modelsFolder,
            string engineRoot,
            ModelFitHardwareContext fitContext,
            Action<ModelCatalogEntry> onChanged,
            IList<string> modelFolders = null)
        {
            this.group = group;
            this.modelsFolder = modelsFolder;
            this.engineRoot = engineRoot;
            this.modelFolders = modelFolders ?? (string.IsNullOrWhiteSpace(modelsFolder)
                ? null : new[] { modelsFolder });
            this.fitContext = fitContext ?? ModelFitHardwareContext.CaptureLive(engineRoot, modelsFolder);
            this.onChanged = onChanged;

            Text = UiLanguage.T("模型详情", "Model details");
            ClientSize = new Size(640, 520);
            MinimumSize = new Size(520, 380);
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

            headerTitle = new Label();
            headerTitle.AutoSize = false;
            headerTitle.AutoEllipsis = true;
            headerTitle.Font = new Font("Microsoft YaHei UI", 12.0F, FontStyle.Bold, GraphicsUnit.Point);
            headerTitle.ForeColor = DashboardPalette.Ink;
            headerTitle.BackColor = Color.Transparent;
            Controls.Add(headerTitle);

            headerBadge = new Label();
            headerBadge.AutoSize = false;
            headerBadge.TextAlign = ContentAlignment.MiddleRight;
            headerBadge.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Bold, GraphicsUnit.Point);
            headerBadge.BackColor = Color.Transparent;
            Controls.Add(headerBadge);

            variantPickerButton = new FlatButton();
            variantPickerButton.B3Variant = B3ButtonVariant.Secondary;
            variantPickerButton.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
            variantPickerButton.Cursor = Cursors.Hand;
            variantPickerButton.Visible = group != null && group.HasMultipleVariants;
            variantPickerButton.Click += delegate { OpenVariantPicker(); };
            Controls.Add(variantPickerButton);

            contentHost = new Panel();
            contentHost.BackColor = Color.Transparent;
            contentHost.AutoScroll = false;
            contentHost.MouseWheel += HandleWheel;
            Controls.Add(contentHost);

            scrollSurface = new Panel();
            scrollSurface.BackColor = Color.Transparent;
            scrollSurface.MouseWheel += HandleWheel;
            contentHost.Controls.Add(scrollSurface);

            scrollBar = new DarkScrollBar();
            scrollBar.BackColor = Color.Transparent;
            scrollBar.ValueChanged += delegate { ApplyScroll(scrollBar.Value); };
            Controls.Add(scrollBar);

            closeButton = new FlatButton();
            closeButton.Text = UiLanguage.T("关闭", "Close");
            closeButton.B3Variant = B3ButtonVariant.Secondary;
            closeButton.Click += delegate { Close(); };
            Controls.Add(closeButton);
            CancelButton = closeButton;

            LayoutShell();
            RebuildSections();
        }

        private bool IsInstalledAnywhere(ModelCatalogEntry entry)
        {
            return ModelCatalogGrouping.IsInstalledAnywhere(entry, modelFolders);
        }

        internal static void ShowDetails(
            IWin32Window owner,
            ModelFamilyGroup group,
            string modelsFolder,
            string engineRoot,
            ModelFitHardwareContext fitContext,
            Action<ModelCatalogEntry> onChanged,
            IList<string> modelFolders = null)
        {
            if (group == null || group.SelectedEntry == null) return;
            using (var dialog = new ModelDetailsDialog(group, modelsFolder, engineRoot, fitContext, onChanged, modelFolders))
            {
                dialog.ShowDialog(UiPrompt.TopOwner(owner));
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            LayoutShell();
            RebuildSections();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (contentHost == null) return;
            LayoutShell();
            RebuildSections();
        }

        private int S(float logical)
        {
            return (int)Math.Round(logical * Math.Max(0.5f, UiScale.For(this)));
        }

        private void LayoutShell()
        {
            int W = ClientSize.Width;
            int H = ClientSize.Height;
            int pad = S(18);
            int contentW = Math.Max(S(240), W - pad * 2);

            bool hasPicker = group != null && group.HasMultipleVariants;
            variantPickerButton.Visible = hasPicker;
            int badgeW = S(110);
            headerTitle.SetBounds(pad, S(14), contentW - badgeW - S(8), S(26));
            headerBadge.SetBounds(pad + contentW - badgeW, S(16), badgeW, S(22));
            int topY = S(44);
            if (hasPicker)
            {
                variantPickerButton.SetBounds(pad, topY, Math.Min(S(280), contentW), S(26));
                topY += S(34);
            }

            int btnW = S(92);
            int btnH = S(30);
            int btnY = H - pad - btnH;
            int hostH = Math.Max(S(120), btnY - topY - S(12));
            contentHost.SetBounds(pad, topY, contentW - S(14), hostH);
            scrollBar.SetBounds(contentHost.Right + S(4), topY, S(10), hostH);
            closeButton.SetBounds(pad + contentW - btnW, btnY, btnW, btnH);
        }

        private void OpenVariantPicker()
        {
            if (group == null || !group.HasMultipleVariants) return;
            var variants = group.Variants;
            var labels = new string[variants.Count];
            var details = new string[variants.Count];
            for (int i = 0; i < variants.Count; i++)
            {
                ModelCatalogEntry v = variants[i];
                bool installed = IsInstalledAnywhere(v);
                labels[i] = v.EffectiveVariantLabel + " · " + v.SizeText +
                    (installed ? UiLanguage.T(" · 已安装", " · Installed") : "");
                ModelFitAssessment fit = ModelFitAdvisor.Evaluate(v, fitContext);
                details[i] = fit.BadgeText + " · " + fit.ReasonText;
            }
            activePopup = OptionPopup.ShowToggle(variantPickerButton, labels, details, group.SelectedIndex, delegate(int idx)
            {
                if (idx < 0 || idx >= variants.Count) return;
                group.SelectedIndex = idx;
                RebuildSections();
                if (onChanged != null) onChanged(group.SelectedEntry);
            }, this);
            if (activePopup != null)
            {
                OptionPopup opened = activePopup;
                opened.FormClosed += delegate { if (activePopup == opened) activePopup = null; };
            }
        }

        private void RebuildSections()
        {
            ModelCatalogEntry entry = SelectedEntry;
            if (entry == null) return;

            ModelFitAssessment fit = ModelFitAdvisor.Evaluate(entry, fitContext);
            headerTitle.Text = group.HasMultipleVariants ? group.DisplayName : entry.DisplayName;
            headerBadge.Text = fit.BadgeText;
            headerBadge.ForeColor = UiTheme.Ink(fit.StatusColor);
            if (group != null && group.HasMultipleVariants)
            {
                variantPickerButton.Visible = true;
                variantPickerButton.Text = UiLanguage.T("量化版本：", "Quant: ") +
                    entry.EffectiveVariantLabel + "  ▾";
            }

            scrollSurface.SuspendLayout();
            try
            {
                while (scrollSurface.Controls.Count > 0)
                {
                    Control c = scrollSurface.Controls[0];
                    scrollSurface.Controls.RemoveAt(0);
                    c.Dispose();
                }

                int width = Math.Max(S(240), contentHost.ClientSize.Width - S(4));
                int y = 0;
                int gap = S(10);

                // 1. Source & License
                var sourceRows = new List<KeyValuePair<string, string>>
                {
                    Row(UiLanguage.T("渠道", "Channel"),
                        entry.IsCommunity ? UiLanguage.T("社区（非官方）", "Community (unofficial)")
                            : UiLanguage.T("官方 Basalt", "Official Basalt")),
                    Row(UiLanguage.T("基础模型", "Base model"), OrPending(entry.BaseModel)),
                    Row(UiLanguage.T("衍生/微调", "Variant / fine-tune"),
                        string.IsNullOrWhiteSpace(entry.FineTuneSource)
                            ? UiLanguage.T("官方直转 / 无微调", "Direct / base weights")
                            : entry.FineTuneSource),
                    Row(UiLanguage.T("发布者", "Publisher"), OrPending(entry.Publisher)),
                    Row(UiLanguage.T("仓库", "Repository"), OrPending(entry.Repository)),
                    Row(UiLanguage.T("固定提交", "Pinned revision"),
                        !string.IsNullOrEmpty(entry.Revision) && entry.Revision.Length >= 12
                            ? entry.Revision.Substring(0, 12) : PendingText()),
                    Row(UiLanguage.T("文件校验", "SHA-256"),
                        !string.IsNullOrEmpty(entry.Digest) && entry.Digest.Length >= 16
                            ? entry.Digest.Substring(0, 16) + "…" : PendingText()),
                    Row(UiLanguage.T("许可", "License"), OrPending(entry.LicenseName)),
                    Row(UiLanguage.T("审核日期", "Audit date"), OrPending(entry.AuditDate))
                };
                y = AddInfoCard(UiLanguage.T("权重来源与许可", "Source & license"),
                    sourceRows, width, y,
                    entry.LicenseUrl, UiLanguage.T("查看许可条款 ↗", "View license ↗"),
                    entry.SourceUrl, UiLanguage.T("打开仓库 ↗", "Open repository ↗")) + gap;

                // 2. Architecture & Capabilities
                var caps = new List<string>();
                if (entry.HasVision) caps.Add(UiLanguage.T("视觉", "Vision"));
                if (entry.HasDflash2) caps.Add("DFlash2");
                if (entry.HasMtp) caps.Add("MTP");
                if (entry.HasExperts) caps.Add(UiLanguage.T("专家卸载", "Expert offload"));
                string capText = caps.Count > 0 ? string.Join(" · ", caps.ToArray()) : PendingText();

                var archRows = new List<KeyValuePair<string, string>>
                {
                    Row(UiLanguage.T("容器格式", "Container"), "BASALTMF v" + Math.Max(2, entry.ContainerVersion) +
                        (entry.FileCount > 1 ? UiLanguage.T("（" + entry.FileCount + " 分片）", " (" + entry.FileCount + " parts)") : "")),
                    Row(UiLanguage.T("架构", "Architecture"), OrPending(entry.Architecture)),
                    Row(UiLanguage.T("量化", "Quantization"), OrPending(entry.Quantization)),
                    Row(UiLanguage.T("上下文上限", "Context limit"),
                        entry.ContextLimit > 0 ? ModelCatalog.FormatContext(entry.ContextLimit) : PendingText()),
                    Row(UiLanguage.T("包大小 / 专家", "Size / Experts"),
                        entry.SizeText + (entry.ExpertBytes > 0
                            ? " / " + ModelCatalog.FormatSize(entry.ExpertBytes)
                            : "")),
                    Row(UiLanguage.T("能力", "Capabilities"), capText),
                    Row(UiLanguage.T("最低引擎", "Min engine"),
                        !string.IsNullOrWhiteSpace(entry.MinEngineVersion) ? "v" + entry.MinEngineVersion + "+" : PendingText()),
                    Row(UiLanguage.T("支持渠道", "Channels"),
                        entry.SupportedChannels != null && entry.SupportedChannels.Length > 0
                            ? ModelCatalog.FormatChannels(entry.SupportedChannels) : PendingText()),
                    Row(UiLanguage.T("证据级别", "Evidence"), EvidenceLabel(entry.EvidenceLevel))
                };
                if (!string.IsNullOrWhiteSpace(entry.EvidenceNote))
                    archRows.Add(Row(UiLanguage.T("说明", "Notes"), entry.EvidenceNote));
                y = AddInfoCard(UiLanguage.T("架构与能力", "Architecture & capabilities"),
                    archRows, width, y, null, null, null, null) + gap;

                // 3. Engine & Hardware Fit
                var fitRows = new List<KeyValuePair<string, string>>
                {
                    Row(UiLanguage.T("综合判定", "Assessment"), fit.BadgeText + " · " + fit.ReasonText),
                    Row(UiLanguage.T("当前引擎", "Engine"), fitContext.EngineSummaryText()),
                    Row(UiLanguage.T("引擎兼容", "Engine fit"),
                        string.IsNullOrWhiteSpace(fit.EngineAssessmentText)
                            ? PendingText() : fit.EngineAssessmentText),
                    Row(UiLanguage.T("检测硬件", "Hardware"), fitContext.HardwareSummaryText(entry.ToSyntheticModelInfo()))
                };
                if (fit.EngineUnverified && !string.IsNullOrWhiteSpace(fit.HardwareAssessmentText))
                    fitRows.Add(Row(UiLanguage.T("硬件预估", "Hardware estimate"), fit.HardwareAssessmentText));
                string localInstalledFolder = ModelCatalogGrouping.FindInstalledFolder(entry, modelFolders);
                if (!string.IsNullOrWhiteSpace(localInstalledFolder))
                    fitRows.Add(Row(UiLanguage.T("本地文件", "Local file"),
                        entry.FullPath(localInstalledFolder)));
                if (!string.IsNullOrWhiteSpace(fit.RecommendedKv))
                    fitRows.Add(Row(UiLanguage.T("建议 KV", "Suggested KV"), fit.RecommendedKv.ToUpperInvariant()));
                if (!string.IsNullOrWhiteSpace(fit.SuggestedContextText))
                    fitRows.Add(Row(UiLanguage.T("建议上下文", "Suggested context"), fit.SuggestedContextText));
                fitRows.Add(Row(UiLanguage.T("磁盘空间", "Disk space"),
                    fit.DiskInsufficient ? fit.DiskWarningText
                        : (fitContext.FreeDiskBytes >= 0
                            ? UiLanguage.T("可用 " + ModelCatalog.FormatSize(fitContext.FreeDiskBytes),
                                ModelCatalog.FormatSize(fitContext.FreeDiskBytes) + " free")
                            : PendingText())));
                y = AddInfoCard(UiLanguage.T("引擎与硬件适配", "Engine & hardware fit"),
                    fitRows, width, y, null, null, null, null) + gap;

                // 4. Quantization Comparison (multi-variant families only)
                if (group.HasMultipleVariants)
                {
                    var qRows = new List<KeyValuePair<string, string>>();
                    for (int i = 0; i < group.Variants.Count; i++)
                    {
                        ModelCatalogEntry v = group.Variants[i];
                        ModelFitAssessment vf = ModelFitAdvisor.Evaluate(v, fitContext);
                        bool inst = IsInstalledAnywhere(v);
                        string val = v.SizeText +
                            (v.ExpertBytes > 0 ? UiLanguage.T(" · 专家 " + ModelCatalog.FormatSize(v.ExpertBytes), " · exp " + ModelCatalog.FormatSize(v.ExpertBytes)) : "") +
                            " · " + vf.BadgeText +
                            (inst ? UiLanguage.T(" · 已安装", " · Installed") : "");
                        qRows.Add(Row(v.EffectiveVariantLabel, val));
                    }
                    y = AddInfoCard(UiLanguage.T("量化版本对比", "Quantization comparison"),
                        qRows, width, y, null, null, null, null) + gap;
                }

                // 5. Sourced Performance References (zero fabricated numbers)
                var benchRows = new List<KeyValuePair<string, string>>();
                if (entry.Benchmarks != null && entry.Benchmarks.Length > 0)
                {
                    for (int i = 0; i < entry.Benchmarks.Length; i++)
                    {
                        ModelBenchmarkReference b = entry.Benchmarks[i];
                        if (b == null) continue;
                        string key = b.Workload + " (" + b.Kv + ")";
                        string val = string.Format(CultureInfo.InvariantCulture,
                            "{0} / {1} · {2} · 预填充 {3:0.0} / 解码 {4:0.0} tok/s · 上下文 {5} · 摘要 {6} · 来源：{7}",
                            b.Gpu, b.Ram, b.EngineVersion, b.PrefillTokS, b.DecodeTokS,
                            b.ContextTokens > 0 ? ModelCatalog.FormatContext(b.ContextTokens) : "—",
                            string.IsNullOrWhiteSpace(b.WeightDigest) ? "—" : b.WeightDigest,
                            string.IsNullOrWhiteSpace(b.SourceLabel) ? "—" : b.SourceLabel);
                        benchRows.Add(Row(key, val));
                    }
                }
                else
                {
                    benchRows.Add(Row(UiLanguage.T("状态", "Status"),
                        UiLanguage.T("暂无已核实的性能参考数据（不跨硬件估算或虚构）。",
                            "No verified benchmark reference yet.")));
                }
                y = AddInfoCard(UiLanguage.T("性能参考", "Benchmark references"),
                    benchRows, width, y, null, null, null, null) + gap;

                // 6. Changelog & Verified Local Rollback
                var backups = !string.IsNullOrWhiteSpace(modelsFolder)
                    ? ModelDownload.FindVerifiedBackups(entry, modelsFolder)
                    : new List<ModelBackupRecord>();
                var changeRows = new List<KeyValuePair<string, string>>();
                if (entry.Deprecated)
                {
                    changeRows.Add(Row(UiLanguage.T("状态", "Status"),
                        UiLanguage.T("已弃用，建议改用：" + OrPending(entry.SupersededBy),
                            "Deprecated; successor: " + OrPending(entry.SupersededBy))));
                }
                changeRows.Add(Row(UiLanguage.T("变更说明", "Changelog"),
                    string.IsNullOrWhiteSpace(entry.Changelog)
                        ? UiLanguage.T("以仓库提交记录为准。", "See repository commit history.")
                        : entry.Changelog));
                if (entry.RemoteCandidateAvailable)
                {
                    changeRows.Add(Row(UiLanguage.T("上游新变化", "Upstream update"),
                        UiLanguage.T(
                            "检测到未审核的远端权重变化（" + OrPending(entry.RemoteCandidateUpdatedAt) + "），当前下载仍锁定已审核版本。",
                            "Unaudited upstream file change (" + OrPending(entry.RemoteCandidateUpdatedAt) + "); download stays pinned.")));
                }
                if (backups.Count > 0)
                {
                    ModelBackupRecord latest = backups[0];
                    changeRows.Add(Row(UiLanguage.T("本地旧备份", "Verified backup"),
                        ModelCatalog.FormatSize(latest.TotalBytes) + " · " +
                        latest.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));
                }
                y = AddRollbackCard(UiLanguage.T("版本变更与本地回退", "Changelog & rollback"),
                    changeRows, width, y, entry, backups) + gap;

                contentHeight = Math.Max(y, contentHost.ClientSize.Height);
                scrollSurface.Size = new Size(width, contentHeight);
                scrollOffset = 0;
                scrollBar.Configure(Math.Max(0, contentHeight - contentHost.ClientSize.Height),
                    contentHost.ClientSize.Height, 0);
                ApplyScroll(0);
            }
            finally
            {
                scrollSurface.ResumeLayout(true);
            }
        }

        private int AddInfoCard(
            string heading,
            List<KeyValuePair<string, string>> rows,
            int width,
            int top,
            string link1Url,
            string link1Text,
            string link2Url,
            string link2Text)
        {
            return AddCardInternal(heading, rows, width, top, link1Url, link1Text, link2Url, link2Text, null, null);
        }

        private int AddRollbackCard(
            string heading,
            List<KeyValuePair<string, string>> rows,
            int width,
            int top,
            ModelCatalogEntry entry,
            List<ModelBackupRecord> backups)
        {
            ModelBackupRecord latest = backups != null && backups.Count > 0 ? backups[0] : null;
            Action restoreAction = null;
            if (latest != null)
            {
                restoreAction = delegate
                {
                    if (UiPrompt.Show(this,
                        UiLanguage.T(
                            "确定恢复到已校验的本地旧版本（" + ModelCatalog.FormatSize(latest.TotalBytes) + "）吗？\n当前文件会保留为安全备份，不会删除。",
                            "Restore the verified local backup (" + ModelCatalog.FormatSize(latest.TotalBytes) + ")?\nYour current file is kept as a safety backup."),
                        UiLanguage.T("恢复上一版本", "Restore backup"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                        return;
                    string err;
                    if (ModelDownload.RestoreBackup(entry, modelsFolder, latest, out err))
                    {
                        UiPrompt.Show(this,
                            UiLanguage.T("已恢复到上一版本并通过结构校验。", "Restored previous version successfully."),
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                        RebuildSections();
                        if (onChanged != null) onChanged(entry);
                    }
                    else
                    {
                        UiPrompt.Show(this,
                            UiLanguage.T("恢复失败（现有模型未改动）：\n" + err,
                                "Restore failed (current model unchanged):\n" + err),
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                };
            }
            return AddCardInternal(heading, rows, width, top,
                entry.NotesUrl, UiLanguage.T("查看提交记录 ↗", "Commit history ↗"),
                entry.RemoteCandidateAvailable ? entry.UpstreamCandidateUrl : null,
                entry.RemoteCandidateAvailable ? UiLanguage.T("查看上游变化 ↗", "View upstream change ↗") : null,
                latest != null ? UiLanguage.T("恢复上一版本", "Restore previous") : null,
                restoreAction);
        }

        private int AddCardInternal(
            string heading,
            List<KeyValuePair<string, string>> rows,
            int width,
            int top,
            string link1Url,
            string link1Text,
            string link2Url,
            string link2Text,
            string actionText,
            Action onAction)
        {
            var card = new CardPanel();
            card.B3Style = true;
            card.Radius = 9;
            card.Location = new Point(0, top);
            card.Width = width;
            card.MouseWheel += HandleWheel;

            int padX = S(14);
            int y = S(11);
            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(padX, y);
            title.Size = new Size(width - padX * 2, S(20));
            title.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = DashboardPalette.Accent;
            title.BackColor = Color.Transparent;
            title.Text = heading;
            title.MouseWheel += HandleWheel;
            card.Controls.Add(title);
            y += S(24);

            int keyW = S(112);
            int valW = Math.Max(S(100), width - padX * 2 - keyW - S(8));
            using (var valFont = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point))
            using (var keyFont = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point))
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    int measuredH = TextRenderer.MeasureText(
                        rows[i].Value ?? "", valFont, new Size(valW, int.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                    int rowH = Math.Max(S(18), measuredH + S(3));

                    var kLbl = new Label();
                    kLbl.AutoSize = false;
                    kLbl.Location = new Point(padX, y);
                    kLbl.Size = new Size(keyW, rowH);
                    kLbl.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
                    kLbl.ForeColor = DashboardPalette.Muted;
                    kLbl.BackColor = Color.Transparent;
                    kLbl.Text = rows[i].Key;
                    kLbl.UseMnemonic = false;
                    kLbl.MouseWheel += HandleWheel;
                    card.Controls.Add(kLbl);

                    var vLbl = new Label();
                    vLbl.AutoSize = false;
                    vLbl.Location = new Point(padX + keyW + S(8), y);
                    vLbl.Size = new Size(valW, rowH);
                    vLbl.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
                    vLbl.ForeColor = DashboardPalette.Text;
                    vLbl.BackColor = Color.Transparent;
                    vLbl.Text = rows[i].Value;
                    vLbl.UseMnemonic = false;
                    vLbl.MouseWheel += HandleWheel;
                    card.Controls.Add(vLbl);

                    y += rowH + S(2);
                }
            }

            bool hasLinks = !string.IsNullOrWhiteSpace(link1Url) || !string.IsNullOrWhiteSpace(link2Url);
            bool hasAction = !string.IsNullOrWhiteSpace(actionText) && onAction != null;
            if (hasLinks || hasAction)
            {
                y += S(4);
                int lx = padX;
                if (!string.IsNullOrWhiteSpace(link1Url))
                {
                    var l1 = MakeLink(link1Text, link1Url, lx, y);
                    card.Controls.Add(l1);
                    lx += l1.Width + S(16);
                }
                if (!string.IsNullOrWhiteSpace(link2Url))
                {
                    var l2 = MakeLink(link2Text, link2Url, lx, y);
                    card.Controls.Add(l2);
                }
                if (hasAction)
                {
                    var btn = new FlatButton();
                    btn.Text = actionText;
                    btn.B3Variant = B3ButtonVariant.Tonal;
                    btn.Font = new Font("Microsoft YaHei UI", 7.6F, FontStyle.Regular, GraphicsUnit.Point);
                    int bw = S(116);
                    btn.SetBounds(width - padX - bw, y - S(4), bw, S(26));
                    btn.Click += delegate { onAction(); };
                    card.Controls.Add(btn);
                }
                y += S(26);
            }

            card.Height = y + S(8);
            scrollSurface.Controls.Add(card);
            return top + card.Height;
        }

        private LinkLabel MakeLink(string text, string url, int x, int y)
        {
            var link = new LinkLabel();
            link.AutoSize = true;
            link.Location = new Point(x, y);
            link.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
            link.ForeColor = DashboardPalette.Accent;
            link.LinkColor = DashboardPalette.Accent;
            link.ActiveLinkColor = DashboardPalette.Accent;
            link.VisitedLinkColor = DashboardPalette.Accent;
            link.LinkBehavior = LinkBehavior.HoverUnderline;
            link.BackColor = Color.Transparent;
            link.Text = text;
            link.LinkClicked += delegate
            {
                if (OfflineMode.IsEnabled)
                {
                    UiPrompt.Show(this,
                        UiLanguage.T("已开启离线模式，已阻止打开外部链接：\n" + url,
                            "Offline mode is enabled; external link blocked:\n" + url),
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                catch { }
            };
            return link;
        }

        private void CloseActivePopup()
        {
            OptionPopup popup = activePopup;
            activePopup = null;
            if (popup != null && !popup.IsDisposed)
            {
                try { popup.Close(); } catch { }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            CloseActivePopup();
            base.OnFormClosing(e);
        }

        private void HandleWheel(object sender, MouseEventArgs e)
        {
            if (scrollBar == null || !scrollBar.Visible) return;
            ApplyScroll(scrollOffset - Math.Sign(e.Delta) * S(48));
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
        }

        private void ApplyScroll(int offset)
        {
            CloseActivePopup();
            int max = Math.Max(0, contentHeight - contentHost.ClientSize.Height);
            scrollOffset = Math.Max(0, Math.Min(max, offset));
            scrollSurface.Top = -scrollOffset;
            if (scrollBar.Value != scrollOffset) scrollBar.Value = scrollOffset;
        }

        private static KeyValuePair<string, string> Row(string key, string value)
        {
            return new KeyValuePair<string, string>(key ?? "", value ?? "");
        }

        private static string PendingText()
        {
            return UiLanguage.T("待核实", "Pending verification");
        }

        private static string OrPending(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? PendingText() : value;
        }

        private static string EvidenceLabel(ModelEvidenceLevel level)
        {
            switch (level)
            {
                case ModelEvidenceLevel.LocalVerified: return UiLanguage.T("本机已实测", "Locally verified");
                case ModelEvidenceLevel.PublisherReported: return UiLanguage.T("发布者声明（未本机实测）", "Publisher reported (untested locally)");
                case ModelEvidenceLevel.MetadataOnly: return UiLanguage.T("仅核对元数据/文件头", "Metadata/header verified only");
                default: return UiLanguage.T("待验证", "Unverified");
            }
        }
    }
}
