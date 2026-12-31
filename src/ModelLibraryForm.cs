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
    internal sealed class ModelLibraryForm : B3PageControl
    {
        private string modelsFolder;
        private string engineRoot;
        private EngineChannelSnapshot knownEngineChannel;
        private string knownEngineVersion;
        private string lastEngineFingerprint = "";
        private string loadedModelFoldersKey = "";
        private readonly List<ModelRow> officialRows = new List<ModelRow>();
        private readonly List<ModelRow> communityRows = new List<ModelRow>();
        private List<ModelFamilyGroup> officialGroups = new List<ModelFamilyGroup>();
        private List<ModelFamilyGroup> communityGroups = new List<ModelFamilyGroup>();
        private List<ModelRow> rows = new List<ModelRow>();
        private readonly Dictionary<string, ModelFitAssessment> fitCache =
            new Dictionary<string, ModelFitAssessment>(StringComparer.OrdinalIgnoreCase);
        private ModelFitHardwareContext fitContext;

        private readonly Panel rowsPanel;
        private readonly UiBufferedPanel officialPagePanel;
        private readonly UiBufferedPanel communityPagePanel;
        private readonly Panel emptyStatePanel;
        private readonly Label emptyStateLabel;
        private readonly FlatButton clearFiltersButton;
        private readonly DarkScrollBar scrollBar;
        private readonly SetupProgressBar progressBar;
        private readonly Label footerStatus;
        private readonly Label downloadAmount;
        private readonly Label downloadRate;
        private readonly Label subtitleLabel;
        private readonly Label runtimeStatusLabel;
        private readonly Panel engineBanner;
        private readonly Label engineBannerLabel;
        private readonly FlatButton officialTab;
        private readonly FlatButton communityTab;
        private readonly SetupInput searchInput;
        private readonly FlatButton filterButton;
        private readonly FlatButton sortButton;
        private readonly FlatButton checkButton;
        private readonly FlatButton openFolderButton;
        private readonly FlatButton modelFoldersButton;
        private readonly FlatButton pauseButton;
        private readonly FlatButton closeButton;
        private readonly FlatButton returnWizardButton;
        private Action returnWizardCallback;
        private Action pendingFolderChange;
        internal static event Action DownloadStateChanged;
        internal string LastDownloadedPath { get; private set; }
        internal bool HasWizardReturn { get { return returnWizardCallback != null; } }

        internal bool DownloadingTo(string folder)
        {
            return activeDownloadEntry != null && string.Equals(
                LauncherStorage.NormalizeConfiguredDirectory(modelsFolder),
                LauncherStorage.NormalizeConfiguredDirectory(folder), StringComparison.OrdinalIgnoreCase);
        }

        internal bool DownloadingElsewhere(string folder)
        {
            return activeDownloadEntry != null && !DownloadingTo(folder);
        }

        private static void NotifyDownloadState()
        {
            Action handler = DownloadStateChanged;
            if (handler != null) { try { handler(); } catch { } }
        }
        private OptionPopup activePopup;

        // Raised after a model download finishes and passes verification.
        // Parameter is the models folder it was downloaded into.
        internal static event Action<string> ModelDownloaded;

        private CancellationTokenSource download;
        private ModelRow activeRow;
        private ModelCatalogEntry activeDownloadEntry;
        private bool discardOnCancel;
        private bool busy;
        private bool communityPage;
        private bool pageReady;
        private ModelLibraryFilter currentFilter = ModelLibraryFilter.All;
        private ModelLibrarySort currentSort = ModelLibrarySort.DefaultOrder;
        private string searchQuery = "";
        private readonly System.Windows.Forms.Timer catalogTimer = new System.Windows.Forms.Timer();
        private int scrollOffset;

        public bool InstalledAny { get; private set; }

        // The library is a modeless tool window: downloads keep running and
        // the console or wizard stays usable while it is open. One instance
        // is shared by every entry point.
        private static ModelLibraryForm current;

        internal static ModelLibraryForm Current
        {
            get { return current != null && !current.IsDisposed && !current.IsClosingFadeActive ? current : null; }
        }

        internal static ModelLibraryForm CreateHosted(string modelsFolder, Action onClosed)
        {
            return CreateHosted(modelsFolder, onClosed, null);
        }

        internal static ModelLibraryForm CreateHosted(string modelsFolder, Action onClosed, string engineRoot)
        {
            return CreateHosted(modelsFolder, onClosed, engineRoot, null, null);
        }

        internal static ModelLibraryForm CreateHosted(string modelsFolder, Action onClosed,
            string engineRoot, EngineChannelSnapshot knownChannel, string knownEngineVersion)
        {
            var library = new ModelLibraryForm(modelsFolder, engineRoot, knownChannel, knownEngineVersion);
            current = library;
            library.FormClosed += delegate
            {
                if (current == library) current = null;
                if (onClosed != null) onClosed();
            };
            return library;
        }

        internal static void ShowLibrary(string modelsFolder, Action onClosed)
        {
            ShowLibrary(modelsFolder, onClosed, null);
        }

        internal static void ShowLibrary(string modelsFolder, Action onClosed, string engineRoot)
        {
            ModelLibraryForm existing = Current;
            if (existing != null)
            {
                bool sameFolder = string.Equals(
                    LauncherStorage.NormalizeConfiguredDirectory(existing.modelsFolder),
                    LauncherStorage.NormalizeConfiguredDirectory(modelsFolder),
                    StringComparison.OrdinalIgnoreCase);
                if (sameFolder || existing.busy)
                {
                    existing.BringForward();
                    return;
                }
                existing.Close();
            }

            ControlForm shell = ControlForm.ActiveInstance;
            if (shell != null && !shell.IsDisposed && !shell.Disposing &&
                shell.OpenLibraryPage(modelsFolder, onClosed))
            {
                return;
            }
            var library = CreateHosted(modelsFolder, onClosed, engineRoot);
            library.Show();
        }

        internal void BringForward()
        {
            ControlForm shell = WindowHost;
            if (shell != null && !shell.IsDisposed && shell.BringExistingPage(this))
            {
                EnsureEnabled();
                return;
            }
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            Show();
            EnsureEnabled();
            Activate();
            BringToFront();
        }

        // A modal wizard disables the other top-level windows when it opens.
        // The library is a tool window and must stay clickable behind it.
        internal void EnsureEnabled()
        {
            IntPtr target = Handle;
            Form standalone = StandaloneHostForm;
            if (standalone != null && standalone.IsHandleCreated) target = standalone.Handle;
            if (target != IntPtr.Zero && !IsWindowEnabled(target))
            {
                EnableWindow(target, true);
            }
        }

        protected override void OnActivated(EventArgs e)
        {
            EnsureEnabled();
            base.OnActivated(e);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x000A && m.WParam == IntPtr.Zero && IsHandleCreated)
            {
                try
                {
                    BeginInvoke(new Action(EnsureEnabled));
                }
                catch (InvalidOperationException) { }
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool EnableWindow(IntPtr hWnd, bool enable);

        public ModelLibraryForm(string modelsFolder)
            : this(modelsFolder, null)
        {
        }

        public ModelLibraryForm(string modelsFolder, string engineRoot)
            : this(modelsFolder, engineRoot, null, null)
        {
        }

        internal ModelLibraryForm(string modelsFolder, string engineRoot,
            EngineChannelSnapshot knownChannel, string knownEngineVersion)
        {
            this.modelsFolder = modelsFolder;
            this.engineRoot = engineRoot;
            knownEngineChannel = knownChannel;
            this.knownEngineVersion = knownEngineVersion ?? "";

            Text = UiLanguage.T("模型库", "Model library");
            ClientSize = new Size(700, 488);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = true;
            ShowInTaskbar = true;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            officialTab = MakeFooterButton(UiLanguage.T("官方 Basalt 模型", "Official Basalt models"),
                24, 12, 170);
            officialTab.B3Variant = B3ButtonVariant.None;
            officialTab.Font = new Font("Microsoft YaHei UI", 7.8F,
                FontStyle.Regular, GraphicsUnit.Point);
            officialTab.Click += delegate { ShowPage(false); };
            Controls.Add(officialTab);

            communityTab = MakeFooterButton(UiLanguage.T("社区模型（非官方）", "Community (unofficial)"),
                200, 12, 190);
            communityTab.B3Variant = B3ButtonVariant.None;
            communityTab.Font = new Font("Microsoft YaHei UI", 7.8F,
                FontStyle.Regular, GraphicsUnit.Point);
            communityTab.Click += delegate { ShowPage(true); };
            Controls.Add(communityTab);

            runtimeStatusLabel = AddLabel(this, "", 0, 15, 0, 20, 7.5F,
                DashboardPalette.Muted, false);
            runtimeStatusLabel.AutoSize = true;
            runtimeStatusLabel.TextAlign = ContentAlignment.MiddleRight;
            runtimeStatusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            UpdateSourceStatusLabel();

            // Compact toolbar: search input + filter dropdown + sort dropdown.
            searchInput = new SetupInput();
            searchInput.Location = new Point(24, 42);
            searchInput.Size = new Size(280, 26);
            searchInput.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Regular, GraphicsUnit.Point);
            searchInput.SetPlaceholder(UiLanguage.T("搜索名称、作者、量化…", "Search name, publisher, quant…"));
            searchInput.TextChanged += delegate
            {
                searchQuery = searchInput.Text ?? "";
                ApplyFilterAndSort(true);
            };
            Controls.Add(searchInput);

            filterButton = MakeFooterButton(ModelLibraryQuery.FilterLabel(currentFilter) + "  ▾",
                312, 42, 134);
            filterButton.Font = new Font("Microsoft YaHei UI", 7.6F, FontStyle.Regular, GraphicsUnit.Point);
            filterButton.Click += delegate { OpenFilterMenu(); };
            Controls.Add(filterButton);

            sortButton = MakeFooterButton(ModelLibraryQuery.SortLabel(currentSort) + "  ▾",
                454, 42, 126);
            sortButton.Font = new Font("Microsoft YaHei UI", 7.6F, FontStyle.Regular, GraphicsUnit.Point);
            sortButton.Click += delegate { OpenSortMenu(); };
            Controls.Add(sortButton);

            engineBanner = new Panel();
            engineBanner.Location = new Point(24, 70);
            engineBanner.Size = new Size(652, 22);
            engineBanner.BackColor = Color.Transparent;
            engineBanner.Visible = false;
            Controls.Add(engineBanner);

            engineBannerLabel = AddLabel(engineBanner, "", 0, 1, 652, 20, 7.2F,
                DashboardPalette.Muted, false);
            engineBannerLabel.AutoEllipsis = true;
            engineBannerLabel.UseMnemonic = false;
            engineBannerLabel.TextAlign = ContentAlignment.MiddleLeft;

            subtitleLabel = AddLabel(this, "", 24, 96, 652, 18, 7.6F,
                DashboardPalette.Muted, false);
            subtitleLabel.Visible = false;

            rowsPanel = new UiBufferedPanel();
            rowsPanel.Location = new Point(24, 74);
            rowsPanel.Size = new Size(640, 326);
            rowsPanel.BackColor = Color.Transparent;
            rowsPanel.AutoScroll = false;
            rowsPanel.Resize += delegate
            {
                UiPageTransition.Finish(this);
                ResizeRows();
            };
            rowsPanel.MouseWheel += RowMouseWheel;
            Controls.Add(rowsPanel);

            officialPagePanel = CreatePagePanel();
            communityPagePanel = CreatePagePanel();
            rowsPanel.Controls.Add(officialPagePanel);
            rowsPanel.Controls.Add(communityPagePanel);

            emptyStatePanel = new Panel();
            emptyStatePanel.Dock = DockStyle.Fill;
            emptyStatePanel.BackColor = Color.Transparent;
            emptyStatePanel.Visible = false;
            emptyStateLabel = AddLabel(emptyStatePanel,
                UiLanguage.T("没有匹配的模型。", "No matching models."),
                0, 0, 300, 24, 8.6F, DashboardPalette.Muted, false);
            emptyStateLabel.TextAlign = ContentAlignment.MiddleCenter;
            clearFiltersButton = MakeFooterButton(UiLanguage.T("清除筛选", "Clear filters"),
                0, 0, 112);
            clearFiltersButton.B3Variant = B3ButtonVariant.Tonal;
            clearFiltersButton.Click += delegate { ClearFilters(); };
            emptyStatePanel.Controls.Add(clearFiltersButton);
            emptyStatePanel.Resize += delegate { CenterEmptyState(); };
            rowsPanel.Controls.Add(emptyStatePanel);

            scrollBar = new DarkScrollBar();
            scrollBar.BackColor = Color.Transparent;
            scrollBar.Location = new Point(668, 74);
            scrollBar.Size = new Size(8, 326);
            scrollBar.ValueChanged += delegate
            {
                UiPageTransition.Finish(this);
                ApplyScroll(scrollBar.Value);
            };
            Controls.Add(scrollBar);

            footerStatus = AddLabel(this, "", 24, 408, 652, 18, 7.5F,
                DashboardPalette.Muted, false);
            footerStatus.TextAlign = ContentAlignment.MiddleLeft;

            downloadAmount = AddLabel(this, "", 24, 408, 330, 18, 7.5F,
                DashboardPalette.Text, false);
            downloadAmount.TextAlign = ContentAlignment.MiddleLeft;
            downloadAmount.Visible = false;

            downloadRate = AddLabel(this, "", 366, 408, 310, 18, 7.5F,
                DashboardPalette.Muted, false);
            downloadRate.TextAlign = ContentAlignment.MiddleRight;
            downloadRate.Visible = false;

            progressBar = new SetupProgressBar();
            progressBar.Location = new Point(24, 430);
            progressBar.Size = new Size(652, 8);
            progressBar.Visible = false;
            progressBar.VisibleChanged += delegate
            {
                if (IsDisposed || rowsPanel == null) return;
                LayoutForPageSize();
                ResizeRows();
            };
            Controls.Add(progressBar);

            var openFolder = MakeFooterButton(UiLanguage.T("打开模型文件夹", "Models folder"),
                24, 452, 140);
            openFolderButton = openFolder;
            openFolder.Icon = FlatIcon.Folder;
            openFolder.Click += delegate { OpenFolder(); };
            Controls.Add(openFolder);

            checkButton = MakeFooterButton(UiLanguage.T("检查更新", "Check for updates"),
                176, 452, 116);
            checkButton.Click += async delegate { await CheckUpdatesAsync(); };
            checkButton.Enabled = !OfflineMode.IsEnabled;
            Controls.Add(checkButton);

            modelFoldersButton = MakeFooterButton(UiLanguage.T("管理模型目录", "Manage folders"),
                304, 452, 116);
            modelFoldersButton.Icon = FlatIcon.Folder;
            modelFoldersButton.Click += delegate { OpenModelFoldersDialog(); };
            Controls.Add(modelFoldersButton);

            pauseButton = MakeFooterButton(UiLanguage.T("暂停", "Pause"), 476, 452, 82);
            pauseButton.ForeColor = DashboardPalette.Warning;
            pauseButton.BorderColor = DashboardPalette.WarningBorder;
            pauseButton.Visible = false;
            pauseButton.Click += delegate { CancelActiveDownload(false); };
            Controls.Add(pauseButton);

            closeButton = MakeFooterButton(UiLanguage.T("关闭", "Close"), 566, 452, 110);
            closeButton.Click += delegate
            {
                if (download != null)
                {
                    if (UiPrompt.Show(this, UiLanguage.T(
                            "下载尚未完成。取消会删除临时文件，确定继续吗？",
                            "The download is not finished. Cancelling deletes the temporary file. Continue?"),
                        UiLanguage.T("取消下载", "Cancel download"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    {
                        return;
                    }
                    CancelActiveDownload(true);
                }
                else
                {
                    Close();
                }
            };
            Controls.Add(closeButton);

            returnWizardButton = MakeFooterButton(
                UiLanguage.T("返回配置向导", "Back to setup wizard"), 0, 452, 136);
            returnWizardButton.B3Variant = B3ButtonVariant.Primary;
            returnWizardButton.Visible = false;
            returnWizardButton.Click += delegate
            {
                Action callback = returnWizardCallback;
                if (callback != null) callback();
                else Close();
            };
            Controls.Add(returnWizardButton);

            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (download == null)
                {
                    return;
                }
                if (!IsHostedInWindow && TrayHost.IsUserClose(e.CloseReason))
                {
                    e.Cancel = true;
                    WindowState = FormWindowState.Minimized;
                    footerStatus.Text = UiLanguage.T(
                        "下载在后台继续；完成后可关闭窗口。",
                        "Download continues in the background; close it when finished.");
                    return;
                }
                CancelActiveDownload(false);
            };

            catalogTimer.Interval = 15 * 60 * 1000;
            catalogTimer.Tick += async delegate
            {
                if (!OfflineMode.IsEnabled) await CheckUpdatesAsync(false, true);
            };
            Action<bool> offlineChanged = delegate(bool isOffline)
            {
                if (IsDisposed || Disposing) return;
                try
                {
                    if (InvokeRequired)
                    {
                        BeginInvoke(new Action(delegate { ApplyOfflineState(isOffline); }));
                    }
                    else
                    {
                        ApplyOfflineState(isOffline);
                    }
                }
                catch { }
            };
            OfflineMode.ModeChanged += offlineChanged;
            Disposed += delegate
            {
                CloseActivePopup();
                OfflineMode.ModeChanged -= offlineChanged;
                try
                {
                    if (download != null) download.Cancel();
                }
                catch { }
                catalogTimer.Dispose();
            };

            RefreshFitContext();
            loadedModelFoldersKey = ComputeModelFoldersKey();
            RebuildRowsFromCatalog(null, false);
            ShowPage(false);
        }

        private void UpdateSourceStatusLabel()
        {
            if (runtimeStatusLabel == null || runtimeStatusLabel.IsDisposed) return;
            ModelCatalogSnapshot snap = ModelCatalog.CurrentSnapshot;
            string sourcePart;
            if (snap.SourceKind == ModelCatalogSourceKind.RemoteVerified ||
                snap.SourceKind == ModelCatalogSourceKind.LocalCache)
            {
                sourcePart = UiLanguage.T("清单 #" + snap.Sequence, "Catalog #" + snap.Sequence);
            }
            else
            {
                sourcePart = UiLanguage.T("内置目录", "Built-in");
            }
            string mirrorPart = DownloadMirrors.PreferOfficial
                ? "Hugging Face"
                : UiLanguage.T("国内镜像优先", "CN mirror first");
            runtimeStatusLabel.Text = sourcePart + " · " + mirrorPart;
            PositionRuntimeStatus();
        }

        private void RefreshFitContext()
        {
            fitCache.Clear();
            try
            {
                fitContext = ModelFitHardwareContext.CaptureLive(
                    engineRoot, modelsFolder, knownEngineChannel, knownEngineVersion);
            }
            catch
            {
                fitContext = new ModelFitHardwareContext();
            }
            lastEngineFingerprint = BuildEngineFingerprint(engineRoot, modelsFolder,
                fitContext != null ? fitContext.EngineChannel : knownEngineChannel,
                fitContext != null ? fitContext.EngineVersion : knownEngineVersion);
            UpdateEngineBanner();
        }

        private static string BuildEngineFingerprint(string rootPath, string folderPath,
            EngineChannelSnapshot ch, string version)
        {
            string r = string.IsNullOrWhiteSpace(rootPath) ? "" : EngineChannelDetector.NormalizeRoot(rootPath);
            string f = string.IsNullOrWhiteSpace(folderPath) ? "" : LauncherStorage.NormalizeConfiguredDirectory(folderPath);
            string k = ch != null && ch.HasEngine
                ? ch.ChannelKey + "|" + ch.State + "|" + ch.DisplayVersion + "|" + ch.SourceTag + "|" + ch.ProbeSucceeded + "|" + ch.ProbeVersion + "|" + ch.HintKind
                : "none";
            string v = (version ?? "").Trim();
            return r + "|" + f + "|" + k + "|" + v;
        }

        internal void RefreshForEngineChange(string newEngineRoot, string newModelsFolder,
            EngineChannelSnapshot newKnownChannel, string newKnownVersion)
        {
            if (IsDisposed || Disposing) return;
            string nextFolder = !string.IsNullOrWhiteSpace(newModelsFolder) ? newModelsFolder : modelsFolder;
            bool folderChanged = !string.Equals(
                LauncherStorage.NormalizeConfiguredDirectory(modelsFolder),
                LauncherStorage.NormalizeConfiguredDirectory(nextFolder),
                StringComparison.OrdinalIgnoreCase);
            // The worker, cancellation cleanup and completion all use the same directory.
            pendingFolderChange = null;
            if (folderChanged && activeDownloadEntry != null)
            {
                pendingFolderChange = delegate { RefreshForEngineChange(newEngineRoot,
                    nextFolder, newKnownChannel, newKnownVersion); };
                return;
            }
            string fp = BuildEngineFingerprint(newEngineRoot, nextFolder, newKnownChannel, newKnownVersion);
            if (!folderChanged && string.Equals(fp, lastEngineFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            engineRoot = newEngineRoot;
            modelsFolder = nextFolder;
            loadedModelFoldersKey = ComputeModelFoldersKey();
            knownEngineChannel = newKnownChannel;
            knownEngineVersion = newKnownVersion ?? "";
            Dictionary<string, string> keptVariants = CaptureSelectedVariants();
            RefreshFitContext();
            if (folderChanged)
            {
                RebuildRowsFromCatalog(keptVariants, true);
            }
            else
            {
                ApplyFilterAndSort(false);
            }
            LayoutForPageSize();
        }

        // When opened from the setup wizard, show a dedicated button that
        // returns to the still-open wizard without cancelling downloads.
        internal void SetWizardReturnContext(Action onReturn)
        {
            if (IsDisposed || Disposing) return;
            returnWizardCallback = onReturn;
            closeButton.Visible = onReturn == null || activeDownloadEntry != null;
            if (returnWizardButton != null && !returnWizardButton.IsDisposed)
            {
                returnWizardButton.Visible = onReturn != null;
                returnWizardButton.Text = UiLanguage.T("返回配置向导", "Back to setup wizard");
            }
            LayoutForPageSize();
        }

        protected override void OnPageShownAgain()
        {
            base.OnPageShownAgain();
            if (!string.Equals(loadedModelFoldersKey, ComputeModelFoldersKey(),
                    StringComparison.Ordinal))
            {
                RefreshModelFoldersNow();
            }
            if (returnWizardCallback != null && returnWizardButton != null &&
                !returnWizardButton.IsDisposed)
            {
                returnWizardButton.Text = UiLanguage.T("返回配置向导", "Back to setup wizard");
                LayoutForPageSize();
            }
        }

        private void UpdateEngineBanner()
        {
            if (engineBanner == null || engineBanner.IsDisposed || engineBannerLabel == null) return;
            bool configured = fitContext != null && fitContext.EngineConfigured;
            bool preview = configured && fitContext.CanPreviewInstalledEngine;
            engineBanner.Visible = !configured || preview;
            if (configured && !preview)
            {
                engineBannerLabel.Text = "";
                return;
            }
            engineBannerLabel.ForeColor = DashboardPalette.Muted;
            engineBannerLabel.Text = preview
                ? UiLanguage.T("引擎已安装，按版本和硬件预估 · 点击左下角引擎版本核验渠道",
                    "Engine installed · estimates use version and hardware. Click the engine version to verify.")
                : UiLanguage.T("未配置引擎，仅按硬件预览", "No engine set · hardware preview");
            LayoutEngineBanner();
        }

        private void LayoutEngineBanner()
        {
            if (engineBanner == null || engineBanner.IsDisposed || engineBannerLabel == null) return;
            int w = engineBanner.ClientSize.Width;
            int h = engineBanner.ClientSize.Height;
            if (w <= 0 || h <= 0) return;
            engineBannerLabel.SetBounds(0, 0, w, h);
        }

        private void OpenSetupWizard()
        {
            CloseActivePopup();
            ControlForm shell = WindowHost ?? ControlForm.ActiveInstance;
            if (shell != null && !shell.IsDisposed && !shell.Disposing)
            {
                shell.OpenSetupWizardFromChild();
            }
        }

        private ModelFitAssessment GetFit(ModelCatalogEntry entry)
        {
            if (entry == null) return null;
            ModelFitAssessment cached;
            if (fitCache.TryGetValue(entry.Key, out cached)) return cached;
            if (fitContext == null) RefreshFitContext();
            ModelFitAssessment computed = ModelFitAdvisor.Evaluate(entry, fitContext);
            fitCache[entry.Key] = computed;
            return computed;
        }

        private void RebuildRowsFromCatalog(Dictionary<string, string> preserveVariants, bool preserveScroll)
        {
            int savedScroll = preserveScroll ? scrollOffset : 0;
            string activeKey = activeDownloadEntry != null ? activeDownloadEntry.Key : null;

            Func<string, string> prefReader = delegate(string key)
            {
                if (preserveVariants != null)
                {
                    string kept;
                    if (preserveVariants.TryGetValue(key, out kept)) return kept;
                }
                return ModelCatalogGrouping.ReadVariantPreference(key);
            };

            List<string> modelFolders = ModelFolders();
            officialGroups = ModelCatalogGrouping.BuildGroups(
                ModelCatalog.ForPage(false), modelFolders, prefReader);
            communityGroups = ModelCatalogGrouping.BuildGroups(
                ModelCatalog.ForPage(true), modelFolders, prefReader);

            ClearPagePanel(officialPagePanel, officialRows);
            ClearPagePanel(communityPagePanel, communityRows);

            for (int i = 0; i < officialGroups.Count; i++)
                AddRow(officialGroups[i], officialRows, officialPagePanel);
            for (int i = 0; i < communityGroups.Count; i++)
                AddRow(communityGroups[i], communityRows, communityPagePanel);

            if (!string.IsNullOrEmpty(activeKey))
            {
                activeRow = FindRowContainingKey(activeKey, officialRows) ??
                    FindRowContainingKey(activeKey, communityRows);
            }

            UpdateSourceStatusLabel();
            ApplyFilterAndSort(false);
            if (preserveScroll)
            {
                ApplyScroll(savedScroll);
            }
        }

        private Dictionary<string, string> CaptureSelectedVariants()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < officialGroups.Count; i++)
            {
                ModelCatalogEntry sel = officialGroups[i].SelectedEntry;
                if (sel != null) map[officialGroups[i].GetPreferenceKey()] = sel.Key;
            }
            for (int i = 0; i < communityGroups.Count; i++)
            {
                ModelCatalogEntry sel = communityGroups[i].SelectedEntry;
                if (sel != null) map[communityGroups[i].GetPreferenceKey()] = sel.Key;
            }
            return map;
        }

        private static void ClearPagePanel(Panel panel, List<ModelRow> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                try
                {
                    panel.Controls.Remove(list[i].Card);
                    list[i].Card.Dispose();
                }
                catch { }
            }
            list.Clear();
        }

        private static ModelRow FindRowContainingKey(string key, List<ModelRow> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Group.FindVariantIndex(key) >= 0) return list[i];
            }
            return null;
        }

        private void TrackActivePopup(OptionPopup popup)
        {
            activePopup = popup;
            if (popup != null)
            {
                OptionPopup opened = popup;
                popup.FormClosed += delegate { if (activePopup == opened) activePopup = null; };
            }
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

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) CloseActivePopup();
        }

        private void OpenFilterMenu()
        {
            var filters = new[]
            {
                ModelLibraryFilter.All,
                ModelLibraryFilter.FitsThisPc,
                ModelLibraryFilter.Installed,
                ModelLibraryFilter.UpdateAvailable,
                ModelLibraryFilter.ActiveOrPaused
            };
            var labels = new string[filters.Length];
            int selected = 0;
            for (int i = 0; i < filters.Length; i++)
            {
                labels[i] = ModelLibraryQuery.FilterLabel(filters[i]);
                if (filters[i] == currentFilter) selected = i;
            }
            TrackActivePopup(OptionPopup.ShowToggle(filterButton, labels, null, selected, delegate(int idx)
            {
                if (idx < 0 || idx >= filters.Length) return;
                currentFilter = filters[idx];
                filterButton.Text = ModelLibraryQuery.FilterLabel(currentFilter) + "  ▾";
                ApplyFilterAndSort(true);
            }, this));
        }

        private void OpenSortMenu()
        {
            var sorts = new[]
            {
                ModelLibrarySort.DefaultOrder,
                ModelLibrarySort.SizeAsc,
                ModelLibrarySort.SizeDesc,
                ModelLibrarySort.RecentlyUpdated
            };
            var labels = new string[sorts.Length];
            int selected = 0;
            for (int i = 0; i < sorts.Length; i++)
            {
                labels[i] = ModelLibraryQuery.SortLabel(sorts[i]);
                if (sorts[i] == currentSort) selected = i;
            }
            TrackActivePopup(OptionPopup.ShowToggle(sortButton, labels, null, selected, delegate(int idx)
            {
                if (idx < 0 || idx >= sorts.Length) return;
                currentSort = sorts[idx];
                sortButton.Text = ModelLibraryQuery.SortLabel(currentSort) + "  ▾";
                ApplyFilterAndSort(true);
            }, this));
        }

        private List<string> ModelFolders()
        {
            return ModelDirectories.GetScanFoldersForPrimary(modelsFolder);
        }

        private string FindInstalledFolder(ModelCatalogEntry entry)
        {
            List<string> folders = ModelFolders();
            return ModelCatalogGrouping.FindInstalledFolder(entry, folders);
        }

        private bool IsPrimaryFolder(string folder)
        {
            return !string.IsNullOrWhiteSpace(folder) && string.Equals(
                LauncherStorage.NormalizeConfiguredDirectory(folder),
                LauncherStorage.NormalizeConfiguredDirectory(modelsFolder),
                StringComparison.OrdinalIgnoreCase);
        }

        private string ComputeModelFoldersKey()
        {
            return string.Join("\n", ModelFolders());
        }

        private void OpenModelFoldersDialog()
        {
            using (var dialog = new ModelDirectoriesDialog(modelsFolder))
            {
                dialog.ShowDialog(UiPrompt.TopOwner(this));
                // Changes are saved immediately by the dialog, even if the user
                // dismisses it with the title-bar X button.
                if (!dialog.Changed) return;
            }
            RefreshModelFoldersNow();
            RefreshFitContext();
            LayoutForPageSize();
            footerStatus.ForeColor = DashboardPalette.Green;
            footerStatus.Text = UiLanguage.T("模型目录已更新", "Model folders updated");
        }

        private void RefreshModelFoldersNow()
        {
            SetupWizardForm.InvalidateModelScanCache();
            loadedModelFoldersKey = ComputeModelFoldersKey();
            Dictionary<string, string> keptVariants = CaptureSelectedVariants();
            RebuildRowsFromCatalog(keptVariants, true);
        }

        internal void ClearFilters()
        {
            searchQuery = "";
            if (searchInput != null) searchInput.Text = "";
            currentFilter = ModelLibraryFilter.All;
            currentSort = ModelLibrarySort.DefaultOrder;
            if (filterButton != null) filterButton.Text = ModelLibraryQuery.FilterLabel(currentFilter) + "  ▾";
            if (sortButton != null) sortButton.Text = ModelLibraryQuery.SortLabel(currentSort) + "  ▾";
            ApplyFilterAndSort(true);
        }

        private void ApplyFilterAndSort(bool resetScroll)
        {
            if (officialPagePanel == null || communityPagePanel == null) return;
            string activeKey = activeDownloadEntry != null ? activeDownloadEntry.Key : null;

            List<ModelFamilyGroup> activeGroups = communityPage ? communityGroups : officialGroups;
            List<ModelRow> pageRows = communityPage ? communityRows : officialRows;

            List<ModelFamilyGroup> matched = ModelLibraryQuery.Apply(
                activeGroups, searchQuery, currentFilter, currentSort,
                ModelFolders(), activeKey, GetFit);

            var visibleRows = new List<ModelRow>(matched.Count);
            var matchedSet = new HashSet<ModelFamilyGroup>(matched);
            for (int i = 0; i < pageRows.Count; i++)
            {
                if (!matchedSet.Contains(pageRows[i].Group))
                    pageRows[i].Card.Visible = false;
            }
            for (int i = 0; i < matched.Count; i++)
            {
                for (int j = 0; j < pageRows.Count; j++)
                {
                    if (ReferenceEquals(pageRows[j].Group, matched[i]))
                    {
                        pageRows[j].Card.Visible = true;
                        visibleRows.Add(pageRows[j]);
                        break;
                    }
                }
            }
            rows = visibleRows;

            bool empty = rows.Count == 0;
            if (emptyStatePanel != null)
            {
                emptyStatePanel.Visible = empty;
                if (empty)
                {
                    officialPagePanel.Visible = false;
                    communityPagePanel.Visible = false;
                    emptyStatePanel.BringToFront();
                    CenterEmptyState();
                }
                else
                {
                    officialPagePanel.Visible = !communityPage;
                    communityPagePanel.Visible = communityPage;
                    (communityPage ? communityPagePanel : officialPagePanel).BringToFront();
                }
            }

            RefreshRows(pageRows);
            if (resetScroll) scrollOffset = 0;
            ResizeRows();
        }

        private void CenterEmptyState()
        {
            if (emptyStatePanel == null || emptyStateLabel == null || clearFiltersButton == null) return;
            float s = PageScale();
            int w = emptyStatePanel.ClientSize.Width;
            int h = emptyStatePanel.ClientSize.Height;
            int lblW = Math.Min(w - ScalePx(24f, s), ScalePx(360f, s));
            int lblH = ScalePx(24f, s);
            int btnW = ScalePx(116f, s);
            int btnH = ScalePx(30f, s);
            int totalH = lblH + ScalePx(12f, s) + btnH;
            int top = Math.Max(ScalePx(12f, s), (h - totalH) / 2);
            emptyStateLabel.SetBounds((w - lblW) / 2, top, lblW, lblH);
            clearFiltersButton.SetBounds((w - btnW) / 2, top + lblH + ScalePx(12f, s), btnW, btnH);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            LayoutForPageSize();
            PositionRuntimeStatus();
            ResizeRows();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (rowsPanel == null || scrollBar == null || footerStatus == null || returnWizardButton == null) return;
            LayoutForPageSize();
            ResizeRows();
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            catalogTimer.Start();
            if (OfflineMode.IsEnabled)
            {
                ApplyOfflineState(true);
                return;
            }
            await CheckUpdatesAsync(false, true);
        }

        private void ApplyOfflineState(bool isOffline)
        {
            if (IsDisposed) return;
            if (checkButton != null)
            {
                checkButton.Enabled = !busy && !isOffline;
                checkButton.Text = isOffline
                    ? UiLanguage.T("离线模式", "Offline")
                    : UiLanguage.T("检查更新", "Check for updates");
            }
            if (isOffline && footerStatus != null && !busy)
            {
                footerStatus.ForeColor = DashboardPalette.Warning;
                footerStatus.Text = UiLanguage.T(
                    "离线模式：仅显示内置目录与本机已安装模型，不访问外网。",
                    "Offline mode: showing built-in catalog and local models only.");
            }
            RefreshRows();
        }

        protected override void OnUiScaleApplied()
        {
            base.OnUiScaleApplied();
            LayoutForPageSize();
            PositionRuntimeStatus();
            ResizeRows();
        }

        private int ScalePx(float logical, float scale)
        {
            return (int)Math.Round(logical * Math.Max(0.5f, scale));
        }

        private float PageScale()
        {
            float scale = EffectiveScale;
            if (scale <= 0.05f) scale = UiScale.For(this);
            return scale > 0.05f ? scale : 1f;
        }

        private void LayoutForPageSize()
        {
            if (rowsPanel == null || scrollBar == null || footerStatus == null) return;
            float s = PageScale();
            int W = ClientSize.Width;
            int H = ClientSize.Height;
            if (W <= 0 || H <= 0) return;
            bool showProgress = progressBar != null && progressBar.Visible;
            int pad = ScalePx(IsHostedInWindow ? 1f : 16f, s);
            int contentW = Math.Max(ScalePx(360f, s), W - pad * 2);
            int rowsW = Math.Max(ScalePx(200f, s), contentW - ScalePx(16f, s));

            int statusW = runtimeStatusLabel != null ? runtimeStatusLabel.PreferredWidth : 0;
            int tabsAvail = Math.Max(ScalePx(160f, s), contentW - statusW - ScalePx(10f, s));
            int tabGap = ScalePx(6f, s);
            int tab1W = Math.Min(ScalePx(170f, s),
                Math.Max(ScalePx(90f, s), (tabsAvail - tabGap) * 55 / 100));
            int tab2W = Math.Max(ScalePx(90f, s),
                Math.Min(ScalePx(190f, s), tabsAvail - tabGap - tab1W));
            int tabH = ScalePx(26f, s);
            officialTab.SetBounds(pad, ScalePx(8f, s), tab1W, tabH);
            communityTab.SetBounds(officialTab.Right + tabGap, ScalePx(8f, s), tab2W, tabH);

            // Search + filter + sort toolbar row.
            int toolY = ScalePx(40f, s);
            int toolH = ScalePx(26f, s);
            int toolGap = ScalePx(8f, s);
            int filterW = Math.Max(ScalePx(116f, s), Math.Min(ScalePx(148f, s), ButtonTextWidth(filterButton) + ScalePx(22f, s)));
            int sortW = Math.Max(ScalePx(112f, s), Math.Min(ScalePx(140f, s), ButtonTextWidth(sortButton) + ScalePx(22f, s)));
            int searchW = Math.Max(ScalePx(120f, s), contentW - filterW - sortW - toolGap * 2);
            searchInput.SetBounds(pad, toolY, searchW, toolH);
            filterButton.SetBounds(searchInput.Right + toolGap, toolY, filterW, toolH);
            sortButton.SetBounds(filterButton.Right + toolGap, toolY, sortW, toolH);

            bool hasBanner = engineBanner != null && engineBanner.Visible;
            bool hasSubtitle = subtitleLabel != null && communityPage && !string.IsNullOrWhiteSpace(subtitleLabel.Text);
            if (hasBanner)
            {
                int bannerY = ScalePx(70f, s);
                int bannerH = ScalePx(22f, s);
                engineBanner.SetBounds(pad, bannerY, contentW, bannerH);
                LayoutEngineBanner();
            }

            subtitleLabel.Visible = hasSubtitle;
            subtitleLabel.SetBounds(pad, ScalePx(hasBanner ? 94f : 72f, s), contentW, ScalePx(18f, s));

            int top = ScalePx(hasBanner ? (hasSubtitle ? 114f : 96f) : (hasSubtitle ? 94f : 74f), s);
            int gap = ScalePx(8f, s);
            int btnH = ScalePx(32f, s);
            int btnY = H - ScalePx(4f, s) - btnH;
            int openW = Math.Max(ScalePx(120f, s), ButtonTextWidth(openFolderButton) + ScalePx(24f, s));
            int checkW = Math.Max(ScalePx(96f, s), ButtonTextWidth(checkButton) + ScalePx(24f, s));
            int foldersW = Math.Max(ScalePx(108f, s), ButtonTextWidth(modelFoldersButton) + ScalePx(24f, s));
            int closeW = Math.Max(ScalePx(96f, s), ButtonTextWidth(closeButton) + ScalePx(24f, s));
            int pauseW = Math.Max(ScalePx(74f, s), ButtonTextWidth(pauseButton) + ScalePx(24f, s));
            int returnW = Math.Max(ScalePx(128f, s), ButtonTextWidth(returnWizardButton) + ScalePx(28f, s));
            int right = pad + contentW;
            if (HasWizardReturn)
            {
                returnWizardButton.SetBounds(right - returnW, btnY, returnW, btnH);
                right -= returnW + gap;
            }
            closeButton.SetBounds(right - closeW, btnY, closeW, btnH);
            if (!HasWizardReturn || activeDownloadEntry != null || pauseButton.Visible)
                right -= closeW + gap;
            pauseButton.SetBounds(right - pauseW, btnY, pauseW, btnH);
            if (pauseButton.Visible) right -= pauseW + gap;
            int extra = pad + openW + gap + checkW + gap + foldersW > right ? btnH + gap : 0;
            openFolderButton.SetBounds(pad, btnY - extra, openW, btnH);
            checkButton.SetBounds(pad + openW + gap, btnY - extra, checkW, btnH);
            modelFoldersButton.SetBounds(pad + openW + gap + checkW + gap, btnY - extra, foldersW, btnH);

            int footerY = btnY - extra - ScalePx(showProgress ? 46f : 24f, s);
            int rowsH = Math.Max(ScalePx(48f, s), footerY - top - ScalePx(4f, s));
            rowsPanel.SetBounds(pad, top, rowsW, rowsH);
            scrollBar.SetBounds(rowsPanel.Right + ScalePx(5f, s), top, ScalePx(10f, s), rowsH);
            footerStatus.SetBounds(pad, footerY, contentW, ScalePx(18f, s));
            int amountW = (int)(contentW * 0.55f);
            downloadAmount.SetBounds(pad, footerY, amountW, ScalePx(18f, s));
            downloadRate.SetBounds(pad + amountW, footerY, contentW - amountW, ScalePx(18f, s));
            progressBar.SetBounds(pad, btnY - extra - ScalePx(20f, s), contentW, ScalePx(8f, s));
            PositionRuntimeStatus();
        }

        private static int ButtonTextWidth(FlatButton button)
        {
            if (button == null || button.IsDisposed) return 0;
            return UiText.Measure(button.Text ?? "", button.Font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
        }

        private void PositionRuntimeStatus()
        {
            if (runtimeStatusLabel == null || runtimeStatusLabel.IsDisposed)
            {
                return;
            }
            float s = PageScale();
            runtimeStatusLabel.Location = new Point(
                Math.Max(ScalePx(16f, s),
                    ClientSize.Width - ScalePx(IsHostedInWindow ? 4f : 16f, s) - runtimeStatusLabel.PreferredWidth),
                ScalePx(12f, s));
            runtimeStatusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        }

        private UiBufferedPanel CreatePagePanel()
        {
            var page = new UiBufferedPanel();
            page.Dock = DockStyle.Fill;
            page.BackColor = Color.Transparent;
            page.AutoScroll = false;
            page.Visible = false;
            page.MouseWheel += RowMouseWheel;
            return page;
        }

        private void AddRow(ModelFamilyGroup group, List<ModelRow> target, Panel hostPanel)
        {
            var card = new ModelLibraryRow(group);
            card.Size = new Size(650, 90);
            card.Visible = false;
            var row = new ModelRow(group, card);
            card.SourceClicked += delegate
            {
                ModelCatalogEntry selected = group.SelectedEntry;
                if (selected != null) OpenExternal(selected.SourceUrl);
            };
            card.DetailsClicked += delegate { OpenDetails(row); };
            card.VariantRequested += delegate { OpenVariantMenu(row); };
            card.MouseWheel += RowMouseWheel;
            card.Action.MouseWheel += RowMouseWheel;
            card.VariantButton.MouseWheel += RowMouseWheel;
            card.Action.Click += async delegate
            {
                ModelCatalogEntry selected = group.SelectedEntry;
                if (selected == null) return;
                if (busy)
                {
                    if (activeDownloadEntry != null &&
                        string.Equals(activeDownloadEntry.Key, selected.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        CancelActiveDownload(false);
                    }
                    return;
                }
                await DownloadAsync(selected);
            };
            hostPanel.Controls.Add(card);
            target.Add(row);
        }

        private void OpenVariantMenu(ModelRow row)
        {
            if (row == null || !row.Group.HasMultipleVariants) return;
            var variants = row.Group.Variants;
            var labels = new string[variants.Count];
            var details = new string[variants.Count];
            for (int i = 0; i < variants.Count; i++)
            {
                ModelCatalogEntry v = variants[i];
                bool installed = FindInstalledFolder(v) != null;
                bool active = busy && activeDownloadEntry != null &&
                    string.Equals(activeDownloadEntry.Key, v.Key, StringComparison.OrdinalIgnoreCase);
                string tag = active ? UiLanguage.T(" · 下载中", " · Downloading")
                    : (installed ? UiLanguage.T(" · 已安装", " · Installed") : "");
                labels[i] = v.EffectiveVariantLabel + " · " + v.SizeText + tag;
                ModelFitAssessment fit = GetFit(v);
                details[i] = fit != null ? (fit.BadgeText + " · " + fit.ReasonText) : "";
            }
            TrackActivePopup(OptionPopup.ShowToggle(row.Card.VariantButton, labels, details,
                row.Group.SelectedIndex, delegate(int idx)
            {
                if (idx < 0 || idx >= variants.Count) return;
                row.Group.SelectedIndex = idx;
                ModelCatalogGrouping.SaveVariantPreference(row.Group, variants[idx]);
                row.Card.SyncFromGroup();
                RefreshRows(communityPage ? communityRows : officialRows);
                row.Card.Invalidate();
            }, this));
        }

        private void OpenDetails(ModelRow row)
        {
            if (row == null || row.Group.SelectedEntry == null) return;
            ModelDetailsDialog.ShowDetails(this, row.Group, modelsFolder, engineRoot, fitContext,
                delegate(ModelCatalogEntry picked)
                {
                    if (picked != null)
                    {
                        int idx = row.Group.FindVariantIndex(picked.Key);
                        if (idx >= 0)
                        {
                            row.Group.SelectedIndex = idx;
                            ModelCatalogGrouping.SaveVariantPreference(row.Group, picked);
                            row.Card.SyncFromGroup();
                        }
                    }
                    RefreshFitContext();
                    RefreshRows();
                }, ModelFolders());
        }

        private void ShowPage(bool community)
        {
            if (pageReady && communityPage == community)
            {
                return;
            }
            CloseActivePopup();

            Control outgoingPage = pageReady
                ? (community ? officialPagePanel : communityPagePanel)
                : null;
            Control incomingPage = community ? communityPagePanel : officialPagePanel;
            Action apply = delegate
            {
                communityPage = community;
                subtitleLabel.Text = community
                    ? UiLanguage.T("第三方社区构建，非 Basalt 官方发布；请自行确认来源、许可与安全风险。",
                        "Third-party community builds, not official Basalt releases; verify source, license and safety.")
                    : "";
                UiMotion.Stop(subtitleLabel, "subtitle");
                subtitleLabel.ForeColor = DashboardPalette.Muted;

                UpdateTabStyle();
                scrollOffset = 0;
                if (outgoingPage != null && outgoingPage != incomingPage)
                {
                    outgoingPage.Visible = false;
                }
                incomingPage.Visible = true;
                if (incomingPage.Dock == DockStyle.Fill)
                {
                    incomingPage.Bounds = new Rectangle(0, 0,
                        rowsPanel.ClientSize.Width, rowsPanel.ClientSize.Height);
                }
                incomingPage.BringToFront();
                LayoutForPageSize();
                ApplyFilterAndSort(true);
                rowsPanel.PerformLayout();
                pageReady = true;
            };

            UiPageTransition.TransitionSurface(this, rowsPanel, apply, 0, false);
        }

        private void UpdateTabStyle()
        {
            if (officialTab == null || communityTab == null) return;
            ApplyTabStyle(officialTab, !communityPage);
            ApplyTabStyle(communityTab, communityPage);
        }

        private static void ApplyTabStyle(FlatButton tab, bool selected)
        {
            tab.AnimatePalette(
                selected ? DashboardPalette.SelectionBack : DashboardPalette.ButtonBack,
                selected ? DashboardPalette.SelectionBack : DashboardPalette.ButtonHoverBack,
                selected ? DashboardPalette.SelectionBack : DashboardPalette.ButtonPressedBack,
                selected ? DashboardPalette.Accent : DashboardPalette.Text,
                selected ? DashboardPalette.SelectionEdge : DashboardPalette.Stroke,
                0);
        }

        private void ResizeRows()
        {
            if (rowsPanel == null) return;
            int width = Math.Max(200, rowsPanel.ClientSize.Width - 2);
            ResizePageRows(rows, width);
            UpdateScrollBar();
        }

        private void ResizePageRows(List<ModelRow> pageRows, int width)
        {
            for (int i = 0; i < pageRows.Count; i++)
            {
                int height = pageRows[i].Card.PreferredHeightForWidth(width);
                pageRows[i].Card.Size = new Size(width, height);
            }
            PositionRows(pageRows);
        }

        private void PositionRows(List<ModelRow> pageRows)
        {
            int gap = RowGap();
            int y = -scrollOffset;
            for (int i = 0; i < pageRows.Count; i++)
            {
                pageRows[i].Card.Top = y;
                y += pageRows[i].Card.Height + gap;
            }
        }

        private void UpdateScrollBar()
        {
            if (scrollBar == null || rowsPanel == null) return;
            int viewport = rowsPanel.ClientSize.Height;
            scrollBar.Configure(Math.Max(0, ContentHeight() - viewport), viewport, scrollOffset);
            ApplyScroll(scrollOffset);
        }

        private int RowGap()
        {
            return Math.Max(1, (int)Math.Round(5f * Math.Max(1f, UiScale.For(this))));
        }

        private int ContentHeight()
        {
            if (rows == null || rows.Count == 0) return 0;
            int gap = RowGap();
            int total = 0;
            for (int i = 0; i < rows.Count; i++) total += rows[i].Card.Height + gap;
            return Math.Max(0, total - gap);
        }

        private void ApplyScroll(int offset)
        {
            CloseActivePopup();
            UiPageTransition.Finish(this);
            if (rowsPanel == null || rows == null || rows.Count == 0)
            {
                scrollOffset = 0;
                return;
            }
            int maximum = Math.Max(0, ContentHeight() - rowsPanel.ClientSize.Height);
            int next = Math.Max(0, Math.Min(maximum, offset));
            scrollOffset = next;
            PositionRows(rows);
            if (scrollBar != null && scrollBar.Value != scrollOffset)
            {
                scrollBar.Value = scrollOffset;
            }
        }

        private void RowMouseWheel(object sender, MouseEventArgs e)
        {
            if (scrollBar == null || !scrollBar.Visible) return;
            int lines = SystemInformation.MouseWheelScrollLines;
            int distance = lines > 0
                ? Math.Max(24, lines * 24)
                : Math.Max(24, rowsPanel.ClientSize.Height);
            ApplyScroll(scrollOffset - Math.Sign(e.Delta) * distance);
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
        }

        private void RefreshRows()
        {
            RefreshRows(officialRows);
            RefreshRows(communityRows);
        }

        private void RefreshRows(List<ModelRow> pageRows)
        {
            string activeKey = activeDownloadEntry != null ? activeDownloadEntry.Key : null;
            for (int i = 0; i < pageRows.Count; i++)
            {
                ModelRow row = pageRows[i];
                ModelCatalogEntry entry = row.Group.SelectedEntry;
                if (entry == null) continue;
                row.Card.Entry = entry;

                bool isThisDownloading = busy && activeKey != null &&
                    string.Equals(activeKey, entry.Key, StringComparison.OrdinalIgnoreCase);
                bool anotherVariantDownloading = busy && activeKey != null &&
                    !isThisDownloading && row.Group.FindVariantIndex(activeKey) >= 0;

                string installedFolder = FindInstalledFolder(entry);
                bool installed = installedFolder != null;
                bool update = installed && IsPrimaryFolder(installedFolder) &&
                    entry.HasUpdate(modelsFolder);
                bool partial = !installed && entry.HasPartial(modelsFolder);

                string status;
                Color statusColor;
                if (isThisDownloading)
                {
                    status = UiLanguage.T("下载中", "Downloading");
                    statusColor = DashboardPalette.Warning;
                }
                else if (update)
                {
                    status = UiLanguage.T("有新版本", "Update available");
                    statusColor = DashboardPalette.Warning;
                }
                else if (installed)
                {
                    status = installed && !IsPrimaryFolder(installedFolder)
                        ? UiLanguage.T("已安装 · 附加目录", "Installed · extra folder")
                        : UiLanguage.T("已安装", "Installed");
                    statusColor = DashboardPalette.Green;
                }
                else if (partial)
                {
                    status = UiLanguage.T("已暂停", "Paused");
                    statusColor = DashboardPalette.Warning;
                }
                else
                {
                    status = UiLanguage.T("未安装", "Not installed");
                    statusColor = DashboardPalette.Muted;
                }

                if (entry.RemoteCandidateAvailable)
                {
                    status += UiLanguage.T(" · 上游有变化", " · Upstream changed");
                }
                else if (entry.CheckFailed)
                {
                    status += UiLanguage.T(" · 未核实", " · Unverified");
                }
                else if (!string.IsNullOrEmpty(entry.UpdatedAt))
                {
                    status += (entry.MirrorOnly ? " · " : " · ") + entry.UpdatedAt;
                }
                row.Card.SetStatus(status, statusColor);

                ModelFitAssessment fit = GetFit(entry);
                string extraNote = anotherVariantDownloading
                    ? UiLanguage.T("另有一量化正在下载", "Another quant is downloading")
                    : (entry.Deprecated ? UiLanguage.T("已弃用，建议改用新版", "Deprecated") : "");
                if (fit != null)
                {
                    row.Card.SetFitInfo(fit.BadgeText, fit.StatusColor, fit.ReasonText, extraNote);
                }
                else
                {
                    row.Card.SetFitInfo("", DashboardPalette.Muted, "", extraNote);
                }

                if (isThisDownloading)
                {
                    row.Action.B3Variant = B3ButtonVariant.Secondary;
                    SetActionState(row, UiLanguage.T("暂停", "Pause"),
                        DashboardPalette.Warning, DashboardPalette.WarningBorder, true);
                }
                else if (OfflineMode.IsEnabled && !installed)
                {
                    row.Action.B3Variant = B3ButtonVariant.Secondary;
                    SetActionState(row, UiLanguage.T("离线", "Offline"),
                        DashboardPalette.Muted, DashboardPalette.Line, false);
                }
                else if (OfflineMode.IsEnabled && update)
                {
                    row.Action.B3Variant = B3ButtonVariant.Secondary;
                    SetActionState(row, UiLanguage.T("已安装", "Installed"),
                        DashboardPalette.Muted, DashboardPalette.Line, false);
                }
                else if (update)
                {
                    row.Action.B3Variant = B3ButtonVariant.Primary;
                    SetActionState(row, UiLanguage.T("更新", "Update"),
                        DashboardPalette.Accent, DashboardPalette.Accent, !busy);
                }
                else if (installed)
                {
                    row.Action.B3Variant = B3ButtonVariant.Secondary;
                    SetActionState(row, UiLanguage.T("已安装", "Installed"),
                        DashboardPalette.Muted, DashboardPalette.Line, false);
                }
                else if (partial)
                {
                    row.Action.B3Variant = B3ButtonVariant.Primary;
                    SetActionState(row, UiLanguage.T("继续下载", "Resume download"),
                        DashboardPalette.Accent, DashboardPalette.Accent, !busy);
                }
                else
                {
                    row.Action.B3Variant = B3ButtonVariant.Tonal;
                    SetActionState(row, UiLanguage.T("下载", "Download"),
                        DashboardPalette.Accent, DashboardPalette.Accent, !busy);
                }
                row.Card.Invalidate();
            }
        }

        private static void SetActionState(ModelRow row, string text, Color fore,
            Color border, bool enabled)
        {
            if (row == null || row.Action == null || row.Action.IsDisposed) return;
            FlatButton button = row.Action;
            bool changed = button.Text != text || button.ForeColor != fore ||
                button.BorderColor != border || button.Enabled != enabled;
            button.Text = text;
            button.Enabled = enabled;
            if (!changed) return;
            button.AnimatePalette(button.NormalBack, button.HoverBack,
                button.PressedBack, fore, border,
                enabled ? UiMotion.PaletteMs : 0);
        }

        private async Task DownloadAsync(ModelCatalogEntry entry)
        {
            if (busy || download != null || entry == null) return;
            if (OfflineMode.IsEnabled)
            {
                footerStatus.ForeColor = DashboardPalette.Warning;
                footerStatus.Text = OfflineMode.DisabledNoticeText();
                return;
            }
            string existingInstalled = FindInstalledFolder(entry);
            if (existingInstalled != null && !IsPrimaryFolder(existingInstalled))
            {
                footerStatus.ForeColor = DashboardPalette.Muted;
                footerStatus.Text = UiLanguage.T(
                    "该模型已存在于附加扫描目录（只读）。如需更新，请将主目录指向该目录。",
                    "This model is already in an extra read-only folder. Point the primary folder there to update it.");
                return;
            }

            if (existingInstalled == null)
            {
                ModelFitAssessment preFit = GetFit(entry);
                if (preFit != null && !preFit.EngineConfigured)
                {
                    DialogResult ans = UiPrompt.Show(this,
                        UiLanguage.T(
                            "尚未配置 Basalt 引擎，暂无法校验此模型与引擎版本的兼容性（约 " + entry.SizeText + "）。\n\n是否先去配置引擎？（选“否”将直接下载）",
                            "No Basalt engine is configured yet, so engine compatibility cannot be verified (" + entry.SizeText + ").\n\nSet up an engine first? (Choose No to download anyway.)"),
                        Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Information,
                        MessageBoxDefaultButton.Button1);
                    if (ans == DialogResult.Yes)
                    {
                        OpenSetupWizard();
                        return;
                    }
                    if (ans == DialogResult.Cancel) return;
                }
                else if (preFit != null && !preFit.EngineCompatible)
                {
                    if (UiPrompt.Show(this,
                        preFit.EngineUnverified ? UiLanguage.T(
                            preFit.EngineAssessmentText + "\n\n是否仍要下载（约 " + entry.SizeText + "）？",
                            preFit.EngineAssessmentText + "\n\nDownload anyway (" + entry.SizeText + ")?") :
                        UiLanguage.T(
                            "当前引擎不支持此模型：" + preFit.ReasonText + "\n\n是否仍要下载（约 " + entry.SizeText + "）？",
                            "Current engine cannot run this model: " + preFit.ReasonText + "\n\nDownload anyway (" + entry.SizeText + ")?"),
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    {
                        return;
                    }
                }
            }

            busy = true;
            SetBusy(true);
            footerStatus.Text = UiLanguage.T("正在核实模型版本…", "Verifying model version…");
            bool skipRepositoryCheck = entry.ModelScopeMaster;
            if (!skipRepositoryCheck)
            {
                try { await ModelCatalog.CheckAsync(modelsFolder, entry.CheckFailed); }
                catch (Exception ex) { footerStatus.Text = ex.Message; return; }
                finally
                {
                    busy = false;
                    if (!IsDisposed) { SetBusy(false); RefreshRows(); }
                }
            }
            else
            {
                busy = false;
                if (!IsDisposed) { SetBusy(false); RefreshRows(); }
            }
            if (IsDisposed) return;

            // Lock the exact audited package snapshot for the entire download.
            var snapshot = entry.Snapshot();
            if (snapshot.CheckFailed && !snapshot.ModelScopeMaster && File.Exists(snapshot.FullPath(modelsFolder)))
            {
                footerStatus.Text = UiLanguage.T("未能核实文件版本，请重新检查更新。",
                    "Could not verify the file version. Check for updates again.");
                return;
            }
            if (snapshot.CheckFailed) TrayHost.RestoreIfBackground();
            if (snapshot.CheckFailed && !snapshot.ModelScopeMaster && UiPrompt.Show(this,
                UiLanguage.T("无法核实最新版本。是否下载已知版本并校验文件？",
                    "Latest version unverified. Download and verify the known version?"),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                != DialogResult.Yes) return;
            if (snapshot.CheckFailed && snapshot.ModelScopeMaster)
            {
                footerStatus.ForeColor = DashboardPalette.Muted;
                footerStatus.Text = UiLanguage.T(
                    "Hugging Face 仓库未能核实，将使用目录内固定版本并从魔搭优先下载。",
                    "Hugging Face unverified; using the pinned catalog version with ModelScope first.");
            }
            if (!(snapshot.CheckFailed && snapshot.ModelScopeMaster))
            {
                footerStatus.Text = "";
            }
            bool replace = File.Exists(snapshot.FullPath(modelsFolder));
            if (snapshot.IsInstalled(modelsFolder))
            {
                if (!snapshot.HasUpdate(modelsFolder)) return;
                if (!ModelUpdateDialog.Confirm(this, snapshot, true, modelsFolder, GetFit(snapshot),
                    fitContext != null ? fitContext.EngineVersion : "")) return;
            }
            else if (replace)
            {
                TrayHost.RestoreIfBackground();
                string replaceMessage = snapshot.FileCount > 1
                    ? UiLanguage.T(
                        "同名分片文件不完整或未通过检查。是否重新下载整组模型？校验成功后会备份原文件。",
                        "The existing split model is incomplete or invalid. Download the whole pack again and back up the original after verification?")
                    : UiLanguage.T(
                        "同名文件未通过结构检查或暂时无法读取。是否重新下载？校验成功后会备份原文件。",
                        "The existing file is invalid or unreadable. Download again and back up the original after verification?");
                if (UiPrompt.Show(this, replaceMessage,
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            }

            busy = true;
            discardOnCancel = false;
            activeDownloadEntry = snapshot;
            activeRow = FindRowContainingKey(snapshot.Key, officialRows) ??
                FindRowContainingKey(snapshot.Key, communityRows);
            download = new CancellationTokenSource();
            bool completed = false;
            NotifyDownloadState();
            SetBusy(true);
            RefreshRows();
            progressBar.ShowProgress(null);
            footerStatus.ForeColor = DashboardPalette.Muted;
            footerStatus.Text = snapshot.DisplayName + " · " + (DownloadMirrors.PreferOfficial
                ? UiLanguage.T("正在连接 Hugging Face…", "Connecting to Hugging Face…")
                : UiLanguage.T("正在连接下载源（国内镜像优先）…",
                    "Connecting to a download source (domestic mirror first)…"));
            ShowDownloadStats(false);

            var progress = new Progress<ModelDownloadProgress>(delegate(ModelDownloadProgress info)
            {
                if (IsDisposed || download == null || download.IsCancellationRequested) return;
                ModelCatalogEntry locked = activeDownloadEntry ?? snapshot;
                if (info.Verifying)
                {
                    ShowDownloadStats(false);
                    progressBar.ShowProgress(null);
                    TrayHost.Update(this, UiLanguage.T("校验模型", "Verifying model"));
                    footerStatus.Text = locked.DisplayName + " · " +
                        UiLanguage.T("正在校验模型…", "Verifying model…");
                }
                else
                {
                    TrayHost.Update(this, info.Percent + "% · " + locked.DisplayName);
                    progressBar.ShowProgress(info.Percent);
                    ShowDownloadStats(true);
                    downloadAmount.Text = locked.DisplayName + " · " +
                        FormatBytes(info.Received) + " / " + FormatBytes(info.Total);
                    downloadRate.Text = info.BytesPerSecond > 0
                        ? FormatBytes((long)info.BytesPerSecond) + "/s   ·   " +
                            FormatRemaining(info.RemainingSeconds)
                        : UiLanguage.T("正在测速…", "Measuring speed…");
                    if (info.Slow)
                    {
                        footerStatus.ForeColor = DashboardPalette.Warning;
                        footerStatus.Text = UiLanguage.T(
                            "当前下载速度较慢。可换个网络，或开启网络加速工具后重试。",
                            "The download is slow. Try another network or a network accelerator.");
                    }
                    else
                    {
                        footerStatus.ForeColor = DashboardPalette.Muted;
                        footerStatus.Text = locked.DisplayName + " · " + (string.IsNullOrWhiteSpace(info.Source)
                            ? UiLanguage.T("正在下载模型…", "Downloading the model…")
                            : UiLanguage.T("正在从 " + info.Source + " 下载…",
                                "Downloading from " + info.Source + "…"));
                    }
                }
            });

            IDisposable activeRegistration = null;
            try
            {
                CancellationToken token = download.Token;
                Task fetchTask = Task.Run(delegate
                {
                    ModelDownload.Fetch(snapshot, modelsFolder, token, progress, replace);
                });
                activeRegistration = OfflineMode.RegisterActiveTask(
                    "model-download:" + snapshot.Key, download, fetchTask, true);
                await fetchTask;
                ModelCatalogEntry liveEntry = ModelCatalog.Find(snapshot.Key);
                if (liveEntry != null)
                {
                    liveEntry.UpdateAvailable = liveEntry.Digest != snapshot.Digest;
                    liveEntry.CheckedFolder = modelsFolder;
                }
                LastDownloadedPath = snapshot.FullPath(modelsFolder);
                InstalledAny = true;
                completed = true;
                TrayHost.Notify(UiLanguage.T("模型下载完成", "Download complete") + " · " + snapshot.DisplayName);
                progressBar.ShowProgress(100);
                ShowDownloadStats(false);
                footerStatus.ForeColor = DashboardPalette.Green;
                footerStatus.Text = UiLanguage.T("下载完成 · " + snapshot.DisplayName,
                    "Downloaded · " + snapshot.DisplayName);
            }
            catch (Exception ex)
            {
                ShowDownloadStats(false);
                bool cancelled = download == null || download.IsCancellationRequested;
                if (cancelled)
                {
                    footerStatus.ForeColor = DashboardPalette.Warning;
                    if (discardOnCancel)
                    {
                        footerStatus.Text = ModelDownload.DiscardPartial(snapshot, modelsFolder)
                            ? UiLanguage.T("已取消下载，临时文件已删除。", "Download cancelled; temporary file removed.")
                            : UiLanguage.T("已取消下载，部分临时文件未能删除。", "Cancelled; some temporary files remain.");
                    }
                    else
                    {
                        footerStatus.Text = UiLanguage.T("下载已暂停（" + snapshot.DisplayName + "），可以稍后继续。",
                            "Download paused (" + snapshot.DisplayName + "); resume later.");
                    }
                }
                else
                {
                    footerStatus.ForeColor = DashboardPalette.Red;
                    footerStatus.Text = UiLanguage.T("下载未完成，请查看运行日志。", "Download failed. See the log.");
                    FailureDialog.ShowError(this, UiLanguage.T("模型下载失败", "Model download failed"),
                        snapshot.DisplayName, ex, DiagnosticsArea.Model, null);
                }
            }
            finally
            {
                if (activeRegistration != null)
                {
                    activeRegistration.Dispose();
                    activeRegistration = null;
                }
                if (download != null)
                {
                    download.Dispose();
                    download = null;
                }
                busy = false;
                activeRow = null;
                activeDownloadEntry = null;
                NotifyDownloadState();
                Action<string> downloadedHandlers = ModelDownloaded;
                if (completed && downloadedHandlers != null)
                {
                    try { downloadedHandlers(modelsFolder); } catch { }
                }
                Action refresh = pendingFolderChange;
                pendingFolderChange = null;
                if (refresh != null) refresh();
                TrayHost.Update(this, Text);
                discardOnCancel = false;
                progressBar.HideProgress();
                ShowDownloadStats(false);
                SetBusy(false);
                RefreshRows();
            }
        }

        private async Task CheckUpdatesAsync(bool force = true, bool silent = false)
        {
            if (busy) return;
            if (OfflineMode.IsEnabled)
            {
                if (!silent && !IsDisposed)
                {
                    footerStatus.ForeColor = DashboardPalette.Warning;
                    footerStatus.Text = OfflineMode.DisabledNoticeText();
                }
                return;
            }
            if (!silent)
            {
                if (!checkButton.Enabled) return;
                checkButton.Enabled = false;
                footerStatus.ForeColor = DashboardPalette.Muted;
                footerStatus.Text = UiLanguage.T("正在检查模型清单与仓库…", "Checking catalog & repositories…");
            }
            try
            {
                string manifestNote = "";
                if (ModelCatalogStore.HasRemoteSourceConfigured)
                {
                    ModelCatalogRefreshResult mres = await ModelCatalog.RefreshManifestAsync(CancellationToken.None);
                    if (mres != null && !mres.Success && !string.IsNullOrWhiteSpace(mres.Error))
                    {
                        manifestNote = UiLanguage.T(" · 清单沿用旧版", " · Keeping cached catalog");
                    }
                }

                await ModelCatalog.CheckAsync(modelsFolder, force);
                if (IsDisposed || busy) return;

                Dictionary<string, string> keptVariants = CaptureSelectedVariants();
                UiPaint.Batch(this, delegate
                {
                    RefreshFitContext();
                    RebuildRowsFromCatalog(keptVariants, true);
                    int updates = 0, failures = 0, candidates = 0;
                    foreach (var entry in ModelCatalog.Entries)
                    {
                        if (entry.IsInstalled(modelsFolder) && entry.HasUpdate(modelsFolder)) updates++;
                        if (entry.CheckFailed) failures++;
                        if (entry.RemoteCandidateAvailable) candidates++;
                    }
                    footerStatus.ForeColor = (failures + updates + candidates) > 0
                        ? DashboardPalette.Warning : DashboardPalette.Green;
                    footerStatus.Text = UiLanguage.T("可更新 " + updates, "Updates " + updates) +
                        (candidates > 0 ? UiLanguage.T(" · 上游新变化 ", " · Upstream changes ") + candidates : "") +
                        (failures > 0 ? UiLanguage.T(" · 未核实 ", " · Unverified ") + failures : "") +
                        manifestNote +
                        UiLanguage.T(" · 点击名称查看详情", " · Click a name for details");
                });
            }
            catch (Exception ex)
            {
                if (!silent && !IsDisposed && !busy) footerStatus.Text = ex.Message;
            }
            finally { if (!silent && !IsDisposed && !busy) checkButton.Enabled = true; }
        }

        private void CancelActiveDownload(bool discard)
        {
            if (download == null || download.IsCancellationRequested) return;
            discardOnCancel = discard;
            ShowDownloadStats(false);
            footerStatus.ForeColor = DashboardPalette.Warning;
            footerStatus.Text = discard
                ? UiLanguage.T("正在取消下载…", "Cancelling download…")
                : UiLanguage.T("正在暂停下载…", "Pausing download…");
            if (activeRow != null) activeRow.Action.Enabled = false;
            if (pauseButton != null) pauseButton.Enabled = false;
            download.Cancel();
        }

        private void SetBusy(bool value)
        {
            SetPageBusy(officialRows, value);
            SetPageBusy(communityRows, value);
            if (checkButton != null) checkButton.Enabled = !value;
            bool downloading = value && (activeRow != null || activeDownloadEntry != null);
            if (pauseButton != null)
            {
                pauseButton.Visible = downloading;
                pauseButton.Enabled = downloading && download != null && !download.IsCancellationRequested;
            }
            if (closeButton != null)
            {
                closeButton.Visible = downloading || !HasWizardReturn;
                closeButton.Text = downloading
                    ? UiLanguage.T("取消下载", "Cancel download")
                    : UiLanguage.T("关闭", "Close");
                closeButton.ForeColor = downloading
                    ? DashboardPalette.Red
                    : DashboardPalette.Text;
                closeButton.BorderColor = downloading
                    ? Color.FromArgb(92, 52, 52)
                    : DashboardPalette.Stroke;
            }
            LayoutForPageSize();
        }

        private void SetPageBusy(List<ModelRow> pageRows, bool value)
        {
            string activeKey = activeDownloadEntry != null ? activeDownloadEntry.Key : null;
            for (int i = 0; i < pageRows.Count; i++)
            {
                ModelCatalogEntry sel = pageRows[i].Group.SelectedEntry;
                bool activeSelected = value && activeKey != null && sel != null &&
                    string.Equals(activeKey, sel.Key, StringComparison.OrdinalIgnoreCase);
                pageRows[i].Action.Enabled = activeSelected ||
                    (!value && pageRows[i].Action.Text != UiLanguage.T("已安装", "Installed"));
            }
        }

        private void ShowDownloadStats(bool visible)
        {
            if (footerStatus != null) footerStatus.Visible = !visible;
            if (downloadAmount != null) downloadAmount.Visible = visible;
            if (downloadRate != null) downloadRate.Visible = visible;
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 0) bytes = 0;
            const double kb = 1024d;
            const double mb = kb * 1024d;
            const double gb = mb * 1024d;
            if (bytes >= gb) return (bytes / gb).ToString("0.#") + " GB";
            if (bytes >= mb) return (bytes / mb).ToString("0.#") + " MB";
            if (bytes >= kb) return (bytes / kb).ToString("0.#") + " KB";
            return bytes + " B";
        }

        private static string FormatRemaining(double seconds)
        {
            if (double.IsNaN(seconds) || seconds < 0) return UiLanguage.T("剩余时间计算中", "Estimating");
            if (seconds <= 1) return UiLanguage.T("即将完成", "Almost done");
            int total = (int)Math.Ceiling(seconds);
            int hours = total / 3600;
            int minutes = (total % 3600) / 60;
            int secs = total % 60;
            if (hours > 0) return UiLanguage.T("剩余 " + hours + " 小时 " + minutes + " 分", hours + "h " + minutes + "m left");
            if (minutes > 0) return UiLanguage.T("剩余 " + minutes + " 分 " + secs + " 秒", minutes + "m " + secs + "s left");
            return UiLanguage.T("剩余 " + secs + " 秒", secs + "s left");
        }

        private void OpenFolder()
        {
            try
            {
                Directory.CreateDirectory(modelsFolder);
                Process.Start(new ProcessStartInfo(modelsFolder) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                FailureDialog.ShowError(this, "打开模型目录失败", modelsFolder, ex, DiagnosticsArea.Model, null);
            }
        }

        private static void OpenExternal(string url)
        {
            if (OfflineMode.IsEnabled)
            {
                UiPrompt.Show(
                    UiLanguage.T("已开启离线模式，已阻止打开外部链接：\n" + url,
                        "Offline mode is enabled; external link blocked:\n" + url),
                    UiLanguage.T("离线模式", "Offline mode"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        private static Label AddLabel(Control parent, string text, int x, int y, int width, int height,
            float size, Color color, bool bold)
        {
            var label = new Label();
            label.AutoSize = false;
            label.Location = new Point(x, y);
            label.Size = new Size(width, height);
            label.Font = new Font("Microsoft YaHei UI", size,
                bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            label.ForeColor = color;
            label.BackColor = Color.Transparent;
            label.Text = text;
            parent.Controls.Add(label);
            return label;
        }

        private static FlatButton MakeFooterButton(string text, int x, int y, int width)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(width, 28);
            button.B3Variant = B3ButtonVariant.Secondary;
            button.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
            button.BackColor = Color.Transparent;
            button.Cursor = Cursors.Hand;
            return button;
        }

        private sealed class ModelRow
        {
            internal readonly ModelFamilyGroup Group;
            internal readonly ModelLibraryRow Card;

            internal ModelRow(ModelFamilyGroup group, ModelLibraryRow card)
            {
                Group = group;
                Card = card;
            }

            internal FlatButton Action
            {
                get { return Card.Action; }
            }
        }
    }
}
