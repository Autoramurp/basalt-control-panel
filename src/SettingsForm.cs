using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class SettingsForm : ScaledForm
    {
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
        private readonly CapsuleChoice languageSwitch;
        private readonly CapsuleChoice themeSwitch;
        private readonly CapsuleChoice closeSwitch;
        private readonly CapsuleChoice overlaySwitch;
        private readonly FlatButton[] overlayModeButtons;
        private readonly OpacitySlider overlayOpacitySlider;
        private readonly Label overlayOpacityValue;
        private readonly FlatButton[] zoomButtons;
        private readonly Label statusLabel;
        private readonly Label overlayCardHeading;
        private readonly Label modeLabel;
        private readonly Label opacityLabel;
        private readonly Label languageZoomHeading;
        private readonly Label themeHeading;
        private readonly Label closeHeading;
        private readonly FlatButton closeButton;
        private readonly FlatButton saveButton;

        internal event Action<SettingsForm> SettingsSaved;
        internal event Action<SettingsForm> SettingsPreviewed;
        internal bool HasSaved { get; private set; }

        public bool SelectedEnglish { get { return english; } }
        public bool SelectedCloseToTray { get { return closeToTray; } }
        public bool SelectedPerformanceOverlay { get { return performanceOverlay; } }
        public int SelectedOverlayOpacity { get { return overlayOpacity; } }
        public PerformanceOverlayMode SelectedOverlayMode { get { return overlayMode; } }
        public int SelectedZoomPercent { get { return zoomPercent; } }
        internal UiThemeMode SelectedThemeMode { get { return themeMode; } }

        internal static FlatButton CreateButton(int x, int y)
        {
            var button = new FlatButton {
                Bounds = new Rectangle(x, y, 104, 32),
                Text = UiLanguage.T("设置", "Settings"),
                Icon = FlatIcon.Gear,
                Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
                NormalBack = Color.FromArgb(32, 42, 54),
                HoverBack = Color.FromArgb(47, 61, 77),
                PressedBack = Color.FromArgb(25, 34, 44),
                BorderColor = Color.FromArgb(64, 79, 95),
                ForeColor = Color.FromArgb(225, 234, 245),
                AccessibleRole = AccessibleRole.PushButton,
                Cursor = Cursors.Hand,
                TabStop = true
            };
            button.AccessibleName = button.Text;
            return button;
        }

        public SettingsForm(bool currentEnglish, bool currentCloseToTray, int currentZoom,
            bool currentPerformanceOverlay = false)
        {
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

            Text = UiLanguage.T("设置", "Settings");
            ClientSize = new Size(440, 414);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(12, 16, 22);
            ForeColor = Color.FromArgb(235, 239, 244);
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
            }

            var overlayCard = AddCard(12, UiLanguage.T("性能悬浮窗", "Performance overlay"), 140, 5, 230, out overlayCardHeading);

            overlaySwitch = new CapsuleChoice(
                UiLanguage.T("关闭", "Off"), UiLanguage.T("开启", "On"));
            overlaySwitch.Location = new Point(260, 4);
            overlaySwitch.Size = new Size(128, 28);
            overlaySwitch.AccessibleName = UiLanguage.T("性能悬浮窗", "Performance overlay");
            overlaySwitch.SelectedIndexChanged += delegate
            {
                SetOverlayChoice(overlaySwitch.SelectedIndex == 1);
            };
            overlayCard.Controls.Add(overlaySwitch);

            modeLabel = new Label();
            modeLabel.AutoSize = false;
            modeLabel.Location = new Point(16, 42);
            modeLabel.Size = new Size(120, 14);
            modeLabel.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Regular, GraphicsUnit.Point);
            modeLabel.ForeColor = Color.FromArgb(137, 150, 164);
            modeLabel.BackColor = Color.Transparent;
            modeLabel.Text = UiLanguage.T("显示内容", "Show");
            overlayCard.Controls.Add(modeLabel);

            string[] modeLabels = english
                ? new[] { "All", "Speed", "Hardware", "Compact" }
                : new[] { "全部", "仅速度", "仅硬件", "精简" };
            PerformanceOverlayMode[] modes =
            {
                PerformanceOverlayMode.All,
                PerformanceOverlayMode.Speed,
                PerformanceOverlayMode.Hardware,
                PerformanceOverlayMode.Compact
            };
            overlayModeButtons = new FlatButton[modes.Length];
            for (int i = 0; i < modes.Length; i++)
            {
                PerformanceOverlayMode mode = modes[i];
                var button = MakeChoiceButton(modeLabels[i], 16 + i * 94, 58, 86, 7.4F);
                button.Click += delegate { SetOverlayMode(mode); };
                overlayCard.Controls.Add(button);
                overlayModeButtons[i] = button;
            }

            opacityLabel = new Label();
            opacityLabel.AutoSize = false;
            opacityLabel.Location = new Point(16, 92);
            opacityLabel.Size = new Size(80, 16);
            opacityLabel.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Regular, GraphicsUnit.Point);
            opacityLabel.ForeColor = Color.FromArgb(137, 150, 164);
            opacityLabel.BackColor = Color.Transparent;
            opacityLabel.Text = UiLanguage.T("透明度", "Opacity");
            overlayCard.Controls.Add(opacityLabel);

            overlayOpacityValue = new Label();
            overlayOpacityValue.AutoSize = false;
            overlayOpacityValue.Location = new Point(336, 92);
            overlayOpacityValue.Size = new Size(48, 16);
            overlayOpacityValue.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Bold, GraphicsUnit.Point);
            overlayOpacityValue.ForeColor = Color.FromArgb(240, 166, 58);
            overlayOpacityValue.BackColor = Color.Transparent;
            overlayOpacityValue.TextAlign = ContentAlignment.TopRight;
            overlayOpacityValue.Text = overlayOpacity.ToString(CultureInfo.InvariantCulture) + "%";
            overlayCard.Controls.Add(overlayOpacityValue);

            overlayOpacitySlider = new OpacitySlider();
            overlayOpacitySlider.Location = new Point(16, 110);
            overlayOpacitySlider.Size = new Size(372, 22);
            overlayOpacitySlider.Minimum = 40;
            overlayOpacitySlider.Maximum = 100;
            overlayOpacitySlider.Value = overlayOpacity;
            overlayOpacitySlider.ValueChanged += delegate
            {
                int next = overlayOpacitySlider.Value;
                bool changed = next != overlayOpacity;
                overlayOpacity = next;
                overlayOpacityValue.Text = overlayOpacity.ToString(CultureInfo.InvariantCulture) + "%";
                // Live preview while dragging; the value is persisted only on Save.
                if (changed && !syncingControls)
                {
                    PerformanceOverlayForm.Preview(performanceOverlay, overlayOpacity, overlayMode);
                }
            };
            overlayCard.Controls.Add(overlayOpacitySlider);

            var languageZoomCard = AddCard(158, UiLanguage.T(
                "语言与缩放", "Language / UI scale"), 68, 5, 372, out languageZoomHeading);

            languageSwitch = new CapsuleChoice("中文", "English");
            languageSwitch.Location = new Point(16, 30);
            languageSwitch.Size = new Size(140, 28);
            languageSwitch.AccessibleName = UiLanguage.T("界面语言", "Language");
            languageSwitch.SelectedIndexChanged += delegate
            {
                SetLanguageChoice(languageSwitch.SelectedIndex == 1);
            };
            languageZoomCard.Controls.Add(languageSwitch);

            var groupDivider = new Panel();
            groupDivider.Location = new Point(165, 32);
            groupDivider.Size = new Size(1, 24);
            groupDivider.BackColor = Color.FromArgb(40, 51, 63);
            languageZoomCard.Controls.Add(groupDivider);

            int[] steps = UiZoom.Steps;
            zoomButtons = new FlatButton[steps.Length];
            for (int i = 0; i < steps.Length; i++)
            {
                int percent = steps[i];
                var button = MakeChoiceButton(percent.ToString(CultureInfo.InvariantCulture) + "%",
                    176 + i * 53, 30, 50, 7.0F);
                button.Click += delegate { SetZoomChoice(percent); };
                languageZoomCard.Controls.Add(button);
                zoomButtons[i] = button;
            }

            var themeCard = AddCard(232, UiLanguage.T("主题", "Theme"), 52, 16, 108, out themeHeading);

            themeSwitch = new CapsuleChoice(
                UiLanguage.T("跟随系统", "System"),
                UiLanguage.T("浅色", "Light"),
                UiLanguage.T("暗色", "Dark"));
            themeSwitch.Location = new Point(128, 12);
            themeSwitch.Size = new Size(260, 28);
            themeSwitch.AccessibleName = UiLanguage.T("主题", "Theme");
            themeSwitch.SelectedIndexChanged += delegate
            {
                SetThemeChoice(themeSwitch.SelectedIndex == 0 ? UiThemeMode.System
                    : (themeSwitch.SelectedIndex == 1 ? UiThemeMode.Light : UiThemeMode.Dark));
            };
            themeCard.Controls.Add(themeSwitch);

            var closeCard = AddCard(290, UiLanguage.T("关闭窗口时",
                "When closed (×)"), 52, 16, 140, out closeHeading);

            closeSwitch = new CapsuleChoice(
                UiLanguage.T("最小化到托盘", "Minimize to tray"),
                UiLanguage.T("关闭控制台", "Close console"));
            closeSwitch.Location = new Point(164, 12);
            closeSwitch.Size = new Size(224, 28);
            closeSwitch.AccessibleName = UiLanguage.T("关闭主窗口时", "When the main window closes");
            closeSwitch.SelectedIndexChanged += delegate
            {
                SetCloseChoice(closeSwitch.SelectedIndex == 0);
            };
            closeCard.Controls.Add(closeSwitch);

            statusLabel = new Label();
            statusLabel.AutoSize = false;
            statusLabel.Location = new Point(22, 350);
            statusLabel.Size = new Size(396, 16);
            statusLabel.Font = new Font("Microsoft YaHei UI", 7.0F, FontStyle.Regular, GraphicsUnit.Point);
            statusLabel.ForeColor = Color.FromArgb(219, 132, 132);
            statusLabel.BackColor = Color.Transparent;
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            statusLabel.Text = "";
            Controls.Add(statusLabel);

            closeButton = MakeActionButton(UiLanguage.T("关闭", "Close"), 254, 372, 80, 30, false);
            closeButton.Click += delegate { Close(); };
            Controls.Add(closeButton);

            saveButton = MakeActionButton(UiLanguage.T("保存", "Save"), 344, 372, 78, 30, true);
            saveButton.Click += delegate { SaveSettings(); };
            Controls.Add(saveButton);
            AcceptButton = saveButton;
            CancelButton = closeButton;

            SetLanguageChoice(english);
            SetZoomChoice(zoomPercent);
            SetThemeChoice(themeMode);
            SetCloseChoice(closeToTray);
            SetOverlayChoice(performanceOverlay);
            SetOverlayMode(overlayMode);
            syncingControls = false;

            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    Close();
                }
            };
        }

        private CardPanel AddCard(int y, string heading, int height,
            int headingY, int headingWidth, out Label headingLabel)
        {
            var card = new CardPanel();
            card.Location = new Point(18, y);
            card.Size = new Size(404, height);
            card.BackColor = Color.FromArgb(19, 25, 33);
            card.BorderColor = Color.FromArgb(40, 51, 63);
            card.Radius = 12;
            Controls.Add(card);

            headingLabel = new Label();
            headingLabel.AutoSize = false;
            headingLabel.Location = new Point(16, headingY);
            headingLabel.Size = new Size(headingWidth, 18);
            headingLabel.Font = new Font("Microsoft YaHei UI", 9.2F, FontStyle.Bold, GraphicsUnit.Point);
            headingLabel.ForeColor = Color.FromArgb(226, 233, 241);
            headingLabel.BackColor = Color.Transparent;
            headingLabel.Text = heading;
            card.Controls.Add(headingLabel);
            return card;
        }

        private void SetLanguageChoice(bool value)
        {
            bool changed = english != value;
            english = value;
            languageSwitch.SetSelected(value ? 1 : 0, true);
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
            int[] steps = UiZoom.Steps;
            for (int i = 0; i < steps.Length; i++)
            {
                StyleChoiceButton(zoomButtons[i], steps[i] == zoomPercent);
            }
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
            themeSwitch.SetSelected(idx, true);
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
            closeSwitch.SetSelected(value ? 0 : 1, true);
            if (changed && !syncingControls)
            {
                TrayHost.PreviewClosePreference(closeToTray);
            }
        }

        private void SetOverlayChoice(bool value)
        {
            bool changed = performanceOverlay != value;
            performanceOverlay = value;
            overlaySwitch.SetSelected(value ? 1 : 0, true);
            UpdateOverlaySubControls();
            if (changed && !syncingControls)
            {
                PerformanceOverlayForm.Preview(performanceOverlay, overlayOpacity, overlayMode);
            }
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
            var openForms = new System.Collections.Generic.List<Form>();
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

        private bool HasUnsavedChanges()
        {
            return english != originalEnglish ||
                closeToTray != originalCloseToTray ||
                zoomPercent != originalZoomPercent ||
                performanceOverlay != originalPerformanceOverlay ||
                overlayOpacity != originalOverlayOpacity ||
                overlayMode != originalOverlayMode ||
                themeMode != originalThemeMode;
        }

        private void RevertPreview()
        {
            bool previous = syncingControls;
            syncingControls = true;
            try
            {
                UiLanguage.English = originalEnglish;
                SetLanguageChoice(originalEnglish);
                SetZoomChoice(originalZoomPercent);
                SetThemeChoice(originalThemeMode);
                SetCloseChoice(originalCloseToTray);
                SetOverlayChoice(originalPerformanceOverlay);
                SetOverlayMode(originalOverlayMode);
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

        private void UpdateOverlaySubControls()
        {
            bool enabled = performanceOverlay;
            if (overlayModeButtons != null)
            {
                for (int i = 0; i < overlayModeButtons.Length; i++)
                {
                    if (overlayModeButtons[i] != null)
                    {
                        overlayModeButtons[i].Enabled = enabled;
                        overlayModeButtons[i].Cursor = enabled ? Cursors.Hand : Cursors.Default;
                    }
                }
            }
            if (overlayOpacitySlider != null)
            {
                overlayOpacitySlider.Enabled = enabled;
                overlayOpacitySlider.Cursor = enabled ? Cursors.Hand : Cursors.Default;
            }
            if (overlayOpacityValue != null)
            {
                overlayOpacityValue.ForeColor = enabled
                    ? Color.FromArgb(240, 166, 58)
                    : Color.FromArgb(136, 149, 164);
            }
            SetOverlayMode(overlayMode);
        }

        private void SetOverlayMode(PerformanceOverlayMode value)
        {
            bool changed = overlayMode != value;
            overlayMode = value;
            PerformanceOverlayMode[] modes =
            {
                PerformanceOverlayMode.All,
                PerformanceOverlayMode.Speed,
                PerformanceOverlayMode.Hardware,
                PerformanceOverlayMode.Compact
            };
            for (int i = 0; i < modes.Length && i < overlayModeButtons.Length; i++)
            {
                bool selected = modes[i] == value;
                if (!performanceOverlay)
                {
                    overlayModeButtons[i].AnimatePalette(
                        selected ? Color.FromArgb(46, 52, 60) : Color.FromArgb(22, 28, 35),
                        Color.FromArgb(28, 35, 44),
                        Color.FromArgb(22, 28, 35),
                        Color.FromArgb(136, 149, 164),
                        Color.FromArgb(34, 43, 53),
                        120);
                }
                else
                {
                    StyleChoiceButton(overlayModeButtons[i], selected);
                }
            }
            if (changed && !syncingControls)
            {
                PerformanceOverlayForm.Preview(performanceOverlay, overlayOpacity, overlayMode);
            }
        }

        private void UpdateLocalizedTexts()
        {
            Text = UiLanguage.T("设置", "Settings");
            overlayCardHeading.Text = UiLanguage.T("性能悬浮窗", "Performance overlay");
            overlaySwitch.SetLabels(UiLanguage.T("关闭", "Off"), UiLanguage.T("开启", "On"));
            overlaySwitch.AccessibleName = UiLanguage.T("性能悬浮窗", "Performance overlay");
            modeLabel.Text = UiLanguage.T("显示内容", "Show");
            string[] modeLabels = UiLanguage.English
                ? new[] { "All", "Speed", "Hardware", "Compact" }
                : new[] { "全部", "仅速度", "仅硬件", "精简" };
            for (int i = 0; i < modeLabels.Length && i < overlayModeButtons.Length; i++)
            {
                overlayModeButtons[i].Text = modeLabels[i];
            }
            opacityLabel.Text = UiLanguage.T("透明度", "Opacity");
            languageZoomHeading.Text = UiLanguage.T(
                "语言与缩放", "Language / UI scale");
            themeHeading.Text = UiLanguage.T("主题", "Theme");
            themeSwitch.SetLabels(
                UiLanguage.T("跟随系统", "System"),
                UiLanguage.T("浅色", "Light"),
                UiLanguage.T("暗色", "Dark"));
            themeSwitch.AccessibleName = UiLanguage.T("主题", "Theme");
            closeHeading.Text = UiLanguage.T("关闭窗口时", "When closed (×)");
            closeSwitch.SetLabels(
                UiLanguage.T("最小化到托盘", "Minimize to tray"),
                UiLanguage.T("关闭控制台", "Close console"));
            closeSwitch.AccessibleName = UiLanguage.T("关闭主窗口时", "When the main window closes");
            closeButton.Text = UiLanguage.T("关闭", "Close");
            saveButton.Text = UiLanguage.T("保存", "Save");
        }

        private bool SaveSettings()
        {
            if (!UiZoom.Save(zoomPercent))
            {
                statusLabel.ForeColor = Color.FromArgb(219, 132, 132);
                statusLabel.Text = UiLanguage.T(
                    "无法保存缩放比例，请检查配置目录是否可写。",
                    "Could not save the zoom level. Check that the config folder is writable.");
                return false;
            }
            bool saveClosePreference = TrayHost.ClosePreferenceKnown ||
                closeToTray != originalCloseToTray;
            if (saveClosePreference && !TrayHost.SetClosePreference(closeToTray))
            {
                statusLabel.ForeColor = Color.FromArgb(219, 132, 132);
                statusLabel.Text = UiLanguage.T(
                    "无法保存设置，请检查配置目录是否可写。",
                    "Could not save settings. Check that the config folder is writable.");
                return false;
            }
            if (!PerformanceOverlayPreference.Save(
                performanceOverlay, overlayOpacity, overlayMode))
            {
                statusLabel.ForeColor = Color.FromArgb(219, 132, 132);
                statusLabel.Text = UiLanguage.T(
                    "无法保存性能悬浮窗设置，请检查配置目录是否可写。",
                    "Could not save the performance overlay setting. Check the config folder.");
                return false;
            }
            if (!UiTheme.Save(themeMode))
            {
                statusLabel.ForeColor = Color.FromArgb(219, 132, 132);
                statusLabel.Text = UiLanguage.T(
                    "无法保存主题设置，请检查配置目录是否可写。",
                    "Could not save the theme setting. Check that the config folder is writable.");
                return false;
            }
            UiLanguage.English = english;
            UiLanguage.Save(LauncherStorage.PrefsWritePath);
            HasSaved = true;
            originalEnglish = english;
            originalCloseToTray = closeToTray;
            originalZoomPercent = zoomPercent;
            originalPerformanceOverlay = performanceOverlay;
            originalOverlayOpacity = overlayOpacity;
            originalOverlayMode = overlayMode;
            originalThemeMode = themeMode;
            PerformanceOverlayForm.ClearPreview();
            UpdateLocalizedTexts();
            statusLabel.ForeColor = Color.FromArgb(126, 204, 150);
            statusLabel.Text = UiLanguage.T("设置已保存", "Settings saved");

            // ApplyToAllOpenForms below also refreshes the overlay. Do not
            // enqueue a second preference read after the dialog has painted.
            if (SettingsSaved != null)
            {
                SettingsSaved(this);
            }
            ApplyLanguageToControlForms();
            UiTheme.ApplyToAllOpenForms();
            ScaledForm.RefreshAllOpenForms();
            return true;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason != CloseReason.WindowsShutDown && HasUnsavedChanges())
            {
                DialogResult choice = SettingsUnsavedPrompt.Show(this);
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
            base.OnFormClosed(e);
            if (HasUnsavedChanges())
            {
                RevertPreview();
            }
            PerformanceOverlayForm.ClearPreview();
            PerformanceOverlayForm.ApplyPreference();
        }

        private static FlatButton MakeChoiceButton(string text, int x, int y, int width,
            float fontSize)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(width, 28);
            button.Font = new Font("Microsoft YaHei UI", fontSize,
                FontStyle.Bold, GraphicsUnit.Point);
            button.BackColor = Color.Transparent;
            button.Cursor = Cursors.Hand;
            return button;
        }

        private static FlatButton MakeActionButton(string text, int x, int y, int w, int h,
            bool accent)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(w, h);
            button.Font = new Font("Microsoft YaHei UI", 9F,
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

        private static void StyleChoiceButton(FlatButton button, bool selected)
        {
            button.AnimatePalette(
                selected ? Color.FromArgb(240, 166, 58) : Color.FromArgb(29, 37, 46),
                selected ? Color.FromArgb(247, 183, 89) : Color.FromArgb(42, 53, 65),
                selected ? Color.FromArgb(219, 148, 46) : Color.FromArgb(23, 30, 38),
                selected ? Color.FromArgb(27, 20, 9) : Color.FromArgb(190, 200, 211),
                selected ? Color.Transparent : Color.FromArgb(44, 55, 68),
                160);
        }
    }

    internal enum CloseWindowChoice
    {
        Cancel,
        Tray,
        Exit
    }
}
