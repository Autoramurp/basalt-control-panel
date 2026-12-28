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
        private readonly CardPanel startupCard;
        private readonly CardPanel uiCard;
        private readonly CardPanel overlayCard;

        private readonly Label openWebHeading;
        private readonly B3ToggleSwitch openWebSwitch;
        private readonly Label autoStopHeading;
        private readonly B3ToggleSwitch autoStopSwitch;
        private readonly SetupInput autoStopInput;
        private readonly SetupSelect autoStopUnitSelect;
        private readonly Label autoStopUnit;
        private readonly Label onDemandWakeHeading;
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
        internal bool SelectedOnDemandWake { get { return autoStopPolicyLocked ? originalOnDemandWake : onDemandWake; } }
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
            bool currentPerformanceOverlay = false, bool? currentOpenWebOnStart = null)
        {
            openWebOnStart = currentOpenWebOnStart.HasValue ? currentOpenWebOnStart.Value : ReadOpenWebPref();
            originalOpenWebOnStart = openWebOnStart;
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
            onDemandWake = autoStopEnabled && EngineTuning.LoadOnDemandWake();
            originalOnDemandWake = onDemandWake;

            Text = UiLanguage.T("设置", "Settings");
            ClientSize = new Size(900, 492);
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

            // Card 1: Startup & close
            startupCard = MakeCard("startupCard");
            Controls.Add(startupCard);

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
                if (!autoStopEnabled && onDemandWake)
                {
                    onDemandWake = false;
                    if (onDemandWakeSwitch != null) onDemandWakeSwitch.SetCheckedSilent(false);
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
            startupCard.Controls.Add(autoStopHeading);
            startupCard.Controls.Add(autoStopSwitch);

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
            startupCard.Controls.Add(autoStopInput);

            autoStopUnitSelect = new SetupSelect();
            autoStopUnitSelect.Name = "autoStopUnitSelect";
            autoStopUnitSelect.UseButtonSurface = true;
            autoStopUnitSelect.Font = B3Fonts.TextPx(11.5f, FontStyle.Regular);
            autoStopUnitSelect.Text = AutoStopUnitChoiceText();
            autoStopUnitSelect.AccessibleName = UiLanguage.T("空闲时长单位", "Idle duration unit");
            autoStopUnitSelect.Click += delegate { ShowAutoStopUnitMenu(); };
            startupCard.Controls.Add(autoStopUnitSelect);

            autoStopUnit = MakeRowLabel("autoStopUnit", AutoStopUnitText(), false);
            autoStopUnit.Font = B3Fonts.TextPx(11.5f, FontStyle.Regular);
            autoStopUnit.ForeColor = DashboardPalette.Muted;
            startupCard.Controls.Add(autoStopUnit);

            onDemandWakeHeading = MakeRowLabel("onDemandWakeHeading", UiLanguage.T("请求自动唤醒", "Wake on request"), false);
            onDemandWakeTag = MakeRowLabel("onDemandWakeTag", WakeExperimentalTagText(), false);
            onDemandWakeTag.Font = B3Fonts.TextPx(11f, FontStyle.Regular);
            onDemandWakeTag.ForeColor = DashboardPalette.Muted;
            onDemandWakeTag.AccessibleName = onDemandWakeTag.Text;
            startupCard.Controls.Add(onDemandWakeTag);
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
                    autoStopEnabled = true;
                    autoStopSwitch.SetCheckedSilent(true);
                    int parsedDraft;
                    bool hadCustomSaved = originalAutoStopSeconds > 0;
                    if (!hadCustomSaved || !EngineTuning.TryParseAutoStopValue(autoStopDraftText, autoStopInSeconds, out parsedDraft))
                    {
                        autoStopInSeconds = hadCustomSaved && (originalAutoStopSeconds < 60 || originalAutoStopSeconds % 60 != 0);
                        autoStopSeconds = hadCustomSaved ? originalAutoStopSeconds : 5 * 60;
                        autoStopDraftText = FormatAutoStopInputValue(autoStopSeconds, autoStopInSeconds);
                        bool prevSync = syncingControls;
                        syncingControls = true;
                        try { autoStopInput.Text = autoStopDraftText; }
                        finally { syncingControls = prevSync; }
                    }
                }
                SyncAutoStopLabels();
                UpdateAutoStopControls();
                LayoutSettingsRows(false);
            };
            startupCard.Controls.Add(onDemandWakeHeading);
            startupCard.Controls.Add(onDemandWakeSwitch);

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

            // Card 2: Appearance
            uiCard = MakeCard("uiCard");
            Controls.Add(uiCard);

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

            // Card 3: Collapsible performance overlay
            overlayCard = MakeCard("overlayCard");
            Controls.Add(overlayCard);

            overlayHeading = MakeRowLabel("overlayHeading", UiLanguage.T("性能悬浮窗", "Performance overlay"), true);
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
            Controls.Add(statusLabel);

            closeButton = MakeActionButton("closeButton", UiLanguage.T("关闭", "Close"), B3ButtonVariant.Secondary);
            closeButton.Click += delegate { Close(); };
            Controls.Add(closeButton);

            saveButton = MakeActionButton("saveButton", UiLanguage.T("保存", "Save"), B3ButtonVariant.Primary);
            saveButton.Click += delegate { SaveSettings(); };
            Controls.Add(saveButton);
            AcceptButton = saveButton;
            CancelButton = closeButton;

            // B3-III tab order across the visually ordered groups:
            // performance overlay (toggle -> show -> opacity, disabled sub-rows skipped)
            // -> startup & close -> appearance -> footer actions.
            overlayCard.TabIndex = 0;
            overlaySwitch.TabIndex = 0;
            overlayModePicker.TabIndex = 1;
            overlayOpacitySlider.TabIndex = 2;
            startupCard.TabIndex = 1;
            openWebSwitch.TabIndex = 0;
            autoStopSwitch.TabIndex = 1;
            autoStopInput.TabIndex = 2;
            autoStopUnitSelect.TabIndex = 3;
            onDemandWakeSwitch.TabIndex = 4;
            closePicker.TabIndex = 5;
            uiCard.TabIndex = 2;
            languageSelect.TabIndex = 0;
            zoomSelect.TabIndex = 1;
            themePicker.TabIndex = 2;
            closeButton.TabIndex = 3;
            saveButton.TabIndex = 4;

            openWebSwitch.SetCheckedSilent(openWebOnStart);
            autoStopSwitch.SetCheckedSilent(autoStopEnabled);
            onDemandWakeSwitch.SetCheckedSilent(onDemandWake);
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

        private static CardPanel MakeCard(string name)
        {
            var card = new CardPanel();
            card.Name = name;
            card.B3Style = true;
            card.Radius = 9;
            card.BackColor = Color.Transparent;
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

        private bool ToggleActivePopup(Control anchor)
        {
            if (activePopup == null || activePopup.IsDisposed)
            {
                activePopup = null;
                return false;
            }
            OptionPopup open = activePopup;
            bool sameAnchor = ReferenceEquals(open.AnchorControl, anchor);
            activePopup = null;
            try { open.Close(); } catch { }
            return sameAnchor;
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
            if (ToggleActivePopup(autoStopUnitSelect)) return;
            string[] labels = new[]
            {
                UiLanguage.T("秒", "sec"),
                UiLanguage.T("分钟", "min")
            };
            int current = autoStopInSeconds ? 0 : 1;
            var popup = new OptionPopup(autoStopUnitSelect, labels, null, current, delegate(int idx)
            {
                SetAutoStopUnitChoice(idx == 0);
            });
            activePopup = popup;
            popup.FormClosed += delegate { if (activePopup == popup) activePopup = null; };
            popup.Show(this);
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
            if (ToggleActivePopup(languageSelect)) return;
            string[] labels = new[] { "中文", "English" };
            int current = english ? 1 : 0;
            var popup = new OptionPopup(languageSelect, labels, null, current, delegate(int idx)
            {
                SetLanguageChoice(idx == 1);
            });
            activePopup = popup;
            popup.FormClosed += delegate { if (activePopup == popup) activePopup = null; };
            popup.Show(this);
        }

        private void ShowZoomMenu()
        {
            if (ToggleActivePopup(zoomSelect)) return;
            int[] steps = UiZoom.Steps;
            string[] labels = new string[steps.Length];
            int current = 0;
            for (int i = 0; i < steps.Length; i++)
            {
                labels[i] = steps[i].ToString(CultureInfo.InvariantCulture) + "%";
                if (steps[i] == zoomPercent) current = i;
            }
            var popup = new OptionPopup(zoomSelect, labels, null, current, delegate(int idx)
            {
                if (idx >= 0 && idx < steps.Length)
                {
                    SetZoomChoice(steps[idx]);
                }
            });
            activePopup = popup;
            popup.FormClosed += delegate { if (activePopup == popup) activePopup = null; };
            popup.Show(this);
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
                return sz.Width + Math.Max(6, (int)Math.Ceiling(6f * scale));
            }
            return MeasureTextPx(text, fallbackPx, false, scale);
        }

        private void LayoutWakeToggleRow(int padX, int y, int rightEdge, int rowH, float scale)
        {
            LayoutToggleRow(onDemandWakeHeading, onDemandWakeSwitch, padX, y, rightEdge, rowH, scale);
            if (onDemandWakeTag == null) return;
            int availW = Math.Max(S(24f), onDemandWakeSwitch.Left - padX - S(10f));
            int headingW = MeasureLabelTextPx(onDemandWakeHeading, onDemandWakeHeading.Text, 12.5f, scale);
            int tagW = MeasureLabelTextPx(onDemandWakeTag, onDemandWakeTag.Text, 11f, scale);
            int gap = S(6f);
            if (headingW + gap + tagW > availW)
            {
                // Extremely narrow fallback: never let the annotation crowd the switch.
                onDemandWakeHeading.SetBounds(padX, y, availW, rowH);
                onDemandWakeTag.Visible = false;
                return;
            }
            onDemandWakeHeading.SetBounds(padX, y, headingW, rowH);
            int tagH = Math.Min(rowH, S(18f));
            onDemandWakeTag.SetBounds(padX + headingW + gap, y + (rowH - tagH) / 2, tagW, tagH);
            onDemandWakeTag.Visible = true;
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

        private void LayoutSettingsRows(bool updateWindowHeight)
        {
            if (headerTitle == null || startupCard == null || uiCard == null || overlayCard == null || saveButton == null ||
                WindowState == FormWindowState.Minimized)
            {
                return;
            }
            float scale = IsHandleCreated ? EffectiveScale : 1f;
            int padX = IsHostedInWindow ? S(1f) : S(20f);
            int cardW = Math.Max(S(320f), ClientSize.Width - padX * 2);
            int cardPadX = S(17f);
            int innerW = Math.Max(S(240f), cardW - cardPadX * 2);
            int innerRight = cardPadX + innerW;
            int pickH = S(28f);

            // B3-IV: overlay first, then service & close (open-web, auto-stop,
            // close behaviour) and appearance. Updates live in the sidebar.
            const int logicalHeight = 536;
            if (updateWindowHeight)
            {
                UpdateDesignHeight(logicalHeight);
            }
            float logicalClientHeight = scale > 0.05f ? ClientSize.Height / scale : logicalHeight;
            headerTitle.Visible = !IsHostedInWindow;
            bool compact = logicalClientHeight > 0 && logicalClientHeight < (IsHostedInWindow ? 482f : 532f);
            int firstY = IsHostedInWindow ? S(2f) : S(compact ? 28f : 46f);

            SuspendLayout();
            startupCard.SuspendLayout();
            uiCard.SuspendLayout();
            overlayCard.SuspendLayout();
            try
            {
                if (!compact)
                {
                    headerTitle.SetBounds(padX, S(4f), cardW, S(36f));

                    // Group 1: Performance overlay (118px, always expanded)
                    overlayCard.SetBounds(padX, firstY, cardW, S(118f));
                    LayoutToggleRow(overlayHeading, overlaySwitch, cardPadX, S(4f), innerRight, S(38f), scale);
                    int subPad = cardPadX + S(14f);
                    LayoutPickerRow(modeHeading, overlayModePicker, subPad, S(42f), innerRight, S(38f), pickH, scale);
                    int opY = S(80f);
                    int opH = S(32f);
                    int valW = S(38f);
                    int sliderMaxW = S(180f);
                    int opCapW = MeasureTextPx(opacityHeading.Text, 12f, false, scale);
                    int sliderW = Math.Max(S(100f), Math.Min(sliderMaxW, (innerRight - subPad) - opCapW - valW - S(18f)));
                    overlayOpacityValue.SetBounds(innerRight - valW, opY, valW, opH);
                    int sliderX = overlayOpacityValue.Left - S(8f) - sliderW;
                    overlayOpacitySlider.SetBounds(sliderX, opY + (opH - S(22f)) / 2, sliderW, S(22f));
                    opacityHeading.SetBounds(subPad, opY, Math.Max(S(36f), sliderX - subPad - S(8f)), opH);

                    // Group 2: Service & close (172px): open Web UI, idle auto-stop, on-demand wake, close action
                    startupCard.SetBounds(padX, firstY + S(126f), cardW, S(172f));
                    LayoutToggleRow(openWebHeading, openWebSwitch, cardPadX, S(4f), innerRight, S(40f), scale);

                    int autoRowY = S(44f);
                    int autoRowH = S(40f);
                    int unitW = MeasureTextPx(autoStopUnit.Text, 11.5f, false, scale) + S(2f);
                    int unitSelW = S(64f);
                    int inputW = S(56f);
                    int inputH = S(28f);
                    int rowGap = S(6f);
                    int swW = autoStopSwitch.MeasureIdealWidth(scale);
                    int swH = Math.Max(20, (int)Math.Round(24f * scale));
                    autoStopUnit.SetBounds(innerRight - unitW, autoRowY, unitW, autoRowH);
                    autoStopUnitSelect.SetBounds(autoStopUnit.Left - rowGap - unitSelW, autoRowY + (autoRowH - inputH) / 2, unitSelW, inputH);
                    autoStopInput.SetBounds(autoStopUnitSelect.Left - rowGap - inputW, autoRowY + (autoRowH - inputH) / 2, inputW, inputH);
                    autoStopSwitch.SetBounds(autoStopInput.Left - rowGap - swW, autoRowY + (autoRowH - swH) / 2, swW, swH);
                    autoStopHeading.SetBounds(cardPadX, autoRowY, Math.Max(S(40f), autoStopSwitch.Left - cardPadX - rowGap), autoRowH);

                    LayoutWakeToggleRow(cardPadX, S(84f), innerRight, S(40f), scale);
                    LayoutPickerRow(closeHeading, closePicker, cardPadX, S(124f), innerRight, S(42f), pickH, scale);

                    // Group 3: Appearance (128px): language, zoom, and theme on separate rows
                    uiCard.SetBounds(padX, firstY + S(306f), cardW, S(128f));
                    int row1Y = S(4f);
                    int row2Y = S(44f);
                    int rowH = S(40f);
                    int dropH = S(28f);
                    int dropW = Math.Min(S(148f), Math.Max(S(108f), innerW / 3));

                    languageSelect.SetBounds(innerRight - dropW, row1Y + (rowH - dropH) / 2, dropW, dropH);
                    languageHeading.SetBounds(cardPadX, row1Y, Math.Max(S(40f), languageSelect.Left - cardPadX - S(10f)), rowH);

                    zoomSelect.SetBounds(innerRight - dropW, row2Y + (rowH - dropH) / 2, dropW, dropH);
                    zoomHeading.SetBounds(cardPadX, row2Y, Math.Max(S(40f), zoomSelect.Left - cardPadX - S(10f)), rowH);

                    LayoutPickerRow(themeHeading, themePicker, cardPadX, S(84f), innerRight, rowH, pickH, scale);

                }
                else
                {
                    // Compact vertical rhythm for short workspaces:
                    // every grouped row and the sticky footer stay
                    // inside the visible page without scrolling.
                    headerTitle.SetBounds(padX, S(0f), cardW, S(26f));

                    overlayCard.SetBounds(padX, firstY, cardW, S(96f));
                    LayoutToggleRow(overlayHeading, overlaySwitch, cardPadX, S(2f), innerRight, S(31f), scale);
                    int subPad = cardPadX + S(14f);
                    int compactPickH = S(25f);
                    LayoutPickerRow(modeHeading, overlayModePicker, subPad, S(33f), innerRight, S(31f), compactPickH, scale);
                    int opY = S(64f);
                    int opH = S(28f);
                    int valW = S(38f);
                    int opCapW = MeasureTextPx(opacityHeading.Text, 12f, false, scale);
                    int sliderW = Math.Max(S(96f), Math.Min(S(180f), (innerRight - subPad) - opCapW - valW - S(18f)));
                    overlayOpacityValue.SetBounds(innerRight - valW, opY, valW, opH);
                    int sliderX = overlayOpacityValue.Left - S(8f) - sliderW;
                    overlayOpacitySlider.SetBounds(sliderX, opY + (opH - S(22f)) / 2, sliderW, S(22f));
                    opacityHeading.SetBounds(subPad, opY, Math.Max(S(36f), sliderX - subPad - S(8f)), opH);

                    startupCard.SetBounds(padX, firstY + S(102f), cardW, S(140f));
                    LayoutToggleRow(openWebHeading, openWebSwitch, cardPadX, S(2f), innerRight, S(34f), scale);

                    int autoRowY = S(36f);
                    int autoRowH = S(34f);
                    int unitW = MeasureTextPx(autoStopUnit.Text, 11.5f, false, scale) + S(2f);
                    int unitSelW = S(60f);
                    int inputW = S(54f);
                    int inputH = S(26f);
                    int rowGap = S(5f);
                    int swW = autoStopSwitch.MeasureIdealWidth(scale);
                    int swH = Math.Max(20, (int)Math.Round(24f * scale));
                    autoStopUnit.SetBounds(innerRight - unitW, autoRowY, unitW, autoRowH);
                    autoStopUnitSelect.SetBounds(autoStopUnit.Left - rowGap - unitSelW, autoRowY + (autoRowH - inputH) / 2, unitSelW, inputH);
                    autoStopInput.SetBounds(autoStopUnitSelect.Left - rowGap - inputW, autoRowY + (autoRowH - inputH) / 2, inputW, inputH);
                    autoStopSwitch.SetBounds(autoStopInput.Left - rowGap - swW, autoRowY + (autoRowH - swH) / 2, swW, swH);
                    autoStopHeading.SetBounds(cardPadX, autoRowY, Math.Max(S(40f), autoStopSwitch.Left - cardPadX - rowGap), autoRowH);

                    LayoutWakeToggleRow(cardPadX, S(70f), innerRight, S(34f), scale);
                    LayoutPickerRow(closeHeading, closePicker, cardPadX, S(104f), innerRight, S(34f), compactPickH, scale);

                    uiCard.SetBounds(padX, firstY + S(248f), cardW, S(104f));
                    int row1Y = S(2f);
                    int row2Y = S(35f);
                    int rowH = S(33f);
                    int dropH = S(26f);
                    int dropW = Math.Min(S(140f), Math.Max(S(100f), innerW / 3));
                    languageSelect.SetBounds(innerRight - dropW, row1Y + (rowH - dropH) / 2, dropW, dropH);
                    languageHeading.SetBounds(cardPadX, row1Y, Math.Max(S(40f), languageSelect.Left - cardPadX - S(8f)), rowH);
                    zoomSelect.SetBounds(innerRight - dropW, row2Y + (rowH - dropH) / 2, dropW, dropH);
                    zoomHeading.SetBounds(cardPadX, row2Y, Math.Max(S(40f), zoomSelect.Left - cardPadX - S(8f)), rowH);
                    LayoutPickerRow(themeHeading, themePicker, cardPadX, S(68f), innerRight, S(33f), compactPickH, scale);

                }

                int footerTop = uiCard.Bottom;
                int btnH = S(IsHostedInWindow ? 32f : 30f);
                int btnW = S(76f);
                int btnGap = S(9f);
                int minBtnY = footerTop + S(compact ? 10f : 14f);
                int btnY = IsHostedInWindow
                    ? Math.Max(minBtnY, ClientSize.Height - btnH - S(4f))
                    : minBtnY;
                saveButton.SetBounds(padX + cardW - btnW, btnY, btnW, btnH);
                closeButton.SetBounds(saveButton.Left - btnGap - btnW, btnY, btnW, btnH);
                int statusW = Math.Max(S(60f), closeButton.Left - padX - S(10f));
                statusLabel.SetBounds(padX, btnY - S(2f), statusW, btnH + S(4f));

                Invalidate(false);
            }
            finally
            {
                overlayCard.ResumeLayout(false);
                uiCard.ResumeLayout(false);
                startupCard.ResumeLayout(false);
                ResumeLayout(false);
            }
        }

        private static void LayoutToggleRow(Label heading, B3ToggleSwitch toggle,
            int padX, int y, int rightEdge, int rowH, float scale)
        {
            int toggleH = Math.Max(20, (int)Math.Round(24f * scale));
            int toggleW = toggle.MeasureIdealWidth(scale);
            int tx = rightEdge - toggleW;
            toggle.SetBounds(tx, y + (rowH - toggleH) / 2, toggleW, toggleH);
            heading.SetBounds(padX, y, Math.Max(40, tx - padX - (int)Math.Round(10f * scale)), rowH);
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
            if (openWebHeading != null) openWebHeading.ForeColor = ink;
            if (closeHeading != null) closeHeading.ForeColor = ink;
            if (languageHeading != null) languageHeading.ForeColor = ink;
            if (zoomHeading != null) zoomHeading.ForeColor = ink;
            if (themeHeading != null) themeHeading.ForeColor = ink;
            if (overlayHeading != null) overlayHeading.ForeColor = ink;
            if (autoStopHeading != null) autoStopHeading.ForeColor = ink;
            if (onDemandWakeHeading != null) onDemandWakeHeading.ForeColor = ink;
            if (onDemandWakeTag != null) onDemandWakeTag.ForeColor = DashboardPalette.Muted;
            if (statusLabel != null && string.IsNullOrEmpty(statusLabel.Text))
            {
                statusLabel.ForeColor = DashboardPalette.Muted;
            }
            UpdateOverlaySubControls();
            UpdateAutoStopControls();
            ApplyWindowTheme(true);
            Invalidate(true);
        }

        private string AutoStopHeadingText()
        {
            return onDemandWake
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
            return onDemandWake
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
            string webTip = UiLanguage.T(
                "服务成功启动后，使用默认浏览器打开 Web UI",
                "Open the Web UI in your default browser after the service starts");
            tip.SetToolTip(openWebHeading, webTip);
            tip.SetToolTip(openWebSwitch, webTip);
            string autoStopTip = autoStopPolicyLocked
                ? UiLanguage.T("服务启动或停止期间暂不可修改空闲自动停止策略",
                    "Idle auto-stop cannot be changed while the service is starting or stopping")
                : (onDemandWake
                    ? UiLanguage.T(
                        "空闲超过设定时长后自动休眠释放显存与内存（支持自定义秒或分钟，如 15/30/45 秒或 5 分钟），端口继续待命等待请求唤醒",
                        "Sleep after this idle duration (custom seconds or minutes, e.g. 15/30/45 s or 5 min) to free VRAM and RAM while keeping the port ready to wake")
                    : UiLanguage.T(
                        "空闲超过设定时长后自动停止服务（支持自定义秒或分钟）；关闭表示永不自动停止",
                        "Stop the service after this idle duration (custom seconds or minutes); Off disables auto-stop"));
            tip.SetToolTip(autoStopHeading, autoStopTip);
            tip.SetToolTip(autoStopSwitch, autoStopTip);
            tip.SetToolTip(autoStopInput, autoStopTip);
            if (autoStopUnitSelect != null) tip.SetToolTip(autoStopUnitSelect, autoStopTip);
            tip.SetToolTip(autoStopUnit, autoStopTip);
            string wakeTip = autoStopPolicyLocked
                ? UiLanguage.T("服务启动或停止期间暂不可修改按需唤醒策略",
                    "Wake-on-request cannot be changed while the service is starting or stopping")
                : UiLanguage.T(
                    "由控制台常驻监听 API 端口：空闲休眠释放显存与内存后，收到任意浏览器或 API 请求自动拉起引擎并转发，后台托盘通知状态变化",
                    "Keep the API port listening via the console proxy: wake the engine automatically on any browser or API request after idle sleep, with tray notifications in the background");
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
            return openWebOnStart != originalOpenWebOnStart ||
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
                openWebOnStart = originalOpenWebOnStart;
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
            openWebHeading.Text = UiLanguage.T("服务启动时打开 Web UI", "Open Web UI on start");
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
            saveButton.Text = UiLanguage.T("保存", "Save");
            saveButton.AccessibleName = saveButton.Text;
            UpdateToolTips();
            LayoutSettingsRows(false);
        }

        private bool SaveSettings()
        {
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

            var updates = new List<KeyValuePair<string, string>>();
            updates.Add(new KeyValuePair<string, string>("open_web_on_start", openWebOnStart ? "1" : "0"));
            updates.Add(new KeyValuePair<string, string>("auto_stop_minutes",
                selectedAutoStopMin.ToString(CultureInfo.InvariantCulture)));
            updates.Add(new KeyValuePair<string, string>("auto_stop_seconds",
                selectedAutoStopSec.ToString(CultureInfo.InvariantCulture)));
            bool selectedOnDemandWake = autoStopPolicyLocked
                ? originalOnDemandWake
                : (onDemandWake && selectedAutoStopSec > 0);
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
                statusLabel.ForeColor = DashboardPalette.Red;
                statusLabel.Text = UiLanguage.T(
                    "无法保存设置，请检查配置目录是否可写后重试。",
                    "Could not save settings. Check folder permissions and retry.");
                return false;
            }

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
