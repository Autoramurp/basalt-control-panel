using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Forms opting into the B3 design system manage their own color tokens
    /// instead of going through UiTheme's legacy dark-to-light amber mapper.
    /// </summary>
    internal interface IB3ThemedForm
    {
        void ApplyB3Theme();
    }

    internal enum B3Icon
    {
        None,
        Grid,
        Clock,
        Gpu,
        Bot,
        Lan,
        Timer,
        Setting,
        Gear,
        Globe,
        Down,
        Up,
        Copy,
        Play,
        Stop,
        Cpu,
        Ram,
        Temp,
        Power,
        Context,
        Layers,
        Link,
        Monitor,
        Back
    }

    internal enum B3ButtonVariant
    {
        None,
        Primary,
        Stop,
        Secondary,
        Ghost,
        Danger,
        Link,
        SubtleCard,
        Tonal
    }

    /// <summary>
    /// B3-III color tokens unified across the entire application: warm low-saturation
    /// light surfaces, graphite dark surfaces, amber pointer edge light, stage-aware
    /// speed colors and a calm resource-trend tone.
    /// Matches docs/architecture/B3-III/B3-III-全界面质感与交互实施书.md.
    /// </summary>
    internal static class DashboardPalette
    {
        private static bool Light { get { return UiTheme.IsLight; } }

        internal static Color WorkspaceBack { get { return Light ? Color.FromArgb(245, 244, 241) : Color.FromArgb(12, 16, 23); } }
        internal static Color SidebarBack { get { return Light ? Color.FromArgb(236, 234, 229) : Color.FromArgb(17, 23, 33); } }
        internal static Color CardBack { get { return Light ? Color.FromArgb(253, 253, 251) : Color.FromArgb(22, 29, 41); } }
        internal static Color InputBack { get { return WorkspaceBack; } }
        internal static Color ButtonBack { get { return Light ? Color.FromArgb(255, 255, 255) : Color.FromArgb(31, 40, 54); } }
        internal static Color Ink { get { return Light ? Color.FromArgb(25, 28, 33) : Color.FromArgb(238, 242, 247); } }
        internal static Color Text { get { return Light ? Color.FromArgb(67, 73, 84) : Color.FromArgb(196, 206, 219); } }
        internal static Color Muted { get { return Light ? Color.FromArgb(116, 124, 136) : Color.FromArgb(134, 148, 166); } }
        internal static Color Line { get { return Light ? Color.FromArgb(226, 224, 218) : Color.FromArgb(40, 50, 66); } }
        internal static Color Stroke { get { return Light ? Color.FromArgb(203, 200, 192) : Color.FromArgb(54, 67, 86); } }
        internal static Color Track { get { return Light ? Color.FromArgb(230, 228, 222) : Color.FromArgb(33, 42, 56); } }
        internal static Color ToggleOffTrack { get { return Light ? Color.FromArgb(214, 211, 204) : Color.FromArgb(38, 48, 64); } }
        internal static Color ToggleOffTrackHover { get { return Light ? Color.FromArgb(199, 195, 187) : Color.FromArgb(49, 61, 80); } }
        internal static Color ToggleOffEdge { get { return Light ? Color.FromArgb(192, 188, 179) : Color.FromArgb(62, 76, 98); } }
        internal static Color ToggleOffEdgeHover { get { return Light ? Color.FromArgb(169, 164, 154) : Color.FromArgb(84, 102, 128); } }
        internal static Color ToggleOffKnob { get { return Light ? Color.FromArgb(255, 255, 255) : Color.FromArgb(156, 170, 190); } }
        internal static Color ToggleOffKnobHover { get { return Light ? Color.FromArgb(255, 255, 255) : Color.FromArgb(196, 208, 224); } }
        internal static Color ToggleOnKnob { get { return Light ? Color.FromArgb(255, 255, 255) : Color.FromArgb(255, 252, 246); } }
        internal static Color InnerLine { get { return Mix(Line, CardBack, 0.55f); } }
        // B3-IV obsidian-slate dark & porcelain-stone light surfaces paired with
        // rich burnished volcanic amber actions and warm-on-cool basalt contrast.
        internal static Color PrimaryFill { get { return Light ? Color.FromArgb(232, 144, 32) : Color.FromArgb(240, 158, 50); } }
        internal static Color OnPrimary { get { return Light ? Color.FromArgb(34, 20, 4) : Color.FromArgb(28, 18, 6); } }
        internal static Color Accent { get { return Light ? Color.FromArgb(184, 98, 6) : Color.FromArgb(243, 172, 70); } }
        internal static Color OnAccent { get { return OnPrimary; } }
        internal static Color Focus { get { return Accent; } }
        internal static Color ProgressStart { get { return PrimaryFill; } }
        internal static Color ProgressEnd { get { return Light ? Color.FromArgb(245, 166, 56) : Color.FromArgb(250, 185, 85); } }
        internal static Color Second { get { return Light ? Color.FromArgb(15, 133, 138) : Color.FromArgb(62, 201, 184); } }
        internal static Color Green { get { return Light ? Color.FromArgb(18, 130, 88) : Color.FromArgb(76, 212, 154); } }
        internal static Color Red { get { return Light ? Color.FromArgb(196, 61, 57) : Color.FromArgb(242, 139, 136); } }
        internal static Color Warning { get { return Light ? Color.FromArgb(184, 98, 6) : Color.FromArgb(240, 160, 56); } }
        internal static Color SelectionBack { get { return Mix(PrimaryFill, CardBack, Light ? 0.16f : 0.16f); } }
        // Shared roles for dense views. Derive from the current theme on every read.
        internal static Color TableHeader { get { return Mix(Track, CardBack, Light ? 0.58f : 0.52f); } }
        internal static Color AlternateRow { get { return Mix(Track, CardBack, 0.24f); } }
        internal static Color SelectionEdge { get { return Mix(PrimaryFill, CardBack, Light ? 0.44f : 0.38f); } }
        internal static Color ActionTint { get { return Mix(PrimaryFill, CardBack, Light ? 0.15f : 0.13f); } }
        internal static Color FieldEdge { get { return Mix(Stroke, CardBack, 0.80f); } }
        internal static Color AmberGlow { get { return Color.FromArgb(20, 240, 152, 46); } }
        internal static Color ObsidianGlow { get { return Color.FromArgb(15, 58, 108, 174); } }

        // B3-III semantic tokens.
        internal static Color CardEdgeHover { get { return Light ? Color.FromArgb(223, 135, 26) : Color.FromArgb(248, 177, 74); } }
        internal static Color SpeedLive { get { return Light ? Color.FromArgb(196, 106, 8) : Color.FromArgb(246, 180, 76); } }
        internal static Color SpeedLiveLine { get { return Light ? Color.FromArgb(218, 125, 18) : Color.FromArgb(246, 180, 76); } }
        internal static Color SpeedIdle { get { return Light ? Color.FromArgb(42, 48, 58) : Color.FromArgb(245, 248, 252); } }
        internal static Color ResourceTrend { get { return Light ? Color.FromArgb(46, 125, 150) : Color.FromArgb(110, 186, 208); } }

        internal static Color SpeedValue(bool live) { return live ? SpeedLive : SpeedIdle; }
        internal static Color SpeedLine(bool live) { return live ? SpeedLiveLine : SpeedIdle; }

        internal static Color DangerTint { get { return Mix(Red, CardBack, Light ? 0.09f : 0.14f); } }
        internal static Color DangerBorder { get { return Mix(Red, Line, 0.35f); } }
        internal static Color WarningTint { get { return Mix(Warning, CardBack, Light ? 0.10f : 0.14f); } }
        internal static Color WarningBorder { get { return Mix(Warning, Line, 0.35f); } }
        internal static Color SuccessTint { get { return Mix(Green, CardBack, Light ? 0.10f : 0.15f); } }
        internal static Color SuccessBorder { get { return Mix(Green, Line, 0.35f); } }

        internal static Color NavSelectedBack { get { return Mix(PrimaryFill, SidebarBack, Light ? 0.17f : 0.15f); } }
        internal static Color NavHoverBack { get { return Mix(Ink, SidebarBack, 0.06f); } }
        internal static Color NavPressedBack { get { return Mix(Ink, SidebarBack, 0.10f); } }

        internal static Color PrimaryHoverBack { get { return Light ? Color.FromArgb(242, 159, 52) : Color.FromArgb(247, 174, 70); } }
        internal static Color PrimaryPressedBack { get { return Light ? Color.FromArgb(206, 122, 20) : Color.FromArgb(217, 136, 34); } }

        internal static Color ButtonHoverBack { get { return Mix(ButtonBack, Ink, 0.92f); } }
        internal static Color ButtonPressedBack { get { return Mix(ButtonBack, Color.Black, 0.90f); } }

        internal static Color GhostHoverBack { get { return Mix(Ink, WorkspaceBack, 0.07f); } }
        internal static Color GhostPressedBack { get { return Mix(Ink, WorkspaceBack, 0.11f); } }

        internal static Color StopBack { get { return Mix(Red, CardBack, 0.08f); } }
        internal static Color StopHoverBack { get { return Mix(Red, CardBack, 0.16f); } }
        internal static Color StopPressedBack { get { return Mix(Red, CardBack, 0.22f); } }
        internal static Color StopBorder { get { return Mix(Red, CardBack, 0.28f); } }

        internal static Color ChipBack { get { return Mix(Muted, WorkspaceBack, 0.13f); } }

        internal static Color DisabledBack { get { return Light ? Color.FromArgb(239, 238, 234) : Color.FromArgb(18, 24, 35); } }
        internal static Color DisabledBorder { get { return Light ? Color.FromArgb(221, 219, 213) : Color.FromArgb(32, 42, 58); } }
        internal static Color DisabledFore { get { return Light ? Color.FromArgb(148, 152, 160) : Color.FromArgb(93, 107, 126); } }
        internal static Color DisabledPrimaryBack { get { return DisabledBack; } }
        internal static Color DisabledPrimaryFore { get { return DisabledFore; } }
        /// <summary>Readable but subdued label color for disabled-but-visible settings rows.</summary>
        internal static Color SubtleDisabledFore { get { return Mix(Muted, CardBack, 0.92f); } }

        internal static Color DisabledAccent { get { return Mix(PrimaryFill, CardBack, 0.46f); } }
        internal static Color DisabledTrack { get { return Mix(Track, CardBack, 0.65f); } }

        // Unified floating-pill scrollbar palette for Light (porcelain stone) and Dark (obsidian basalt).
        internal static Color ScrollTrackHover { get { return Light ? Color.FromArgb(22, 68, 74, 84) : Color.FromArgb(24, 180, 198, 224); } }
        internal static Color ScrollThumbIdle { get { return Light ? Color.FromArgb(68, 86, 94, 106) : Color.FromArgb(76, 138, 156, 182); } }
        internal static Color ScrollThumbHover { get { return Light ? Color.FromArgb(142, 76, 84, 96) : Color.FromArgb(152, 168, 186, 212); } }
        internal static Color ScrollThumbDrag { get { return Light ? Color.FromArgb(228, 216, 130, 22) : Color.FromArgb(236, 240, 158, 50); } }

        private struct ThemeTokenPair
        {
            internal readonly Color Light;
            internal readonly Color Dark;

            internal ThemeTokenPair(Color light, Color dark)
            {
                Light = light;
                Dark = dark;
            }
        }

        private static readonly ThemeTokenPair[] BidirectionalTokens = new[]
        {
            new ThemeTokenPair(Color.FromArgb(245, 244, 241), Color.FromArgb(12, 16, 23)),   // WorkspaceBack
            new ThemeTokenPair(Color.FromArgb(236, 234, 229), Color.FromArgb(17, 23, 33)),   // SidebarBack
            new ThemeTokenPair(Color.FromArgb(253, 253, 251), Color.FromArgb(22, 29, 41)),   // CardBack
            new ThemeTokenPair(Color.FromArgb(255, 255, 255), Color.FromArgb(31, 40, 54)),   // ButtonBack
            new ThemeTokenPair(Color.FromArgb(25, 28, 33), Color.FromArgb(238, 242, 247)),   // Ink
            new ThemeTokenPair(Color.FromArgb(67, 73, 84), Color.FromArgb(196, 206, 219)),   // Text
            new ThemeTokenPair(Color.FromArgb(116, 124, 136), Color.FromArgb(134, 148, 166)), // Muted
            new ThemeTokenPair(Color.FromArgb(226, 224, 218), Color.FromArgb(40, 50, 66)),   // Line
            new ThemeTokenPair(Color.FromArgb(203, 200, 192), Color.FromArgb(54, 67, 86)),   // Stroke
            new ThemeTokenPair(Color.FromArgb(230, 228, 222), Color.FromArgb(33, 42, 56)),   // Track
            new ThemeTokenPair(Color.FromArgb(232, 144, 32), Color.FromArgb(240, 158, 50)),  // PrimaryFill
            new ThemeTokenPair(Color.FromArgb(34, 20, 4), Color.FromArgb(28, 18, 6)),        // OnPrimary
            new ThemeTokenPair(Color.FromArgb(184, 98, 6), Color.FromArgb(243, 172, 70)),    // Accent / Warning
            new ThemeTokenPair(Color.FromArgb(15, 133, 138), Color.FromArgb(62, 201, 184)),  // Second
            new ThemeTokenPair(Color.FromArgb(18, 130, 88), Color.FromArgb(76, 212, 154)),   // Green
            new ThemeTokenPair(Color.FromArgb(196, 61, 57), Color.FromArgb(242, 139, 136)),  // Red
            new ThemeTokenPair(Color.FromArgb(196, 106, 8), Color.FromArgb(246, 180, 76)),   // SpeedLive
            new ThemeTokenPair(Color.FromArgb(42, 48, 58), Color.FromArgb(245, 248, 252)),   // SpeedIdle
            new ThemeTokenPair(Color.FromArgb(46, 125, 150), Color.FromArgb(110, 186, 208)), // ResourceTrend
            new ThemeTokenPair(Color.FromArgb(239, 238, 234), Color.FromArgb(18, 24, 35)),   // DisabledBack
            new ThemeTokenPair(Color.FromArgb(221, 219, 213), Color.FromArgb(32, 42, 58)),   // DisabledBorder
            new ThemeTokenPair(Color.FromArgb(148, 152, 160), Color.FromArgb(93, 107, 126))  // DisabledFore
        };

        /// <summary>
        /// Remaps a B3 token stored while the opposite theme was active (for example,
        /// Light Ink RGB(25,28,33) assigned to a Label before switching to Dark mode)
        /// into its corresponding active-theme token so dynamic text never goes invisible.
        /// </summary>
        internal static bool TryRemapOppositeThemeToken(Color c, out Color mapped)
        {
            bool lightNow = Light;
            for (int i = 0; i < BidirectionalTokens.Length; i++)
            {
                Color opposite = lightNow ? BidirectionalTokens[i].Dark : BidirectionalTokens[i].Light;
                if (opposite.R == c.R && opposite.G == c.G && opposite.B == c.B)
                {
                    Color target = lightNow ? BidirectionalTokens[i].Light : BidirectionalTokens[i].Dark;
                    mapped = Color.FromArgb(c.A, target);
                    return true;
                }
            }
            mapped = c;
            return false;
        }

        /// <summary>
        /// True when the RGB value is already one of the current B3-III tokens.
        /// Legacy mappers (UiTheme.Surface/Border/Ink) return these untouched so
        /// warm graphite values never get re-bucketed into an older role.
        /// </summary>
        internal static bool IsPaletteToken(Color c)
        {
            Color[] tokens = new[]
            {
                WorkspaceBack, SidebarBack, CardBack, ButtonBack, Ink, Text, Muted, Line, Stroke, Track, InnerLine,
                Accent, OnAccent, PrimaryFill, OnPrimary, Focus, ProgressStart, ProgressEnd,
                Second, Green, Red, Warning, SelectionBack, TableHeader, AlternateRow, SelectionEdge, ActionTint, FieldEdge,
                DangerTint, DangerBorder, WarningTint, WarningBorder, SuccessTint, SuccessBorder,
                NavSelectedBack, NavHoverBack, NavPressedBack, PrimaryHoverBack, PrimaryPressedBack,
                ButtonHoverBack, ButtonPressedBack, GhostHoverBack, GhostPressedBack,
                StopBack, StopHoverBack, StopPressedBack, StopBorder, ChipBack,
                CardEdgeHover, SpeedLive, SpeedLiveLine, SpeedIdle, ResourceTrend,
                DisabledBack, DisabledBorder, DisabledFore, DisabledAccent, DisabledTrack, SubtleDisabledFore
            };
            for (int i = 0; i < tokens.Length; i++)
            {
                if (tokens[i].R == c.R && tokens[i].G == c.G && tokens[i].B == c.B) return true;
            }
            return false;
        }

        internal static Color Mix(Color a, Color b, float weightA)
        {
            float w = weightA < 0f ? 0f : (weightA > 1f ? 1f : weightA);
            float inv = 1f - w;
            int r = ClampByte(a.R * w + b.R * inv);
            int g = ClampByte(a.G * w + b.G * inv);
            int bl = ClampByte(a.B * w + b.B * inv);
            return Color.FromArgb(255, r, g, bl);
        }

        private static int ClampByte(float v)
        {
            int n = (int)Math.Round(v);
            if (n < 0) return 0;
            if (n > 255) return 255;
            return n;
        }
    }

    internal static class B3Fonts
    {
        private static string uiFamily;
        private static string textFamily;
        private static readonly object CacheGate = new object();
        private static readonly Dictionary<string, Font> PixelCache =
            new Dictionary<string, Font>(StringComparer.Ordinal);
        private const int MaxCachedFonts = 256;

        private static string ResolveUiFamily()
        {
            if (uiFamily != null) return uiFamily;
            string[] candidates = new[] { "Segoe UI Variable Text", "Segoe UI", "Microsoft YaHei UI" };
            for (int i = 0; i < candidates.Length; i++)
            {
                try
                {
                    using (var f = new Font(candidates[i], 9F, FontStyle.Regular, GraphicsUnit.Point))
                    {
                        if (string.Equals(f.Name, candidates[i], StringComparison.OrdinalIgnoreCase))
                        {
                            uiFamily = candidates[i];
                            return uiFamily;
                        }
                    }
                }
                catch
                {
                }
            }
            uiFamily = "Microsoft YaHei UI";
            return uiFamily;
        }

        private static string ResolveTextFamily()
        {
            if (textFamily != null) return textFamily;
            textFamily = "Microsoft YaHei UI";
            return textFamily;
        }

        /// <summary>
        /// Creates a design-time font in Points from a 96-DPI CSS pixel size
        /// (pt = px * 0.75) so ScaledForm scales it exactly once.
        /// </summary>
        internal static Font TextPx(float px, FontStyle style)
        {
            return new Font(ResolveTextFamily(), px * 0.75f, style, GraphicsUnit.Point);
        }

        internal static Font NumericPx(float px, FontStyle style)
        {
            return new Font(ResolveUiFamily(), px * 0.75f, style, GraphicsUnit.Point);
        }

        internal static Font ScaledTextPx(float px, FontStyle style, float scale)
        {
            return new Font(ResolveTextFamily(), Math.Max(1f, px * scale), style, GraphicsUnit.Pixel);
        }

        internal static Font ScaledNumericPx(float px, FontStyle style, float scale)
        {
            return new Font(ResolveUiFamily(), Math.Max(1f, px * scale), style, GraphicsUnit.Pixel);
        }

        /// <summary>
        /// Returns a long-lived cached pixel-sized Font for hot OnPaint paths to avoid
        /// creating and destroying native HFONT handles every animation frame.
        /// Callers must NOT dispose the returned Font.
        /// </summary>
        internal static Font CachedTextPx(float px, FontStyle style, float scale)
        {
            return CachedFamilyPx(ResolveTextFamily(), Math.Max(1f, px * scale), style);
        }

        internal static Font CachedNumericPx(float px, FontStyle style, float scale)
        {
            return CachedFamilyPx(ResolveUiFamily(), Math.Max(1f, px * scale), style);
        }

        internal static Font CachedFamilyPx(string family, float pixelSize, FontStyle style)
        {
            float clamped = Math.Max(1f, pixelSize);
            int quarterPx = (int)Math.Round(clamped * 4f);
            string key = (family ?? "Microsoft YaHei UI") + "|" + quarterPx + "|" + ((int)style);
            lock (CacheGate)
            {
                Font cached;
                if (PixelCache.TryGetValue(key, out cached)) return cached;
                Font created = new Font(family ?? "Microsoft YaHei UI", quarterPx * 0.25f, style, GraphicsUnit.Pixel);
                if (PixelCache.Count < MaxCachedFonts)
                {
                    PixelCache[key] = created;
                }
                return created;
            }
        }
    }

    internal static class B3Focus
    {
        /// <summary>
        /// Paints a crisp rounded keyboard focus ring matching the B3 design language.
        /// Only draws when Windows keyboard focus cues are active so mouse clicks remain quiet.
        /// </summary>
        internal static void Paint(Graphics g, bool focused, bool showFocusCues,
            RectangleF bounds, float radius, float scale)
        {
            if (!focused || !showFocusCues || bounds.Width <= 2f || bounds.Height <= 2f) return;
            float s = scale > 0.05f ? scale : 1f;
            float inset = Math.Max(1f, 1.25f * s);
            RectangleF inner = new RectangleF(
                bounds.X + inset, bounds.Y + inset,
                Math.Max(1f, bounds.Width - inset * 2f),
                Math.Max(1f, bounds.Height - inset * 2f));
            float r = Math.Max(2f, Math.Min(radius, Math.Min(inner.Width, inner.Height) * 0.5f));
            Color ringColor = DashboardPalette.Focus;
            using (GraphicsPath path = CardPanel.RoundRectF(inner, r))
            using (var halo = new Pen(Color.FromArgb(46, ringColor), Math.Max(2.5f, 3.0f * s)))
            using (var core = new Pen(Color.FromArgb(220, ringColor), Math.Max(1.25f, 1.4f * s)))
            {
                g.DrawPath(halo, path);
                g.DrawPath(core, path);
            }
        }
    }

    /// <summary>
    /// Text metrics measured on the same kind of DC that paints the control.
    /// TextRenderer.MeasureText(text, font, ...) without a Graphics goes through
    /// the desktop DC, whose GDI font scaling can run wider than a control's
    /// paint DC (observed ~1.16x on high-DPI / non-100% text-scale systems).
    /// Layout math built on the static overload drifts from the drawn glyphs:
    /// gaps grow, icon+text groups fall off-center and captions ellipsize early.
    /// </summary>
    internal static class UiText
    {
        internal static Size Measure(string text, Font font, Size proposedSize, TextFormatFlags flags)
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
            {
                return TextRenderer.MeasureText(g, text ?? "", font, proposedSize, flags);
            }
        }

        internal static int Width(string text, Font font)
        {
            return Measure(text, font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
        }
    }

    /// <summary>
    /// Exact GDI+ vector replicas of the 24x24 viewBox SVG icons defined in
    /// docs/architecture/B3/Basalt-B3.html.
    /// </summary>
    internal static class B3Icons
    {
        internal static void Draw(Graphics g, B3Icon icon, RectangleF box, Color color)
        {
            if (icon == B3Icon.None || box.Width <= 1f || box.Height <= 1f) return;

            float sx = box.Width / 24f;
            float sy = box.Height / 24f;
            float ox = box.X;
            float oy = box.Y;
            float strokeW = Math.Max(1.05f, 1.7f * sx);
            if (box.Width <= 14.5f)
            {
                strokeW = Math.Max(1.05f, 1.6f * sx);
            }

            GraphicsState saved = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                using (var pen = new Pen(color, strokeW))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;

                    switch (icon)
                    {
                        case B3Icon.Grid:
                            DrawRoundedBox(g, pen, ox, oy, sx, sy, 3f, 3f, 7f, 7f);
                            DrawRoundedBox(g, pen, ox, oy, sx, sy, 14f, 3f, 7f, 7f);
                            DrawRoundedBox(g, pen, ox, oy, sx, sy, 3f, 14f, 7f, 7f);
                            DrawRoundedBox(g, pen, ox, oy, sx, sy, 14f, 14f, 7f, 7f);
                            break;

                        case B3Icon.Back:
                            g.DrawLines(pen, new[] { P(ox, oy, sx, sy, 11f, 5f),
                                P(ox, oy, sx, sy, 4f, 12f), P(ox, oy, sx, sy, 11f, 19f) });
                            g.DrawLine(pen, P(ox, oy, sx, sy, 4f, 12f), P(ox, oy, sx, sy, 20f, 12f));
                            break;
                        case B3Icon.Clock:
                            g.DrawArc(pen, R(ox, oy, sx, sy, 3f, 3f, 18f, 18f), 180f, 315f);
                            g.DrawLines(pen, new[]
                            {
                                P(ox, oy, sx, sy, 3f, 5f),
                                P(ox, oy, sx, sy, 3f, 11f),
                                P(ox, oy, sx, sy, 9f, 11f)
                            });
                            g.DrawLines(pen, new[]
                            {
                                P(ox, oy, sx, sy, 12f, 7f),
                                P(ox, oy, sx, sy, 12f, 12f),
                                P(ox, oy, sx, sy, 15f, 14f)
                            });
                            break;

                        case B3Icon.Gpu:
                            g.DrawRectangle(pen, ox + 2f * sx, oy + 5f * sy, 18f * sx, 12f * sy);
                            g.DrawLines(pen, new[]
                            {
                                P(ox, oy, sx, sy, 6f, 17f),
                                P(ox, oy, sx, sy, 6f, 19f),
                                P(ox, oy, sx, sy, 15f, 19f),
                                P(ox, oy, sx, sy, 15f, 17f)
                            });
                            g.DrawLines(pen, new[]
                            {
                                P(ox, oy, sx, sy, 20f, 9f),
                                P(ox, oy, sx, sy, 22f, 9f),
                                P(ox, oy, sx, sy, 22f, 14f),
                                P(ox, oy, sx, sy, 20f, 14f)
                            });
                            g.DrawLine(pen, P(ox, oy, sx, sy, 6f, 9f), P(ox, oy, sx, sy, 9f, 9f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 6f, 13f), P(ox, oy, sx, sy, 9f, 13f));
                            g.DrawEllipse(pen, R(ox, oy, sx, sy, 12f, 8.5f, 5f, 5f));
                            break;

                        case B3Icon.Bot:
                            g.DrawLine(pen, P(ox, oy, sx, sy, 12f, 3f), P(ox, oy, sx, sy, 12f, 7f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 10f, 3f), P(ox, oy, sx, sy, 14f, 3f));
                            using (GraphicsPath head = CardPanel.RoundRectF(R(ox, oy, sx, sy, 4f, 7f, 16f, 13f), 2f * sx))
                            {
                                g.DrawPath(pen, head);
                            }
                            g.DrawLine(pen, P(ox, oy, sx, sy, 9f, 12f), P(ox, oy, sx, sy, 9f, 14f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 15f, 12f), P(ox, oy, sx, sy, 15f, 14f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 2f, 12f), P(ox, oy, sx, sy, 2f, 15f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 22f, 12f), P(ox, oy, sx, sy, 22f, 15f));
                            break;

                        case B3Icon.Lan:
                            g.DrawRectangle(pen, ox + 9f * sx, oy + 3f * sy, 6f * sx, 5f * sy);
                            g.DrawLine(pen, P(ox, oy, sx, sy, 12f, 8f), P(ox, oy, sx, sy, 12f, 12f));
                            g.DrawLines(pen, new[]
                            {
                                P(ox, oy, sx, sy, 5f, 16f),
                                P(ox, oy, sx, sy, 5f, 12f),
                                P(ox, oy, sx, sy, 19f, 12f),
                                P(ox, oy, sx, sy, 19f, 16f)
                            });
                            g.DrawRectangle(pen, ox + 2f * sx, oy + 16f * sy, 6f * sx, 5f * sy);
                            g.DrawRectangle(pen, ox + 16f * sx, oy + 16f * sy, 6f * sx, 5f * sy);
                            break;

                        case B3Icon.Timer:
                            g.DrawLine(pen, P(ox, oy, sx, sy, 10f, 2f), P(ox, oy, sx, sy, 14f, 2f));
                            g.DrawEllipse(pen, R(ox, oy, sx, sy, 4f, 5f, 16f, 16f));
                            g.DrawLines(pen, new[]
                            {
                                P(ox, oy, sx, sy, 12f, 9f),
                                P(ox, oy, sx, sy, 12f, 13f),
                                P(ox, oy, sx, sy, 15f, 15f)
                            });
                            g.DrawLine(pen, P(ox, oy, sx, sy, 18f, 7f), P(ox, oy, sx, sy, 20f, 5f));
                            break;

                        case B3Icon.Setting:
                            g.DrawLine(pen, P(ox, oy, sx, sy, 4f, 6f), P(ox, oy, sx, sy, 9f, 6f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 13f, 6f), P(ox, oy, sx, sy, 20f, 6f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 4f, 12f), P(ox, oy, sx, sy, 14f, 12f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 18f, 12f), P(ox, oy, sx, sy, 20f, 12f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 4f, 18f), P(ox, oy, sx, sy, 6f, 18f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 10f, 18f), P(ox, oy, sx, sy, 20f, 18f));
                            g.DrawRectangle(pen, ox + 9f * sx, oy + 4f * sy, 4f * sx, 4f * sy);
                            g.DrawRectangle(pen, ox + 14f * sx, oy + 10f * sy, 4f * sx, 4f * sy);
                            g.DrawRectangle(pen, ox + 6f * sx, oy + 16f * sy, 4f * sx, 4f * sy);
                            break;

                        case B3Icon.Gear:
                            using (var gp = new GraphicsPath())
                            {
                                gp.AddPolygon(new[]
                                {
                                    P(ox, oy, sx, sy, 10f, 2f),
                                    P(ox, oy, sx, sy, 14f, 2f),
                                    P(ox, oy, sx, sy, 14.5f, 4.6f),
                                    P(ox, oy, sx, sy, 16.5f, 5.5f),
                                    P(ox, oy, sx, sy, 19f, 4.4f),
                                    P(ox, oy, sx, sy, 21f, 7.9f),
                                    P(ox, oy, sx, sy, 19f, 9.7f),
                                    P(ox, oy, sx, sy, 19f, 14.3f),
                                    P(ox, oy, sx, sy, 21f, 16.1f),
                                    P(ox, oy, sx, sy, 19f, 19.6f),
                                    P(ox, oy, sx, sy, 16.5f, 18.5f),
                                    P(ox, oy, sx, sy, 14.5f, 19.4f),
                                    P(ox, oy, sx, sy, 14f, 22f),
                                    P(ox, oy, sx, sy, 10f, 22f),
                                    P(ox, oy, sx, sy, 9.5f, 19.4f),
                                    P(ox, oy, sx, sy, 7.5f, 18.5f),
                                    P(ox, oy, sx, sy, 5f, 19.6f),
                                    P(ox, oy, sx, sy, 3f, 16.1f),
                                    P(ox, oy, sx, sy, 5f, 14.3f),
                                    P(ox, oy, sx, sy, 5f, 9.7f),
                                    P(ox, oy, sx, sy, 3f, 7.9f),
                                    P(ox, oy, sx, sy, 5f, 4.4f),
                                    P(ox, oy, sx, sy, 7.5f, 5.5f),
                                    P(ox, oy, sx, sy, 9.5f, 4.6f)
                                });
                                g.DrawPath(pen, gp);
                            }
                            g.DrawEllipse(pen, R(ox, oy, sx, sy, 8.5f, 8.5f, 7f, 7f));
                            break;

                        case B3Icon.Globe:
                            g.DrawEllipse(pen, R(ox, oy, sx, sy, 3f, 3f, 18f, 18f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 3f, 12f), P(ox, oy, sx, sy, 21f, 12f));
                            using (var meridian = new GraphicsPath())
                            {
                                meridian.AddBezier(
                                    P(ox, oy, sx, sy, 12f, 3f),
                                    P(ox, oy, sx, sy, 7f, 7f),
                                    P(ox, oy, sx, sy, 7f, 17f),
                                    P(ox, oy, sx, sy, 12f, 21f));
                                meridian.AddBezier(
                                    P(ox, oy, sx, sy, 12f, 21f),
                                    P(ox, oy, sx, sy, 17f, 17f),
                                    P(ox, oy, sx, sy, 17f, 7f),
                                    P(ox, oy, sx, sy, 12f, 3f));
                                g.DrawPath(pen, meridian);
                            }
                            break;

                        case B3Icon.Down:
                            g.DrawLines(pen, new[]
                            {
                                P(ox, oy, sx, sy, 6f, 9f),
                                P(ox, oy, sx, sy, 12f, 15f),
                                P(ox, oy, sx, sy, 18f, 9f)
                            });
                            break;

                        case B3Icon.Up:
                            g.DrawLines(pen, new[]
                            {
                                P(ox, oy, sx, sy, 6f, 15f),
                                P(ox, oy, sx, sy, 12f, 9f),
                                P(ox, oy, sx, sy, 18f, 15f)
                            });
                            break;

                        case B3Icon.Copy:
                            g.DrawRectangle(pen, ox + 9f * sx, oy + 9f * sy, 11f * sx, 12f * sy);
                            g.DrawLines(pen, new[]
                            {
                                P(ox, oy, sx, sy, 15f, 6f),
                                P(ox, oy, sx, sy, 15f, 3f),
                                P(ox, oy, sx, sy, 4f, 3f),
                                P(ox, oy, sx, sy, 4f, 15f),
                                P(ox, oy, sx, sy, 6f, 15f)
                            });
                            break;

                        case B3Icon.Play:
                            using (var playPath = new GraphicsPath())
                            using (var fill = new SolidBrush(color))
                            {
                                playPath.AddPolygon(new[]
                                {
                                    P(ox, oy, sx, sy, 6f, 4f),
                                    P(ox, oy, sx, sy, 19f, 12f),
                                    P(ox, oy, sx, sy, 6f, 20f)
                                });
                                g.FillPath(fill, playPath);
                                g.DrawPath(pen, playPath);
                            }
                            break;

                        case B3Icon.Stop:
                            using (var fill = new SolidBrush(color))
                            {
                                RectangleF sq = R(ox, oy, sx, sy, 6f, 6f, 12f, 12f);
                                g.FillRectangle(fill, sq);
                                g.DrawRectangle(pen, sq.X, sq.Y, sq.Width, sq.Height);
                            }
                            break;

                        case B3Icon.Cpu:
                            g.DrawRectangle(pen, ox + 5f * sx, oy + 5f * sy, 14f * sx, 14f * sy);
                            g.DrawRectangle(pen, ox + 9f * sx, oy + 9f * sy, 6f * sx, 6f * sy);
                            g.DrawLine(pen, P(ox, oy, sx, sy, 9f, 2f), P(ox, oy, sx, sy, 9f, 5f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 15f, 2f), P(ox, oy, sx, sy, 15f, 5f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 9f, 19f), P(ox, oy, sx, sy, 9f, 22f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 15f, 19f), P(ox, oy, sx, sy, 15f, 22f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 2f, 9f), P(ox, oy, sx, sy, 5f, 9f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 2f, 15f), P(ox, oy, sx, sy, 5f, 15f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 19f, 9f), P(ox, oy, sx, sy, 22f, 9f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 19f, 15f), P(ox, oy, sx, sy, 22f, 15f));
                            break;

                        case B3Icon.Ram:
                            g.DrawRectangle(pen, ox + 2f * sx, oy + 6f * sy, 20f * sx, 11f * sy);
                            g.DrawLine(pen, P(ox, oy, sx, sy, 6f, 10f), P(ox, oy, sx, sy, 6f, 13f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 10f, 10f), P(ox, oy, sx, sy, 10f, 13f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 14f, 10f), P(ox, oy, sx, sy, 14f, 13f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 18f, 10f), P(ox, oy, sx, sy, 18f, 13f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 6f, 17f), P(ox, oy, sx, sy, 6f, 19f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 10f, 17f), P(ox, oy, sx, sy, 10f, 19f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 14f, 17f), P(ox, oy, sx, sy, 14f, 19f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 18f, 17f), P(ox, oy, sx, sy, 18f, 19f));
                            break;

                        case B3Icon.Temp:
                            using (var therm = new GraphicsPath())
                            {
                                therm.AddLine(P(ox, oy, sx, sy, 8f, 13f), P(ox, oy, sx, sy, 8f, 5f));
                                therm.AddArc(R(ox, oy, sx, sy, 8f, 2f, 6f, 6f), 180f, 180f);
                                therm.AddLine(P(ox, oy, sx, sy, 14f, 5f), P(ox, oy, sx, sy, 14f, 13f));
                                therm.AddArc(R(ox, oy, sx, sy, 6f, 11.4f, 10f, 10f), -53f, 286f);
                                g.DrawPath(pen, therm);
                            }
                            g.DrawLine(pen, P(ox, oy, sx, sy, 11f, 9f), P(ox, oy, sx, sy, 11f, 17f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 17f, 6f), P(ox, oy, sx, sy, 20f, 6f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 17f, 10f), P(ox, oy, sx, sy, 19f, 10f));
                            break;

                        case B3Icon.Power:
                            using (var bolt = new GraphicsPath())
                            {
                                bolt.AddPolygon(new[]
                                {
                                    P(ox, oy, sx, sy, 14f, 2f),
                                    P(ox, oy, sx, sy, 4f, 14f),
                                    P(ox, oy, sx, sy, 11f, 14f),
                                    P(ox, oy, sx, sy, 10f, 22f),
                                    P(ox, oy, sx, sy, 20f, 10f),
                                    P(ox, oy, sx, sy, 13f, 10f)
                                });
                                g.DrawPath(pen, bolt);
                            }
                            break;

                        case B3Icon.Context:
                            g.DrawLines(pen, new[]
                            {
                                P(ox, oy, sx, sy, 7f, 4f),
                                P(ox, oy, sx, sy, 4f, 4f),
                                P(ox, oy, sx, sy, 4f, 20f),
                                P(ox, oy, sx, sy, 7f, 20f)
                            });
                            g.DrawLines(pen, new[]
                            {
                                P(ox, oy, sx, sy, 17f, 4f),
                                P(ox, oy, sx, sy, 20f, 4f),
                                P(ox, oy, sx, sy, 20f, 20f),
                                P(ox, oy, sx, sy, 17f, 20f)
                            });
                            g.DrawLine(pen, P(ox, oy, sx, sy, 9f, 9f), P(ox, oy, sx, sy, 9f, 15f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 12f, 8f), P(ox, oy, sx, sy, 12f, 16f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 15f, 9f), P(ox, oy, sx, sy, 15f, 15f));
                            break;

                        case B3Icon.Layers:
                            g.DrawPolygon(pen, new[]
                            {
                                P(ox, oy, sx, sy, 12f, 2f),
                                P(ox, oy, sx, sy, 22f, 7f),
                                P(ox, oy, sx, sy, 12f, 12f),
                                P(ox, oy, sx, sy, 2f, 7f)
                            });
                            g.DrawLines(pen, new[]
                            {
                                P(ox, oy, sx, sy, 2f, 12f),
                                P(ox, oy, sx, sy, 12f, 17f),
                                P(ox, oy, sx, sy, 22f, 12f)
                            });
                            g.DrawLines(pen, new[]
                            {
                                P(ox, oy, sx, sy, 2f, 17f),
                                P(ox, oy, sx, sy, 12f, 22f),
                                P(ox, oy, sx, sy, 22f, 17f)
                            });
                            break;

                        case B3Icon.Link:
                            using (var leftLink = new GraphicsPath())
                            {
                                leftLink.AddArc(R(ox, oy, sx, sy, 3f, 8.5f, 9f, 9f), 90f, 180f);
                                g.DrawLine(pen, P(ox, oy, sx, sy, 10f, 13f), P(ox, oy, sx, sy, 14f, 9f));
                            }
                            g.DrawArc(pen, R(ox, oy, sx, sy, 10.5f, 3.5f, 9.5f, 9.5f), -90f, 195f);
                            g.DrawArc(pen, R(ox, oy, sx, sy, 3.5f, 11f, 9.5f, 9.5f), 90f, 195f);
                            g.DrawLine(pen, P(ox, oy, sx, sy, 8.5f, 15.5f), P(ox, oy, sx, sy, 15.5f, 8.5f));
                            break;

                        case B3Icon.Monitor:
                            using (GraphicsPath screen = CardPanel.RoundRectF(R(ox, oy, sx, sy, 2f, 3f, 20f, 14f), 2f * sx))
                            {
                                g.DrawPath(pen, screen);
                            }
                            g.DrawLine(pen, P(ox, oy, sx, sy, 8f, 21f), P(ox, oy, sx, sy, 16f, 21f));
                            g.DrawLine(pen, P(ox, oy, sx, sy, 12f, 17f), P(ox, oy, sx, sy, 12f, 21f));
                            break;
                    }
                }
            }
            finally
            {
                g.Restore(saved);
            }
        }

        internal static void DrawBadge(Graphics g, B3Icon icon, RectangleF badgeRect, float scale)
        {
            if (icon == B3Icon.None || badgeRect.Width <= 1f || badgeRect.Height <= 1f) return;
            GraphicsState saved = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath path = CardPanel.RoundRectF(badgeRect, 6f * Math.Max(0.5f, scale)))
                using (var bg = new SolidBrush(DashboardPalette.SelectionBack))
                {
                    g.FillPath(bg, path);
                }
                float iconSize = Math.Min(badgeRect.Width, badgeRect.Height) * 0.71f;
                RectangleF iconBox = new RectangleF(
                    badgeRect.X + (badgeRect.Width - iconSize) / 2f,
                    badgeRect.Y + (badgeRect.Height - iconSize) / 2f,
                    iconSize, iconSize);
                Draw(g, icon, iconBox, DashboardPalette.Accent);
            }
            finally
            {
                g.Restore(saved);
            }
        }

        private static void DrawRoundedBox(Graphics g, Pen pen, float ox, float oy,
            float sx, float sy, float x, float y, float w, float h)
        {
            RectangleF rect = new RectangleF(ox + x * sx, oy + y * sy, w * sx, h * sy);
            float radius = Math.Max(1.0f, Math.Min(rect.Width, rect.Height) * 0.24f);
            using (GraphicsPath path = CardPanel.RoundRectF(rect, radius))
            {
                g.DrawPath(pen, path);
            }
        }

        private static PointF P(float ox, float oy, float sx, float sy, float x, float y)
        {
            return new PointF(ox + x * sx, oy + y * sy);
        }

        private static RectangleF R(float ox, float oy, float sx, float sy,
            float x, float y, float w, float h)
        {
            return new RectangleF(ox + x * sx, oy + y * sy, w * sx, h * sy);
        }
    }

    /// <summary>
    /// B3-III micro trend charts for real resource samples. Points advance from
    /// right to left with a fixed horizontal step derived from the bounded
    /// history capacity, newest sample pinned to the right edge. NaN marks a
    /// missing sample and splits the polyline (never treated as zero).
    /// </summary>
    internal static class B3Trend
    {
        internal const int HistoryCapacity = 40;

        /// <summary>0-100 fixed axis for utilization; nominal-range axis with safe expansion for temperature/power.</summary>
        internal static double ResolveAxisMax(System.Collections.Generic.IList<double> source, double nominalMax, bool fixedScale)
        {
            double max = nominalMax > 0 ? nominalMax : 100.0;
            if (fixedScale || source == null) return max;
            double peak = double.NaN;
            for (int i = 0; i < source.Count; i++)
            {
                double v = source[i];
                if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                if (double.IsNaN(peak) || v > peak) peak = v;
            }
            if (!double.IsNaN(peak) && peak > max)
            {
                max = peak * 1.04;
            }
            return max;
        }

        internal static System.Collections.Generic.List<System.Collections.Generic.List<PointF>> BuildSegments(
            System.Collections.Generic.IList<double> source, int capacity, RectangleF plot, double axisMax, float scale)
        {
            var segments = new System.Collections.Generic.List<System.Collections.Generic.List<PointF>>();
            if (source == null || source.Count == 0 || axisMax <= 0 ||
                plot.Width <= 2f || plot.Height <= 2f) return segments;
            int cap = Math.Max(2, Math.Max(capacity, source.Count));
            float inset = Math.Max(1.5f, 2.5f * Math.Max(0.5f, scale));
            float usableW = Math.Max(1f, plot.Width - inset * 2f);
            float step = usableW / (cap - 1);
            float bottom = plot.Bottom - Math.Max(1f, 1.2f * scale);
            float top = plot.Top + Math.Max(1f, 1.2f * scale);
            float usableH = Math.Max(1f, bottom - top);
            int first = Math.Max(0, source.Count - cap);
            System.Collections.Generic.List<PointF> current = null;
            for (int i = first; i < source.Count; i++)
            {
                double v = source[i];
                if (double.IsNaN(v) || double.IsInfinity(v))
                {
                    if (current != null && current.Count > 0)
                    {
                        segments.Add(current);
                        current = null;
                    }
                    continue;
                }
                double n = Math.Max(0.0, Math.Min(1.0, v / axisMax));
                int age = source.Count - 1 - i;
                float x = plot.Right - inset - age * step;
                float y = bottom - (float)(n * usableH);
                if (current == null) current = new System.Collections.Generic.List<PointF>();
                current.Add(new PointF(x, y));
            }
            if (current != null && current.Count > 0) segments.Add(current);
            return segments;
        }

        private static void DrawDot(Graphics g, PointF p, Color color, float scale)
        {
            float r = Math.Max(1.6f, 2.0f * Math.Max(0.5f, scale));
            using (var halo = new SolidBrush(Color.FromArgb(42, color)))
            {
                g.FillEllipse(halo, p.X - r * 2f, p.Y - r * 2f, r * 4f, r * 4f);
            }
            using (var dot = new SolidBrush(color))
            {
                g.FillEllipse(dot, p.X - r, p.Y - r, r * 2f, r * 2f);
            }
        }

        internal static void Draw(Graphics g, System.Collections.Generic.IList<double> source, int capacity,
            RectangleF plot, double axisMax, Color lineColor, float scale)
        {
            if (plot.Width <= 2f || plot.Height <= 2f || axisMax <= 0) return;
            var segments = BuildSegments(source, capacity, plot, axisMax, scale);
            if (segments.Count == 0) return;
            float lineW = Math.Max(1.25f, Math.Min(1.7f, 1.55f * Math.Max(0.5f, scale)));
            PointF last = segments[segments.Count - 1][segments[segments.Count - 1].Count - 1];
            GraphicsState state = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.SetClip(new RectangleF(plot.X - 1f, plot.Y - 1f, plot.Width + 2f, plot.Height + 2f), CombineMode.Intersect);
                for (int s = 0; s < segments.Count; s++)
                {
                    var pts = segments[s];
                    if (pts.Count < 2) continue;
                    using (var line = new GraphicsPath())
                    {
                        line.AddLines(pts.ToArray());
                        using (GraphicsPath area = (GraphicsPath)line.Clone())
                        {
                            area.AddLine(pts[pts.Count - 1], new PointF(pts[pts.Count - 1].X, plot.Bottom));
                            area.AddLine(new PointF(pts[pts.Count - 1].X, plot.Bottom), new PointF(pts[0].X, plot.Bottom));
                            area.CloseFigure();
                            using (var fill = new LinearGradientBrush(
                                new RectangleF(plot.X, plot.Y, Math.Max(1f, plot.Width), Math.Max(2f, plot.Height)),
                                Color.FromArgb(31, lineColor),
                                Color.FromArgb(0, lineColor),
                                90f))
                            {
                                g.FillPath(fill, area);
                            }
                        }
                        using (var pen = new Pen(lineColor, lineW))
                        {
                            pen.StartCap = LineCap.Round;
                            pen.EndCap = LineCap.Round;
                            pen.LineJoin = LineJoin.Round;
                            g.DrawPath(pen, line);
                        }
                    }
                }
                DrawDot(g, last, lineColor, scale);
            }
            finally
            {
                g.Restore(state);
            }
        }
    }

    internal static class B3Backdrop
    {
        internal static bool ShouldPaintDarkGlow
        {
            get { return !UiTheme.IsLight && !SystemInformation.HighContrast; }
        }

        /// <summary>
        /// Paints a backdrop-level surface (main window, sidebar controls, page
        /// host/header or hosted page) with the same window-anchored amber glow.
        /// Child controls used to clear with an opaque flat token, cutting the
        /// radial glow into rectangular blocks. Aligning the glow to the root
        /// form keeps the light continuous across every opaque surface while
        /// cards and inputs still draw their own fills on top.
        /// </summary>
        internal static void PaintSurface(Graphics g, Control control, Color baseColor)
        {
            if (g == null || control == null) return;
            Rectangle client = control.ClientRectangle;
            if (client.Width <= 0 || client.Height <= 0) return;
            using (var brush = new SolidBrush(baseColor))
            {
                g.FillRectangle(brush, client);
            }
            if (!ShouldPaintDarkGlow) return;

            ControlForm root = null;
            try { root = control.FindForm() as ControlForm; }
            catch { }
            if (root == null || root.IsDisposed || !root.IsHandleCreated)
            {
                PaintDialogGlow(g, client, UiScale.For(control));
                return;
            }

            Point offset;
            try
            {
                offset = root.PointToClient(control.PointToScreen(Point.Empty));
            }
            catch
            {
                return;
            }
            GraphicsState state = g.Save();
            try
            {
                g.TranslateTransform(-offset.X, -offset.Y);
                PaintMainWindowGlow(g, root.BackdropSidebarWidth,
                    root.ClientSize.Width, root.ClientSize.Height, root.BackdropScale);
            }
            finally
            {
                g.Restore(state);
            }
        }

        internal static void PaintRadialGlow(Graphics g, float cx, float cy, float rx, float ry, Rectangle clipRect)
        {
            PaintRadialTint(g, cx, cy, rx, ry, clipRect, DashboardPalette.AmberGlow);
        }

        private static void PaintRadialTint(Graphics g, float cx, float cy, float rx, float ry, Rectangle clipRect, Color glow)
        {
            if (g == null || rx <= 2f || ry <= 2f || clipRect.Width <= 0 || clipRect.Height <= 0)
            {
                return;
            }
            GraphicsState state = g.Save();
            try
            {
                g.SetClip(clipRect, CombineMode.Intersect);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = new GraphicsPath())
                {
                    path.AddEllipse(cx - rx, cy - ry, rx * 2f, ry * 2f);
                    using (var brush = new PathGradientBrush(path))
                    {
                        brush.CenterPoint = new PointF(cx, cy);
                        int a = glow.A;
                        brush.InterpolationColors = new ColorBlend
                        {
                            Positions = new[] { 0f, 0.30f, 0.68f, 1f },
                            Colors = new[] { Color.FromArgb(0, glow), Color.FromArgb(Math.Max(1, a / 10), glow),
                                Color.FromArgb(a / 2, glow), glow }
                        };
                        g.FillEllipse(brush, cx - rx, cy - ry, rx * 2f, ry * 2f);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                g.Restore(state);
            }
        }

        internal static void PaintMainWindowGlow(Graphics g, int sideW, int totalWidth, int height, float scale)
        {
            if (!ShouldPaintDarkGlow || totalWidth <= 0 || height <= 0)
            {
                return;
            }
            float s = Math.Max(0.5f, scale);
            // Collapsed sidebar (sideW == 0) is a real terminal layout: paint the
            // workspace's own top-left glow at x=0 instead of skipping it or
            // leaving the warm light anchored at the old sidebar seam.
            if (sideW <= 0)
            {
                PaintRadialTint(g, totalWidth * 0.84f, height * 0.92f, 520f * s, 320f * s,
                    new Rectangle(0, 0, totalWidth, height), DashboardPalette.ObsidianGlow);
                PaintRadialGlow(g, 0f, 0f, 490f * s, 202f * s, new Rectangle(0, 0, totalWidth, height));
                return;
            }
            Rectangle workRect = new Rectangle(sideW, 0, Math.Max(0, totalWidth - sideW), height);
            PaintRadialTint(g, sideW + workRect.Width * 0.82f, height * 0.92f, 500f * s, 310f * s,
                workRect, DashboardPalette.ObsidianGlow);
            PaintRadialGlow(g, sideW, 0f, 270f * s, 202f * s, new Rectangle(0, 0, sideW, height));
            PaintRadialGlow(g, sideW, 0f, 490f * s, 202f * s, workRect);
        }

        internal static void PaintDialogGlow(Graphics g, Rectangle bounds, float scale)
        {
            if (!ShouldPaintDarkGlow || bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }
            float s = Math.Max(0.5f, scale);
            float rx = Math.Min(440f * s, bounds.Width * 1.12f);
            float ry = Math.Min(178f * s, bounds.Height * 0.95f);
            PaintRadialGlow(g, bounds.Left, bounds.Top, rx, ry, bounds);
        }
    }

    internal class B3BackdropPanel : Panel
    {
        public B3BackdropPanel()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            DoubleBuffered = true;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Color surface = BackColor.A == 255 ? BackColor : DashboardPalette.WorkspaceBack;
            B3Backdrop.PaintSurface(e.Graphics, this, surface);
        }
    }

    internal static class B3Visuals
    {
        internal const int ToolTipInitialDelayMs = 2500;
        internal const int ToolTipReshowDelayMs = 2500;
        internal const int ToolTipAutoPopDelayMs = 12000;

        internal static void ApplyHoverDelay(ToolTip tip)
        {
            if (tip == null) return;
            tip.InitialDelay = ToolTipInitialDelayMs;
            tip.ReshowDelay = ToolTipReshowDelayMs;
        }

        internal static ToolTip CreateToolTip()
        {
            var tip = new ToolTip();
            tip.OwnerDraw = true;
            ApplyHoverDelay(tip);
            tip.AutoPopDelay = ToolTipAutoPopDelayMs;
            tip.Popup += delegate(object sender, PopupEventArgs e)
            {
                ToolTip self = sender as ToolTip;
                string text = self == null ? "" : (self.GetToolTip(e.AssociatedControl) ?? "");
                float scale = e.AssociatedControl != null ? UiScale.For(e.AssociatedControl) : UiZoom.Factor;
                if (scale <= 0.1f) scale = 1f;
                Font font = B3Fonts.CachedTextPx(11.3f, FontStyle.Regular, scale);
                int maxW = Math.Max(180, (int)Math.Round(340f * scale));
                int padX = Math.Max(8, (int)Math.Round(9f * scale));
                int padY = Math.Max(5, (int)Math.Round(6f * scale));
                Size measured = UiText.Measure(text, font, new Size(maxW, (int)Math.Round(2000f * scale)),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
                e.ToolTipSize = new Size(Math.Max((int)Math.Round(28f * scale), measured.Width + padX * 2),
                    Math.Max((int)Math.Round(22f * scale), measured.Height + padY * 2));
            };
            tip.Draw += delegate(object sender, DrawToolTipEventArgs e)
            {
                Rectangle rect = e.Bounds;
                float scale = e.AssociatedControl != null ? UiScale.For(e.AssociatedControl) : UiZoom.Factor;
                if (scale <= 0.1f) scale = 1f;
                int padX = Math.Max(8, (int)Math.Round(9f * scale));
                int padY = Math.Max(5, (int)Math.Round(6f * scale));
                Font font = B3Fonts.CachedTextPx(11.3f, FontStyle.Regular, scale);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                using (var bg = new SolidBrush(DashboardPalette.CardBack))
                using (var border = new Pen(DashboardPalette.Line, Math.Max(1f, scale)))
                {
                    e.Graphics.FillRectangle(bg, rect);
                    e.Graphics.DrawRectangle(border, rect.X, rect.Y, Math.Max(0, rect.Width - 1), Math.Max(0, rect.Height - 1));
                    Rectangle textRect = new Rectangle(rect.X + padX, rect.Y + padY,
                        Math.Max(1, rect.Width - padX * 2), Math.Max(1, rect.Height - padY * 2));
                    TextRenderer.DrawText(e.Graphics, e.ToolTipText ?? "", font, textRect,
                        DashboardPalette.Ink,
                        TextFormatFlags.WordBreak | TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
                }
            };
            return tip;
        }
    }
}
