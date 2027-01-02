using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// The one log surface of the console. Every diagnostics block and the
    /// engine's launcher_run.log are read into one table, grouped by day in
    /// the date filter, and can be exported as text or CSV.
    /// </summary>
    internal sealed class LogTableForm : B3PageControl
    {
        private readonly string operationId;
        private readonly string launcherLogPath;
        private readonly DataGridView grid;
        private readonly DarkScrollBar vScroll;
        private readonly DarkScrollBar hScroll;
        private readonly Label emptyLabel;
        private readonly Label detailTitle;
        private readonly TextBox detailBox;
        private readonly DarkScrollBar detailScroll;
        private readonly Label countLabel;
        private readonly SetupInput searchBox;
        private readonly SetupSelect dateSelect;
        private readonly ContextMenuStrip dateMenu;
        private bool dateMenuSuppressNextOpen;
        private readonly FlatButton allButton;
        private readonly FlatButton infoButton;
        private readonly FlatButton warnButton;
        private readonly FlatButton errorButton;
        private readonly FlatButton exportButton;
        private readonly FlatButton folderButton;
        private readonly FlatButton refreshButton;
        private readonly Label titleLabel;
        private readonly FlatButton limitButton;
        private int displayLimit;
        private readonly Label subtitleLabel;

        private void UpdateLimits()
        {
            displayLimit = RecordLimit.Rows.Value;
            subtitleLabel.Text = string.Format(UiLanguage.T("诊断日志保留 {0} 天，列表最多显示最近 {1} 条。长日志可左右滑动查看。",
                "Log retention (days)  {0}    ·    Latest entries shown  {1} max."),
                RecordLimit.Days.Value, displayLimit);
        }
        private readonly Label searchLabel;
        private readonly CardPanel tableCard;
        private readonly CardPanel detailCard;
        private readonly Timer autoTimer;
        private readonly ToolTip gridToolTip = B3Visuals.CreateToolTip();
        private readonly Timer gridTipTimer = new Timer();
        private string pendingGridTip = "";
        private Point gridTipLocation;
        private int gridTipRow = -1;
        private int gridWheelRemainder;
        private int gridTipCol = -1;
        private bool logLayoutBusy;
        private bool narrowColumns;
        private List<LogRow> allRows = new List<LogRow>();
        private string levelFilter = "ALL";
        private string dateFilter = "";
        private long lastSignature = -1;
        private bool loading;
        private bool syncingBars;

        internal LogTableForm(string operationId, string launcherLogPath)
        {
            this.operationId = operationId ?? "";
            this.launcherLogPath = launcherLogPath ?? "";

            Text = "Basalt 控制台 · 运行日志";
            ClientSize = new Size(1000, 640);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            ShowInTaskbar = false;
            KeyPreview = true;
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) Close();
            };
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Regular,
                GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            titleLabel = AddLabel(this, UiLanguage.T("运行日志", "Run log"), 24, 16, 360, 34, 18F, true,
                DashboardPalette.Ink);
            subtitleLabel = AddLabel(this,
                "", 24, 52, 800, 20, 8.0F, false, DashboardPalette.Muted);
            UpdateLimits();
            limitButton = MakeButton(UiLanguage.T("日志上限", "Log limits"), 880, 48, 96, 28, false);
            limitButton.Click += delegate {
                int previousDays = RecordLimit.Days.Value;
                using (var dialog = new RecordLimitDialog(false))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                }
                UpdateLimits();
                if (RecordLimit.Days.Value < previousDays) DiagnosticsLog.ApplyRetention();
                Reload(true);
            };
            Controls.Add(limitButton);

            searchLabel = AddLabel(this, UiLanguage.T("搜索", "Find"), 24, 92, 34, 18, 7.6F, false,
                DashboardPalette.Muted);
            searchBox = new SetupInput();
            searchBox.Location = new Point(60, 86);
            searchBox.Size = new Size(242, 30);
            searchBox.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Regular,
                GraphicsUnit.Point);
            searchBox.TextChanged += delegate { ApplyFilter(); };
            Controls.Add(searchBox);

            dateSelect = new SetupSelect();
            dateSelect.Location = new Point(310, 86);
            dateSelect.Size = new Size(116, 30);
            dateSelect.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Regular,
                GraphicsUnit.Point);
            dateSelect.Text = UiLanguage.T("全部日期", "All dates");
            dateSelect.Click += delegate { ShowDateMenu(); };
            Controls.Add(dateSelect);

            dateMenu = new ContextMenuStrip();
            dateMenu.BackColor = DashboardPalette.CardBack;
            dateMenu.ForeColor = DashboardPalette.Ink;
            dateMenu.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Regular,
                GraphicsUnit.Point);
            dateMenu.ShowCheckMargin = true;
            dateMenu.ShowImageMargin = false;
            dateMenu.RenderMode = ToolStripRenderMode.Professional;
            dateMenu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors());
            dateMenu.Opening += delegate
            {
                dateMenuSuppressNextOpen = false;
                dateMenu.BackColor = DashboardPalette.CardBack;
                dateMenu.ForeColor = DashboardPalette.Ink;
                // B3-III: date items are rebuilt dynamically; always sync their
                // foreground/surface to the live palette so light mode stays legible.
                foreach (ToolStripItem entry in dateMenu.Items)
                {
                    entry.ForeColor = DashboardPalette.Ink;
                    entry.BackColor = DashboardPalette.CardBack;
                }
            };
            dateMenu.Closed += delegate(object sender, ToolStripDropDownClosedEventArgs e)
            {
                // ContextMenuStrip dismisses on WM_LBUTTONDOWN (via its message filter)
                // before dateSelect raises Click on mouse-up. When that dismissing
                // click landed on dateSelect itself, remember it so ShowDateMenu
                // treats the following Click as "collapse" instead of reopening.
                if (e.CloseReason != ToolStripDropDownCloseReason.AppClicked &&
                    e.CloseReason != ToolStripDropDownCloseReason.AppFocusChange)
                {
                    return;
                }
                if (dateSelect == null || dateSelect.IsDisposed || !dateSelect.IsHandleCreated) return;
                Point cursor = OptionPopup.CursorPositionOverrideForTests != null
                    ? OptionPopup.CursorPositionOverrideForTests()
                    : Cursor.Position;
                if (dateSelect.RectangleToScreen(dateSelect.ClientRectangle).Contains(cursor))
                {
                    dateMenuSuppressNextOpen = true;
                }
            };

            allButton = MakeButton(UiLanguage.T("全部", "All"), 434, 86, 58, 30, false);
            allButton.SelectedBack = DashboardPalette.SelectionBack;
            allButton.SelectedFore = DashboardPalette.Accent;
            allButton.Click += delegate { SetLevelFilter("ALL"); };
            Controls.Add(allButton);

            infoButton = MakeButton(UiLanguage.T("信息", "Info"), 498, 86, 58, 30, false);
            infoButton.SelectedBack = DashboardPalette.SuccessTint;
            infoButton.SelectedFore = DashboardPalette.Green;
            infoButton.Click += delegate { SetLevelFilter("INFO"); };
            Controls.Add(infoButton);

            warnButton = MakeButton(UiLanguage.T("警告", "Warn"), 562, 86, 58, 30, false);
            warnButton.SelectedBack = DashboardPalette.WarningTint;
            warnButton.SelectedFore = DashboardPalette.Warning;
            warnButton.Click += delegate { SetLevelFilter("WARN"); };
            Controls.Add(warnButton);

            errorButton = MakeButton(UiLanguage.T("错误", "Error"), 626, 86, 58, 30, false);
            errorButton.SelectedBack = DashboardPalette.DangerTint;
            errorButton.SelectedFore = DashboardPalette.Red;
            errorButton.Click += delegate { SetLevelFilter("ERROR"); };
            Controls.Add(errorButton);

            exportButton = MakeButton(UiLanguage.T("导出日志", "Export"), 692, 86, 86, 30, true);
            exportButton.Click += delegate { ExportLog(); };
            Controls.Add(exportButton);

            folderButton = MakeButton(UiLanguage.T("打开目录", "Open folder"), 786, 86, 104, 30, false);
            folderButton.Click += delegate { DiagnosticsLog.OpenLogFolder(); };
            Controls.Add(folderButton);

            refreshButton = MakeButton(UiLanguage.T("刷新", "Refresh"), 898, 86, 78, 30, false);
            refreshButton.Click += delegate { Reload(true); };
            Controls.Add(refreshButton);

            tableCard = new CardPanel();
            tableCard.Location = new Point(24, 126);
            tableCard.Size = new Size(952, 386);
            tableCard.FillColor = DashboardPalette.CardBack;
            tableCard.BorderColor = DashboardPalette.Line;
            tableCard.B3Style = true;
            tableCard.Radius = 9;
            Controls.Add(tableCard);

            grid = new BufferedGrid();
            grid.Location = new Point(10, 10);
            grid.Size = new Size(932, 366);
            grid.BackgroundColor = Color.FromArgb(17, 23, 30);
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.EnableHeadersVisualStyles = false;
            grid.GridColor = Color.FromArgb(30, 39, 49);
            grid.RowHeadersVisible = false;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.AllowUserToResizeColumns = true;
            grid.ReadOnly = true;
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = 32;
            grid.RowTemplate.Height = 26;
            grid.ScrollBars = ScrollBars.None;
            grid.ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText;
            grid.ShowCellToolTips = false;
            grid.DefaultCellStyle.BackColor = Color.FromArgb(17, 23, 30);
            grid.DefaultCellStyle.ForeColor = Color.FromArgb(190, 201, 212);
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(42, 53, 65);
            grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(246, 249, 252);
            grid.DefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(20, 26, 34);
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(24, 31, 40);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(154, 168, 182);
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(24, 31, 40);
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Color.FromArgb(154, 168, 182);
            grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
            grid.Columns.Add(MakeColumn("time", UiLanguage.T("时间", "Time"), 132));
            grid.Columns.Add(MakeColumn("level", UiLanguage.T("级别", "Level"), 58));
            grid.Columns.Add(MakeColumn("area", UiLanguage.T("类别", "Area"), 68));
            grid.Columns.Add(MakeColumn("operation", UiLanguage.T("操作", "Operation"), 140));
            grid.Columns.Add(MakeColumn("stage", UiLanguage.T("步骤", "Step"), 110));
            DataGridViewTextBoxColumn message = MakeColumn("message", UiLanguage.T("消息", "Message"), 300);
            message.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            message.MinimumWidth = 300;
            grid.Columns.Add(message);
            grid.SelectionChanged += delegate { UpdateDetail(); };
            grid.CellFormatting += FormatRowColor;
            grid.Scroll += delegate { SyncScrollBars(); HideGridTip(); };
            grid.MouseMove += delegate(object sender, MouseEventArgs e) { UpdateGridTip(e); };
            grid.MouseLeave += delegate { HideGridTip(); };
            gridTipTimer.Interval = B3Visuals.ToolTipInitialDelayMs;
            gridTipTimer.Tick += delegate
            {
                gridTipTimer.Stop();
                if (string.IsNullOrEmpty(pendingGridTip) || !IsHandleCreated || !Visible) return;
                try
                {
                    gridToolTip.SetToolTip(grid, pendingGridTip);
                    gridToolTip.Show(pendingGridTip, grid,
                        gridTipLocation.X + 14, gridTipLocation.Y + 20, 12000);
                }
                catch { }
            };
            grid.MouseWheel += delegate(object sender, MouseEventArgs e)
            {
                HideGridTip();
                if (vScroll == null || !vScroll.Visible) return;
                if ((gridWheelRemainder > 0 && e.Delta < 0) || (gridWheelRemainder < 0 && e.Delta > 0))
                {
                    gridWheelRemainder = 0;
                }
                gridWheelRemainder += e.Delta;
                int stepLines = SystemInformation.MouseWheelScrollLines;
                int linesPerDetent = stepLines > 0
                    ? Math.Max(1, stepLines)
                    : Math.Max(1, grid.DisplayedRowCount(false) - 1);
                int detents = gridWheelRemainder / 120;
                if (detents != 0)
                {
                    gridWheelRemainder -= detents * 120;
                    vScroll.Value = vScroll.Value - detents * linesPerDetent;
                }
            };
            tableCard.Controls.Add(grid);

            vScroll = new DarkScrollBar(false);
            vScroll.LineMode = true;
            vScroll.BackColor = Color.Transparent;
            vScroll.ValueChanged += delegate { ScrollGridVertical(); };
            tableCard.Controls.Add(vScroll);

            hScroll = new DarkScrollBar(true);
            hScroll.BackColor = Color.Transparent;
            hScroll.ValueChanged += delegate { ScrollGridHorizontal(); };
            tableCard.Controls.Add(hScroll);

            LayoutScrollBars();

            emptyLabel = new Label();
            emptyLabel.Location = new Point(10, 10);
            emptyLabel.Size = new Size(932, 366);
            emptyLabel.BackColor = Color.FromArgb(17, 23, 30);
            emptyLabel.ForeColor = Color.FromArgb(96, 109, 123);
            emptyLabel.Font = new Font("Microsoft YaHei UI", 9.0F, FontStyle.Regular,
                GraphicsUnit.Point);
            emptyLabel.TextAlign = ContentAlignment.MiddleCenter;
            emptyLabel.Text = UiLanguage.T("暂无日志\r\n安装、下载或启动服务后，这里会出现记录。", "No log entries yet. Start the service to see activity.");
            emptyLabel.Visible = true;
            tableCard.Controls.Add(emptyLabel);
            emptyLabel.BringToFront();

            detailCard = new CardPanel();
            detailCard.Location = new Point(24, 520);
            detailCard.Size = new Size(952, 96);
            detailCard.FillColor = DashboardPalette.CardBack;
            detailCard.BorderColor = DashboardPalette.Line;
            detailCard.B3Style = true;
            detailCard.Radius = 9;
            Controls.Add(detailCard);

            detailTitle = AddLabel(detailCard, UiLanguage.T("选择一条日志查看完整内容", "Select an entry to see details"), 12, 8, 700, 18,
                7.6F, true, DashboardPalette.Ink);
            countLabel = AddLabel(detailCard, "", 736, 8, 204, 18, 7.2F, false,
                DashboardPalette.Muted);
            countLabel.TextAlign = ContentAlignment.MiddleRight;

            detailBox = new TextBox();
            detailBox.Location = new Point(12, 30);
            detailBox.Size = new Size(928, 56);
            detailBox.Multiline = true;
            detailBox.ReadOnly = true;
            detailBox.ScrollBars = ScrollBars.None;
            detailBox.BorderStyle = BorderStyle.None;
            detailBox.BackColor = Color.FromArgb(17, 23, 30);
            detailBox.ForeColor = Color.FromArgb(186, 198, 210);
            detailBox.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular,
                GraphicsUnit.Point);
            detailBox.Text = "";
            detailCard.Controls.Add(detailBox);

            detailScroll = new DarkScrollBar(false);
            detailScroll.LineMode = true;
            detailScroll.BackColor = Color.Transparent;
            detailScroll.ValueChanged += delegate { ScrollDetailTo(detailScroll.Value); };
            detailCard.Controls.Add(detailScroll);
            detailScroll.BringToFront();
            detailBox.MouseWheel += delegate(object sender, MouseEventArgs e)
            {
                SendMessage(detailBox.Handle, EmLineScroll, IntPtr.Zero,
                    new IntPtr(e.Delta > 0 ? -3 : 3));
                SyncDetailScroll();
            };
            detailBox.KeyUp += delegate { SyncDetailScroll(); };

            SetLevelFilter("ALL");

            autoTimer = new Timer();
            autoTimer.Interval = 2500;
            autoTimer.Tick += delegate { Reload(false); };

            ApplyGridMetrics();
            // Load the first page before the window becomes visible so the
            // table never first paints empty and then fills in afterwards.
            Reload(true);
            ApplyResponsiveLogLayout();
        }

        internal static void Show(IWin32Window owner, string operationId, string launcherLogPath)
        {
            ControlForm host = null;
            var pageOwner = owner as B3PageControl;
            if (pageOwner != null)
            {
                host = pageOwner.WindowHost;
                if (host == null) host = pageOwner.Owner as ControlForm;
            }
            if (host == null) host = owner as ControlForm;
            if (host == null)
            {
                Form f = owner as Form;
                if (f == null)
                {
                    Control c = owner as Control;
                    if (c != null) f = c.FindForm();
                }
                int guard = 0;
                while (host == null && f != null && guard++ < 16)
                {
                    host = f as ControlForm;
                    if (host == null) host = f.Owner as ControlForm;
                    f = f.Owner;
                }
            }
            if (host != null && !host.IsDisposed && host.IsHandleCreated && host.CanHostPages)
            {
                string op = operationId;
                string logPath = launcherLogPath;
                host.BeginInvoke(new Action(delegate
                {
                    if (!host.IsDisposed && !host.Disposing) host.OpenLogsPage(op, logPath);
                }));
                return;
            }
            using (var form = new LogTableForm(operationId, launcherLogPath))
            {
                form.ShowDialog(UiPrompt.TopOwner(owner));
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            autoTimer.Start();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyResponsiveLogLayout();
        }

        protected override void OnUiScaleApplied()
        {
            base.OnUiScaleApplied();
            ApplyResponsiveLogLayout();
            ApplyGridMetrics();
        }

        private static void PlaceLogControl(Control control, int x, int y,
            int width, int height, float scale)
        {
            control.Bounds = new Rectangle(
                (int)Math.Round(x * scale),
                (int)Math.Round(y * scale),
                (int)Math.Round(width * scale),
                (int)Math.Round(height * scale));
        }

        private void ApplyResponsiveLogLayout()
        {
            if (logLayoutBusy || titleLabel == null || subtitleLabel == null ||
                searchLabel == null || searchBox == null || dateSelect == null ||
                allButton == null || infoButton == null || warnButton == null ||
                errorButton == null || exportButton == null || folderButton == null ||
                refreshButton == null || tableCard == null || detailCard == null ||
                grid == null || emptyLabel == null || detailTitle == null ||
                countLabel == null || detailBox == null)
            {
                return;
            }
            logLayoutBusy = true;
            try
            {
                float scale = EffectiveScale;
                if (scale <= 0.01f) scale = 1f;
                int logicalWidth = Math.Max(520,
                    (int)Math.Floor(ClientSize.Width / scale));
                int logicalHeight = Math.Max(320,
                    (int)Math.Floor(ClientSize.Height / scale));
                int left = 1;
                int contentWidth = Math.Max(300, logicalWidth - 2);
                int right = left + contentWidth;
                bool compact = logicalWidth < 1000;

                titleLabel.Visible = false;
                PlaceLogControl(subtitleLabel, left, 2, contentWidth - 104, 24, scale);
                PlaceLogControl(limitButton, right - 96, 0, 96, 27, scale);
                int tableTop = 72;
                if (!compact)
                {
                    PlaceLogControl(searchLabel, left, 38, 34, 18, scale);
                    PlaceLogControl(searchBox, 37, 32, right - 711, 30, scale);
                    PlaceLogControl(dateSelect, right - 666, 32, 116, 30, scale);
                    PlaceLogControl(allButton, right - 542, 32, 58, 30, scale);
                    PlaceLogControl(infoButton, right - 478, 32, 58, 30, scale);
                    PlaceLogControl(warnButton, right - 414, 32, 58, 30, scale);
                    PlaceLogControl(errorButton, right - 350, 32, 58, 30, scale);
                    PlaceLogControl(exportButton, right - 284, 32, 86, 30, scale);
                    PlaceLogControl(folderButton, right - 190, 32, 104, 30, scale);
                    PlaceLogControl(refreshButton, right - 78, 32, 78, 30, scale);
                }
                else
                {
                    PlaceLogControl(searchLabel, left, 38, 34, 18, scale);
                    int dateWidth = 116;
                    int dateX = right - dateWidth;
                    int searchX = left + 36;
                    int searchWidth = Math.Max(90, dateX - 8 - searchX);
                    PlaceLogControl(searchBox, searchX, 32, searchWidth, 30, scale);
                    PlaceLogControl(dateSelect, dateX, 32, dateWidth, 30, scale);

                    int filterRowWidth = 58 * 4 + 4 * 3;
                    int actionRowWidth = 86 + 104 + 78 + 6 * 2;
                    int totalRowWidth = filterRowWidth + 6 + actionRowWidth;
                    if (totalRowWidth <= contentWidth)
                    {
                        int x = left;
                        int y = 68;
                        PlaceLogControl(allButton, x, y, 58, 30, scale); x += 62;
                        PlaceLogControl(infoButton, x, y, 58, 30, scale); x += 62;
                        PlaceLogControl(warnButton, x, y, 58, 30, scale); x += 62;
                        PlaceLogControl(errorButton, x, y, 58, 30, scale); x = right - actionRowWidth;
                        PlaceLogControl(exportButton, x, y, 86, 30, scale); x += 86 + 6;
                        PlaceLogControl(folderButton, x, y, 104, 30, scale); x += 104 + 6;
                        PlaceLogControl(refreshButton, x, y, 78, 30, scale);
                        tableTop = 106;
                    }
                    else
                    {
                        int x = left;
                        int y = 68;
                        PlaceLogControl(allButton, x, y, 58, 30, scale); x += 62;
                        PlaceLogControl(infoButton, x, y, 58, 30, scale); x += 62;
                        PlaceLogControl(warnButton, x, y, 58, 30, scale); x += 62;
                        PlaceLogControl(errorButton, x, y, 58, 30, scale);
                        x = left;
                        y = 104;
                        PlaceLogControl(exportButton, x, y, 86, 30, scale); x += 90;
                        PlaceLogControl(folderButton, x, y, 104, 30, scale); x += 108;
                        PlaceLogControl(refreshButton, x, y, 78, 30, scale);
                        tableTop = 142;
                    }
                }

                int detailHeight = logicalHeight < 520 ? 84 : 96;
                int bottomMargin = 2;
                int detailY = logicalHeight - detailHeight - bottomMargin;
                int tableHeight = Math.Max(80, detailY - 8 - tableTop);
                if (detailY < tableTop + tableHeight + 8)
                {
                    detailY = tableTop + tableHeight + 8;
                }
                PlaceLogControl(tableCard, left, tableTop, contentWidth, tableHeight, scale);
                PlaceLogControl(detailCard, left, detailY, contentWidth, detailHeight, scale);

                int scrollBarLogical = 10;
                int gridWidth = Math.Max(120, contentWidth - 20 - scrollBarLogical);
                int gridHeight = Math.Max(50, tableHeight - 20 - scrollBarLogical);
                PlaceLogControl(grid, 10, 10, gridWidth, gridHeight, scale);
                if (narrowColumns != (gridWidth < 800)) ApplyColumnWidths(scale);
                PlaceLogControl(emptyLabel, 10, 10, gridWidth, gridHeight, scale);

                int innerWidth = Math.Max(160, contentWidth - 24);
                int countWidth = compact ? 110 : 204;
                int detailTitleWidth = Math.Max(120, innerWidth - countWidth - 24);
                int countX = 12 + detailTitleWidth + 24;
                if (countX + countWidth > contentWidth - 12)
                {
                    countWidth = Math.Max(60, contentWidth - 12 - countX);
                }
                PlaceLogControl(detailTitle, 12, 8, detailTitleWidth, 18, scale);
                PlaceLogControl(countLabel, countX, 8, countWidth, 18, scale);
                int detailBoxHeight = Math.Max(24, detailHeight - 40);
                PlaceLogControl(detailBox, 12, 30, Math.Max(120, innerWidth - scrollBarLogical), detailBoxHeight, scale);
                LayoutScrollBars();
                SyncScrollBars();
            }
            finally
            {
                logLayoutBusy = false;
            }
        }

        private void UpdateGridTip(MouseEventArgs e)
        {
            string tip = "";
            int rowIndex = -1, colIndex = -1;
            DataGridView.HitTestInfo hit = grid.HitTest(e.X, e.Y);
            if (hit.RowIndex >= 0 && hit.ColumnIndex >= 0 &&
                hit.RowIndex < grid.Rows.Count && hit.ColumnIndex < grid.Columns.Count)
            {
                rowIndex = hit.RowIndex;
                colIndex = hit.ColumnIndex;
                tip = grid.Rows[rowIndex].Cells[colIndex].ToolTipText ?? "";
            }
            if (rowIndex == gridTipRow && colIndex == gridTipCol &&
                string.Equals(tip, pendingGridTip, StringComparison.Ordinal))
            {
                gridTipLocation = e.Location;
                return;
            }
            HideGridTip();
            gridTipRow = rowIndex;
            gridTipCol = colIndex;
            pendingGridTip = tip;
            gridTipLocation = e.Location;
            if (string.IsNullOrEmpty(pendingGridTip)) return;
            gridTipTimer.Start();
        }

        private void HideGridTip()
        {
            gridTipTimer.Stop();
            gridTipRow = gridTipCol = -1;
            pendingGridTip = "";
            try
            {
                gridToolTip.Hide(grid);
                gridToolTip.SetToolTip(grid, "");
            }
            catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                HideGridTip();
                gridToolTip.Dispose();
                gridTipTimer.Dispose();
                if (autoTimer != null)
                {
                    autoTimer.Stop();
                    autoTimer.Dispose();
                }
            }
            base.Dispose(disposing);
        }

        private void ApplyColumnWidths(float scale)
        {
            narrowColumns = grid.Width < Scale(800, scale);
            int[] widths = narrowColumns
                ? new int[] { 116, 56, 62, 106, 82 }
                : new int[] { 132, 58, 68, 140, 110 };
            for (int i = 0; i < widths.Length && i < grid.Columns.Count; i++)
            {
                grid.Columns[i].Width = Scale(widths[i], scale);
            }
        }

        private void ApplyGridMetrics()
        {
            float scale = EffectiveScale <= 0f ? 1f : EffectiveScale;
            ApplyColumnWidths(scale);
            grid.ColumnHeadersHeight = Scale(32, scale);
            int rowHeight = Scale(26, scale);
            grid.RowTemplate.Height = rowHeight;
            grid.ColumnHeadersDefaultCellStyle.Font = Font;
            grid.DefaultCellStyle.Font = Font;
            grid.AlternatingRowsDefaultCellStyle.Font = Font;
            for (int i = 0; i < grid.Rows.Count; i++)
            {
                grid.Rows[i].Height = rowHeight;
            }
            if (grid.Rows.Count > 0)
            {
                FitMessageColumn();
            }
            LayoutScrollBars();
            SyncScrollBars();
        }

        private void LayoutScrollBars()
        {
            if (grid == null || vScroll == null || hScroll == null) return;
            float scale = EffectiveScale <= 0f ? 1f : EffectiveScale;
            int bar = Scale(10, scale);
            vScroll.Location = new Point(grid.Right, grid.Top);
            vScroll.Size = new Size(bar, grid.Height);
            hScroll.Location = new Point(grid.Left, grid.Bottom);
            hScroll.Size = new Size(grid.Width, bar);
            vScroll.BringToFront();
            hScroll.BringToFront();
            if (detailBox != null && detailScroll != null)
            {
                detailScroll.Location = new Point(detailBox.Right, detailBox.Top);
                detailScroll.Size = new Size(bar, detailBox.Height);
                detailScroll.BringToFront();
            }
        }

        private const int EmGetFirstVisibleLine = 0xCE;
        private const int EmLineScroll = 0xB6;

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam,
            IntPtr lParam);

        private void SyncDetailScroll()
        {
            if (detailScroll == null || detailBox == null || !detailBox.IsHandleCreated) return;
            int total = detailBox.GetLineFromCharIndex(detailBox.TextLength) + 1;
            int lineHeight = Math.Max(1, detailBox.Font.Height);
            int visible = Math.Max(1, detailBox.ClientSize.Height / lineHeight);
            int first = (int)SendMessage(detailBox.Handle, EmGetFirstVisibleLine,
                IntPtr.Zero, IntPtr.Zero);
            int max = Math.Max(0, total - visible);
            detailScroll.Configure(max, visible, Math.Min(first, max));
        }

        private void ScrollDetailTo(int line)
        {
            if (detailBox == null || !detailBox.IsHandleCreated) return;
            int current = (int)SendMessage(detailBox.Handle, EmGetFirstVisibleLine,
                IntPtr.Zero, IntPtr.Zero);
            if (line != current)
            {
                SendMessage(detailBox.Handle, EmLineScroll, IntPtr.Zero,
                    new IntPtr(line - current));
            }
        }

        private void SyncScrollBars()
        {
            if (syncingBars || grid == null || vScroll == null || hScroll == null) return;
            syncingBars = true;
            try
            {
                int viewRows = 1;
                try
                {
                    viewRows = Math.Max(1, grid.DisplayedRowCount(false));
                }
                catch
                {
                }
                int firstRow = 0;
                try
                {
                    if (grid.Rows.Count > 0)
                    {
                        firstRow = grid.FirstDisplayedScrollingRowIndex;
                    }
                }
                catch
                {
                }
                int maxRow = Math.Max(0, grid.Rows.Count - viewRows);
                vScroll.Configure(maxRow, viewRows, Math.Min(firstRow, maxRow));

                int viewWidth = Math.Max(1, grid.ClientSize.Width);
                int totalWidth = 0;
                for (int i = 0; i < grid.Columns.Count; i++)
                {
                    totalWidth += grid.Columns[i].Width;
                }
                int maxHorizontal = Math.Max(0, totalWidth - viewWidth);
                int offset = 0;
                try
                {
                    offset = grid.HorizontalScrollingOffset;
                }
                catch
                {
                }
                hScroll.Configure(maxHorizontal, viewWidth,
                    Math.Min(offset, maxHorizontal));
            }
            finally
            {
                syncingBars = false;
            }
        }

        private void ScrollGridVertical()
        {
            if (syncingBars || grid == null || vScroll == null) return;
            syncingBars = true;
            try
            {
                if (grid.Rows.Count > 0)
                {
                    int index = Math.Min(vScroll.Value, grid.Rows.Count - 1);
                    try
                    {
                        grid.FirstDisplayedScrollingRowIndex = index;
                    }
                    catch
                    {
                    }
                }
            }
            finally
            {
                syncingBars = false;
            }
            SyncScrollBars();
        }

        private void ScrollGridHorizontal()
        {
            if (syncingBars || grid == null || hScroll == null) return;
            syncingBars = true;
            try
            {
                grid.HorizontalScrollingOffset = hScroll.Value;
            }
            catch
            {
            }
            finally
            {
                syncingBars = false;
            }
            SyncScrollBars();
        }

        private void SetLevelFilter(string level)
        {
            levelFilter = level;
            allButton.Selected = level == "ALL";
            infoButton.Selected = level == "INFO";
            warnButton.Selected = level == "WARN";
            errorButton.Selected = level == "ERROR";
            ApplyFilter();
        }

        private void Reload(bool force)
        {
            if (loading || IsDisposed) return;
            long signature = Signature();
            if (!force && signature == lastSignature) return;
            loading = true;
            string selectedKey = SelectedKey();
            try
            {
                List<DiagnosticsEntry> entries = DiagnosticsLog.ReadEntries(
                    launcherLogPath, displayLimit);
                var rows = new List<LogRow>(entries.Count);
                for (int i = 0; i < entries.Count; i++)
                {
                    rows.Add(LogRow.From(entries[i]));
                }
                allRows = rows;
                RefreshDateChoices();
                ApplyFilter();
                RestoreSelection(selectedKey);
                if (selectedKey.Length == 0 && operationId.Length > 0)
                {
                    SelectOperation(operationId);
                }
                lastSignature = signature;
            }
            catch (Exception ex)
            {
                detailTitle.Text = UiLanguage.T("日志读取失败", "Unable to read logs");
                detailBox.Text = ex.Message;
            }
            finally
            {
                loading = false;
            }
        }

        private void RefreshDateChoices()
        {
            var dates = new List<string>();
            for (int i = 0; i < allRows.Count; i++)
            {
                string day = allRows[i].DateKey;
                if (day.Length > 0 && !dates.Contains(day)) dates.Add(day);
            }
            dates.Sort(delegate(string left, string right)
            {
                return string.Compare(right, left, StringComparison.Ordinal);
            });
            if (dateFilter.Length > 0 && !dates.Contains(dateFilter))
            {
                dateFilter = "";
            }

            dateMenu.Items.Clear();
            ToolStripMenuItem all = MakeDateItem(UiLanguage.T("全部日期", "All dates"), "");
            all.Checked = dateFilter.Length == 0;
            dateMenu.Items.Add(all);
            for (int i = 0; i < dates.Count; i++)
            {
                ToolStripMenuItem item = MakeDateItem(dates[i], dates[i]);
                item.Checked = dates[i] == dateFilter;
                dateMenu.Items.Add(item);
            }
            dateSelect.Text = dateFilter.Length == 0 ? UiLanguage.T("全部日期", "All dates") : dateFilter;
        }

        private ToolStripMenuItem MakeDateItem(string text, string value)
        {
            var item = new ToolStripMenuItem(text);
            item.Tag = value;
            item.ForeColor = DashboardPalette.Ink;
            item.BackColor = DashboardPalette.CardBack;
            item.Click += delegate
            {
                dateFilter = value;
                dateSelect.Text = text;
                ApplyFilter();
            };
            return item;
        }

        private void ShowDateMenu()
        {
            if (dateMenu.Visible)
            {
                dateMenuSuppressNextOpen = false;
                dateMenu.Close(ToolStripDropDownCloseReason.CloseCalled);
                return;
            }
            if (dateMenuSuppressNextOpen)
            {
                dateMenuSuppressNextOpen = false;
                return;
            }
            if (dateMenu.Items.Count == 0) return;
            dateMenu.Show(dateSelect, new Point(0, dateSelect.Height + 2));
        }

        private void ApplyFilter()
        {
            string query = searchBox.Text.Trim().ToLowerInvariant();
            string date = SelectedDate();
            int horizontalOffset = 0;
            int firstRow = -1;
            try
            {
                horizontalOffset = grid.HorizontalScrollingOffset;
                if (grid.Rows.Count > 0)
                {
                    firstRow = grid.FirstDisplayedScrollingRowIndex;
                }
            }
            catch
            {
            }
            grid.SuspendLayout();
            try
            {
                HideGridTip();
                grid.Rows.Clear();
                int shown = 0;
                for (int i = 0; i < allRows.Count; i++)
                {
                    LogRow row = allRows[i];
                    if (levelFilter != "ALL" && row.Level != levelFilter) continue;
                    if (date.Length > 0 && row.DateKey != date) continue;
                    if (query.Length > 0 && row.SearchText.IndexOf(query,
                            StringComparison.Ordinal) < 0) continue;
                    int index = grid.Rows.Add(row.TimeText, row.LevelText, row.AreaText,
                        row.Operation, row.Stage, row.Message);
                    DataGridViewRow gridRow = grid.Rows[index];
                    gridRow.Tag = row;
                    if (row.Message.Length > 40)
                    {
                        gridRow.Cells[5].ToolTipText = row.Message;
                    }
                    shown++;
                }
                FitMessageColumn();
                emptyLabel.Visible = shown == 0;
                if (shown == 0)
                {
                    countLabel.Text = allRows.Count == 0
                        ? "暂无日志" : "没有匹配的日志";
                }
                else if (shown == allRows.Count)
                {
                    countLabel.Text = UiLanguage.T("共 " + shown + " 条", shown + " entries");
                }
                else
                {
                    countLabel.Text = UiLanguage.T("显示 " + shown + " / 共 " + allRows.Count + " 条", shown + " / " + allRows.Count + " entries");
                }
                if (grid.Rows.Count > 0)
                {
                    if (grid.SelectedRows.Count == 0)
                    {
                        grid.Rows[0].Selected = true;
                        grid.CurrentCell = grid.Rows[0].Cells[0];
                    }
                    try
                    {
                        if (firstRow >= 0)
                        {
                            grid.FirstDisplayedScrollingRowIndex =
                                Math.Min(firstRow, grid.Rows.Count - 1);
                        }
                        grid.HorizontalScrollingOffset = Math.Max(0, horizontalOffset);
                    }
                    catch
                    {
                    }
                }
            }
            finally
            {
                grid.ResumeLayout();
            }
            SyncScrollBars();
            UpdateDetail();
        }

        private void FitMessageColumn()
        {
            if (grid.Columns.Count < 6) return;
            string longest = "";
            for (int i = 0; i < grid.Rows.Count; i++)
            {
                string text = Convert.ToString(grid.Rows[i].Cells[5].Value,
                    CultureInfo.InvariantCulture);
                if (text != null && text.Length > longest.Length)
                {
                    longest = text;
                }
            }
            int width = 300;
            if (longest.Length > 0)
            {
                width = TextRenderer.MeasureText(longest, grid.Font,
                    new Size(int.MaxValue, 200),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + 20;
                float scale = EffectiveScale <= 0f ? 1f : EffectiveScale;
                int estimated = 0;
                for (int i = 0; i < longest.Length; i++)
                {
                    estimated += longest[i] > 0x2E7F ? 14 : 8;
                }
                estimated = (int)Math.Round((estimated + 24) * scale);
                width = Math.Max(width, estimated);
            }
            grid.Columns[5].Width = Math.Max(300, Math.Min(16000, width));
        }

        private string SelectedDate()
        {
            return dateFilter;
        }

        private void RestoreSelection(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            for (int i = 0; i < grid.Rows.Count; i++)
            {
                LogRow row = grid.Rows[i].Tag as LogRow;
                if (row != null && row.Key == key)
                {
                    grid.Rows[i].Selected = true;
                    grid.CurrentCell = grid.Rows[i].Cells[0];
                    return;
                }
            }
        }

        private void SelectOperation(string operation)
        {
            if (string.IsNullOrWhiteSpace(operation)) return;
            for (int i = 0; i < grid.Rows.Count; i++)
            {
                LogRow row = grid.Rows[i].Tag as LogRow;
                if (row != null && row.OperationId == operation)
                {
                    grid.Rows[i].Selected = true;
                    grid.CurrentCell = grid.Rows[i].Cells[0];
                    try
                    {
                        grid.FirstDisplayedScrollingRowIndex = i;
                    }
                    catch
                    {
                    }
                    return;
                }
            }
        }

        private string SelectedKey()
        {
            if (grid.SelectedRows.Count == 0) return "";
            LogRow row = grid.SelectedRows[0].Tag as LogRow;
            return row == null ? "" : row.Key;
        }

        private void UpdateDetail()
        {
            LogRow row = null;
            if (grid.SelectedRows.Count > 0)
            {
                row = grid.SelectedRows[0].Tag as LogRow;
            }
            if (row == null)
            {
                detailTitle.Text = UiLanguage.T("选择一条日志查看完整内容", "Select an entry to see details");
                detailBox.Text = "";
                SyncDetailScroll();
                return;
            }
            string head = (row.Time == DateTime.MinValue ? "时间未知" : row.TimeText) +
                "　·　" + row.LevelText + "　·　" + row.AreaText + "　·　" + row.Operation;
            if (!string.IsNullOrWhiteSpace(row.Stage))
            {
                head += "　·　" + row.Stage;
            }
            detailTitle.Text = head;
            detailBox.Text = row.BuildDetail();
            detailBox.SelectionStart = 0;
            detailBox.SelectionLength = 0;
            SyncDetailScroll();
        }

        private void FormatRowColor(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= grid.Rows.Count) return;
            DataGridViewRow row = grid.Rows[e.RowIndex];
            if (row.Selected)
            {
                e.CellStyle.ForeColor = DashboardPalette.Ink;
                return;
            }
            if (e.ColumnIndex != 1)
            {
                e.CellStyle.ForeColor = e.ColumnIndex == 0 ? DashboardPalette.Muted : DashboardPalette.Text;
                return;
            }
            string level = Convert.ToString(row.Cells[1].Value,
                CultureInfo.InvariantCulture);
            if (level == "错误")
            {
                e.CellStyle.ForeColor = DashboardPalette.Red;
            }
            else if (level == "警告")
            {
                e.CellStyle.ForeColor = DashboardPalette.Warning;
            }
            else
            {
                e.CellStyle.ForeColor = DashboardPalette.Text;
            }
        }

        private void ExportLog()
        {
            if (grid.Rows.Count == 0)
            {
                UiPrompt.Show(this, "当前没有可导出的日志。", "运行日志",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var dialog = new SaveFileDialog())
            {
                dialog.Title = "导出运行日志";
                dialog.Filter = "文本日志 (*.txt)|*.txt|CSV 表格 (*.csv)|*.csv";
                dialog.FileName = "Basalt-运行日志-" +
                    DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) +
                    ".txt";
                dialog.AddExtension = true;
                dialog.OverwritePrompt = true;
                if (dialog.ShowDialog(UiPrompt.TopOwner(this)) != DialogResult.OK) return;
                try
                {
                    if (string.Equals(Path.GetExtension(dialog.FileName), ".csv",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        WriteCsv(dialog.FileName);
                    }
                    else
                    {
                        WriteText(dialog.FileName);
                    }
                    UiPrompt.Show(this,
                        "已导出 " + grid.Rows.Count + " 条日志：\r\n" + dialog.FileName,
                        "运行日志", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    FailureDialog.ShowError(this, UiLanguage.T("导出运行日志失败", "Failed to export log"),
                        dialog.FileName, ex, DiagnosticsArea.Ui, launcherLogPath);
                }
            }
        }

        private Dictionary<DateTime, string> ExportEvents()
        {
            var failures = new List<DateTime>();
            foreach (DataGridViewRow item in grid.Rows)
            {
                var row = item.Tag as LogRow;
                if (row != null && row.Level == "ERROR" && row.Time != DateTime.MinValue &&
                    (row.Area == DiagnosticsArea.Service || row.Operation == "未处理异常"))
                    failures.Add(row.Time);
            }
            return ServiceDiagnostics.CrashEvidence(failures);
        }

        private static string ExportDetail(LogRow row, Dictionary<DateTime, string> events)
        {
            string evidence;
            return row.Level == "ERROR" && events.TryGetValue(row.Time, out evidence)
                ? row.Detail + "\n" + evidence : row.Detail;
        }

        private void WriteText(string path)
        {
            var events = ExportEvents();
            using (var writer = new StreamWriter(path, false, new UTF8Encoding(true)))
            {
                writer.WriteLine("Basalt 控制台 · 运行日志");
                writer.WriteLine("导出时间: " + DateTime.Now.ToString(
                    "yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
                writer.WriteLine("控制台版本: " + LauncherUpdateChecker.CurrentVersion);
                writer.WriteLine("筛选: 级别=" + LevelFilterLabel() +
                    "　日期=" + (SelectedDate().Length == 0 ? "全部" : SelectedDate()) +
                    "　搜索=" + (searchBox.Text.Trim().Length == 0
                        ? "无" : "已应用（隐藏关键词）"));
                writer.WriteLine("条数: " + grid.Rows.Count);
                writer.WriteLine(new string('-', 78));
                for (int i = 0; i < grid.Rows.Count; i++)
                {
                    LogRow row = grid.Rows[i].Tag as LogRow;
                    if (row == null) continue;
                    writer.WriteLine(DiagnosticsLog.ForSharing("[" + ExportTime(row) + "] " + row.LevelText +
                        "  " + row.AreaText +
                        (row.OperationId.Length == 0 ? "" : "  op=" + row.OperationId)));
                    WriteTextField(writer, "操作", row.Operation);
                    WriteTextField(writer, "步骤", row.Stage);
                    WriteTextField(writer, "来源", row.Source);
                    WriteTextField(writer, "代码", row.Code);
                    WriteTextField(writer, "消息", row.Message);
                    WriteTextField(writer, "详情", ExportDetail(row, events));
                    WriteTextField(writer, "堆栈", row.Stack);
                    writer.WriteLine();
                }
            }
        }

        private static string ExportTime(LogRow row)
        {
            return row.Time == DateTime.MinValue ? row.TimeText :
                row.Time.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);
        }

        private static void WriteTextField(TextWriter writer, string name, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            string[] lines = DiagnosticsLog.ForSharing(value).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            writer.WriteLine("  " + name + ": " + lines[0]);
            for (int i = 1; i < lines.Length; i++)
            {
                writer.WriteLine("    " + lines[i]);
            }
        }

        private void WriteCsv(string path)
        {
            var events = ExportEvents();
            using (var writer = new StreamWriter(path, false, new UTF8Encoding(true)))
            {
                writer.WriteLine("时间,级别,类别,操作,步骤,来源,代码,消息,详情,堆栈,操作ID");
                for (int i = 0; i < grid.Rows.Count; i++)
                {
                    LogRow row = grid.Rows[i].Tag as LogRow;
                    if (row == null) continue;
                    writer.WriteLine(string.Join(",", new string[]
                    {
                        Csv(ExportTime(row)), Csv(row.LevelText), Csv(row.AreaText),
                        Csv(row.Operation), Csv(row.Stage), Csv(row.Source),
                        Csv(row.Code), Csv(row.Message), Csv(ExportDetail(row, events)),
                        Csv(row.Stack), Csv(row.OperationId)
                    }));
                }
            }
        }

        private static string Csv(string value)
        {
            string text = DiagnosticsLog.ForSharing(value).Replace("\r\n", " | ")
                .Replace('\r', ' ').Replace('\n', ' ');
            string trimmed = text.TrimStart();
            if (trimmed.Length > 0 && "=+-@".IndexOf(trimmed[0]) >= 0) text = "'" + text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        private string LevelFilterLabel()
        {
            if (levelFilter == "INFO") return "信息";
            if (levelFilter == "WARN") return "警告";
            if (levelFilter == "ERROR") return "错误";
            return "全部";
        }

        private long Signature()
        {
            long value = 17;
            value = value * 31 + Stamp(DiagnosticsLog.FilePath);
            value = value * 31 + Stamp(launcherLogPath);
            return value;
        }

        private static long Stamp(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return 0;
                var info = new FileInfo(path);
                return info.LastWriteTimeUtc.Ticks ^ info.Length;
            }
            catch
            {
                return 0;
            }
        }

        private static int Scale(int value, float scale)
        {
            return (int)Math.Round(value * scale);
        }

        private static DataGridViewTextBoxColumn MakeColumn(string name, string header,
            int width)
        {
            var column = new DataGridViewTextBoxColumn();
            column.Name = name;
            column.HeaderText = header;
            column.Width = width;
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
            column.Resizable = DataGridViewTriState.True;
            return column;
        }

        private static Label AddLabel(Control parent, string text, int x, int y, int width,
            int height, float size, bool bold, Color color)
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
            label.UseMnemonic = false;
            label.TextAlign = ContentAlignment.MiddleLeft;
            parent.Controls.Add(label);
            return label;
        }

        private static FlatButton MakeButton(string text, int x, int y, int width, int height,
            bool accent)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(width, height);
            button.B3Variant = accent ? B3ButtonVariant.Primary : B3ButtonVariant.Secondary;
            button.Font = new Font("Microsoft YaHei UI", 7.8F,
                accent ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            button.BackColor = Color.Transparent;
            button.Cursor = Cursors.Hand;
            return button;
        }

        private sealed class BufferedGrid : DataGridView
        {
            internal BufferedGrid()
            {
                DoubleBuffered = true;
                SetStyle(ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.AllPaintingInWmPaint, true);
            }
        }

        private sealed class DarkMenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground
            {
                get { return DashboardPalette.CardBack; }
            }

            public override Color MenuItemSelected
            {
                get { return DashboardPalette.SelectionBack; }
            }

            public override Color MenuItemSelectedGradientBegin
            {
                get { return DashboardPalette.SelectionBack; }
            }

            public override Color MenuItemSelectedGradientEnd
            {
                get { return DashboardPalette.SelectionBack; }
            }

            public override Color MenuItemBorder
            {
                get { return DashboardPalette.Accent; }
            }

            public override Color MenuBorder
            {
                get { return DashboardPalette.Line; }
            }

            public override Color ToolStripBorder
            {
                get { return DashboardPalette.Line; }
            }

            public override Color ImageMarginGradientBegin
            {
                get { return DashboardPalette.CardBack; }
            }

            public override Color ImageMarginGradientMiddle
            {
                get { return DashboardPalette.CardBack; }
            }

            public override Color ImageMarginGradientEnd
            {
                get { return DashboardPalette.CardBack; }
            }

            public override Color CheckBackground
            {
                get { return DashboardPalette.CardBack; }
            }

            public override Color CheckSelectedBackground
            {
                get { return DashboardPalette.SelectionBack; }
            }

            public override Color CheckPressedBackground
            {
                get { return DashboardPalette.SelectionBack; }
            }
        }

        private sealed class LogRow
        {
            internal DateTime Time;
            internal string TimeText = "";
            internal string Level = "";
            internal string LevelText = "";
            internal string Area = "";
            internal string AreaText = "";
            internal string Operation = "";
            internal string Stage = "";
            internal string Message = "";
            internal string Detail = "";
            internal string Stack = "";
            internal string Source = "";
            internal string Code = "";
            internal string OperationId = "";
            internal string SearchText = "";
            internal string DateKey = "";
            internal string Key = "";

            internal static LogRow From(DiagnosticsEntry entry)
            {
                var row = new LogRow();
                row.Time = entry.TimeUtc == DateTime.MinValue
                    ? DateTime.MinValue : entry.TimeUtc.ToLocalTime();
                row.TimeText = row.Time == DateTime.MinValue
                    ? "—" : row.Time.ToString("MM-dd HH:mm:ss",
                        CultureInfo.InvariantCulture);
                row.Level = string.IsNullOrWhiteSpace(entry.Level)
                    ? "INFO" : entry.Level.ToUpperInvariant();
                row.LevelText = LevelLabel(row.Level);
                row.Area = entry.Area ?? "";
                row.AreaText = AreaLabel(row.Area);
                row.Operation = entry.Operation ?? "";
                row.Stage = entry.Stage ?? "";
                row.Message = entry.Message ?? "";
                row.Detail = entry.Detail ?? "";
                row.Stack = entry.Stack ?? "";
                row.Source = entry.Source ?? "";
                row.Code = entry.Code ?? "";
                row.OperationId = entry.OperationId ?? "";
                row.DateKey = row.Time == DateTime.MinValue
                    ? "" : row.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                row.SearchText = (row.TimeText + " " + row.LevelText + " " +
                    row.AreaText + " " + row.Operation + " " + row.Stage + " " +
                    row.Message + " " + row.Detail + " " + row.Source + " " +
                    row.Code + " " + row.OperationId).ToLowerInvariant();
                row.Key = row.TimeText + "|" + row.Level + "|" + row.Area + "|" +
                    row.Operation + "|" + row.Stage + "|" + row.Message + "|" +
                    row.OperationId;
                return row;
            }

            internal string BuildDetail()
            {
                var text = new StringBuilder();
                if (!string.IsNullOrWhiteSpace(Message))
                {
                    text.AppendLine(Message);
                }
                if (!string.IsNullOrWhiteSpace(Detail))
                {
                    text.AppendLine();
                    text.AppendLine("详情：");
                    text.AppendLine(Detail);
                }
                if (!string.IsNullOrWhiteSpace(Stack))
                {
                    text.AppendLine();
                    text.AppendLine("堆栈：");
                    text.AppendLine(Stack);
                }
                var meta = new StringBuilder();
                AppendMeta(meta, "类别", AreaText);
                AppendMeta(meta, "级别", LevelText);
                AppendMeta(meta, "操作", Operation);
                AppendMeta(meta, "步骤", Stage);
                AppendMeta(meta, "来源", Source);
                AppendMeta(meta, "代码", Code);
                AppendMeta(meta, "操作 ID", OperationId);
                if (meta.Length > 0)
                {
                    text.AppendLine();
                    text.Append(meta.ToString().TrimEnd());
                }
                return text.ToString().TrimEnd();
            }

            private static void AppendMeta(StringBuilder text, string name, string value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                if (text.Length > 0) text.Append("　·　");
                text.Append(name).Append(": ").Append(value);
            }

            private static string LevelLabel(string level)
            {
                if (level == "ERROR") return "错误";
                if (level == "WARN") return "警告";
                return "信息";
            }

            private static string AreaLabel(string area)
            {
                if (area == "startup") return "启动";
                if (area == "config") return "配置";
                if (area == "env.install") return "环境安装";
                if (area == "download") return "下载";
                if (area == "update") return "更新";
                if (area == "model") return "模型";
                if (area == "service") return "服务";
                if (area == "ui") return "界面";
                if (area == "launcher") return "引擎";
                return string.IsNullOrWhiteSpace(area) ? "通用" : area;
            }
        }
    }
}
