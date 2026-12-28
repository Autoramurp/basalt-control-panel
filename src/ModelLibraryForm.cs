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
        private readonly string modelsFolder;
        private readonly List<ModelRow> officialRows = new List<ModelRow>();
        private readonly List<ModelRow> communityRows = new List<ModelRow>();
        private List<ModelRow> rows;
        private readonly Panel rowsPanel;
        private readonly UiBufferedPanel officialPagePanel;
        private readonly UiBufferedPanel communityPagePanel;
        private readonly DarkScrollBar scrollBar;
        private readonly SetupProgressBar progressBar;
        private readonly Label footerStatus;
        private readonly Label downloadAmount;
        private readonly Label downloadRate;
        private readonly Label subtitleLabel;
        private readonly Label runtimeStatusLabel;
        private readonly FlatButton officialTab;
        private readonly FlatButton communityTab;
        private readonly FlatButton checkButton;
        private readonly FlatButton openFolderButton;
        private readonly FlatButton closeButton;
        private CancellationTokenSource download;
        private ModelRow activeRow;
        private bool discardOnCancel;
        private bool busy;
        private bool communityPage;
        private bool pageReady;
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
            var library = new ModelLibraryForm(modelsFolder);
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
            var library = CreateHosted(modelsFolder, onClosed);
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
            if (shell != null && !IsHostedInWindow)
            {
                // detached instance: fall through to standalone activation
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
            // ShowDialog disables every other top-level window, including this
            // one. The library is deliberately modeless (downloads must keep
            // running and stay manageable), so immediately undo that disable.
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
        {
            this.modelsFolder = modelsFolder;

            Text = UiLanguage.T("模型库", "Model library");
            ClientSize = new Size(700, 468);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = true;
            // A modeless window must own a taskbar button, otherwise a
            // minimized library would have no way back.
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

            subtitleLabel = AddLabel(this, "", 24, 48, 652, 18, 8.2F,
                DashboardPalette.Muted, false);
            subtitleLabel.Visible = false;
            runtimeStatusLabel = AddLabel(this,
                DownloadMirrors.PreferOfficial
                    ? UiLanguage.T("Hugging Face", "Hugging Face")
                    : UiLanguage.T("国内镜像优先", "CN mirror first"),
                0, 15, 0, 20, 7.6F, DashboardPalette.Muted, false);
            runtimeStatusLabel.AutoSize = true;
            runtimeStatusLabel.TextAlign = ContentAlignment.MiddleRight;
            runtimeStatusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            PositionRuntimeStatus();

            rowsPanel = new UiBufferedPanel();
            rowsPanel.Location = new Point(24, 72);
            rowsPanel.Size = new Size(640, 314);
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

            scrollBar = new DarkScrollBar();
            scrollBar.BackColor = Color.Transparent;
            scrollBar.Location = new Point(668, 72);
            scrollBar.Size = new Size(8, 314);
            scrollBar.ValueChanged += delegate
            {
                UiPageTransition.Finish(this);
                ApplyScroll(scrollBar.Value);
            };
            Controls.Add(scrollBar);

            rows = officialRows;
            for (int i = 0; i < ModelCatalog.All.Length; i++)
            {
                AddRow(ModelCatalog.All[i], i, officialRows);
            }
            for (int i = 0; i < ModelCatalog.Community.Length; i++)
            {
                AddRow(ModelCatalog.Community[i], i, communityRows);
            }
            ShowPage(false);

            footerStatus = AddLabel(this, "", 24, 388, 652, 18, 7.5F,
                Color.FromArgb(142, 156, 171), false);
            footerStatus.TextAlign = ContentAlignment.MiddleLeft;

            downloadAmount = AddLabel(this, "", 24, 388, 330, 18, 7.5F,
                Color.FromArgb(166, 178, 191), false);
            downloadAmount.TextAlign = ContentAlignment.MiddleLeft;
            downloadAmount.Visible = false;

            downloadRate = AddLabel(this, "", 366, 388, 310, 18, 7.5F,
                Color.FromArgb(142, 156, 171), false);
            downloadRate.TextAlign = ContentAlignment.MiddleRight;
            downloadRate.Visible = false;

            progressBar = new SetupProgressBar();
            progressBar.Location = new Point(24, 410);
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
                24, 432, 140);
            openFolderButton = openFolder;
            openFolder.Icon = FlatIcon.Folder;
            openFolder.Click += delegate { OpenFolder(); };
            Controls.Add(openFolder);

            checkButton = MakeFooterButton(UiLanguage.T("检查更新", "Check for updates"),
                176, 432, 116);
            checkButton.Click += async delegate { await CheckUpdatesAsync(); };
            Controls.Add(checkButton);

            closeButton = MakeFooterButton(UiLanguage.T("关闭", "Close"), 566, 432, 110);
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

            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (download == null)
                {
                    return;
                }
                if (!IsHostedInWindow && TrayHost.IsUserClose(e.CloseReason))
                {
                    // Standalone window: keep download alive by minimizing to its taskbar button.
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
            catalogTimer.Tick += async delegate { await CheckUpdatesAsync(false, true); };
            Disposed += delegate
            {
                try
                {
                    if (download != null) download.Cancel();
                }
                catch { }
                catalogTimer.Dispose();
            };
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
            if (rowsPanel == null || scrollBar == null || footerStatus == null) return;
            LayoutForPageSize();
            ResizeRows();
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            catalogTimer.Start();
            await CheckUpdatesAsync(false, true);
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
            bool hasSubtitle = subtitleLabel != null && !string.IsNullOrWhiteSpace(subtitleLabel.Text);
            subtitleLabel.Visible = hasSubtitle;
            int top = ScalePx(hasSubtitle ? 68f : 44f, s);
            int bottomReserve = ScalePx(showProgress ? 84f : 56f, s);
            int rowsH = Math.Max(ScalePx(120f, s), H - top - bottomReserve);
            rowsPanel.SetBounds(pad, top, rowsW, rowsH);
            scrollBar.SetBounds(rowsPanel.Right + ScalePx(5f, s), top, ScalePx(10f, s), rowsH);

            subtitleLabel.SetBounds(pad, ScalePx(44f, s), contentW, ScalePx(18f, s));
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

            int btnH = ScalePx(32f, s);
            int btnY = H - ScalePx(4f, s) - btnH;
            int footerY = showProgress ? (H - ScalePx(82f, s)) : (btnY - ScalePx(22f, s));
            footerStatus.SetBounds(pad, footerY, contentW, ScalePx(18f, s));
            int amountW = (int)(contentW * 0.55f);
            downloadAmount.SetBounds(pad, footerY, amountW, ScalePx(18f, s));
            downloadRate.SetBounds(pad + amountW, footerY, contentW - amountW, ScalePx(18f, s));
            progressBar.SetBounds(pad, btnY - ScalePx(20f, s), contentW, ScalePx(8f, s));
            int openW = ScalePx(140f, s);
            int checkW = ScalePx(116f, s);
            int closeW = ScalePx(110f, s);
            if (openFolderButton != null)
                openW = Math.Max(openW, ButtonTextWidth(openFolderButton) + ScalePx(28f, s));
            checkW = Math.Max(checkW, ButtonTextWidth(checkButton) + ScalePx(28f, s));
            closeW = Math.Max(closeW, ButtonTextWidth(closeButton) + ScalePx(28f, s));
            if (openFolderButton != null)
                openFolderButton.SetBounds(pad, btnY, openW, btnH);
            checkButton.SetBounds(pad + openW + ScalePx(12f, s), btnY, checkW, btnH);
            closeButton.SetBounds(pad + contentW - closeW, btnY, closeW, btnH);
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
                    ClientSize.Width - ScalePx(24f, s) - runtimeStatusLabel.PreferredWidth),
                ScalePx(15f, s));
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

        private void AddRow(ModelCatalogEntry entry, int index, List<ModelRow> target)
        {
            var card = new ModelLibraryRow(entry);
            card.Location = new Point(0, index * 78);
            card.Size = new Size(650, 82);
            card.Visible = false;
            card.SourceClicked += delegate { OpenExternal(entry.SourceUrl); };
            card.MouseWheel += RowMouseWheel;
            card.Action.MouseWheel += RowMouseWheel;
            var row = new ModelRow(entry, card);
            card.Action.Click += async delegate
            {
                if (busy)
                {
                    if (activeRow == row)
                    {
                        CancelActiveDownload(false);
                    }
                    return;
                }
                await DownloadAsync(entry);
            };
            (target == officialRows ? officialPagePanel : communityPagePanel).Controls.Add(card);
            target.Add(row);
        }

        private void ShowPage(bool community)
        {
            if (busy || (pageReady && communityPage == community))
            {
                return;
            }

            Control outgoingPage = pageReady
                ? (community ? officialPagePanel : communityPagePanel)
                : null;
            Control incomingPage = community ? communityPagePanel : officialPagePanel;
            Action apply = delegate
            {
                communityPage = community;
                rows = community ? communityRows : officialRows;
                subtitleLabel.Text = community
                    ? UiLanguage.T("第三方社区构建，非 Basalt 官方发布；请自行确认来源、许可与安全风险。",
                        "Third-party community builds, not official Basalt releases; verify source, license and safety.")
                    : UiLanguage.T("从 Hugging Face 下载官方 Basalt 模型到 models 文件夹。",
                        "Download official Basalt models from Hugging Face into the models folder.");
                UiMotion.Stop(subtitleLabel, "subtitle");
                subtitleLabel.ForeColor = Color.FromArgb(142, 156, 171);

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
                RefreshRows(rows);
                foreach (ModelRow row in rows)
                {
                    row.Card.Visible = true;
                }
                rowsPanel.PerformLayout();
                ResizeRows();
                pageReady = true;
            };

            // Swap the whole list atomically without an entrance offset: any vertical
            // travel on the incoming page reads as a short jitter while clicking
            // between the official and community tabs.
            UiPageTransition.TransitionSurface(this, rowsPanel, apply, 0, false);
        }

        private void UpdateTabStyle()
        {
            if (officialTab == null || communityTab == null)
            {
                return;
            }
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
            ResizePageRows(officialRows, width);
            ResizePageRows(communityRows, width);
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

        private void PositionRows()
        {
            if (rows != null) PositionRows(rows);
        }

        private void UpdateScrollBar()
        {
            if (scrollBar == null || rowsPanel == null)
            {
                return;
            }

            int viewport = rowsPanel.ClientSize.Height;
            scrollBar.Configure(Math.Max(0, ContentHeight() - viewport), viewport, scrollOffset);
            ApplyScroll(scrollOffset);
        }

        private int RowGap()
        {
            return Math.Max(1, (int)Math.Round(4f * Math.Max(1f, UiScale.For(this))));
        }

        private int RowPitch()
        {
            if (rows.Count > 1)
            {
                int pitch = rows[1].Card.Top - rows[0].Card.Top;
                if (pitch > 0)
                {
                    return pitch;
                }
            }

            int cardHeight = rows.Count > 0 ? rows[0].Card.Height : 82;
            return cardHeight + RowGap();
        }

        private int ContentHeight()
        {
            if (rows == null || rows.Count == 0)
            {
                return 0;
            }

            int gap = RowGap();
            int total = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                total += rows[i].Card.Height + gap;
            }
            return Math.Max(0, total - gap);
        }

        private void ApplyScroll(int offset)
        {
            UiPageTransition.Finish(this);
            if (rowsPanel == null || rows == null || rows.Count == 0)
            {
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
            if (scrollBar == null || !scrollBar.Visible)
            {
                return;
            }

            int lines = SystemInformation.MouseWheelScrollLines;
            int distance = lines > 0
                ? Math.Max(24, lines * 24)
                : Math.Max(24, rowsPanel.ClientSize.Height);
            ApplyScroll(scrollOffset - Math.Sign(e.Delta) * distance);

            var handled = e as HandledMouseEventArgs;
            if (handled != null)
            {
                handled.Handled = true;
            }
        }

        private void RefreshRows()
        {
            RefreshRows(officialRows);
            RefreshRows(communityRows);
        }

        private void RefreshRows(List<ModelRow> pageRows)
        {
            for (int i = 0; i < pageRows.Count; i++)
            {
                ModelRow row = pageRows[i];
                bool installed = row.Entry.IsInstalled(modelsFolder);
                bool update = installed && row.Entry.HasUpdate(modelsFolder);
                bool partial = !installed && row.Entry.HasPartial(modelsFolder);
                string status;
                Color statusColor;
                if (update)
                {
                    status = UiLanguage.T(
                        "有新版本 · " + row.Entry.SizeText,
                        "Update available · " + row.Entry.SizeText);
                    statusColor = DashboardPalette.Warning;
                }
                else
                {
                    status = installed
                        ? UiLanguage.T("已安装", "Installed") + " · " + row.Entry.SizeText
                        : partial
                            ? UiLanguage.T("已暂停", "Paused") + " · " + row.Entry.SizeText
                            : UiLanguage.T("未安装", "Not installed") + " · " + row.Entry.SizeText;
                    statusColor = installed
                        ? DashboardPalette.Green
                        : partial ? DashboardPalette.Warning : DashboardPalette.Muted;
                }
                if (row.Entry.CheckFailed)
                    status += UiLanguage.T(" · 未核实", " · Unverified");
                else if (!string.IsNullOrEmpty(row.Entry.UpdatedAt))
                    status += (row.Entry.MirrorOnly ? UiLanguage.T(" · 镜像 ", " · Mirror ") :
                        UiLanguage.T(" · 更新于 ", " · Updated ")) + row.Entry.UpdatedAt + " UTC ›";
                row.Card.SetStatus(status, statusColor);

                if (update)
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
            if (row == null || row.Action == null || row.Action.IsDisposed)
            {
                return;
            }
            FlatButton button = row.Action;
            bool changed = button.Text != text || button.ForeColor != fore ||
                button.BorderColor != border || button.Enabled != enabled;
            button.Text = text;
            button.Enabled = enabled;
            if (!changed)
            {
                return;
            }
            // Text and enabled state update immediately; only the palette
            // eases so status changes read calmly without delaying the label.
            button.AnimatePalette(button.NormalBack, button.HoverBack,
                button.PressedBack, fore, border,
                enabled ? UiMotion.PaletteMs : 0);
        }

        private async Task DownloadAsync(ModelCatalogEntry entry)
        {
            if (busy || download != null)
            {
                return;
            }

            busy = true;
            SetBusy(true);
            footerStatus.Text = UiLanguage.T("正在核实模型版本…", "Verifying model version…");
            // A pinned ModelScope-first entry is verified by the pinned SHA-256
            // after download, so clicking Download never waits for Hugging Face.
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
                footerStatus.ForeColor = Color.FromArgb(142, 156, 171);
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
                if (!ModelUpdateDialog.Confirm(this, snapshot, true)) return;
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
            activeRow = FindRow(entry);
            download = new CancellationTokenSource();
            if (activeRow != null)
            {
                SetActionState(activeRow, UiLanguage.T("暂停", "Pause"),
                    DashboardPalette.Warning, DashboardPalette.WarningBorder, true);
            }
            SetBusy(true);
            progressBar.ShowProgress(null);
            footerStatus.ForeColor = Color.FromArgb(142, 156, 171);
            footerStatus.Text = DownloadMirrors.PreferOfficial
                ? UiLanguage.T("正在连接 Hugging Face…", "Connecting to Hugging Face…")
                : UiLanguage.T("正在连接下载源（国内镜像优先）…",
                    "Connecting to a download source (domestic mirror first)…");
            ShowDownloadStats(false);

            var progress = new Progress<ModelDownloadProgress>(delegate(ModelDownloadProgress info)
            {
                if (IsDisposed || download == null || download.IsCancellationRequested) return;
                if (info.Verifying)
                {
                    ShowDownloadStats(false);
                    progressBar.ShowProgress(null);
                    TrayHost.Update(this, UiLanguage.T("校验模型", "Verifying model"));
                    footerStatus.Text = UiLanguage.T(entry.DisplayName + " · 正在校验模型…",
                        entry.DisplayName + " · Verifying model…");
                    if (activeRow != null)
                    {
                        activeRow.Card.SetStatus(UiLanguage.T("校验中…", "Verifying…"),
                            DashboardPalette.Warning);
                    }
                }
                else
                {
                    TrayHost.Update(this, info.Percent + "% · " + entry.DisplayName);
                    progressBar.ShowProgress(info.Percent);
                    ShowDownloadStats(true);
                    downloadAmount.Text = UiLanguage.T("已下载 ", "Downloaded ") +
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
                        footerStatus.ForeColor = Color.FromArgb(142, 156, 171);
                        footerStatus.Text = string.IsNullOrWhiteSpace(info.Source)
                            ? UiLanguage.T("正在下载模型…", "Downloading the model…")
                            : UiLanguage.T("正在从 " + info.Source + " 下载…",
                                "Downloading from " + info.Source + "…");
                    }
                    if (activeRow != null)
                    {
                        activeRow.Card.SetStatus(
                            (string.IsNullOrEmpty(info.Source) ? UiLanguage.T("下载中", "Downloading") :
                                info.Source) + " · " +
                                FormatPercent(info),
                            DashboardPalette.Warning);
                    }
                }
            });

            try
            {
                CancellationToken token = download.Token;
                await Task.Run(delegate
                {
                    ModelDownload.Fetch(snapshot, modelsFolder, token, progress, replace);
                });
                entry.UpdateAvailable = entry.Digest != snapshot.Digest;
                entry.CheckedFolder = modelsFolder;
                InstalledAny = true;
                TrayHost.Notify(UiLanguage.T("模型下载完成", "Download complete") + " · " + entry.DisplayName);
                progressBar.ShowProgress(100);
                ShowDownloadStats(false);
                footerStatus.ForeColor = Color.FromArgb(78, 211, 154);
                footerStatus.Text = UiLanguage.T("下载完成 · " + entry.DisplayName,
                    "Downloaded · " + entry.DisplayName);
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
                        footerStatus.Text = UiLanguage.T("下载已暂停，可以稍后继续。",
                            "Download paused; resume later.");
                    }
                }
                else
                {
                    footerStatus.ForeColor = Color.FromArgb(224, 132, 132);
                    footerStatus.Text = UiLanguage.T("下载未完成，请查看运行日志。", "Download failed. See the log.");
                    FailureDialog.ShowError(this, UiLanguage.T("模型下载失败", "Model download failed"),
                        entry.DisplayName, ex, DiagnosticsArea.Model, null);
                }
            }
            finally
            {
                if (download != null)
                {
                    download.Dispose();
                    download = null;
                }
                busy = false;
                activeRow = null;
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
            if (!silent)
            {
                if (!checkButton.Enabled) return;
                checkButton.Enabled = false;
                footerStatus.ForeColor = Color.FromArgb(142, 156, 171);
                footerStatus.Text = UiLanguage.T("正在检查模型仓库…", "Checking model repositories…");
            }
            try
            {
                await ModelCatalog.CheckAsync(modelsFolder, force);
                if (IsDisposed || busy) return;
                // Apply the row metadata and the summary in one batch so the
                // library never paints half-updated rows before the footer.
                UiPaint.Batch(this, delegate
                {
                    RefreshRows();
                    int updates = 0, failures = 0, mirrors = 0;
                    foreach (var entry in ModelCatalog.Entries)
                    {
                        if (entry.HasUpdate(modelsFolder)) updates++;
                        if (entry.CheckFailed) failures++;
                        else if (entry.MirrorOnly) mirrors++;
                    }
                    footerStatus.ForeColor = failures + mirrors + updates > 0
                        ? DashboardPalette.Warning : DashboardPalette.Green;
                    footerStatus.Text = UiLanguage.T("已安装模型可更新 " + updates, "Installed updates " + updates) +
                        (failures > 0 ? UiLanguage.T(" · 未核实 ", " · Unverified ") + failures : "") +
                        (mirrors > 0 ? UiLanguage.T(" · 仅镜像 ", " · Mirror only ") + mirrors : "") +
                        UiLanguage.T(" · 点击日期查看文件提交", " · Click a date for its commit");
                });
            }
            catch (Exception ex)
            {
                if (!silent && !IsDisposed && !busy) footerStatus.Text = ex.Message;
            }
            finally { if (!silent && !IsDisposed && !busy) checkButton.Enabled = true; }
        }

        private ModelRow FindRow(ModelCatalogEntry entry)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Entry == entry)
                {
                    return rows[i];
                }
            }
            return null;
        }

        private void CancelActiveDownload(bool discard)
        {
            if (download == null || download.IsCancellationRequested)
            {
                return;
            }

            discardOnCancel = discard;
            ShowDownloadStats(false);
            footerStatus.ForeColor = DashboardPalette.Warning;
            footerStatus.Text = discard
                ? UiLanguage.T("正在取消下载…", "Cancelling download…")
                : UiLanguage.T("正在暂停下载…", "Pausing download…");
            if (activeRow != null) activeRow.Action.Enabled = false;
            download.Cancel();
        }

        private void SetBusy(bool value)
        {
            SetPageBusy(officialRows, value);
            SetPageBusy(communityRows, value);
            if (officialTab != null) officialTab.Enabled = !value;
            if (communityTab != null) communityTab.Enabled = !value;
            if (checkButton != null) checkButton.Enabled = !value;
            if (closeButton != null)
            {
                bool downloading = value && activeRow != null;
                closeButton.Text = downloading
                    ? UiLanguage.T("取消下载", "Cancel download")
                    : UiLanguage.T("关闭", "Close");
                closeButton.ForeColor = downloading
                    ? Color.FromArgb(224, 132, 132)
                    : Color.FromArgb(190, 200, 211);
                closeButton.BorderColor = downloading
                    ? Color.FromArgb(92, 52, 52)
                    : Color.FromArgb(44, 55, 68);
            }
        }

        private void SetPageBusy(List<ModelRow> pageRows, bool value)
        {
            for (int i = 0; i < pageRows.Count; i++)
            {
                bool active = value && activeRow != null && pageRows[i] == activeRow;
                pageRows[i].Action.Enabled = active ||
                    (!value && pageRows[i].Action.Text != UiLanguage.T("已安装", "Installed"));
            }
        }

        private void ShowDownloadStats(bool visible)
        {
            if (footerStatus != null) footerStatus.Visible = !visible;
            if (downloadAmount != null) downloadAmount.Visible = visible;
            if (downloadRate != null) downloadRate.Visible = visible;
        }

        private static string FormatPercent(ModelDownloadProgress info)
        {
            if (info.PercentExact > 0 && info.PercentExact < 10)
            {
                return info.PercentExact.ToString("0.0") + "%";
            }
            return info.Percent + "%";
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
            if (double.IsNaN(seconds) || seconds < 0) return "剩余时间计算中";
            if (seconds <= 1) return "即将完成";
            int total = (int)Math.Ceiling(seconds);
            int hours = total / 3600;
            int minutes = (total % 3600) / 60;
            int secs = total % 60;
            if (hours > 0) return "剩余 " + hours + " 小时 " + minutes + " 分";
            if (minutes > 0) return "剩余 " + minutes + " 分 " + secs + " 秒";
            return "剩余 " + secs + " 秒";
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
            internal readonly ModelCatalogEntry Entry;
            internal readonly ModelLibraryRow Card;

            internal ModelRow(ModelCatalogEntry entry, ModelLibraryRow card)
            {
                Entry = entry;
                Card = card;
            }

            internal FlatButton Action
            {
                get { return Card.Action; }
            }
        }
    }
}

