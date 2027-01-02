using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class SettingsForm : B3PageControl, IB3ThemedForm
    {
        private bool openWebOnStart;
        private bool originalOpenWebOnStart;
        private bool launchAtStartup;
        private bool originalLaunchAtStartup;
        private bool autoStartService;
        private bool originalAutoStartService;
        private bool english;
        private bool closeToTray;
        private bool performanceOverlay;
        private bool originalEnglish;
        private bool originalCloseToTray;
        private bool originalPerformanceOverlay;
        private int zoomPercent;
        private int originalZoomPercent;
        private int overlayOpacity;
        private int originalOverlayOpacity;
        private PerformanceOverlayMode overlayMode;
        private PerformanceOverlayMode originalOverlayMode;
        private UiThemeMode themeMode;
        private UiThemeMode originalThemeMode;
        private bool syncingControls = true;
        private bool layoutReady;
        private OptionPopup activePopup;
        private bool autoStopEnabled;
        private bool originalAutoStopEnabled;
        private int autoStopSeconds;
        private int originalAutoStopSeconds;
        private bool autoStopInSeconds;
        private bool originalAutoStopInSeconds;
        private string autoStopDraftText;
        private bool autoStopPolicyLocked;
        private string originalAutoStopDraftText;
        private bool onDemandWake;
        private bool originalOnDemandWake;

        private readonly Label headerTitle;
        private readonly SettingsScrollPanel cardsViewport;
        private readonly SettingsScrollPanel cardsSurface;
        private readonly DarkScrollBar cardsScrollBar;
        private int scrollOffset;
        private int cardsContentHeight;
        private readonly CardPanel overlayCard;
        private readonly CardPanel sleepCard;
        private readonly CardPanel startupCard;
        private readonly CardPanel uiCard;
        private int[] overlayDividers = new int[0];
        private int[] sleepDividers = new int[0];
        private int[] startupDividers = new int[0];
        private int[] uiDividers = new int[0];

        private readonly Label launchAtStartupHeading;
        private readonly B3ToggleSwitch launchAtStartupSwitch;
        private readonly Label autoStartServiceHeading;
        private readonly B3ToggleSwitch autoStartServiceSwitch;
        private readonly Label openWebHeading;
        private readonly B3ToggleSwitch openWebSwitch;
        private readonly Label autoStopHeading;
        private readonly B3ToggleSwitch autoStopSwitch;
        private readonly SetupInput autoStopInput;
        private readonly SetupSelect autoStopUnitSelect;
        private readonly Label autoStopUnit;
        private readonly Label onDemandWakeHeading;
        private readonly Label portHeading;
        private readonly SetupInput portInput;
        private readonly B3ToggleSwitch portMode;
        private string manualPortDraft;
        private string originalPortText;
        internal Func<bool> PortLocked;
        internal int PreviousPort { get; private set; }
        private readonly Label onDemandWakeTag;
        private readonly B3ToggleSwitch onDemandWakeSwitch;
        private readonly Label closeHeading;
        private readonly B3SegmentedPicker closePicker;

        private readonly Label languageHeading;
        private readonly SetupSelect languageSelect;
        private readonly Label zoomHeading;
        private readonly SetupSelect zoomSelect;
        private readonly Label themeHeading;
        private readonly B3SegmentedPicker themePicker;

        private readonly Label overlayHeading;
        private readonly B3ToggleSwitch overlaySwitch;
        private readonly Label modeHeading;
        private readonly B3SegmentedPicker overlayModePicker;
        private readonly Label opacityHeading;
        private readonly OpacitySlider overlayOpacitySlider;
        private readonly Label overlayOpacityValue;

        private readonly Label statusLabel;
        private readonly FlatButton closeButton;
        private readonly FlatButton saveButton;
        private readonly FeedbackButton feedbackLink;

        private sealed class SettingsScrollPanel : Panel
        {
            internal SettingsScrollPanel()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.ResizeRedraw |
                         ControlStyles.UserPaint, true);
                BackColor = Color.Transparent;
                DoubleBuffered = true;
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                B3Backdrop.PaintSurface(e.Graphics, this, DashboardPalette.WorkspaceBack);
            }
        }

        private sealed class FeedbackButton : Control
        {
            private bool hot;

            internal FeedbackButton()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable |
                    ControlStyles.StandardClick, true);
                TabStop = true;
                BackColor = DashboardPalette.WorkspaceBack;
                AccessibleRole = AccessibleRole.Link;
            }

            protected override bool ProcessDialogKey(Keys keyData)
            {
                if (keyData != Keys.Enter && keyData != Keys.Space) return base.ProcessDialogKey(keyData);
                OnClick(EventArgs.Empty);
                return true;
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyData == Keys.Space) { e.SuppressKeyPress = true; OnClick(EventArgs.Empty); }
                else base.OnKeyDown(e);
            }

            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

            protected override void OnMouseEnter(EventArgs e)
            {
                hot = true;
                Invalidate();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                hot = false;
                Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                Color ink = hot ? DashboardPalette.Ink : DashboardPalette.Muted;
                int size = Math.Min(Height, Math.Max(12, Font.Height));
                var state = g.Save();
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.TranslateTransform(2, (Height - size) / 2f);
                g.ScaleTransform(size / 16f, size / 16f);
                // GitHub silhouette in a 16-unit square, including the tail cutout.
                using (var mark = new System.Drawing.Drawing2D.GraphicsPath())
                using (var brush = new SolidBrush(ink))
                {
                    mark.AddBezier(8, 0, 3.58f, 0, 0, 3.58f, 0, 8);
                    mark.AddBezier(0, 8, 0, 11.54f, 2.29f, 14.53f, 5.47f, 15.59f);
                    mark.AddBezier(5.47f, 15.59f, 6, 15.78f, 6, 15.3f, 6, 14);
                    mark.AddBezier(6, 14, 3, 14.7f, 3.7f, 12.65f, 2.3f, 12);
                    mark.AddBezier(2.3f, 12, 1.5f, 11.4f, 3, 11.4f, 3.6f, 12.4f);
                    mark.AddBezier(3.6f, 12.4f, 4.2f, 13.4f, 5.3f, 13.2f, 6, 12.9f);
                    mark.AddLine(6, 12.9f, 6.5f, 11.9f);
                    mark.AddBezier(6.5f, 11.9f, 3, 11.6f, 2, 8, 3.9f, 5.8f);
                    mark.AddBezier(3.9f, 5.8f, 3.5f, 4.7f, 3.9f, 3.8f, 4, 3.6f);
                    mark.AddBezier(4, 3.6f, 4.6f, 3.4f, 5.8f, 4.1f, 6.1f, 4.4f);
                    mark.AddBezier(6.1f, 4.4f, 7.4f, 4, 8.6f, 4, 9.9f, 4.4f);
                    mark.AddBezier(9.9f, 4.4f, 10.2f, 4.1f, 11.4f, 3.4f, 12, 3.6f);
                    mark.AddBezier(12, 3.6f, 12.1f, 3.8f, 12.5f, 4.7f, 12.1f, 5.8f);
                    mark.AddBezier(12.1f, 5.8f, 14, 8, 13, 11.6f, 9.5f, 11.9f);
                    mark.AddBezier(9.5f, 11.9f, 10.6f, 12.8f, 9.4f, 16, 10.53f, 15.59f);
                    mark.AddBezier(10.53f, 15.59f, 13.71f, 14.53f, 16, 11.54f, 16, 8);
                    mark.AddBezier(16, 8, 16, 3.58f, 12.42f, 0, 8, 0);
                    g.FillPath(brush, mark);
                }
                g.Restore(state);
                int left = size + size / 2;
                TextRenderer.DrawText(g, Text, Font, new Rectangle(left, 0, Math.Max(0, Width - left), Height), ink,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle, ink, BackColor);
            }
        }
        private readonly ToolTip tip;

        internal event Action<SettingsForm> SettingsSaved;
        internal event Action<SettingsForm> SettingsPreviewed;
        internal bool HasSaved { get; private set; }
        internal int SelectedAutoStopSeconds
        {
            get { return autoStopPolicyLocked ? originalAutoStopSeconds : (autoStopEnabled ? autoStopSeconds : 0); }
        }
        internal int SelectedAutoStopMinutes
        {
            get
            {
                int secs = SelectedAutoStopSeconds;
                return secs >= 60 && secs % 60 == 0 ? secs / 60 : 0;
            }
        }
        internal bool SelectedOnDemandWake { get { return SelectedAutoStopSeconds > 0 && (autoStopPolicyLocked ? originalOnDemandWake : onDemandWake); } }
        internal bool AutoStopPolicyLocked
        {
            get { return autoStopPolicyLocked; }
            set
            {
                if (autoStopPolicyLocked == value) return;
                autoStopPolicyLocked = value;
                if (autoStopPolicyLocked)
                {
                    autoStopEnabled = originalAutoStopEnabled;
                    autoStopInSeconds = originalAutoStopInSeconds;
                    autoStopSeconds = originalAutoStopEnabled && originalAutoStopSeconds > 0
                        ? originalAutoStopSeconds : 30 * 60;
                    autoStopDraftText = originalAutoStopDraftText;
                    onDemandWake = originalOnDemandWake;
                    if (autoStopSwitch != null) autoStopSwitch.SetCheckedSilent(autoStopEnabled);
                    if (onDemandWakeSwitch != null) onDemandWakeSwitch.SetCheckedSilent(onDemandWake);
                    if (autoStopInput != null)
                    {
                        bool prev = syncingControls;
                        syncingControls = true;
                        try { autoStopInput.Text = autoStopDraftText; }
                        finally { syncingControls = prev; }
                    }
                    SyncAutoStopLabels();
                    if (statusLabel != null && statusLabel.ForeColor == DashboardPalette.Red)
                    {
                        statusLabel.Text = "";
                        statusLabel.ForeColor = DashboardPalette.Muted;
                    }
                }
                UpdateAutoStopControls();
            }
        }
        internal bool SelectedAutoStopEnabled { get { return autoStopEnabled; } }
        internal SetupInput AutoStopInputForTests { get { return autoStopInput; } }
        internal SetupSelect AutoStopUnitSelectForTests { get { return autoStopUnitSelect; } }

        public bool SelectedOpenWebOnStart { get { return openWebOnStart; } }
        public bool SelectedLaunchAtStartup { get { return launchAtStartup; } }
        public bool SelectedAutoStartService { get { return autoStartService; } }
        public bool SelectedEnglish { get { return english; } }
        public bool SelectedCloseToTray { get { return closeToTray; } }
        public bool SelectedPerformanceOverlay { get { return performanceOverlay; } }
        public int SelectedOverlayOpacity { get { return overlayOpacity; } }
        public PerformanceOverlayMode SelectedOverlayMode { get { return overlayMode; } }
        public int SelectedZoomPercent { get { return zoomPercent; } }
        internal UiThemeMode SelectedThemeMode { get { return themeMode; } }

        protected override bool EnableDarkAmberGlow { get { return true; } }
        protected override Color WindowCaptionBackColor { get { return DashboardPalette.WorkspaceBack; } }
        protected override Color WindowCaptionTextColor { get { return DashboardPalette.Ink; } }
        protected override Color WindowCaptionBorderColor { get { return DashboardPalette.Line; } }

        private static bool ReadOpenWebPref()
        {
            try
            {
                string raw = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, "open_web_on_start").Trim();
                return raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public SettingsForm(bool currentEnglish, bool currentCloseToTray, int currentZoom,
            bool currentPerformanceOverlay = false, bool? currentOpenWebOnStart = null,
            bool? currentLaunchAtStartup = null, bool? currentAutoStartService = null)
        {
            openWebOnStart = currentOpenWebOnStart.HasValue ? currentOpenWebOnStart.Value : ReadOpenWebPref();
            originalOpenWebOnStart = openWebOnStart;
            launchAtStartup = currentLaunchAtStartup.HasValue
                ? currentLaunchAtStartup.Value
                : WindowsStartup.IsLaunchAtStartupEnabled(Application.ExecutablePath);
            originalLaunchAtStartup = launchAtStartup;
            autoStartService = currentAutoStartService.HasValue
                ? currentAutoStartService.Value
                : WindowsStartup.ReadAutoStartServicePref();
            originalAutoStartService = autoStartService;
            english = currentEnglish;
            closeToTray = currentCloseToTray;
            performanceOverlay = currentPerformanceOverlay;
            originalCloseToTray = currentCloseToTray;
            zoomPercent = UiZoom.Normalize(currentZoom);
            overlayOpacity = PerformanceOverlayPreference.Opacity;
            overlayMode = PerformanceOverlayPreference.Mode;
            themeMode = UiTheme.Mode;
            originalEnglish = english;
            originalZoomPercent = zoomPercent;
            originalPerformanceOverlay = performanceOverlay;
            originalOverlayOpacity = overlayOpacity;
            originalOverlayMode = overlayMode;
            originalThemeMode = themeMode;
            int savedAutoStopSec = EngineTuning.LoadAutoStopSeconds();
            autoStopEnabled = savedAutoStopSec > 0;
            autoStopInSeconds = savedAutoStopSec > 0 && (savedAutoStopSec < 60 || savedAutoStopSec % 60 != 0);
            autoStopSeconds = savedAutoStopSec > 0 ? savedAutoStopSec : 30 * 60;
            autoStopDraftText = (autoStopInSeconds ? autoStopSeconds : Math.Max(1, autoStopSeconds / 60))
                .ToString(CultureInfo.InvariantCulture);
            originalAutoStopEnabled = autoStopEnabled;
            originalAutoStopSeconds = savedAutoStopSec;
            originalAutoStopInSeconds = autoStopInSeconds;
            originalAutoStopDraftText = autoStopDraftText;
            onDemandWake = EngineTuning.LoadOnDemandWake();
            originalOnDemandWake = onDemandWake;

            Text = UiLanguage.T("设置", "Settings");
            ClientSize = new Size(900, 598);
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
            KeyPreview = true;

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;
            tip = B3Visuals.CreateToolTip();

            // Header title
            headerTitle = new Label();
            headerTitle.Name = "headerTitle";
            headerTitle.AutoSize = false;
            headerTitle.Font = B3Fonts.TextPx(19f, FontStyle.Bold);
            headerTitle.ForeColor = DashboardPalette.Ink;
            headerTitle.BackColor = Color.Transparent;
            headerTitle.TextAlign = ContentAlignment.MiddleLeft;
            headerTitle.UseMnemonic = false;
            headerTitle.Text = UiLanguage.T("设置", "Settings");
            Controls.Add(headerTitle);

            cardsViewport = new SettingsScrollPanel();
            cardsViewport.Name = "cardsViewport";
            cardsViewport.AutoScroll = false;
            Controls.Add(cardsViewport);

            cardsSurface = new SettingsScrollPanel();
            cardsSurface.Name = "cardsSurface";
            cardsViewport.Controls.Add(cardsSurface);

            cardsScrollBar = new DarkScrollBar();
            cardsScrollBar.Name = "cardsScrollBar";
            cardsScrollBar.Visible = false;
            cardsScrollBar.ValueChanged += delegate { ApplyCardsScroll(cardsScrollBar.Value); };
            Controls.Add(cardsScrollBar);

            // Card 2: Idle auto-stop & wake-on-request (dedicated card between overlay and service)
            sleepCard = MakeCard("sleepCard", delegate { return sleepDividers; });
            cardsSurface.Controls.Add(sleepCard);

            // Card 3: Startup, service & window behavior
            startupCard = MakeCard("startupCard", delegate { return startupDividers; });
            cardsSurface.Controls.Add(startupCard);

            launchAtStartupHeading = MakeRowLabel("launchAtStartupHeading", UiLanguage.T("开机自启", "Start with Windows"), false);
            launchAtStartupSwitch = new B3ToggleSwitch();
            launchAtStartupSwitch.Name = "launchAtStartupSwitch";
            launchAtStartupSwitch.ShowStateLabel = false;
            launchAtStartupSwitch.SetLabels(UiLanguage.T("开启", "On"), UiLanguage.T("关闭", "Off"));
            launchAtStartupSwitch.AccessibleName = launchAtStartupHeading.Text;
            launchAtStartupSwitch.CheckedChanged += delegate
            {
                if (!syncingControls) launchAtStartup = launchAtStartupSwitch.Checked;
            };
            startupCard.Controls.Add(launchAtStartupHeading);
            startupCard.Controls.Add(launchAtStartupSwitch);

            autoStartServiceHeading = MakeRowLabel("autoStartServiceHeading", UiLanguage.T("启动后自动运行服务", "Auto-start service on launch"), false);
            autoStartServiceSwitch = new B3ToggleSwitch();
            autoStartServiceSwitch.Name = "autoStartServiceSwitch";
            autoStartServiceSwitch.ShowStateLabel = false;
            autoStartServiceSwitch.SetLabels(UiLanguage.T("开启", "On"), UiLanguage.T("关闭", "Off"));
            autoStartServiceSwitch.AccessibleName = autoStartServiceHeading.Text;
            autoStartServiceSwitch.CheckedChanged += delegate
            {
                if (!syncingControls) autoStartService = autoStartServiceSwitch.Checked;
            };
            startupCard.Controls.Add(autoStartServiceHeading);
            startupCard.Controls.Add(autoStartServiceSwitch);

            openWebHeading = MakeRowLabel("openWebHeading", UiLanguage.T("服务启动时打开 Web UI", "Open Web UI on start"), false);
            openWebSwitch = new B3ToggleSwitch();
            openWebSwitch.Name = "openWebSwitch";
            openWebSwitch.ShowStateLabel = false;
            openWebSwitch.SetLabels(UiLanguage.T("开启", "On"), UiLanguage.T("关闭", "Off"));
            openWebSwitch.AccessibleName = openWebHeading.Text;
            openWebSwitch.CheckedChanged += delegate
            {
                if (!syncingControls) openWebOnStart = openWebSwitch.Checked;
            };
            startupCard.Controls.Add(openWebHeading);
            startupCard.Controls.Add(openWebSwitch);
            autoStopHeading = MakeRowLabel("autoStopHeading", AutoStopHeadingText(), false);
            autoStopSwitch = new B3ToggleSwitch();
            autoStopSwitch.Name = "autoStopSwitch";
            autoStopSwitch.ShowStateLabel = false;
            autoStopSwitch.SetLabels(UiLanguage.T("开启", "On"), UiLanguage.T("关闭", "Off"));
            autoStopSwitch.AccessibleName = autoStopHeading.Text;
            autoStopSwitch.CheckedChanged += delegate
            {
                if (syncingControls || autoStopPolicyLocked)
                {
                    if (autoStopPolicyLocked) autoStopSwitch.SetCheckedSilent(autoStopEnabled);
                    return;
                }
                autoStopEnabled = autoStopSwitch.Checked;
                if (!autoStopEnabled)
                {
                    onDemandWake = false;
                    onDemandWakeSwitch.SetCheckedSilent(false);
                }
                int parsedSec;
                if (autoStopEnabled && !EngineTuning.TryParseAutoStopValue(autoStopDraftText, autoStopInSeconds, out parsedSec))
                {
                    autoStopDraftText = FormatAutoStopInputValue(autoStopSeconds, autoStopInSeconds);
                    autoStopInput.Text = autoStopDraftText;
                }
                SyncAutoStopLabels();
                UpdateAutoStopControls();
                LayoutSettingsRows(false);
                if (autoStopEnabled && autoStopInput.CanFocus)
                {
                    autoStopInput.Focus();
                    autoStopInput.SelectionStart = 0;
                    autoStopInput.SelectionLength = autoStopInput.Text.Length;
                }
            };
            sleepCard.Controls.Add(autoStopHeading);
            sleepCard.Controls.Add(autoStopSwitch);

            autoStopInput = new SetupInput();
            autoStopInput.Name = "autoStopInput";
            autoStopInput.Font = B3Fonts.NumericPx(12.5f, FontStyle.Regular);
            autoStopInput.AccessibleName = UiLanguage.T("空闲自动停止时长", "Idle auto-stop duration");
            autoStopInput.Text = autoStopDraftText;
            autoStopInput.TextChanged += delegate
            {
                if (syncingControls || autoStopPolicyLocked) return;
                autoStopDraftText = autoStopInput.Text ?? "";
                int parsed;
                if (autoStopEnabled && EngineTuning.TryParseAutoStopValue(autoStopDraftText, autoStopInSeconds, out parsed))
                {
                    autoStopSeconds = parsed;
                }
                if (statusLabel != null && !string.IsNullOrEmpty(statusLabel.Text) &&
                    statusLabel.ForeColor == DashboardPalette.Red)
                {
                    statusLabel.Text = "";
                    statusLabel.ForeColor = DashboardPalette.Muted;
                }
            };
            sleepCard.Controls.Add(autoStopInput);

            autoStopUnitSelect = new SetupSelect();
            autoStopUnitSelect.Name = "autoStopUnitSelect";
            autoStopUnitSelect.UseButtonSurface = true;
            autoStopUnitSelect.Font = B3Fonts.TextPx(11.5f, FontStyle.Regular);
            autoStopUnitSelect.Text = AutoStopUnitChoiceText();
            autoStopUnitSelect.AccessibleName = UiLanguage.T("空闲时长单位", "Idle duration unit");
            autoStopUnitSelect.Click += delegate { ShowAutoStopUnitMenu(); };
            sleepCard.Controls.Add(autoStopUnitSelect);

            autoStopUnit = MakeRowLabel("autoStopUnit", AutoStopUnitText(), false);
            autoStopUnit.Font = B3Fonts.TextPx(11.5f, FontStyle.Regular);
            autoStopUnit.ForeColor = DashboardPalette.Muted;
            autoStopUnit.TextAlign = ContentAlignment.MiddleRight;
            sleepCard.Controls.Add(autoStopUnit);

            onDemandWakeHeading = MakeRowLabel("onDemandWakeHeading", UiLanguage.T("请求自动唤醒", "Wake on request"), false);
            onDemandWakeTag = MakeRowLabel("onDemandWakeTag", WakeExperimentalTagText(), false);
            onDemandWakeTag.Font = B3Fonts.TextPx(11f, FontStyle.Regular);
            onDemandWakeTag.ForeColor = DashboardPalette.Muted;
            onDemandWakeTag.AccessibleName = onDemandWakeTag.Text;
            sleepCard.Controls.Add(onDemandWakeTag);
            onDemandWakeSwitch = new B3ToggleSwitch();
            onDemandWakeSwitch.Name = "onDemandWakeSwitch";
            onDemandWakeSwitch.ShowStateLabel = false;
            onDemandWakeSwitch.SetLabels(UiLanguage.T("开启", "On"), UiLanguage.T("关闭", "Off"));
            onDemandWakeSwitch.AccessibleName = onDemandWakeHeading.Text;
            onDemandWakeSwitch.CheckedChanged += delegate
            {
                if (syncingControls || autoStopPolicyLocked)
                {
                    if (autoStopPolicyLocked) onDemandWakeSwitch.SetCheckedSilent(onDemandWake);
                    return;
                }
                onDemandWake = onDemandWakeSwitch.Checked;
                if (onDemandWake && !autoStopEnabled)
                {
                    // Wake-on-request requires an idle timer: turning it on
                    // automatically turns on idle auto-sleep.
                    autoStopEnabled = true;
                    autoStopSwitch.SetCheckedSilent(true);
                    int parsedSec;
                    if (!EngineTuning.TryParseAutoStopValue(autoStopDraftText, autoStopInSeconds, out parsedSec))
                    {
                        autoStopDraftText = FormatAutoStopInputValue(autoStopSeconds, autoStopInSeconds);
                        bool prevSyncAuto = syncingControls;
                        syncingControls = true;
                        try { autoStopInput.Text = autoStopDraftText; }
                        finally { syncingControls = prevSyncAuto; }
                    }
                    else
                    {
                        autoStopSeconds = parsedSec;
                    }
                }
                SyncAutoStopLabels();
                UpdateAutoStopControls();
                LayoutSettingsRows(false);
            };
            sleepCard.Controls.Add(onDemandWakeHeading);
            sleepCard.Controls.Add(onDemandWakeSwitch);
            portHeading = MakeRowLabel("portHeading", PortLabel(), false);
            originalPortText = ServerEndpoint.FixedPort == 0 ? "" :
                ServerEndpoint.FixedPort.ToString(CultureInfo.InvariantCulture);
            portInput = new SetupInput { Name = "portInput",
                Font = B3Fonts.NumericPx(12.5f, FontStyle.Regular), AccessibleName = portHeading.Text };
            portMode = new B3ToggleSwitch { UseFullSizeTrack = true };
            portMode.SetLabels(UiLanguage.T("手动", "Manual"), UiLanguage.T("自动", "Auto"));
            portMode.Name = "portMode";
            portMode.AccessibleName = UiLanguage.T("手动指定服务端口", "Use a manual API port");
            portMode.CheckedChanged += delegate
            {
                if (!portMode.Checked) manualPortDraft = portInput.Text;
                SyncPortInput();
                if (portMode.Checked && portInput.CanFocus)
                {
                    portInput.Focus();
                    portInput.SelectionStart = 0;
                    portInput.SelectionLength = portInput.Text.Length;
                }
            };
            ResetPortChoice();
            startupCard.Controls.Add(portHeading);
            startupCard.Controls.Add(portMode);
            startupCard.Controls.Add(portInput);

            closeHeading = MakeRowLabel("closeHeading", UiLanguage.T("关闭主窗口时", "When closed (×)"), false);
            closePicker = new B3SegmentedPicker(
                UiLanguage.T("最小化到托盘", "Minimize to tray"),
                UiLanguage.T("关闭控制台", "Close console"));
            closePicker.Name = "closePicker";
            closePicker.AccessibleName = closeHeading.Text;
            closePicker.SelectedIndexChanged += delegate
            {
                if (!syncingControls) SetCloseChoice(closePicker.SelectedIndex == 0);
            };
            startupCard.Controls.Add(closeHeading);
            startupCard.Controls.Add(closePicker);

            // Card 4: Appearance
            uiCard = MakeCard("uiCard", delegate { return uiDividers; });
            cardsSurface.Controls.Add(uiCard);

            languageHeading = MakeRowLabel("languageHeading", UiLanguage.T("语言", "Language"), false);
            languageSelect = new SetupSelect();
            languageSelect.Name = "languageSelect";
            languageSelect.UseButtonSurface = true;
            languageSelect.Font = B3Fonts.TextPx(12.5f, FontStyle.Regular);
            languageSelect.AccessibleName = languageHeading.Text;
            languageSelect.Click += delegate { ShowLanguageMenu(); };
            uiCard.Controls.Add(languageHeading);
            uiCard.Controls.Add(languageSelect);

            zoomHeading = MakeRowLabel("zoomHeading", UiLanguage.T("缩放", "Scale"), false);
            zoomSelect = new SetupSelect();
            zoomSelect.Name = "zoomSelect";
            zoomSelect.UseButtonSurface = true;
            zoomSelect.Font = B3Fonts.NumericPx(12.5f, FontStyle.Regular);
            zoomSelect.AccessibleName = zoomHeading.Text;
            zoomSelect.Click += delegate { ShowZoomMenu(); };
            uiCard.Controls.Add(zoomHeading);
            uiCard.Controls.Add(zoomSelect);

            themeHeading = MakeRowLabel("themeHeading", UiLanguage.T("主题", "Theme"), false);
            themePicker = new B3SegmentedPicker(
                UiLanguage.T("跟随系统", "System"),
                UiLanguage.T("浅色", "Light"),
                UiLanguage.T("暗色", "Dark"));
            themePicker.Name = "themePicker";
            themePicker.AccessibleName = themeHeading.Text;
            themePicker.SelectedIndexChanged += delegate
            {
                if (!syncingControls)
                {
                    SetThemeChoice(themePicker.SelectedIndex == 0 ? UiThemeMode.System
                        : (themePicker.SelectedIndex == 1 ? UiThemeMode.Light : UiThemeMode.Dark));
                }
            };
            uiCard.Controls.Add(themeHeading);
            uiCard.Controls.Add(themePicker);

            // Card 1: Performance overlay (always expanded)
            overlayCard = MakeCard("overlayCard", delegate { return overlayDividers; });
            cardsSurface.Controls.Add(overlayCard);

            overlayHeading = MakeRowLabel("overlayHeading", UiLanguage.T("性能悬浮窗", "Performance overlay"), false);
            overlaySwitch = new B3ToggleSwitch();
            overlaySwitch.Name = "overlaySwitch";
            overlaySwitch.ShowStateLabel = false;
            overlaySwitch.SetLabels(UiLanguage.T("开启", "On"), UiLanguage.T("关闭", "Off"));
            overlaySwitch.AccessibleName = overlayHeading.Text;
            overlaySwitch.CheckedChanged += delegate
            {
                if (!syncingControls) SetOverlayChoice(overlaySwitch.Checked);
            };
            overlayCard.Controls.Add(overlayHeading);
            overlayCard.Controls.Add(overlaySwitch);

            modeHeading = MakeRowLabel("modeHeading", UiLanguage.T("显示内容", "Show"), false);
            modeHeading.Font = B3Fonts.TextPx(12f, FontStyle.Regular);
            overlayModePicker = new B3SegmentedPicker(OverlayModeLabels(english));
            overlayModePicker.Name = "overlayModePicker";
            overlayModePicker.AccessibleName = modeHeading.Text;
            overlayModePicker.SelectedIndexChanged += delegate
            {
                if (!syncingControls)
                {
                    SetOverlayMode(IndexToOverlayMode(overlayModePicker.SelectedIndex));
                }
            };
            overlayCard.Controls.Add(modeHeading);
            overlayCard.Controls.Add(overlayModePicker);

            opacityHeading = MakeRowLabel("opacityHeading", UiLanguage.T("透明度", "Opacity"), false);
            opacityHeading.Font = B3Fonts.TextPx(12f, FontStyle.Regular);
            overlayOpacitySlider = new OpacitySlider();
            overlayOpacitySlider.Name = "overlayOpacitySlider";
            overlayOpacitySlider.UseB3Blue = true;
            overlayOpacitySlider.Minimum = 40;
            overlayOpacitySlider.Maximum = 100;
            overlayOpacitySlider.Value = overlayOpacity;
            overlayOpacitySlider.AccessibleName = opacityHeading.Text;
            overlayOpacitySlider.ValueChanged += delegate
            {
                int next = overlayOpacitySlider.Value;
                bool changed = next != overlayOpacity;
                overlayOpacity = next;
                overlayOpacityValue.Text = overlayOpacity.ToString(CultureInfo.InvariantCulture) + "%";
                if (changed && !syncingControls)
                {
                    PerformanceOverlayForm.Preview(performanceOverlay, overlayOpacity, overlayMode);
                }
            };
            overlayOpacityValue = new Label();
            overlayOpacityValue.Name = "overlayOpacityValue";
            overlayOpacityValue.AutoSize = false;
            overlayOpacityValue.Font = B3Fonts.NumericPx(12.5f, FontStyle.Bold);
            overlayOpacityValue.ForeColor = DashboardPalette.Ink;
            overlayOpacityValue.BackColor = Color.Transparent;
            overlayOpacityValue.TextAlign = ContentAlignment.MiddleRight;
            overlayOpacityValue.Text = overlayOpacity.ToString(CultureInfo.InvariantCulture) + "%";
            overlayCard.Controls.Add(opacityHeading);
            overlayCard.Controls.Add(overlayOpacitySlider);
            overlayCard.Controls.Add(overlayOpacityValue);

            // Footer
            statusLabel = new Label();
            statusLabel.Name = "statusLabel";
            statusLabel.AutoSize = false;
            statusLabel.Font = B3Fonts.TextPx(11.5f, FontStyle.Regular);
            statusLabel.ForeColor = DashboardPalette.Muted;
            statusLabel.BackColor = Color.Transparent;
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            statusLabel.UseMnemonic = false;
            statusLabel.Text = "";
            statusLabel.AutoEllipsis = true;
            Controls.Add(statusLabel);
            feedbackLink = new FeedbackButton {
                Name = "feedbackLink", Text = UiLanguage.T("问题反馈", "Feedback"),
                Tag = LauncherUpdateChecker.RepositoryUrl + "/issues/new",
                Cursor = Cursors.Hand, Font = B3Fonts.TextPx(13f, FontStyle.Regular)
            };
            feedbackLink.AccessibleName = "GitHub · " + feedbackLink.Text;
            feedbackLink.AccessibleDescription = (string)feedbackLink.Tag;
            feedbackLink.Click += delegate {
                try {
                    using (System.Diagnostics.Process browser = System.Diagnostics.Process.Start(
                        new System.Diagnostics.ProcessStartInfo((string)feedbackLink.Tag) { UseShellExecute = true })) { }
                }
                catch (System.ComponentModel.Win32Exception) {
                    statusLabel.ForeColor = DashboardPalette.Red;
                    statusLabel.Text = UiLanguage.T("无法打开 GitHub，请检查默认浏览器。", "Cannot open GitHub. Check your default browser.");
                }
            };
            Controls.Add(feedbackLink);

            closeButton = MakeActionButton("closeButton", UiLanguage.T("关闭", "Close"), B3ButtonVariant.Secondary);
            closeButton.Click += delegate { Close(); };
            Controls.Add(closeButton);

            saveButton = MakeActionButton("saveButton", UiLanguage.T("保存", "Save"), B3ButtonVariant.Primary);
            saveButton.Click += delegate { SaveSettings(); };
            Controls.Add(saveButton);
            AcceptButton = saveButton;
            CancelButton = closeButton;

            // Tab order across the 4 visually ordered cards:
            // performance overlay -> idle stop & wake -> startup, service & close -> appearance -> footer actions.
            cardsViewport.TabIndex = 0;
            cardsSurface.TabIndex = 0;
            overlayCard.TabIndex = 0;
            overlaySwitch.TabIndex = 0;
            overlayModePicker.TabIndex = 1;
            overlayOpacitySlider.TabIndex = 2;
            sleepCard.TabIndex = 1;
            autoStopSwitch.TabIndex = 0;
            autoStopInput.TabIndex = 1;
            autoStopUnitSelect.TabIndex = 2;
            onDemandWakeSwitch.TabIndex = 3;
            startupCard.TabIndex = 2;
            launchAtStartupSwitch.TabIndex = 0;
            autoStartServiceSwitch.TabIndex = 1;
            openWebSwitch.TabIndex = 2;
            portMode.TabIndex = 3;
            portInput.TabIndex = 4;
            closePicker.TabIndex = 5;
            uiCard.TabIndex = 3;
            languageSelect.TabIndex = 0;
            zoomSelect.TabIndex = 1;
            themePicker.TabIndex = 2;
            feedbackLink.TabIndex = 1;
            closeButton.TabIndex = 2;
            saveButton.TabIndex = 3;

            launchAtStartupSwitch.SetCheckedSilent(launchAtStartup);
            autoStartServiceSwitch.SetCheckedSilent(autoStartService);
            openWebSwitch.SetCheckedSilent(openWebOnStart);
            autoStopSwitch.SetCheckedSilent(autoStopEnabled);
            onDemandWakeSwitch.SetCheckedSilent(onDemandWake);
            AttachScrollHelpers(this);
            UpdateAutoStopControls();
            SetLanguageChoice(english);
            SetZoomChoice(zoomPercent);
            SetThemeChoice(themeMode);
            SetCloseChoice(closeToTray);
            SetOverlayChoice(performanceOverlay);
            SetOverlayMode(overlayMode);
            UpdateToolTips();
            ApplyB3Theme();
            LayoutSettingsRows(false);
            syncingControls = false;

            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    if (activePopup != null && !activePopup.IsDisposed)
                    {
                        activePopup.Close();
                        e.Handled = true;
                        return;
                    }
                    Close();
                }
            };
        }

        private CardPanel MakeCard(string name, Func<int[]> dividerProvider)
        {
            var card = new CardPanel();
            card.Name = name;
            card.B3Style = true;
            card.Radius = 9;
            card.BackColor = Color.Transparent;
            card.Paint += delegate(object sender, PaintEventArgs e)
            {
                int[] ys = dividerProvider != null ? dividerProvider() : null;
                if (ys == null || ys.Length == 0) return;
                int inset = S(17f);
                if (card.Width <= inset * 2 + 4) return;
                using (var pen = new Pen(DashboardPalette.InnerLine, 1f))
                {
                    for (int i = 0; i < ys.Length; i++)
                    {
                        int y = ys[i];
                        if (y > 2 && y < card.Height - 2)
                        {
                            e.Graphics.DrawLine(pen, inset, y, card.Width - inset, y);
                        }
                    }
                }
            };
            return card;
        }

        private Label MakeRowLabel(string name, string text, bool bold)
        {
            var label = new Label();
            label.Name = name;
            label.AutoSize = false;
            label.AutoEllipsis = false;
            label.Font = B3Fonts.TextPx(12.5f, bold ? FontStyle.Bold : FontStyle.Regular);
            label.ForeColor = DashboardPalette.Ink;
            label.BackColor = Color.Transparent;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.UseMnemonic = false;
            label.Text = text;
            return label;
        }

        private static FlatButton MakeActionButton(string name, string text, B3ButtonVariant variant)
        {
            var button = new FlatButton();
            button.Name = name;
            button.Text = text;
            button.AccessibleName = text;
            button.B3Variant = variant;
            button.BackColor = Color.Transparent;
            button.Cursor = Cursors.Hand;
            return button;
        }

        private void TrackActivePopup(OptionPopup popup)
        {
            activePopup = popup;
            if (popup != null)
            {
                popup.FormClosed += delegate { if (activePopup == popup) activePopup = null; };
            }
        }

        private void CloseActivePopup()
        {
            if (activePopup != null && !activePopup.IsDisposed)
            {
                try { activePopup.Close(); } catch { }
            }
            activePopup = null;
        }

        private void ShowAutoStopUnitMenu()
        {
            if (autoStopPolicyLocked || !autoStopEnabled) return;
            string[] labels = new[]
            {
                UiLanguage.T("秒", "sec"),
                UiLanguage.T("分钟", "min")
            };
            int current = autoStopInSeconds ? 0 : 1;
            TrackActivePopup(OptionPopup.ShowToggle(autoStopUnitSelect, labels, null, current, delegate(int idx)
            {
                SetAutoStopUnitChoice(idx == 0);
            }, this));
        }

        private void SetAutoStopUnitChoice(bool inSeconds)
        {
            if (autoStopPolicyLocked) return;
            autoStopInSeconds = inSeconds;
            int parsed;
            if (autoStopEnabled && EngineTuning.TryParseAutoStopValue(autoStopDraftText, autoStopInSeconds, out parsed))
            {
                autoStopSeconds = parsed;
            }
            if (statusLabel != null && !string.IsNullOrEmpty(statusLabel.Text) &&
                statusLabel.ForeColor == DashboardPalette.Red)
            {
                statusLabel.Text = "";
                statusLabel.ForeColor = DashboardPalette.Muted;
            }
            SyncAutoStopLabels();
            UpdateAutoStopControls();
            LayoutSettingsRows(false);
        }

        private static string FormatAutoStopInputValue(int seconds, bool inSeconds)
        {
            int safe = seconds > 0 ? seconds : 30 * 60;
            return (inSeconds ? safe : Math.Max(1, safe / 60)).ToString(CultureInfo.InvariantCulture);
        }

        private void ShowLanguageMenu()
        {
            string[] labels = new[] { "中文", "English" };
            int current = english ? 1 : 0;
            TrackActivePopup(OptionPopup.ShowToggle(languageSelect, labels, null, current, delegate(int idx)
            {
                SetLanguageChoice(idx == 1);
            }, this));
        }

        private void ShowZoomMenu()
        {
            int[] steps = UiZoom.Steps;
            string[] labels = new string[steps.Length];
            int current = 0;
            for (int i = 0; i < steps.Length; i++)
            {
                labels[i] = steps[i].ToString(CultureInfo.InvariantCulture) + "%";
                if (steps[i] == zoomPercent) current = i;
            }
            TrackActivePopup(OptionPopup.ShowToggle(zoomSelect, labels, null, current, delegate(int idx)
            {
                if (idx >= 0 && idx < steps.Length)
                {
                    SetZoomChoice(steps[idx]);
                }
            }, this));
        }

        private static string[] OverlayModeLabels(bool isEnglish)
        {
            return isEnglish
                ? new[] { "All", "Speed", "Hardware", "Compact" }
                : new[] { "全部", "仅速度", "仅硬件", "精简" };
        }

        private static PerformanceOverlayMode IndexToOverlayMode(int idx)
        {
            switch (idx)
            {
                case 1: return PerformanceOverlayMode.Speed;
                case 2: return PerformanceOverlayMode.Hardware;
                case 3: return PerformanceOverlayMode.Compact;
                default: return PerformanceOverlayMode.All;
            }
        }

        private static int OverlayModeToIndex(PerformanceOverlayMode mode)
        {
            switch (mode)
            {
                case PerformanceOverlayMode.Speed: return 1;
                case PerformanceOverlayMode.Hardware: return 2;
                case PerformanceOverlayMode.Compact: return 3;
                default: return 0;
            }
        }

        private static string WakeExperimentalTagText()
        {
            return UiLanguage.T("（实验性功能）", "(Experimental)");
        }

        private static int MeasureLabelTextPx(Label label, string text, float fallbackPx, float scale)
        {
            if (label != null && label.Font != null)
            {
                Size sz = TextRenderer.MeasureText(text ?? "", label.Font,
                    new Size(2000, 200),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                return sz.Width + 1;
            }
            return MeasureTextPx(text, fallbackPx, false, scale);
        }

        private void LayoutLabeledToggleRow(Label heading, Label tag, B3ToggleSwitch toggle,
            int padX, int y, int rightEdge, int rowH, float scale)
        {
            LayoutToggleRow(heading, toggle, padX, y, rightEdge, rowH, scale);
            if (tag == null) return;
            int availW = Math.Max(S(24f), toggle.Left - padX - S(10f));
            int headingW = MeasureLabelTextPx(heading, heading.Text, 12.5f, scale);
            int tagW = MeasureLabelTextPx(tag, tag.Text, 11f, scale);
            int gap = UiLanguage.English ? S(5f) : 0;
            if (headingW + gap + tagW > availW)
            {
                heading.SetBounds(padX, y, availW, rowH);
                tag.Visible = false;
                return;
            }
            heading.SetBounds(padX, y, headingW, rowH);
            int tagH = Math.Min(rowH, S(18f));
            tag.SetBounds(padX + headingW + gap, y + (rowH - tagH) / 2, tagW, tagH);
            tag.Visible = true;
        }

        private void LayoutWakeToggleRow(int padX, int y, int rightEdge, int rowH, float scale)
        {
            LayoutLabeledToggleRow(onDemandWakeHeading, onDemandWakeTag, onDemandWakeSwitch,
                padX, y, rightEdge, rowH, scale);
        }

        private int S(float logical)
        {
            float scale = IsHandleCreated ? EffectiveScale : 1f;
            return (int)Math.Round(logical * scale);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            layoutReady = true;
            LayoutSettingsRows(true);
        }

        protected override void OnUiScaleApplied()
        {
            base.OnUiScaleApplied();
            if (layoutReady)
            {
                LayoutSettingsRows(false);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (layoutReady)
            {
                LayoutSettingsRows(false);
            }
        }

        private void AttachScrollHelpers(Control root)
        {
            if (root == null) return;
            if (root != cardsScrollBar)
            {
                root.MouseWheel += HandleCardsWheel;
            }
            if (root != this && root != cardsViewport && root != cardsSurface && root != cardsScrollBar &&
                root.TabStop)
            {
                root.Enter += HandleControlFocused;
            }
            for (int i = 0; i < root.Controls.Count; i++)
            {
                AttachScrollHelpers(root.Controls[i]);
            }
        }

        private void HandleCardsWheel(object sender, MouseEventArgs e)
        {
            if (cardsScrollBar == null || !cardsScrollBar.Visible) return;
            int step = Math.Max(S(36f), (int)Math.Round(Math.Abs(e.Delta) / 120.0 * S(44f)));
            int delta = e.Delta > 0 ? -step : step;
            ApplyCardsScroll(scrollOffset + delta);
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
        }

        private void HandleControlFocused(object sender, EventArgs e)
        {
            var ctrl = sender as Control;
            if (ctrl == null || cardsViewport == null || cardsSurface == null ||
                cardsScrollBar == null || !cardsScrollBar.Visible)
            {
                return;
            }
            if (!IsDescendantOf(ctrl, cardsSurface)) return;
            EnsureControlVisible(ctrl);
        }

        private static bool IsDescendantOf(Control child, Control ancestor)
        {
            Control cur = child;
            while (cur != null)
            {
                if (cur == ancestor) return true;
                cur = cur.Parent;
            }
            return false;
        }

        private void EnsureControlVisible(Control target)
        {
            if (target == null || cardsViewport == null || cardsSurface == null) return;
            int top = 0;
            Control cur = target;
            while (cur != null && cur != cardsSurface)
            {
                top += cur.Top;
                cur = cur.Parent;
            }
            if (cur != cardsSurface) return;
            int bottom = top + target.Height;
            int pad = S(6f);
            int viewTop = scrollOffset;
            int viewBottom = scrollOffset + cardsViewport.ClientSize.Height;
            if (top - pad < viewTop)
            {
                ApplyCardsScroll(top - pad);
            }
            else if (bottom + pad > viewBottom)
            {
                ApplyCardsScroll(bottom + pad - cardsViewport.ClientSize.Height);
            }
        }

        private void ApplyCardsScroll(int offset)
        {
            if (cardsViewport == null || cardsSurface == null || cardsScrollBar == null) return;
            CloseActivePopup();
            int max = Math.Max(0, cardsContentHeight - cardsViewport.ClientSize.Height);
            int next = Math.Max(0, Math.Min(max, offset));
            scrollOffset = next;
            if (cardsSurface.Top != -scrollOffset)
            {
                cardsSurface.Top = -scrollOffset;
            }
            if (cardsScrollBar.Value != scrollOffset)
            {
                cardsScrollBar.Value = scrollOffset;
            }
        }

        private void LayoutSettingsRows(bool updateWindowHeight)
        {
            if (headerTitle == null || cardsViewport == null || cardsSurface == null ||
                cardsScrollBar == null || overlayCard == null || sleepCard == null ||
                startupCard == null || uiCard == null || saveButton == null ||
                WindowState == FormWindowState.Minimized)
            {
                return;
            }
            float scale = IsHandleCreated ? EffectiveScale : 1f;
            int padX = IsHostedInWindow ? S(1f) : S(20f);
            int fullCardW = Math.Max(S(320f), ClientSize.Width - padX * 2);

            // 4 balanced cards:
            // 1. Performance overlay (3 rows)
            // 2. Idle auto-stop & wake-on-request (2 rows)
            // 3. Startup, service & close behavior (5 rows)
            // 4. Appearance (3 rows)
            const int logicalHeight = 598;
            if (updateWindowHeight)
            {
                UpdateDesignHeight(logicalHeight);
            }
            float logicalClientHeight = scale > 0.05f ? ClientSize.Height / scale : logicalHeight;
            headerTitle.Visible = !IsHostedInWindow;
            bool compact = logicalClientHeight > 0 && logicalClientHeight < (IsHostedInWindow ? 500f : 560f);
            int firstY = IsHostedInWindow ? S(2f) : S(compact ? 28f : 44f);
            int btnH = S(IsHostedInWindow ? (compact ? 30f : 32f) : 30f);
            int btnW = S(76f);
            int btnGap = S(9f);
            int bottomPad = S(IsHostedInWindow ? 4f : (compact ? 10f : 14f));
            int footerGap = S(IsHostedInWindow ? 8f : (compact ? 8f : 12f));
            int btnY = Math.Max(firstY + S(80f), ClientSize.Height - btnH - bottomPad);
            int viewportH = Math.Max(S(80f), btnY - firstY - footerGap);

            int cardGap = S(compact ? 6f : 7f);
            int vPad = S(2f);
            int rowH = S(compact ? 29f : 35f);
            int subRowH = S(compact ? 28f : 33f);
            if (IsHostedInWindow)
            {
                // Eleven standard rows and two secondary rows share the viewport above
                // the footer. Keep rows comfortably readable and activate DarkScrollBar
                // automatically when the window is shrunk near its 800x500 minimum.
                int budget = viewportH - cardGap * 3 - vPad * 8;
                rowH = Math.Max(S(29f), Math.Min(S(40f), (budget + S(4f)) / 13));
                subRowH = Math.Max(S(28f), rowH - S(2f));
            }
            int pickH = S(compact ? 24f : 27f);
            int inputH = S(compact ? 23f : 26f);
            int dropH = S(compact ? 24f : 27f);

            int overlayH = vPad * 2 + rowH + subRowH * 2;
            int sleepH = vPad * 2 + rowH * 2;
            int startupH = vPad * 2 + rowH * 5;
            int uiH = vPad * 2 + rowH * 3;
            cardsContentHeight = overlayH + cardGap + sleepH + cardGap + startupH + cardGap + uiH;

            bool needsScroll = cardsContentHeight > viewportH;
            int scrollW = S(10f);
            int scrollGap = S(4f);
            int cardW = needsScroll
                ? Math.Max(S(280f), fullCardW - scrollW - scrollGap)
                : fullCardW;
            int cardPadX = S(17f);
            int innerW = Math.Max(S(240f), cardW - cardPadX * 2);
            int innerRight = cardPadX + innerW;

            SuspendLayout();
            cardsViewport.SuspendLayout();
            cardsSurface.SuspendLayout();
            overlayCard.SuspendLayout();
            sleepCard.SuspendLayout();
            startupCard.SuspendLayout();
            uiCard.SuspendLayout();
            try
            {
                headerTitle.SetBounds(padX, S(compact ? 0f : 4f), fullCardW, S(compact ? 26f : 36f));

                int maxScroll = Math.Max(0, cardsContentHeight - viewportH);
                scrollOffset = needsScroll ? Math.Max(0, Math.Min(maxScroll, scrollOffset)) : 0;
                cardsViewport.SetBounds(padX, firstY, cardW, viewportH);
                cardsScrollBar.SetBounds(cardsViewport.Right + scrollGap, firstY, scrollW, viewportH);
                cardsScrollBar.Configure(maxScroll, viewportH, scrollOffset);
                cardsSurface.SetBounds(0, -scrollOffset, cardW, cardsContentHeight);

                // Card 1: Performance overlay (always expanded)
                overlayCard.SetBounds(0, 0, cardW, overlayH);
                int ovR1 = vPad;
                int ovR2 = ovR1 + rowH;
                int ovR3 = ovR2 + subRowH;
                overlayDividers = new[] { ovR2 };
                LayoutToggleRow(overlayHeading, overlaySwitch, cardPadX, ovR1, innerRight, rowH, scale);
                int subPad = cardPadX + S(12f);
                LayoutPickerRow(modeHeading, overlayModePicker, subPad, ovR2, innerRight, subRowH, pickH, scale);
                int valW = S(38f);
                int sliderMaxW = S(180f);
                int opCapW = MeasureTextPx(opacityHeading.Text, 12f, false, scale);
                int sliderW = Math.Max(S(96f), Math.Min(sliderMaxW, (innerRight - subPad) - opCapW - valW - S(18f)));
                overlayOpacityValue.SetBounds(innerRight - valW, ovR3, valW, subRowH);
                int sliderX = overlayOpacityValue.Left - S(8f) - sliderW;
                overlayOpacitySlider.SetBounds(sliderX, ovR3 + (subRowH - S(22f)) / 2, sliderW, S(22f));
                opacityHeading.SetBounds(subPad, ovR3, Math.Max(S(36f), sliderX - subPad - S(8f)), subRowH);

                // Card 2: Idle auto-stop / sleep & wake-on-request
                sleepCard.SetBounds(0, overlayCard.Bottom + cardGap, cardW, sleepH);
                int slR1 = vPad;
                int slR2 = slR1 + rowH;
                sleepDividers = new[] { slR2 };
                int unitW = Math.Max(MeasureTextPx(autoStopUnit.Text, 11.5f, false, scale),
                    TextRenderer.MeasureText(autoStopUnit.Text, autoStopUnit.Font).Width + S(4f));
                int unitSelW = S(UiLanguage.English ? 84f : 70f);
                int inputW = S(compact ? 50f : 54f);
                int rowGap = S(compact ? 5f : 6f);
                int swW = autoStopSwitch.MeasureIdealWidth(scale);
                int swH = Math.Min(rowH, Math.Max(20, (int)Math.Round(24f * scale)));
                // Keep autoStopSwitch before the duration input (consistent with portMode + portInput).
                autoStopUnit.SetBounds(innerRight - unitW, slR1, unitW, rowH);
                autoStopUnitSelect.SetBounds(autoStopUnit.Left - rowGap - unitSelW, slR1 + (rowH - inputH) / 2, unitSelW, inputH);
                autoStopInput.SetBounds(autoStopUnitSelect.Left - rowGap - inputW, slR1 + (rowH - inputH) / 2, inputW, inputH);
                autoStopSwitch.SetBounds(autoStopInput.Left - S(8f) - swW, slR1 + (rowH - swH) / 2, swW, swH);
                autoStopHeading.SetBounds(cardPadX, slR1, Math.Max(S(40f), autoStopSwitch.Left - cardPadX - rowGap), rowH);
                LayoutWakeToggleRow(cardPadX, slR2, innerRight, rowH, scale);

                // Card 3: Startup, service & window close behavior
                startupCard.SetBounds(0, sleepCard.Bottom + cardGap, cardW, startupH);
                int stR1 = vPad;
                int stR2 = stR1 + rowH;
                int stR3 = stR2 + rowH;
                int stR4 = stR3 + rowH;
                int stR5 = stR4 + rowH;
                startupDividers = new[] { stR2, stR3, stR4, stR5 };
                LayoutToggleRow(launchAtStartupHeading, launchAtStartupSwitch, cardPadX, stR1, innerRight, rowH, scale);
                LayoutToggleRow(autoStartServiceHeading, autoStartServiceSwitch, cardPadX, stR2, innerRight, rowH, scale);
                LayoutToggleRow(openWebHeading, openWebSwitch, cardPadX, stR3, innerRight, rowH, scale);
                LayoutPortRow(cardPadX, stR4, innerRight, rowH, inputH);
                LayoutPickerRow(closeHeading, closePicker, cardPadX, stR5, innerRight, rowH, pickH, scale);

                // Card 4: Appearance (language, zoom, theme aligned cleanly on the right column)
                uiCard.SetBounds(0, startupCard.Bottom + cardGap, cardW, uiH);
                int uiR1 = vPad;
                int uiR2 = uiR1 + rowH;
                int uiR3 = uiR2 + rowH;
                uiDividers = new[] { uiR2, uiR3 };
                LayoutPickerRow(themeHeading, themePicker, cardPadX, uiR3, innerRight, rowH, pickH, scale);
                int dropW = Math.Max(S(compact ? 116f : 132f),
                    Math.Min(innerW / 2, Math.Max(themePicker.Width, S(compact ? 140f : 156f))));

                languageSelect.SetBounds(innerRight - dropW, uiR1 + (rowH - dropH) / 2, dropW, dropH);
                languageHeading.SetBounds(cardPadX, uiR1, Math.Max(S(40f), languageSelect.Left - cardPadX - S(10f)), rowH);

                zoomSelect.SetBounds(innerRight - dropW, uiR2 + (rowH - dropH) / 2, dropW, dropH);
                zoomHeading.SetBounds(cardPadX, uiR2, Math.Max(S(40f), zoomSelect.Left - cardPadX - S(10f)), rowH);

                saveButton.SetBounds(padX + fullCardW - btnW, btnY, btnW, btnH);
                closeButton.SetBounds(saveButton.Left - btnGap - btnW, btnY, btnW, btnH);
                int linkW = TextRenderer.MeasureText(feedbackLink.Text, feedbackLink.Font).Width + feedbackLink.Font.Height * 2;
                feedbackLink.SetBounds(padX, btnY, linkW, btnH);
                int statusX = feedbackLink.Right + S(10f);
                int statusW = Math.Max(0, closeButton.Left - statusX - S(10f));
                statusLabel.SetBounds(statusX, btnY - S(2f), statusW, btnH + S(4f));

                overlayCard.Invalidate(false);
                sleepCard.Invalidate(false);
                startupCard.Invalidate(false);
                uiCard.Invalidate(false);
                cardsSurface.Invalidate(false);
                cardsViewport.Invalidate(false);
                Invalidate(false);
            }
            finally
            {
                uiCard.ResumeLayout(false);
                startupCard.ResumeLayout(false);
                sleepCard.ResumeLayout(false);
                overlayCard.ResumeLayout(false);
                cardsSurface.ResumeLayout(false);
                cardsViewport.ResumeLayout(false);
                ResumeLayout(false);
            }
        }

        private static void LayoutToggleRow(Label heading, B3ToggleSwitch toggle,
            int padX, int y, int rightEdge, int rowH, float scale)
        {
            int toggleH = Math.Min(rowH, Math.Max(20, (int)Math.Round(24f * scale)));
            int toggleW = toggle.MeasureIdealWidth(scale);
            int tx = rightEdge - toggleW;
            toggle.SetBounds(tx, y + (rowH - toggleH) / 2, toggleW, toggleH);
            heading.SetBounds(padX, y, Math.Max(40, tx - padX - (int)Math.Round(10f * scale)), rowH);
        }

        private static string PortLabel()
        {
            return UiLanguage.T("服务端口", "API port");
        }

        private void ResetPortChoice()
        {
            manualPortDraft = originalPortText.Length == 0 ? null : originalPortText;
            portMode.SetCheckedSilent(originalPortText.Length != 0);
            SyncPortInput();
        }

        internal void RefreshAutomaticPort()
        {
            if (!portMode.Checked)
                portInput.Text = (ServerEndpoint.InPool(ServerEndpoint.Port) ? ServerEndpoint.Port :
                    ServerEndpoint.DefaultPort).ToString(CultureInfo.InvariantCulture);
        }

        private void SyncPortInput()
        {
            bool manual = portMode.Checked;
            portInput.ReadOnly = !manual;
            portInput.TabStop = portInput.Enabled = manual;
            if (manual) portInput.Text = manualPortDraft ?? ServerEndpoint.Port.ToString(CultureInfo.InvariantCulture);
            else RefreshAutomaticPort();
        }

        private void LayoutPortRow(int left, int top, int right, int height, int inputHeight)
        {
            int inputWidth = S(76f);
            int switchWidth = portMode.MeasureIdealWidth(IsHandleCreated ? EffectiveScale : 1f);
            int y = top + (height - inputHeight) / 2;
            portInput.SetBounds(right - inputWidth, y, inputWidth, inputHeight);
            portMode.SetBounds(portInput.Left - S(6f) - switchWidth, y, switchWidth, inputHeight);
            portHeading.SetBounds(left, top, Math.Max(1, portMode.Left - left - S(6f)), height);
        }

        private static void LayoutPickerRow(Label heading, B3SegmentedPicker picker,
            int padX, int y, int rightEdge, int rowH, int pickH, float scale)
        {
            int gap = (int)Math.Round(10f * scale);
            float fontPx = heading.Font != null ? 12f : 12.5f;
            int labelW = MeasureTextPx(heading.Text, fontPx, false, scale);
            int maxPickW = Math.Max((int)Math.Round(130f * scale), (rightEdge - padX) - labelW - gap);
            int idealW = picker.MeasureIdealWidth(scale);
            int pickW = Math.Min(maxPickW, idealW);
            int px = rightEdge - pickW;
            picker.SetBounds(px, y + (rowH - pickH) / 2, pickW, pickH);
            heading.SetBounds(padX, y, Math.Max(40, px - padX - gap), rowH);
        }

        private static int MeasureTextPx(string text, float px, bool bold, float scale)
        {
            Font font = B3Fonts.ScaledTextPx(px, bold ? FontStyle.Bold : FontStyle.Regular, scale);
            try
            {
                Size sz = UiText.Measure(text ?? "", font,
                    new Size(1000, 40), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                return sz.Width + Math.Max(6, (int)Math.Ceiling(6f * scale));
            }
            finally
            {
                font.Dispose();
            }
        }

        public void ApplyB3Theme()
        {
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            if (headerTitle != null) headerTitle.ForeColor = DashboardPalette.Ink;
            Color ink = DashboardPalette.Ink;
            if (launchAtStartupHeading != null) launchAtStartupHeading.ForeColor = ink;
            if (autoStartServiceHeading != null) autoStartServiceHeading.ForeColor = ink;
            if (openWebHeading != null) openWebHeading.ForeColor = ink;
            if (portHeading != null) portHeading.ForeColor = ink;
            if (closeHeading != null) closeHeading.ForeColor = ink;
            if (languageHeading != null) languageHeading.ForeColor = ink;
            if (zoomHeading != null) zoomHeading.ForeColor = ink;
            if (themeHeading != null) themeHeading.ForeColor = ink;
            if (overlayHeading != null) overlayHeading.ForeColor = ink;
            if (autoStopHeading != null) autoStopHeading.ForeColor = ink;
            if (onDemandWakeHeading != null) onDemandWakeHeading.ForeColor = ink;
            if (onDemandWakeTag != null) onDemandWakeTag.ForeColor = DashboardPalette.Muted;
            if (feedbackLink != null) feedbackLink.BackColor = BackColor;
            if (statusLabel != null && string.IsNullOrEmpty(statusLabel.Text))
            {
                statusLabel.ForeColor = DashboardPalette.Muted;
            }
            UpdateOverlaySubControls();
            UpdateAutoStopControls();
            ApplyWindowTheme(true);
            Invalidate(true);
        }

        private bool SleepWakePolicySelected { get { return autoStopEnabled && onDemandWake; } }

        private string AutoStopHeadingText()
        {
            return SleepWakePolicySelected
                ? UiLanguage.T("空闲自动休眠", "Auto-sleep when idle")
                : UiLanguage.T("空闲自动停止", "Auto-stop when idle");
        }

        private string AutoStopUnitChoiceText()
        {
            return autoStopInSeconds
                ? UiLanguage.T("秒", "sec")
                : UiLanguage.T("分钟", "min");
        }

        private string AutoStopUnitText()
        {
            return SleepWakePolicySelected
                ? UiLanguage.T("后休眠", "sleep")
                : UiLanguage.T("后停止", "idle");
        }

        private void SyncAutoStopLabels()
        {
            if (autoStopHeading != null)
            {
                autoStopHeading.Text = AutoStopHeadingText();
                if (autoStopSwitch != null) autoStopSwitch.AccessibleName = autoStopHeading.Text;
            }
            if (autoStopUnitSelect != null)
            {
                autoStopUnitSelect.Text = AutoStopUnitChoiceText();
                autoStopUnitSelect.AccessibleName = UiLanguage.T("空闲时长单位", "Idle duration unit");
            }
            if (autoStopUnit != null)
            {
                autoStopUnit.Text = AutoStopUnitText();
            }
        }

        private void UpdateToolTips()
        {
            if (tip == null) return;
            string launchTip = UiLanguage.T(
                "登录 Windows 后在后台静默启动并直接最小化到系统托盘（通过当前用户注册表实现，无需管理员权限）",
                "Launch silently minimized to the system tray on Windows sign-in (uses current-user registry, no admin privileges required)");
            if (launchAtStartupHeading != null) tip.SetToolTip(launchAtStartupHeading, launchTip);
            if (launchAtStartupSwitch != null) tip.SetToolTip(launchAtStartupSwitch, launchTip);
            string autoStartTip = SleepWakePolicySelected
                ? UiLanguage.T(
                    "控制台启动后优先进入按需待命模式（监听端口不占显存，收到请求自动唤醒模型）",
                    "Automatically enter lightweight standby on launch (listens on the port without allocating VRAM; wakes on request)")
                : UiLanguage.T(
                    "控制台启动后自动拉起后台服务；若开启“空闲自动休眠 + 请求自动唤醒”，则会优先以轻量待命模式运行",
                    "Automatically start the background service on launch; prefers lightweight standby when idle auto-sleep and wake-on-request are enabled");
            if (autoStartServiceHeading != null) tip.SetToolTip(autoStartServiceHeading, autoStartTip);
            if (autoStartServiceSwitch != null) tip.SetToolTip(autoStartServiceSwitch, autoStartTip);
            string webTip = UiLanguage.T(
                "服务成功启动后，使用默认浏览器打开 Web UI",
                "Open the Web UI in your default browser after the service starts");
            tip.SetToolTip(openWebHeading, webTip);
            tip.SetToolTip(openWebSwitch, webTip);
            string portTip = UiLanguage.T("停止服务后可修改。自动选择 8081–8089，手动可指定 1–65535。",
                "Stop the service to change ports. Auto selects 8081–8089. Manual accepts 1–65535.");
            tip.SetToolTip(portMode, portTip);
            tip.SetToolTip(portHeading, portTip);
            tip.SetToolTip(portInput, portTip);
            string autoStopTip = autoStopPolicyLocked
                ? UiLanguage.T("服务启动或停止期间暂不可修改空闲自动停止策略",
                    "Idle auto-stop cannot be changed while the service is starting or stopping")
                : (SleepWakePolicySelected
                    ? UiLanguage.T(
                        "空闲超过设定时长后自动休眠释放显存与内存（支持自定义秒或分钟，如 15/30/45 秒或 5 分钟），端口继续待命等待请求唤醒",
                        "Sleep after this idle duration (custom seconds or minutes, e.g. 15/30/45 s or 5 min) to free VRAM and RAM while keeping the port ready to wake")
                    : UiLanguage.T(
                        "空闲超过设定时长后彻底停止服务并释放端口（支持自定义秒或分钟）；仅开启本项不会联动请求自动唤醒",
                        "Stop the service and release the port after this idle duration (custom seconds or minutes); enabling this alone never links wake-on-request"));
            tip.SetToolTip(autoStopHeading, autoStopTip);
            tip.SetToolTip(autoStopSwitch, autoStopTip);
            tip.SetToolTip(autoStopInput, autoStopTip);
            if (autoStopUnitSelect != null) tip.SetToolTip(autoStopUnitSelect, autoStopTip);
            tip.SetToolTip(autoStopUnit, autoStopTip);
            string wakeTip = autoStopPolicyLocked
                ? UiLanguage.T("服务启动或停止期间暂不可修改按需唤醒策略",
                    "Wake-on-request cannot be changed while the service is starting or stopping")
                : UiLanguage.T(
                    "可直接开启；开启后会自动开启空闲自动休眠。到点后只休眠释放显存，仍监听端口，收到请求自动加载模型。关闭本项但保留自动休眠时，到点会完全停止并释放端口；关闭空闲定时也会关闭请求唤醒。",
                    "Can be enabled directly; turning it on also enables idle auto-sleep. When idle it sleeps to free VRAM while keeping the port listening and wakes on request. Turning wake off while auto-sleep stays on makes idle expiry a full stop that releases the port. Turning off the idle timer also disables wake.");
            if (onDemandWakeHeading != null) tip.SetToolTip(onDemandWakeHeading, wakeTip);
            if (onDemandWakeTag != null) tip.SetToolTip(onDemandWakeTag, wakeTip);
            if (onDemandWakeSwitch != null) tip.SetToolTip(onDemandWakeSwitch, wakeTip);
        }

        private void UpdateAutoStopControls()
        {
            if (autoStopInput == null) return;
            bool editable = !autoStopPolicyLocked;
            if (autoStopSwitch != null)
            {
                autoStopSwitch.Enabled = editable;
                autoStopSwitch.TabStop = editable;
                autoStopSwitch.Invalidate();
            }
            if (onDemandWakeSwitch != null)
            {
                // Wake-on-request can be enabled directly; it turns on the idle
                // timer automatically, so it never depends on auto-stop state.
                onDemandWakeSwitch.Enabled = editable;
                onDemandWakeSwitch.TabStop = editable;
                onDemandWakeSwitch.Invalidate();
            }
            autoStopInput.Enabled = editable && autoStopEnabled;
            autoStopInput.TabStop = editable && autoStopEnabled;
            autoStopInput.Invalidate();
            if (autoStopUnitSelect != null)
            {
                autoStopUnitSelect.Enabled = editable && autoStopEnabled;
                autoStopUnitSelect.TabStop = editable && autoStopEnabled;
                autoStopUnitSelect.Invalidate();
            }
            if (autoStopUnit != null)
                autoStopUnit.ForeColor = editable && autoStopEnabled
                    ? DashboardPalette.Muted : DashboardPalette.SubtleDisabledFore;
            if (autoStopHeading != null)
                autoStopHeading.ForeColor = editable ? DashboardPalette.Ink : DashboardPalette.DisabledFore;
            if (onDemandWakeHeading != null)
                onDemandWakeHeading.ForeColor = editable ? DashboardPalette.Ink : DashboardPalette.DisabledFore;
            UpdateToolTips();
        }

        private void SetLanguageChoice(bool value)
        {
            bool changed = english != value;
            english = value;
            languageSelect.Text = value ? "English" : "中文";
            if (changed && !syncingControls)
            {
                ApplyLanguageLive();
            }
        }

        private void SetZoomChoice(int value)
        {
            int normalized = UiZoom.Normalize(value);
            bool changed = zoomPercent != normalized;
            zoomPercent = normalized;
            zoomSelect.Text = zoomPercent.ToString(CultureInfo.InvariantCulture) + "%";
            if (changed && !syncingControls)
            {
                UiZoom.Preview(zoomPercent);
                ScaledForm.RefreshAllOpenForms();
            }
        }

        private void SetThemeChoice(UiThemeMode value)
        {
            bool changed = themeMode != value;
            themeMode = value;
            int idx = value == UiThemeMode.System ? 0 : (value == UiThemeMode.Light ? 1 : 2);
            themePicker.SetSelected(idx, false);
            if (changed && !syncingControls)
            {
                UiTheme.Preview(themeMode);
                UiTheme.ApplyToAllOpenForms();
            }
        }

        private void SetCloseChoice(bool value)
        {
            bool changed = closeToTray != value;
            closeToTray = value;
            closePicker.SetSelected(value ? 0 : 1, false);
            if (changed && !syncingControls)
            {
                TrayHost.PreviewClosePreference(closeToTray);
            }
        }

        private static Control FindDeepFocused(Control root)
        {
            Control current = root;
            while (current is ContainerControl)
            {
                Control next = ((ContainerControl)current).ActiveControl;
                if (next == null || next == current) break;
                current = next;
            }
            return current == root ? null : current;
        }


        private void SetOverlayChoice(bool value)
        {
            bool changed = performanceOverlay != value;
            performanceOverlay = value;
            overlaySwitch.SetCheckedSilent(value);
            if (!value)
            {
                CloseActivePopup();
                overlayOpacitySlider.Capture = false;
                // If focus was on a sub-row that just became non-interactive,
                // move it to the still-enabled master switch.
                if (IsHandleCreated)
                {
                    Control focused = FindDeepFocused(this);
                    if (focused == overlayModePicker || focused == overlayOpacitySlider || focused == null ||
                        focused is SettingsForm)
                    {
                        if (overlaySwitch.CanFocus) overlaySwitch.Focus();
                    }
                }
            }
            UpdateOverlaySubControls();
            // Group stays expanded in both states; only preview changes are pushed.
            if (changed && !syncingControls)
            {
                PerformanceOverlayForm.Preview(performanceOverlay, overlayOpacity, overlayMode);
            }
        }

        private void SetOverlayMode(PerformanceOverlayMode value)
        {
            bool changed = overlayMode != value;
            overlayMode = value;
            overlayModePicker.SetSelected(OverlayModeToIndex(value), false);
            if (changed && !syncingControls)
            {
                PerformanceOverlayForm.Preview(performanceOverlay, overlayOpacity, overlayMode);
            }
        }

        private void UpdateOverlaySubControls()
        {
            // B3-III: "显示内容" and "透明度" are always visible; disabling the
            // master switch only makes them non-interactive. Labels stay
            // Enabled and keep semantic colors; interactive controls dim
            // through the palette's disabled tokens without vanishing.
            bool enabled = performanceOverlay;
            Color headingColor = enabled ? DashboardPalette.Text : DashboardPalette.SubtleDisabledFore;

            modeHeading.Visible = true;
            modeHeading.Enabled = true;
            modeHeading.ForeColor = headingColor;

            overlayModePicker.Visible = true;
            overlayModePicker.Enabled = enabled;
            overlayModePicker.TabStop = enabled;
            overlayModePicker.Cursor = enabled ? Cursors.Hand : Cursors.Default;
            overlayModePicker.Invalidate();

            opacityHeading.Visible = true;
            opacityHeading.Enabled = true;
            opacityHeading.ForeColor = headingColor;

            overlayOpacitySlider.Visible = true;
            overlayOpacitySlider.Enabled = enabled;
            overlayOpacitySlider.TabStop = enabled;
            overlayOpacitySlider.Cursor = enabled ? Cursors.Hand : Cursors.Default;
            if (!enabled) overlayOpacitySlider.Capture = false;
            overlayOpacitySlider.Invalidate();

            overlayOpacityValue.Visible = true;
            overlayOpacityValue.Enabled = true;
            overlayOpacityValue.ForeColor = enabled ? DashboardPalette.Ink : DashboardPalette.SubtleDisabledFore;
        }

        private void ApplyLanguageLive()
        {
            UiLanguage.English = english;
            UpdateLocalizedTexts();
            if (SettingsPreviewed != null)
            {
                SettingsPreviewed(this);
            }
            ApplyLanguageToControlForms();
        }

        private static void ApplyLanguageToControlForms()
        {
            var openForms = new List<Form>();
            foreach (Form open in Application.OpenForms)
            {
                openForms.Add(open);
            }
            foreach (Form open in openForms)
            {
                var controlForm = open as ControlForm;
                if (controlForm != null && !controlForm.IsDisposed && controlForm.IsHandleCreated)
                {
                    controlForm.ApplyLanguage();
                }
            }
        }

        private bool AutoStopDraftValid()
        {
            if (autoStopPolicyLocked) return true;
            if (!autoStopEnabled) return true;
            int parsed;
            return EngineTuning.TryParseAutoStopValue(autoStopDraftText, autoStopInSeconds, out parsed);
        }

        private bool ShowPortError(string message)
        {
            statusLabel.ForeColor = DashboardPalette.Red;
            statusLabel.Text = message;
            portInput.Focus();
            return false;
        }

        private void ShowAutoStopError()
        {
            if (statusLabel != null)
            {
                statusLabel.ForeColor = DashboardPalette.Red;
                statusLabel.Text = autoStopInSeconds
                    ? UiLanguage.T(
                        "请输入 1–604800 的整数秒（如 15、30、45）。",
                        "Enter whole seconds from 1 to 604800 (e.g. 15, 30, 45).")
                    : UiLanguage.T(
                        "请输入 1–10080 的整数分钟。",
                        "Enter whole minutes from 1 to 10080.");
            }
            if (autoStopInput != null && autoStopInput.CanFocus)
            {
                autoStopInput.Focus();
                autoStopInput.SelectionStart = 0;
                autoStopInput.SelectionLength = autoStopInput.Text == null ? 0 : autoStopInput.Text.Length;
            }
        }

        private bool AutoStopHasUnsavedChanges()
        {
            if (autoStopPolicyLocked) return false;
            if (onDemandWake != originalOnDemandWake) return true;
            if (autoStopEnabled != originalAutoStopEnabled) return true;
            if (!autoStopEnabled) return false;
            int parsed;
            if (!EngineTuning.TryParseAutoStopValue(autoStopDraftText, autoStopInSeconds, out parsed)) return true;
            return parsed != originalAutoStopSeconds;
        }

        private bool HasUnsavedChanges()
        {
            return portMode.Checked != (originalPortText.Length != 0) ||
                (portMode.Checked && portInput.Text.Trim() != originalPortText) ||
                launchAtStartup != originalLaunchAtStartup ||
                autoStartService != originalAutoStartService ||
                openWebOnStart != originalOpenWebOnStart ||
                english != originalEnglish ||
                closeToTray != originalCloseToTray ||
                zoomPercent != originalZoomPercent ||
                performanceOverlay != originalPerformanceOverlay ||
                overlayOpacity != originalOverlayOpacity ||
                overlayMode != originalOverlayMode ||
                themeMode != originalThemeMode ||
                AutoStopHasUnsavedChanges();
        }

        private void RevertPreview()
        {
            bool previous = syncingControls;
            syncingControls = true;
            try
            {
                launchAtStartup = originalLaunchAtStartup;
                autoStartService = originalAutoStartService;
                openWebOnStart = originalOpenWebOnStart;
                ResetPortChoice();
                launchAtStartupSwitch.SetCheckedSilent(originalLaunchAtStartup);
                autoStartServiceSwitch.SetCheckedSilent(originalAutoStartService);
                openWebSwitch.SetCheckedSilent(originalOpenWebOnStart);
                UiLanguage.English = originalEnglish;
                SetLanguageChoice(originalEnglish);
                SetZoomChoice(originalZoomPercent);
                SetThemeChoice(originalThemeMode);
                SetCloseChoice(originalCloseToTray);
                SetOverlayChoice(originalPerformanceOverlay);
                SetOverlayMode(originalOverlayMode);
                autoStopEnabled = originalAutoStopEnabled;
                autoStopInSeconds = originalAutoStopInSeconds;
                autoStopSeconds = originalAutoStopEnabled && originalAutoStopSeconds > 0
                    ? originalAutoStopSeconds : 30 * 60;
                autoStopDraftText = originalAutoStopDraftText;
                onDemandWake = originalOnDemandWake;
                autoStopSwitch.SetCheckedSilent(autoStopEnabled);
                onDemandWakeSwitch.SetCheckedSilent(onDemandWake);
                autoStopInput.Text = autoStopDraftText;
                SyncAutoStopLabels();
                UpdateAutoStopControls();
                overlayOpacity = originalOverlayOpacity;
                overlayOpacitySlider.Value = overlayOpacity;
                overlayOpacityValue.Text = overlayOpacity.ToString(CultureInfo.InvariantCulture) + "%";
                UpdateLocalizedTexts();
            }
            finally
            {
                syncingControls = previous;
            }
            if (SettingsPreviewed != null)
            {
                SettingsPreviewed(this);
            }
            ApplyLanguageToControlForms();
            TrayHost.PreviewClosePreference(originalCloseToTray);
            UiZoom.Load();
            UiTheme.Load();
            PerformanceOverlayForm.ClearPreview();
            UiTheme.ApplyToAllOpenForms();
            ScaledForm.RefreshAllOpenForms();
        }

        private void UpdateLocalizedTexts()
        {
            Text = UiLanguage.T("设置", "Settings");
            headerTitle.Text = Text;
            launchAtStartupHeading.Text = UiLanguage.T("开机自启", "Start with Windows");
            launchAtStartupSwitch.SetLabels(UiLanguage.T("开启", "On"), UiLanguage.T("关闭", "Off"));
            launchAtStartupSwitch.AccessibleName = launchAtStartupHeading.Text;
            autoStartServiceHeading.Text = UiLanguage.T("启动后自动运行服务", "Auto-start service on launch");
            autoStartServiceSwitch.SetLabels(UiLanguage.T("开启", "On"), UiLanguage.T("关闭", "Off"));
            autoStartServiceSwitch.AccessibleName = autoStartServiceHeading.Text;
            openWebHeading.Text = UiLanguage.T("服务启动时打开 Web UI", "Open Web UI on start");
            portHeading.Text = PortLabel();
            portMode.SetLabels(UiLanguage.T("手动", "Manual"), UiLanguage.T("自动", "Auto"));
            portMode.AccessibleName = UiLanguage.T("手动指定服务端口", "Use a manual API port");
            portInput.AccessibleName = portHeading.Text;
            openWebSwitch.SetLabels(UiLanguage.T("开启", "On"), UiLanguage.T("关闭", "Off"));
            openWebSwitch.AccessibleName = openWebHeading.Text;
            autoStopHeading.Text = AutoStopHeadingText();
            autoStopSwitch.SetLabels(UiLanguage.T("开启", "On"), UiLanguage.T("关闭", "Off"));
            autoStopSwitch.AccessibleName = autoStopHeading.Text;
            autoStopInput.AccessibleName = UiLanguage.T("空闲自动停止时长", "Idle auto-stop duration");
            if (autoStopUnitSelect != null)
            {
                autoStopUnitSelect.Text = AutoStopUnitChoiceText();
                autoStopUnitSelect.AccessibleName = UiLanguage.T("空闲时长单位", "Idle duration unit");
            }
            autoStopUnit.Text = AutoStopUnitText();
            onDemandWakeHeading.Text = UiLanguage.T("请求自动唤醒", "Wake on request");
            onDemandWakeTag.Text = WakeExperimentalTagText();
            onDemandWakeTag.AccessibleName = onDemandWakeTag.Text;
            onDemandWakeSwitch.SetLabels(UiLanguage.T("开启", "On"), UiLanguage.T("关闭", "Off"));
            onDemandWakeSwitch.AccessibleName = onDemandWakeHeading.Text;
            closeHeading.Text = UiLanguage.T("关闭主窗口时", "When closed (×)");
            closePicker.SetLabels(
                UiLanguage.T("最小化到托盘", "Minimize to tray"),
                UiLanguage.T("关闭控制台", "Close console"));
            closePicker.AccessibleName = closeHeading.Text;
            languageHeading.Text = UiLanguage.T("语言", "Language");
            languageSelect.AccessibleName = languageHeading.Text;
            languageSelect.Text = english ? "English" : "中文";
            zoomHeading.Text = UiLanguage.T("缩放", "Scale");
            zoomSelect.AccessibleName = zoomHeading.Text;
            zoomSelect.Text = zoomPercent.ToString(CultureInfo.InvariantCulture) + "%";
            themeHeading.Text = UiLanguage.T("主题", "Theme");
            themePicker.SetLabels(
                UiLanguage.T("跟随系统", "System"),
                UiLanguage.T("浅色", "Light"),
                UiLanguage.T("暗色", "Dark"));
            themePicker.AccessibleName = themeHeading.Text;
            overlayHeading.Text = UiLanguage.T("性能悬浮窗", "Performance overlay");
            overlaySwitch.SetLabels(UiLanguage.T("开启", "On"), UiLanguage.T("关闭", "Off"));
            overlaySwitch.AccessibleName = overlayHeading.Text;
            modeHeading.Text = UiLanguage.T("显示内容", "Show");
            overlayModePicker.SetLabels(OverlayModeLabels(UiLanguage.English));
            overlayModePicker.AccessibleName = modeHeading.Text;
            opacityHeading.Text = UiLanguage.T("透明度", "Opacity");
            overlayOpacitySlider.AccessibleName = opacityHeading.Text;
            closeButton.Text = UiLanguage.T("关闭", "Close");
            closeButton.AccessibleName = closeButton.Text;
            feedbackLink.Text = UiLanguage.T("问题反馈", "Feedback");
            feedbackLink.AccessibleName = "GitHub · " + feedbackLink.Text;
            saveButton.Text = UiLanguage.T("保存", "Save");
            saveButton.AccessibleName = saveButton.Text;
            UpdateToolTips();
            LayoutSettingsRows(false);
        }

        private bool SaveSettings()
        {
            int fixedPort = 0;
            if (portMode.Checked && !ServerEndpoint.TryParsePort(portInput.Text, out fixedPort))
                return ShowPortError(UiLanguage.T("请输入 1–65535 的端口号。", "Enter a port from 1 to 65535."));
            bool portChanged = fixedPort != ServerEndpoint.FixedPort;
            if (portChanged && (autoStopPolicyLocked || (PortLocked != null && PortLocked())))
                return ShowPortError(UiLanguage.T("请先停止服务，再修改端口。", "Stop the service before changing ports."));
            if (portChanged && fixedPort != 0 && !ServerEndpoint.IsFree(fixedPort))
                return ShowPortError(UiLanguage.T("端口 " + fixedPort + " 已占用或不可用。", "Port " + fixedPort + " is unavailable."));
            int previousPort = ServerEndpoint.Port;
            int nextPort = fixedPort != 0 ? fixedPort :
                ServerEndpoint.InPool(previousPort) ? previousPort : ServerEndpoint.DefaultPort;
            int selectedAutoStopSec = autoStopPolicyLocked ? originalAutoStopSeconds : 0;
            if (!autoStopPolicyLocked && autoStopEnabled)
            {
                if (!EngineTuning.TryParseAutoStopValue(autoStopDraftText, autoStopInSeconds, out selectedAutoStopSec))
                {
                    ShowAutoStopError();
                    return false;
                }
            }
            int selectedAutoStopMin = selectedAutoStopSec >= 60 && selectedAutoStopSec % 60 == 0
                ? selectedAutoStopSec / 60 : 0;
            int normalizedZoom = UiZoom.Normalize(zoomPercent);
            int clampedOpacity = Math.Max(40, Math.Min(100, overlayOpacity));
            string serializedTheme = themeMode == UiThemeMode.System ? "system"
                : (themeMode == UiThemeMode.Light ? "light" : "dark");
            bool saveClosePreference = TrayHost.ClosePreferenceKnown ||
                closeToTray != originalCloseToTray;
            bool launchAtStartupChanged = launchAtStartup != originalLaunchAtStartup;

            var updates = new List<KeyValuePair<string, string>>();
            if (portChanged)
            {
                updates.Add(new KeyValuePair<string, string>("fixed_server_port", fixedPort.ToString(CultureInfo.InvariantCulture)));
                updates.Add(new KeyValuePair<string, string>("server_port", nextPort.ToString(CultureInfo.InvariantCulture)));
            }
            updates.Add(new KeyValuePair<string, string>(WindowsStartup.LaunchAtStartupPrefKey, launchAtStartup ? "1" : "0"));
            updates.Add(new KeyValuePair<string, string>(WindowsStartup.AutoStartServicePrefKey, autoStartService ? "1" : "0"));
            updates.Add(new KeyValuePair<string, string>("open_web_on_start", openWebOnStart ? "1" : "0"));
            updates.Add(new KeyValuePair<string, string>("auto_stop_minutes",
                selectedAutoStopMin.ToString(CultureInfo.InvariantCulture)));
            updates.Add(new KeyValuePair<string, string>("auto_stop_seconds",
                selectedAutoStopSec.ToString(CultureInfo.InvariantCulture)));
            bool selectedOnDemandWake = selectedAutoStopSec > 0 && SelectedOnDemandWake;
            updates.Add(new KeyValuePair<string, string>("on_demand_wake", selectedOnDemandWake ? "1" : "0"));
            updates.Add(new KeyValuePair<string, string>("language", english ? "en" : "zh"));
            updates.Add(new KeyValuePair<string, string>("ui_zoom", normalizedZoom.ToString(CultureInfo.InvariantCulture)));
            updates.Add(new KeyValuePair<string, string>("ui_theme", serializedTheme));
            updates.Add(new KeyValuePair<string, string>("performance_overlay", performanceOverlay ? "1" : "0"));
            updates.Add(new KeyValuePair<string, string>("performance_overlay_opacity", clampedOpacity.ToString(CultureInfo.InvariantCulture)));
            updates.Add(new KeyValuePair<string, string>("performance_overlay_mode", PerformanceOverlayPreference.ModeKeyValue(overlayMode)));
            if (saveClosePreference)
            {
                updates.Add(new KeyValuePair<string, string>("close_to_tray", closeToTray ? "1" : "0"));
                updates.Add(new KeyValuePair<string, string>("close_to_tray_prompted", "1"));
            }

            if (launchAtStartupChanged && !LauncherStorage.CanWrite(LauncherStorage.PrefsWritePath))
            {
                statusLabel.ForeColor = DashboardPalette.Red;
                statusLabel.Text = UiLanguage.T(
                    "无法保存设置，请检查配置目录是否可写后重试。",
                    "Could not save settings. Check folder permissions and retry.");
                return false;
            }

            if (launchAtStartupChanged)
            {
                string startupError;
                if (!WindowsStartup.TrySetLaunchAtStartup(launchAtStartup, Application.ExecutablePath, out startupError))
                {
                    statusLabel.ForeColor = DashboardPalette.Red;
                    statusLabel.Text = UiLanguage.T(
                        "无法更新开机自启设置：" + (string.IsNullOrWhiteSpace(startupError) ? "注册表拒绝访问" : startupError),
                        "Could not update startup registry: " + (string.IsNullOrWhiteSpace(startupError) ? "access denied" : startupError));
                    return false;
                }
            }

            bool written = false;
            try
            {
                written = LauncherStorage.UpdateValues(LauncherStorage.PrefsWritePath, updates);
            }
            catch
            {
                written = false;
            }
            if (!written)
            {
                if (launchAtStartupChanged)
                {
                    string ignored;
                    try { WindowsStartup.TrySetLaunchAtStartup(originalLaunchAtStartup, Application.ExecutablePath, out ignored); }
                    catch { }
                }
                statusLabel.ForeColor = DashboardPalette.Red;
                statusLabel.Text = UiLanguage.T(
                    "无法保存设置，请检查配置目录是否可写后重试。",
                    "Could not save settings. Check folder permissions and retry.");
                return false;
            }

            PreviousPort = previousPort;
            if (portChanged) ServerEndpoint.Configure(fixedPort, nextPort);
            originalPortText = fixedPort == 0 ? "" : fixedPort.ToString(CultureInfo.InvariantCulture);
            ResetPortChoice();
            zoomPercent = normalizedZoom;
            overlayOpacity = clampedOpacity;
            UiLanguage.SetCommitted(english);
            UiZoom.ApplyCommitted(zoomPercent);
            UiTheme.ApplyCommitted(themeMode);
            if (saveClosePreference)
            {
                TrayHost.ApplyCommittedClosePreference(closeToTray);
            }

            HasSaved = true;
            if (autoStopEnabled)
            {
                autoStopSeconds = selectedAutoStopSec;
                autoStopDraftText = FormatAutoStopInputValue(selectedAutoStopSec, autoStopInSeconds);
                if (!string.Equals(autoStopInput.Text, autoStopDraftText, StringComparison.Ordinal))
                {
                    bool prevSync = syncingControls;
                    syncingControls = true;
                    try { autoStopInput.Text = autoStopDraftText; }
                    finally { syncingControls = prevSync; }
                }
            }
            originalAutoStopEnabled = autoStopEnabled;
            originalAutoStopSeconds = selectedAutoStopSec;
            originalAutoStopInSeconds = autoStopInSeconds;
            originalAutoStopDraftText = autoStopDraftText;
            onDemandWake = selectedOnDemandWake;
            originalOnDemandWake = selectedOnDemandWake;
            onDemandWakeSwitch.SetCheckedSilent(onDemandWake);
            SyncAutoStopLabels();
            originalLaunchAtStartup = launchAtStartup;
            originalAutoStartService = autoStartService;
            originalOpenWebOnStart = openWebOnStart;
            originalEnglish = english;
            originalCloseToTray = closeToTray;
            originalZoomPercent = zoomPercent;
            originalPerformanceOverlay = performanceOverlay;
            originalOverlayOpacity = overlayOpacity;
            originalOverlayMode = overlayMode;
            originalThemeMode = themeMode;

            PerformanceOverlayForm.ClearPreview();
            UpdateLocalizedTexts();
            statusLabel.ForeColor = DashboardPalette.Green;
            statusLabel.Text = UiLanguage.T("设置已保存", "Settings saved");

            if (SettingsSaved != null)
            {
                SettingsSaved(this);
            }
            ApplyLanguageToControlForms();
            UiTheme.ApplyToAllOpenForms();
            ScaledForm.RefreshAllOpenForms();
            return true;
        }

        internal bool SaveFromShell()
        {
            return SaveSettings();
        }

        internal override bool CanLeavePage()
        {
            CloseActivePopup();
            if (!AutoStopDraftValid())
            {
                ShowAutoStopError();
                return false;
            }
            if (!HasUnsavedChanges()) return true;
            DialogResult choice = SettingsUnsavedPrompt.Ask(this);
            if (choice == DialogResult.Yes) return SaveSettings();
            if (choice == DialogResult.No)
            {
                RevertPreview();
                return true;
            }
            return false;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            CloseActivePopup();
            if (e.CloseReason != CloseReason.WindowsShutDown && !AutoStopDraftValid())
            {
                ShowAutoStopError();
                e.Cancel = true;
                return;
            }
            if (e.CloseReason != CloseReason.WindowsShutDown && HasUnsavedChanges())
            {
                DialogResult choice = SettingsUnsavedPrompt.Ask(this);
                if (choice == DialogResult.Yes)
                {
                    if (!SaveSettings())
                    {
                        e.Cancel = true;
                    }
                }
                else if (choice == DialogResult.No)
                {
                    RevertPreview();
                }
                else
                {
                    e.Cancel = true;
                }
                if (e.Cancel)
                {
                    return;
                }
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            CloseActivePopup();
            base.OnFormClosed(e);
            if (HasUnsavedChanges())
            {
                RevertPreview();
            }
            PerformanceOverlayForm.ClearPreview();
            PerformanceOverlayForm.ApplyPreference();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CloseActivePopup();
                if (tip != null) tip.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal enum CloseWindowChoice
    {
        Cancel,
        Tray,
        Exit
    }
}
