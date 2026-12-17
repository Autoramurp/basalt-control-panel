using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BasaltLauncher
{
    internal enum UiThemeMode
    {
        System,
        Light,
        Dark
    }

    /// <summary>
    /// Centralized Light / Dark / Follow-System theme palette and live
    /// synchronization across all windows, custom controls, DWM title bars,
    /// tray menu, and the floating performance overlay.
    /// </summary>
    internal static class UiTheme
    {
        private const string PrefsKey = "ui_theme";

        private sealed class DarkPalette
        {
            internal Color FormBack;
            internal Color Fore;
            internal Color Back;
            internal Color LinkColor;
            internal Color ActiveLinkColor;
            internal Color VisitedLinkColor;
            internal Color DisabledLinkColor;
            internal bool Tracked;
        }

        private static readonly ConditionalWeakTable<Control, DarkPalette> OriginalColors =
            new ConditionalWeakTable<Control, DarkPalette>();

        private static UiThemeMode mode = UiThemeMode.Dark;
        private static bool systemIsLight;
        private static bool watcherStarted;
        private static bool applyingTree;

        internal static UiThemeMode Mode { get { return mode; } }

        internal static bool IsLight
        {
            get { return mode == UiThemeMode.Light || (mode == UiThemeMode.System && systemIsLight); }
        }

        static UiTheme()
        {
            systemIsLight = ReadSystemLight();
        }

        internal static void Load()
        {
            systemIsLight = ReadSystemLight();
            mode = UiThemeMode.Dark;
            try
            {
                string raw = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, PrefsKey).Trim();
                if (string.Equals(raw, "system", StringComparison.OrdinalIgnoreCase))
                {
                    mode = UiThemeMode.System;
                }
                else if (string.Equals(raw, "light", StringComparison.OrdinalIgnoreCase))
                {
                    mode = UiThemeMode.Light;
                }
                else if (string.Equals(raw, "dark", StringComparison.OrdinalIgnoreCase))
                {
                    mode = UiThemeMode.Dark;
                }
            }
            catch
            {
                mode = UiThemeMode.Dark;
            }
        }

        internal static void Preview(UiThemeMode nextMode)
        {
            mode = nextMode;
            systemIsLight = ReadSystemLight();
        }

        internal static bool Save(UiThemeMode nextMode)
        {
            mode = nextMode;
            systemIsLight = ReadSystemLight();
            string serialized = nextMode == UiThemeMode.System ? "system"
                : nextMode == UiThemeMode.Light ? "light"
                : "dark";
            try
            {
                return LauncherStorage.UpdateValues(LauncherStorage.PrefsWritePath, new[]
                {
                    new KeyValuePair<string, string>(PrefsKey, serialized)
                });
            }
            catch
            {
                return false;
            }
        }

        internal static void StartSystemWatcher()
        {
            if (watcherStarted) return;
            watcherStarted = true;
            try
            {
                SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
            }
            catch
            {
            }
        }

        internal static bool RefreshSystemTheme()
        {
            bool next = ReadSystemLight();
            if (next == systemIsLight)
            {
                return false;
            }
            systemIsLight = next;
            return true;
        }

        private static void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (mode != UiThemeMode.System) return;
            if (!RefreshSystemTheme()) return;

            Form target = null;
            foreach (Form open in OpenFormsSnapshot())
            {
                if (open != null && !open.IsDisposed && open.IsHandleCreated)
                {
                    target = open;
                    break;
                }
            }
            if (target == null) return;
            try
            {
                target.BeginInvoke(new Action(ApplyToAllOpenForms));
            }
            catch
            {
            }
        }

        internal static bool ReadSystemLight()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object value = key.GetValue("AppsUseLightTheme");
                        if (value != null)
                        {
                            return Convert.ToInt32(value) == 1;
                        }
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        internal static Color WindowBack
        {
            get { return IsLight ? Color.FromArgb(225, 230, 235) : Color.FromArgb(12, 16, 22); }
        }

        /// <summary>Shared semantic tokens for custom-painted controls.</summary>
        internal static Color Accent
        {
            get { return IsLight ? Color.FromArgb(196, 118, 20) : Color.FromArgb(240, 166, 58); }
        }

        internal static Color FocusRing
        {
            get { return IsLight ? Color.FromArgb(172, 96, 8) : Color.FromArgb(255, 196, 106); }
        }

        internal static Color TextMuted
        {
            get { return IsLight ? Color.FromArgb(76, 92, 112) : Color.FromArgb(164, 177, 193); }
        }

        internal static Color TextFaint
        {
            get { return IsLight ? Color.FromArgb(94, 110, 128) : Color.FromArgb(136, 149, 164); }
        }

        internal static Color CardBorderDefault
        {
            get { return IsLight ? Color.FromArgb(206, 215, 226) : Color.FromArgb(46, 57, 71); }
        }

        internal static Color CardTopBack
        {
            get { return IsLight ? Color.FromArgb(241, 244, 246) : Color.FromArgb(27, 34, 44); }
        }

        internal static Color CardBottomBack
        {
            get { return IsLight ? Color.FromArgb(232, 237, 241) : Color.FromArgb(23, 29, 38); }
        }

        internal static void PaintNoticeBackground(Graphics g, Rectangle bounds,
            MessageBoxIcon kind = MessageBoxIcon.Error)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            bool error = kind == MessageBoxIcon.Error;
            Color tint = kind == MessageBoxIcon.Information
                ? (IsLight ? Color.FromArgb(234, 239, 244) : Color.FromArgb(26, 39, 54))
                : error ? (IsLight ? Color.FromArgb(235, 230, 232) : Color.FromArgb(39, 30, 30))
                : (IsLight ? Color.FromArgb(238, 240, 242) : Color.FromArgb(33, 30, 27));
            using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(
                bounds, tint, WindowBack, error ? 148f : 46f))
            {
                brush.InterpolationColors = new System.Drawing.Drawing2D.ColorBlend {
                    Positions = new[] { 0f, 0.54f, 1f },
                    Colors = new[] { tint, WindowBack, WindowBack }
                };
                g.FillRectangle(brush, bounds);
            }
        }

        internal static Brush CardBrush(CardPanel card, Rectangle bounds)
        {
            // Siblings sample the same light in parent coordinates. This keeps
            // a stacked group from repeating a bright corner on every row.
            Control parent = card.Parent;
            bool dashboard = parent is ControlForm;
            bool fromRight = parent is SettingsForm || parent is SetupWizardForm;
            if (!dashboard && parent != null && parent.ClientSize.Width > 0 && parent.ClientSize.Height > 0)
            {
                bounds = Rectangle.Union(bounds, new Rectangle(-card.Left, -card.Top,
                    parent.ClientSize.Width, parent.ClientSize.Height));
            }
            float angle = dashboard ? 62f : fromRight ? 127f : 37f;
            var brush = new System.Drawing.Drawing2D.LinearGradientBrush(bounds, CardTopBack, CardBottomBack, angle);
            Color reflected = IsLight ? Color.FromArgb(236, 239, 242) : Color.FromArgb(37, 36, 36);
            Color slate = IsLight ? Color.FromArgb(232, 237, 242) : Color.FromArgb(19, 27, 38);
            brush.InterpolationColors = new System.Drawing.Drawing2D.ColorBlend {
                Positions = new[] { 0f, dashboard ? 0.32f : 0.39f, 0.78f, 1f },
                Colors = new[] { reflected, CardTopBack, slate, CardBottomBack }
            };
            return brush;
        }

        internal static void PaintMenu(Graphics g, Rectangle bounds, int radius)
        {
            using (var path = CardPanel.RoundRect(bounds, radius))
            using (var fill = new System.Drawing.Drawing2D.LinearGradientBrush(
                bounds, CardTopBack, CardBottomBack, 90f))
            using (var edge = new Pen(CardBorderDefault))
            {
                g.FillPath(fill, path);
                g.DrawPath(edge, path);
            }
        }

        internal static void PaintMenuSelection(Graphics g, Rectangle row, int radius, bool active)
        {
            Color fill = IsLight
                ? (active ? Color.FromArgb(216, 225, 235) : Color.FromArgb(228, 233, 239))
                : (active ? Color.FromArgb(59, 51, 41) : Color.FromArgb(39, 48, 60));
            using (var path = CardPanel.RoundRect(row, radius))
            using (var brush = new SolidBrush(fill))
                g.FillPath(brush, path);
        }

        internal static Color TitleBarText
        {
            get { return IsLight ? Color.FromArgb(24, 32, 42) : Color.FromArgb(235, 239, 244); }
        }

        internal static Color TitleBarBorder
        {
            get { return IsLight ? Color.FromArgb(208, 216, 226) : Color.FromArgb(32, 40, 50); }
        }

        /// <summary>
        /// Maps a dark-mode surface or fill color to Light mode while keeping
        /// Dark mode and bright accent fills unchanged. Idempotent in Light mode.
        /// </summary>
        internal static Color Surface(Color darkColor)
        {
            if (!IsLight || darkColor.IsEmpty || darkColor.A == 0 ||
                darkColor == Color.Transparent)
            {
                return darkColor;
            }

            int r = darkColor.R;
            int g = darkColor.G;
            int b = darkColor.B;
            int min = Math.Min(r, Math.Min(g, b));
            int max = Math.Max(r, Math.Max(g, b));

            // Preserve already-light colors and vivid orange/green/amber accents.
            if (min >= 200 || (r >= 200 && g >= 130 && b <= 110))
            {
                return darkColor;
            }

            // Warm amber tint surfaces (e.g. (92,68,35), (42,36,26), (52,40,22)).
            if (r > b + 20 && g > b + 10 && max <= 130)
            {
                return Color.FromArgb(darkColor.A, 254, 241, 218);
            }
            // Cool green tint surfaces (e.g. (42,92,74), (20,45,38)).
            if (g > r + 15 && g >= b && max <= 120)
            {
                return Color.FromArgb(darkColor.A, 226, 246, 236);
            }
            // Reddish tint surfaces (e.g. (92,58,46), (56,30,30)).
            if (r > g + 18 && r > b + 18 && max <= 130)
            {
                return Color.FromArgb(darkColor.A, 252, 232, 232);
            }

            int lum = (r * 299 + g * 587 + b * 114) / 1000;
            if (lum <= 16)
            {
                return Color.FromArgb(darkColor.A, WindowBack);
            }
            if (lum <= 24)
            {
                return Color.FromArgb(darkColor.A, CardTopBack);
            }
            if (lum <= 35)
            {
                return Color.FromArgb(darkColor.A, 233, 238, 244);
            }
            if (lum <= 58)
            {
                return Color.FromArgb(darkColor.A, 220, 227, 236);
            }
            if (lum <= 90)
            {
                return Color.FromArgb(darkColor.A, 206, 215, 226);
            }
            return darkColor;
        }

        /// <summary>
        /// Maps dark-mode borders and dividers to clean light-mode strokes.
        /// Idempotent in Light mode.
        /// </summary>
        internal static Color Border(Color darkColor)
        {
            if (!IsLight || darkColor.IsEmpty || darkColor.A == 0 ||
                darkColor == Color.Transparent)
            {
                return darkColor;
            }

            int r = darkColor.R;
            int g = darkColor.G;
            int b = darkColor.B;
            int min = Math.Min(r, Math.Min(g, b));
            int max = Math.Max(r, Math.Max(g, b));

            // Keep already-light borders and bright orange focus borders.
            if (min >= 150 || (r >= 200 && g >= 130 && b <= 110))
            {
                return darkColor;
            }

            if (r > b + 20 && g > b + 10)
            {
                return Color.FromArgb(darkColor.A, 224, 179, 112);
            }
            if (g > r + 15 && g >= b)
            {
                return Color.FromArgb(darkColor.A, 116, 198, 157);
            }
            if (r > g + 18 && r > b + 18)
            {
                return Color.FromArgb(darkColor.A, 220, 148, 130);
            }
            if (max <= 44)
            {
                return Color.FromArgb(darkColor.A, 212, 220, 230);
            }
            if (max <= 68)
            {
                return Color.FromArgb(darkColor.A, 194, 204, 216);
            }
            if (max <= 115)
            {
                return Color.FromArgb(darkColor.A, 170, 182, 198);
            }
            return darkColor;
        }

        /// <summary>
        /// Maps dark-mode light typography & semantic status colors to legible
        /// light-mode ink while preserving dark text on accent buttons.
        /// Idempotent in Light mode.
        /// </summary>
        internal static Color Ink(Color darkColor)
        {
            if (!IsLight || darkColor.IsEmpty || darkColor.A == 0 ||
                darkColor == Color.Transparent)
            {
                return darkColor;
            }

            int r = darkColor.R;
            int g = darkColor.G;
            int b = darkColor.B;
            int min = Math.Min(r, Math.Min(g, b));
            int max = Math.Max(r, Math.Max(g, b));

            // Dark ink used on accent pills (e.g. (27,20,9)) stays untouched.
            if (max <= 90)
            {
                return darkColor;
            }

            // Semantic status tints.
            if (r >= 195 && g >= 140 && b <= 135)
            {
                return Color.FromArgb(darkColor.A, 154, 84, 6);
            }
            if (g >= 175 && g > r + 25)
            {
                return Color.FromArgb(darkColor.A, 16, 116, 54);
            }
            if (r >= 195 && r > g + 35 && r > b + 35 && g >= 95)
            {
                return Color.FromArgb(darkColor.A, 185, 38, 38);
            }
            if (r >= 195 && g >= 115 && g < 175 && b >= 95)
            {
                return Color.FromArgb(darkColor.A, 166, 72, 6);
            }
            if (b >= 195 && b > r + 35)
            {
                return Color.FromArgb(darkColor.A, 24, 96, 196);
            }

            int lum = (r * 299 + g * 587 + b * 114) / 1000;
            if (min >= 205 || lum >= 220)
            {
                return Color.FromArgb(darkColor.A, 24, 32, 42);
            }
            if (lum >= 165)
            {
                return Color.FromArgb(darkColor.A, 48, 60, 76);
            }
            if (lum >= 92)
            {
                return Color.FromArgb(darkColor.A, 76, 92, 112);
            }
            return darkColor;
        }

        internal static void ApplyToForm(Form form)
        {
            if (form == null || form.IsDisposed) return;

            // Snapshot overlays and palette tweens hold colours/bitmaps from
            // the previous theme. Finish them before recolouring so no old
            // frame can briefly stay on top of the new theme (ghosting).
            UiPageTransition.Finish(form);
            var scaled = form as ScaledForm;
            if (scaled != null && scaled.IsHandleCreated)
            {
                scaled.FinishZoomForTheme();
                scaled.ApplyWindowTheme();
            }

            bool previous = applyingTree;
            applyingTree = true;
            UiPaint.Suspend(form);
            try
            {
                ApplyControlRecursive(form, true);
                form.Invalidate(true);
            }
            finally
            {
                applyingTree = previous;
                UiPaint.Resume(form);
            }
        }

        internal static void ApplyToAllOpenForms()
        {
            foreach (Form form in OpenFormsSnapshot())
            {
                if (form == null || form.IsDisposed || form is PerformanceOverlayForm)
                {
                    continue;
                }
                ApplyToForm(form);
            }
            TrayHost.ApplyTheme();
            PerformanceOverlayForm.ApplyPreference();
        }

        private static List<Form> OpenFormsSnapshot()
        {
            var list = new List<Form>();
            try
            {
                foreach (Form f in Application.OpenForms)
                {
                    list.Add(f);
                }
            }
            catch
            {
            }
            return list;
        }

        private static void ApplyControlRecursive(Control control, bool isRootForm)
        {
            if (control == null || control.IsDisposed) return;

            if (control is FlatButton)
            {
                ((FlatButton)control).FinishPalette();
                control.Invalidate();
            }
            else if (control is CardPanel)
            {
                control.Invalidate();
            }
            else
            {
                DarkPalette original = EnsureTracked(control);
                ApplySingleControl(control, original, isRootForm);
            }

            foreach (Control child in control.Controls)
            {
                ApplyControlRecursive(child, false);
            }
        }

        private static DarkPalette EnsureTracked(Control control)
        {
            DarkPalette palette;
            if (OriginalColors.TryGetValue(control, out palette))
            {
                return palette;
            }

            palette = new DarkPalette
            {
                FormBack = control.BackColor,
                Back = control.BackColor,
                Fore = control.ForeColor,
                Tracked = true
            };
            var link = control as LinkLabel;
            if (link != null)
            {
                palette.LinkColor = link.LinkColor;
                palette.ActiveLinkColor = link.ActiveLinkColor;
                palette.VisitedLinkColor = link.VisitedLinkColor;
                palette.DisabledLinkColor = link.DisabledLinkColor;
            }
            OriginalColors.Add(control, palette);

            control.ForeColorChanged += delegate
            {
                if (applyingTree || control.IsDisposed) return;
                DarkPalette stored;
                if (!OriginalColors.TryGetValue(control, out stored)) return;
                stored.Fore = control.ForeColor;
                if (IsLight)
                {
                    Color mapped = Ink(stored.Fore);
                    if (mapped != control.ForeColor)
                    {
                        bool prev = applyingTree;
                        applyingTree = true;
                        try { control.ForeColor = mapped; }
                        finally { applyingTree = prev; }
                    }
                }
            };

            control.BackColorChanged += delegate
            {
                if (applyingTree || control.IsDisposed) return;
                DarkPalette stored;
                if (!OriginalColors.TryGetValue(control, out stored)) return;
                stored.Back = control.BackColor;
                if (IsLight && control.BackColor != Color.Transparent)
                {
                    Color mapped = Surface(stored.Back);
                    if (mapped != control.BackColor)
                    {
                        bool prev = applyingTree;
                        applyingTree = true;
                        try { control.BackColor = mapped; }
                        finally { applyingTree = prev; }
                    }
                }
            };

            return palette;
        }

        private static void ApplySingleControl(Control control, DarkPalette original, bool isRootForm)
        {
            // FlatButton and CardPanel route their colors dynamically inside OnPaint,
            // so we only update normal stock controls & TextBox/RichTextBox/Button/DataGridView here.
            if (control is FlatButton)
            {
                control.Invalidate();
                return;
            }

            var grid = control as DataGridView;
            if (grid != null)
            {
                ApplyGridTheme(grid);
                return;
            }

            var link = control as LinkLabel;
            if (link != null)
            {
                link.ForeColor = IsLight ? Ink(original.Fore) : original.Fore;
                link.LinkColor = IsLight ? Ink(original.LinkColor) : original.LinkColor;
                link.ActiveLinkColor = IsLight ? Ink(original.ActiveLinkColor) : original.ActiveLinkColor;
                link.VisitedLinkColor = IsLight ? Ink(original.VisitedLinkColor) : original.VisitedLinkColor;
                link.DisabledLinkColor = IsLight ? Ink(original.DisabledLinkColor) : original.DisabledLinkColor;
                if (original.Back != Color.Transparent)
                {
                    link.BackColor = IsLight ? Surface(original.Back) : original.Back;
                }
                return;
            }

            var btn = control as Button;
            if (btn != null)
            {
                btn.BackColor = IsLight ? Surface(original.Back) : original.Back;
                btn.ForeColor = IsLight ? Ink(original.Fore) : original.Fore;
                if (btn.FlatStyle == FlatStyle.Flat)
                {
                    btn.FlatAppearance.BorderColor = IsLight
                        ? Color.FromArgb(194, 204, 216)
                        : Color.FromArgb(44, 55, 68);
                    btn.FlatAppearance.MouseOverBackColor = IsLight
                        ? Color.FromArgb(220, 227, 236)
                        : Color.FromArgb(40, 49, 61);
                    btn.FlatAppearance.MouseDownBackColor = IsLight
                        ? Color.FromArgb(206, 215, 226)
                        : Color.FromArgb(22, 28, 36);
                }
                return;
            }

            if (isRootForm)
            {
                control.BackColor = IsLight ? Surface(original.FormBack) : original.FormBack;
                control.ForeColor = IsLight ? Ink(original.Fore) : original.Fore;
                return;
            }

            if (original.Back != Color.Transparent)
            {
                control.BackColor = (control is Panel && IsDivider(control))
                    ? (IsLight ? Border(original.Back) : original.Back)
                    : (IsLight ? Surface(original.Back) : original.Back);
            }
            control.ForeColor = IsLight ? Ink(original.Fore) : original.Fore;
        }

        private static bool IsDivider(Control control)
        {
            return (control.Height <= 2 && control.Width > 20) ||
                   (control.Width <= 2 && control.Height > 12);
        }

        private static void ApplyGridTheme(DataGridView grid)
        {
            grid.BackgroundColor = IsLight ? CardTopBack : Color.FromArgb(15, 21, 29);
            grid.GridColor = IsLight ? Color.FromArgb(226, 232, 240) : Color.FromArgb(30, 40, 52);
            grid.DefaultCellStyle.BackColor = IsLight ? CardTopBack : Color.FromArgb(17, 23, 31);
            grid.DefaultCellStyle.ForeColor = IsLight ? Color.FromArgb(24, 32, 42) : Color.FromArgb(226, 233, 241);
            grid.DefaultCellStyle.SelectionBackColor = IsLight ? Color.FromArgb(232, 240, 250) : Color.FromArgb(34, 46, 61);
            grid.DefaultCellStyle.SelectionForeColor = IsLight ? Color.FromArgb(18, 25, 34) : Color.FromArgb(245, 248, 251);
            grid.AlternatingRowsDefaultCellStyle.BackColor = IsLight ? Color.FromArgb(235, 239, 243) : Color.FromArgb(20, 27, 36);
            grid.ColumnHeadersDefaultCellStyle.BackColor = IsLight ? Color.FromArgb(226, 232, 238) : Color.FromArgb(21, 29, 39);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = IsLight ? Color.FromArgb(64, 78, 96) : Color.FromArgb(148, 161, 175);
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = grid.ColumnHeadersDefaultCellStyle.BackColor;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = grid.ColumnHeadersDefaultCellStyle.ForeColor;
            grid.Invalidate();
        }
    }
}
