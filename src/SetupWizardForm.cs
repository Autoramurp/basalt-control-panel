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
    internal sealed class SetupWizardForm : B3PageControl
    {
        internal static readonly string[] ContextLabels =
            { "64K", "128K", "192K", "256K", "384K", "512K", "768K", "1M" };
        internal static readonly string[] ContextConfigs =
        {
            "basalt_config_64k.json",
            "basalt_config_128k.json",
            "basalt_config_192k.json",
            "basalt_config_256k.json",
            "basalt_config_384k.json",
            "basalt_config.json",
            "basalt_config_768k.json",
            "basalt_config_1m.json"
        };
        internal static readonly long[] ContextTokens =
            { 65536, 131072, 196608, 262144, 393216, 524288, 786432, 1048576 };
        internal const int DefaultContextIndex = 5;
        // Preset arrays above insert 64K before the original seven entries.
        // Bump this whenever preset indices move; older preferences carry no
        // schema key and need their index and YaRN hash shifted once.
        internal const int ContextPreferenceSchema = 2;
        internal const int LegacyContextPresetCount = 7;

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
        private readonly Label wizardTitle;
        private readonly Label envHelpLink;
        private readonly Label envDescLabel;
        private readonly CardPanel modelCard;
        private readonly Label hfLink;
        private readonly Label scopeLink;
        private readonly FlatButton logButton;
        private readonly FlatButton importOfflineButton;
        private readonly FlatButton buildOfflineButton;
        private readonly FlatButton cancelButton;
        private IDisposable offlineOperationRegistration;
        private readonly Dictionary<Control, Rectangle> layoutBaseBounds = new Dictionary<Control, Rectangle>();
        private bool responsiveLayoutBusy;
        private readonly Label serveStatus;
        private readonly Label venvStatus;
        private readonly Label cudaStatus;
        private readonly Label vcStatus;
        private readonly Label engineStatus;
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
        private Control environmentCard;
        private FlatButton checkButton;
        private SetupOperation setupOperation;
        private bool installPaused;
        private bool installCanceled;
        private int pausedInstallKind;
        private string pausedTarget;
        private string pausedEnvironmentRoot;
        private EngineFileIdentity pausedEnvironmentIdentity;
        private CommunityEngineRelease pinnedCommunityInstall;
        private string pinnedCommunityTarget = "";
        internal static Func<string, Action<SetupProgressUpdate>, CancellationToken, string> CommunityRuntimePrepareOverride { get; set; }
        internal static Func<string, string, Action<SetupProgressUpdate>, CancellationToken, string> EnvironmentPrepareOverride { get; set; }
                internal static Action<Exception, string, string> FailureReportOverride { get; set; }
        public bool WizardReidentifiedEngine { get; private set; }
        private Label envNoteLabel;
        private Label envDownloadLink;
        private Label importZipLink;
        private readonly FlatButton installButton;
        private readonly FlatButton finishButton;
        private readonly FlatButton browseButton;
        private readonly FlatButton browseModelsButton;
        private readonly FlatButton resetModelsDirButton;
        private readonly FlatButton rescanButton;
        private readonly FlatButton downloadModelButton;
        private HashSet<string> modelsBeforeLibraryVisit;
        private string visitFolder;
        private string downloadedModelPath;
        private readonly FlatButton openRootButton;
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
            launcherDir = LauncherStorage.LauncherDirectory;
            DownloadMirrors.UseAutomatic();
            SelectedRoot = initialRoot;
            customModelsDir = LauncherStorage.NormalizeConfiguredDirectory(LauncherStorage.ReadModelsDirectory());
            SelectedModelsDir = customModelsDir;
            preferredModel = initialModel;
            preferredAlias = initialAlias;
            SelectedContextIndex = initialContext;

            Text = "配置 Basalt";
            ClientSize = new Size(760, 560);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = B3Fonts.TextPx(12.5f, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            wizardTitle = AddLabel(this, "配置 Basalt", 20, 14, 420, 36, 14.5F,
                DashboardPalette.Ink, true);

            var envCard = new CardPanel();
            environmentCard = envCard;
            envCard.B3Style = true;
            envCard.Location = new Point(20, 60);
            envCard.Size = new Size(720, 212);
            envCard.Radius = 9;
            envCard.Paint += delegate(object sender, PaintEventArgs pe)
            {
                float s = UiScale.For(envCard);
                B3Icons.DrawBadge(pe.Graphics, B3Icon.Monitor, new RectangleF(17f * s, 14f * s, 24f * s, 24f * s), s);
            };
            Controls.Add(envCard);

            AddLabel(envCard, "运行环境", 50, 12, 180, 28, 10.5F,
                DashboardPalette.Ink, true);
            importZipLink = AddExternalLink(envCard, "导入本地 Basalt.zip  ›", 356, 14, 188, 24, false);
            importZipLink.TextAlign = ContentAlignment.MiddleRight;
            importZipLink.Click += delegate { ImportLocalZip(); };
            envHelpLink = AddExternalLink(envCard, "手动配置说明", 552, 14, 150, 24);
            envHelpLink.TextAlign = ContentAlignment.MiddleRight;
            envHelpLink.Click += delegate { ShowManualSetupHelp(); };
            envDescLabel = AddLabel(envCard, "", 50, 38, 640, 18,
                7.9F, DashboardPalette.Muted, false);
            envDescLabel.Visible = false;

            rootBox = new SetupInput();
            rootBox.Location = new Point(18, 52);
            rootBox.Size = new Size(570, 30);
            rootBox.Font = B3Fonts.TextPx(12.5f, FontStyle.Regular);
            rootBox.Text = initialRoot ?? "";
            envCard.Controls.Add(rootBox);

            browseButton = MakeButton("选择目录…", 597, 52, 105, 30, false);
            browseButton.Click += delegate { BrowseRoot(); };
            envCard.Controls.Add(browseButton);

            engineStatus = AddStatus(envCard, "引擎核心", 18, 90, 218);
            serveStatus = AddStatus(envCard, "serve", 250, 90, 218);
            venvStatus = AddStatus(envCard, "Python 环境", 482, 90, 218);
            cudaStatus = AddStatus(envCard, "CUDA 运行库", 18, 109, 218);
            vcStatus = AddStatus(envCard, "VC++ 运行库", 250, 109, 218);
            configStatus = AddStatus(envCard, "自动配置", 18, 128, 684);

            installButton = MakeButton("立即在线配置", 18, 152, 148, 30, true);
            installButton.Click += async delegate { await InstallEnvironmentAsync(); };
            envCard.Controls.Add(installButton);

            var checkButtonLocal = MakeButton("重新检查", 176, 152, 92, 30, false);
            checkButton = checkButtonLocal;
            checkButton.Click += delegate { RefreshEnvironmentCore(true, true); RefreshModelChoices(); };
            envCard.Controls.Add(checkButton);

            openRootButton = MakeButton("打开目录", 278, 152, 92, 30, false);
            openRootButton.Click += delegate { OpenFolder(EffectiveRootDirectory(rootBox.Text.Trim())); };
            envCard.Controls.Add(openRootButton);

            progressLabel = AddLabel(envCard, "", 18, 155, 512, 18,
                7.8F, DashboardPalette.Ink, false);
            progressLabel.TextAlign = ContentAlignment.MiddleLeft;
            progressLabel.AutoEllipsis = true;
            progressLabel.Visible = false;

            progressDetailLabel = AddLabel(envCard, "", 18, 174, 512, 16,
                7.2F, DashboardPalette.Muted, false);
            progressDetailLabel.AutoEllipsis = true;
            progressDetailLabel.Visible = false;

            progressBar = new SetupProgressBar();
            progressBar.Location = new Point(18, 191);
            progressBar.Size = new Size(512, 6);
            progressBar.Visible = false;
            envCard.Controls.Add(progressBar);

            inlinePauseButton = MakeButton("暂停", 548, 156, 70, 28, false);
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

            inlineCancelButton = MakeButton("取消", 626, 156, 70, 28, false);
            inlineCancelButton.B3Variant = B3ButtonVariant.Danger;
            inlineCancelButton.Visible = false;
            inlineCancelButton.Click += delegate { CancelInstall(); };
            envCard.Controls.Add(inlineCancelButton);

            progressPanel = new SetupProgressPanel();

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

            envNoteLabel = AddLabel(envCard, "", 18, 187, 500, 18,
                7.4F, DashboardPalette.Muted, false);
            envNoteLabel.AutoEllipsis = true;
            envDownloadLink = AddExternalLink(envCard, "Basalt GitHub 发布页", 518, 155, 184, 24);
            envDownloadLink.TextAlign = ContentAlignment.MiddleRight;
            envDownloadLink.Click += delegate { OpenExternal("https://github.com/jesdga95/basalt/releases"); };

            modelCard = new CardPanel();
            modelCard.B3Style = true;
            modelCard.Location = new Point(20, 284);
            modelCard.Size = new Size(720, 195);
            modelCard.Radius = 9;
            modelCard.Paint += delegate(object sender, PaintEventArgs pe)
            {
                float s = UiScale.For(modelCard);
                B3Icons.DrawBadge(pe.Graphics, B3Icon.Layers, new RectangleF(17f * s, 14f * s, 24f * s, 24f * s), s);
            };
            Controls.Add(modelCard);

            AddLabel(modelCard, "模型", 50, 12, 140, 28, 10.5F,
                DashboardPalette.Ink, true);

            modelsDirBox = new SetupInput();
            modelsDirBox.Location = new Point(18, 52);
            modelsDirBox.Size = new Size(485, 30);
            modelsDirBox.Font = B3Fonts.TextPx(12f, FontStyle.Regular);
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

            browseModelsButton = MakeButton("选择目录…", 512, 52, 105, 30, false);
            browseModelsButton.Click += delegate { BrowseModelsFolder(); };
            modelCard.Controls.Add(browseModelsButton);

            resetModelsDirButton = MakeButton("恢复默认", 626, 52, 76, 30, false);
            resetModelsDirButton.Click += delegate { ResetModelsFolder(); };
            modelCard.Controls.Add(resetModelsDirButton);

            modelSelect = new SetupSelect();
            modelSelect.Location = new Point(18, 92);
            modelSelect.Size = new Size(486, 30);
            modelSelect.Font = B3Fonts.TextPx(12f, FontStyle.Regular);
            modelSelect.Text = "正在扫描模型…";
            modelSelect.Click += delegate { ShowModelMenu(); };
            modelCard.Controls.Add(modelSelect);

            rescanButton = MakeButton("重新扫描", 626, 92, 76, 30, false);
            rescanButton.Click += delegate
            {
                InvalidateModelScanCache();
                BasaltModelInspector.InvalidateCache();
                ApplyModelsDirInput();
                RefreshModelChoices(true);
            };
            modelCard.Controls.Add(rescanButton);

            downloadModelButton = MakeButton(
                UiLanguage.T("下载模型", "Download model"), 512, 92, 105, 30, true);
            downloadModelButton.Click += delegate
            {
                if (OfflineMode.IsEnabled) OpenModelsFolder();
                else OpenModelLibraryForDownload();
            };
            modelCard.Controls.Add(downloadModelButton);

            modelStatus = AddLabel(modelCard, "", 18, 127, 684, 22,
                8.2F, DashboardPalette.Muted, false);
            modelStatus.AutoEllipsis = true;

            hfLink = AddExternalLink(modelCard, "Hugging Face", 470, 14, 112, 24);
            hfLink.Click += delegate { OpenExternal("https://huggingface.co/jesdga/Qwen4-35B-A3B-Basalt"); };

            scopeLink = AddExternalLink(modelCard, "ModelScope", 590, 14, 112, 24);
            hfLink.TextAlign = scopeLink.TextAlign = ContentAlignment.MiddleRight;
            scopeLink.Click += delegate { OpenExternal("https://www.modelscope.cn/models"); };

            int requestedContext = (initialContext >= 0 && initialContext < ContextLabels.Length)
                ? initialContext : DefaultContextIndex;
            selectedContext = requestedContext;

            logButton = MakeButton("运行日志", 20, 502, 92, 30, false);
            logButton.B3Variant = B3ButtonVariant.SubtleCard;
            logButton.Click += delegate { OpenLog(); };
            Controls.Add(logButton);

            importOfflineButton = MakeButton(
                UiLanguage.T("导入离线部署包", "Import offline bundle"),
                122, 502, 136, 30, false);
            importOfflineButton.Name = "importOfflineButton";
            importOfflineButton.B3Variant = B3ButtonVariant.SubtleCard;
            importOfflineButton.Click += async delegate { await OpenImportOfflineBundleAsync(); };
            Controls.Add(importOfflineButton);

#if ENABLE_OFFLINE_BUNDLE_BUILDER
            buildOfflineButton = MakeButton(
                UiLanguage.T("制作离线部署包", "Build offline bundle"),
                268, 502, 136, 30, false);
            buildOfflineButton.Name = "buildOfflineButton";
            buildOfflineButton.B3Variant = B3ButtonVariant.SubtleCard;
            buildOfflineButton.Click += delegate { OpenBuildOfflineBundle(); };
            Controls.Add(buildOfflineButton);
#endif

            cancelButton = MakeButton("取消", 576, 502, 68, 30, false);
            cancelButton.Click += delegate { Close(); };
            Controls.Add(cancelButton);

            finishButton = MakeButton("保存配置", 654, 502, 86, 30, true);
            finishButton.Click += delegate
            {
                try { FinishSetup(); }
                catch (Exception ex) { FailureDialog.ShowError(this, "保存配置失败", "", ex, DiagnosticsArea.Config, null); }
            };
            Controls.Add(finishButton);
            AcceptButton = finishButton;
            CancelButton = cancelButton;

            rootBox.TextChanged += delegate { if (!resolvingRootFolder) { RefreshEnvironment(); RefreshModelChoices(); } };
            rootBox.Leave += delegate { RefreshEnvironmentCore(true, true, false); RefreshModelChoices(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (installing)
                {
                    e.Cancel = true;
                    if (TrayHost.IsUserClose(e.CloseReason) && TrayHost.CloseToTray)
                        TrayHost.HideToTray(this);
                }
            };

            RefreshEnvironment();
            RefreshModelChoices();
            ApplyOfflineButtonsState(OfflineMode.IsEnabled);
            OfflineMode.ModeChanged += OnWizardOfflineModeChanged;
            ModelLibraryForm.ModelDownloaded += OnLibraryModelDownloaded;
            ModelLibraryForm.DownloadStateChanged += OnDownloadStateChanged;
            SyncButtonBackgrounds(this);
            UiLanguage.Apply(this);
            AutoScroll = true;
            CaptureLayoutBaseBounds(this);
            ApplyResponsiveLayout();
            Shown += delegate
            {
                // The constructor already completed RefreshEnvironment() before
                // the handle existed. Re-running it here blocked the message
                // loop after the window became visible, so the first frame could
                // paint the header/model card without the environment card.
                if (!ContainsFocus)
                {
                    Activate();
                    BringToFront();
                }
                if (rootBox != null)
                {
                    rootBox.SelectionStart = rootBox.Text.Length;
                    rootBox.SelectionLength = 0;
                }
                StartAutomaticEnvironmentCheck();
            };
        }

        private void CaptureLayoutBaseBounds(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                layoutBaseBounds[child] = child.Bounds;
                if (child is CardPanel) CaptureLayoutBaseBounds(child);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyResponsiveLayout();
        }

        protected override void OnUiScaleApplied()
        {
            base.OnUiScaleApplied();
            ApplyResponsiveLayout();
        }

        private static void PlaceControl(Control control, float x, float y, float w, float h, float scale)
        {
            if (control == null || control.IsDisposed) return;
            control.SetBounds(
                (int)Math.Round(x * scale),
                (int)Math.Round(y * scale),
                Math.Max(1, (int)Math.Round(w * scale)),
                Math.Max(1, (int)Math.Round(h * scale)));
        }

        private static int LogicalTextWidth(Control control, float scale)
        {
            if (control == null || control.IsDisposed) return 0;
            int physical = UiText.Measure(control.Text ?? "", control.Font,
                new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix).Width;
            return (int)Math.Ceiling(physical / Math.Max(0.5f, scale));
        }

        private void SetWizardScrollHeight(int logicalBottom, float scale)
        {
            if (IsHostedInWindow && logicalBottom <= 0)
            {
                if (AutoScrollMinSize != Size.Empty) AutoScrollMinSize = Size.Empty;
                if (AutoScroll) AutoScroll = false;
                PerformLayout();
                return;
            }
            if (!AutoScroll) AutoScroll = true;
            float pad = IsHostedInWindow ? 2f : 10f;
            int bottom = (int)Math.Ceiling((logicalBottom + pad) * scale);
            Size target = bottom > ClientSize.Height ? new Size(0, bottom) : Size.Empty;
            if (AutoScrollMinSize != target) AutoScrollMinSize = target;
            // ScrollableControl caches its virtual extent; force a layout pass so the
            // horizontal bar disappears when the hosted page becomes narrower.
            PerformLayout();
        }

        private void ApplyResponsiveLayout()
        {
            if (responsiveLayoutBusy || layoutBaseBounds.Count == 0) return;
            if (environmentCard == null || modelCard == null || rootBox == null) return;
            int clientW = IsHostedInWindow && Parent != null && Parent.ClientSize.Width > 0
                ? Parent.ClientSize.Width : ClientSize.Width;
            int clientH = IsHostedInWindow && Parent != null && Parent.ClientSize.Height > 0
                ? Parent.ClientSize.Height : ClientSize.Height;
            if (clientW <= 0 || clientH <= 0) return;
            responsiveLayoutBusy = true;
            try
            {
                float s = EffectiveScale;
                if (s <= 0.05f) s = UiScale.For(this);
                if (s <= 0.05f) s = 1f;
                int logicalW = (int)Math.Floor(clientW / s);

                // Wide layout is the original fixed design, only scaled by the host.
                if (!IsHostedInWindow && logicalW >= 760)
                {
                    foreach (KeyValuePair<Control, Rectangle> pair in layoutBaseBounds)
                    {
                        Rectangle r = pair.Value;
                        PlaceControl(pair.Key, r.X, r.Y, r.Width, r.Height, s);
                    }
                    SetWizardScrollHeight(532, s);
                    return;
                }

                int margin = IsHostedInWindow ? 1 : 20;
                int cardW = Math.Max(300, logicalW - margin * 2);
                wizardTitle.Visible = !IsHostedInWindow;
                bool compactPage = IsHostedInWindow && clientH / s < 474;
                PlaceControl(wizardTitle, 20, 14, Math.Min(420, cardW), 36, s);

                // ---- Environment card ----
                int envH;
                int actionY;
                PlaceControl(envHelpLink, cardW - 18 - 150, 14, 150, 24, s);
                PlaceControl(importZipLink, cardW - 18 - 150 - 8 - 188, 14, 188, 24, s);
                envDescLabel.Visible = false;
                PlaceControl(browseButton, cardW - 18 - 105, 52, 105, 30, s);
                PlaceControl(rootBox, 18, 52, Math.Max(80, cardW - 18 - 105 - 18 - 8), 30, s);
                int row1Y = compactPage ? 88 : 90;
                int rowStep = compactPage ? 16 : 19;
                int statusH = compactPage ? 15 : 18;
                // Three status columns: engine + serve + Python on row 1,
                // CUDA runtime + VC++ runtime on row 2.
                int gap = 10;
                int colW = Math.Max(72, (cardW - 36 - gap * 2) / 3);
                int x1 = 18;
                int x2 = x1 + colW + gap;
                int x3 = x2 + colW + gap;
                PlaceControl(engineStatus, x1, row1Y, colW, statusH, s);
                PlaceControl(serveStatus, x2, row1Y, colW, statusH, s);
                PlaceControl(venvStatus, x3, row1Y, Math.Max(72, cardW - 18 - x3), statusH, s);
                PlaceControl(cudaStatus, x1, row1Y + rowStep, colW, statusH, s);
                PlaceControl(vcStatus, x2, row1Y + rowStep, colW, statusH, s);
                PlaceControl(configStatus, x1, row1Y + rowStep * 2, Math.Max(120, cardW - 36), statusH, s);
                actionY = compactPage ? 140 : 152;
                envH = compactPage ? actionY + 52 : actionY + 60;
                PlaceControl(installButton, 18, actionY, 148, 30, s);
                PlaceControl(checkButton, 174, actionY, 92, 30, s);
                PlaceControl(openRootButton, 274, actionY, 92, 30, s);
                PlaceControl(envDownloadLink, cardW - 18 - 184, actionY + 3, 184, 24, s);
                int progW = Math.Max(120, cardW - 18 - 160 - 8);
                PlaceControl(progressLabel, 18, compactPage ? actionY - 3 : actionY - 5, progW, compactPage ? 16 : 18, s);
                PlaceControl(progressDetailLabel, 18, compactPage ? actionY + 13 : actionY + 14, progW, 16, s);
                PlaceControl(progressBar, 18, compactPage ? actionY + 30 : actionY + 31, progW, 6, s);
                PlaceControl(inlineCancelButton, cardW - 18 - 70, actionY - 4, 70, 28, s);
                PlaceControl(inlinePauseButton, cardW - 18 - 70 - 8 - 70, actionY - 4, 70, 28, s);
                PlaceControl(envNoteLabel, 18, actionY + (compactPage ? 32 : 35),
                    Math.Max(120, cardW - 36), compactPage ? 16 : 18, s);

                // ---- Model card ----
                int logicalH = (int)Math.Floor(clientH / s);
                int envY = IsHostedInWindow ? 4 : 60;
                int cardGap = compactPage ? 8 : (IsHostedInWindow && logicalH >= 520 ? 16 : 10);
                int modelY = envY + envH + cardGap;
                int resetW = Math.Max(84, Math.Max(LogicalTextWidth(resetModelsDirButton, s),
                    LogicalTextWidth(rescanButton, s)) + 24);
                int actionW = Math.Max(105, Math.Max(LogicalTextWidth(browseModelsButton, s),
                    LogicalTextWidth(downloadModelButton, s)) + 28);
                int resetX = cardW - 18 - resetW;
                int actionX = resetX - 8 - actionW;
                int fieldW = Math.Max(60, actionX - 26);
                int dirY = compactPage ? 46 : 52;
                int selectY = dirY + (compactPage ? 40 : 44);
                PlaceControl(hfLink, cardW - 250, 14, 112, 24, s);
                PlaceControl(scopeLink, cardW - 130, 14, 112, 24, s);
                PlaceControl(modelsDirBox, 18, dirY, fieldW, 30, s);
                PlaceControl(browseModelsButton, actionX, dirY, actionW, 30, s);
                PlaceControl(resetModelsDirButton, resetX, dirY, resetW, 30, s);
                PlaceControl(modelSelect, 18, selectY, fieldW, 30, s);
                PlaceControl(downloadModelButton, actionX, selectY, actionW, 30, s);
                PlaceControl(rescanButton, resetX, selectY, resetW, 30, s);
                PlaceControl(modelStatus, 18, selectY + 37, cardW - 36, 22, s);
                int modelH = selectY + (compactPage ? 68 : 74);
                PlaceControl(environmentCard, margin, envY, cardW, envH, s);
                PlaceControl(modelCard, margin, modelY, cardW, modelH, s);

                // ---- Bottom actions (anchored to the bottom baseline when hosted) ----
                int btnH = IsHostedInWindow ? 32 : 30;
                int minBottomY = modelY + modelH + (compactPage ? 8 : 10);
                int bottomY = IsHostedInWindow
                    ? Math.Max(minBottomY, logicalH - btnH - 4)
                    : minBottomY;
                int finishX = margin + cardW - 86;
                int cancelX = finishX - 10 - 68;
                PlaceControl(logButton, margin, bottomY, 84, btnH, s);
                int offlineGap = 8;
                int availOfflineW = cancelX - (margin + 84 + offlineGap) - offlineGap;
                int importW = Math.Min(138, Math.Max(92, (availOfflineW - offlineGap) / 2));
                int buildW = Math.Min(138, Math.Max(92, availOfflineW - importW - offlineGap));
                bool showBuild = OfflineMode.OfflineBundleBuilderEnabled && buildOfflineButton != null && availOfflineW >= 196;
                PlaceControl(importOfflineButton, margin + 84 + offlineGap, bottomY,
                    showBuild ? importW : Math.Min(138, Math.Max(88, availOfflineW)), btnH, s);
                if (buildOfflineButton != null)
                {
                    buildOfflineButton.Visible = showBuild;
                    buildOfflineButton.TabStop = showBuild;
                    if (showBuild)
                    {
                        PlaceControl(buildOfflineButton, margin + 84 + offlineGap + importW + offlineGap, bottomY,
                            buildW, btnH, s);
                    }
                }
                PlaceControl(cancelButton, cancelX, bottomY, 68, btnH, s);
                PlaceControl(finishButton, finishX, bottomY, 86, btnH, s);
                SetWizardScrollHeight(IsHostedInWindow && bottomY + btnH + 2 <= logicalH ? 0 : minBottomY + btnH, s);
            }
            finally
            {
                responsiveLayoutBusy = false;
            }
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

        private sealed class ModelScanCacheEntry
        {
            internal string Signature;
            internal bool HadBasaltFile;
            internal List<SetupModelEntry> Entries;
        }

        private const int MaxModelScanCacheEntries = 32;
        private static readonly object ModelScanCacheLock = new object();
        private static readonly Dictionary<string, ModelScanCacheEntry> ModelScanCache =
            new Dictionary<string, ModelScanCacheEntry>(StringComparer.OrdinalIgnoreCase);

        internal static void InvalidateModelScanCache()
        {
            lock (ModelScanCacheLock)
            {
                ModelScanCache.Clear();
            }
        }

        private static string ModelScanCacheKey(string root, string folder)
        {
            return (root ?? "").Trim() + "\n" + (folder ?? "").Trim();
        }

        private static string ModelScanCacheKey(string root, IList<string> folders)
        {
            var sb = new StringBuilder();
            sb.Append((root ?? "").Trim());
            if (folders != null)
            {
                for (int i = 0; i < folders.Count; i++)
                {
                    sb.Append('\n').Append((folders[i] ?? "").Trim());
                }
            }
            return sb.ToString();
        }

        private static string ComputeModelScanSignature(IList<string> rootFolders, string root,
            out bool hadBasaltFile)
        {
            hadBasaltFile = false;
            if (rootFolders == null || rootFolders.Count == 0) return null;
            var sb = new StringBuilder(512);
            bool anyFolder = false;
            for (int i = 0; i < rootFolders.Count; i++)
            {
                string folder = rootFolders[i];
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) continue;
                bool hadFile;
                string signature = ComputeModelScanSignature(root, folder, out hadFile);
                if (hadFile) hadBasaltFile = true;
                if (signature == null) continue;
                anyFolder = true;
                sb.Append(folder.ToLowerInvariant()).Append('|')
                  .Append(signature).Append("||");
            }
            return anyFolder ? sb.ToString() : null;
        }

        private static string ComputeModelScanSignature(string root, string folder, out bool hadBasaltFile)
        {
            hadBasaltFile = false;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                return null;
            }
            var sb = new StringBuilder(256);
            try
            {
                sb.Append(folder.ToLowerInvariant()).Append('|');
                sb.Append(Directory.GetLastWriteTimeUtc(folder).Ticks).Append('|');
                string[] paths = Directory.GetFiles(folder, "*.basalt", SearchOption.TopDirectoryOnly);
                Array.Sort(paths, StringComparer.OrdinalIgnoreCase);
                foreach (string p in paths)
                {
                    hadBasaltFile = true;
                    try
                    {
                        var fi = new FileInfo(p);
                        sb.Append(Path.GetFileName(p).ToLowerInvariant())
                          .Append(':')
                          .Append(fi.Length)
                          .Append(':')
                          .Append(fi.LastWriteTimeUtc.Ticks)
                          .Append(';');
                    }
                    catch
                    {
                        sb.Append(Path.GetFileName(p).ToLowerInvariant()).Append(":err;");
                    }
                }
                if (!string.IsNullOrWhiteSpace(root))
                {
                    foreach (string cfgName in ContextConfigs)
                    {
                        string cfgPath = Path.Combine(root, cfgName);
                        if (File.Exists(cfgPath))
                        {
                            try
                            {
                                var cfi = new FileInfo(cfgPath);
                                sb.Append(cfgName).Append(':').Append(cfi.Length).Append(':')
                                  .Append(cfi.LastWriteTimeUtc.Ticks).Append(';');
                            }
                            catch { }
                        }
                    }
                }
            }
            catch
            {
                return null;
            }
            return sb.ToString();
        }

        internal static bool TryGetCachedModels(string root, out List<SetupModelEntry> entries, out bool hadBasaltFile)
        {
            entries = null;
            hadBasaltFile = false;
            try
            {
                List<string> folders = ModelDirectories.GetScanFolders(root, null, false);
                string signature = ComputeModelScanSignature(folders, root, out hadBasaltFile);
                if (signature == null) return false;
                string key = ModelScanCacheKey(root, folders);
                lock (ModelScanCacheLock)
                {
                    ModelScanCacheEntry cached;
                    if (ModelScanCache.TryGetValue(key, out cached) &&
                        string.Equals(cached.Signature, signature, StringComparison.Ordinal))
                    {
                        hadBasaltFile = cached.HadBasaltFile;
                        entries = new List<SetupModelEntry>(cached.Entries);
                        return true;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        internal static List<SetupModelEntry> ScanModels(string root, string customModelsDir)
        {
            var result = new List<SetupModelEntry>();
            IList<string> folders = new List<string>();
            string signature = null;
            bool hadBasaltFile = false;
            try
            {
                folders = ModelDirectories.GetScanFolders(root, customModelsDir, false);
                bool anyFolder = false;
                for (int i = 0; i < folders.Count; i++)
                {
                    if (Directory.Exists(folders[i])) { anyFolder = true; break; }
                }
                if (!anyFolder)
                {
                    return result;
                }
                signature = ComputeModelScanSignature(folders, root, out hadBasaltFile);
                if (signature != null)
                {
                    string key = ModelScanCacheKey(root, folders);
                    lock (ModelScanCacheLock)
                    {
                        ModelScanCacheEntry cached;
                        if (ModelScanCache.TryGetValue(key, out cached) &&
                            string.Equals(cached.Signature, signature, StringComparison.Ordinal))
                        {
                            return new List<SetupModelEntry>(cached.Entries);
                        }
                    }
                }
                var aliases = ReadModelAliases(root);
                var files = new List<KeyValuePair<string, long>>();
                var folderRanks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int folderIndex = 0; folderIndex < folders.Count; folderIndex++)
                {
                    string folder = folders[folderIndex];
                    if (string.IsNullOrWhiteSpace(folder)) continue;
                    string[] candidates;
                    try
                    {
                        if (!Directory.Exists(folder)) continue;
                        candidates = Directory.GetFiles(folder, "*.basalt", SearchOption.TopDirectoryOnly);
                    }
                    catch
                    {
                        // A single inaccessible extra folder (e.g. disconnected removable/network drive)
                        // must not wipe out models discovered in the primary or other healthy folders.
                        continue;
                    }
                    for (int ci = 0; ci < candidates.Length; ci++)
                    {
                        string path = candidates[ci];
                        try
                        {
                            string full = Path.GetFullPath(path);
                            if (seen.Contains(full)) continue;
                            if (!BasaltModelValidator.IsUsable(full))
                            {
                                continue;
                            }
                            seen.Add(full);
                            folderRanks[full] = folderIndex;
                            files.Add(new KeyValuePair<string, long>(full,
                                new FileInfo(full).Length));
                        }
                        catch
                        {
                        }
                    }
                }
                files.Sort(delegate(KeyValuePair<string, long> a, KeyValuePair<string, long> b)
                {
                    int rankA, rankB;
                    if (!folderRanks.TryGetValue(a.Key, out rankA)) rankA = int.MaxValue;
                    if (!folderRanks.TryGetValue(b.Key, out rankB)) rankB = int.MaxValue;
                    if (rankA != rankB) return rankA.CompareTo(rankB);
                    int byFolder = string.Compare(Path.GetDirectoryName(a.Key),
                        Path.GetDirectoryName(b.Key), StringComparison.OrdinalIgnoreCase);
                    if (byFolder != 0) return byFolder;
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
                result.Sort(delegate(SetupModelEntry a, SetupModelEntry b)
                {
                    int byName = string.Compare(a.Alias, b.Alias, StringComparison.OrdinalIgnoreCase);
                    if (byName != 0) return byName;
                    int rankA, rankB;
                    if (!folderRanks.TryGetValue(a.Path, out rankA)) rankA = int.MaxValue;
                    if (!folderRanks.TryGetValue(b.Path, out rankB)) rankB = int.MaxValue;
                    if (rankA != rankB) return rankA.CompareTo(rankB);
                    return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
                });
            }
            catch
            {
            }
            if (signature != null && folders.Count > 0)
            {
                string key = ModelScanCacheKey(root, folders);
                lock (ModelScanCacheLock)
                {
                    if (ModelScanCache.Count >= MaxModelScanCacheEntries && !ModelScanCache.ContainsKey(key))
                    {
                        ModelScanCache.Clear();
                    }
                    ModelScanCache[key] = new ModelScanCacheEntry
                    {
                        Signature = signature,
                        HadBasaltFile = hadBasaltFile,
                        Entries = new List<SetupModelEntry>(result)
                    };
                }
            }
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
        private const int RuntimeStatusRecheckSeconds = 24 * 3600;
        private const string RuntimeStatusCachePrefix = "runtime_status_v2_";
        private static string runtimeStatusCacheRoot;
        private static RuntimeEnvironmentStatus runtimeStatusCache;
        private static DateTime runtimeStatusCacheUtc;
        private static string runtimeStatusFiles;
        private static bool runtimeStatusCacheLoaded;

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

        private static string RuntimeStatusCacheKey(string root)
        {
            string normalized = root ?? "";
            try { normalized = Path.GetFullPath(root).TrimEnd('\\').ToLowerInvariant(); }
            catch { }
            return RuntimeStatusCachePrefix + EngineFileIdentity.HashText(normalized);
        }

        private static string RuntimeFingerprint(string root)
        {
            string files = RuntimeFiles(root);
            return files == null ? "" : EngineFileIdentity.HashText(files);
        }

        private static bool TryLoadPersistedRuntimeStatus(string root,
            out RuntimeEnvironmentStatus status, out int ageSeconds)
        {
            status = null;
            ageSeconds = 0;
            try
            {
                string value = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath,
                    RuntimeStatusCacheKey(root));
                if (string.IsNullOrWhiteSpace(value)) return false;
                string[] parts = value.Split('|');
                if (parts.Length < 5) return false;
                long ticks;
                if (!long.TryParse(parts[0], out ticks) || ticks <= 0) return false;
                DateTime utc = new DateTime(ticks, DateTimeKind.Utc);
                int age = Math.Max(0, (int)(DateTime.UtcNow - utc).TotalSeconds);
                if (age >= RuntimeStatusRecheckSeconds) return false;
                string fingerprint = RuntimeFingerprint(root);
                if (string.IsNullOrWhiteSpace(fingerprint) || !string.Equals(parts[1], fingerprint,
                    StringComparison.OrdinalIgnoreCase)) return false;
                var parsed = new RuntimeEnvironmentStatus();
                parsed.RootExists = true;
                parsed.PythonProbed = true;
                parsed.HasEngine = true;
                parsed.HasServe = true;
                parsed.HasRequirements = true;
                parsed.HasPython = true;
                parsed.PythonCompatible = parts[2].StartsWith("1");
                parsed.CudaReady = parts[3].StartsWith("1");
                parsed.EngineReady = parts[4].StartsWith("1");
                parsed.PythonVersion = parts.Length > 5
                    ? Encoding.UTF8.GetString(Convert.FromBase64String(parts[5])) : "";
                if (!parsed.PythonCompatible || !parsed.CudaReady || !parsed.EngineReady) return false;
                parsed.DependenciesReady = true;
                if (parts.Length >= 8)
                {
                    int driverState;
                    if (int.TryParse(parts[6], out driverState))
                    {
                        parsed.DriverChecked = true;
                        parsed.DriverStatus = (DriverRequirementStatus)driverState;
                        parsed.DriverVersion = Encoding.UTF8.GetString(
                            Convert.FromBase64String(parts[7]));
                    }
                }
                status = parsed;
                ageSeconds = age;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryGetRuntimeStatusCache(string root,
            out RuntimeEnvironmentStatus status, out int ageSeconds)
        {
            status = null;
            ageSeconds = 0;
            if (string.IsNullOrWhiteSpace(root)) return false;
            if (runtimeStatusCache == null && !runtimeStatusCacheLoaded)
            {
                runtimeStatusCacheLoaded = true;
                RuntimeEnvironmentStatus persisted;
                int persistedAge;
                if (TryLoadPersistedRuntimeStatus(root, out persisted, out persistedAge))
                {
                    runtimeStatusCacheRoot = root.Trim();
                    runtimeStatusFiles = RuntimeFiles(root);
                    runtimeStatusCache = persisted;
                    runtimeStatusCacheUtc = DateTime.UtcNow.AddSeconds(-persistedAge);
                }
            }
            if (runtimeStatusCache == null ||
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
            runtimeStatusCacheLoaded = true;
            runtimeStatusCacheRoot = root.Trim();
            runtimeStatusFiles = RuntimeFiles(root);
            runtimeStatusCache = status;
            runtimeStatusCacheUtc = DateTime.UtcNow;
            if (!status.PythonCompatible || !status.CudaReady || !status.EngineReady) return;
            status.PythonProbed = true;
            status.DependenciesReady = true;
            if (status.DriverChecked && status.DriverStatus == DriverRequirementStatus.BelowMinimum) return;
            try
            {
                string fingerprint = RuntimeFingerprint(root);
                if (string.IsNullOrWhiteSpace(fingerprint)) return;
                string version = Convert.ToBase64String(
                    Encoding.UTF8.GetBytes(status.PythonVersion ?? ""));
                string driverVersion = Convert.ToBase64String(
                    Encoding.UTF8.GetBytes(status.DriverVersion ?? ""));
                string payload = DateTime.UtcNow.Ticks.ToString(
                    System.Globalization.CultureInfo.InvariantCulture) +
                    "|" + fingerprint +
                    "|" + (status.PythonCompatible ? "1" : "0") +
                    "|" + (status.CudaReady ? "1" : "0") +
                    "|" + (status.EngineReady ? "1" : "0") +
                    "|" + version +
                    "|" + ((int)status.DriverStatus).ToString(
                        System.Globalization.CultureInfo.InvariantCulture) +
                    "|" + driverVersion;
                LauncherStorage.WriteValue(LauncherStorage.PrefsWritePath,
                    RuntimeStatusCacheKey(root), payload);
            }
            catch
            {
            }
        }

        private static void InvalidateRuntimeStatusCache()
        {
            runtimeStatusCacheLoaded = true;
            runtimeStatusCacheRoot = null;
            runtimeStatusCache = null;
            runtimeStatusCacheUtc = default(DateTime);
        }

        private async void CheckEnvironmentAsync(string root, int generation, bool generateConfigs = true)
        {
            await Task.Yield();
            if (IsDisposed || Disposing || installing || installPaused || generation != environmentGeneration) return;
            var status = await Task.Run(delegate
            {
                RuntimeEnvironmentStatus inspected = RuntimeEnvironment.Inspect(root, root, true);
                try
                {
                    inspected.DriverVersion = GpuInfo.ReadDriverVersion() ?? "";
                    inspected.DriverStatus = WindowsDriverRequirements.Evaluate(
                        WindowsArchitecture.CurrentOs, inspected.DriverVersion).Status;
                    inspected.DriverChecked = true;
                }
                catch
                {
                    inspected.DriverChecked = true;
                    inspected.DriverStatus = DriverRequirementStatus.Unverified;
                }
                return inspected;
            });
            if (IsDisposed || Disposing || installing || installPaused || generation != environmentGeneration) return;
            if (!RuntimeLayout.IsRoot(root) || !File.Exists(RuntimeEnvironment.Python(root)))
            {
                RefreshEnvironment();
                return;
            }
            if (!status.EngineReady)
                DiagnosticsLog.Error(DiagnosticsArea.Environment, "检查运行环境", "验证失败",
                    status.MissingModelReader ? "缺少模型读取模块" : "环境检查未通过", status.Note);
            else
            {
                // Automatically identify the engine channel once the runtime
                // can launch it. Skip the extra launch when the saved
                // identity and version are already available.
                try
                {
                    EngineChannelSnapshot current = EngineChannelDetector.Detect(root, false);
                    if (current.State != EngineChannelState.Conflict &&
                        (current.State != EngineChannelState.Confirmed ||
                         string.IsNullOrWhiteSpace(current.DisplayVersion) ||
                         string.IsNullOrWhiteSpace(current.CompatibleVersion)))
                    {
                        string hint = Path.GetFileName(root.TrimEnd('\\', '/'));
                        EngineChannelSnapshot probed = await Task.Run(
                            () => EngineChannelDetector.Detect(root, new EngineDetectionOptions
                            {
                                AllowProbe = true,
                                HintName = hint
                            }));
                        if (IsDisposed || Disposing || generation != environmentGeneration) return;
                        if (probed.HasEngine && probed.State != EngineChannelState.Conflict)
                        {
                            string autoZh, autoEn;
                            if (EngineChannelDetector.AutoPersistChannel(probed, out autoZh, out autoEn))
                            {
                                WizardReidentifiedEngine = true;
                                EngineCapabilities.Invalidate(root);
                                GpuInfo.Invalidate();
                            }
                        }
                    }
                }
                catch
                {
                }
            }
            StoreRuntimeStatusCache(root, status);
            ApplyEnvironmentStatus(status, generateConfigs);
        }

        private void ApplyEnvironmentStatus(RuntimeEnvironmentStatus status, bool fresh)
        {
            if (status == null) return;
            Control card = environmentCard;
            if (card == null || card.IsDisposed)
            {
                ApplyEnvironmentStatusCore(status, fresh);
                return;
            }
            UiPaint.Batch(card, delegate { ApplyEnvironmentStatusCore(status, fresh); });
        }

        private void ApplyEnvironmentStatusCore(RuntimeEnvironmentStatus status, bool fresh)
        {
            bool pythonOk = status.PythonCompatible;
            bool depsOk = pythonOk && (status.DependenciesReady || status.EngineReady);
            bool cudaOk = depsOk && status.CudaReady;
            bool engineOk = cudaOk && status.EngineReady;
            bool driverBlocked = status.DriverChecked &&
                status.DriverStatus == DriverRequirementStatus.BelowMinimum;
            bool ok = pythonOk && depsOk && cudaOk && engineOk && !driverBlocked;
            string pythonLabel = UiLanguage.T("Python 环境", "Python runtime");
            string depsLabel = UiLanguage.T("Python 依赖异常", "Python deps mismatch");
            string cudaLabel = UiLanguage.T("CUDA 运行库", "CUDA runtime");
            string engineLabel = UiLanguage.T("引擎核心", "Engine");
            string engineMissingLabel = UiLanguage.T("basalt.exe 缺失", "basalt.exe missing");
            string engineFailedLabel = UiLanguage.T("引擎启动失败", "Engine launch failed");
            if (pythonOk)
            {
                string pythonText = string.IsNullOrWhiteSpace(status.PythonVersion)
                    ? pythonLabel
                    : "Python " + status.PythonVersion;
                // Python interpreter and its pinned dependencies are one status;
                // failures still name the dependency stage instead of version mismatch.
                SetStatus(venvStatus, depsOk, depsOk ? pythonText : depsLabel, true);
            }
            else
            {
                SetStatus(venvStatus, false,
                    status.PythonProbed ? UiLanguage.T("Python 版本不符", "Python mismatch") : pythonLabel, true);
            }
            if (depsOk)
                SetStatus(cudaStatus, cudaOk, cudaLabel, true);
            else
                SetPendingStatus(cudaStatus, cudaLabel);
            // The engine entry covers both basalt.exe presence and the
            // --version self-check that previously lived in a second badge.
            if (!cudaOk)
            {
                if (!status.HasEngine)
                    SetStatus(engineStatus, false, engineMissingLabel, true);
                else
                    SetPendingStatus(engineStatus, engineLabel);
            }
            else
            {
                SetStatus(engineStatus, engineOk,
                    engineOk ? engineLabel : (!status.HasEngine ? engineMissingLabel : engineFailedLabel), true);
            }
            if (!ok)
            {
                if (status.MissingModelReader)
                {
                    installButton.Text = UiLanguage.T("在线补齐运行包", "Repair online");
                }
                int driverMajor = WindowsArchitecture.CurrentOs == WindowsArchitectureKind.Arm64
                    ? WindowsDriverRequirements.Arm64MinimumMajor
                    : WindowsDriverRequirements.X64MinimumMajor;
                envNoteLabel.Text = status.MissingModelReader
                    ? UiLanguage.T("请补齐 tools/model_file.py", "Restore tools/model_file.py")
                    : !status.PythonProbed
                    ? UiLanguage.T("Python 环境不完整，请修复环境", "Python runtime is incomplete; repair it")
                    : !status.PythonCompatible
                    ? UiLanguage.T("请修复 Python 环境（需 3.12+ " +
                        WindowsArchitecture.Label(WindowsArchitecture.CurrentOs) + "）",
                        "Repair Python (3.12+ " +
                        WindowsArchitecture.Label(WindowsArchitecture.CurrentOs) + " required)")
                    : !status.DependenciesReady
                        ? UiLanguage.T("Python 依赖缺失或版本不匹配，请修复环境",
                            "Python dependencies are missing or out of date; repair the runtime")
                        : !status.CudaReady
                            ? UiLanguage.T("CUDA 运行库不可用，请修复环境", "CUDA runtime unavailable; repair the runtime")
                            : !status.EngineReady
                                ? UiLanguage.T("引擎启动验证失败，请修复环境",
                                    "Engine launch check failed; repair the runtime")
                                : UiLanguage.T(
                                    "请更新 NVIDIA 显卡驱动（需 R" + driverMajor + " 或更新）",
                                    "Update the NVIDIA driver (R" + driverMajor + " or newer required)");
                envNoteLabel.ForeColor = DashboardPalette.Warning;
            }
            else
            {
                envNoteLabel.Text = "";
                envNoteLabel.ForeColor = Color.FromArgb(150, 162, 176);
            }
            if (ok && fresh && rootBox != null)
            {
                string readyRoot = EffectiveRootDirectory(rootBox.Text);
                if (!string.IsNullOrWhiteSpace(readyRoot))
                {
                    AutoGenerateDefaultConfigs(readyRoot);
                }
            }
            if (ok && rootBox != null)
            {
                string shownRoot = EffectiveRootDirectory(rootBox.Text);
                if (!string.IsNullOrWhiteSpace(shownRoot) && Directory.Exists(shownRoot))
                {
                    EngineChannelSnapshot shown = EngineChannelDetector.Detect(shownRoot, false);
                    if (shown.State == EngineChannelState.Conflict)
                    {
                        envNoteLabel.Text = UiLanguage.T("引擎渠道存在冲突，已暂停自动更新",
                            "Engine channel conflict: automatic updates are paused");
                        envNoteLabel.ForeColor = DashboardPalette.Warning;
                    }
                    else if (!string.IsNullOrWhiteSpace(shown.DisplayVersion))
                    {
                        envNoteLabel.Text = UiLanguage.T(
                            "引擎版本：" + shown.DisplayVersion,
                            "Engine version: " + shown.DisplayVersion);
                        envNoteLabel.ForeColor = Color.FromArgb(150, 162, 176);
                    }
                }
            }
        }

        internal static string NormalizeImportTarget(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            try
            {
                string candidate = Path.GetFullPath(text.Trim().Trim('"'));
                if (File.Exists(candidate) ||
                    string.Equals(Path.GetExtension(candidate), ".zip", StringComparison.OrdinalIgnoreCase))
                {
                    candidate = Path.GetDirectoryName(candidate);
                }
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    return null;
                }
                candidate = candidate.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (candidate.Length == 2 && candidate[1] == ':')
                {
                    candidate += Path.DirectorySeparatorChar;
                }
                return candidate;
            }
            catch
            {
                return null;
            }
        }

        private bool IsImportedTarget(string text)
        {
            if (importedPackage == null || string.IsNullOrWhiteSpace(importedTargetDir))
            {
                return false;
            }
            string candidate = NormalizeImportTarget(text);
            return candidate != null && string.Equals(candidate, importedTargetDir,
                StringComparison.OrdinalIgnoreCase);
        }

        private string EffectiveRootDirectory(string text)
        {
            return IsImportedTarget(text) ? importedTargetDir : (text ?? "");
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
            string dest = NormalizeImportTarget(targetDirectory);
            if (string.IsNullOrWhiteSpace(dest))
            {
                dest = NormalizeImportTarget(package.Destination(zipPath));
            }
            if (string.IsNullOrWhiteSpace(dest))
            {
                return null;
            }
            importedPackage = package;
            importedTargetDir = dest;
            return dest;
        }

        private void RefreshEnvironment(bool resolveFolder = false)
        {
            RefreshEnvironmentCore(resolveFolder, false);
        }

        private void RefreshEnvironmentCore(bool resolveFolder, bool recheck, bool generateConfigs = true)
        {
            if (rootBox == null || engineStatus == null || resolvingRootFolder)
            {
                return;
            }

            string root = rootBox.Text.Trim();
            bool importedMatch = IsImportedTarget(root);
            if (!importedMatch)
            {
                ClearImportedPackage();
            }
            bool hasImported = importedMatch && importedPackage != null;

            bool valid = RuntimeLayout.IsRoot(root);
            bool ambiguous = false;
            bool editing = rootBox.ContainsFocus && !resolveFolder;
            if (!valid && !hasImported && !editing)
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
            var basic = RuntimeEnvironment.Inspect(root, root, false);
            if (!installing && !installPaused) installButton.Enabled = !ambiguous;
            bool hasServe = basic.HasServe;
            int generation = ++environmentGeneration;
            bool hasVenv = basic.HasPython;
            localPackage = hasImported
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

            SetStatus(engineStatus, basic.HasEngine,
                basic.HasEngine ? UiLanguage.T("引擎核心", "Engine") : UiLanguage.T("basalt.exe 缺失", "basalt.exe missing"), true);
            SetStatus(serveStatus, hasServe, "serve", true);
            SetStatus(venvStatus, hasVenv, UiLanguage.T("Python 环境", "Python runtime"), true);
            string vcLabel = UiLanguage.T("VC++ 运行库", "VC++ runtime");
            if (basic.HasEngine || basic.HasServe || basic.HasPython)
            {
                SetStatus(vcStatus, basic.VcRuntimeReady, vcLabel, true);
            }
            else
            {
                // Before a runtime folder is selected/configured, VC++ is a
                // machine-level prerequisite; do not present it as an already
                // configured item while the directory has no Basalt files.
                SetPendingStatus(vcStatus, vcLabel);
            }
            SetPendingStatus(cudaStatus, UiLanguage.T("CUDA 运行库", "CUDA runtime"));
            if (!valid && localPackage != null && !basic.HasEngine && !hasServe && !hasVenv)
            {
                engineStatus.Text = UiLanguage.T("○ 待解压 ZIP", "○ Extract ZIP first");
                engineStatus.ForeColor = DashboardPalette.Warning;
                string pendingAfterExtract = UiLanguage.T("解压后检查", "Checked after extract");
                SetPendingStatus(serveStatus, pendingAfterExtract);
                SetPendingStatus(venvStatus, pendingAfterExtract);
                SetPendingStatus(vcStatus, pendingAfterExtract);
                SetPendingStatus(cudaStatus, pendingAfterExtract);
            }

            if (configs >= ContextConfigs.Length)
            {
                configStatus.Text = UiLanguage.T(
                    "自动配置 · " + ContextConfigs.Length + " 个上下文配置已就绪",
                    "Automatic · " + ContextConfigs.Length + " context configs ready");
                configStatus.ForeColor = Color.FromArgb(132, 144, 158);
            }
            else if (configs > 0 || invalid > 0)
            {
                configStatus.Text = UiLanguage.T(
                    "△ 自动配置 " + configs + "/" + ContextConfigs.Length + " 可用 · 保存时补齐（损坏 " + invalid + "）",
                    "△ Automatic: " + configs + "/" + ContextConfigs.Length + " ready · rebuilt on save (" + invalid + " broken)");
                configStatus.ForeColor = DashboardPalette.Warning;
            }
            else
            {
                configStatus.Text = valid
                    ? UiLanguage.T("自动配置 · 保存时生成 " + ContextConfigs.Length + " 个上下文配置",
                        "Automatic · " + ContextConfigs.Length + " context configs generated on save")
                    : UiLanguage.T("○ 自动配置 · 目录就绪后生成", "○ Automatic · generated once the folder is ready");
                configStatus.ForeColor = Color.FromArgb(132, 144, 158);
            }

            if (hasImported)
            {
                installButton.Text = valid
                    ? UiLanguage.T("解压更新", "Extract & update")
                    : UiLanguage.T("解压并配置", "Extract & configure");
            }
            else
            {
                installButton.Text = valid && !basic.HasRequirements
                    ? (OfflineMode.IsEnabled
                        ? UiLanguage.T("离线需导入部署包", "Import bundle offline")
                        : UiLanguage.T("在线补齐运行包", "Repair online"))
                    : valid
                    ? (hasServe && !hasVenv
                        ? (OfflineMode.IsEnabled
                            ? UiLanguage.T("离线需导入部署包", "Import bundle offline")
                            : UiLanguage.T("安装 Python 环境", "Install Python runtime"))
                        : UiLanguage.T("修复 / 更新环境", "Repair / update runtime"))
                    : (localPackage != null
                        ? UiLanguage.T("解压本地包并配置", "Extract local ZIP")
                        : (OfflineMode.IsEnabled
                            ? UiLanguage.T("离线模式（不可联网）", "Offline (no download)")
                            : UiLanguage.T("立即在线配置", "Install online")));
                if (OfflineMode.IsEnabled && !valid && localPackage == null && !hasImported)
                {
                    installButton.Enabled = false;
                }
            }
            // The first refresh runs before Show. File presence is sufficient
            // for saving a directory even without a previous diagnostic result.
            bool localReady = valid && hasServe && hasVenv && !installing && !installPaused && !hasImported;
            installButton.B3Variant = localReady
                ? B3ButtonVariant.Secondary
                : B3ButtonVariant.Primary;
            finishButton.Enabled = !installing && !installPaused;

            RuntimeEnvironmentStatus cachedStatus;
            int cacheAgeSeconds;
            bool hasCachedStatus = TryGetRuntimeStatusCache(root, out cachedStatus, out cacheAgeSeconds);
            if (hasCachedStatus && (!localReady || recheck || cacheAgeSeconds >= RuntimeStatusRecheckSeconds))
            {
                InvalidateRuntimeStatusCache();
                hasCachedStatus = false;
            }
            if (recheck && localReady && Visible)
            {
                MarkEnvironmentChecking();
                CheckEnvironmentAsync(root, generation, generateConfigs);
            }
            if (envNoteLabel != null)
            {
                if (hasImported)
                {
                    envNoteLabel.Text = valid
                        ? UiLanguage.T("已导入 " + importedPackage.FileName + " · 点“解压更新”覆盖当前目录",
                            "Imported " + importedPackage.FileName + " · click Extract & update to overwrite this folder")
                        : UiLanguage.T("已导入 " + importedPackage.FileName + " · 点“解压并配置”解压到当前目录",
                            "Imported " + importedPackage.FileName + " · click Extract & configure to extract into this folder");
                    envNoteLabel.ForeColor = DashboardPalette.Warning;
                }
                else if (!valid)
                {
                    if (localPackage != null)
                    {
                        envNoteLabel.Text = UiLanguage.T("已检测到 ZIP，点左侧按钮解压",
                            "ZIP found; use the button on the left.");
                        envNoteLabel.ForeColor = DashboardPalette.Warning;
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
                        envNoteLabel.ForeColor = DashboardPalette.Warning;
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

            if (localReady && hasCachedStatus)
            {
                // Reuse the last result so reopening the page paints the final
                // state immediately instead of showing a grey "checking" line.
                // Applied after the notes above so a repair warning stays visible.
                ApplyEnvironmentStatus(cachedStatus, true);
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

            if (modelsBeforeLibraryVisit != null && !SameModelsFolder(folder, visitFolder))
                modelsBeforeLibraryVisit = null;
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

            bool downloading = IsModelDownloading(folder);
            downloadModelButton.Text = OfflineMode.IsEnabled ? UiLanguage.T("打开目录", "Open folder")
                : downloading ? UiLanguage.T("查看下载", "View download")
                : selectedModel == null ? UiLanguage.T("下载模型", "Download model")
                : UiLanguage.T("模型库", "Model library");
            downloadModelButton.B3Variant = selectedModel == null && !downloading && !OfflineMode.IsEnabled
                ? B3ButtonVariant.Primary : B3ButtonVariant.Secondary;
            if (downloading && selectedModel == null)
                modelSelect.Text = UiLanguage.T("正在下载模型…", "Downloading model…");
            if (downloading && modelsBeforeLibraryVisit != null)
            {
                modelStatus.Text = UiLanguage.T("正在后台下载，完成后将自动选中模型。",
                    "Downloading in the background. The model will be selected when ready.");
                modelStatus.ForeColor = DashboardPalette.Muted;
                return;
            }
            if (!RuntimeLayout.IsRoot(root) && string.IsNullOrWhiteSpace(customModelsDir))
            {
                modelStatus.Text = UiLanguage.T(
                    "模型与运行环境分开检测，请先确认运行目录。",
                    "Models are scanned separately. Check the runtime folder.");
                modelStatus.ForeColor = DashboardPalette.Muted;
                return;
            }
            if (models.Count > 0)
            {
                modelStatus.Text = UiLanguage.English
                    ? "✓ Found " + models.Count + " model entr" + (models.Count == 1 ? "y" : "ies") + "."
                    : "✓ 已找到 " + models.Count + " 个模型条目。";
                modelStatus.ForeColor = DashboardPalette.Green;
                if (IsEnvironmentReadyForConfigs(root))
                {
                    AutoGenerateDefaultConfigs(root);
                }
                return;
            }

            bool hadFiles = false;
            try
            {
                List<string> scanFolders = ModelDirectories.GetScanFolders(root, customModelsDir, false);
                for (int i = 0; i < scanFolders.Count; i++)
                {
                    if (Directory.Exists(scanFolders[i]) &&
                        Directory.GetFiles(scanFolders[i], "*.basalt", SearchOption.TopDirectoryOnly).Length > 0)
                    {
                        hadFiles = true;
                        break;
                    }
                }
            }
            catch
            {
            }
            if (hadFiles)
            {
                modelStatus.Text = UiLanguage.T(
                    "△ models 里有 .basalt 文件，但没有通过 BASALTMF 文件头校验。",
                    "△ The models folder has .basalt files, but none passed the BASALTMF header check.");
                modelStatus.ForeColor = DashboardPalette.Warning;
            }
            else
            {
                modelStatus.Text = OfflineMode.IsEnabled
                    ? UiLanguage.T("离线模式下，请将 .basalt 文件放入上方目录后重新扫描。",
                        "Offline mode is on. Add a .basalt file to the folder above and rescan.")
                    : UiLanguage.T("从模型库下载，或将 .basalt 文件放入上方目录后重新扫描。",
                        "Download from the library or add a .basalt file above and rescan.");
                modelStatus.ForeColor = DashboardPalette.Muted;
            }
        }

        private static bool IsEnvironmentReadyForConfigs(string root)
        {
            RuntimeEnvironmentStatus status;
            int ageSeconds;
            if (!TryGetRuntimeStatusCache(root, out status, out ageSeconds)) return false;
            if (ageSeconds >= RuntimeStatusRecheckSeconds) return false;
            return status != null && status.PythonCompatible &&
                status.CudaReady && status.EngineReady;
        }

        private void AutoGenerateDefaultConfigs(string root)
        {
            if (installing || installPaused || selectedModel == null) return;
            if (string.IsNullOrWhiteSpace(root) || !RuntimeLayout.IsRoot(root)) return;
            // Only seed a genuinely fresh deployment. Existing presets (even
            // broken ones) belong to the user's current model and stay for the
            // explicit Save path, which archives or backs them up first.
            foreach (string name in ContextConfigs)
            {
                if (File.Exists(Path.Combine(root, name))) return;
            }
            try
            {
                int written = EnsureConfigs(root, selectedModel.Path, selectedModel.Alias);
                if (written <= 0) return;
                if (configStatus != null)
                {
                    configStatus.Text = UiLanguage.T(
                        "自动配置 · " + ContextConfigs.Length + " 个上下文配置已就绪",
                        "Automatic · " + ContextConfigs.Length + " context configs ready");
                    configStatus.ForeColor = Color.FromArgb(132, 144, 158);
                }
                if (envNoteLabel != null &&
                    (envNoteLabel.Text.StartsWith("保存时补齐") ||
                     envNoteLabel.Text.StartsWith("Missing context configs")))
                {
                    envNoteLabel.Text = "";
                    envNoteLabel.ForeColor = Color.FromArgb(150, 162, 176);
                }
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Warn(DiagnosticsArea.Config, "自动生成默认配置", "保存失败",
                    "未能自动生成上下文配置", ex.Message);
            }
        }

        private void ShowModelMenu()
        {
            if (installing)
            {
                return;
            }
            string[] labels;
            string[] details;
            int selectedIndex = -1;
            if (models.Count == 0)
            {
                downloadModelButton.PerformClick();
                return;
            }
            else
            {
                labels = new string[models.Count];
                details = new string[models.Count];
                for (int i = 0; i < models.Count; i++)
                {
                    labels[i] = models[i].ToString();
                    string sourceFolder = Path.GetDirectoryName(models[i].Path);
                    details[i] = string.IsNullOrWhiteSpace(sourceFolder)
                        ? string.Empty : sourceFolder;
                    if (models[i] == selectedModel)
                    {
                        selectedIndex = i;
                    }
                }
            }

            modelMenu = OptionPopup.ShowToggle(modelSelect, labels, details, selectedIndex,
                delegate(int index)
                {
                    if (index >= 0 && index < models.Count)
                    {
                        selectedModel = models[index];
                        modelsBeforeLibraryVisit = null;
                        preferredModel = selectedModel.Path;
                        preferredAlias = selectedModel.Alias;
                        RefreshModelChoices(true);
                    }
                }, this);
            if (modelMenu != null)
            {
                OptionPopup opened = modelMenu;
                opened.FormClosed += delegate { if (modelMenu == opened) modelMenu = null; };
            }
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
            RefreshEnvironmentCore(true, true, false);
            RefreshModelChoices();
        }

        private void ImportLocalZip()
        {
            if (installing)
            {
                return;
            }
            // The target folder is always chosen in the runtime directory
            // field above. If it is empty, do not open a ZIP picker first and
            // never silently fall back to the launcher folder: remind the
            // user to choose the import directory instead.
            string targetDir = NormalizeImportTarget(EffectiveRootDirectory(rootBox.Text.Trim()));
            if (string.IsNullOrWhiteSpace(targetDir))
            {
                UiPrompt.Show(this,
                    UiLanguage.T(
                        "请先选择导入目录：在上方填写运行目录，或点击“选择目录…”选择 Basalt.zip 要解压到的目录，然后再点击“导入本地 Basalt.zip”。",
                        "Choose the import folder first: enter the runtime folder above or click “Choose folder…”, then click “Import local Basalt.zip” again."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                if (rootBox != null && !rootBox.IsDisposed)
                {
                    rootBox.Focus();
                }
                return;
            }
            using (var zip = new OpenFileDialog { Filter = "Basalt ZIP (*.zip)|*.zip" })
            {
                if (zip.ShowDialog(UiPrompt.TopOwner(this)) != DialogResult.OK)
                {
                    return;
                }
                LocalBasaltPackage inspected = LocalBasaltPackage.Find(zip.FileName);
                if (inspected == null)
                {
                    UiPrompt.Show(this,
                        string.IsNullOrWhiteSpace(LocalBasaltPackage.LastRejectReason)
                            ? UiLanguage.T("所选压缩包不是有效的 Basalt 安装包（缺少 bin\\basalt.exe、serve 或 Python 依赖清单，或引擎架构不匹配）。",
                                "The selected ZIP is not a valid Basalt package (missing bin\\basalt.exe, serve, Python dependency manifest, or engine architecture mismatch).")
                            : LocalBasaltPackage.LastRejectReason,
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                string display = SetImportedPackageForDestination(zip.FileName, targetDir);
                if (string.IsNullOrWhiteSpace(display))
                {
                    UiPrompt.Show(this,
                        string.IsNullOrWhiteSpace(LocalBasaltPackage.LastRejectReason)
                            ? UiLanguage.T("所选压缩包不是有效的 Basalt 安装包（缺少 bin\\basalt.exe、serve 或 Python 依赖清单，或引擎架构不匹配）。",
                                "The selected ZIP is not a valid Basalt package (missing bin\\basalt.exe, serve, Python dependency manifest, or engine architecture mismatch).")
                            : LocalBasaltPackage.LastRejectReason,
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

        private void OpenModelLibraryForDownload()
        {
            if (installing) return;
            if (OfflineMode.IsEnabled)
            {
                UiPrompt.Show(this,
                    UiLanguage.T(
                        "当前已开启离线模式，无法在线下载模型。请将 .basalt 文件放入模型目录后点击“重新扫描”，或先在“设置”中关闭离线模式。",
                        "Offline mode is on, so online model download is unavailable. Put .basalt files into the models folder and click Rescan, or turn off offline mode in Settings first."),
                    UiLanguage.T("离线模式", "Offline mode"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            ApplyModelsDirInput();
            if (!string.IsNullOrWhiteSpace(customModelsDir) && File.Exists(customModelsDir))
            {
                UiPrompt.Show(this,
                    UiLanguage.T("所选模型目录路径是一个文件，请改为文件夹路径。",
                        "The selected models path is a file. Choose a folder instead."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string engineRoot = EffectiveRootDirectory(rootBox.Text.Trim());
            string folder;
            try
            {
                bool create = !string.IsNullOrWhiteSpace(engineRoot) ||
                    !string.IsNullOrWhiteSpace(customModelsDir);
                folder = FindModelsFolder(engineRoot, customModelsDir, create);
            }
            catch (Exception ex)
            {
                UiPrompt.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (string.IsNullOrWhiteSpace(folder))
            {
                UiPrompt.Show(this,
                    UiLanguage.T("请先选择模型存放目录或运行目录。",
                        "Choose a models folder or runtime folder first."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            ModelLibraryForm current = ModelLibraryForm.Current;
            if (current != null && current.DownloadingElsewhere(folder))
            {
                UiPrompt.Show(this, UiLanguage.T("模型库正在下载到其他目录。请先在模型库暂停下载，或等下载完成后再切换目录。",
                    "A download is using another folder. Pause it in the library or wait for it to finish."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            visitFolder = folder;
            downloadedModelPath = null;
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SetupModelEntry item in models)
                if (item != null && !string.IsNullOrWhiteSpace(item.Path)) known.Add(item.Path);
            try
            {
                var scanFolders = ModelDirectories.GetScanFolders(engineRoot, customModelsDir, false);
                for (int i = 0; i < scanFolders.Count; i++)
                {
                    if (!Directory.Exists(scanFolders[i])) continue;
                    foreach (string path in Directory.GetFiles(scanFolders[i], "*.basalt", SearchOption.TopDirectoryOnly))
                        known.Add(path);
                }
            }
            catch { }
            modelsBeforeLibraryVisit = known;

            ControlForm shell = WindowHost ?? ControlForm.ActiveInstance;
            if (shell != null && !shell.IsDisposed && !shell.Disposing &&
                shell.OpenModelLibraryFromWizard(folder, engineRoot))
            {
                return;
            }

            if (IsHostedInWindow) return;
            if (current != null && current.DownloadingTo(folder))
            {
                current.BringForward();
                return;
            }
            // Fallback for standalone (non-hosted) wizard windows.
            var library = ModelLibraryForm.CreateHosted(folder, delegate
            {
                if (IsDisposed || Disposing) return;
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        if (!IsDisposed && !Disposing) RefreshModelsAfterLibraryVisit(true);
                    }));
                }
                catch { }
            }, engineRoot);
            library.SetWizardReturnContext(delegate
            {
                if (!IsDisposed && !Disposing) { Activate(); RefreshModelsAfterLibraryVisit(true); }
                if (!library.DownloadingTo(folder)) library.Close();
                else library.WindowState = FormWindowState.Minimized;
            });
            FormClosed += delegate { if (!library.IsDisposed) library.SetWizardReturnContext(null); };
            library.Show(UiPrompt.TopOwner(this));
        }

        protected override void OnPageShownAgain()
        {
            base.OnPageShownAgain();
            if (modelsBeforeLibraryVisit != null)
                RefreshModelsAfterLibraryVisit(true);
            else
                OnDownloadStateChanged();
        }

        private static bool SameModelsFolder(string a, string b)
        {
            return !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
                string.Equals(LauncherStorage.NormalizeConfiguredDirectory(a),
                    LauncherStorage.NormalizeConfiguredDirectory(b), StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsModelDownloading(string folder)
        {
            ModelLibraryForm library = ModelLibraryForm.Current;
            return library != null && library.DownloadingTo(folder);
        }

        private void OnDownloadStateChanged()
        {
            if (IsDisposed || Disposing || installing || !Visible) return;
            RefreshModelChoices();
            ApplyResponsiveLayout();
        }

        private void OnLibraryModelDownloaded(string folder)
        {
            if (IsDisposed || Disposing || modelsBeforeLibraryVisit == null ||
                !SameModelsFolder(folder, visitFolder)) return;
            ModelLibraryForm library = ModelLibraryForm.Current;
            downloadedModelPath = library == null ? null : library.LastDownloadedPath;
            if (Visible && !installing) RefreshModelsAfterLibraryVisit(true);
        }

        private void RefreshModelsAfterLibraryVisit(bool autoSelectNew)
        {
            InvalidateModelScanCache();
            BasaltModelInspector.InvalidateCache();
            RefreshModelChoices(true);
            ApplyResponsiveLayout();
            HashSet<string> before = modelsBeforeLibraryVisit;
            if (!autoSelectNew || before == null) return;

            SetupModelEntry picked = models.Find(item => string.Equals(item.Path,
                downloadedModelPath, StringComparison.OrdinalIgnoreCase))
                ?? PickNewlyAddedModel(models, before);
            if (picked == null) return;

            preferredModel = picked.Path;
            preferredAlias = picked.Alias;
            modelsBeforeLibraryVisit = null;
            RefreshModelChoices(true);
            modelStatus.Text = UiLanguage.T(
                "✓ 已下载并选中：" + picked.Alias + "，可直接保存配置。",
                "✓ Downloaded and selected: " + picked.Alias + ". Ready to save.");
            modelStatus.ForeColor = DashboardPalette.Green;
        }

        internal static SetupModelEntry PickNewlyAddedModel(List<SetupModelEntry> current,
            HashSet<string> before)
        {
            if (current == null || current.Count == 0) return null;
            SetupModelEntry best = null;
            DateTime bestWrite = DateTime.MinValue;
            foreach (SetupModelEntry item in current)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Path)) continue;
                if (before != null && before.Contains(item.Path)) continue;
                DateTime write = DateTime.MinValue;
                try { write = File.GetLastWriteTimeUtc(item.Path); } catch { }
                if (best == null || write > bestWrite)
                {
                    best = item;
                    bestWrite = write;
                }
            }
            return best;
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
            modelsBeforeLibraryVisit = null;
            customModelsDir = "";
            InvalidateModelScanCache();
            RefreshModelChoices(true);
        }

        private void ApplyModelsDirInput()
        {
            if (updatingModelsDirBox || modelsDirBox == null)
            {
                return;
            }
            string folder = FindModelsFolder(EffectiveRootDirectory(rootBox.Text.Trim()), customModelsDir, false);
            if (!SameModelsFolder(modelsDirBox.Text, folder)) SetCustomModelsDir(modelsDirBox.Text);
        }

        internal void SetCustomModelsDir(string path)
        {
            modelsBeforeLibraryVisit = null;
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
                UiPrompt.Show(this, "请先选择有效的 Basalt 目录。", "配置 Basalt",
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
                UiPrompt.Show(this,
                    UiLanguage.T("所选模型目录路径是一个文件，请改为文件夹路径。",
                        "The selected models path is a file. Choose a folder instead."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string root = rootBox.Text.Trim();
            if (importedPackage != null && IsImportedTarget(root))
            {
                UiPrompt.Show(this,
                    UiLanguage.T("已导入 ZIP，请先点击“解压更新”或“解压并配置”。",
                        "A ZIP has been imported. Click Extract & update or Extract & configure first."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            // Diagnostics are advisory. Validate the current files at the point of use.
            var local = RuntimeEnvironment.Inspect(root, root, false);
            string missing = !local.HasEngine ? "basalt.exe" :
                !local.HasServe ? "serve/server.py " + UiLanguage.T("或", "or") + " serve/server/__main__.py" :
                !local.HasPython ? "Python (python.exe)" : null;
            if (missing != null)
            {
                RefreshEnvironment();
                UiPrompt.Show(this,
                    UiLanguage.T("运行目录缺少 " + missing + "，请选择完整的运行目录或先配置环境。",
                        "Missing " + missing + ". Select a complete runtime folder or set up the runtime first."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (selectedModel == null || !File.Exists(selectedModel.Path))
            {
                InvalidateModelScanCache();
                RefreshModelChoices(true);
            }
            SetupModelEntry entry = selectedModel;
            if (entry == null)
            {
                bool downloading = IsModelDownloading(FindModelsFolder(root, customModelsDir, false));
                bool offline = OfflineMode.IsEnabled;
                string message = downloading
                    ? UiLanguage.T("模型正在后台下载。现在保存会关闭向导，下载将继续。下载完成后可在控制台选择模型。",
                        "Saving closes setup. The download will continue and you can select the model later.")
                    : offline
                    ? UiLanguage.T("离线模式下未找到可用模型。可以先保存目录，稍后添加 .basalt 文件。",
                        "No usable model found offline. Save the folders and add a .basalt file later.")
                    : UiLanguage.T("还没有可用模型。去模型库下载会保留当前配置，也可以先保存目录，稍后添加模型。",
                        "Setup stays open while you download a model. You can also save the folders and add a model later.");
                DialogResult answer = UiPrompt.Show(this, message,
                    UiLanguage.T("保存配置", "Save setup"),
                    offline ? MessageBoxButtons.OKCancel : MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button1,
                    offline ? UiLanguage.T("仅保存目录", "Save folders")
                        : downloading ? UiLanguage.T("查看下载", "View download")
                        : UiLanguage.T("去下载模型", "Download model"),
                    UiLanguage.T("继续配置", "Keep editing"),
                    UiLanguage.T("仅保存目录", "Save folders"));
                if (answer == DialogResult.Yes)
                {
                    OpenModelLibraryForDownload();
                    return;
                }
                if (answer != DialogResult.No && answer != DialogResult.OK) return;
            }

            string modelPath = entry == null ? null : entry.Path;
            string alias = entry == null ? "local-model" : entry.Alias;

            BasaltModelInfo info = modelPath == null ? null : ContextPresets.Inspect(modelPath);
            int contextIndex = ContextPresets.Correct(info, selectedContext);
            if (contextIndex != selectedContext)
            {
                selectedContext = contextIndex;
            }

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
            LauncherConfig.Write(archive, RepairLegacyCachePath(root, previous));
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

        private static bool HasExistingOrSavedPresetForModel(string root, string modelPath,
            string expectedAlias)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(modelPath))
                return false;
            string fullModel;
            try { fullModel = Path.GetFullPath(modelPath); }
            catch { return false; }
            for (int j = 0; j < ContextConfigs.Length; j++)
            {
                string existing = Path.Combine(root, ContextConfigs[j]);
                if (!File.Exists(existing)) continue;
                try
                {
                    string reason;
                    if (!LauncherConfig.IsUsableConfig(existing, out reason)) continue;
                    var doc = LauncherConfig.Read(existing);
                    var models = doc["models"] as IList;
                    if (models != null && ModelIdentity.Find(models, root, fullModel, expectedAlias) != null)
                    {
                        return true;
                    }
                }
                catch
                {
                }
            }
            for (int j = 0; j < ContextConfigs.Length; j++)
            {
                if (SavedPreset(root, fullModel, expectedAlias, j) != null)
                {
                    return true;
                }
            }
            return false;
        }

        // Older installations ran inside a versioned child of the current root.
        // Only rebase the exact generated path. Never merge or delete cache files.
        internal static string RepairLegacyCachePath(string root, string text)
        {
            if (text.IndexOf("basalt-v", StringComparison.OrdinalIgnoreCase) < 0) return text;
            var doc = LauncherConfig.Parse(text);
            var models = (IList)doc["models"];
            if (models.Count != 1) return text;
            var entry = (Dictionary<string, object>)models[0];
            object value;
            if (!entry.TryGetValue("conversation-cache-dir", out value) || !(value is string)) return text;
            string path = ((string)value).Replace('/', '\\');
            string prefix = Path.GetFullPath(root).TrimEnd('\\') + "\\";
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return text;
            int end = path.IndexOf('\\', prefix.Length);
            if (end < 0) return text;
            string folder = path.Substring(prefix.Length, end - prefix.Length);
            if (!System.Text.RegularExpressions.Regex.IsMatch(folder,
                @"\Abasalt-v[0-9]+\.[0-9]+\.[0-9]+-windows-(x64|arm64)\z",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase |
                System.Text.RegularExpressions.RegexOptions.CultureInvariant)) return text;
            string alias = ModelIdentity.AliasOf(entry, root);
            if (!string.Equals(path, CacheDir(Path.Combine(prefix, folder), alias),
                    StringComparison.OrdinalIgnoreCase)) return text;
            // Preserve formatting and unrelated literals when the path is unique.
            string replacement = CacheDir(prefix, alias);
            string token = LauncherConfig.Serialize(value);
            int index = text.IndexOf(token, StringComparison.Ordinal);
            if (index >= 0 && text.LastIndexOf(token, StringComparison.Ordinal) == index)
                return text.Remove(index, token.Length).Insert(index, LauncherConfig.Serialize(replacement));
            entry["conversation-cache-dir"] = replacement;
            return LauncherConfig.Serialize(doc);
        }

        internal static int EnsureConfigs(string root, string modelPath, string alias)
        {
            string modelRelative = ModelRelative(root, modelPath);
            string expectedAlias = string.IsNullOrWhiteSpace(alias)
                ? Path.GetFileNameWithoutExtension(modelPath)
                : alias.Trim();
            string cacheDir = CacheDir(root, expectedAlias);
            BasaltModelInfo info = BasaltModelInspector.Inspect(modelPath);
            EngineTuning existingTuning = null;
            bool existingTuningChecked = false;
            string restoredAutoProfile = null;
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
                        string repaired = RepairLegacyCachePath(root, previous);
                        if (repaired != previous)
                            planned.Add(new PlannedConfig(path, previous, repaired));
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
                string text;
                if (saved != null)
                {
                    text = RepairLegacyCachePath(root, File.ReadAllText(saved));
                }
                else
                {
                    text = BuildConfig(
                        modelRelative, expectedAlias, cacheDir,
                        BasaltModelInspector.ClampContext(info, ContextTokens[i]), info);
                    if (!existingTuningChecked)
                    {
                        existingTuningChecked = true;
                        if (HasExistingOrSavedPresetForModel(root, modelPath, expectedAlias))
                        {
                            try
                            {
                                existingTuning = EngineTuning.Load(root, modelPath, expectedAlias);
                            }
                            catch
                            {
                                existingTuning = null;
                            }
                        }
                        else if (info != null && info.Valid)
                        {
                            try
                            {
                                string savedLabel = EngineTuning.ReadSavedAutoProfileLabel(
                                    root, info, expectedAlias);
                                if (savedLabel.Length > 0)
                                {
                                    AutoTuningProfile savedProfile =
                                        savedLabel == "quality" ? AutoTuningProfile.Quality :
                                        savedLabel == "speed" ? AutoTuningProfile.Speed :
                                        AutoTuningProfile.Balanced;
                                    EngineTuning defaults = EngineTuning.CreateDefaults(
                                        root, modelPath, expectedAlias);
                                    AutoTuningPlan plan = AutoTuning.Recommend(
                                        defaults, savedProfile, root, modelPath, null,
                                        EngineChannelDetector.Detect(root, false));
                                    if (plan != null && plan.CanApply)
                                    {
                                        existingTuning = EngineTuning.ApplyAutoPlan(
                                            defaults, plan, root);
                                        restoredAutoProfile = savedLabel;
                                    }
                                }
                            }
                            catch
                            {
                                existingTuning = null;
                                restoredAutoProfile = null;
                            }
                        }
                    }
                    if (existingTuning != null)
                    {
                        text = existingTuning.ApplyToPresetText(root, ContextConfigs[i], text,
                            modelPath, expectedAlias);
                    }
                }
                planned.Add(new PlannedConfig(path, previous, text));
            }

            // Write only after every preset has been built and read. A failure
            // halfway through restores the previous bytes, so a model switch
            // can never leave the presets in a mixed state.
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
            if (written.Count > 0 && restoredAutoProfile != null && existingTuning != null &&
                info != null && info.Valid)
            {
                try
                {
                    EngineTuning.SaveKvResidentSelection(root, info, expectedAlias,
                        existingTuning.KvResidentAuto, existingTuning.KvResidentTokens);
                    EngineTuning reloaded = EngineTuning.Load(root, modelPath, expectedAlias);
                    EngineTuning.SaveAutoProfileSelection(root, info, expectedAlias,
                        restoredAutoProfile, reloaded ?? existingTuning);
                }
                catch
                {
                }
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

        /// <summary>
        /// Extracts a local ZIP into a staging folder, identifies its channel
        /// and only then overwrites the selected directory in place. A loader
        /// error such as 0xC0000135 on a clean Windows machine (missing CUDA
        /// DLLs) is treated as "verify after runtime setup" instead of aborting;
        /// only real conflicts stop before the target directory is touched.
        /// </summary>
        internal async Task<string> ExtractLocalPackageCoreAsync(LocalBasaltPackage package,
            string destination)
        {
            if (package == null) throw new ArgumentNullException("package");
            LocalBasaltStagedPackage staged = await Task.Run(delegate
            {
                return package.Stage();
            });
            try
            {
                string root = staged.Root;
                EngineChannelSnapshot detected = await Task.Run(
                    () => EngineChannelDetector.Detect(root,
                        new EngineDetectionOptions { AllowProbe = true, HintName = package.FileName }));
                if (detected.State == EngineChannelState.Conflict)
                {
                    throw new InvalidDataException(UiLanguage.T(
                        "检测到互相矛盾的引擎渠道证据（" + detected.ConflictReason +
                        "），已停止配置，原有目录与偏好保持不变。",
                        "Conflicting engine channel evidence (" + detected.ConflictReason +
                        "); setup stopped. Existing folders and preferences stay untouched."));
                }
                if (detected.State == EngineChannelState.ProbeFailed && !detected.ProbeMissingDependency)
                {
                    throw new InvalidDataException(UiLanguage.T(
                        "无法确认本地包的引擎渠道（" + detected.ProbeFailure +
                        "），已停止配置，原有目录与偏好保持不变。",
                        "Could not confirm the local package channel (" + detected.ProbeFailure +
                        "); setup stopped. Existing folders and preferences stay untouched."));
                }
                if (detected.State != EngineChannelState.Confirmed)
                {
                    // Identify the channel automatically from the package
                    // markers or the probe result. If dependencies are still
                    // missing, the post-prepare probe will finalize it; never
                    // ask the user to choose a channel for an existing engine.
                    EngineChannelSnapshot staticCheck = detected.State == EngineChannelState.ProbeFailed
                        ? await Task.Run(() => EngineChannelDetector.Detect(root,
                            new EngineDetectionOptions { AllowProbe = false, HintName = package.FileName }))
                        : detected;
                    if (staticCheck.State == EngineChannelState.Conflict)
                    {
                        throw new InvalidDataException(UiLanguage.T(
                            "检测到互相矛盾的引擎渠道证据（" + staticCheck.ConflictReason + "）。",
                            "Conflicting engine channel evidence (" + staticCheck.ConflictReason + ")."));
                    }
                    if (staticCheck.State == EngineChannelState.Confirmed)
                    {
                        detected = staticCheck;
                    }
                    else
                    {
                        string autoZh, autoEn;
                        if (!EngineChannelDetector.AutoPersistChannel(detected, out autoZh, out autoEn) &&
                            !string.IsNullOrWhiteSpace(autoZh))
                        {
                            throw new InvalidDataException(UiLanguage.T(autoZh, autoEn));
                        }
                        detected = await Task.Run(() => EngineChannelDetector.Detect(root,
                            new EngineDetectionOptions { AllowProbe = false, HintName = package.FileName }));
                        if (detected.State == EngineChannelState.Conflict)
                        {
                            throw new InvalidDataException(UiLanguage.T(
                                "检测到的引擎渠道与来源记录冲突（" + detected.ConflictReason + "）。",
                                "The detected engine channel conflicts with its source record (" + detected.ConflictReason + ")."));
                        }
                    }
                }
                if (detected.IsCommunity)
                {
                    try
                    {
                        EngineFileIdentity zipIdentity = new EngineFileIdentity();
                        zipIdentity.Path = package.ZipPath;
                        zipIdentity.Exists = true;
                        zipIdentity.Sha256 = await Task.Run(
                            () => EngineFileIdentity.HashFile(package.ZipPath));
                        EngineFileIdentity exeIdentity = EngineFileIdentity.Capture(RuntimeLayout.Engine(root));
                        if (exeIdentity.Exists && !string.IsNullOrWhiteSpace(exeIdentity.Sha256) &&
                            !string.IsNullOrWhiteSpace(zipIdentity.Sha256))
                        {
                            string recordVersion = detected.RawVersion.Length > 0
                                ? detected.RawVersion : detected.CompatibleVersion;
                            if (string.IsNullOrWhiteSpace(recordVersion))
                                recordVersion = detected.SourceTag;
                            EngineChannelDetector.WriteSourceRecord(root, detected.Kind, exeIdentity,
                                recordVersion, "local-zip", recordVersion,
                                package.FileName, zipIdentity.Sha256);
                        }
                        detected = await Task.Run(() => EngineChannelDetector.Detect(root, false));
                    }
                    catch
                    {
                        // A missing source record never invalidates an
                        // already confirmed local import; the channel
                        // remains user-confirmed for this installation.
                    }
                }
                string rootOut = await Task.Run(delegate
                {
                    return staged.Commit(destination);
                });
                // Local ZIP import replaces the engine in rootOut and strips
                // stale .basalt-engine-source metadata; drop any orphaned
                // console-side official credential from a prior install at the
                // same path so legacy official ZIPs can still check updates.
                OfficialInstallCredentialStore.Remove(rootOut);
                WizardReidentifiedEngine = true;
                EngineCapabilities.Invalidate(rootOut);
                GpuInfo.Invalidate();
                return rootOut;
            }
            finally
            {
                staged.Dispose();
            }
        }

        /// <summary>
        /// Automatically identifies and remembers the channel of an existing
        /// engine folder. Never prompts the user; ambiguous or conflicting
        /// evidence is reported inline instead of blocking configuration.
        /// </summary>
        internal async Task<bool> ConfirmExistingDirectoryAsync(string targetRoot)
        {
            string root = EngineChannelDetector.NormalizeRoot(targetRoot);
            if (string.IsNullOrWhiteSpace(root) || !RuntimeLayout.IsRoot(root))
            {
                return false;
            }
            EngineChannelSnapshot probe = await Task.Run(
                () => EngineChannelDetector.Detect(root, new EngineDetectionOptions
                {
                    AllowProbe = true,
                    HintName = Path.GetFileName(root.TrimEnd('\\', '/'))
                }));
            if (!probe.HasEngine)
            {
                return false;
            }
            if (probe.State == EngineChannelState.Conflict)
            {
                if (envNoteLabel != null)
                {
                    envNoteLabel.Text = UiLanguage.T(
                        "引擎渠道冲突：" + probe.ConflictReason,
                        "Engine channel conflict: " + probe.ConflictReason);
                }
                return false;
            }
            if (probe.OfficialAuthenticated)
            {
                return true;
            }
            string errorZh, errorEn;
            bool identified = EngineChannelDetector.AutoPersistChannel(probe, out errorZh, out errorEn);
            if (!identified && !string.IsNullOrWhiteSpace(errorZh))
            {
                if (envNoteLabel != null) envNoteLabel.Text = UiLanguage.T(errorZh, errorEn);
                return false;
            }
            WizardReidentifiedEngine = true;
            EngineCapabilities.Invalidate(root);
            GpuInfo.Invalidate();
            return true;
        }

        private async Task<bool> ExtractLocalPackageAsync(LocalBasaltPackage package)
        {
            if (package == null || installing) return false;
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
                        UiLanguage.T("选择解压位置（直接解压到该目录）",
                            "Choose where to extract the ZIP directly"),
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
                string root = await ExtractLocalPackageCoreAsync(package, destination);
                ClearImportedPackage();
                if (rootBox != null) rootBox.Text = root;
                RefreshEnvironment();
                RefreshModelChoices();
                return RuntimeLayout.IsRoot(root);
            }
            catch (OperationCanceledException)
            {
                installing = false;
                if (!installPaused) SetInstalling(false);
                RestoreEnvironmentActions();
                return false;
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
                RefreshEnvironmentCore(true, true, false);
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
            if (!resume && importedPackage != null && IsImportedTarget(target))
            {
                LocalBasaltPackage pendingPackage = importedPackage;
                if (!await ExtractLocalPackageAsync(pendingPackage))
                {
                    return;
                }
                extractedLocal = true;
                target = rootBox == null ? null : rootBox.Text.Trim();
            }
            else if (!resume && !RuntimeLayout.IsRoot(target))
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

            EngineChannelSnapshot preChannel = RuntimeLayout.IsRoot(target)
                ? EngineChannelDetector.Detect(target, false) : null;
            if (!resume)
            {
                pausedEnvironmentRoot = null;
                pausedEnvironmentIdentity = null;
            }
            if (preChannel != null && preChannel.State == EngineChannelState.Conflict)
            {
                ShowFailure(new InvalidDataException(
                    ChannelConflictMessage(preChannel.ConflictReason, true)),
                    SetupStage.Check, null, null);
                return;
            }
            if (resume && pausedEnvironmentIdentity != null && RuntimeLayout.IsRoot(target) &&
                string.Equals(EngineChannelDetector.NormalizeRoot(pausedEnvironmentRoot ?? ""),
                    EngineChannelDetector.NormalizeRoot(target), StringComparison.OrdinalIgnoreCase))
            {
                EngineFileIdentity resumedIdentity = EngineFileIdentity.Capture(
                    RuntimeLayout.Engine(target));
                if (!resumedIdentity.Exists ||
                    !resumedIdentity.SameFileIdentity(pausedEnvironmentIdentity))
                {
                    ShowFailure(new InvalidDataException(UiLanguage.T(
                        "暂停期间引擎目录或程序在磁盘上发生变化，已停止恢复配置，请重新选择目录后再继续。",
                        "The engine folder or executable changed while setup was paused. Resume stopped; choose the folder again.")),
                        SetupStage.Check, null, null);
                    return;
                }
            }
            if (!resume && !extractedLocal && preChannel != null && preChannel.HasEngine &&
                preChannel.State != EngineChannelState.Confirmed &&
                preChannel.Authentication != "official-record")
            {
                EngineFileIdentity promptIdentity = preChannel.Identity;
                EngineChannelSnapshot autoDetected = await Task.Run(
                    () => EngineChannelDetector.Detect(target, new EngineDetectionOptions
                    {
                        AllowProbe = true,
                        HintName = Path.GetFileName(target.TrimEnd('\\', '/'))
                    }));
                if (autoDetected.State == EngineChannelState.Conflict)
                {
                    ShowFailure(new InvalidDataException(
                        ChannelConflictMessage(autoDetected.ConflictReason, true)),
                        SetupStage.Check, null, null);
                    return;
                }
                string autoZh, autoEn;
                if (!EngineChannelDetector.AutoPersistChannel(autoDetected, out autoZh, out autoEn) &&
                    !string.IsNullOrWhiteSpace(autoZh))
                {
                    ShowFailure(new InvalidDataException(UiLanguage.T(autoZh, autoEn)),
                        SetupStage.Check, null, null);
                    return;
                }
                preChannel = EngineChannelDetector.Detect(target, false);
                if (preChannel.State == EngineChannelState.Conflict)
                {
                    ShowFailure(new InvalidDataException(
                        ChannelConflictMessage(preChannel.ConflictReason, true)),
                        SetupStage.Check, null, null);
                    return;
                }
                if (promptIdentity != null && promptIdentity.Exists &&
                    (!preChannel.HasEngine || !preChannel.Identity.SameFileIdentity(promptIdentity)))
                {
                    ShowFailure(new InvalidDataException(UiLanguage.T(
                        "引擎程序在自动识别期间发生变化，已停止配置，请重试。",
                        "The engine executable changed during automatic channel detection. Setup stopped; try again.")),
                        SetupStage.Check, null, null);
                    return;
                }
                string selectedAfterDetect = rootBox == null ? target : rootBox.Text.Trim();
                if (!string.Equals(EngineChannelDetector.NormalizeRoot(selectedAfterDetect),
                    EngineChannelDetector.NormalizeRoot(target), StringComparison.OrdinalIgnoreCase))
                {
                    ShowFailure(new InvalidDataException(UiLanguage.T(
                        "配置目标目录在自动识别期间发生变化，已停止配置。请重新选择目录后再继续。",
                        "The setup target folder changed during automatic channel detection. Setup stopped; choose the folder again.")),
                        SetupStage.Check, null, null);
                    return;
                }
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
                if (missingReader)
                {
                    EngineChannelSnapshot missingChannel = EngineChannelDetector.Detect(target, false);
                    if (!missingChannel.OfficialAuthenticated)
                    {
                        UiPrompt.Show(this,
                            UiLanguage.T(
                                "缺少 tools/model_file.py，无法自动补齐。\n" +
                                "为避免跨渠道覆盖，请从原发布页或对应本地 ZIP 补齐。",
                                "tools/model_file.py is missing and cannot be auto-restored.\n" +
                                "To avoid cross-channel overwrite, restore it from the original release or matching local ZIP."),
                            UiLanguage.T("配置 Basalt", "Basalt Setup"),
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                }
                await InstallOnlineAsync(resume);
                return;
            }
            if (installing)
            {
                return;
            }

            EngineFileIdentity expectedPrepareIdentity =
                preChannel != null && preChannel.Identity != null && preChannel.Identity.Exists
                    ? preChannel.Identity : EngineFileIdentity.Capture(RuntimeLayout.Engine(target));
            if (!resume && !extractedLocal)
            {
                DialogResult answer = UiPrompt.Show(this,
                    UiLanguage.T(
                        "将检查并配置 Python、依赖和 CUDA。\n" +
                        "环境不兼容时会新建独立环境（可能下载数百 MB）；修复失败会还原，模型和配置保持不变。",
                        "Checks and configures Python, dependencies and CUDA.\n" +
                        "An incompatible environment is rebuilt separately (may download a few hundred MB); failed repairs roll back. Models and settings stay unchanged."),
                    UiLanguage.T("配置 Basalt 环境", "Configure Basalt runtime"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return;
            }

            // Re-check immediately before any runtime work: the user may have
            // switched the folder or replaced the executable while a prompt
            // was open, and a channel conflict must never reach Prepare.
            string selectedNow = rootBox == null ? target : rootBox.Text.Trim();
            if (!string.Equals(EngineChannelDetector.NormalizeRoot(selectedNow),
                EngineChannelDetector.NormalizeRoot(target), StringComparison.OrdinalIgnoreCase))
            {
                ShowFailure(new InvalidDataException(UiLanguage.T(
                    "配置目标目录在选择期间发生变化，已停止环境准备，未改动目录内文件与渠道偏好。",
                    "The setup target folder changed before runtime setup. Prepare stopped without changing files or channel preferences.")),
                    SetupStage.Check, null, null);
                return;
            }
            EngineChannelSnapshot latestChannel = EngineChannelDetector.Detect(target, false);
            if (latestChannel.State == EngineChannelState.Conflict)
            {
                ShowFailure(new InvalidDataException(
                    ChannelConflictMessage(latestChannel.ConflictReason, true)),
                    SetupStage.Check, null, null);
                return;
            }
            if (expectedPrepareIdentity != null && expectedPrepareIdentity.Exists &&
                (!latestChannel.HasEngine || !latestChannel.Identity.SameFileIdentity(expectedPrepareIdentity)))
            {
                ShowFailure(new InvalidDataException(UiLanguage.T(
                    "引擎程序在环境准备前发生变化，已停止配置，未改动目录内文件与渠道偏好。请重试。",
                    "The engine executable changed before runtime setup. Prepare stopped without changing files or channel preferences; try again.")),
                    SetupStage.Check, null, null);
                return;
            }

            string activeEnvironmentRoot = EngineChannelDetector.NormalizeRoot(target);
            EngineFileIdentity activeEnvironmentIdentity = latestChannel.Identity;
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
                    Action<SetupProgressUpdate> dependencyProgress =
                        delegate(SetupProgressUpdate update) { PostSetupUpdate(update); };
                    CancellationToken token = operation == null ? CancellationToken.None : operation.Token;
                    if (EnvironmentPrepareOverride != null)
                    {
                        return EnvironmentPrepareOverride(target, target, dependencyProgress, token);
                    }
                    return RuntimeEnvironment.Prepare(target, target, dependencyProgress, token);
                });
                // Re-verify the channel once the runtime can launch basalt.exe:
                // a clean-machine loader failure was deferred during extraction.
                EngineChannelSnapshot postChannel = await Task.Run(
                    () => EngineChannelDetector.Detect(target, true));
                if (postChannel.State == EngineChannelState.Conflict)
                {
                    throw new InvalidDataException(
                        ChannelConflictMessage(postChannel.ConflictReason, false));
                }
                if (!postChannel.ProbeAttempted || !postChannel.ProbeSucceeded ||
                    string.IsNullOrWhiteSpace(postChannel.ProbeVersion))
                {
                    string reason = string.IsNullOrWhiteSpace(postChannel.ProbeFailure)
                        ? "未输出可用版本" : postChannel.ProbeFailure;
                    throw new InvalidDataException(UiLanguage.T(
                        "环境配置后运行验证未通过：" + reason +
                        "。已保留原目录与选择，未显示“环境已就绪”。",
                        "Runtime verification after environment setup failed: " + reason +
                        ". The original folder and selection are kept; setup is not marked ready."));
                }
                if (preChannel != null && preChannel.State == EngineChannelState.Confirmed &&
                    (postChannel.State != EngineChannelState.Confirmed ||
                     postChannel.Kind != preChannel.Kind))
                {
                    throw new InvalidDataException(UiLanguage.T(
                        "环境配置后渠道与配置前不一致（" + postChannel.LabelZh +
                        "）。已保留原目录与选择，未显示“环境已就绪”。",
                        "Engine channel changed after runtime setup (" + postChannel.LabelEn +
                        "). The folder and selection are kept; setup is not marked ready."));
                }
                if (!string.Equals(postChannel.Root, activeEnvironmentRoot,
                    StringComparison.OrdinalIgnoreCase) || activeEnvironmentIdentity == null ||
                    !activeEnvironmentIdentity.Exists || !postChannel.HasEngine ||
                    !postChannel.Identity.SameFileIdentity(activeEnvironmentIdentity))
                {
                    throw new InvalidDataException(UiLanguage.T(
                        "环境配置后复验发现目标目录或引擎程序与本次操作开始时不一致，已保留目录与选择，未显示“环境已就绪”。",
                        "Post-setup verification found that the target folder or engine executable no longer matches the start of this operation. The folder and selection are kept; setup is not marked ready."));
                }
                bool channelIdentitySaved = false;
                if (postChannel.State == EngineChannelState.Confirmed && postChannel.IsCommunity)
                {
                    string persistZh, persistEn;
                    if (!EngineChannelDetector.PersistConfirmedProbeVersion(postChannel,
                        activeEnvironmentIdentity, activeEnvironmentRoot,
                        out persistZh, out persistEn))
                    {
                        string detailZh = string.IsNullOrWhiteSpace(persistZh)
                            ? "无法写入渠道确认偏好" : persistZh;
                        string detailEn = string.IsNullOrWhiteSpace(persistEn)
                            ? "Could not write the channel confirmation preference." : persistEn;
                        throw new InvalidDataException(UiLanguage.T(
                            "运行验证成功，但保存已确认的引擎版本失败：" + detailZh +
                            "。已保留原目录与选择，未显示“环境已就绪”。",
                            "Runtime verification succeeded, but saving the confirmed engine version failed: " +
                            detailEn + " The folder and selection are kept; setup is not marked ready."));
                    }
                    channelIdentitySaved = true;
                }
                else if (postChannel.ProbeSucceeded &&
                    (OfficialEngineRecovery.IsLegacyOfficialUpdatable(postChannel) ||
                     (postChannel.State == EngineChannelState.Confirmed && postChannel.IsOfficial &&
                      !postChannel.OfficialAuthenticated)))
                {
                    string autoZh, autoEn;
                    if (EngineChannelDetector.AutoPersistChannel(postChannel, out autoZh, out autoEn))
                    {
                        channelIdentitySaved = true;
                    }
                }
                if (channelIdentitySaved)
                {
                    WizardReidentifiedEngine = true;
                    EngineCapabilities.Invalidate(target);
                    GpuInfo.Invalidate();
                }
                pausedEnvironmentRoot = null;
                pausedEnvironmentIdentity = null;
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
                    pausedEnvironmentRoot = null;
                    pausedEnvironmentIdentity = null;
                    CompleteCancel();
                }
                else if (installPaused)
                {
                    pausedEnvironmentRoot = activeEnvironmentRoot;
                    pausedEnvironmentIdentity = activeEnvironmentIdentity;
                    ShowPausedState();
                }
                else
                {
                    pausedEnvironmentRoot = null;
                    pausedEnvironmentIdentity = null;
                    ShowFailure(new OperationCanceledException("环境配置已取消。"),
                        SetupStage.Check, null, null);
                }
            }
            catch (Exception ex)
            {
                pausedEnvironmentRoot = null;
                pausedEnvironmentIdentity = null;
                ShowFailure(ex, SetupStage.Check, null, null);
            }
            finally
            {
                installing = false;
                if (!installPaused) SetInstalling(false);
                if (!installPaused)
                {
                    pausedEnvironmentRoot = null;
                    pausedEnvironmentIdentity = null;
                }
                InvalidateRuntimeStatusCache();
                RefreshEnvironmentCore(true, true, false);
                RefreshModelChoices();
            }
        }

        private static string ChannelConflictMessage(string reason, bool beforePrepare)
        {
            reason = string.IsNullOrWhiteSpace(reason)
                ? "检测到互相矛盾的渠道证据" : reason.Trim();
            if (beforePrepare)
            {
                return UiLanguage.T(
                    "检测到引擎渠道冲突：" + reason +
                    "。已停止配置，未启动环境准备，也未改动目录内文件与渠道偏好。请先处理来源记录、目录标记或程序输出之间的矛盾。",
                    "Engine channel conflict detected: " + reason +
                    ". Setup stopped before runtime preparation; folder files and channel preferences were not changed. Resolve the conflict between source records, markers or program output.");
            }
            return UiLanguage.T(
                "环境配置后复验发现引擎渠道冲突：" + reason +
                "。已停止配置并保留当前目录与选择；环境准备阶段可能已经创建或调整 Python/CUDA 运行环境。",
                "Channel conflict found after environment setup: " + reason +
                ". Setup stopped and the folder and selection are kept; runtime preparation may already have created or adjusted the Python/CUDA environment.");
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
            if (OfflineMode.IsEnabled)
            {
                UiPrompt.Show(this,
                    UiLanguage.T(
                        "当前已开启离线模式，无法在线下载引擎或运行环境。\n请使用“导入离线部署包”，或选择已包含完整环境的本地目录。",
                        "Offline mode is enabled; online engine/runtime installation is disabled.\nUse Import offline bundle or select an existing local runtime directory."),
                    UiLanguage.T("离线模式", "Offline mode"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string target = ResolveInstallTarget();
            if (string.IsNullOrWhiteSpace(target))
            {
                return;
            }
            if (PortOpen())
            {
                UiPrompt.Show(this,
                    "端口 " + ServerEndpoint.Port + " 上已有程序在监听。\n如果这是正在运行的 Basalt，请先在主窗口点“停止服务”；否则请先关闭占用该端口的程序，再回来在线安装或更新。",
                    "配置 Basalt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (resume && pausedInstallKind == 3 && pinnedCommunityInstall != null)
            {
                string resumeReasonZh, resumeReasonEn;
                if (!CommunityResumeAllowed(pinnedCommunityInstall, target, pinnedCommunityTarget,
                    out resumeReasonZh, out resumeReasonEn))
                {
                    installPaused = false;
                    pinnedCommunityInstall = null;
                    RestoreEnvironmentActions();
                    UiPrompt.Show(this,
                        UiLanguage.T("暂停期间的社区安装目标或固定版本资产已变化，已停止恢复。\n请重新选择渠道；已有文件和偏好不会被改动。",
                            "The community install target or pinned release changed while paused, so resume stopped. Choose the channel again; existing files and preferences stay untouched."),
                        UiLanguage.T("配置 Basalt · 社区渠道", "Basalt Setup · Community channel"),
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                await InstallCommunityOnlineAsync(pinnedCommunityInstall, target, true);
                return;
            }

            bool rootTarget = RuntimeLayout.IsRoot(target);
            if (rootTarget)
            {
                EngineChannelSnapshot existing = EngineChannelDetector.Detect(target, true);
                EngineUpdatePolicy existingPolicy = EngineChannelDetector.PolicyFor(existing);
                if (!existingPolicy.AllowOfficialRepair)
                {
                    if (!resume)
                    {
                        UiPrompt.Show(this,
                            UiLanguage.T(existingPolicy.ReasonZh, existingPolicy.ReasonEn) + "\n\n" +
                            UiLanguage.T(existingPolicy.MigrationZh, existingPolicy.MigrationEn),
                            UiLanguage.T("配置 Basalt · 渠道隔离", "Basalt Setup · Channel isolation"),
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    RestoreEnvironmentActions();
                    return;
                }
            }
            else
            {
                if (!EngineChannelDetector.IsProvisionTargetClean(target))
                {
                    if (!resume)
                    {
                        UiPrompt.Show(this,
                            UiLanguage.T(
                                "所选目录非空且没有完整引擎。在线安装只写入空目录；请选择空目录、已有 Basalt 目录，或使用“导入本地 Basalt.zip”。",
                                "The folder is not empty and has no complete engine. Online setup only writes into an empty folder; choose an empty folder, an existing Basalt folder, or Import local Basalt.zip."),
                            UiLanguage.T("配置 Basalt · 空目录要求", "Basalt Setup · Empty folder required"),
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    RestoreEnvironmentActions();
                    return;
                }
                if (!resume)
                {
                    IList<GpuReading> gpus = null;
                    try { gpus = GpuInfo.Read(); } catch { }
                    string preferredPrimaryUuid = GpuInfo.ReadPreferredPrimaryUuid();
                    EngineChannelKind choice = EngineChannelChoiceForm.Ask(this, target, gpus,
                        WindowsArchitecture.CurrentOs, preferredPrimaryUuid);
                    if (choice == EngineChannelKind.Unknown)
                    {
                        RestoreEnvironmentActions();
                        return;
                    }
                    if (!EngineGpuRecommendation.IsChannelCompatible(gpus, WindowsArchitecture.CurrentOs,
                            preferredPrimaryUuid, choice))
                    {
                        string warning = choice == EngineChannelKind.OfficialBlackwell
                            ? UiLanguage.T(
                                "当前显卡可能不兼容官方 Basalt。\n仍继续配置吗？启动时若主卡不兼容会拒绝启动。",
                                "The current GPU may not support official Basalt.\nContinue setup? Launch preflight still checks GPU compatibility.")
                            : UiLanguage.T(
                                "当前显卡可能不兼容 " + EngineChannelSnapshot.KindLabel(choice) + "。\n仍继续配置吗？启动时若主卡不兼容会拒绝启动。",
                                "The current GPU may not support " + EngineChannelSnapshot.KindLabel(choice) + ".\nContinue setup? Launch preflight still checks GPU compatibility.");
                        if (UiPrompt.Show(this, warning,
                                UiLanguage.T("配置 Basalt · 显卡提示", "Basalt Setup · GPU notice"),
                                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                        {
                            RestoreEnvironmentActions();
                            return;
                        }
                    }
                    if (choice != EngineChannelKind.OfficialBlackwell)
                    {
                        CommunityEngineRelease community = CommunityEngineCatalog.Find(choice);
                        if (community == null ||
                            !CommunityEngineCatalog.IsOnlineAllowed(choice, WindowsArchitecture.CurrentOs))
                        {
                            UiPrompt.Show(this,
                                UiLanguage.T(
                                    "当前系统架构或固定来源表不支持该社区渠道的在线下载（社区 Windows 资产仅提供已核验的 x64 固定版本）。\n请改用本地 ZIP 导入，或选择官方 Basalt。",
                                    "Online download for this community channel is unavailable on this architecture or has no verified pinned release (community Windows assets are verified x64 only).\nImport a local ZIP or choose official Basalt instead."),
                                UiLanguage.T("配置 Basalt · 社区渠道", "Basalt Setup · Community channel"),
                                MessageBoxButtons.OK, MessageBoxIcon.Information);
                            RestoreEnvironmentActions();
                            return;
                        }
                        if (string.IsNullOrWhiteSpace(community.CustomDownloadUrl))
                        {
                            progressPanel.ShowContent(
                                UiLanguage.T("正在读取社区最新版本", "Checking latest community release"),
                                UiLanguage.T("连接 GitHub 发布页", "Connecting to GitHub Releases"),
                                null, null, null, false, false, false);
                            ShowInlineProgress(
                                UiLanguage.T("正在读取社区最新版本", "Checking latest community release"),
                                UiLanguage.T("连接 GitHub 发布页", "Connecting to GitHub Releases"),
                                null, null, false, false);
                            try
                            {
                                CommunityEngineRelease latest = await Task.Run(
                                    () => CommunityUpdates.Latest(choice, CancellationToken.None));
                                if (latest != null && !string.IsNullOrWhiteSpace(latest.Sha256))
                                {
                                    community = latest;
                                }
                            }
                            catch (Exception ex)
                            {
                                DiagnosticsLog.Warn(DiagnosticsArea.Update, "读取社区最新版本",
                                    EngineChannelSnapshot.KindLabel(choice),
                                    "已回退到内置版本 " + community.Tag + "：" + ex.Message,
                                    ex.ToString());
                            }
                        }
                        string sizeText = community.Size > 0
                            ? " · " + Math.Round(community.Size / 1048576.0, 1) + " MB"
                            : "";
                        DialogResult communityConfirm = UiPrompt.Show(this,
                            UiLanguage.T(
                                "即将在线下载第三方社区引擎：\n" +
                                EngineChannelSnapshot.KindLabel(choice) + " · " + community.Author +
                                "\n仓库：" + community.RepositoryUrl +
                                "\n版本：" + community.Tag + sizeText +
                                "\n安装前校验 SHA-256，配置后支持自动检查并在线更新该社区版本（不受官方签名保护）。",
                                "About to download a third-party community engine:\n" +
                                EngineChannelSnapshot.KindLabel(choice) + " · " + community.Author +
                                "\nRepo: " + community.RepositoryUrl +
                                "\nVersion: " + community.Tag + sizeText +
                                "\nVerified with SHA-256 before install; supports automatic update checks and online updates for this channel (not covered by the official signature)."),
                            UiLanguage.T("配置 Basalt · 社区引擎", "Basalt Setup · Community engine"),
                            MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                        if (communityConfirm != DialogResult.Yes)
                        {
                            RestoreEnvironmentActions();
                            return;
                        }
                        await InstallCommunityOnlineAsync(community, target, false);
                        return;
                    }
                }
            }

            installTarget = target;
            lastFailureHeader = "";
            currentEnginePercent = 0;
            tracker = null;
            progressPanel.ShowContent("正在读取最新版本", "连接 GitHub 发布页", null, null,
                null, false, false, false);
            ShowInlineProgress("正在读取最新版本", "连接 GitHub 发布页", null, null, false, false);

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
                string confirmAction = isUpdate ? "更新" : "安装";
                DialogResult answer = UiPrompt.Show(this,
                    UiLanguage.T(
                        "安装到：" + target + "\n" +
                        "仅写入引擎文件，不改动模型和现有配置。\n" +
                        "检查 Python / CUDA，仅下载缺失组件（首次约数百 MB）。",
                        "Install to: " + target + "\n" +
                        "Only engine files are written; models and existing settings stay untouched.\n" +
                        "Checks Python / CUDA and downloads only missing components (a few hundred MB on first run)."),
                    UiLanguage.T(confirmAction + " Basalt " + release.Tag + "？",
                        (isUpdate ? "Update" : "Install") + " Basalt " + release.Tag + "?"),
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
                    () => BasaltUpdater.PrepareForChannel(release.Tag, progress, target, dependencyProgress,
                        setupOperation == null ? CancellationToken.None : setupOperation.Token,
                        isUpdate ? EngineWriteKind.OfficialRepair : EngineWriteKind.OnlineProvision));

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
                WizardReidentifiedEngine = true;
                EngineCapabilities.Invalidate(target);
                GpuInfo.Invalidate();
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
                RefreshEnvironmentCore(true, true, false);
            }
        }

        /// <summary>
        /// A paused community download may resume only when the fixed catalog
        /// entry, pinned target directory and empty target still match. Any
        /// drift rejects resume without touching existing files.
        /// </summary>
        internal static bool CommunityResumeAllowed(CommunityEngineRelease pinned,
            string target, string pinnedTarget, out string reasonZh, out string reasonEn)
        {
            reasonZh = "";
            reasonEn = "";
            if (pinned == null)
            {
                reasonZh = "缺少暂停的社区安装记录。";
                reasonEn = "No paused community installation record.";
                return false;
            }
            CommunityEngineRelease currentPinned = CommunityEngineCatalog.Find(pinned.Channel);
            bool validPinned = currentPinned != null && (
                SameCommunityRelease(currentPinned, pinned) ||
                (string.IsNullOrWhiteSpace(currentPinned.CustomDownloadUrl) &&
                 string.IsNullOrWhiteSpace(pinned.CustomDownloadUrl) &&
                 string.Equals(currentPinned.RepositoryUrl, pinned.RepositoryUrl, StringComparison.OrdinalIgnoreCase) &&
                 !string.IsNullOrWhiteSpace(pinned.Tag) &&
                 !string.IsNullOrWhiteSpace(pinned.AssetName) &&
                 pinned.Sha256 != null && pinned.Sha256.Length == 64 &&
                 CommunityEngineCatalog.IsAllowedDownloadUrl(pinned, pinned.DownloadUrl)));
            if (!validPinned)
            {
                reasonZh = "暂停期间的社区版本资产或来源已变化，已停止恢复。";
                reasonEn = "The community release or source changed while paused, so resume stopped.";
                return false;
            }
            if (!string.Equals(EngineChannelDetector.NormalizeRoot(target),
                    EngineChannelDetector.NormalizeRoot(pinnedTarget),
                    StringComparison.OrdinalIgnoreCase))
            {
                reasonZh = "暂停后目标目录已切换，已停止恢复。";
                reasonEn = "The target folder changed after pause, so resume stopped.";
                return false;
            }
            if (!EngineChannelDetector.IsProvisionTargetClean(target))
            {
                reasonZh = "暂停后目标目录已非空，已停止恢复且不覆盖已有文件。";
                reasonEn = "The target folder is no longer empty; resume stopped without overwriting files.";
                return false;
            }
            return true;
        }

        private static bool SameCommunityRelease(CommunityEngineRelease left, CommunityEngineRelease right)
        {
            if (left == null || right == null) return false;
            return left.Channel == right.Channel &&
                string.Equals(left.RepositoryUrl, right.RepositoryUrl, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(left.Tag, right.Tag, StringComparison.Ordinal) &&
                string.Equals(left.AssetName, right.AssetName, StringComparison.Ordinal) &&
                left.Size == right.Size &&
                string.Equals(left.Sha256, right.Sha256, StringComparison.OrdinalIgnoreCase);
        }

        private static void DeleteCommunityDownloadArtifacts(string zipPath)
        {
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
            try { if (File.Exists(zipPath + ".part")) File.Delete(zipPath + ".part"); } catch { }
            try { if (File.Exists(zipPath + ".part.meta")) File.Delete(zipPath + ".part.meta"); } catch { }
        }

        private async Task InstallCommunityOnlineAsync(CommunityEngineRelease release, string target, bool resume)
        {
            if (installing) return;
            if (release == null) return;
            pinnedCommunityInstall = release;
            pinnedCommunityTarget = target;
            installTarget = target;
            pausedInstallKind = 3;
            lastFailureHeader = "";
            currentEnginePercent = 0;
            tracker = null;
            string createdRoot = null;
            var installed = new List<string>();
            bool committed = false;
            string zipPath = Path.Combine(Path.GetTempPath(), "BasaltCommunity",
                release.Channel.ToString(),
                release.Sha256.Substring(0, Math.Min(16, release.Sha256.Length)) + "-" + release.AssetName);
            BeginInstall(0, 100);
            ShowInlineProgress("正在下载社区引擎 " + release.Tag + " · 0%",
                "固定来源 " + release.Author + " · SHA-256 完整性校验", null, 0, false, true);
            currentEnginePercent = 0;
            var monitor = new DownloadSpeedMonitor();
            try
            {
                if (!CommunityEngineCatalog.IsOnlineAllowed(release.Channel, WindowsArchitecture.CurrentOs))
                {
                    throw new InvalidOperationException(UiLanguage.T(
                        "当前系统架构不支持该社区渠道的 Windows x64 固定版本在线下载。",
                        "This architecture does not support online download of this pinned Windows x64 community release."));
                }
                if (!EngineChannelDetector.IsProvisionTargetClean(target))
                {
                    throw new InvalidOperationException(UiLanguage.T(
                        "目标目录已不再为空，已中止社区渠道安装；不会覆盖任何已有文件。",
                        "The target folder is no longer empty; community setup stopped without overwriting anything."));
                }
                Directory.CreateDirectory(target);

                SetupOperation operation = setupOperation;
                CancellationToken cancelToken = operation == null ? CancellationToken.None : operation.Token;
                monitor.Reset(0);
                string downloadUrl = release.DownloadUrl;
                if (!CommunityEngineCatalog.IsAllowedDownloadUrl(release, downloadUrl))
                {
                    throw new InvalidOperationException(UiLanguage.T("社区下载地址不在固定来源表内。",
                        "Community download URL is not in the pinned source table."));
                }
                Action<DownloadTick> tick = delegate(DownloadTick tickInfo)
                {
                    if (tickInfo == null || IsDisposed) return;
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            if (committingEngine || installPaused || installCanceled) return;
                            monitor.Report(tickInfo.Received);
                            int mapped = tickInfo.Total > 0
                                ? (int)Math.Round(Math.Min(100.0, tickInfo.Received * 100.0 / tickInfo.Total) * 0.42)
                                : 0;
                            currentEnginePercent = Math.Max(currentEnginePercent, mapped);
                            string detail = "社区资产 " + release.AssetName + " · " +
                                SetupFormat.Bytes(tickInfo.Received) +
                                (tickInfo.Total > 0 ? " / " + SetupFormat.Bytes(tickInfo.Total) : "") +
                                " · 作者 " + release.Author;
                            progressPanel.ShowContent("正在下载社区引擎 " + release.Tag + "　约 " + mapped + "%",
                                detail, null, null, mapped, false, false, false);
                            ShowInlineProgress("正在下载社区引擎 " + release.Tag + " · " + mapped + "%",
                                detail, null, mapped, false, true);
                        }));
                    }
                    catch
                    {
                    }
                };
                DownloadOutcome outcome = await Task.Run(delegate
                {
                    return FileDownloader.Download(
                        new List<DownloadEndpoint>
                        {
                            new DownloadEndpoint("GitHub · " + release.Author, downloadUrl, false)
                        },
                        zipPath, release.Sha256, release.Size, cancelToken, tick,
                        delegate(string path)
                        {
                            try
                            {
                                var info = new FileInfo(path);
                                if (release.Size > 0 && info.Length != release.Size) return false;
                                string digest = EngineFileIdentity.HashFile(path);
                                return string.Equals(digest, release.Sha256, StringComparison.OrdinalIgnoreCase);
                            }
                            catch
                            {
                                return false;
                            }
                        });
                });
                cancelToken.ThrowIfCancellationRequested();
                if (outcome == null || string.IsNullOrWhiteSpace(outcome.Path) ||
                    !File.Exists(outcome.Path))
                {
                    throw new InvalidDataException(UiLanguage.T("社区安装包下载未完成。",
                        "Community package download did not complete."));
                }
                string digestCheck = EngineFileIdentity.HashFile(zipPath);
                if (!string.Equals(digestCheck, release.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(UiLanguage.T(
                        "社区安装包 SHA-256 校验失败，已拒绝解压与运行。",
                        "Community package SHA-256 verification failed; extraction and execution were refused."));
                }

                ShowInlineProgress("正在校验社区安装包 · 48%", release.AssetName, null, 48, false, false);
                LocalBasaltPackage package = LocalBasaltPackage.Find(zipPath);
                if (package == null)
                {
                    throw new InvalidDataException(UiLanguage.T(
                        "社区安装包结构校验失败：" + LocalBasaltPackage.LastRejectReason,
                        "Community package structure check failed: " + LocalBasaltPackage.LastRejectReason));
                }
                if (!EngineChannelDetector.IsProvisionTargetClean(target))
                {
                    throw new InvalidOperationException(UiLanguage.T(
                        "目标目录已不再为空，已中止社区渠道安装；不会覆盖任何已有文件。",
                        "The target folder is no longer empty; community setup stopped without overwriting anything."));
                }
                var preExistingEntries = new HashSet<string>(
                    Directory.GetFileSystemEntries(target), StringComparer.OrdinalIgnoreCase);
                string installedRoot = await Task.Run(() => package.Extract(target));
                cancelToken.ThrowIfCancellationRequested();

                // Static channel check before any process probe: on a clean
                // Windows machine without CUDA 13 runtime basalt.exe cannot
                // start yet, so the pinned source record is written first and
                // runtime verification runs after Python/CUDA setup.
                ShowInlineProgress("正在校验社区引擎文件 · 52%", installedRoot, null, 52, false, false);
                EngineChannelSnapshot snapshot = await Task.Run(
                    () => EngineChannelDetector.Detect(installedRoot,
                        new EngineDetectionOptions { AllowProbe = false, HintName = release.AssetName }));
                if (snapshot.State == EngineChannelState.Conflict ||
                    (snapshot.HintKind != EngineChannelKind.Unknown &&
                     snapshot.HintKind != release.Channel) ||
                    (snapshot.State == EngineChannelState.Confirmed &&
                     snapshot.Kind != release.Channel))
                {
                    string detail = snapshot.ConflictReason.Length > 0
                        ? snapshot.ConflictReason : snapshot.LabelZh;
                    throw new InvalidDataException(UiLanguage.T(
                        "社区安装包与固定来源存在渠道冲突（检测：" + detail + "），已停止安装并清理本次安装的文件。",
                        "The community package conflicts with the pinned channel (" + detail +
                        "); setup stopped and newly installed files were removed."));
                }
                EngineFileIdentity identity = EngineFileIdentity.Capture(RuntimeLayout.Engine(installedRoot));
                if (!identity.Exists || string.IsNullOrWhiteSpace(identity.Sha256))
                {
                    throw new InvalidDataException(UiLanguage.T("社区安装包缺少 basalt.exe。",
                        "Community package is missing basalt.exe."));
                }
                EngineChannelDetector.WriteSourceRecord(installedRoot, release.Channel, identity,
                    release.Tag, release.RepositoryUrl, release.Tag, release.AssetName, release.Sha256);

                // Extract commits directly into target; track only entries added
                // by this installation so rollback never removes user data.
                cancelToken.ThrowIfCancellationRequested();
                string runtime = RuntimeEnvironment.RuntimeRoot(target);
                if (!Directory.Exists(runtime))
                {
                    Directory.CreateDirectory(runtime);
                }
                foreach (string item in Directory.GetFileSystemEntries(target))
                {
                    if (!preExistingEntries.Contains(Path.GetFullPath(item))) installed.Add(item);
                }
                string selector = Path.Combine(target, RuntimeEnvironment.Selector);
                if (!File.Exists(selector)) installed.Add(selector);

                ShowInlineProgress("正在配置 Python 与 CUDA 环境 · 55%",
                    "社区引擎 " + EngineChannelSnapshot.KindLabel(release.Channel) + " " + release.Tag,
                    null, 55, false, false);
                Action<SetupProgressUpdate> dependencyProgress = delegate(SetupProgressUpdate update)
                {
                    PostSetupUpdate(update);
                };
                string python = await Task.Run(delegate
                {
                    if (CommunityRuntimePrepareOverride != null)
                    {
                        return CommunityRuntimePrepareOverride(target, dependencyProgress, cancelToken);
                    }
                    return RuntimeEnvironment.Prepare(target, target, dependencyProgress, cancelToken);
                });
                cancelToken.ThrowIfCancellationRequested();

                // Runtime verification after Python/CUDA setup: a plain
                // numeric "0.8.0" from Basalt-Ada is valid because the pinned
                // source record is the channel evidence; only a launch failure
                // or a conflicting channel aborts and cleans the new folder.
                ShowInlineProgress("正在复验社区引擎渠道与版本 · 88%", target, null, 88, false, false);
                EngineChannelSnapshot verified = await Task.Run(
                    () => EngineChannelDetector.Detect(target,
                        new EngineDetectionOptions { AllowProbe = true, HintName = release.AssetName }));
                if (verified.State == EngineChannelState.Conflict ||
                    verified.State != EngineChannelState.Confirmed ||
                    verified.Kind != release.Channel ||
                    !verified.ProbeAttempted || !verified.ProbeSucceeded ||
                    string.IsNullOrWhiteSpace(verified.ProbeVersion) ||
                    (verified.ProbeOutputChannels.Count > 0 &&
                     !verified.ProbeOutputChannels.Contains(release.Channel)))
                {
                    string detail = verified.State == EngineChannelState.Conflict
                        ? "渠道冲突：" + verified.ConflictReason
                        : (verified.ConflictReason.Length > 0 ? verified.ConflictReason
                        : (verified.ProbeFailure.Length > 0 ? verified.ProbeFailure
                        : (verified.State == EngineChannelState.Confirmed && verified.Kind == release.Channel
                            ? "本次运行未返回可用版本" : verified.State + "/" + verified.Kind)));
                    throw new InvalidDataException(UiLanguage.T(
                        "环境就绪后复验社区引擎失败（检测：" + verified.LabelZh + " / " + detail +
                        "）。已停止安装。",
                        "Community engine verification after runtime setup failed (" + verified.LabelZh +
                        " / " + detail + "). Setup stopped."));
                }
                if (tracker != null) tracker.Complete();
                cancelToken.ThrowIfCancellationRequested();
                committed = true;
                rootBox.Text = target;
                WizardReidentifiedEngine = true;
                EngineCapabilities.Invalidate(target);
                GpuInfo.Invalidate();
                pinnedCommunityInstall = null;
                pinnedCommunityTarget = "";
                try { File.Delete(zipPath); } catch { }
                ShowCompleted("已配置 " + EngineChannelSnapshot.KindLabel(release.Channel) + " " + release.Tag,
                    "下一步：在“模型”里下载或选择本地模型，然后点“保存配置”。");
                lastInstallFailure = null;
                lastFailureHeader = "";
                DiagnosticsLog.Info(DiagnosticsArea.Environment, "在线安装社区引擎", "完成",
                    release.Channel + " " + release.Tag + " python=" + python);
                resultTimer.Start();
                RefreshEnvironment();
                RefreshModelChoices();
            }
            catch (OperationCanceledException)
            {
                if (!committed) RollbackCommunityInstall(createdRoot, installed);
                if (installPaused)
                {
                    ShowPausedState();
                }
                else if (installCanceled)
                {
                    DeleteCommunityDownloadArtifacts(zipPath);
                    pinnedCommunityInstall = null;
                    CompleteCancel();
                }
                else
                {
                    DeleteCommunityDownloadArtifacts(zipPath);
                    pinnedCommunityInstall = null;
                    ShowFailure(new OperationCanceledException(UiLanguage.T("社区引擎安装已取消。",
                        "Community engine setup was cancelled.")), SetupStage.Check, "下载社区引擎", null);
                }
            }
            catch (Exception ex)
            {
                if (!committed) RollbackCommunityInstall(createdRoot, installed);
                DeleteCommunityDownloadArtifacts(zipPath);
                pinnedCommunityInstall = null;
                ShowFailure(ex, SetupStage.Check, "下载社区引擎", null);
            }
            finally
            {
                committingEngine = false;
                installing = false;
                if (!installPaused) SetInstalling(false);
                InvalidateRuntimeStatusCache();
                RefreshEnvironmentCore(true, true, false);
            }
        }

        // Never delete the selected folder or enumerate it for cleanup.
        private static void RollbackCommunityInstall(string staging, List<string> installed)
        {
            if (staging != null) installed.Add(staging);
            foreach (string path in installed)
            {
                try
                {
                    if (Directory.Exists(path)) Directory.Delete(path, true);
                    else if (File.Exists(path)) File.Delete(path);
                }
                catch (Exception ex) { DiagnosticsLog.Info(DiagnosticsArea.Environment, "清理社区安装文件", path, ex.Message); }
            }
        }

        private int EnvironmentActionMode()
        {
            if (progressLabel != null && progressLabel.Visible) return 2;
            if (installButton != null && installButton.Visible) return 1;
            return 0;
        }

        private void BatchEnvironmentUi(Action update)
        {
            if (update == null) return;
            if (environmentCard != null && !environmentCard.IsDisposed)
            {
                int before = EnvironmentActionMode();
                UiPaint.Batch(environmentCard, update);
                int after = EnvironmentActionMode();
                if (before != after)
                {
                    // Actions and inline progress swap once per install or
                    // resolution; let the whole card arrive as one calm unit
                    // instead of flashing individual controls.
                    UiPageTransition.PlayEntrance(this, environmentCard,
                        UiMotion.StateMs);
                }
            }
            else
            {
                update();
            }
        }

        private void ShowInlineProgress(string header, string detail, string hint,
            int? percent, bool paused, bool pausable)
        {
            if (progressLabel == null) return;
            BatchEnvironmentUi(delegate
            {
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
                    ? DashboardPalette.Muted
                    : Color.FromArgb(224, 180, 114);
                progressBar.Visible = true;
                progressBar.ShowProgress(percent);
                inlinePauseButton.Visible = pausable;
                inlinePauseButton.Text = paused ? "继续" : "暂停";
                inlineCancelButton.Visible = !committingEngine;
            });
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
            BatchEnvironmentUi(delegate
            {
                ShowInlineProgress(header, snapshot.Detail, snapshot.Hint,
                    snapshot.BarPercent, false, pausable);
                inlinePauseButton.Visible = pausable;
                inlineCancelButton.Visible = !committingEngine;
            });
        }

        private void RestoreEnvironmentActions()
        {
            BatchEnvironmentUi(delegate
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
            });
        }

        private void BeginInstall(double offset, double span)
        {
            installing = true;
            installCompleted = false;
            installPaused = false;
            installCanceled = false;
            if (offlineOperationRegistration != null)
            {
                offlineOperationRegistration.Dispose();
                offlineOperationRegistration = null;
            }
            if (setupOperation != null)
            {
                setupOperation.Dispose();
            }
            setupOperation = new SetupOperation();
            offlineOperationRegistration = OfflineMode.RegisterActiveTask(
                "setup-wizard-install", setupOperation.TokenSource, null, true);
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
            BatchEnvironmentUi(delegate
            {
                installCompleted = true;
                ShowInlineProgress("配置完成 · 100%", detail, null, 100, false, false);
                TrayHost.Notify(UiLanguage.T("Basalt 环境配置已完成。", "Basalt setup completed."));
                progressBar.ShowProgress(100);
                inlinePauseButton.Visible = false;
                inlineCancelButton.Visible = false;
                progressLabel.ForeColor = Color.FromArgb(78, 211, 154);
                progressDetailLabel.ForeColor = DashboardPalette.Muted;
            });
        }

        private void ShowReleaseFailure(Exception ex)
        {
            InstallFailure failure = InstallFailureClassifier.Classify(ex, SetupStage.Check);
            failure.StageAction = "读取版本信息";
            lastInstallFailure = failure;
            lastInstallOperationId = DiagnosticsLog.LastOperationId;
            lastFailureHeader = "失败于读取版本信息";
            DiagnosticsLog.Error(DiagnosticsArea.Environment, "在线安装", "读取版本",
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
            if (FailureReportOverride != null)
            {
                FailureReportOverride(ex, failure.PopupText ?? "", header);
                RestoreEnvironmentActions();
                return;
            }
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
                    UiPrompt.Show(this, "这个路径是文件，不是目录。", "配置 Basalt",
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
                        if (entries > 0 && !EngineChannelDetector.IsProvisionTargetClean(target))
                        {
                            DialogResult answer = UiPrompt.Show(this,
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
            if (downloadModelButton != null) downloadModelButton.Enabled = !value;
            if (openRootButton != null) openRootButton.Enabled = !value;
            if (modelSelect != null) modelSelect.Enabled = !value;
            if (value)
            {
                ++environmentGeneration;
                InvalidateRuntimeStatusCache();
            }
            if (finishButton != null) finishButton.Enabled = !value && !installPaused;
            if (rootBox != null) rootBox.ReadOnly = value;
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

        private static void SetPendingStatus(Label label, string text)
        {
            if (label == null)
            {
                return;
            }
            label.Text = "○ " + text;
            label.ForeColor = Color.FromArgb(150, 162, 176);
        }

        private void MarkEnvironmentChecking()
        {
            if (venvStatus != null)
            {
                venvStatus.Text = UiLanguage.T("正在检查环境…", "Checking runtime…");
                venvStatus.ForeColor = Color.FromArgb(150, 162, 176);
            }
            SetPendingStatus(cudaStatus, UiLanguage.T("CUDA 运行库", "CUDA runtime"));
            SetPendingStatus(engineStatus, UiLanguage.T("引擎核心", "Engine"));
        }

        private void StartAutomaticEnvironmentCheck()
        {
            if (IsDisposed || Disposing || installing || installPaused || rootBox == null) return;
            string root = EffectiveRootDirectory(rootBox.Text.Trim());
            if (string.IsNullOrWhiteSpace(root) || !RuntimeLayout.IsRoot(root)) return;
            RuntimeEnvironmentStatus cached;
            int age;
            if (TryGetRuntimeStatusCache(root, out cached, out age)) return;
            if (!File.Exists(RuntimeEnvironment.Python(root))) return;
            int generation = ++environmentGeneration;
            MarkEnvironmentChecking();
            CheckEnvironmentAsync(root, generation, false);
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
            UiPrompt.Show(this,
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
            return FindManualSetupGuide(AppDomain.CurrentDomain.BaseDirectory);
        }

        internal static string FindManualSetupGuide(string baseDir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(baseDir))
                {
                    return null;
                }
                // New installed layout wins; old root copies are only fallbacks
                // so an older guide.html left by an upgrade cannot shadow Docs.
                string installedDocs = Path.Combine(baseDir, "Docs", "guide.html");
                if (File.Exists(installedDocs))
                {
                    return installedDocs;
                }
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
                    if (OfflineMode.IsEnabled)
                    {
                        error = OfflineMode.DisabledNoticeText();
                        return false;
                    }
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
                    UiPrompt.Show(this, "目录不存在。", "配置 Basalt",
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
            int w, int h, bool external = true)
        {
            var label = new ExternalLinkLabel();
            label.External = external;
            label.Location = new Point(x, y);
            label.Size = new Size(w, h);
            label.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Regular, GraphicsUnit.Point);
            label.ForeColor = Color.FromArgb(147, 197, 243);
            label.Text = text;
            label.UseMnemonic = false;
            parent.Controls.Add(label);
            return label;
        }

        private Label AddStatus(Control parent, string text, int x, int y, int w)
        {
            Label label = AddLabel(parent, text, x, y, w, 18, 7.3F,
                DashboardPalette.Muted, false);
            label.AutoEllipsis = true;
            return label;
        }

        private void AddStep(Control parent, string number, int x, int y)
        {
            Label label = AddLabel(parent, number, x, y, 24, 24, 12F,
                DashboardPalette.Accent, true);
            label.TextAlign = ContentAlignment.MiddleCenter;
        }

        private FlatButton MakeButton(string text, int x, int y, int w, int h, bool accent)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(w, h);
            button.B3Variant = accent ? B3ButtonVariant.Primary : B3ButtonVariant.Secondary;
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
            // Same rule as other hosted pages: keep the window-anchored
            // glow continuous instead of painting a page-sized flat block
            // with a dialog-centered glow. Standalone display still falls
            // back to dialog glow inside PaintSurface.
            B3Backdrop.PaintSurface(e.Graphics, this, DashboardPalette.WorkspaceBack);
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

        private void OnWizardOfflineModeChanged(bool isOffline)
        {
            if (IsDisposed || Disposing) return;
            try
            {
                if (InvokeRequired)
                {
                    BeginInvoke(new Action(delegate { ApplyOfflineButtonsState(isOffline); }));
                }
                else
                {
                    ApplyOfflineButtonsState(isOffline);
                }
            }
            catch
            {
            }
        }

        private void ApplyOfflineButtonsState(bool isOffline)
        {
            if (IsDisposed) return;
            if (downloadModelButton != null)
            {
                downloadModelButton.Enabled = !installing;
                hfLink.Visible = scopeLink.Visible = !isOffline;
                RefreshModelChoices();
            }
            if (importOfflineButton != null)
            {
                importOfflineButton.Text = UiLanguage.T("导入离线部署包", "Import offline bundle");
                importOfflineButton.Enabled = !installing;
            }
            if (buildOfflineButton != null)
            {
                buildOfflineButton.Visible = OfflineMode.OfflineBundleBuilderEnabled;
                buildOfflineButton.TabStop = OfflineMode.OfflineBundleBuilderEnabled;
                buildOfflineButton.Text = UiLanguage.T("制作离线部署包", "Build offline bundle");
                buildOfflineButton.Enabled = OfflineMode.OfflineBundleBuilderEnabled && !installing;
            }
            if (installButton != null && !installing)
            {
                RefreshEnvironmentCore(false, false, false);
            }
        }

        private Task OpenImportOfflineBundleAsync()
        {
            if (installing) return Task.CompletedTask;
            string bundleDir = OfflineMode.StartupOptions != null
                ? OfflineMode.StartupOptions.AutoImportBundleDir : "";
            using (var dlg = new OfflineBundleImportDialog(bundleDir, EffectiveRootDirectory(rootBox.Text.Trim())))
            {
                dlg.ShowDialog(UiPrompt.TopOwner(this));
                if (dlg.ImportSucceeded)
                {
                    resolvingRootFolder = true;
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(dlg.ImportedTargetDirectory))
                            rootBox.Text = dlg.ImportedTargetDirectory;
                    }
                    finally
                    {
                        resolvingRootFolder = false;
                    }
                    if (!string.IsNullOrWhiteSpace(dlg.ImportedModelsDirectory))
                        SetCustomModelsDir(dlg.ImportedModelsDirectory);
                    InvalidateRuntimeStatusCache();
                    RefreshEnvironmentCore(true, true, false);
                    RefreshModelChoices(true);
                }
            }
            return Task.CompletedTask;
        }

        private void OpenBuildOfflineBundle()
        {
            if (!OfflineMode.OfflineBundleBuilderEnabled || installing) return;
            if (OfflineMode.IsEnabled)
            {
                UiPrompt.Show(this,
                    UiLanguage.T(
                        "当前已开启离线模式。请先前往「设置」关闭离线模式后，再制作离线部署包。",
                        "Offline mode is enabled. Turn off offline mode in Settings on an online PC before building an offline bundle."),
                    UiLanguage.T("离线模式", "Offline mode"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var dlg = new OfflineBundleBuildDialog(
                EffectiveRootDirectory(rootBox.Text.Trim()), customModelsDir))
            {
                dlg.ShowDialog(UiPrompt.TopOwner(this));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                OfflineMode.ModeChanged -= OnWizardOfflineModeChanged;
                ModelLibraryForm.ModelDownloaded -= OnLibraryModelDownloaded;
                ModelLibraryForm.DownloadStateChanged -= OnDownloadStateChanged;
                if (offlineOperationRegistration != null)
                {
                    offlineOperationRegistration.Dispose();
                    offlineOperationRegistration = null;
                }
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
        internal bool External = true;
        private float emphasis;

        public ExternalLinkLabel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable |
                ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            AutoSize = false;
            BackColor = Color.Transparent;
            UseMnemonic = false;
            TabStop = true;
            AccessibleRole = AccessibleRole.Link;
            Cursor = Cursors.Hand;
            TextAlign = ContentAlignment.MiddleLeft;
        }

        private void Highlight(bool over)
        {
            UiMotion.Animate(this, "link", emphasis, over ? 1f : 0f,
                over ? UiMotion.HoverInMs : UiMotion.HoverOutMs,
                delegate(float t) { emphasis = t; Invalidate(); });
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Highlight(true); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Highlight(false); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (Enabled && (keyData == Keys.Enter || keyData == Keys.Space))
            {
                OnClick(EventArgs.Empty);
                return true;
            }
            return base.ProcessDialogKey(keyData);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (string.IsNullOrEmpty(Text)) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float t = Focused ? 1f : emphasis;
            Color ink = !Enabled ? DashboardPalette.DisabledFore : DashboardPalette.Accent;
            int icon = External ? Math.Max(11, (int)Math.Round(Font.Height * 0.9)) : 0;
            int gap = External ? Math.Max(4, icon / 3) : 0;
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            Size size = TextRenderer.MeasureText(g, Text, Font, Size.Empty, flags);
            int width = Math.Min(size.Width, Math.Max(1, Width - icon - gap));
            int x = TextAlign == ContentAlignment.MiddleRight ? Math.Max(0, Width - width - icon - gap) : 0;
            int y = (Height - size.Height) / 2;
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, y, width, size.Height), ink,
                flags | TextFormatFlags.EndEllipsis);
            if (Enabled && t > 0.05f)
            {
                int bottom = Math.Min(Height - 1, y + size.Height);
                using (var rule = new Pen(Color.FromArgb((int)(45 + 210 * t), ink), Math.Max(1f, UiScale.For(this))))
                    g.DrawLine(rule, x, bottom, x + width - 1, bottom);
            }
            if (External) DrawExternalGlyph(g, x + width + gap, (Height - icon) / 2f, icon, ink);
        }

        private void DrawExternalGlyph(Graphics g, float x, float y, float size, Color ink)
        {
            // Standard external-link icon on a 24-unit grid: an open rounded
            // frame (top-right corner left open for the arrow) and a diagonal
            // arrow leaving through that corner. Stroke, caps, joins and
            // proportions follow common 24px icon-set conventions.
            float s = size / 24f;
            float stroke = Math.Max(1.15f, 2f * s);
            using (var pen = new Pen(ink, stroke))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                using (var frame = new GraphicsPath())
                {
                    frame.AddLine(x + 18f * s, y + 13f * s, x + 18f * s, y + 19f * s);
                    frame.AddArc(x + 16f * s, y + 17f * s, 4f * s, 4f * s, 0f, 90f);
                    frame.AddLine(x + 16f * s, y + 21f * s, x + 5f * s, y + 21f * s);
                    frame.AddArc(x + 3f * s, y + 17f * s, 4f * s, 4f * s, 90f, 90f);
                    frame.AddLine(x + 3f * s, y + 19f * s, x + 3f * s, y + 8f * s);
                    frame.AddArc(x + 3f * s, y + 6f * s, 4f * s, 4f * s, 180f, 90f);
                    frame.AddLine(x + 5f * s, y + 6f * s, x + 11f * s, y + 6f * s);
                    g.DrawPath(pen, frame);
                }
                g.DrawLine(pen,
                    x + 10f * s, y + 14f * s,
                    x + 21f * s, y + 3f * s);
                g.DrawLines(pen, new[]
                {
                    new PointF(x + 15f * s, y + 3f * s),
                    new PointF(x + 21f * s, y + 3f * s),
                    new PointF(x + 21f * s, y + 9f * s)
                });
            }
        }
    }

    internal sealed class SetupSelect : Control
    {
        private bool pressed;
        private float hoverT;
        private float pressT;
        internal bool UseButtonSurface;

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
            UiMotion.Animate(this, "select-hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pressed = false;
            UiMotion.Animate(this, "select-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float value)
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
            int radius = Math.Max(4, (int)Math.Round(5 * scale));
            Color back;
            Color border;
            if (!Enabled)
            {
                back = DashboardPalette.DisabledBack;
                border = DashboardPalette.DisabledBorder;
            }
            else
            {
                Color baseBack = UseButtonSurface ? DashboardPalette.ButtonBack : DashboardPalette.InputBack;
                back = UiMotion.Blend(baseBack, DashboardPalette.SelectionBack, hoverT * 0.45f);
                if (pressT > 0f)
                {
                    back = UiMotion.Blend(back, DashboardPalette.ButtonPressedBack, pressT * 0.35f);
                }
                border = UiMotion.Blend(DashboardPalette.FieldEdge,
                    DashboardPalette.Mix(DashboardPalette.Stroke, DashboardPalette.Ink, 0.22f), hoverT * 0.65f);
                if (Focused)
                {
                    border = DashboardPalette.Mix(DashboardPalette.Stroke, DashboardPalette.Ink, 0.55f);
                }
            }

            using (GraphicsPath path = CardPanel.RoundRect(rect, radius))
            using (var fill = new SolidBrush(back))
            using (var pen = new Pen(border, Math.Max(1f, scale * 0.9f)))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(pen, path);

            }

            int arrowWidth = (int)Math.Round(24 * scale);
            Rectangle textRect = new Rectangle(
                (int)Math.Round(10 * scale),
                (int)Math.Round(1 * scale),
                Math.Max(10, Width - arrowWidth - (int)Math.Round(12 * scale)),
                Height - (int)Math.Round(2 * scale));
            // The rectangle already carries the 10*scale left inset and reserves
            // the chevron area; GDI's implicit padding would eat into the text
            // budget and ellipsize two-character labels such as “分钟”.
            TextRenderer.DrawText(e.Graphics, Text, Font, textRect,
                Enabled ? DashboardPalette.Ink : DashboardPalette.DisabledFore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            float chevronSize = Math.Max(10f, 13f * scale);
            float cx = Width - (int)Math.Round(10 * scale) - chevronSize;
            float cy = (Height - chevronSize) / 2f;
            B3Icons.Draw(e.Graphics, B3Icon.Down, new RectangleF(cx, cy, chevronSize, chevronSize),
                Enabled ? DashboardPalette.Muted : DashboardPalette.DisabledFore);
        }
    }

    internal sealed class SetupProgressBar : Control
    {
        private readonly System.Windows.Forms.Timer timer;
        private Form hostForm;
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
                if (!ShouldSweep())
                {
                    timer.Stop();
                    return;
                }
                long now = Stopwatch.GetTimestamp();
                double step = (now - sweepTick) * 1000.0 / Stopwatch.Frequency;
                sweepTick = now;
                sweepElapsed = (sweepElapsed + Math.Min(step, 33.33)) % SweepDuration;
                Invalidate();
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            HookHostForm();
        }

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            HookHostForm();
        }

        private void HookHostForm()
        {
            Form next = FindForm();
            if (next == hostForm)
            {
                return;
            }
            if (hostForm != null)
            {
                try { hostForm.Resize -= HostFormChanged; } catch { }
            }
            hostForm = next;
            if (hostForm != null)
            {
                hostForm.Resize += HostFormChanged;
            }
            SyncSweep();
        }

        private void HostFormChanged(object sender, EventArgs e)
        {
            SyncSweep();
        }

        private bool ShouldSweep()
        {
            if (hostForm == null || hostForm.IsDisposed)
            {
                return true;
            }
            return hostForm.Visible && hostForm.WindowState != FormWindowState.Minimized;
        }

        internal void ShowProgress(int? next)
        {
            if (next.HasValue) next = Math.Max(0, Math.Min(100, next.Value));
            bool hadValue = percent.HasValue;
            bool hasValue = next.HasValue;
            bool modeChanged = hasValue != hadValue;
            bool valueChanged = next != percent;
            bool firstFrame = !Visible;
            percent = next;
            if (modeChanged || firstFrame)
            {
                UiMotion.Stop(this, "setup-progress");
                if (!hasValue)
                {
                    displayValue = 0f;
                    sweepElapsed = 0;
                }
                else if (!hadValue || firstFrame)
                {
                    // A new determinate progress starts at zero and eases to
                    // its real value instead of jumping straight to it.
                    displayValue = 0f;
                }
                Visible = true;
                SyncSweep();
                Invalidate();
            }
            if (hasValue && (modeChanged || firstFrame || valueChanged))
            {
                float startValue = displayValue;
                float targetValue = next.Value;
                if (Math.Abs(targetValue - startValue) < 0.01f)
                {
                    UiMotion.Stop(this, "setup-progress");
                    displayValue = targetValue;
                    Invalidate();
                }
                else
                {
                    UiMotion.Spring(this, "setup-progress", startValue, targetValue, 0.30f, 1.0f,
                        delegate(float progress)
                        {
                            displayValue = Math.Max(0f, Math.Min(100f, progress));
                            Invalidate();
                        }, 0.04f);
                }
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
            if (!percent.HasValue && Visible && UiMotion.Enabled && ShouldSweep())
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
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            RectangleF rect = new RectangleF(0f, 0f, Width - 1f, Height - 1f);
            float radius = Math.Max(3f, Height / 2f);
            using (GraphicsPath path = CardPanel.RoundRectF(rect, radius))
            using (var track = new SolidBrush(DashboardPalette.Track))
            {
                e.Graphics.FillPath(track, path);
                e.Graphics.SetClip(path);

                float segment;
                float x = 0f;
                if (percent.HasValue)
                {
                    segment = (Width - 1f) * (displayValue / 100f);
                }
                else if (timer.Enabled)
                {
                    float rawT = (float)(sweepElapsed / SweepDuration);
                    float easedT = UiMotion.EvaluateCurve(rawT, UiMotionCurve.AppleEaseInOut);
                    segment = Math.Min(Width - 1f, Math.Max(28f, Width * 0.28f));
                    x = -segment + easedT * (Width + segment);
                }
                else
                {
                    segment = Math.Min(Width - 1f, Math.Max(30f, Width * 0.28f));
                    x = (Width - segment) / 2f;
                }
                if (segment > 0.25f)
                {
                    float fillH = Math.Max(1f, Height - 2f);
                    var fill = new RectangleF(x, 1f, segment, fillH);
                    Color barColor = FailureTint ? DashboardPalette.Red : DashboardPalette.ProgressStart;
                    using (GraphicsPath fillPath = CardPanel.RoundRectF(fill, fillH / 2f))
                    using (Brush brush = FailureTint || fill.Width < 2f
                        ? (Brush)new SolidBrush(barColor)
                        : new LinearGradientBrush(fill, barColor, DashboardPalette.ProgressEnd, 0f))
                    {
                        e.Graphics.FillPath(brush, fillPath);
                    }
                }
                e.Graphics.ResetClip();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (hostForm != null)
                {
                    try { hostForm.Resize -= HostFormChanged; } catch { }
                    hostForm = null;
                }
                if (timer != null)
                {
                    UiMotion.Stop(this, "setup-progress");
                    timer.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class SetupInput : Control
    {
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
            textBox.BackColor = DashboardPalette.InputBack;
            textBox.ForeColor = DashboardPalette.Ink;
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
            set
            {
                textBox.Text = value;
                if (!textBox.Focused && textBox.IsHandleCreated)
                {
                    textBox.SelectionStart = 0;
                    textBox.SelectionLength = 0;
                    textBox.ScrollToCaret();
                }
            }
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

        public bool UseSystemPasswordChar
        {
            get { return textBox.UseSystemPasswordChar; }
            set { textBox.UseSystemPasswordChar = value; }
        }

        public void ClearText()
        {
            textBox.Clear();
        }

        public void RefreshLayout()
        {
            LayoutTextBox();
        }

        private string placeholderText = "";

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessageW(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        public void SetPlaceholder(string text)
        {
            placeholderText = text ?? "";
            if (textBox != null)
            {
                if (textBox.IsHandleCreated)
                {
                    SendMessageW(textBox.Handle, 0x1501, (IntPtr)1, placeholderText);
                }
                else
                {
                    textBox.HandleCreated += delegate
                    {
                        try { SendMessageW(textBox.Handle, 0x1501, (IntPtr)1, placeholderText); }
                        catch { }
                    };
                }
            }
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

        internal void ApplyB3Theme()
        {
            if (textBox != null)
            {
                Color targetBack = Enabled ? DashboardPalette.InputBack : DashboardPalette.DisabledBack;
                Color targetFore = Enabled ? DashboardPalette.Ink : DashboardPalette.DisabledFore;
                if (textBox.BackColor != targetBack) textBox.BackColor = targetBack;
                if (textBox.ForeColor != targetFore) textBox.ForeColor = targetFore;
            }
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (textBox != null)
            {
                textBox.Enabled = Enabled;
            }
            ApplyB3Theme();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            UiMotion.Animate(this, "input-hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float value)
            {
                hoverT = value;
                Invalidate();
            });
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            UiMotion.Animate(this, "input-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float value)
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
            int radius = Math.Max(4, (int)Math.Round(5 * scale));
            Color back = Enabled ? DashboardPalette.InputBack : DashboardPalette.DisabledBack;
            if (textBox != null)
            {
                Color targetFore = Enabled ? DashboardPalette.Ink : DashboardPalette.DisabledFore;
                if (textBox.BackColor != back) textBox.BackColor = back;
                if (textBox.ForeColor != targetFore) textBox.ForeColor = targetFore;
            }
            Color border;
            if (!Enabled)
            {
                border = DashboardPalette.DisabledBorder;
            }
            else
            {
                border = UiMotion.Blend(DashboardPalette.FieldEdge,
                    DashboardPalette.Mix(DashboardPalette.Stroke, DashboardPalette.Ink, 0.25f), hoverT);
                border = UiMotion.Blend(border,
                    DashboardPalette.Mix(DashboardPalette.Stroke, DashboardPalette.Ink, 0.60f), focusT);
            }

            using (GraphicsPath path = CardPanel.RoundRect(rect, radius))
            using (var fill = new SolidBrush(back))
            using (var pen = new Pen(border, Math.Max(1f, scale * (0.9f + 0.35f * focusT))))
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
            int pad = Math.Max(10, (int)Math.Round(10 * scale));
            int maxBoxHeight = Math.Max(20, Height - Math.Max(2, (int)Math.Round(2 * scale)));
            int boxHeight = Math.Min(Math.Max(20, textBox.PreferredHeight + 2), maxBoxHeight);
            textBox.Height = boxHeight;
            int top = Math.Max(0, (Height - boxHeight) / 2);
            textBox.Location = new Point(pad, top);
            textBox.Width = Math.Max(10, Width - pad * 2 - Math.Max(2, (int)Math.Round(2 * scale)));
            if (!textBox.Focused && textBox.IsHandleCreated)
            {
                textBox.SelectionStart = 0;
                textBox.SelectionLength = 0;
                textBox.ScrollToCaret();
            }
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
