using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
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

        internal static void ApplyCommitted(UiThemeMode nextMode)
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
            get { return DashboardPalette.WorkspaceBack; }
        }

        /// <summary>Shared semantic tokens for custom-painted controls.</summary>
        internal static Color Accent
        {
            get { return DashboardPalette.Accent; }
        }

        internal static Color FocusRing
        {
            get { return DashboardPalette.Accent; }
        }

        internal static Color TextMuted
        {
            get { return DashboardPalette.Muted; }
        }

        internal static Color TextFaint
        {
            get { return DashboardPalette.Muted; }
        }

        internal static Color CardBorderDefault
        {
            get { return DashboardPalette.Line; }
        }

        internal static Color CardTopBack
        {
            get { return DashboardPalette.CardBack; }
        }

        internal static Color CardBottomBack
        {
            get { return DashboardPalette.CardBack; }
        }

        internal static void PaintNoticeBackground(Graphics g, Rectangle bounds,
            MessageBoxIcon kind = MessageBoxIcon.Error)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            using (var bg = new SolidBrush(DashboardPalette.WorkspaceBack))
            {
                g.FillRectangle(bg, bounds);
            }
            if (kind == MessageBoxIcon.Error)
            {
                Color tint = Color.FromArgb(IsLight ? 9 : 13, DashboardPalette.Red);
                using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(
                    bounds, tint, Color.FromArgb(0, DashboardPalette.Red), 145f))
                {
                    g.FillRectangle(brush, bounds);
                }
            }
            else if (B3Backdrop.ShouldPaintDarkGlow)
            {
                B3Backdrop.PaintDialogGlow(g, bounds, 1f);
            }
        }

        internal static Brush CardBrush(CardPanel card, Rectangle bounds)
        {
            return new SolidBrush(DashboardPalette.CardBack);
        }

        internal static void PaintMenu(Graphics g, Rectangle bounds, int radius)
        {
            using (var path = CardPanel.RoundRect(bounds, radius))
            using (var fill = new SolidBrush(DashboardPalette.CardBack))
            using (var edge = new Pen(DashboardPalette.Line))
            {
                g.FillPath(fill, path);
                g.DrawPath(edge, path);
            }
        }

        internal static void PaintMenuSelection(Graphics g, Rectangle row, int radius, bool active)
        {
            Color fill = active
                ? DashboardPalette.SelectionBack
                : DashboardPalette.AlternateRow;
            using (var path = CardPanel.RoundRect(row, radius))
            using (var brush = new SolidBrush(fill))
                g.FillPath(brush, path);
        }

        internal static Color TitleBarText
        {
            get { return DashboardPalette.Ink; }
        }

        internal static Color TitleBarBorder
        {
            get { return DashboardPalette.Line; }
        }

        /// <summary>
        /// Maps legacy dark-mode surface or fill colors onto unified B3-II
        /// DashboardPalette tokens in both Light and Dark modes.
        /// </summary>
        internal static Color Surface(Color darkColor)
        {
            if (darkColor.IsEmpty || darkColor.A == 0 || darkColor == Color.Transparent)
            {
                return darkColor;
            }

            int r = darkColor.R;
            int g = darkColor.G;
            int b = darkColor.B;
            int min = Math.Min(r, Math.Min(g, b));
            int max = Math.Max(r, Math.Max(g, b));

            // Colors that already are B3-III tokens are final in either theme.
            if (DashboardPalette.IsPaletteToken(darkColor))
            {
                return darkColor;
            }
            Color remappedSurface;
            if (DashboardPalette.TryRemapOppositeThemeToken(darkColor, out remappedSurface))
            {
                return remappedSurface;
            }
            // Keep crisp white / already-light surfaces in Light mode.
            if (IsLight && min >= 235)
            {
                return darkColor;
            }
            // Legacy amber primary fills map to the B3 primary action fill.
            if (r >= 200 && g >= 130 && b <= 110)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.PrimaryFill);
            }

            // Warm amber tint surfaces map to neutral B3 SelectionBack.
            if (r > b + 20 && g > b + 10 && max <= 130)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.SelectionBack);
            }
            // Cool green tint surfaces.
            if (g > r + 15 && g >= b && max <= 120)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.SuccessTint);
            }
            // Reddish tint surfaces.
            if (r > g + 18 && r > b + 18 && max <= 130)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.DangerTint);
            }

            int lum = (r * 299 + g * 587 + b * 114) / 1000;
            if (!IsLight)
            {
                // Legacy selection fills keep their selected-row meaning.
                if (r == 36 && g == 54 && b == 85) return Color.FromArgb(darkColor.A, DashboardPalette.SelectionBack);
                // Legacy dark surfaces map onto B3-III graphite roles by luminance.
                if (lum <= 25) return Color.FromArgb(darkColor.A, DashboardPalette.WorkspaceBack);
                if (lum <= 30) return Color.FromArgb(darkColor.A, DashboardPalette.SidebarBack);
                if (lum <= 40) return Color.FromArgb(darkColor.A, DashboardPalette.CardBack);
                if (lum <= 50) return Color.FromArgb(darkColor.A, DashboardPalette.ButtonBack);
                if (lum <= 82) return Color.FromArgb(darkColor.A, DashboardPalette.Track);
                return darkColor;
            }

            if (min >= 200)
            {
                return darkColor;
            }
            if (lum <= 18) return Color.FromArgb(darkColor.A, DashboardPalette.WorkspaceBack);
            if (lum <= 30) return Color.FromArgb(darkColor.A, DashboardPalette.CardBack);
            if (lum <= 45) return Color.FromArgb(darkColor.A, DashboardPalette.ButtonBack);
            if (lum <= 68) return Color.FromArgb(darkColor.A, DashboardPalette.Track);
            if (lum <= 90) return Color.FromArgb(darkColor.A, DashboardPalette.Line);
            return darkColor;
        }

        /// <summary>
        /// Maps legacy dark-mode borders and dividers onto B3-II strokes.
        /// </summary>
        internal static Color Border(Color darkColor)
        {
            if (darkColor.IsEmpty || darkColor.A == 0 || darkColor == Color.Transparent)
            {
                return darkColor;
            }

            int r = darkColor.R;
            int g = darkColor.G;
            int b = darkColor.B;
            int min = Math.Min(r, Math.Min(g, b));
            int max = Math.Max(r, Math.Max(g, b));

            if (DashboardPalette.IsPaletteToken(darkColor))
            {
                return darkColor;
            }
            Color remappedBorder;
            if (DashboardPalette.TryRemapOppositeThemeToken(darkColor, out remappedBorder))
            {
                return remappedBorder;
            }
            // Bright amber focus borders map to B3 Accent.
            if (r >= 200 && g >= 130 && b <= 110)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.Accent);
            }
            if (IsLight && min >= 195)
            {
                return darkColor;
            }

            if (r > b + 20 && g > b + 10)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.WarningBorder);
            }
            if (g > r + 15 && g >= b)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.SuccessBorder);
            }
            if (r > g + 18 && r > b + 18)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.DangerBorder);
            }
            if (!IsLight)
            {
                if (max <= 76) return Color.FromArgb(darkColor.A, DashboardPalette.Line);
                if (max <= 112) return Color.FromArgb(darkColor.A, DashboardPalette.Stroke);
                return darkColor;
            }
            if (max <= 52) return Color.FromArgb(darkColor.A, DashboardPalette.Line);
            if (max <= 115) return Color.FromArgb(darkColor.A, DashboardPalette.Stroke);
            return darkColor;
        }

        /// <summary>
        /// Maps legacy dark-mode typography & semantic status colors onto
        /// crisp B3-II Light and Dark inks.
        /// </summary>
        internal static Color Ink(Color darkColor)
        {
            if (darkColor.IsEmpty || darkColor.A == 0 || darkColor == Color.Transparent)
            {
                return darkColor;
            }

            int r = darkColor.R;
            int g = darkColor.G;
            int b = darkColor.B;
            int min = Math.Min(r, Math.Min(g, b));
            int max = Math.Max(r, Math.Max(g, b));

            if (DashboardPalette.IsPaletteToken(darkColor))
            {
                return darkColor;
            }
            Color remappedInk;
            if (DashboardPalette.TryRemapOppositeThemeToken(darkColor, out remappedInk))
            {
                return remappedInk;
            }

            // Dark text used on bright accent buttons maps to OnAccent.
            if (max <= 90)
            {
                if (!IsLight && r == 8 && g == 31 && b == 65) return Color.FromArgb(darkColor.A, DashboardPalette.OnAccent);
                if (r <= 40 && g <= 35 && b <= 20) return Color.FromArgb(darkColor.A, DashboardPalette.OnAccent);
                return darkColor;
            }

            // Semantic status tints.
            if (r >= 195 && g >= 140 && b <= 135)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.Warning);
            }
            if (g >= 175 && g > r + 25)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.Green);
            }
            if (r >= 195 && r > g + 35 && r > b + 35 && g >= 95)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.Red);
            }
            if (r >= 195 && g >= 115 && g < 175 && b >= 95)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.Warning);
            }
            if (b >= 195 && b > r + 35)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.Accent);
            }

            int lum = (r * 299 + g * 587 + b * 114) / 1000;
            if (!IsLight)
            {
                if (lum >= 220) return Color.FromArgb(darkColor.A, DashboardPalette.Ink);
                if (lum >= 188) return Color.FromArgb(darkColor.A, DashboardPalette.Text);
                if (lum >= 80) return Color.FromArgb(darkColor.A, DashboardPalette.Muted);
                return darkColor;
            }

            if (min >= 205 || lum >= 220)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.Ink);
            }
            if (lum >= 165)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.Text);
            }
            if (lum >= 92)
            {
                return Color.FromArgb(darkColor.A, DashboardPalette.Muted);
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

            var b3 = form as IB3ThemedForm;
            if (b3 != null)
            {
                bool prev = applyingTree;
                applyingTree = true;
                UiPaint.Suspend(form);
                try
                {
                    b3.ApplyB3Theme();
                    form.Invalidate(true);
                }
                finally
                {
                    applyingTree = prev;
                    UiPaint.Resume(form);
                }
                return;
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

        internal static void ApplyToPageControl(Control page)
        {
            if (page == null || page.IsDisposed) return;
            bool previous = applyingTree;
            applyingTree = true;
            UiPaint.Suspend(page);
            try
            {
                ApplyControlRecursive(page, true);
                page.Invalidate(true);
            }
            finally
            {
                applyingTree = previous;
                UiPaint.Resume(page);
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

            ApplyNativeScrollbarTheme(control);
            if (control is FlatButton)
            {
                ((FlatButton)control).FinishPalette();
                control.Invalidate();
            }
            else if (control is CardPanel)
            {
                control.Invalidate();
            }
            else if (control is SetupInput)
            {
                ((SetupInput)control).ApplyB3Theme();
            }
            else if (control is CloudflareTunnelPage)
            {
                ((CloudflareTunnelPage)control).ApplyB3Theme();
                return;
            }
            else if (control is B3SegmentedPicker)
            {
                control.Invalidate();
                return;
            }
            else if (control is SetupSelect || control is CapsuleChoice ||
                     control is ChoiceCheck || control is MiniToggle ||
                     control is DarkScrollBar || control is OpacitySlider ||
                     control is NoticeText || control is ExternalLinkLabel ||
                     control is ModelRow || control is RadioButton)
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

        internal static void ApplyNativeScrollbarTheme(Control control)
        {
            if (control == null || control.IsDisposed || !control.IsHandleCreated) return;
            var scrollable = control as ScrollableControl;
            if (scrollable == null || !scrollable.AutoScroll) return;
            try
            {
                // Win10 1809+/Win11 explorer themes style the native
                // ScrollableControl scrollbars; match the active app theme.
                SetWindowTheme(control.Handle, IsLight ? "Explorer" : "DarkMode_Explorer", null);
            }
            catch
            {
            }
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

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
                Color mapped = Ink(stored.Fore);
                if (mapped != control.ForeColor)
                {
                    bool prev = applyingTree;
                    applyingTree = true;
                    try { control.ForeColor = mapped; }
                    finally { applyingTree = prev; }
                }
            };

            control.BackColorChanged += delegate
            {
                if (applyingTree || control.IsDisposed) return;
                DarkPalette stored;
                if (!OriginalColors.TryGetValue(control, out stored)) return;
                stored.Back = control.BackColor;
                if (control.BackColor != Color.Transparent)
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
                link.ForeColor = Ink(original.Fore);
                link.LinkColor = DashboardPalette.Accent;
                link.ActiveLinkColor = DashboardPalette.Accent;
                link.VisitedLinkColor = DashboardPalette.Accent;
                link.DisabledLinkColor = DashboardPalette.DisabledFore;
                if (original.Back != Color.Transparent)
                {
                    link.BackColor = Surface(original.Back);
                }
                return;
            }

            var btn = control as Button;
            if (btn != null)
            {
                btn.BackColor = DashboardPalette.ButtonBack;
                btn.ForeColor = Ink(original.Fore);
                if (btn.FlatStyle == FlatStyle.Flat)
                {
                    btn.FlatAppearance.BorderColor = DashboardPalette.Stroke;
                    btn.FlatAppearance.MouseOverBackColor = DashboardPalette.SelectionBack;
                    btn.FlatAppearance.MouseDownBackColor = DashboardPalette.ButtonPressedBack;
                }
                return;
            }

            if (isRootForm)
            {
                control.BackColor = DashboardPalette.WorkspaceBack;
                control.ForeColor = DashboardPalette.Ink;
                return;
            }

            if (original.Back != Color.Transparent)
            {
                control.BackColor = (control is Panel && IsDivider(control))
                    ? DashboardPalette.Line
                    : Surface(original.Back);
            }
            control.ForeColor = Ink(original.Fore);
        }

        private static bool IsDivider(Control control)
        {
            return (control.Height <= 2 && control.Width > 20) ||
                   (control.Width <= 2 && control.Height > 12);
        }

        private static void ApplyGridTheme(DataGridView grid)
        {
            grid.BackgroundColor = DashboardPalette.CardBack;
            grid.GridColor = DashboardPalette.InnerLine;
            grid.DefaultCellStyle.BackColor = DashboardPalette.CardBack;
            grid.DefaultCellStyle.ForeColor = DashboardPalette.Text;
            grid.DefaultCellStyle.SelectionBackColor = DashboardPalette.SelectionBack;
            grid.DefaultCellStyle.SelectionForeColor = DashboardPalette.Ink;
            grid.AlternatingRowsDefaultCellStyle.BackColor = DashboardPalette.AlternateRow;
            grid.ColumnHeadersDefaultCellStyle.BackColor = DashboardPalette.TableHeader;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = DashboardPalette.Muted;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = DashboardPalette.TableHeader;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = DashboardPalette.Muted;
            grid.Invalidate();
        }
    }
}
